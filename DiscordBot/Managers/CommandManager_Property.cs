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
    /// <summary>Property and debt commands: `.property`, `.buy property`, `.sell property` (the old `.buyproperty` and `.sellproperty` still work), `.autosell`.</summary>
    public partial class CommandManager
    {

        private async Task Property(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            var data = _coinService.GetAll();
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            double index = data.PropertyIndex;

            string output = $"The market is {(data.PropertyTrendDirection > 0 ? "rising" : "falling")}. Prices drift about 2% a day in booms and busts of 4 to 8 days, " +
                "with a random move on top each day that can be 10% to 30% or more on a shock day.\n" +
                MarketCycle.RiskLine(data, _stockService.RiskyAssetShare(), PropertyMarket.DayNumber(DateTime.UtcNow)) + "\n" +
                (MarketEvents.StatusLine(data) is string running ? running + "\n" : "") + "\n";
            output += "**For sale** (price · rent or takings an hour after costs · security)\n";
            foreach (var type in PropertyCatalog.Buyable)
                output += $"{type.Emoji} **{type.Name}** `{type.Words[0]}`: ${FormatHelper.GetCommaNumber(Math.Round(PropertyCatalog.Price(type.Kind, index)))} · " +
                    $"${FormatHelper.GetCommaNumber(Math.Round(PropertyCatalog.ProfitPerHour(type.Kind, index)))}/h{(type.IsBusiness ? " (swings)" : "")} · 🔒{type.Security:0}\n";

            output += "\n**Your property**\n";
            if (account.Properties.Count == 0)
                output += "None yet. Buy with `.buy property house` or `.buy business cafe`, or pick from the menu.\n";
            for (int i = 0; i < account.Properties.Count && i < MaxPropertyLines; i++)
            {
                var property = account.Properties[i];
                output += $"{i + 1}. {PropertyCatalog.Label(property.Kind)} · worth ${FormatHelper.GetCommaNumber(PropertyCatalog.SaleValue(property.Kind, index))} · " +
                    $"about ${FormatHelper.GetCommaNumber(PropertyCatalog.ProfitPerHour(property.Kind, index))} an hour after costs" +
                    (property.Lien > 0 ? $" · 🏦 lien ${FormatHelper.GetCommaNumber(property.Lien)}" : "") + "\n";
            }
            if (account.Properties.Count > MaxPropertyLines)
                output += $"…and {account.Properties.Count - MaxPropertyLines} more.\n";

            output += $"\nRent is paid hourly after a {PropertyCatalog.AgencyFeeRate:0%} agency fee and {PropertyCatalog.VacancyRate:0%} vacancy. Upkeep comes out with it ({PropertyCatalog.HoldingCostPerHour:0.##%} of value an hour for houses, {PropertyCatalog.BusinessHoldingCostPerHour:0.##%} for businesses).\n\n" +
                $"Businesses earn more, but takings swing {PropertyCatalog.BusinessIncomeSwing:0%} either way each hour and prices boom and crash harder.\n\n" +
                $"Buying costs {PropertyCatalog.StampDutyRate:0.#%} stamp duty; selling costs {PropertyCatalog.SellingCostRate:0.#%}. `.sell property N` sells, `.stocksp` graphs prices.";
            await message.Channel.SendMessageAsync(embed: DiscordHelper.GetEmbedBuilder("Property", output).Build(), components: PropertyBuyButton(index));
        }

        /// <summary>
        /// `.stocksp [kind] [window]`: the property price graphs. Alone: houses and businesses as % change in one image, and every kind's price and change.
        /// With a kind (`mansion`, `cafe`): that kind's price in dollars. A window like `48h` or `7d` limits it to the latest stretch.
        /// </summary>
        private async Task PropertyGraphs(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count > 2) throw new BadSyntaxException();
            TimeSpan? window = null;
            PropertyType type = null;
            foreach (var arg in args.ToList())
            {
                if (Common.Helpers.DurationParser.TryParse(arg, out TimeSpan parsed) && window == null) window = parsed;
                else if (type == null && PropertyCatalog.Find(arg) is PropertyType found) type = found;
                else throw new BadSyntaxException();
            }

            var data = _coinService.GetAll();
            var series = PropertyChartCard.IndexSeries(data.PropertyIndexHistory, data.PropertyIndex, window);
            if (series.Count < 2)
            {
                await message.SendRichEmbedMessage("Property prices", "Not enough price history yet: prices are sampled once an hour, and history starts fresh each season. Check back in an hour or so. `.property` shows today's prices.");
                return;
            }

            string span = StockChart.FormatSpan(series.Count, PropertyChartCard.Step);
            string note = window.HasValue && window.Value.Ticks / PropertyChartCard.Step.Ticks + 1 > series.Count ? $" (only {span} of history so far)" : "";
            string market = $"The market is {(data.PropertyTrendDirection > 0 ? "rising" : "falling")}." + (MarketEvents.StatusLine(data) is string running ? " " + running : "");
            string footer = "*Each point is one hour, newest on the right. Prices step once a day and jump with market events; businesses move as the index to the power of " + PropertyCatalog.BusinessVolatility + ". `.stocksp cafe 7d` graphs one kind.*";

            if (type == null)
            {
                string text = $"{PropertyChartCard.Lines(series)}\n\n{market}\nLast {span}{note}. {footer}";
                using var overview = new MemoryStream(PropertyChartCard.OverviewPng(series));
                await message.Channel.SendFileAsync(overview, "property.png", embed: DiscordHelper.GetEmbedBuilder("Property prices", text).WithImageUrl("attachment://property.png").Build());
                return;
            }

            var prices = PropertyChartCard.Prices(type.Kind, series);
            double change = PropertyChartCard.ChangeOf(prices);
            string detail = $"{type.Emoji} **{type.Name}** ${Common.Helpers.FormatHelper.GetCommaNumber(Math.Round(prices[prices.Count - 1]))} now · " +
                $"{change:+0.00;-0.00;0.00}% over the last {span}{note} | low ${Common.Helpers.FormatHelper.GetCommaNumber(Math.Round(prices.Min()))} | high ${Common.Helpers.FormatHelper.GetCommaNumber(Math.Round(prices.Max()))}\n" +
                $"{market}\n{footer}";
            using var chart = new MemoryStream(PropertyChartCard.KindPng(type.Kind, series));
            await message.Channel.SendFileAsync(chart, "property.png", embed: DiscordHelper.GetEmbedBuilder($"{type.Name} price history", detail).WithImageUrl("attachment://property.png").Build());
        }

        /// <summary>How many of a player's properties `.property` lists before "and N more".</summary>
        private const int MaxPropertyLines = 15;

        /// <summary>`.buy property [kind]` / `.buy business kind` / `.buy house`: no kind buys a house, as it always did.</summary>
        private async Task BuyProperty(DiscordSocketClient client, SocketMessage message, List<string> args, bool business = false)
        {
            if (args.Count >= 1 && args[0].StartsWith("ap", StringComparison.OrdinalIgnoreCase))
                throw new BadInputException("Apartments are gone. `.property` lists what's for sale.");
            //"food truck" and "luxury home" are two words; Find ignores spaces
            var type = args.Count == 0 ? (business ? null : PropertyCatalog.TypeOf(PropertyKind.House)) : PropertyCatalog.Find(string.Join("", args));
            if (type != null && business && !type.IsBusiness)
                throw new BadInputException($"A {type.Name.ToLower()} isn't a business. `.buy property {type.Words[0]}` buys one.");
            if (type == null)
                throw new BadInputException("Buy what? " + string.Join(", ", PropertyCatalog.Buyable.Select(t => $"`{t.Words[0]}`")) + ", like `.buy property mansion` or `.buy business cafe`.");
            await message.Channel.SendMessageAsync(await BuyPropertyText(message.Author.Id, message.Author.Username, message.Author.Mention, type.Kind),
                components: PropertyBuyButton(_coinService.GetAll().PropertyIndex));
        }

        /// <summary>Buys a property for a player and returns the public line, for `.buy property` and the buy menu.</summary>
        private async Task<string> BuyPropertyText(ulong userId, string username, string mention, PropertyKind kind = PropertyKind.House)
        {
            EnsureNotBetting(userId, "buying or selling property");
            CoinAccount account = await _coinService.Get(userId, username);
            double price = PropertyCatalog.Price(kind, _coinService.GetAll().PropertyIndex);
            var (_, cost) = await _propertyService.Buy(account, kind);
            return $"{mention} bought a {PropertyCatalog.Label(kind).ToLower()} for ${FormatHelper.GetCommaNumber(price)}, " +
                $"${FormatHelper.GetCommaNumber(cost - price)} stamp duty and conveyancing included in ${FormatHelper.GetCommaNumber(cost)} total. " +
                $"Cash is now ${FormatHelper.GetCommaNumber(account.NetWorth)}. {(PropertyCatalog.TypeOf(kind).IsBusiness ? "It's open for business" : "It's rented out")} straight away, and money comes in every hour.";
        }

        private async Task SellProperty(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            bool all = args.Count == 1 && (args[0].Equals("all", StringComparison.OrdinalIgnoreCase) || args[0].Equals("max", StringComparison.OrdinalIgnoreCase));
            if (args.Count > 1 || (args.Count == 1 && !all && !int.TryParse(args[0], out _))) throw new BadSyntaxException();
            EnsureNotBetting(message.Author.Id, "buying or selling property");
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            if (all)
            {
                await message.Channel.SendMessageAsync(await SellAllPropertyText(message.Author.Mention, account));
                return;
            }
            //with one property there's no need to say which
            int number = args.Count == 1 ? int.Parse(args[0]) : account.Properties.Count == 1 ? 1
                : throw new BadInputException("Which one? `.sell property 1` (the numbers are on `.property`), or `.sell property all`.");
            var (holding, proceeds) = await _propertyService.Sell(account, number);
            await message.Channel.SendMessageAsync(SoldPropertyText(message.Author.Mention, account, holding, proceeds));
        }

        /// <summary>`.sell property all`: sells every property and says what it all came to.</summary>
        private async Task<string> SellAllPropertyText(string mention, CoinAccount account)
        {
            var (sold, stuck, total) = await _propertyService.SellAll(account);
            string left = stuck == 0 ? "" : $" {stuck} couldn't be sold, so you still own {(stuck == 1 ? "it" : "them")}.";
            return $"{mention} sold {sold} {(sold == 1 ? "property" : "properties")} for ${FormatHelper.GetCommaNumber(total)} in all, after agent commission and marketing. " +
                $"Cash is now ${FormatHelper.GetCommaNumber(account.NetWorth)}.{left}";
        }

        private string SoldPropertyText(string mention, CoinAccount account, PropertyHolding holding, double proceeds)
        {
            //the sale pays the lien first; a lien bigger than the sale leaves the rest on the debt
            double sale = PropertyCatalog.SaleValue(holding.Kind, _coinService.GetAll().PropertyIndex);
            string lien = holding.Lien <= 0 ? ""
                : holding.Lien > sale ? $", all of it paying its ${FormatHelper.GetCommaNumber(holding.Lien)} lien (the ${FormatHelper.GetCommaNumber(holding.Lien - sale)} it didn't cover is back on your debt)"
                : $" after paying off its ${FormatHelper.GetCommaNumber(holding.Lien)} lien";
            string kept = holding.Lien > sale ? $"nothing is left over{lien}" : $"${FormatHelper.GetCommaNumber(proceeds)} after agent commission and marketing{lien}";
            return $"{mention} sold your {PropertyCatalog.DisplayName(holding.Kind).ToLower()}: {kept}. Cash is now ${FormatHelper.GetCommaNumber(account.NetWorth)}.";
        }

        /// <summary>
        /// `.lien`: your property with its lien and how much more it can take. `.lien N amount|max` moves that much of your debt onto property N
        /// as a lien (no cash moves; it grows 2% an hour instead of 10%), and `.lien pay N amount|max` pays a lien down from cash.
        /// </summary>
        private async Task Lien(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            EnsureNotBetting(message.Author.Id, "borrowing against property");
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            double index = _coinService.GetAll().PropertyIndex;
            if (args.Count == 0)
            {
                await message.Channel.SendMessageAsync(LienText(account, index));
                return;
            }

            bool pay = args[0].Equals("pay", StringComparison.OrdinalIgnoreCase);
            var rest = pay ? args.Skip(1).ToList() : args;
            if (rest.Count > 2 || (rest.Count == 0 && !pay)) throw new BadSyntaxException();

            //`.lien max` and `.lien pay max` (or just `.lien pay`) cover every property
            if (rest.Count == 0 || (rest.Count == 1 && IsMax(rest[0])))
            {
                await message.Channel.SendMessageAsync(pay ? await PayAllLiens(message, account) : await MoveAllDebt(message, account, index));
                return;
            }
            if (!int.TryParse(rest[0].TrimStart('#'), out int number)) throw new BadSyntaxException();
            string amountText = rest.Count == 2 ? rest[1] : "max";
            var holding = _propertyService.Get(account, number);
            string name = PropertyCatalog.DisplayName(holding.Kind).ToLower();
            if (pay)
            {
                if (holding.Lien <= 0) throw new BadInputException($"Your {name} has no lien to pay.");
                if (account.NetWorth < 0.01) throw new BadInputException($"You have no cash to pay the {Money.Format(holding.Lien)} lien with.");
                if (!Money.TryParse(amountText, Math.Min(holding.Lien, account.NetWorth), out double amount))
                    throw new BadInputException("That's not an amount. Try `.lien pay 1 5000` or `.lien pay 1 max`.");
                var (_, paid) = await _propertyService.PayLien(account, number, amount);
                await message.Channel.SendMessageAsync($"🏦 {message.Author.Mention} paid {Money.Format(paid)} off the lien on your {name}. " +
                    (holding.Lien > 0 ? $"It still owes {Money.Format(holding.Lien)}." : "It's clear.") + $" Cash is now {Money.Format(account.NetWorth)}.");
                return;
            }

            EnsureDebtToMove(account);
            double room = PropertyCatalog.LienRoom(holding, index);
            if (room < 1) throw new BadInputException($"Your {name} can't take any more lien: a lien is at most {PropertyCatalog.LienMaxShare:0%} of what it sells for.");
            if (!Money.TryParse(amountText, Math.Min(account.Debt, room), out double move))
                throw new BadInputException("That's not an amount. Try `.lien 1 5000` or `.lien 1 max`.");
            var (_, moved) = await _propertyService.MoveDebtToLien(account, number, move);
            await message.Channel.SendMessageAsync($"🏦 {message.Author.Mention} moved {Money.Format(moved)} of your debt onto your {name} as a lien. " +
                $"It grows {PropertyCatalog.LienHourlyInterest:0%} an hour instead of {CoinAccount.HourlyDebtInterest:0%} and is paid from the sale if you sell. `.lien pay {number}` clears it. You still owe {Money.Format(account.Debt)}.");
        }

        private static bool IsMax(string word) => word.Equals("max", StringComparison.OrdinalIgnoreCase) || word.Equals("all", StringComparison.OrdinalIgnoreCase);

        private static void EnsureDebtToMove(CoinAccount account)
        {
            if (account.Debt < 1) throw new BadInputException("You don't owe anything, so there's no debt to move onto a property. `.lien pay max` pays liens off.");
        }

        /// <summary>`.lien pay max`: as much of every lien as the cash covers, the biggest first.</summary>
        private async Task<string> PayAllLiens(SocketMessage message, CoinAccount account)
        {
            var owing = account.Properties.Where(p => p.Lien > 0).OrderByDescending(p => p.Lien).ToList();
            if (owing.Count == 0) throw new BadInputException("You don't have any liens to pay.");
            if (account.NetWorth < 0.01) throw new BadInputException($"You have no cash to pay your {Money.Format(owing.Sum(p => p.Lien))} of liens with.");
            double paid = 0;
            foreach (var holding in owing)
            {
                int number = account.Properties.IndexOf(holding) + 1;
                if (number < 1 || account.NetWorth < 0.01) break;
                paid += (await _propertyService.PayLien(account, number, holding.Lien)).Paid;
            }
            double left = account.Properties.Sum(p => p.Lien);
            return $"🏦 {message.Author.Mention} paid {Money.Format(paid)} off your liens. " +
                (left > 0 ? $"{Money.Format(left)} still owed on them." : "They're all clear.") + $" Cash is now {Money.Format(account.NetWorth)}.";
        }

        /// <summary>`.lien max`: as much debt as the properties can take, in order.</summary>
        private async Task<string> MoveAllDebt(SocketMessage message, CoinAccount account, double index)
        {
            EnsureDebtToMove(account);
            if (account.Properties.Count == 0) throw new BadInputException("You don't own any property to put a lien on.");
            double moved = 0;
            for (int number = 1; number <= account.Properties.Count && account.Debt >= 1; number++)
                if (PropertyCatalog.LienRoom(account.Properties[number - 1], index) >= 1)
                    moved += (await _propertyService.MoveDebtToLien(account, number, account.Debt)).Moved;
            if (moved <= 0) throw new BadInputException($"None of your properties can take any more lien: a lien is at most {PropertyCatalog.LienMaxShare:0%} of what a property sells for.");
            return $"🏦 {message.Author.Mention} moved {Money.Format(moved)} of your debt onto your property as liens, growing {PropertyCatalog.LienHourlyInterest:0%} an hour instead of {CoinAccount.HourlyDebtInterest:0%}. " +
                $"You still owe {Money.Format(account.Debt)}. `.lien pay max` pays liens off.";
        }

        private static string LienText(CoinAccount account, double index)
        {
            if (account.Properties.Count == 0)
                return $"You don't own any property. A lien moves your debt onto a property you own, at {PropertyCatalog.LienHourlyInterest:0%} an hour instead of {CoinAccount.HourlyDebtInterest:0%}.";
            var lines = new List<string> { $"🏦 **Liens** · you owe {Money.Format(account.Debt)}. `.lien N amount` moves debt onto property N, `.lien pay N amount` pays it down, `.lien pay max` pays all you can." };
            for (int i = 0; i < account.Properties.Count && i < MaxPropertyLines; i++)
            {
                var p = account.Properties[i];
                lines.Add($"{i + 1}. {PropertyCatalog.Label(p.Kind)} · sells for {Money.Format(PropertyCatalog.SaleValue(p.Kind, index))} · lien {Money.Format(p.Lien)} · room {Money.Format(PropertyCatalog.LienRoom(p, index))}");
            }
            lines.Add($"A lien is at most {PropertyCatalog.LienMaxShare:0%} of what a property sells for and grows {PropertyCatalog.LienHourlyInterest:0%} an hour. Spare cash pays liens down once an hour. If one outgrows the property, the lender takes it.");
            return string.Join("\n", lines);
        }

        /// <summary>`.autosell on|off`: sell stocks and then property automatically to pay off debt.</summary>
        private async Task AutoSell(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            if (args.Count == 1 && (args[0].Equals("on", StringComparison.OrdinalIgnoreCase) || args[0].Equals("off", StringComparison.OrdinalIgnoreCase)))
            {
                account.AutoSellForDebt = args[0].Equals("on", StringComparison.OrdinalIgnoreCase);
                await _coinService.Update();
            }
            else if (args.Count != 0)
                throw new BadSyntaxException();

            await message.Channel.SendMessageAsync(AutoSellText(message.Author.Mention, account), components: AutoSellButton(account));
        }

        private static string AutoSellText(string mention, CoinAccount account)
        {
            string debt = account.Debt > 0 ? $"You owe ${FormatHelper.GetCommaNumber(account.Debt)}." : "You have no debt.";
            string state = account.AutoSellForDebt
                ? "💳 Auto-sell is **on**: while you owe money, your stocks, then shorts and property are sold within a minute to pay it off. `.autosell off` to stop."
                : "💳 Auto-sell is **off**: debt is only paid from spare cash and the sales you make, and it grows 10% every hour (unless you have no cash or assets at all). `.autosell on` to sell assets automatically to pay it off.";
            return $"{mention} {state} {debt}";
        }

        /// <summary>Old .letout / .unlet: every property is rented out automatically now.</summary>
        private async Task RentingIsAutomatic(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            await message.Channel.SendMessageAsync("Every property is rented out automatically now, so there's nothing to switch. See `.property` for your rent.");
        }
    }
}
