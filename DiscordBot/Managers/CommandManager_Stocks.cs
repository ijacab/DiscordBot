using Microsoft.Extensions.Logging;
using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Models;
using Common.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;
using System.IO;
using Newtonsoft.Json;
using Common.Services;
using System.Reflection;
using DiscordBot.Models;
using DiscordBot.Services;
using DiscordBot.Text;
using DiscordBot.Games.Models.Cards;

namespace DiscordBot.Managers
{
    /// <summary>Stock market commands: `.stocks`, `.buy`, `.sell`, `.portfolio`, the live thread, old shorts.</summary>
    public partial class CommandManager
    {

        /// <summary>
        /// Tells each player whose short just hit its limit (the margin is gone, which they'd otherwise only find in `.portfolio`), in the channel
        /// they last used money in, or a recent one. They are pinged.
        /// </summary>
        private async Task AnnounceLiquidations(DiscordSocketClient client)
        {
            var liquidations = _stockService.TakeLiquidations();
            if (liquidations.Count == 0) return;
            IMessageChannel Postable(ulong id) => id != 0 && client.GetChannel(id) is IMessageChannel c && !_coinService.IsQuietChannel(c) ? c : null;
            var fallback = _coinService.RecentChannels().Select(Postable).FirstOrDefault(c => c != null);
            foreach (var liquidation in liquidations)
            {
                var account = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == liquidation.UserId);
                var channel = (account != null ? Postable(account.LastChannelId) : null) ?? fallback;
                if (channel == null) continue;
                try
                {
                    await channel.SendMessageAsync(liquidation.Text($"<@{liquidation.UserId}>"),
                        allowedMentions: new AllowedMentions { UserIds = new List<ulong> { liquidation.UserId } });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Couldn't announce a liquidated short to {User}", liquidation.UserId);
                }
            }
        }

        private async Task Stocks(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            var market = _stockService.GetMarket();
            if (args.Count > 2) throw new BadSyntaxException();
            //`.stocks all` is the table and graphs over all time, `.stocks 24h` or `.stocks all 24h` over any window; plain `.stocks` graphs
            //everything and lists the last day
            bool everything = args.Count >= 1 && args[0].Equals("all", StringComparison.OrdinalIgnoreCase);
            TimeSpan? marketWindow = null;
            if (args.Count >= 1 && (everything || market.Find(args[0]) == null) && DurationParser.TryParseWindow(args[args.Count - 1], StockTickerCard.Tick, out TimeSpan asked) && (everything || args.Count == 1))
                marketWindow = asked;
            else if (everything && args.Count == 2)
                throw new BadSyntaxException();
            bool allTime = everything && marketWindow == null;
            if (args.Count >= 1 && !everything && marketWindow == null)
            {
                var chosen = market.Find(args[0]) ?? throw new BadInputException($"There's no stock called {args[0].ToUpper()}.");
                //`.stocks SYMBOL` graphs the last day, `.stocks SYMBOL all` the whole history, `.stocks SYMBOL 48h` any window
                TimeSpan? window = TimeSpan.FromDays(1);
                if (args.Count == 2)
                {
                    if (args[1].Equals("all", StringComparison.OrdinalIgnoreCase)) window = null;
                    else if (!DurationParser.TryParseWindow(args[1], StockTickerCard.Tick, out TimeSpan parsed)) throw new BadSyntaxException();
                    else window = parsed;
                }
                await StockGraph(message, chosen, window);
                return;
            }

            //the chart goes first, so it still arrives before the text if that gets split into more than one message.
            //gold and bonds barely move, so their flat lines are left off (their prices are in the list and `.stocks GOLD` still graphs them)
            await SendMarketChart(message, market.Stocks.Where(s => s.Role == StockRole.Normal), marketWindow);

            string running = MarketEvents.StatusLine(_coinService.GetAll());
            //one table: a row a stock with its price and how it moved, the tiers as headings and the safe havens at the end
            var rows = new List<string>();
            var head = new[] { "Stock", "Price", "5m", allTime ? "All" : marketWindow != null ? args[args.Count - 1].ToLowerInvariant() : "1d" };
            string Change(double percent) => $"{percent:+0.0;-0.0;0.0}%";
            IReadOnlyList<string> Cells(Stock stock) => new[] { stock.Symbol, "$" + Stock.FormatPrice(stock.Price), Change(stock.PercentChange), Change(allTime ? stock.AllTimeChange : ChangeOver(stock, marketWindow ?? TimeSpan.FromDays(1))) };

            var sections = new List<(string Title, List<Stock> Stocks)>();
            foreach (var tier in market.Stocks.Where(s => s.Role == StockRole.Normal).GroupBy(s => s.RiskTier).OrderBy(g => g.Key))
                sections.Add((tier.Key == Stock.CryptoTier ? $"Tier {tier.Key} · crypto" : $"Tier {tier.Key}", tier.OrderBy(s => s.Symbol).ToList()));
            var havens = market.Stocks.Where(s => s.Role != StockRole.Normal).ToList();
            if (havens.Count > 0)
                sections.Add(("Safe havens", havens));

            var all = TextTable.Lines(head, sections.SelectMany(sec => sec.Stocks).Select(Cells), firstColumnMax: 10);
            int row = 1; //all[0] is the header
            var lines = new List<string> { all[0] };
            foreach (var (title, stocks) in sections)
            {
                lines.Add($"-- {title} --");
                for (int i = 0; i < stocks.Count; i++)
                    lines.Add(all[row++]);
            }
            //the market event, the table and a small-print footer are separate blocks (a long event line ran into the table in one box)
            string footer = "Updates every 5 minutes. .stocks shows the last day, .stocks all shows all time and .stocks all 24h any window. .stocks SYMBOL graphs one (SYMBOL all, or 48h). Gold rises in a crash and bonds pay a steady yield. Trade with .buy .sell .short .cover or the menu.";
            await ComponentsV2Text.SendSectionsAsync(message.Channel, "Stock Market", new[] { running, TextTable.Block(lines) }, footer, StockPickMenu(StockTickerCard.Ordered(market.Stocks)));
        }

