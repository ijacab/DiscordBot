using Common.Services;
using DiscordBot.Exceptions;
using DiscordBot.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Services
{
    public class StockService
    {
        private const string _fileName = "stockmarket.json";
        private static readonly long _tickLengthTicks = TimeSpan.FromMinutes(5).Ticks;
        private static readonly Random _random = new Random();

        private readonly LocalFileService _fileService;
        private readonly CoinService _coinService;
        private readonly object _lock = new object();
        private StockMarket _market;
        private readonly List<string> _news = new List<string>();
        private readonly List<ShortLiquidation> _liquidations = new List<ShortLiquidation>();

        public StockService(LocalFileService fileService, CoinService coinService)
        {
            _fileService = fileService;
            _coinService = coinService;
            _market = _fileService.GetContent<StockMarket>(_fileName).Result;
            if (_market == null || _market.Stocks.Count == 0)
            {
                _market = StockMarket.CreateDefault();
                Save();
            }
            else
            {
                FillMissingFields();
                _market.EnsureSafeHavens(); //gold and bonds were added after some markets were saved
            }
        }

        public StockMarket GetMarket() => _market;

        /// <summary>Resets the market to its default prices, with no holdings or history.</summary>
        public Task ClearAll()
        {
            lock (_lock)
            {
                _market = StockMarket.CreateDefault();
                Save();
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// Copies of every stock in <c>.stocks</c> order, with the tick they show, taken under the lock so drawing charts
        /// never races a tick or a trade.
        /// </summary>
        public (List<Stock> Stocks, long Slot) SnapshotForCharts()
        {
            lock (_lock)
            {
                var copies = StockTickerCard.Ordered(_market.Stocks)
                    .Select(s => JsonConvert.DeserializeObject<Stock>(JsonConvert.SerializeObject(s)))
                    .ToList();
                return (copies, _market.LastTickSlot);
            }
        }

        public double GetPortfolioValue(ulong userId)
        {
            lock (_lock) return _market.GetPortfolioValue(userId);
        }

        /// <summary>
        /// Updates all prices if we've moved into a new 5 minute period since the last update, closes shorts that have lost
        /// their margin, and settles options that have expired. Safe to call every minute.
        /// </summary>
        public async Task TickIfDue()
        {
            long now = DateTimeOffset.UtcNow.UtcTicks;
            long slot = now / _tickLengthTicks;
            bool coinChanged = false;
            lock (_lock)
            {
                bool changed = false;
                var data = _coinService.GetAll();

                if (_market.SchemaVersion < StockMarket.CurrentSchemaVersion)
                {
                    void Pay(Dictionary<ulong, double> owed, bool bets = false)
                    {
                        foreach (var (userId, amount) in owed)
                        {
                            var account = data.Accounts.FirstOrDefault(a => a.UserId == userId);
                            if (account == null || amount <= 0) continue;
                            DiscordBot.Models.Money.Credit(data, account, amount);
                            if (bets) account.Stats.OptionPayouts += amount;
                        }
                    }
                    //tiers 1 and 2 are safe havens only now: take their ordinary stocks off, paying out every holder
                    if (_market.SchemaVersion < 2)
                        foreach (var stock in _market.Stocks.Where(s => s.Role == StockRole.Normal && s.RiskTier < 3).ToList())
                            Pay(_market.Retire(stock));
                    //calls and puts are gone: every one still open is paid out at what it's worth now
                    if (_market.SchemaVersion < 3)
                        Pay(_market.CloseAllBetsAndOptions(), bets: true);
                    _market.SchemaVersion = StockMarket.CurrentSchemaVersion;
                    changed = true;
                    coinChanged = true;
                }

                if (slot != _market.LastTickSlot)
                {
                    if (data.CrisisResetPending)
                    {
                        //the crash has ended: stocks keep their new level instead of drifting back to the old one
                        MarketCycle.ResetBasePrices(_market.Stocks);
                        data.CrisisResetPending = false;
                        coinChanged = true;
                    }

                    //one tick only, even if the bot was down for several periods
                    foreach (var stock in _market.Stocks)
                    {
                        stock.ApplyTick(_random.NextDouble, MarketCycle.DriftFor(stock, data.MarketPhase, data.CrisisSeverity));
                        stock.RecordHistory();
                    }
                    _market.LastTickSlot = slot;
                    changed = true;
                    if (AdvanceCryptoLifecycle(data)) coinChanged = true;
                    LiquidateBrokenShorts();
                }

                if (changed) Save();
            }
            if (coinChanged) await _coinService.Update();
        }

        /// <summary>The headlines the market has made since they were last taken (a coin starting to collapse, one gone and the next launched). The caller posts them.</summary>
        public List<string> TakeNews()
        {
            lock (_lock)
            {
                var taken = _news.ToList();
                _news.Clear();
                return taken;
            }
        }

        /// <summary>The shorts closed at their limit since this was last called, so the player can be told. The caller posts them.</summary>
        public List<ShortLiquidation> TakeLiquidations()
        {
            lock (_lock)
            {
                var taken = _liquidations.ToList();
                _liquidations.Clear();
                return taken;
            }
        }

        /// <summary>
        /// Every crypto lives a random 3 to 7 days (<see cref="Stock.LifespanTicks"/>), then collapses: its price falls to the floor over an hour
        /// (<see cref="Stock.BeginCollapse"/>), and when it gets there it is taken off the market. Every share is worth nothing, shorts close in
        /// profit (<see cref="StockMarket.CollapseCrypto"/>), and a new coin with a new name launches at its starting price. Runs once a tick
        /// under the lock. Returns true when a short was paid, so the accounts need saving.
        /// </summary>
        private bool AdvanceCryptoLifecycle(CoinAccounts data)
        {
            bool paid = false;
            foreach (var coin in _market.Stocks.Where(s => s.IsCrypto && s.Role == StockRole.Normal).ToList())
            {
                if (coin.Collapsed)
                {
                    var exposure = _market.Exposure(coin); //before the shares are taken away
                    var owed = _market.CollapseCrypto(coin);
                    foreach (var (userId, amount) in owed)
                    {
                        var account = data.Accounts.FirstOrDefault(a => a.UserId == userId);
                        if (account == null || amount <= 0) continue;
                        DiscordBot.Models.Money.Credit(data, account, amount);
                        account.Stats.ShortsCovered++;
                        paid = true;
                    }
                    var next = _market.SpawnCrypto(_random, coin.Symbol);
                    _news.Add(CollapseHeadline(coin, exposure, next));
                    //also kept for `.news`, which otherwise shows only market events
                    data.RecentCryptoNews.Insert(0, $"🚀 **{next.Symbol}** ({next.Name}) listed at ${Stock.FormatPrice(next.Price)} after {coin.Symbol} collapsed.");
                    if (data.RecentCryptoNews.Count > 5) data.RecentCryptoNews.RemoveRange(5, data.RecentCryptoNews.Count - 5);
                    continue;
                }
                if (coin.IsCollapsing) continue;
                if (coin.LifespanTicks <= 0) coin.LifespanTicks = Stock.LifespanFor(_random.NextDouble());
                coin.AgeTicks++;
                if (coin.AgeTicks >= coin.LifespanTicks)
                {
                    coin.BeginCollapse();
                    var exposure = _market.Exposure(coin);
                    _news.Add($"📉 **{coin.Symbol}** ({coin.Name}) is in free fall: the whales are dumping and it is heading for zero.\n"
                        + $"> Falling from **${Stock.FormatPrice(coin.CollapseStartPrice)}**, gone within the hour. Buying and new shorts are closed.\n"
                        + $"> {ExposureLine(exposure)}");
                }
            }
            return paid;
        }

        private static string ExposureLine((int Holders, long Shares, int Shorters) e) =>
            e.Holders == 0 ? "Nobody holds it." : $"{e.Holders} player{(e.Holders == 1 ? "" : "s")} hold{(e.Holders == 1 ? "s" : "")} {e.Shares:N0} shares.";

        /// <summary>The headline for a coin that has gone: how long it lived, where it started, peaked and fell from, who was left holding it, and its replacement.</summary>
        private static string CollapseHeadline(Stock coin, (int Holders, long Shares, int Shorters) e, Stock next)
        {
            double days = coin.AgeTicks / (double)Stock.TicksPerDay;
            double peak = coin.History.Count > 0 ? Math.Max(coin.History.Max(), coin.CollapseStartPrice) : coin.CollapseStartPrice;
            string line = $"💀 **{coin.Symbol}** ({coin.Name}) has collapsed to nothing and is delisted.\n"
                + $"> Lived **{days:0.#} days**: launched at ${Stock.FormatPrice(coin.LaunchPrice > 0 ? coin.LaunchPrice : coin.History.FirstOrDefault())}, peaked at ${Stock.FormatPrice(peak)}, fell from ${Stock.FormatPrice(coin.CollapseStartPrice)}.\n"
                + (e.Holders == 0
                    ? "> Nobody was left holding it."
                    : $"> **{e.Holders}** player{(e.Holders == 1 ? "" : "s")} lost {e.Shares:N0} shares, about **${e.Shares * coin.CollapseStartPrice:N0}** at the price it fell from.")
                + (e.Shorters > 0 ? $"\n> {e.Shorters} short{(e.Shorters == 1 ? "" : "s")} closed at that price." : "");
            return line + (next != null ? $"\n🚀 A new coin lists: **{next.Symbol}** ({next.Name}) at ${Stock.FormatPrice(next.Price)}." : "");
        }

        /// <summary>
        /// The share of all player wealth held in ordinary stocks and houses, 0 to 1. It sets the market crash chance
        /// (<see cref="MarketCycle.ChanceFor"/>). Gold and bonds count in the total but not as risky, so holding them lowers it.
        /// </summary>
        public double RiskyAssetShare()
        {
            lock (_lock)
            {
                double risky = 0, total = 0;
                foreach (var account in _coinService.GetAll().Accounts)
                {
                    double property = _coinService.PropertyValue(account);
                    risky += property;
                    total += property + Math.Max(0, account.NetWorth);

                    if (!_market.Portfolios.TryGetValue(account.UserId, out var holdings)) continue;
                    foreach (var (symbol, shares) in holdings)
                    {
                        var stock = _market.Find(symbol);
                        if (stock == null) continue;
                        double value = shares * stock.Price;
                        total += value;
                        if (stock.Role == StockRole.Normal) risky += value;
                    }
                }
                return MarketCycle.ExposureOf(risky, total);
            }
        }

        public bool HasPositions(ulong userId)
        {
            lock (_lock) return _market.HasPositions(userId);
        }

        /// <summary>Different stocks held or shorted by the player.</summary>
        public int PositionCount(ulong userId)
        {
            lock (_lock) return _market.PositionCount(userId);
        }

        public (Stock Stock, int Shares, double Cost) Buy(CoinAccount account, string symbol, string amount)
        {
            lock (_lock)
            {
                var stock = _market.Find(symbol) ?? throw new BadInputException($"There's no stock called {symbol.ToUpper()}.");
                double spread = SpreadFor(account);
                //a holding can't pass int.MaxValue shares, so that's the most that can be added to it
                int room = int.MaxValue - _market.GetShares(account.UserId, stock.Symbol);
                if (room < 1) throw StockMarket.TooManyShares(stock.Symbol);
                //while a crypto is crashing only so much can be bought, or one big buyer would prop it up and turn the crash round
                int limit = stock.MaxBuyShares;
                if (limit < 1)
                    throw new BadInputException(stock.IsCollapsing
                        ? $"{stock.Symbol} is collapsing. Nobody is buying it."
                        : $"{stock.Symbol} is crashing and the market can't take any more buying right now. Try again in a few minutes.");
                room = Math.Min(room, limit);
                bool isPercent = TryParsePercent(amount, out double share);
                int shares = isPercent ? stock.MaxAffordableShares(account.NetWorth * share, spread, room)
                    : amount.Equals("max", StringComparison.OrdinalIgnoreCase) ? stock.MaxAffordableShares(account.NetWorth, spread, room)
                    : ParseShares(amount);
                if (shares > limit)
                    throw new BadInputException($"{stock.Symbol} is crashing, so only {limit:N0} shares can be bought right now. A bigger buy would prop the price up.");
                if (shares > room) throw StockMarket.TooManyShares(stock.Symbol);

                if (shares < 1)
                    throw new BadInputException(isPercent
                        ? $"{amount} of your cash (${account.NetWorth * share:N2}) can't buy even one share of {stock.Symbol} (${Stock.FormatPrice(stock.Price)})."
                        : $"You can't afford even one share of {stock.Symbol} (${Stock.FormatPrice(stock.Price)}).");

                double fill = stock.PreviewTrade(shares, spread).Fill;
                double cost = Math.Round(shares * fill, 2);
                if (cost > account.NetWorth)
                    throw new BadInputException($"{shares} shares of {stock.Symbol} cost ${cost:N2} but you only have ${account.NetWorth:N2}.");

                stock.ApplyTrade(shares);
                DiscordBot.Models.Money.Debit(account, cost);
                _market.RecordPurchase(account.UserId, stock.Symbol, shares, fill);
                account.Stats.StockBuys++;
                account.Stats.SharesBought += shares;
                account.Stats.MoneySpentOnStocks += cost;
                Save();
                Challenges.Note(account, ChallengeKind.BuyStock, DateTime.UtcNow, size: cost);
                return PersistAccount(account, (stock, shares, cost));
            }
        }

        public (Stock Stock, int Shares, double Gross, double Tax) Sell(CoinAccount account, string symbol, string amount)
        {
            lock (_lock)
            {
                var stock = _market.Find(symbol) ?? throw new BadInputException($"There's no stock called {symbol.ToUpper()}.");
                int owned = _market.GetShares(account.UserId, stock.Symbol);
                int shares = IsAllOrMax(amount) ? owned : SharesFromAmount(amount, owned);

                if (owned < 1)
                    throw new BadInputException($"You don't own any {stock.Symbol}.");
                if (shares < 1)
                    throw new BadInputException($"{amount} of your {owned} {stock.Symbol} is less than one share.");
                if (shares > owned)
                    throw new BadInputException($"You only own {owned} shares of {stock.Symbol}.");

                double fill = stock.PreviewTrade(-shares, SpreadFor(account)).Fill;
                double gross = Math.Round(shares * fill, 2);
                double tax = Stock.TaxOn(gross);
                double costOfShares = _market.GetAverageCost(account.UserId, stock.Symbol) * shares;
                _coinService.AddToJackpot(tax, account);
                stock.ApplyTrade(-shares);
                DiscordBot.Models.Money.Credit(_coinService.GetAll(), account, gross - tax); //sale money pays any debt first, into the jackpot
                _market.AddShares(account.UserId, stock.Symbol, -shares);
                double profit = gross - tax - costOfShares;
                var stats = account.Stats;
                stats.StockSells++;
                stats.SharesSold += shares;
                stats.StockSaleProceeds += gross;
                stats.SellTaxPaid += tax;
                stats.StockRealizedProfit += profit;
                stats.BestStockSale = Math.Max(stats.BestStockSale, profit);
                stats.WorstStockSale = Math.Min(stats.WorstStockSale, profit);
                Save();
                return PersistAccount(account, (stock, shares, gross, tax));
            }
        }

        /// <summary>The spread a player pays on buys and sells.</summary>
        private static double SpreadFor(CoinAccount account) => Stock.Spread;

        /// <summary>Sells borrowed shares. The sale value is locked from cash as margin, and the sale tax goes to the jackpot.</summary>
        public (Stock Stock, int Shares, double Margin, double Tax) Short(CoinAccount account, string symbol, string amount)
        {
            lock (_lock)
            {
                var stock = _market.Find(symbol) ?? throw new BadInputException($"There's no stock called {symbol.ToUpper()}.");
                if (stock.Role != StockRole.Normal)
                    throw new BadInputException($"{stock.Symbol} is a safe haven. You can only short ordinary stocks and crypto.");
                if (_coinService.GetAll().MarketPhase == CrisisPhase.Decline)
                    throw new BadInputException("The market is crashing: nobody will lend you shares to short until the fall is over.");
                if (stock.IsCollapsing)
                    throw new BadInputException($"{stock.Symbol} is collapsing: nobody will lend you shares of it.");
                int room = Math.Min(int.MaxValue - (_market.GetShort(account.UserId, stock.Symbol)?.Shares ?? 0), stock.MaxShortTradeShares);
                if (room < 1) throw StockMarket.TooManyShares(stock.Symbol);
                bool isPercent = TryParsePercent(amount, out double share);
                int shares = isPercent ? stock.MaxShortableShares(account.NetWorth * share, room)
                    : amount.Equals("max", StringComparison.OrdinalIgnoreCase) ? stock.MaxShortableShares(account.NetWorth, room)
                    : ParseShares(amount);
                if (shares > room)
                    throw new BadInputException($"You can short at most {room:N0} shares of {stock.Symbol} at once: more would crash the price below what you could ever buy them back for.");

                if (shares < 1)
                    throw new BadInputException($"You can't afford the margin for even one share of {stock.Symbol} (${Stock.FormatPrice(stock.Price)}){(isPercent ? $" with {amount} of your cash" : "")}.");

                double fill = stock.PreviewTrade(-shares).Fill;
                double margin = Math.Round(shares * fill, 2);
                double tax = Stock.TaxOn(margin);
                if (margin + tax > account.NetWorth)
                    throw new BadInputException($"Shorting {shares} shares of {stock.Symbol} needs ${margin + tax:N2} (margin plus tax) but you only have ${account.NetWorth:N2}.");

                _coinService.AddToJackpot(tax, account);
                stock.ApplyTrade(-shares);
                DiscordBot.Models.Money.Debit(account, margin + tax);
                _market.AddShort(account.UserId, stock.Symbol, shares, fill, margin);
                account.Stats.ShortsOpened++;
                account.Stats.SellTaxPaid += tax;
                Save();
                Challenges.Note(account, ChallengeKind.ShortStock, DateTime.UtcNow, size: margin);
                return PersistAccount(account, (stock, shares, margin, tax));
            }
        }

        /// <summary>Buys back shorted shares. The margin comes back plus the gain, or minus the loss, and never below zero.</summary>
        public (Stock Stock, int Shares, double Returned, double Profit) Cover(CoinAccount account, string symbol, string amount)
        {
            lock (_lock)
            {
                var stock = _market.Find(symbol) ?? throw new BadInputException($"There's no stock called {symbol.ToUpper()}.");
                var position = _market.GetShort(account.UserId, stock.Symbol) ?? throw new BadInputException($"You aren't short any {stock.Symbol}.");
                //buying back on the way down would be a sure win, so a short on a collapsing coin just closes when it is gone
                if (stock.IsCollapsing)
                    throw new BadInputException($"{stock.Symbol} is collapsing. Your short will close at ${Stock.FormatPrice(stock.CollapseStartPrice)}, where it started falling, when the coin is gone.");
                int shares = IsAllOrMax(amount) ? position.Shares : SharesFromAmount(amount, position.Shares);
                if (shares < 1)
                    throw new BadInputException($"{amount} of your {position.Shares} shorted {stock.Symbol} is less than one share.");
                if (shares > position.Shares)
                    throw new BadInputException($"You're only short {position.Shares} shares of {stock.Symbol}.");

                double fill = stock.PreviewTrade(shares).Fill;
                double profit = Math.Round((position.EntryPrice - fill) * shares, 2);
                double released = _market.ReduceShort(account.UserId, stock.Symbol, shares);
                double returned = Math.Max(0, Math.Round(released + profit, 2));

                //buying back moves the price only when the margin pays for it: a short whose buy-back costs more than its margin is
                //simply closed (as at the liquidation price), or a huge cover would push the price up for free
                if (released + profit > 0)
                    stock.ApplyTrade(shares);
                DiscordBot.Models.Money.Credit(_coinService.GetAll(), account, returned);
                account.Stats.ShortsCovered++;
                account.Stats.ShortProfit += returned - released;
                Save();
                return PersistAccount(account, (stock, shares, returned, returned - released));
            }
        }

        private string NamesOfLocked(EventTarget target) =>
            string.Join(", ", _market.Stocks.Where(s => MarketEvents.TargetOf(s) == target).Select(s => s.Symbol).OrderBy(s => s));

        /// <summary>
        /// Puts a market event that just started on the stocks and the house index as one jump (<see cref="MarketEvents.Jump"/>), closes
        /// shorts the move broke and returns the headline to post, or null when none is pending. Called right after the daily property step
        /// that starts events, before anything else is posted, and the headline goes out after, so the news is already in the prices. The
        /// stocks and their stamp are saved first, then the pending jump is cleared in the coin data; a restart between the two sees the stamp
        /// and doesn't jump the stocks twice (the index only moves with the pending jump being cleared). The headline is built from the saved
        /// pending event, so it survives a restart too.
        /// </summary>
        public async Task<string> ApplyPendingEvent()
        {
            string headline;
            lock (_lock)
            {
                var data = _coinService.GetAll();
                if (data.PendingJumpId == 0) return null;
                var ev = MarketEvents.Find(data.PendingJumpId);
                if (ev == null)
                {
                    data.PendingJumpId = 0;
                    headline = null;
                }
                else
                {
                    try
                    {
                        if (_market.LastEventJumpStamp != data.PendingJumpStamp)
                        {
                            MarketEvents.Jump(_market.Stocks, ev, data.PendingJumpSize);
                            _market.LastEventJumpStamp = data.PendingJumpStamp; //in memory first, so a failed save is never followed by a second jump
                            LiquidateBrokenShorts();
                            Save();
                        }
                    }
                    finally
                    {
                        double index = data.PropertyIndex;
                        MarketEvents.JumpIndex(ev, data.PendingJumpSize, ref index);
                        data.PropertyIndex = index;
                        data.PendingJumpId = 0;
                    }
                    headline = MarketEvents.Headline(ev, data.PendingJumpSize, NamesOfLocked);
                }
            }
            await _coinService.Update();
            return headline;
        }

        /// <summary>Whether a sell or cover amount means everything: "all" or "max".</summary>
        private static bool IsAllOrMax(string amount) =>
            amount.Equals("all", StringComparison.OrdinalIgnoreCase) || amount.Equals("max", StringComparison.OrdinalIgnoreCase);

        /// <summary>Closes shorts whose price has doubled, since their loss is the whole margin. Caller holds the lock.</summary>
        private void LiquidateBrokenShorts()
        {
            foreach (var user in _market.Shorts.Keys.ToList())
                foreach (var held in _market.GetShorts(user).ToList())
                {
                    var stock = _market.Find(held.Key);
                    if (stock == null || !held.Value.IsLiquidatedAt(stock.Price)) continue;

                    var position = held.Value;
                    _liquidations.Add(new ShortLiquidation(user, held.Key, position.Shares, position.EntryPrice, position.Margin, stock.Price));
                    _market.ReduceShort(user, held.Key, position.Shares);
                    _market.AddSettledResult(user, $"Short {held.Key} liquidated at ${Stock.FormatPrice(stock.Price)}, margin lost.");
                }
        }

        /// <summary>
        /// Older markets lack base prices (given the default for their symbol) and fair prices. Their quote is the fair price,
        /// because they never had trading impact.
        /// </summary>
        private void FillMissingFields()
        {
            foreach (var stock in _market.Stocks)
            {
                if (stock.BasePrice <= 0)
                    stock.BasePrice = StockMarket.Pool.Select(p => (p.Symbol, p.Price))
                        .Concat(StockMarket.SafeHavens.Select(h => (h.Symbol, h.Price)))
                        .Where(p => p.Symbol == stock.Symbol).Select(p => p.Price).DefaultIfEmpty(stock.Price).First();
                if (stock.FairPrice <= 0)
                    stock.FairPrice = stock.Price;
            }
        }

        /// <summary>
        /// A share of something written like "50%" (or "12.5%"): 0 to 100, as a fraction. False for anything else, and a "%" amount that isn't
        /// a number from above 0 to 100 is a syntax error.
        /// </summary>
        public static bool TryParsePercent(string amount, out double fraction)
        {
            fraction = 0;
            if (amount == null || !amount.EndsWith("%")) return false;
            if (!double.TryParse(amount.TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double percent)
                || double.IsNaN(percent) || percent <= 0 || percent > 100)
                throw new BadSyntaxException();
            fraction = percent / 100;
            return true;
        }

        /// <summary>Shares for an amount of a holding: a whole number, or a percentage of it rounded down (50% of 7 is 3).</summary>
        private static int SharesFromAmount(string amount, int held) =>
            TryParsePercent(amount, out double share) ? (int)Math.Floor(held * share + 1e-9) : ParseShares(amount);

        private static int ParseShares(string amount)
        {
            if (!int.TryParse(amount, out int shares) || shares < 1)
                throw new BadSyntaxException();
            return shares;
        }

        private T PersistAccount<T>(CoinAccount account, T result)
        {
            _coinService.Update(account.UserId, account.NetWorth, account.Name).GetAwaiter().GetResult();
            return result;
        }

        private void Save()
        {
            _fileService.UpdateContent(_fileName, JsonConvert.SerializeObject(_market)).GetAwaiter().GetResult();
        }
    }
}
