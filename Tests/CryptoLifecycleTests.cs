using Common.Services;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Every crypto lives 3 to 7 days, collapses to nothing, and is replaced by a new coin; and buying while one crashes is limited.</summary>
    public class CryptoLifecycleTests
    {
        private static Stock Coin(string symbol = "COIN", double price = 100) => new Stock
        {
            Symbol = symbol, Name = symbol, RiskTier = Stock.CryptoTier, Role = StockRole.Normal, Price = price, FairPrice = price, PreviousPrice = price,
            BasePrice = price, SharesOutstanding = Stock.CryptoSharesOutstanding,
        };

        [Fact]
        public void ALifespan_IsThreeToSevenDays()
        {
            Assert.Equal(3 * Stock.TicksPerDay, Stock.LifespanFor(0));
            Assert.Equal(7 * Stock.TicksPerDay, Stock.LifespanFor(0.9999999));
            for (double u = 0; u < 1; u += 0.01)
                Assert.InRange(Stock.LifespanFor(u), 3 * Stock.TicksPerDay, 7 * Stock.TicksPerDay);
        }

        [Fact]
        public void TheCollapse_FallsToTheFloorInTwelveTicks_ThenTheCoinIsFinished()
        {
            var coin = Coin(price: 80);
            coin.MomentumTicks = 5;
            coin.MegaTicks = -4;
            coin.BeginCollapse();
            Assert.True(coin.IsCollapsing);
            Assert.Equal(0, coin.MomentumTicks);
            Assert.Equal(0, coin.MegaTicks);

            double last = coin.FairPrice;
            for (int i = 1; i <= Stock.CryptoCollapseTicks; i++)
            {
                coin.ApplyTick(() => 0.99); //noise and everything else is ignored
                Assert.True(coin.FairPrice < last);
                last = coin.FairPrice;
                Assert.Equal(i == Stock.CryptoCollapseTicks, coin.Collapsed);
            }
            Assert.Equal(Stock.CryptoMinPrice, coin.FairPrice);
            Assert.Equal(Stock.CryptoMinPrice, coin.Price);
            Assert.False(coin.IsCollapsing);
        }

        [Fact]
        public void CollapseCrypto_LeavesHoldersWithNothing_AndPaysShortsTheirEquity()
        {
            var market = new StockMarket { SchemaVersion = StockMarket.CurrentSchemaVersion };
            var coin = Coin("DEAD", 50);
            market.Stocks.Add(coin);
            market.RecordPurchase(1, "DEAD", 100, 50);
            market.AddShort(2, "DEAD", 10, 50, 500); //sold at 50 with a 500 margin
            coin.BeginCollapse(); //it began falling at 50
            coin.FairPrice = coin.Price = Stock.CryptoMinPrice;

            var owed = market.CollapseCrypto(coin);

            Assert.False(owed.ContainsKey(1)); //worthless: nothing paid
            Assert.Equal(0, market.GetShares(1, "DEAD"));
            Assert.Contains("worthless", market.RecentSettled[1][0]);
            Assert.Equal(500, owed[2], 2); //closed at 50, where it started falling: the margin back, no windfall from the fall
            Assert.Null(market.GetShort(2, "DEAD"));
            Assert.Null(market.Find("DEAD"));
            Assert.Contains("DEAD", market.CollapsedCoins);
        }

        [Fact]
        public void ANewCoin_HasANewName_ALaunchPrice_AndALifespan_UntilEveryNameIsUsed()
        {
            var market = StockMarket.CreateDefault(new Random(1));
            var random = new Random(2);
            var seen = new System.Collections.Generic.List<string>();
            for (int i = 0; i < 30; i++)
            {
                var old = market.Stocks.Single(s => s.IsCrypto);
                market.CollapseCrypto(old);
                var next = market.SpawnCrypto(random, old.Symbol);
                Assert.NotNull(next);
                Assert.NotEqual(old.Symbol, next.Symbol);
                Assert.True(next.IsCrypto);
                Assert.Equal(next.BasePrice, next.Price);
                Assert.Equal(next.Price, next.FairPrice);
                Assert.InRange(next.LifespanTicks, 3 * Stock.TicksPerDay, 7 * Stock.TicksPerDay);
                Assert.Single(market.Stocks, s => s.IsCrypto); //only ever one
                seen.Add(next.Symbol);
            }
            int names = StockMarket.Pool.Count(p => p.Tier == Stock.CryptoTier);
            Assert.True(names >= 10);
            //no coin comes back before every other name has had a go
            Assert.Equal(names - 1, seen.Take(names - 1).Distinct().Count());
        }

        [Fact]
        public void BuyingACrashingCoin_IsLimitedToAFewPercentOfImpact_ButABoomingOrIdleOneIsNot()
        {
            var idle = Coin();
            Assert.Equal(int.MaxValue, idle.MaxBuyShares);

            var crashing = Coin();
            crashing.MomentumTicks = -4;
            int limit = crashing.MaxBuyShares;
            Assert.InRange(limit, 1, 20_000);
            Assert.True(crashing.PreviewTrade(limit).NewImpact <= Stock.CryptoCrashBuyImpact + 1e-6);
            Assert.True(crashing.PreviewTrade(limit * 4).NewImpact > Stock.CryptoCrashBuyImpact);

            var megaCrash = Coin();
            megaCrash.MegaTicks = -3;
            Assert.True(megaCrash.MaxBuyShares < int.MaxValue);

            var bottom = Coin();
            bottom.CrashRecoveryTicks = Stock.CryptoRecoveryTicks;
            Assert.True(bottom.MaxBuyShares < int.MaxValue);
            bottom.CrashRecoveryTicks = Stock.CryptoReboundTicks; //the rebound: buy as you like
            Assert.Equal(int.MaxValue, bottom.MaxBuyShares);

            var boom = Coin();
            boom.MomentumTicks = 4;
            boom.MegaTicks = 3;
            Assert.Equal(int.MaxValue, boom.MaxBuyShares);

            crashing.Impact = Stock.CryptoCrashBuyImpact; //already pushed up that far
            Assert.Equal(0, crashing.MaxBuyShares);
        }

        [Fact]
        public void ACrashingCoin_RefusesABigBuy_AndACollapsingOneRefusesAnyBuyOrShort()
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var stocks = new StockService(new LocalFileService(), coins);
            stocks.ClearAll().Wait();
            var account = new CoinAccount { UserId = 940_001, Name = "buyer", NetWorth = 1_000_000_000 };
            coins.GetAll().Accounts.Add(account);
            var coin = stocks.GetMarket().Stocks.Single(s => s.IsCrypto);

            coin.MomentumTicks = -5;
            int limit = coin.MaxBuyShares;
            Assert.Throws<BadInputException>(() => stocks.Buy(account, coin.Symbol, (limit + 1).ToString()));
            var (_, shares, _) = stocks.Buy(account, coin.Symbol, "max"); //a max buy is cut to the limit
            Assert.InRange(shares, 1, limit);
            Assert.True(coin.Impact <= Stock.CryptoCrashBuyImpact + 1e-6);

            coin.BeginCollapse();
            Assert.Throws<BadInputException>(() => stocks.Buy(account, coin.Symbol, "1"));
            Assert.Throws<BadInputException>(() => stocks.Short(account, coin.Symbol, "1"));
        }

        [Fact]
        public void AShortOnACollapsingCoin_CantBeCoveredOnTheWayDown_AndClosesWhereItStartedFalling()
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var stocks = new StockService(new LocalFileService(), coins);
            stocks.ClearAll().Wait();
            var account = new CoinAccount { UserId = 940_021, Name = "shorter", NetWorth = 1_000_000 };
            coins.GetAll().Accounts.Add(account);
            var coin = stocks.GetMarket().Stocks.Single(s => s.IsCrypto);
            stocks.Short(account, coin.Symbol, "10");
            var position = stocks.GetMarket().GetShort(account.UserId, coin.Symbol);

            coin.BeginCollapse();
            coin.FairPrice = coin.Price = coin.Price / 10; //well down the fall
            Assert.Throws<BadInputException>(() => stocks.Cover(account, coin.Symbol, "all"));

            coin.FairPrice = coin.Price = Stock.CryptoMinPrice;
            double expected = position.EquityAt(coin.CollapseStartPrice);
            var owed = stocks.GetMarket().CollapseCrypto(coin);
            Assert.Equal(expected, owed[account.UserId], 2);
        }

        [Fact]
        public async Task ACoinThatReachesItsLifespan_CollapsesAndIsReplaced_WithTheNewsAndThePayouts()
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var stocks = new StockService(new LocalFileService(), coins);
            stocks.ClearAll().Wait();
            var holder = new CoinAccount { UserId = 940_011, Name = "holder", NetWorth = 1_000_000 };
            var shorter = new CoinAccount { UserId = 940_012, Name = "shorter", NetWorth = 1_000_000 };
            coins.GetAll().Accounts.Add(holder);
            coins.GetAll().Accounts.Add(shorter);
            var market = stocks.GetMarket();
            var coin = market.Stocks.Single(s => s.IsCrypto);
            string oldSymbol = coin.Symbol;
            stocks.Buy(holder, oldSymbol, "10");
            double holderCash = holder.NetWorth;
            stocks.Short(shorter, oldSymbol, "10");
            double shorterCash = shorter.NetWorth;
            double launch = coin.LaunchPrice;
            Assert.True(launch > 0);
            coin.BasePrice *= 3; //as a crypto event or a market crash would
            coin.LifespanTicks = 1;
            coin.AgeTicks = 0;

            var headlines = new System.Collections.Generic.List<string>();
            for (int i = 0; i < Stock.CryptoCollapseTicks + 2; i++)
            {
                market.LastTickSlot = 0; //make every call a new tick
                await stocks.TickIfDue();
                headlines.AddRange(stocks.TakeNews());
            }

            Assert.Null(market.Find(oldSymbol));
            var next = market.Stocks.Single(s => s.IsCrypto);
            Assert.NotEqual(oldSymbol, next.Symbol);
            Assert.Equal(0, market.GetShares(holder.UserId, oldSymbol)); //worthless, and nothing paid
            Assert.Equal(holderCash, holder.NetWorth, 2); //nothing was paid back: what they paid for the shares is gone
            Assert.True(shorter.NetWorth > shorterCash); //the short came back with its margin
            Assert.Null(market.GetShort(shorter.UserId, oldSymbol));
            Assert.Contains(headlines, h => h.Contains("free fall") && h.Contains(oldSymbol));
            Assert.Contains(headlines, h => h.Contains("collapsed") && h.Contains(next.Symbol));
            //the headlines say who was left holding it, how long it lived and what replaced it
            var fall = headlines.Single(h => h.Contains("free fall") && h.Contains(oldSymbol));
            Assert.Contains("1 player holds 10 shares", fall);
            var gone = headlines.Single(h => h.Contains("collapsed") && h.Contains(oldSymbol));
            Assert.Contains("**1** player lost 10 shares", gone);
            Assert.Contains("peaked at", gone);
            Assert.Contains($"launched at ${Stock.FormatPrice(launch)}", gone); //an event or crash moving the base price doesn't change it
            Assert.Contains("1 short closed", gone);
            Assert.Contains($"A new coin lists: **{next.Symbol}**", gone);
        }
    }
}
