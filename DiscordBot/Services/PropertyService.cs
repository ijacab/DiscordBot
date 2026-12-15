using DiscordBot.Exceptions;
using DiscordBot.Models;
using System;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Services
{
    /// <summary>
    /// Houses and businesses. Bought and sold with cash only, valued on a shared market index, and always rented out for an
    /// hourly income after the agency's cut. Holding costs apply every hour.
    /// </summary>
    public class PropertyService
    {
        private static readonly Random _random = new Random();
        private readonly CoinService _coinService;
        private readonly System.Collections.Generic.List<string> _news = new System.Collections.Generic.List<string>();

        /// <summary>Market headlines since the last call (crash phases starting and ending). Posted by the command manager.</summary>
        public System.Collections.Generic.List<string> TakeNews()
        {
            var news = new System.Collections.Generic.List<string>(_news);
            _news.Clear();
            return news;
        }

        public PropertyService(CoinService coinService)
        {
            _coinService = coinService;
        }

        public async Task<(PropertyHolding Holding, double Cost)> Buy(CoinAccount account, PropertyKind kind)
        {
            if (!PropertyCatalog.TypeOf(kind).Buyable || PropertyCatalog.TypeOf(kind).Kind != kind)
                throw new BadInputException($"{PropertyCatalog.DisplayName(kind)}s aren't sold any more.");
            double index = _coinService.GetAll().PropertyIndex;
            double cost = PropertyCatalog.BuyCost(kind, index);
            if (cost > account.NetWorth)
                throw new BadInputException($"A {PropertyCatalog.DisplayName(kind).ToLower()} costs ${cost:N2} with stamp duty and conveyancing, but you only have ${account.NetWorth:N2}.");

            DiscordBot.Models.Money.Debit(account, cost);
            var holding = new PropertyHolding { Kind = kind, PurchaseCost = cost, PurchasedUtcTicks = DateTime.UtcNow.Ticks };
            account.Properties.Add(holding);
            account.Stats.PropertiesBought++;
            account.Stats.PropertySpent += cost;
            Challenges.Note(account, ChallengeKind.BuyProperty, DateTime.UtcNow, size: cost);
            await _coinService.Update();
            return (holding, cost);
        }

        /// <summary>Sells the <paramref name="number"/>th property (1 is the first) at market value less selling costs.</summary>
        public async Task<(PropertyHolding Holding, double Proceeds)> Sell(CoinAccount account, int number, DateTime? now = null)
        {
            var holding = Get(account, number);

            double proceeds;
            lock (DiscordBot.Models.Money.Sync)
            {
                if (!account.Properties.Remove(holding)) //sold or taken by the lender since it was picked (a double click, the hourly loop)
                    throw new BadInputException("You don't own that property any more.");
                double sale = PropertyCatalog.SaleValue(holding.Kind, _coinService.GetAll().PropertyIndex);
                double toLien = Math.Min(holding.Lien, sale); //the lien is paid off from the sale first, and goes into the jackpot like any debt repayment
                double shortfall = Math.Round(holding.Lien - toLien, 2); //a lien bigger than the sale stays owed: it goes back on the debt
                proceeds = Math.Round(sale - toLien, 2);
                account.Stats.PropertiesSold++;
                account.Stats.PropertySaleProceeds += proceeds;
                if (toLien > 0)
                    _coinService.GetAll().AddDebtRepaymentToJackpot(toLien, account);
                DiscordBot.Models.Money.RestoreDebt(account, shortfall);
                DiscordBot.Models.Money.Credit(_coinService.GetAll(), account, proceeds); //what is left pays any debt first, into the jackpot
            }
            await _coinService.Update();
            return (holding, proceeds);
        }

        /// <summary>Sells the property with this <see cref="PropertyHolding.Id"/>, so a list that has changed since it was shown can't sell the wrong one.</summary>
        public Task<(PropertyHolding Holding, double Proceeds)> SellById(CoinAccount account, string holdingId, DateTime? now = null)
        {
            int index = account.Properties.FindIndex(p => p.Id == holdingId);
            if (index < 0) throw new BadInputException("You don't own that property any more.");
            return Sell(account, index + 1, now);
        }

        /// <summary>
        /// Sells every property, one at a time at market value less selling costs. Returns how many were sold, how many were left
        /// (one that couldn't be sold) and what they brought in.
        /// </summary>
        /// <exception cref="BadInputException">There is no property, or none could be sold.</exception>
        public async Task<(int Sold, int Left, double Proceeds)> SellAll(CoinAccount account, DateTime? now = null)
        {
            if (account.Properties.Count == 0)
                throw new BadInputException("You don't own any property. Buy one with `.buy property house` (`.property` lists them all).");

            int sold = 0, left = 0;
            double total = 0;
            foreach (string id in account.Properties.Select(p => p.Id).ToList())
            {
                try
                {
                    var (_, proceeds) = await SellById(account, id, now);
                    sold++;
                    total += proceeds;
                }
                catch (BadInputException)
                {
                    left++;
                }
            }
            if (sold == 0)
                throw new BadInputException("None of your property could be sold.");
            return (sold, left, total);
        }

        /// <summary>
        /// `.lien N amount`: moves part of the player's debt onto property N as a lien, up to <see cref="PropertyCatalog.LienMaxShare"/> of its sale value.
        /// No cash moves. The lien grows <see cref="PropertyCatalog.LienHourlyInterest"/> an hour instead of the debt's 10%.
        /// </summary>
        public async Task<(PropertyHolding Holding, double Moved)> MoveDebtToLien(CoinAccount account, int number, double amount)
        {
            var holding = Get(account, number);
            double moved;
            lock (DiscordBot.Models.Money.Sync)
            {
                if (!account.Properties.Contains(holding))
                    throw new BadInputException("You don't own that property any more.");
                double room = PropertyCatalog.LienRoom(holding, _coinService.GetAll().PropertyIndex);
                moved = Math.Round(Math.Min(amount, Math.Min(account.Debt, room)), 2);
                if (account.Debt <= 0)
                    throw new BadInputException("You don't owe anything, so there's no debt to move onto a property.");
                if (room < 1)
                    throw new BadInputException($"Your {PropertyCatalog.DisplayName(holding.Kind).ToLower()} can't take any more lien: a lien is at most {PropertyCatalog.LienMaxShare:0%} of what it sells for.");
                if (moved < 1)
                    throw new BadInputException("That's under $1.");
                account.Debt = Math.Round(account.Debt - moved, 2);
                holding.Lien = Math.Round(holding.Lien + moved, 2);
            }
            await _coinService.Update();
            return (holding, moved);
        }

        /// <summary>`.lien pay N amount`: pays a lien down from cash. It goes into the jackpot like any debt repayment.</summary>
        public async Task<(PropertyHolding Holding, double Paid)> PayLien(CoinAccount account, int number, double amount)
        {
            var holding = Get(account, number);
            if (holding.Lien <= 0)
                throw new BadInputException("That property has no lien.");
            double paid;
            lock (DiscordBot.Models.Money.Sync)
            {
                if (!account.Properties.Contains(holding) || holding.Lien <= 0)
                    throw new BadInputException("That property has no lien any more.");
                paid = Math.Round(Math.Min(Math.Min(amount, holding.Lien), Math.Floor(Math.Max(0, account.NetWorth) * 100) / 100), 2);
                if (paid < 0.01)
                    throw new BadInputException($"You've got {DiscordBot.Models.Money.Format(Math.Max(0, account.NetWorth))} in cash.");
                DiscordBot.Models.Money.Debit(account, paid);
                holding.Lien = Math.Round(holding.Lien - paid, 2);
                _coinService.GetAll().AddDebtRepaymentToJackpot(paid, account);
            }
            await _coinService.Update();
            return (holding, paid);
        }

        public PropertyHolding Get(CoinAccount account, int number)
        {
            if (account.Properties.Count == 0)
                throw new BadInputException("You don't own any property. Buy one with `.buy property house` (`.property` lists them all).");
            if (number < 1 || number > account.Properties.Count)
                throw new BadInputException($"Pick a number from 1 to {account.Properties.Count}.");
            return account.Properties[number - 1];
        }

        /// <summary>Called every minute. Steps the market once a UTC day and pays rent for each hour that has passed and holding costs for each day.</summary>
        /// <param name="exposure">The share of player wealth in ordinary stocks and houses (0 to 1), which raises the crash chance. Only asked for on a day a crash could start.</param>
        public Task TickIfDue(Func<double> exposure = null) => TickIfDue(DateTime.UtcNow, Random.Shared.NextDouble, exposure);

        public async Task TickIfDue(DateTime now, Func<double> random, Func<double> exposure = null)
        {
            var data = _coinService.GetAll();
            long today = PropertyMarket.DayNumber(now);
            bool changed = false;

            //apartments were removed; any still held from old saves are bought back
            var boughtBack = BuyBackApartments(data);
            if (boughtBack.Count > 0)
            {
                _news.Add("🏢 Apartments are gone, only houses now. Apartments were bought back at market price: " + string.Join(", ", boughtBack) + ".");
                changed = true;
            }

            if (data.LastPropertyDay != today)
            {
                //the market crisis calendar moves first, so today's step already follows the new phase
                string headline = MarketCycle.AdvanceDay(data, today, random, exposure);
                if (headline != null) _news.Add(headline);

                //then the market event calendar (a crash cancels any running event)
                //(it only starts the event: the stocks and houses jump, and the headline is built, in StockService.ApplyPendingEvent, before anyone sees it)
                MarketEvents.AdvanceDay(data, today, random);

                double index = data.PropertyIndex;
                if (data.MarketPhase != CrisisPhase.None)
                {
                    MarketCycle.StepProperty(ref index, data.MarketPhase, data.CrisisSeverity);
                }
                else
                {
                    int direction = data.PropertyTrendDirection;
                    int daysLeft = PropertyMarket.CutOldTrend(data.PropertyTrendDaysLeft);
                    PropertyMarket.Step(ref index, ref direction, ref daysLeft, random);
                    data.PropertyTrendDirection = direction;
                    data.PropertyTrendDaysLeft = daysLeft;
                }
                data.PropertyIndex = index;
                data.LastPropertyDay = today;
                changed = true;
            }

            long hour = PropertyMarket.HourNumber(now);
            if (data.LastRentHour == 0)
            {
                data.LastRentHour = hour; //nothing to catch up on for a brand new market
                changed = true;
            }
            else
            {
                //one hour at a time, but never more than a week if the bot was down
                long hours = Math.Min(PropertyCatalog.MaxRentCatchUpHours, hour - data.LastRentHour);
                for (long i = 0; i < hours; i++)
                {
                    PayRentOneHour(data);
                    PayHoldingOneHour(data);
                    _news.AddRange(AccrueLiensOneHour(data));
                }
                if (hours > 0)
                {
                    data.LastRentHour = hour;
                    changed = true;
                }
            }

            if (changed) await _coinService.Update();
        }

        /// <summary>Rent for one hour on every property, less the agency's cut, goes to each landlord's cash. Every property is rented out.</summary>
        public static void PayRentOneHour(CoinAccounts data) => PayRentOneHour(data, DateTime.UtcNow);

        public static void PayRentOneHour(CoinAccounts data, DateTime now) => PayRentOneHour(data, now, Random.Shared.NextDouble);

        /// <summary>
        /// As <see cref="PayRentOneHour(CoinAccounts)"/>. A business's
        /// takings swing around their average each hour (<see cref="PropertyCatalog.SwungRent"/>, one <paramref name="random"/> draw each).
        /// </summary>
        public static void PayRentOneHour(CoinAccounts data, DateTime now, Func<double> random)
        {
            double houseFactor = MarketEvents.HouseIncomeFactor(data), businessFactor = MarketEvents.BusinessIncomeFactor(data);
            foreach (var account in data.Accounts.Where(a => a.Properties.Count > 0).ToList())
            {
                foreach (var property in account.Properties)
                {
                    double net = PropertyCatalog.TypeOf(property.Kind).IncomeSwing > 0
                        ? PropertyCatalog.SwungRent(property.Kind, data.PropertyIndex, random())
                        : PropertyCatalog.NetRentPerHour(property.Kind, data.PropertyIndex);
                    //a market event can lift or cut what a house or a business earns
                    net *= PropertyCatalog.TypeOf(property.Kind).IsBusiness ? businessFactor : houseFactor;
                    DiscordBot.Models.Money.Credit(data, account, net);
                    account.Stats.RentEarned += net;
                }
            }
        }

        /// <summary>
        /// Removes every apartment (no longer sold) and pays its owner the full market price, with no selling costs. The money
        /// pays debt first, into the jackpot. Returns one "name $amount" entry per owner paid.
        /// </summary>
        public static System.Collections.Generic.List<string> BuyBackApartments(CoinAccounts data)
        {
            var paid = new System.Collections.Generic.List<string>();
            foreach (var account in data.Accounts)
            {
                var apartments = account.Properties.Where(p => p.Kind == PropertyKind.Apartment).ToList();
                if (apartments.Count == 0) continue;

                double amount = apartments.Sum(p => PropertyCatalog.Price(p.Kind, data.PropertyIndex));
                account.Properties.RemoveAll(p => p.Kind == PropertyKind.Apartment);
                DiscordBot.Models.Money.Credit(data, account, amount);
                paid.Add($"{account.Name} ${Common.Helpers.FormatHelper.GetCommaNumber(amount)}");
            }
            return paid;
        }

        /// <summary>
        /// One hour of interest on every lien. A property whose lien has grown to its whole sale value is taken by the lender: it leaves the
        /// owner's property; the sale value pays the lien and whatever it didn't cover goes back on the owner's debt (a lien is not a way out of
        /// debt), and the news says so. Returns those headlines.
        /// </summary>
        public static System.Collections.Generic.List<string> AccrueLiensOneHour(CoinAccounts data)
        {
            var news = new System.Collections.Generic.List<string>();
            double index = data.PropertyIndex;
            lock (DiscordBot.Models.Money.Sync)
            {
                foreach (var account in data.Accounts.Where(a => a.Properties.Any(p => p.Lien > 0)))
                {
                    foreach (var holding in account.Properties.Where(p => p.Lien > 0).ToList())
                    {
                        holding.Lien = Math.Round(holding.Lien * (1 + PropertyCatalog.LienHourlyInterest), 2);
                        double sale = PropertyCatalog.SaleValue(holding.Kind, index);
                        if (holding.Lien >= sale)
                        {
                            account.Properties.Remove(holding);
                            double shortfall = Math.Round(holding.Lien - sale, 2);
                            DiscordBot.Models.Money.RestoreDebt(account, shortfall);
                            data.AddDebtRepaymentToJackpot(sale, account);
                            news.Add($"🏦 {Discord.Format.Sanitize(account.Name)}'s {PropertyCatalog.DisplayName(holding.Kind).ToLower()} was taken by the lender: its ${Common.Helpers.FormatHelper.GetCommaNumber(holding.Lien)} lien had outgrown what it sells for" + (shortfall > 0 ? $", and the ${Common.Helpers.FormatHelper.GetCommaNumber(shortfall)} left over is back on their debt." : "."));
                        }
                    }
                }
            }
            return news;
        }

        /// <summary>One hour of holding costs (rates and maintenance) comes out of cash.</summary>
        public static void PayHoldingOneHour(CoinAccounts data)
        {
            double index = data.PropertyIndex;
            foreach (var account in data.Accounts.Where(a => a.Properties.Count > 0))
            {
                double cost = account.Properties.Sum(p => PropertyCatalog.HourlyHoldingCost(p.Kind, index));
                Money.Charge(account, cost); //cash first; what cash can't cover goes on their debt, so cash never goes negative
                account.Stats.HoldingCostsPaid += cost;
            }
        }
    }
}
