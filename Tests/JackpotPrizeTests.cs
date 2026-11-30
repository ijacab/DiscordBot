using Common.Services;
using DiscordBot;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using System.Threading.Tasks;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Money a player won from the jackpot can't go back into it: what they spend of it is burned instead.</summary>
    public class JackpotPrizeTests
    {
        private static (CoinService Coins, BetManager Bets, CoinAccount Account) Setup(double cash)
        {
            var settings = new AppSettings { PrestigeDisabled = true };
            var coins = new CoinService(new LocalFileService(), settings);
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotCap = double.PositiveInfinity;
            coins.GetAll().JackpotBurned = 0;
            coins.GetAll().JackpotPool = 0;
            var account = new CoinAccount { UserId = 88, Name = "winner", NetWorth = cash };
            coins.GetAll().Accounts.Add(account);
            var bets = new BetManager(coins, new StockService(new LocalFileService(), coins), settings);
            return (coins, bets, account);
        }

        private static async Task Play(BetManager bets, CoinAccount account, double bet, double baseWinnings)
        {
            await bets.InitiateBet(account, bet);
            await bets.ResolveBet(account.UserId, account.Name, bet, baseWinnings, updateRemote: false);
        }

        [Fact]
        public void CreditPrize_PaysTheMoney_AndMarksItAsThePools()
        {
            var (coins, _, account) = Setup(1_000);
            Money.CreditPrize(coins.GetAll(), account, 5_000);
            Assert.Equal(6_000, account.NetWorth, 2);
            Assert.Equal(5_000, account.PrizeMoney, 2);
        }

        [Fact]
        public async Task ABetOfPrizeMoney_LostInFull_FeedsNothingBack()
        {
            var (coins, bets, account) = Setup(0);
            Money.CreditPrize(coins.GetAll(), account, 10_000); //won from the jackpot

            await Play(bets, account, 10_000, 0);

            Assert.Equal(0, coins.JackpotPool, 2); //75% of the loss would be 7,500: it's burned instead
            Assert.Equal(0, account.PrizeMoney, 2);
        }

        [Fact]
        public async Task ABetOfPartlyPrizeMoney_FeedsOnlyTheCleanShare()
        {
            var (coins, bets, account) = Setup(10_000);
            Money.CreditPrize(coins.GetAll(), account, 10_000); //half of the 20,000 is prize money

            await Play(bets, account, 20_000, 0);

            Assert.Equal(7_500, coins.JackpotPool, 2); //75% of 20,000 is 15,000, half of it was the pool's own money
            Assert.Equal(0, account.PrizeMoney, 2);
        }

        [Fact]
        public async Task OrdinaryLosses_StillFeedTheJackpot()
        {
            var (coins, bets, account) = Setup(10_000);
            await Play(bets, account, 1_000, 0);
            Assert.Equal(750, coins.JackpotPool, 2);
        }

        [Fact]
        public void PrizeMoneyIsUsedUpOnce_ThenLaterMoneyFeedsAgain()
        {
            var (coins, _, account) = Setup(0);
            account.PrizeMoney = 1_000;

            double first = coins.GetAll().AddToJackpot(600, account);   //burned, 400 of the prize left
            double second = coins.GetAll().AddToJackpot(600, account);  //400 burned, 200 fed
            double third = coins.GetAll().AddToJackpot(600, account);   //all fed

            Assert.Equal(0, first, 2);
            Assert.Equal(200, second, 2);
            Assert.Equal(600, third, 2);
            Assert.Equal(800, coins.JackpotPool, 2);
            Assert.Equal(0, account.PrizeMoney, 2);
        }

        [Fact]
        public void TaxesAndFees_OnPrizeMoney_AreBurnedToo()
        {
            var (coins, _, account) = Setup(0);
            account.PrizeMoney = 100_000;
            coins.AddToJackpot(2_000, account); //a sell tax, a guard fee, a training cost...
            Assert.Equal(0, coins.JackpotPool, 2);
            Assert.Equal(98_000, account.PrizeMoney, 2);
        }

        [Fact]
        public void DebtPaidOffWithPrizeMoney_DoesNotGoBackIn()
        {
            var (coins, _, account) = Setup(0);
            account.Debt = 500;

            Money.CreditPrize(coins.GetAll(), account, 1_000); //the prize pays the debt first, which normally feeds the jackpot

            Assert.Equal(0, account.Debt, 2);
            Assert.Equal(500, account.NetWorth, 2);
            Assert.Equal(0, coins.JackpotPool, 2);
            Assert.Equal(500, account.PrizeMoney, 2);

            var (coins2, _, debtor) = Setup(1_000);
            debtor.Debt = 400;
            debtor.PrizeMoney = 1_000;
            coins2.GetAll().RepayFromCash(debtor); //the spare cash pays the debt later
            Assert.Equal(0, coins2.JackpotPool, 2);
        }

        [Fact]
        public void CleanDebtRepayments_StillFeedTheJackpot()
        {
            var (coins, _, account) = Setup(1_000);
            account.Debt = 400;
            coins.GetAll().RepayFromCash(account);
            Assert.Equal(400, coins.JackpotPool, 2);
        }

        [Fact]
        public void TheAuditSkim_OnAPrizeWin_IsBurned()
        {
            var (coins, _, account) = Setup(0);
            account.PrizeMoney = 100_000;
            account.Start(PowerUpCatalog.Find(PowerUpIds.Audited), System.DateTime.UtcNow);

            double skimmed = PowerUps.SettleWin(coins.GetAll(), account, 10_000, System.DateTime.UtcNow);

            Assert.True(skimmed > 0);
            Assert.Equal(0, coins.JackpotPool, 2);
        }

        [Fact]
        public void PrizeMoney_IsSaved_AndOldSavesStartAtZero()
        {
            var data = new CoinAccounts();
            data.Accounts.Add(new CoinAccount { UserId = 5, Name = "a", PrizeMoney = 1_234.5 });
            var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>(Newtonsoft.Json.JsonConvert.SerializeObject(data));
            Assert.Equal(1_234.5, loaded.Accounts[0].PrizeMoney);

            var old = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>("{\"Accounts\":[{\"UserId\":6,\"Name\":\"old\",\"NetWorth\":5}]}");
            Assert.Equal(0, old.Accounts[0].PrizeMoney);
        }

        [Fact]
        public async Task WinningTheJackpotOnALostBet_StillFeedsTheLoss_AndOnlyThePrizeIsTagged()
        {
            var (coins, bets, account) = Setup(10_000);
            coins.GetAll().JackpotPool = 500_000;
            bets.NextJackpotRoll = () => 0.0; //the roll wins

            await Play(bets, account, 10_000, 0); //all in, lost, and the jackpot is won on the same bet

            Assert.Equal(7_500, coins.JackpotPool, 2); //the lost stake was clean money: 75% of it refills the emptied pool
            Assert.Equal(500_000, account.NetWorth, 2);
            Assert.Equal(500_000, account.PrizeMoney, 2); //the whole prize, and none of the clean stake, is tagged
            Assert.Contains("JACKPOT", bets.TakeJackpotWin(account.UserId));
        }

        [Fact]
        public void PrizeMoneyThatIsGone_ByOtherRoutes_IsClampedToWhatThePlayerIsWorth()
        {
            var (coins, _, account) = Setup(10_000);
            account.PrizeMoney = 1_000_000; //they won it, then lost almost all of it to a crash, a raid...

            coins.UpdateJackpotCap(a => a.NetWorth);

            Assert.Equal(10_000, account.PrizeMoney, 2);
        }
    }
}
