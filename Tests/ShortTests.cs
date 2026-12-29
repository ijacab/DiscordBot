using Common.Services;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Models;
using DiscordBot.Services;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Shorting is back (calls and puts are gone): open, cover, the 2x close, what can be shorted, and old bets paid out.</summary>
    public class ShortTests
    {
        private static (StockService Stocks, CoinService Coins, CoinAccount Account) Setup(double cash, ulong id)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var stocks = new StockService(new LocalFileService(), coins);
            stocks.ClearAll().Wait();
            var account = new CoinAccount { UserId = id, Name = "shorter", NetWorth = cash };
            coins.GetAll().Accounts.Add(account);
            return (stocks, coins, account);
        }

        [Fact]
        public void AShort_HoldsTheMarginAndTax_AndCoveringAfterADropPaysTheDrop()
        {
            var (stocks, _, account) = Setup(100_000, 930_001);
            var stock = stocks.GetMarket().Stocks.First(s => s.Role == StockRole.Normal && !s.IsCrypto);
            var (_, shares, margin, tax) = stocks.Short(account, stock.Symbol, "10");
            Assert.Equal(10, shares);
            Assert.Equal(100_000 - margin - tax, account.NetWorth, 2);

            stock.FairPrice *= 0.5;
            stock.RefreshQuote();
            var (_, covered, returned, profit) = stocks.Cover(account, stock.Symbol, "all");

            Assert.Equal(10, covered);
            Assert.True(profit > 0);
            Assert.True(returned > margin);
            Assert.Null(stocks.GetMarket().GetShort(account.UserId, stock.Symbol));
        }

        [Fact]
        public async System.Threading.Tasks.Task AShortThatHitsItsLimit_IsClosed_AndTheOwnerIsToldOnce()
        {
            var (stocks, _, account) = Setup(100_000, 930_020);
            var stock = stocks.GetMarket().Stocks.First(s => s.Role == StockRole.Normal && !s.IsCrypto);
            stocks.Short(account, stock.Symbol, "10");
            var position = stocks.GetMarket().GetShort(account.UserId, stock.Symbol);
            double entry = position.EntryPrice, margin = position.Margin;

            stock.FairPrice = entry * 2.5; //a boom through the limit between two ticks
            stock.RefreshQuote();
            stocks.GetMarket().LastTickSlot = 0; //make it a new tick
            await stocks.TickIfDue();

            Assert.Null(stocks.GetMarket().GetShort(account.UserId, stock.Symbol));
            var told = stocks.TakeLiquidations().Where(l => l.UserId == account.UserId).ToList();
            var liquidation = Assert.Single(told);
            Assert.Equal(10, liquidation.Shares);
            Assert.Equal(margin, liquidation.Margin, 2);
            Assert.Equal(entry * 2, liquidation.LimitPrice, 2);
            Assert.True(liquidation.Price >= liquidation.LimitPrice);
            string text = liquidation.Text("<@1>");
            Assert.Contains(stock.Symbol, text);
            Assert.Contains("most a short can lose", text);
            Assert.DoesNotContain(stocks.TakeLiquidations(), l => l.UserId == account.UserId); //taken once
        }

        [Fact]
        public void SafeHavens_CantBeShorted()
        {
            var (stocks, _, account) = Setup(100_000, 930_002);
            Assert.Throws<BadInputException>(() => stocks.Short(account, "GOLD", "1"));
            Assert.Throws<BadInputException>(() => stocks.Short(account, "BOND", "1"));
        }

        [Fact]
        public void AShortThatDoubles_IsClosed_AndCantLoseMoreThanItsMargin()
        {
            var position = new ShortPosition { Shares = 10, EntryPrice = 100, Margin = 1_000 };
            Assert.False(position.IsLiquidatedAt(199));
            Assert.True(position.IsLiquidatedAt(200));
            Assert.Equal(0, position.EquityAt(250), 2); //never below nothing
        }

        [Fact]
        public void OldCallsPutsAndOptions_ArePaidOutAtTheirValue_WhenTheMarketMigrates()
        {
            var market = new StockMarket { Stocks = { new Stock { Symbol = "TECH", RiskTier = 4, Price = 110, FairPrice = 110, BasePrice = 100 } } };
            market.Bets.Add(new LeveragedBet { UserId = 1, Symbol = "TECH", IsCall = true, Leverage = 5, Paid = 1_050, Stake = 1_000, EntryPrice = 100 });
            market.Bets.Add(new LeveragedBet { UserId = 2, Symbol = "TECH", IsCall = false, Leverage = 5, Paid = 1_050, Stake = 1_000, EntryPrice = 100 });
            market.Options.Add(new OptionContract { UserId = 1, Symbol = "TECH", IsCall = true, Strike = 100, Contracts = 1, Premium = 50 });

            var owed = market.CloseAllBetsAndOptions();

            //+10% on a 5x call pays 1.5x the stake; the 5x put lost 50%
            Assert.Equal(1_500 + new OptionContract { IsCall = true, Strike = 100, Contracts = 1 }.PayoutAt(110), owed[1], 2);
            Assert.Equal(500, owed[2], 2);
            Assert.Empty(market.Bets);
            Assert.Empty(market.Options);
            Assert.False(market.HasPositions(1));
        }

        [Fact]
        public void AShortIsCappedSoItCantSellFarBelowFair_OnCryptoToo()
        {
            var (stocks, _, account) = Setup(1_000_000_000, 930_004);
            var crypto = stocks.GetMarket().Stocks.First(s => s.IsCrypto);
            int cap = crypto.MaxShortTradeShares;

            Assert.Throws<BadInputException>(() => stocks.Short(account, crypto.Symbol, (cap + 1).ToString()));
            var (_, shares, margin, _) = stocks.Short(account, crypto.Symbol, "max");
            Assert.True(shares <= cap);
            Assert.True(margin / shares > crypto.FairPrice * 0.75, "a capped short still sells near the fair price");
        }

        [Fact]
        public void CoveringAShortThatLostMoreThanItsMargin_ClosesIt_WithoutPumpingThePrice()
        {
            var (stocks, _, account) = Setup(1_000_000, 930_005);
            var stock = stocks.GetMarket().Stocks.First(s => s.Role == StockRole.Normal && !s.IsCrypto);
            stocks.Short(account, stock.Symbol, "100");
            var position = stocks.GetMarket().GetShort(account.UserId, stock.Symbol);
            stock.FairPrice = position.EntryPrice * 1.9; //nearly doubled: the buy-back with its impact costs more than the margin
            stock.Impact = 0;
            stock.RefreshQuote();
            double before = stock.Price;
            stock.Impact = 0.2; //and a pending impact makes the buy-back dearer still
            stock.RefreshQuote();
            double quoted = stock.Price;

            var (_, covered, returned, _) = stocks.Cover(account, stock.Symbol, "all");

            Assert.Equal(100, covered);
            Assert.Equal(0, returned);
            Assert.Equal(quoted, stock.Price, 4); //no buying pushed it up
            Assert.True(before > 0);
        }

        [Fact]
        public void NewShorts_AreAllowedWhileACrashIsFalling()
        {
            var (stocks, coins, account) = Setup(100_000, 930_006);
            coins.GetAll().MarketPhase = CrisisPhase.Decline;
            try
            {
                var stock = stocks.GetMarket().Stocks.First(s => s.Role == StockRole.Normal);
                stocks.Short(account, stock.Symbol, "1");
                Assert.NotNull(stocks.GetMarket().GetShort(account.UserId, stock.Symbol));
            }
            finally { coins.GetAll().MarketPhase = CrisisPhase.None; }
        }
    }
}
