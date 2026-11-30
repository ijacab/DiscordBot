using Common.Services;
using DiscordBot;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    public class MarketEventTests
    {
        private const long Day = 20000;

        private static Stock Listing(string symbol, int tier, StockRole role = StockRole.Normal, double price = 100_000) => new Stock
        {
            Symbol = symbol, RiskTier = tier, Role = role, Price = price, PreviousPrice = price, BasePrice = price, FairPrice = price,
        };

        /// <summary>A random function that returns the given values in order. Asking for more than it was given fails the test.</summary>
        private static Func<double> Script(params double[] values)
        {
            var queue = new Queue<double>(values);
            return () => queue.Count > 0 ? queue.Dequeue() : throw new InvalidOperationException("more random draws than expected");
        }

        /// <summary>Starts the event with this id: the roll passes, and the pick lands on it among the events other than the last one.</summary>
        private static string Start(CoinAccounts data, int id, double size = 1, long day = Day)
        {
            var choices = MarketEvents.Catalog.Where(e => e.Id != data.LastEventId).ToList();
            int index = choices.FindIndex(e => e.Id == id);
            return MarketEvents.AdvanceDay(data, day, Script(0, (index + 0.5) / choices.Count, (size - MarketEvents.MinSize) / (MarketEvents.MaxSize - MarketEvents.MinSize)));
        }

        private static List<Stock> Market() => new List<Stock>
        {
            Listing("L", 3), Listing("G", 4), Listing("W", 5), Listing("C", 6),
            Listing("GOLD", 2, StockRole.SafeHaven, 150), Listing("BOND", 1, StockRole.Bond, 100),
        };

        [Fact]
        public void TheCatalog_IsWellFormed()
        {
            Assert.Equal(MarketEvents.Catalog.Count, MarketEvents.Catalog.Select(e => e.Id).Distinct().Count());
            foreach (var ev in MarketEvents.Catalog)
            {
                Assert.InRange(ev.Id, 1, 1000);
                Assert.False(string.IsNullOrWhiteSpace(ev.Name));
                Assert.InRange(ev.RunDays, 1, 3);
                Assert.True(ev.Effects.Length > 0 || ev.IndexMove != 0 || ev.HouseIncome != 1 || ev.BusinessIncome != 1, ev.Name);
                foreach (var effect in ev.Effects)
                    Assert.InRange(effect.Move * MarketEvents.MaxSize, -0.95, 20); //never wipes a stock out, even at the biggest size
                Assert.InRange(ev.IndexMove, -0.5, 1);
                string headline = MarketEvents.Headline(ev, 1);
                Assert.DoesNotContain("{", headline); //every group token in the story is filled in
                Assert.True(headline.Length < 1500, ev.Name);
            }
        }

        [Fact]
        public void TheCatalog_HasGoodAndBadNewsForEveryGroup()
        {
            foreach (EventTarget target in Enum.GetValues(typeof(EventTarget)))
            {
                var moves = MarketEvents.Catalog.SelectMany(e => e.Effects).Where(e => e.Target == target).Select(e => e.Move).ToList();
                Assert.Contains(moves, m => m > 0);
                Assert.Contains(moves, m => m < 0);
            }
        }

        [Fact]
        public void TheCatalog_DoesNotPushAnyGroupSteadilyUpOrDown()
        {
            //the average log move per event, group by group: a season of events has to leave prices where they were, on average
            foreach (EventTarget target in Enum.GetValues(typeof(EventTarget)))
            {
                double perEvent = MarketEvents.Catalog.Sum(ev => MarketEvents.TotalLog(ev, target, 1)) / MarketEvents.Catalog.Count;
                Assert.True(Math.Abs(perEvent) < 0.012, $"{target}: {perEvent:0.0000} a event");
            }
            double property = MarketEvents.Catalog.Sum(e => Math.Log(1 + e.IndexMove)) / MarketEvents.Catalog.Count;
            Assert.True(Math.Abs(property) < 0.012, $"property: {property:0.0000} a event");
        }

        [Fact]
        public void RentAndTakingsChanges_CannotBeFarmedByBuyingAfterTheHeadline()
        {
            //buying costs 4.5% stamp duty and selling 3%: the extra a day of boosted takings pays at the biggest size stays under that
            //the best a business pays an hour per dollar of its price, after vacancy and the agency
            double perHour = PropertyCatalog.Buyable.Where(t => t.IsBusiness).Max(t => PropertyCatalog.NetRentPerHour(t.Kind, 1.0) / PropertyCatalog.Price(t.Kind, 1.0));
            double dayOfTakings = perHour * 24;
            foreach (var ev in MarketEvents.Catalog)
            {
                double extra = Math.Max(ev.BusinessIncome - 1, 0) * (MarketEvents.MaxSize) * dayOfTakings * ev.RunDays;
                Assert.True(extra < PropertyCatalog.StampDutyRate + PropertyCatalog.SellingCostRate, ev.Name);
                double houseExtra = Math.Max(ev.HouseIncome - 1, 0) * MarketEvents.MaxSize * PropertyCatalog.NetRentPerHour(PropertyKind.House, 1.0) / PropertyCatalog.Price(PropertyKind.House, 1.0) * 24 * ev.RunDays;
                Assert.True(houseExtra < PropertyCatalog.StampDutyRate + PropertyCatalog.SellingCostRate, ev.Name);
            }
        }

        [Fact]
        public void AnEvent_StartsOnTheRoll_AndSaysSo()
        {
            var data = new CoinAccounts();

            string headline = Start(data, 2, size: 1);

            Assert.Equal(2, data.ActiveEventId);
            Assert.Equal(2, data.LastEventId);
            Assert.Equal(EventPhase.Running, data.EventPhase);
            Assert.Equal(MarketEvents.Find(2).RunDays, data.EventDaysLeft);
            Assert.InRange(data.EventSize, MarketEvents.MinSize, MarketEvents.MaxSize);
            Assert.Equal(2, data.PendingJumpId); //the stocks are moved before the headline goes out
            Assert.Equal(data.EventSize, data.PendingJumpSize);
            Assert.Contains("growth", headline, StringComparison.OrdinalIgnoreCase);
            Assert.Single(data.RecentEvents);
        }

        [Fact]
        public void NoEvent_WithoutTheRoll()
        {
            var data = new CoinAccounts();

            Assert.Null(MarketEvents.AdvanceDay(data, Day, Script(MarketEvents.DailyChance + 0.01)));

            Assert.Equal(0, data.ActiveEventId);
            Assert.Equal(EventPhase.None, data.EventPhase);
            Assert.Equal(0, data.PendingJumpId);
        }

        [Fact]
        public void AnEvent_RunsItsDays_ThenEnds()
        {
            var data = new CoinAccounts();
            Start(data, 2); //2 run days
            data.PendingJumpId = 0; //applied by the stock service
            var no = Script(0.99, 0.99);

            Assert.Null(MarketEvents.AdvanceDay(data, Day + 1, no)); //the next day it is still on
            Assert.Equal(EventPhase.Running, data.EventPhase);
            Assert.Equal(1, data.EventDaysLeft);

            Assert.Null(MarketEvents.AdvanceDay(data, Day + 2, no)); //over, and the roll for another failed
            Assert.Equal(EventPhase.None, data.EventPhase);
            Assert.Equal(0, data.ActiveEventId);
            Assert.Equal(0, data.PendingJumpId);
        }

        [Fact]
        public void AnotherCanStartTheDayOneEnds_ButNeverTheSameOneTwice()
        {
            var data = new CoinAccounts();
            Start(data, 3); //1 run day

            string headline = MarketEvents.AdvanceDay(data, Day + 1, Script(0, 0.0, 0.5));

            Assert.NotNull(headline);
            Assert.NotEqual(3, data.ActiveEventId);
            Assert.Equal(EventPhase.Running, data.EventPhase);
            for (int i = 0; i < 40; i++)
            {
                var fresh = new CoinAccounts { LastEventId = 5 };
                MarketEvents.AdvanceDay(fresh, Day, Script(0, i / 40.0, 0.5));
                Assert.NotEqual(5, fresh.ActiveEventId);
            }
        }

        [Fact]
        public void TheRate_IsAboutOneEventEveryTwoToThreeDays()
        {
            var random = new Random(11);
            var data = new CoinAccounts();
            int started = 0;
            const int days = 20_000;
            for (int d = 0; d < days; d++)
                if (MarketEvents.AdvanceDay(data, Day + d, random.NextDouble) != null) started++;
            double gap = (double)days / started;
            Assert.InRange(gap, 2.0, 3.2);
        }

        [Fact]
        public void ACrash_CancelsTheRunningEvent_AndBlocksNewOnes()
        {
            var data = new CoinAccounts();
            Start(data, 4);
            data.MarketPhase = CrisisPhase.Decline;

            Assert.Null(MarketEvents.AdvanceDay(data, Day + 1, Script())); //no draws at all during a crash

            Assert.Equal(EventPhase.None, data.EventPhase);
            Assert.Equal(0, data.ActiveEventId);
            Assert.Equal(0, data.PendingJumpId);
            Assert.Equal(1, MarketEvents.BusinessIncomeFactor(data));
        }

        [Fact]
        public void TheCrashesOwnDraws_AreTheSameWithAnEventRunningOrNot()
        {
            int Draws(CoinAccounts data)
            {
                int n = 0;
                MarketCycle.AdvanceDay(data, Day, () => { n++; return 0.5; });
                return n;
            }
            var plain = new CoinAccounts();
            var withEvent = new CoinAccounts();
            Start(withEvent, 2);

            Assert.Equal(Draws(plain), Draws(withEvent)); //the crash's own state machine never sees event state
            Assert.Equal(EventPhase.Running, withEvent.EventPhase);
        }

        [Fact]
        public void AnOldSave_HasNoEvent()
        {
            var data = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>("{\"PropertyIndex\":1.2}");

            Assert.Equal(EventPhase.None, data.EventPhase);
            Assert.Equal(0, data.ActiveEventId);
            Assert.Equal(0, data.PendingJumpId);
            Assert.Equal(1, data.EventSize);
            Assert.NotNull(data.RecentEvents);
            Assert.Empty(data.RecentEvents);
            Assert.Null(MarketEvents.StatusLine(data));
            Assert.Equal(1, MarketEvents.HouseIncomeFactor(data));
        }

        [Fact]
        public void TheJump_OnlyMovesTheGroupsTheEventTouches_AndKeepsTheNewLevel()
        {
            var stocks = Market();
            var ev = MarketEvents.Find(2); //growth +40%, wild +30%, crypto +20%

            MarketEvents.Jump(stocks, ev, 1);

            Assert.Equal(100_000, stocks.Single(s => s.Symbol == "L").FairPrice);
            Assert.Equal(140_000, stocks.Single(s => s.Symbol == "G").FairPrice, 2);
            Assert.Equal(130_000, stocks.Single(s => s.Symbol == "W").FairPrice, 2);
            Assert.Equal(120_000, stocks.Single(s => s.Symbol == "C").FairPrice, 2);
            Assert.Equal(150, stocks.Single(s => s.Symbol == "GOLD").FairPrice);
            Assert.Equal(100, stocks.Single(s => s.Symbol == "BOND").FairPrice);
            //the base moves with the price, or the pull back to the old base would undo the event within the hour
            Assert.Equal(140_000, stocks.Single(s => s.Symbol == "G").BasePrice, 2);
            Assert.Equal(100_000, stocks.Single(s => s.Symbol == "L").BasePrice);
            //the quote follows, and the old one is kept as the previous price
            var g = stocks.Single(s => s.Symbol == "G");
            Assert.Equal(g.FairPrice * (1 + g.Impact), g.Price, 2);
            Assert.Equal(100_000, g.PreviousPrice, 2);
        }

        [Fact]
        public void TheJump_ScalesTheBaseRatherThanOverwritingIt_SoCryptoKeepsItsPull()
        {
            var crypto = Listing("C", 6);
            crypto.FairPrice = 300_000; //a burst has pushed it far above its base
            var ev = MarketEvents.Find(4); //crypto mania +90%

            MarketEvents.Jump(new[] { crypto }, ev, 1);

            Assert.Equal(190_000, crypto.BasePrice, 2); //100,000 x 1.9, not the burst's price
            Assert.Equal(570_000, crypto.FairPrice, 2);
        }

        [Fact]
        public void TheJump_RespectsTheFloor_AndBiggerEventsMoveFurther()
        {
            var crash = Listing("C", 6, price: 0.02);
            MarketEvents.Jump(new[] { crash }, MarketEvents.Find(9), MarketEvents.MaxSize); //crypto ban
            Assert.True(crash.FairPrice >= crash.FloorPrice);

            var small = Listing("GOLD", 2, StockRole.SafeHaven, 150);
            var big = Listing("GOLD", 2, StockRole.SafeHaven, 150);
            MarketEvents.Jump(new[] { small }, MarketEvents.Find(8), MarketEvents.MinSize);
            MarketEvents.Jump(new[] { big }, MarketEvents.Find(8), MarketEvents.MaxSize);
            Assert.True(big.FairPrice - 150 > (small.FairPrice - 150) * 2);
        }

        [Fact]
        public void AfterTheJump_TheStockStaysNearItsNewLevel_NotBackAtTheOldOne()
        {
            var random = new Random(5);
            var ends = new double[200];
            for (int p = 0; p < ends.Length; p++)
            {
                var stock = Listing("G", 4);
                MarketEvents.Jump(new[] { stock }, MarketEvents.Find(2), 1); //+40%
                for (int t = 0; t < 2 * Stock.TicksPerDay; t++) stock.ApplyTick(random.NextDouble);
                ends[p] = stock.FairPrice;
            }
            Array.Sort(ends);
            Assert.InRange(ends[ends.Length / 2], 125_000, 155_000); //still around 140,000 two days later
        }

        [Fact]
        public void TheIndex_JumpsOnTheDayTheEventStarts_AndKeepsItsFloor()
        {
            var data = new CoinAccounts();
            Start(data, 5, size: 1); //housing boom: +12%
            double index = 1;

            MarketEvents.JumpIndex(MarketEvents.Find(data.PendingJumpId), data.PendingJumpSize, ref index);

            Assert.Equal(1.12, index, 6);

            var squeeze = new CoinAccounts();
            Start(squeeze, 13, size: MarketEvents.MaxSize);
            double tiny = PropertyCatalog.IndexFloor;
            MarketEvents.JumpIndex(MarketEvents.Find(squeeze.PendingJumpId), squeeze.PendingJumpSize, ref tiny);
            Assert.True(tiny >= PropertyCatalog.IndexFloor);

            double same = 1.3;
            MarketEvents.JumpIndex(null, 1, ref same);
            Assert.Equal(1.3, same);
        }

        [Fact]
        public void BusinessesMoveFurtherThanHouses_WhenTheIndexMoves()
        {
            string text = MarketEvents.EffectsText(MarketEvents.Find(10), 1); //rate hike
            Assert.Contains("houses -8%", text);
            Assert.Contains("businesses -12%", text);
        }

        [Fact]
        public void AHealthScare_HalvesWhatBusinessesPay_NotHouses()
        {
            var data = new CoinAccounts { PropertyIndex = 1.0 };
            var landlord = new CoinAccount { UserId = 1 };
            landlord.Properties.Add(new PropertyHolding { Kind = PropertyKind.House });
            landlord.Properties.Add(new PropertyHolding { Kind = PropertyKind.Cafe });
            data.Accounts.Add(landlord);
            var now = new DateTime(2026, 11, 12, 12, 0, 0, DateTimeKind.Utc);

            PropertyService.PayRentOneHour(data, now, () => 0.5); //a business's takings swing around their average; 0.5 is the average
            double normalCafe = landlord.NetWorth - PropertyCatalog.NetRentPerHour(PropertyKind.House, 1.0);

            landlord.NetWorth = 0;
            Start(data, 12, size: 1); //health scare: businesses x0.5
            PropertyService.PayRentOneHour(data, now, () => 0.5);

            double house = PropertyCatalog.NetRentPerHour(PropertyKind.House, 1.0);
            Assert.Equal(house + normalCafe * 0.5, landlord.NetWorth, 2);
            Assert.Equal(1, MarketEvents.HouseIncomeFactor(data));
            Assert.Equal(0.5, MarketEvents.BusinessIncomeFactor(data), 6);
        }

        [Fact]
        public void IncomeFactors_AreOnlyActiveWhileTheEventRuns()
        {
            var data = new CoinAccounts();
            Start(data, 6, size: 1); //tourism: business x1.25
            Assert.Equal(1.25, MarketEvents.BusinessIncomeFactor(data), 6);
            data.EventPhase = EventPhase.None;
            Assert.Equal(1, MarketEvents.BusinessIncomeFactor(data));
        }

        [Fact]
        public void TheHeadline_NamesTheLiveSymbols_AndTheStatusLineShowsTheEvent()
        {
            var data = new CoinAccounts();
            var ev = MarketEvents.Find(11); //accounting scandal in growth stocks
            string headline = MarketEvents.Headline(ev, 1, t => t == EventTarget.Growth ? "SAMOA" : null);

            Assert.Contains("growth stocks (SAMOA)", headline);
            Assert.Contains("speculative stocks", headline);
            Assert.Contains("Prices just moved", headline);
            Assert.DoesNotContain("(null)", headline);

            Start(data, 11);
            Assert.Null(MarketEvents.StatusLine(data)); //nobody sees the news before the prices have moved
            data.PendingJumpId = 0;
            string line = MarketEvents.StatusLine(data);
            Assert.Contains("Accounting scandal", line);
            Assert.Contains("growth stocks -", line);
        }

        [Fact]
        public void TheRecentList_KeepsTheLatest_NewestFirst()
        {
            var data = new CoinAccounts();
            for (int i = 0; i < MarketEvents.MaxRecent + 3; i++)
            {
                data.EventPhase = EventPhase.None;
                MarketEvents.AdvanceDay(data, Day + i, Script(0, i / 20.0 + 0.01, 0.5));
            }
            Assert.Equal(MarketEvents.MaxRecent, data.RecentEvents.Count);
            Assert.StartsWith(DateTime.UnixEpoch.AddDays(Day + MarketEvents.MaxRecent + 2).ToString("d MMM"), data.RecentEvents[0]);
        }

        private static (StockService Stocks, CoinService Coins) Services()
        {
            var coins = new CoinService(new Common.Services.LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var stocks = new StockService(new Common.Services.LocalFileService(), coins);
            stocks.ClearAll().Wait();
            var data = coins.GetAll();
            data.Accounts.Clear();
            data.PendingJumpId = 0; data.ActiveEventId = 0; data.EventPhase = EventPhase.None; data.MarketPhase = CrisisPhase.None; data.PropertyIndex = 1;
            data.RecentEvents.Clear();
            return (stocks, coins);
        }

        /// <summary>These tests run against the shared save file, so an event left running there would change other tests' rents.</summary>
        private static void Cleanup(CoinService coins)
        {
            var data = coins.GetAll();
            data.PendingJumpId = 0; data.ActiveEventId = 0; data.EventPhase = EventPhase.None; data.EventDaysLeft = 0; data.PropertyIndex = 1;
            data.RecentEvents.Clear();
            coins.Update().Wait();
        }

        [Fact]
        public async System.Threading.Tasks.Task ApplyPendingEvent_JumpsTheStocksAndHouses_ReturnsTheHeadline_AndOnlyOnce()
        {
            var (stocks, coins) = Services();
            try
            {
                var data = coins.GetAll();
                var market = stocks.GetMarket();
                var growth = market.Stocks.First(s => MarketEvents.TargetOf(s) == EventTarget.Growth);
                double before = growth.FairPrice;
                Start(data, 2, size: 1); //growth boom +40%, but the house index doesn't move
                double index = data.PropertyIndex;

                string headline = await stocks.ApplyPendingEvent();

                Assert.NotNull(headline);
                Assert.Contains(growth.Symbol, headline);
                Assert.Equal(0, data.PendingJumpId);
                Assert.Equal(before * 1.4, growth.FairPrice, 1);
                Assert.Equal(index, data.PropertyIndex);
                Assert.Null(await stocks.ApplyPendingEvent()); //nothing pending any more
                Assert.Equal(before * 1.4, growth.FairPrice, 1);
            }
            finally { Cleanup(coins); }
        }

        [Fact]
        public async System.Threading.Tasks.Task ApplyPendingEvent_MovesTheHouseIndex()
        {
            var (stocks, coins) = Services();
            try
            {
                var data = coins.GetAll();
                Start(data, 5, size: 1); //housing boom +12%

                await stocks.ApplyPendingEvent();

                Assert.Equal(1.12, data.PropertyIndex, 6);
            }
            finally { Cleanup(coins); }
        }

        [Fact]
        public async System.Threading.Tasks.Task ApplyPendingEvent_NeverJumpsTwice_EvenIfThePendingMarkerSurvivesARestart()
        {
            var (stocks, coins) = Services();
            try
            {
                var data = coins.GetAll();
                var crypto = stocks.GetMarket().Stocks.First(s => s.IsCrypto);
                Start(data, 4, size: 1); //crypto mania +90%
                long stamp = data.PendingJumpStamp;
                double size = data.PendingJumpSize;
                double before = crypto.FairPrice;
                await stocks.ApplyPendingEvent();
                double after = crypto.FairPrice;
                Assert.True(after > before * 1.5);

                //the coin data was lost before it saved the cleared marker: the same event is pending again, but the market remembers it
                data.PendingJumpId = 4; data.PendingJumpSize = size; data.PendingJumpStamp = stamp;
                await stocks.ApplyPendingEvent();

                Assert.Equal(after, crypto.FairPrice);
                Assert.Equal(0, data.PendingJumpId);
            }
            finally { Cleanup(coins); }
        }

        [Fact]
        public void TheTimeToMidnight_IsCountedInFiveMinuteTicks()
        {
            Assert.Equal(Stock.TicksPerDay, LeveragePricer.TicksToMidnight(new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc)));
            Assert.Equal(1, LeveragePricer.TicksToMidnight(new DateTime(2026, 11, 29, 23, 57, 0, DateTimeKind.Utc)));
            Assert.Equal(12, LeveragePricer.TicksToMidnight(new DateTime(2026, 11, 29, 23, 0, 0, DateTimeKind.Utc)));
        }

        [Theory]
        [InlineData(3, true, 10)]
        [InlineData(4, false, 10)]
        [InlineData(6, true, 5)]
        public void ABetAcrossMidnight_StillKeepsTheHousesEdge_WithEventsInTheQuote(int tier, bool isCall, int leverage)
        {
            //the quote averages over a possible jump at midnight; an independent run with real random events must pay back about 95% of what's paid
            var stock = Listing("X", tier);
            int ticks = Stock.TicksPerDay; //24h
            int toMidnight = 100;
            double expected = LeveragePricer.ExpectedMultiple(stock, isCall, leverage, ticks, MarketDrift.None, toMidnight);
            double riding = LeverageRules.RidingShare(expected);

            double independent = LeveragePricer.Simulate(stock, isCall, leverage, ticks, MarketDrift.None, 40_000, seed: 424_242, toMidnight);

            Assert.InRange(riding * independent, LeverageRules.HouseReturn - 0.02, LeverageRules.HouseReturn + 0.02);
        }
    }
}
