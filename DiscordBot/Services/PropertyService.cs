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
            await _coinService.Update();
            return (holding, cost);
        }

        /// <summary>Sells the <paramref name="number"/>th property (1 is the first) at market value less selling costs.</summary>
        /// <exception cref="BadInputException">Squatters are in it (see <see cref="SquatIn"/>): it can't be sold until they leave.</exception>
        public async Task<(PropertyHolding Holding, double Proceeds)> Sell(CoinAccount account, int number, DateTime? now = null)
        {
            var holding = Get(account, number);
            var squat = SquatIn(account, holding, now ?? DateTime.UtcNow);
            if (squat != null)
            {
                //otherwise the owner could sell it to shake the squatters off, and the squat would be wasted
                long leaves = new DateTime(squat.ExpiresAtTicks, DateTimeKind.Utc).Subtract(DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerSecond;
                throw new BadInputException($"Squatters are living in your {PropertyCatalog.DisplayName(holding.Kind).ToLower()}, so you can't sell it until they leave <t:{leaves}:R>.");
            }

            double index = _coinService.GetAll().PropertyIndex;
            double proceeds = PropertyCatalog.SaleValue(holding.Kind, index);

            account.Properties.Remove(holding);
            account.Stats.PropertiesSold++;
            account.Stats.PropertySaleProceeds += proceeds;
            DiscordBot.Models.Money.Credit(_coinService.GetAll(), account, proceeds); //sale money pays any debt first, into the jackpot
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
        /// Sells every property that can be sold, one at a time at market value less selling costs. A property with squatters in it
        /// is left (<see cref="SquatIn"/>). Returns how many were sold, how many were left and what they brought in.
        /// </summary>
        /// <exception cref="BadInputException">There is no property, or squatters are in every one.</exception>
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
                    left++; //squatters are living in it
                }
            }
            if (sold == 0)
                throw new BadInputException("Squatters are living in every property you own, so none of them can be sold until they leave.");
            return (sold, left, total);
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
        /// <param name="namesOf">The live symbols in a market event group, for its headline.</param>
        public Task TickIfDue(Func<double> exposure = null, Func<EventTarget, string> namesOf = null) => TickIfDue(DateTime.UtcNow, Random.Shared.NextDouble, exposure, namesOf);

        public async Task TickIfDue(DateTime now, Func<double> random, Func<double> exposure = null, Func<EventTarget, string> namesOf = null)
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
                string eventHeadline = MarketEvents.AdvanceDay(data, today, random, namesOf);
                if (eventHeadline != null) _news.Add(eventHeadline);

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
                if (eventHeadline != null) MarketEvents.JumpIndex(data, ref index); //house prices take the event's move the day it starts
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
        /// As <see cref="PayRentOneHour(CoinAccounts)"/>. A property with squatters in pays its rent to the squatter instead. A business's
        /// takings swing around their average each hour (<see cref="PropertyCatalog.SwungRent"/>, one <paramref name="random"/> draw each).
        /// </summary>
        public static void PayRentOneHour(CoinAccounts data, DateTime now, Func<double> random)
        {
            double houseFactor = MarketEvents.HouseIncomeFactor(data), businessFactor = MarketEvents.BusinessIncomeFactor(data);
            foreach (var account in data.Accounts.Where(a => a.Properties.Count > 0).ToList())
            {
                var squats = account.Running(PowerUpIds.Squatted, now).OrderBy(s => s.ExpiresAtTicks).ToList();
                foreach (var property in account.Properties)
                {
                    double net = PropertyCatalog.TypeOf(property.Kind).IncomeSwing > 0
                        ? PropertyCatalog.SwungRent(property.Kind, data.PropertyIndex, random())
                        : PropertyCatalog.NetRentPerHour(property.Kind, data.PropertyIndex);
                    //a market event can lift or cut what a house or a business earns
                    net *= PropertyCatalog.TypeOf(property.Kind).IsBusiness ? businessFactor : houseFactor;
                    var squat = squats.FirstOrDefault(s => SquattedPropertyId(account, s) == property.Id);
                    var squatter = squat == null ? null : data.Accounts.FirstOrDefault(a => a.UserId == squat.BeneficiaryUserId);
                    DiscordBot.Models.Money.Credit(data, squatter ?? account, net);
                    (squatter ?? account).Stats.RentEarned += net;
                }
            }
        }

        /// <summary>The squat running in this property (the one that ends last), or null. A squatted property can't be sold.</summary>
        public static ActivePowerUp SquatIn(CoinAccount landlord, PropertyHolding holding, DateTime now) =>
            landlord.Running(PowerUpIds.Squatted, now)
                .Where(s => SquattedPropertyId(landlord, s) == holding.Id)
                .OrderByDescending(s => s.ExpiresAtTicks)
                .FirstOrDefault();

        /// <summary>The property a squat is in. Squats saved before they named one are in the first property.</summary>
        public static string SquattedPropertyId(CoinAccount landlord, ActivePowerUp squat) =>
            squat.PropertyId ?? landlord.Properties.FirstOrDefault()?.Id;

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