        /// <summary>The % change over the latest <paramref name="window"/> of ticks, or 0 with no history.</summary>
        private static double ChangeOver(Stock stock, TimeSpan window)
        {
            var points = StockTickerCard.Window(stock.History, window);
            if (points.Count == 0 || points[0] <= 0) return 0;
            return (points[points.Count - 1] - points[0]) / points[0] * 100;
        }

        /// <summary>
        /// Every stock's % change over <paramref name="window"/> (since its first kept tick when null), as one panel per stock in a single image (two per row), so
        /// prices of very different sizes are comparable. Each panel is labelled with its ticker.
        /// Stocks with fewer than two ticks have nothing to draw and are left out, and so are the safe havens (gold and bonds).
        /// </summary>
        private static async Task SendMarketChart(SocketMessage message, IEnumerable<Stock> stocks, TimeSpan? window = null)
        {
            var symbols = new List<string>();
            var charts = new List<MemoryStream>();
            try
            {
                foreach (var stock in stocks)
                {
                    IReadOnlyList<double> history = stock.History.Count > 0 ? StockTickerCard.Window(stock.History, window) : new List<double> { stock.Price };
                    if (history.Count < 2) continue;

                    double first = history[0];
                    var series = new List<IReadOnlyList<double>>
                    {
                        history.Select(p => first <= 0 ? 0 : (p - first) / first * 100).ToList()
                    };
                    charts.Add(StockChart.RenderMultiPng(series, TimeSpan.FromMinutes(5), StockChart.FormatPercentLabel, StockChart.ColourForChange(window == null ? stock.AllTimeChange : series[0][series[0].Count - 1]), floorAtZero: true));
                    symbols.Add(stock.Symbol.ToUpperInvariant());
                }
                if (charts.Count == 0) return;

                using var grid = StockChart.RenderGridPng(charts, symbols, 2);
                var embed = DiscordHelper.GetEmbedBuilder("Stock prices",
                        window == null ? "% change since each stock's first recorded tick, newest on the right. Green is above the launch price, red is below."
                            : "% change over the window you asked for, newest on the right. Green is up over it, red is down.")
                    .WithImageUrl("attachment://stocks.png")
                    .Build();
                await message.Channel.SendFileAsync(grid, "stocks.png", embed: embed);
            }
            finally
            {
                foreach (var chart in charts) chart.Dispose();
            }
        }

        /// <summary>
        /// Graph of one stock. <paramref name="window"/> limits it to the most recent stretch of history; a window longer than
        /// the history kept shows all of it. The line colour is always the all-time change, not the window's.
        /// </summary>
        private static async Task StockGraph(SocketMessage message, Stock stock, TimeSpan? window = null)
        {
            var card = StockTickerCard.Build(stock, window);
            if (card.Png == null)
            {
                await message.SendRichEmbedMessage(stock.Name, "Not enough price history yet. Check back after a few ticks.");
                return;
            }

            using var chart = new MemoryStream(card.Png);
            var embed = DiscordHelper.GetEmbedBuilder(card.Title, card.Text)
                .WithImageUrl("attachment://stock.png")
                .Build();
            await message.Channel.SendFileAsync(chart, "stock.png", embed: embed, components: StockTradeButtons(stock.Symbol));
        }

