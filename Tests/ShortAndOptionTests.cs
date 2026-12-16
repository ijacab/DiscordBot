using Common.Helpers;
using DiscordBot.Models;
using DiscordBot.Services;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Tests
{
    public class ShortAndOptionTests
    {
        private static Func<double> Rolls(params double[] values)
        {
            int next = 0;
            return () => values[next++]; //throws if the stock draws more numbers than expected
        }

        private static Stock Coin(double price = 100) =>
            new Stock { Symbol = "COIN", RiskTier = Stock.CryptoTier, Price = price, FairPrice = price, PreviousPrice = price, BasePrice = price, SharesOutstanding = Stock.CryptoSharesOutstanding };

        private static Stock Normal(int tier = 3, double price = 100) =>
            new Stock { Symbol = "NRM", RiskTier = tier, Price = price, FairPrice = price, PreviousPrice = price, BasePrice = price };

        // ---- crypto

        [Fact]
        public void Crypto_MoonIsAStreakOfBigRisesThatEndsWithNoRecovery()
        {
            var coin = Coin();
            coin.BasePrice = 100;
            //noise, event (moon), length (the shortest), first step (smallest)
            coin.ApplyTick(Rolls(0.5, 0.03, 0.0, 0.0));
            Assert.Equal(Stock.CryptoStreakMinTicks - 1, coin.MomentumTicks);
            Assert.InRange(coin.FairPrice, 100 * Math.Exp(Stock.CryptoStepMin) - 0.1, 100 * Math.Exp(Stock.CryptoStepMin) + 0.1);

            double before = coin.FairPrice;
            coin.ApplyTick(Rolls(0.5, 0.0)); //noise, step: only these are drawn mid streak
            Assert.True(coin.FairPrice >= before * Math.Exp(Stock.CryptoStepMin) - 0.01);
            for (int i = 2; i < Stock.CryptoStreakMinTicks; i++) coin.ApplyTick(Rolls(0.5, 0.0));
            Assert.Equal(0, coin.MomentumTicks);
            Assert.Equal(0, coin.CrashRecoveryTicks);
        }

        [Fact]
        public void Crypto_CrashIsAStreakOfBigDropsThenStartsTheRecovery()
        {
            var coin = Coin();
            coin.BasePrice = 100;
            //noise, event (crash), length (the shortest), first step (biggest)
            coin.ApplyTick(Rolls(0.5, 0.0, 0.0, 0.999999));
            Assert.Equal(-(Stock.CryptoStreakMinTicks - 1), coin.MomentumTicks);
            Assert.InRange(coin.FairPrice, 100 * Math.Exp(-Stock.CryptoStepMax) - 0.2, 100 * Math.Exp(-Stock.CryptoStepMax) + 0.2);

            for (int i = 1; i < Stock.CryptoStreakMinTicks; i++) coin.ApplyTick(Rolls(0.5, 0.999999));
            Assert.Equal(0, coin.MomentumTicks);
            Assert.Equal(Stock.CryptoRecoveryTicks, coin.CrashRecoveryTicks);
            Assert.InRange(coin.FairPrice, 100 * Math.Exp(-Stock.CryptoStepMax * Stock.CryptoStreakMinTicks) - 0.5, 100 * Math.Exp(-Stock.CryptoStepMax * Stock.CryptoStreakMinTicks) + 0.5);
        }

        [Fact]
        public void Crypto_StreakLengthRunsFromNineToTwentyFourTicks()
        {
            foreach (var (roll, expected) in new[] { (0.0, Stock.CryptoStreakMinTicks), (0.999999, Stock.CryptoStreakMaxTicks) })
            {
                var coin = Coin();
                coin.ApplyTick(Rolls(0.5, 0.03, roll, 0.0));
                Assert.Equal(expected - 1, coin.MomentumTicks);
            }
        }

        [Fact]
        public void Crypto_TheBottomHoldsStillAndTheReboundBeginsLater()
        {
            var coin = Coin(30);
            coin.BasePrice = 100;
            coin.CrashRecoveryTicks = Stock.CryptoRecoveryTicks;

            coin.ApplyTick(Rolls(0.5)); //only the noise is drawn: no event roll while recovering
            Assert.Equal(30, coin.FairPrice, 2); //bottom: no pull up
            Assert.Equal(Stock.CryptoRecoveryTicks - 1, coin.CrashRecoveryTicks);

            coin.CrashRecoveryTicks = Stock.CryptoReboundTicks;
            coin.ApplyTick(Rolls(0.5));
            Assert.True(coin.FairPrice > 30); //rebound: pulled up
        }

        [Fact]
        public void Crypto_ReboundBringsACrashedCoinBackNearItsLaunchPrice()
        {
            var coin = Coin(30);
            coin.BasePrice = 100;
            coin.CrashRecoveryTicks = Stock.CryptoRecoveryTicks;

            for (int i = 0; i < Stock.CryptoRecoveryTicks; i++)
                coin.ApplyTick(Rolls(0.5)); //no noise at all, so this is the pull alone

            Assert.Equal(0, coin.CrashRecoveryTicks);
            Assert.True(coin.FairPrice >= 80, $"only recovered to {coin.FairPrice}");
        }

        [Fact]
        public void Crypto_ReboundWithRandomNoiseStillRecoversOnAverage()
        {
            double total = 0;
            const int runs = 200;
            for (int seed = 0; seed < runs; seed++)
            {
                var coin = Coin(30);
                coin.BasePrice = 100;
                coin.CrashRecoveryTicks = Stock.CryptoRecoveryTicks;
                var random = new Random(seed);
                //recovery ticks draw the noise only, so a plain random source is enough
                for (int i = 0; i < Stock.CryptoRecoveryTicks; i++)
                    coin.ApplyTick(random.NextDouble);
                total += coin.FairPrice;
            }

            Assert.True(total / runs > 75, $"average recovered price was only {total / runs}");
        }

        [Fact]
        public void Crypto_NeverFallsBelowTheMinimumPrice()
        {
            var coin = Coin(1.5);
            coin.ApplyTick(Rolls(0.5, 0.0, 0.0, 0.999999)); //crash step
            Assert.True(coin.Price >= Stock.MinPrice);
        }

        [Fact]
        public void Crypto_OverAWeekItMoonsAndCrashesButIsNotStuckAtTheBottom()
        {
            var coin = Coin(50);
            var random = new Random(1);
            int ticks = 3000, atFloor = 0;
            double high = coin.FairPrice, low = coin.FairPrice;
            for (int i = 0; i < ticks; i++)
            {
                coin.ApplyTick(random.NextDouble);
                high = Math.Max(high, coin.FairPrice);
                low = Math.Min(low, coin.FairPrice);
                if (coin.FairPrice <= Stock.MinPrice + 0.01) atFloor++;
            }

            Assert.True(high > 2 * coin.BasePrice, $"never mooned, high {high}");
            Assert.True(low < 0.4 * coin.BasePrice, $"never crashed, low {low}");
            Assert.True(atFloor < ticks * 0.15, $"stuck at the floor for {atFloor} of {ticks} ticks");
        }

        [Fact]
        public void Crypto_IsWilderThanEveryOtherTier()
        {
            Assert.Equal(Stock.CryptoTier, Stock.MaxTier);
            Assert.True(Coin().TickVolatility > Normal(5).TickVolatility);
        }

        [Fact]
        public void OtherTiersNeverRollACrashOrPump()
        {
            var stock = Normal(5);
            stock.ApplyTick(Rolls(0.0)); //one draw only
            Assert.Equal(0, stock.CrashRecoveryTicks);
        }

        // ---- all time change and colour

        [Fact]
        public void AllTimeChange_IsMeasuredFromTheLaunchPrice()
        {
            var stock = Normal(price: 100);
            stock.Price = 125;
            Assert.Equal(25, stock.AllTimeChange, 6);
            stock.Price = 80;
            Assert.Equal(-20, stock.AllTimeChange, 6);
        }

        [Fact]
        public void ChartColour_IsGreenAtOrAboveAndRedBelow()
        {
            var green = new Rgba32(87, 242, 135);
            var red = new Rgba32(237, 66, 69);
            Assert.Equal(green, StockChart.ColourForChange(5));
            Assert.Equal(green, StockChart.ColourForChange(0));
            Assert.Equal(red, StockChart.ColourForChange(-0.01));
        }

        [Fact]
        public void Chart_AcceptsAColourOverride()
        {
            using var png = StockChart.RenderPng(new double[] { 10, 12, 11 }, TimeSpan.FromMinutes(5), new Rgba32(1, 2, 3));
            Assert.True(png.Length > 0);
            using var multi = StockChart.RenderMultiPng(new System.Collections.Generic.List<System.Collections.Generic.IReadOnlyList<double>> { new double[] { 1, 2, 3 } }, TimeSpan.FromMinutes(5), null, new Rgba32(1, 2, 3));
            Assert.True(multi.Length > 0);
        }

        // ---- durations

        [Theory]
        [InlineData("30m", 30)]
        [InlineData("48h", 48 * 60)]
        [InlineData("2d", 2 * 24 * 60)]
        [InlineData("6H", 6 * 60)]
        [InlineData(" 15m ", 15)]
        public void Duration_ParsesMinutesHoursAndDays(string text, int minutes)
        {
            Assert.True(DurationParser.TryParse(text, out var span));
            Assert.Equal(TimeSpan.FromMinutes(minutes), span);
        }

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("48")]
        [InlineData("h")]
        [InlineData("0h")]
        [InlineData("-5m")]
        [InlineData("1.5h")]
        [InlineData("3w")]
        [InlineData("abc")]
        public void Duration_RejectsAnythingElse(string text)
        {
            Assert.False(DurationParser.TryParse(text, out _));
        }

        // ---- shorts

        [Fact]
        public void Short_ProfitsWhenThePriceFalls_AndLosesWhenItRises()
        {
            var position = new ShortPosition { Shares = 10, EntryPrice = 50, Margin = 500 };
            Assert.Equal(600, position.EquityAt(40), 6); //margin + 10 gain per share
            Assert.Equal(400, position.EquityAt(60), 6);
            Assert.Equal(500, position.EquityAt(50), 6);
        }

        [Fact]
        public void Short_EquityNeverGoesNegative_AndIsLiquidatedAtDouble()
        {
            var position = new ShortPosition { Shares = 10, EntryPrice = 50, Margin = 500 };
            Assert.False(position.IsLiquidatedAt(99.99));
            Assert.True(position.IsLiquidatedAt(100));
            Assert.Equal(0, position.EquityAt(100), 6);
            Assert.Equal(0, position.EquityAt(500), 6);
        }

        [Fact]
        public void Short_AddingAveragesTheEntryAndSumsTheMargin()
        {
            var market = StockMarket.CreateDefault();
            market.AddShort(1, "X", 10, 50, 500);
            market.AddShort(1, "X", 10, 70, 700);

            var position = market.GetShort(1, "X");
            Assert.Equal(20, position.Shares);
            Assert.Equal(60, position.EntryPrice, 6);
            Assert.Equal(1200, position.Margin, 6);
        }

        [Fact]
        public void Short_PartialCoverReleasesProportionalMargin_AndFullCoverRemovesIt()
        {
            var market = StockMarket.CreateDefault();
            market.AddShort(1, "X", 10, 50, 500);

            Assert.Equal(200, market.ReduceShort(1, "X", 4), 6);
            Assert.Equal(6, market.GetShort(1, "X").Shares);
            Assert.Equal(300, market.GetShort(1, "X").Margin, 6);

            Assert.Equal(300, market.ReduceShort(1, "X", 6), 6);
            Assert.Null(market.GetShort(1, "X"));
            Assert.Throws<InvalidOperationException>(() => market.ReduceShort(1, "X", 1));
        }

        [Fact]
        public void Short_CannotCoverMoreThanShorted()
        {
            var market = StockMarket.CreateDefault();
            market.AddShort(1, "X", 3, 50, 150);
            Assert.Throws<InvalidOperationException>(() => market.ReduceShort(1, "X", 4));
        }

        [Fact]
        public void Short_CountsTowardPortfolioValueAtItsEquity()
        {
            var market = StockMarket.CreateDefault();
            var stock = market.Stocks.First(s => s.RiskTier == 3);
            market.AddShort(1, stock.Symbol, 10, stock.Price, 10 * stock.Price);
            stock.Price = stock.Price - 5;

            Assert.Equal(10 * (stock.Price + 5) + 50, market.GetPortfolioValue(1), 6);
        }

        [Fact]
        public void MaxShortable_FitsMarginPlusTaxInCash()
        {
            var stock = Normal(3, 50);
            double cash = 1_000;
            int shares = stock.MaxShortableShares(cash);

            double Needed(int n) { double g = Math.Round(n * stock.PreviewTrade(-n).Fill, 2); return g + Stock.TaxOn(g); }
            Assert.True(shares > 0);
            Assert.True(Needed(shares) <= cash);
            Assert.True(Needed(shares + 1) > cash);
        }

        [Fact]
        public void MaxShortable_IsZeroWhenCashCannotCoverOneShare()
        {
            Assert.Equal(0, Normal(3, 50).MaxShortableShares(10));
        }

        // ---- options

        [Fact]
        public void Option_CallPaysAboveTheStrike_PutPaysBelow()
        {
            var call = new OptionContract { IsCall = true, Strike = 50, Contracts = 2 };
            var put = new OptionContract { IsCall = false, Strike = 50, Contracts = 2 };

            Assert.Equal(2 * 100 * 5, call.PayoutAt(55), 6);
            Assert.Equal(0, call.PayoutAt(45), 6);
            Assert.Equal(2 * 100 * 5, put.PayoutAt(45), 6);
            Assert.Equal(0, put.PayoutAt(55), 6);
            Assert.Equal(0, call.PayoutAt(50), 6);
        }

        [Fact]
        public void Option_ExpiryTimeIsKept()
        {
            var expiry = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var option = new OptionContract { ExpiresAtUtcTicks = expiry.Ticks };
            Assert.Equal(expiry, option.ExpiresAt);
            Assert.Equal(DateTimeKind.Utc, option.ExpiresAt.Kind);
        }

        [Fact]
        public void Option_OpenContractsCountAtWhatTheyWouldPayNow()
        {
            var market = StockMarket.CreateDefault();
            var stock = market.Stocks.First(s => s.RiskTier == 3);
            market.Options.Add(new OptionContract { UserId = 1, Symbol = stock.Symbol, IsCall = true, Strike = stock.FairPrice - 3, Contracts = 1 });
            market.Options.Add(new OptionContract { UserId = 1, Symbol = stock.Symbol, IsCall = false, Strike = stock.FairPrice - 3, Contracts = 1 }); //out of the money

            Assert.Equal(300, market.GetPortfolioValue(1), 6);
        }

        // ---- positions

        [Fact]
        public void HasPositions_SeesSharesShortsAndOptions()
        {
            var market = StockMarket.CreateDefault();
            Assert.False(market.HasPositions(1));

            market.AddShares(1, "X", 1);
            Assert.True(market.HasPositions(1));
            market.AddShares(1, "X", -1);
            Assert.False(market.HasPositions(1));

            market.AddShort(1, "X", 1, 10, 10);
            Assert.True(market.HasPositions(1));
            market.ReduceShort(1, "X", 1);
            Assert.False(market.HasPositions(1));

            market.Options.Add(new OptionContract { UserId = 1, Symbol = "X", Strike = 10, Contracts = 1 });
            Assert.True(market.HasPositions(1));
            Assert.False(market.HasPositions(2));
        }

        [Fact]
        public void RecentSettled_KeepsOnlyTheNewestFew()
        {
            var market = StockMarket.CreateDefault();
            for (int i = 0; i < StockMarket.RecentSettledKept + 3; i++)
                market.AddSettledResult(1, $"result {i}");

            var kept = market.RecentSettled[1];
            Assert.Equal(StockMarket.RecentSettledKept, kept.Count);
            Assert.Equal($"result {StockMarket.RecentSettledKept + 2}", kept[0]);
            Assert.Equal(kept.Count, market.RecentSettledTicks[1].Count);
        }

        [Fact]
        public void RecentSettledFor_ShowsOnlyTheLast24Hours()
        {
            var market = StockMarket.CreateDefault();
            var now = new DateTime(2030, 1, 5, 12, 0, 0, DateTimeKind.Utc);
            market.AddSettledResult(1, "two days old", now.AddHours(-48));
            market.AddSettledResult(1, "yesterday edge", now.AddHours(-23));
            market.AddSettledResult(1, "just now", now.AddMinutes(-1));
            market.AddSettledResult(2, "someone else", now);

            Assert.Equal(new[] { "just now", "yesterday edge" }, market.RecentSettledFor(1, now));
            Assert.Equal(new[] { "someone else" }, market.RecentSettledFor(2, now));
            Assert.Empty(market.RecentSettledFor(3, now));
            Assert.Empty(market.RecentSettledFor(1, now.AddHours(25))); //a day later it is all gone
        }

        [Fact]
        public void RecentSettled_FromAnOldSaveWithNoTimes_IsHidden_AndNewOnesStillLineUp()
        {
            var market = StockMarket.CreateDefault();
            var now = DateTime.UtcNow;
            market.RecentSettled[1] = new List<string> { "old a", "old b" }; //saved before times were kept
            Assert.Empty(market.RecentSettledFor(1, now));

            market.AddSettledResult(1, "new", now);
            Assert.Equal(new[] { "new" }, market.RecentSettledFor(1, now));
            Assert.Equal(3, market.RecentSettled[1].Count);
            Assert.Equal(3, market.RecentSettledTicks[1].Count);

            var roundTrip = Newtonsoft.Json.JsonConvert.DeserializeObject<StockMarket>(Newtonsoft.Json.JsonConvert.SerializeObject(market));
            Assert.Equal(new[] { "new" }, roundTrip.RecentSettledFor(1, now));
        }
    }
}
