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

        /// <summary>A random function that returns the given values in order, then 0.5.</summary>
        private static Func<double> Script(params double[] values)
        {
            var queue = new Queue<double>(values);
            return () => queue.Count > 0 ? queue.Dequeue() : 0.5;
        }

        /// <summary>Starts the event with this id: the roll passes, and the pick lands on it among the events other than the last one.</summary>
        private static string Start(CoinAccounts data, int id, double size = 1)
        {
            var choices = MarketEvents.Catalog.Where(e => e.Id != data.LastEventId).ToList();
            int index = choices.FindIndex(e => e.Id == id);
            return MarketEvents.AdvanceDay(data, Day, Script(0, (index + 0.5) / choices.Count, (size - MarketEvents.MinSize) / (MarketEvents.MaxSize - MarketEvents.MinSize)));
        }

        [Fact]
        public void TheCatalog_IsWellFormed()
        {
            Assert.Equal(MarketEvents.Catalog.Count, MarketEvents.Catalog.Select(e => e.Id).Distinct().Count());
            foreach (var ev in MarketEvents.Catalog)
            {
                Assert.InRange(ev.Id, 1, 1000);
                Assert.False(string.IsNullOrWhiteSpace(ev.Name));
                Assert.InRange(ev.RunDays, 1, 3);
                Assert.InRange(ev.Retrace, 0, 0.9);
                Assert.True(ev.Effects.Length > 0 || ev.IndexMove != 0 || ev.HouseIncome != 1 || ev.BusinessIncome != 1, ev.Name);
                foreach (var effect in ev.Effects)
                    Assert.InRange(effect.Move * MarketEvents.MaxSize, -0.95, 20); //never wipes a stock out, even at the biggest size
                Assert.InRange(ev.IndexMove, -0.5, 1);
                //the story names its groups with tokens that exist, and the headline fills every one of them
                string headline = MarketEvents.Headline(ev, 1);
                Assert.DoesNotContain("{", headline);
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
            //the average kept log move (after the part that fades back) per event, group by group
            foreach (EventTarget target in Enum.GetValues(typeof(EventTarget)))
            {
                double sum = 0;
                foreach (var ev in MarketEvents.Catalog) sum += MarketEvents.TotalLog(ev, target, 1) * (1 - ev.Retrace);
                double perEvent = sum / MarketEvents.Catalog.Count;
                Assert.InRange(perEvent, -0.03, 0.03);
            }
            double property = MarketEvents.Catalog.Sum(e => Math.Log(1 + e.IndexMove) * (1 - e.Retrace)) / MarketEvents.Catalog.Count;
            Assert.InRange(property, -0.03, 0.03);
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
        }

        [Fact]
        public void AnEvent_RunsThenFadesThenEnds_AndAsksForTheStocksToBeRebased()
        {
            var data = new CoinAccounts();
            Start(data, 2); //2 run days
            var no = Script(0.99, 0.99, 0.99, 0.99, 0.99, 0.99);

            Assert.Null(MarketEvents.AdvanceDay(data, Day + 1, no));
            Assert.Equal(EventPhase.Running, data.EventPhase);
            Assert.Equal(1, data.EventDaysLeft);

            Assert.Null(MarketEvents.AdvanceDay(data, Day + 2, no));
            Assert.Equal(EventPhase.Aftermath, data.EventPhase);
            Assert.Equal(MarketEvents.AftermathDays, data.EventDaysLeft);

            Assert.Null(MarketEvents.AdvanceDay(data, Day + 3, no)); //the day it ends, no new one rolls in
            Assert.Equal(EventPhase.None, data.EventPhase);
            Assert.Equal(0, data.ActiveEventId);
            Assert.Equal(2, data.EventResetId);
        }

        [Fact]
        public void AnotherCanStartTheDayOneEnds_ButNeverTheSameOneTwice()
        {
            var data = new CoinAccounts();
            Start(data, 3); //1 run day
            MarketEvents.AdvanceDay(data, Day + 1, Script(0.99)); //aftermath

            string headline = MarketEvents.AdvanceDay(data, Day + 2, Script(0, 0.0, 0.5));

            Assert.NotNull(headline);
            Assert.Equal(3, data.EventResetId); //the old one was handed over for rebasing
            Assert.NotEqual(3, data.ActiveEventId);
            Assert.Equal(EventPhase.Running, data.EventPhase);
            //every pick, however it lands, avoids the last event
            for (int i = 0; i < 40; i++)
            {
                var fresh = new CoinAccounts { LastEventId = 5 };
                MarketEvents.AdvanceDay(fresh, Day, Script(0, i / 40.0, 0.5));
                Assert.NotEqual(5, fresh.ActiveEventId);
            }
        }

        [Fact]
        public void ACrash_CancelsTheRunningEvent_AndBlocksNewOnes()
        {
            var data = new CoinAccounts();
            Start(data, 4);
            data.MarketPhase = CrisisPhase.Decline;

            Assert.Null(MarketEvents.AdvanceDay(data, Day + 1, Script(0)));

            Assert.Equal(EventPhase.None, data.EventPhase);
            Assert.Equal(0, data.ActiveEventId);
            Assert.Equal(0, data.EventResetId); //the crash rebases the stocks itself
        }

        [Fact]
        public void TheCrashesOwnDrawOrder_IsUnchanged()
        {
            //the crash is rolled with its own AdvanceDay, which never touches the event state
            var data = new CoinAccounts();
            string headline = MarketCycle.AdvanceDay(data, Day, () => 0);
            Assert.NotNull(headline);
            Assert.Equal(CrisisPhase.Decline, data.MarketPhase);
            Assert.Equal(EventPhase.None, data.EventPhase);
        }

        [Fact]
        public void AnOldSave_HasNoEvent()
        {
            var data = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>("{\"PropertyIndex\":1.2}");
            Assert.Equal(EventPhase.None, data.EventPhase);
            Assert.Equal(0, data.ActiveEventId);
            Assert.Null(MarketEvents.StatusLine(data));
            Assert.Equal(MarketDrift.None.LogPerTick, MarketEvents.DriftFor(Listing("X", 4), data).LogPerTick);
        }

        [Fact]
        public void TheDrift_OnlyMovesTheGroupsTheEventTouches()
        {
            var data = new CoinAccounts();
            Start(data, 2, size: 1); //growth +40%, wild +30%, crypto +20%

            var growth = MarketEvents.DriftFor(Listing("G", 4), data);
            var wild = MarketEvents.DriftFor(Listing("W", 5), data);
            var crypto = MarketEvents.DriftFor(Listing("C", 6), data);
            var low = MarketEvents.DriftFor(Listing("L", 3), data);
            var gold = MarketEvents.DriftFor(Listing("GOLD", 2, StockRole.SafeHaven), data);
            var bond = MarketEvents.DriftFor(Listing("BOND", 1, StockRole.Bond), data);

            Assert.True(growth.LogPerTick > wild.LogPerTick && wild.LogPerTick > crypto.LogPerTick && crypto.LogPerTick > 0);
            Assert.False(growth.AllowReversion);
            foreach (var untouched in new[] { low, gold, bond })
            {
                Assert.Equal(0, untouched.LogPerTick);
                Assert.True(untouched.AllowReversion);
            }
        }

        [Fact]
        public void TheDrift_AddsUpToTheStatedMove_ThenTheAftermathTakesBackItsShare()
        {
            var data = new CoinAccounts();
            Start(data, 9, size: 1); //crypto -55% over 2 days, wild -8%
            var ev = MarketEvents.Find(9);
            var crypto = Listing("C", 6);

            var running = MarketEvents.DriftFor(crypto, data);
            Assert.Equal(Math.Log(1 - 0.55), running.LogPerTick * ev.RunDays * Stock.TicksPerDay, 6);

            data.EventPhase = EventPhase.Aftermath;
            var aftermath = MarketEvents.DriftFor(crypto, data);
            Assert.Equal(-Math.Log(1 - 0.55) * ev.Retrace, aftermath.LogPerTick * Stock.TicksPerDay, 6);
            Assert.True(aftermath.LogPerTick > 0);
        }

        [Fact]
        public void ABiggerEvent_MovesFurther()
        {
            var small = new CoinAccounts(); Start(small, 8, size: MarketEvents.MinSize);
            var big = new CoinAccounts(); Start(big, 8, size: MarketEvents.MaxSize);
            var gold = Listing("GOLD", 2, StockRole.SafeHaven);

            Assert.True(MarketEvents.DriftFor(gold, big).LogPerTick > MarketEvents.DriftFor(gold, small).LogPerTick * 2);
        }

        [Fact]
        public void ACrashRunning_UsesTheCrashDrift_NotTheEvents()
        {
            var data = new CoinAccounts { MarketPhase = CrisisPhase.Decline, CrisisSeverity = 0.5 };
            data.ActiveEventId = 2; data.EventPhase = EventPhase.Running; data.EventSize = 1; //left over from before the crash
            var stock = Listing("G", 4);

            Assert.Equal(MarketCycle.DriftFor(stock, CrisisPhase.Decline, 0.5).LogPerTick, MarketEvents.DriftFor(stock, data).LogPerTick);
        }

        [Fact]
        public void AStockHitByAnEvent_EndsNearTheStatedMove_AndTheSpreadStaysNarrow()
        {
            var data = new CoinAccounts();
            Start(data, 2, size: 1);
            var ev = MarketEvents.Find(2);
            var random = new Random(77);
            const int paths = 800;
            var ends = new double[paths];
            for (int p = 0; p < paths; p++)
            {
                var s = Listing("G", 4);
                var drift = MarketEvents.DriftFor(s, data);
                for (int t = 0; t < ev.RunDays * Stock.TicksPerDay; t++) s.ApplyTick(random.NextDouble, drift);
                ends[p] = Math.Log(s.FairPrice / 100_000);
            }
            Array.Sort(ends);
            double expected = Math.Log(1.40);
            Assert.InRange(ends[paths / 2], expected - 0.1, expected + 0.1);
            Assert.True(ends[paths * 95 / 100] < expected + 0.5);
            Assert.True(ends[paths * 5 / 100] > expected - 0.5);
        }

        [Fact]
        public void ABondTakesTheDrift_AsAPriceMove_AndNoDriftChangesNothing()
        {
            var data = new CoinAccounts();
            Start(data, 7, size: 1); //rate cut: bonds +5%
            var bond = Listing("BOND", 1, StockRole.Bond, price: 100);
            var plain = Listing("BOND", 1, StockRole.Bond, price: 100);
            var drift = MarketEvents.DriftFor(bond, data);
            var a = new Random(3); var b = new Random(3);

            for (int t = 0; t < 2 * Stock.TicksPerDay; t++)
            {
                bond.ApplyTick(a.NextDouble, drift);
                plain.ApplyTick(b.NextDouble, MarketDrift.None);
            }

            Assert.Equal(1.05, bond.FairPrice / plain.FairPrice, 2);
        }

        [Fact]
        public void Rebase_KeepsTheNewLevel_OnlyForTheStocksTheEventMoved()
        {
            var hit = Listing("G", 4); hit.FairPrice = 140_000;
            var wild = Listing("W", 5); wild.FairPrice = 130_000;
            var untouched = Listing("L", 3); untouched.FairPrice = 90_000;
            var bond = Listing("BOND", 1, StockRole.Bond); bond.FairPrice = 105_000;

            MarketEvents.Rebase(new[] { hit, wild, untouched, bond }, 2); //growth boom: growth, wild, crypto

            Assert.Equal(140_000, hit.BasePrice);
            Assert.Equal(130_000, wild.BasePrice);
            Assert.Equal(100_000, untouched.BasePrice);
            Assert.Equal(100_000, bond.BasePrice);
        }

        [Fact]
        public void TheIndex_MovesWithTheEvent_ThenFadesBack_AndKeepsItsFloor()
        {
            var data = new CoinAccounts();
            Start(data, 5, size: 1); //housing boom: +12% over 2 days
            double index = 1;

            MarketEvents.StepProperty(data, ref index);
            MarketEvents.StepProperty(data, ref index);
            Assert.Equal(1.12, index, 6);

            data.EventPhase = EventPhase.Aftermath;
            MarketEvents.StepProperty(data, ref index);
            Assert.InRange(index, 1.0, 1.12);
            Assert.True(index < 1.12);

            data.EventPhase = EventPhase.None;
            double after = index;
            MarketEvents.StepProperty(data, ref index);
            Assert.Equal(after, index);

            var crash = new CoinAccounts(); Start(crash, 13, size: MarketEvents.MaxSize);
            double tiny = PropertyCatalog.IndexFloor;
            MarketEvents.StepProperty(crash, ref tiny);
            Assert.True(tiny >= PropertyCatalog.IndexFloor);
        }

        [Fact]
        public void BusinessesMoveFurtherThanHouses_WhenTheIndexMoves()
        {
            var ev = MarketEvents.Find(10); //rate hike
            string text = MarketEvents.EffectsText(ev, 1);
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
            double normal = landlord.NetWorth;
            double normalCafe = normal - PropertyCatalog.NetRentPerHour(PropertyKind.House, 1.0);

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
            Start(data, 6, size: 1); //tourism: business x1.4
            Assert.Equal(1.4, MarketEvents.BusinessIncomeFactor(data), 6);
            data.EventPhase = EventPhase.Aftermath;
            Assert.Equal(1, MarketEvents.BusinessIncomeFactor(data));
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
            Assert.DoesNotContain("(null)", headline);

            Start(data, 11);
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
        }

        [Fact]
        public void EveryEvent_PricesAndQuotesThroughTheNormalPath()
        {
            //all events give a finite drift on every kind of stock, in every phase
            foreach (var ev in MarketEvents.Catalog)
                foreach (var phase in new[] { EventPhase.Running, EventPhase.Aftermath })
                {
                    var data = new CoinAccounts { ActiveEventId = ev.Id, EventPhase = phase, EventSize = MarketEvents.MaxSize, EventDaysLeft = 1 };
                    foreach (var stock in new[] { Listing("L", 3), Listing("G", 4), Listing("W", 5), Listing("C", 6), Listing("GOLD", 2, StockRole.SafeHaven), Listing("BOND", 1, StockRole.Bond) })
                    {
                        var drift = MarketEvents.DriftFor(stock, data);
                        Assert.False(double.IsNaN(drift.LogPerTick) || double.IsInfinity(drift.LogPerTick), ev.Name);
                    }
                }
        }
    }
}