        /// <summary>`.news`: the market event running now and the latest ones, plus a note if a crash is under way.</summary>
        private Task News(DiscordSocketClient client, SocketMessage message, List<string> args) =>
            message.Channel.SendMessageAsync(NewsText());

        private string NewsText()
        {
            var data = _coinService.GetAll();
            var lines = new List<string>();
            if (data.MarketPhase != CrisisPhase.None)
                lines.Add(MarketCycle.RiskLine(data, 0, PropertyMarket.DayNumber(DateTime.UtcNow)));
            lines.Add(MarketEvents.StatusLine(data) ?? "No market event is on right now. They come every few days (never during a crash).");
            //one whose jump hasn't been put on the prices yet isn't shown
            var recent = data.RecentEvents.ToList().Skip(data.PendingJumpId != 0 ? 1 : 0).ToList();
            if (recent.Count > 0)
                lines.Add("**Latest events**\n" + string.Join("\n", recent));
            if (data.RecentCryptoNews.Count > 0)
                lines.Add("**New coins**\n" + string.Join("\n", data.RecentCryptoNews));
            lines.Add("*Events move some investments and not others: stocks by risk tier, crypto, gold, bonds, houses and businesses. Each is good or bad news for different holdings.*");
            return string.Join("\n\n", lines);
        }

        private async Task StocksThread(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count > 1 || args.Count == 1 && !args[0].Equals("stop", StringComparison.OrdinalIgnoreCase))
                throw new BadSyntaxException();
            if (message.Channel is IThreadChannel || message.Channel is not ITextChannel channel)
                throw new BadInputException("Run `.stocksthread` in a normal server text channel, not a thread or DM.");

            if (args.Count == 1)
            {
                bool stopped = await _stockThreadService.StopAsync(client, channel.Guild);
                await message.Channel.SendMessageAsync(stopped ? "Live stock tickers stopped." : "There's no live stock thread in this server.");
                return;
            }

