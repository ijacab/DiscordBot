using Common.Services;
using DiscordBot;
using DiscordBot.Models;
using DiscordBot.Services;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>The jackpot can't grow past a share of all player wealth: the rest is burned.</summary>
    public class JackpotCapTests
    {
        private static CoinService Make(params double[] cash)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            for (int i = 0; i < cash.Length; i++)
                coins.GetAll().Accounts.Add(new CoinAccount { UserId = (ulong)(i + 1), Name = $"p{i}", NetWorth = cash[i] });
            return coins;
        }

        [Fact]
        public void NoCapUntilItIsWorkedOut()
        {
            var coins = Make(1_000);
            coins.AddToJackpot(1_000_000);
            Assert.Equal(1_000_000, coins.JackpotPool);
            Assert.Equal(0, coins.JackpotBurned);
        }

        [Fact]
        public void ThePoolStopsAtTwentyPercentOfAllWealth_AndTheRestIsBurned()
        {
            var coins = Make(600_000, 400_000, -50_000); //wealth counts only the positive worths: 1,000,000
            coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(200_000, coins.JackpotCap);

            coins.AddToJackpot(150_000);
            Assert.Equal(150_000, coins.JackpotPool);
            coins.AddToJackpot(120_000); //70,000 too much
            Assert.Equal(200_000, coins.JackpotPool);
            Assert.Equal(70_000, coins.JackpotBurned);

            coins.GetAll().AddDebtRepaymentToJackpot(50_000); //the other routes in go through the same cap
            Assert.Equal(200_000, coins.JackpotPool);
            Assert.Equal(120_000, coins.JackpotBurned);
        }

        [Fact]
        public void AFallingCap_TrimsTheExistingPool()
        {
            var coins = Make(1_000_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            coins.AddToJackpot(150_000);
            coins.GetAll().Accounts[0].NetWorth = 500_000;
            double burned = coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(100_000, coins.JackpotPool);
            Assert.Equal(50_000, burned);
        }

        [Fact]
        public void AfterAWin_ThePoolStartsAgainFromZero_AndRefillsUpToTheCap()
        {
            var coins = Make(1_000_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            coins.AddToJackpot(1_000_000);
            Assert.Equal(200_000, coins.TakeJackpot());
            Assert.Equal(0, coins.JackpotPool);
            coins.AddToJackpot(30_000);
            Assert.Equal(30_000, coins.JackpotPool);
        }

        [Fact]
        public void BurnedAndTheCap_SaveAndLoadSensibly()
        {
            var coins = Make(1_000_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            coins.AddToJackpot(300_000);
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(coins.GetAll());
            Assert.DoesNotContain("JackpotCap", json); //recomputed every minute, not saved
            var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>(json);
            Assert.Equal(200_000, loaded.JackpotPool);
            Assert.Equal(100_000, loaded.JackpotBurned);
        }

        [Fact]
        public void NoPlayers_LeavesThePoolAlone()
        {
            var coins = Make();
            coins.AddToJackpot(5_000);
            Assert.Equal(0, coins.UpdateJackpotCap(a => a.NetWorth));
            Assert.Equal(5_000, coins.JackpotPool);
        }
    }
}