            IThreadChannel thread;
            try
            {
                thread = await _stockThreadService.StartAsync(client, channel);
            }
            catch (Discord.Net.HttpException ex) when (ex.HttpCode == System.Net.HttpStatusCode.Forbidden)
            {
                throw new BadInputException("I need the Create Public Threads and Send Messages in Threads permissions here.");
            }
            await message.Channel.SendMessageAsync($"Live tickers are in <#{thread.Id}>. They update every 5 minutes.");
        }

        /// <summary>`.buy property` and `.sell property`: "property", "house" and "business" mean property, not a stock.</summary>
        private static bool IsPropertyWord(string word) =>
            new[] { "property", "properties", "house", "houses", "business", "businesses" }.Contains(word.ToLowerInvariant());

        private static bool IsBusinessWord(string word) => word.StartsWith("business", StringComparison.OrdinalIgnoreCase);

        private async Task BuyStock(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count == 1 && args[0].Equals("card", StringComparison.OrdinalIgnoreCase))
            {
                await BuyCardCommand(client, message, new List<string>());
                return;
            }
            if (args.Count >= 1 && IsPropertyWord(args[0]))
            {
                //`.buy house` is a house; `.buy property mansion` and `.buy business cafe` name the kind
                var rest = args.Skip(1).ToList();
                if (rest.Count == 0 && args[0].StartsWith("house", StringComparison.OrdinalIgnoreCase)) rest.Add("house");
                await BuyProperty(client, message, rest, business: IsBusinessWord(args[0]));
                return;
            }
            if (args.Count != 2) throw new BadSyntaxException();
            var (text, symbol) = await BuyStockText(message.Author.Id, message.Author.Username, message.Author.Mention, args[0], args[1]);
            await message.Channel.SendMessageAsync(text, components: StockTradeButtons(symbol));
        }

        private async Task SellStock(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count >= 1 && IsPropertyWord(args[0]))
            {
                await SellProperty(client, message, args.Skip(1).ToList());
                return;
            }
            if (args.Count != 2) throw new BadSyntaxException();
            var (text, symbol) = await SellStockText(message.Author.Id, message.Author.Username, message.Author.Mention, args[0], args[1]);
            await message.Channel.SendMessageAsync(text, components: StockTradeButtons(symbol));
        }

        /// <summary>Calls, puts and options were removed for being too complicated; shorts are back instead.</summary>
        private Task CallsAreGone(DiscordSocketClient client, SocketMessage message, List<string> args) =>
            message.Channel.SendMessageAsync($"{message.Author.Mention} calls and puts are gone, they were too complicated. Bet a stock goes up with `.buy`, or down with `.short SYMBOL 25%` (a quarter of your cash) or `.short SYMBOL 100` (100 shares).");

        private async Task ShortStock(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count != 2) throw new BadSyntaxException();
            var (text, symbol) = await ShortStockText(message.Author.Id, message.Author.Username, message.Author.Mention, args[0], args[1]);
            await message.Channel.SendMessageAsync(text, components: StockTradeButtons(symbol));
        }

        private async Task CoverStock(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count != 2) throw new BadSyntaxException();
            var (text, symbol) = await CoverStockText(message.Author.Id, message.Author.Username, message.Author.Mention, args[0], args[1]);
            await message.Channel.SendMessageAsync(text, components: StockTradeButtons(symbol));
        }

        private static string FormatRemaining(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            if (span.TotalDays >= 1) return $"{(int)span.TotalDays}d {span.Hours}h";
            if (span.TotalHours >= 1) return $"{(int)span.TotalHours}h {span.Minutes}m";
            return $"{(int)Math.Ceiling(span.TotalMinutes)}m";
        }

        private async Task Portfolio(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            CoinAccount account = args.Count == 0
                ? await _coinService.Get(message.Author.Id, message.Author.Username)
                : FindAccount(message, string.Join(" ", args));

            var lines = PortfolioLines(account, own: account.UserId == message.Author.Id);
            var market = _stockService.GetMarket();
            var components = account.UserId == message.Author.Id ? PortfolioComponents(account, market.GetHoldings(account.UserId), market.GetShorts(account.UserId)) : null;
            await SendPagedEmbeds(message.Channel, $"{account.Name}'s portfolio", lines, components);
        }

        /// <summary>What selling <paramref name="shares"/> of a stock right now would pay into cash: the fill after the sale's own price impact and the spread, less the sell tax. The same numbers <c>StockService.Sell</c> uses.</summary>
        private static double SellPayout(Stock stock, int shares)
        {
            if (stock == null || shares < 1) return 0;
            double gross = Math.Round(shares * stock.PreviewTrade(-shares).Fill, 2);
            return gross - Stock.TaxOn(gross);
        }

        /// <summary>The `.portfolio` lines: cash, stocks and shorts, what closed by itself (own only), property and debt.</summary>
        private List<string> PortfolioLines(CoinAccount account, bool own)
        {
            var market = _stockService.GetMarket();
            var holdings = market.GetHoldings(account.UserId);
            var shorts = market.GetShorts(account.UserId);
            double stocksValue = _stockService.GetPortfolioValue(account.UserId);
            double propertyValue = _coinService.PropertyValue(account);
            double index = _coinService.GetAll().PropertyIndex;
            double total = _worth.TotalWorth(account);
            var lines = new List<string> { $"**Worth {Money.Format(total)}**", $"💵 Cash {Money.Format(account.NetWorth)}" };

            //stocks and shorts as tables
            if (holdings.Count > 0 || shorts.Count > 0)
            {
                var (totalGain, totalCost) = market.GetUnrealisedGain(account.UserId);
                double sharesValue = holdings.Sum(h => (market.Find(h.Key)?.Price ?? 0) * h.Value)
                    + shorts.Sum(x => x.Value.EquityAt(market.Find(x.Key)?.Price ?? x.Value.EntryPrice));
                lines.Add($"\n📈 **Stocks {Money.Format(sharesValue)}**");
                //holdings, biggest first: two short lines each (what you hold and what it's worth, then what you paid and how it's doing, and what it sells for)
                foreach (var holding in holdings.OrderByDescending(h => (market.Find(h.Key)?.Price ?? 0) * h.Value))
                {
                    var stock = market.Find(holding.Key);
                    double cost = market.GetAverageCost(account.UserId, holding.Key);
                    string trend = cost <= 0 ? "➖" : stock.Price >= cost ? "📈" : "📉";
                    lines.Add($"{trend} **{holding.Key}** · {holding.Value:N0} shares · now ${Stock.FormatPrice(stock.Price)} each = {Money.Format(stock.Price * holding.Value)}");
                    string payout = $"sells for {Money.Format(SellPayout(stock, holding.Value))}";
                    if (cost <= 0)
                        lines.Add($"  ↳ buy price unknown · {payout}");
                    else
                        lines.Add($"  ↳ bought at ${Stock.FormatPrice(cost)} · {Money.Signed((stock.Price - cost) * holding.Value)} ({(stock.Price - cost) / cost * 100:+0.##;-0.##;0}%) · {payout}");
                }
                foreach (var held in shorts.OrderBy(x => x.Key))
                {
                    var stock = market.Find(held.Key);
                    double gain = held.Value.EquityAt(stock.Price) - held.Value.Margin;
                    lines.Add($"{(gain >= 0 ? "📈" : "📉")} **{held.Key}** · short {held.Value.Shares:N0} shares · now ${Stock.FormatPrice(stock.Price)} each");
                    lines.Add($"  ↳ sold at ${Stock.FormatPrice(held.Value.EntryPrice)} · worth {Money.Format(held.Value.EquityAt(stock.Price))} now · {Money.Signed(gain)} · closed if it reaches ${Stock.FormatPrice(held.Value.EntryPrice * 2)}");
                }
                if (holdings.Count > 0)
                    lines.Add($"💰 Selling it all pays about {Money.Format(holdings.Sum(h => SellPayout(market.Find(h.Key), h.Value)))}");
                if (holdings.Count > 0)
                    lines.Add(totalCost > 0
                        ? $"📊 All stocks: {Money.Signed(totalGain)} ({totalGain / totalCost * 100:+0.##;-0.##;0}%) on what you paid"
                        : "📊 All stocks: no known buy prices");
            }

            //what closed without them doing it (a short at its limit, a removed call or put paid out): otherwise it just vanishes
            var closed = own ? market.RecentSettledFor(account.UserId, DateTime.UtcNow) : null;
            if (closed != null && closed.Count > 0)
            {
                lines.Add("\n📜 **Closed in the last 24h**");
                lines.AddRange(closed.Select(c => "· " + c));
            }

            //property: a total, then a line per type owned (houses first, then businesses, in catalog order)
            if (account.Properties.Count > 0)
                lines.AddRange(PropertyLines(account, index, propertyValue));

            if (account.Debt > 0)
                lines.Add($"\n💳 **Debt {Money.Format(-account.Debt)}**, " +
                    (CoinService.HasNothing(account, _stockService.HasPositions(account.UserId)) ? "not growing while you have no cash or assets" : $"growing {CoinAccount.HourlyDebtInterest:P0} an hour") + $". Auto-sell is {(account.AutoSellForDebt ? "on" : "off (`.autosell on`)")}.");

            return lines;
        }

        /// <summary>The property part of `.portfolio`: the total and what it earns an hour, then each type owned with its count, value, gain if sold and earnings.</summary>
        public static List<string> PropertyLines(CoinAccount account, double index, double propertyValue)
        {
            var lines = new List<string>();
            double Earning(IEnumerable<PropertyHolding> places) =>
                places.Sum(p => PropertyCatalog.NetRentPerHour(p.Kind, index)) - places.Sum(p => PropertyCatalog.HourlyHoldingCost(p.Kind, index));

            double earning = Earning(account.Properties);
            lines.Add($"\n🏘️ **Property {Money.Format(propertyValue)}** · {(earning >= 0 ? "🟢" : "🔴")} earning {Money.Signed(earning)} an hour after rent, fees and upkeep");
            double liens = account.Properties.Sum(p => p.Lien);
            if (liens > 0)
                lines.Add($"🏦 Liens {Money.Format(liens)} on your property (the values below are before liens; they grow {PropertyCatalog.LienHourlyInterest:0%} an hour: `.lien`)");
            foreach (var type in PropertyCatalog.Types)
            {
                var places = account.Properties.Where(p => p.Kind == type.Kind).ToList();
                if (places.Count == 0) continue;
                double value = places.Sum(p => PropertyCatalog.SaleValue(p.Kind, index));
                double paid = places.Sum(p => p.PurchaseCost);
                double perHour = Earning(places);
                string name = places.Count == 1 ? type.Name : PluralName(type.Name);
                lines.Add($"{type.Emoji} **{places.Count} {name} {Money.Format(value)}** (paid {Money.Format(paid)}, {Money.Signed(value - paid)} if sold now) · {Money.Signed(perHour)}/h{(type.IsBusiness ? $" · swings ±{PropertyCatalog.BusinessIncomeSwing:0%}" : "")}");
            }
            return lines;
        }

        /// <summary>"Shack" to "Shacks", "Luxury home" to "Luxury homes", "Café" to "Cafés": every kind's plural is just an s.</summary>
        private static string PluralName(string name) => name + "s";

        private static string SignedMoney(double amount) =>
            $"{(amount < 0 ? "-" : "+")}${FormatHelper.GetCommaNumber(Math.Abs(amount))}";
    }
}
