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
        /// <summary>Ten equal players holding this much between them: the 20% of all wealth rule decides the cap (the richest holds only a tenth).</summary>
        private static CoinService Even(double total) => Make(Enumerable.Repeat(total / 10, 10).ToArray());

        private static CoinService Make(params double[] cash)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotCap = double.PositiveInfinity; //the test save may hold anything an earlier test left
            coins.GetAll().JackpotBurned = 0;
            coins.GetAll().JackpotPool = 0;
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
            var coins = Make(125_000, 125_000, 125_000, 125_000, 125_000, 125_000, 125_000, 125_000, -50_000); //wealth counts only the positive worths: 1,000,000, the richest holds an eighth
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
        public void AFallingCap_TrimsThePool_OnlyOnceTheHighReadingIsAnHourOld()
        {
            var coins = Even(1_000_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            coins.AddToJackpot(150_000);
            foreach (var a in coins.GetAll().Accounts) a.NetWorth /= 2; //a dip in wealth
            for (int i = 0; i < CoinService.JackpotWealthReadings - 1; i++)
                Assert.Equal(0, coins.UpdateJackpotCap(a => a.NetWorth)); //the pool keeps its money while the high reading is inside the hour
            Assert.Equal(150_000, coins.JackpotPool);
            Assert.Equal(200_000, coins.JackpotCap);

            double burned = coins.UpdateJackpotCap(a => a.NetWorth); //the high reading has aged out
            Assert.Equal(100_000, coins.JackpotPool);
            Assert.Equal(50_000, burned);
        }

        [Fact]
        public void TheCapIs150PercentOfTheTopPlayer_WhenThatIsMoreThanTwentyPercentOfEveryone()
        {
            var coins = Make(1_000_000, 100_000, 100_000); //20% of all is 240,000; 150% of the richest is 1,500,000
            coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(1_500_000, coins.JackpotCap);

            coins.AddToJackpot(1_600_000);
            Assert.Equal(1_500_000, coins.JackpotPool);
            Assert.Equal(100_000, coins.JackpotBurned);
        }

        [Fact]
        public void TheCapIsTwentyPercentOfEveryone_WhenThatIsMoreThan150PercentOfTheTopPlayer()
        {
            var coins = Even(1_200_000); //ten equal players: 20% of all is 240,000; 150% of the richest is 180,000
            coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(240_000, coins.JackpotCap);
        }

        [Fact]
        public void TheTopPlayersWorth_CountsOnlyWhenPositive_AndAnyoneCanBeTheTop()
        {
            var coins = Make(-500_000, 50_000); //the only positive worth is the top: 150% of it beats 20%
            coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(75_000, coins.JackpotCap);
        }

        [Fact]
        public void OneAccountWithAnUnusableWorth_CountsAsNothing_AndTheCapStillWorks()
        {
            var coins = Make(200_000, 200_000, 200_000, 200_000, 200_000);
            coins.GetAll().Accounts[0].NetWorth = double.NaN;
            coins.GetAll().Accounts[1].NetWorth = double.PositiveInfinity;
            coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(300_000, coins.JackpotCap); //three players of 200,000 are left: 150% of the richest, 300,000, beats 20% of 600,000
        }

        [Fact]
        public void ASpikeInTheTopPlayersWorth_KeepsItsCapForAnHour_ThenFalls()
        {
            var coins = Make(1_000_000, 100_000, 100_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(1_500_000, coins.JackpotCap);
            coins.AddToJackpot(1_400_000);

            coins.GetAll().Accounts[0].NetWorth = 100_000; //the leader loses it
            for (int i = 0; i < CoinService.JackpotWealthReadings - 1; i++) coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(1_400_000, coins.JackpotPool);
            coins.UpdateJackpotCap(a => a.NetWorth); //an hour on
            Assert.Equal(150_000, coins.JackpotCap);
            Assert.Equal(150_000, coins.JackpotPool);
        }

        [Fact]
        public void ASinglePlayer_CanHold150PercentOfTheirOwnWorth()
        {
            var coins = Make(500_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            Assert.Equal(750_000, coins.JackpotCap);
        }

        [Fact]
        public void AnUnusableReading_LeavesTheCapAndPoolAlone()
        {
            var coins = Even(1_000_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            coins.AddToJackpot(150_000);
            Assert.Equal(0, coins.UpdateJackpotCap(a => double.NaN));
            Assert.Equal(0, coins.UpdateJackpotCap(a => -5_000)); //everyone in debt
            Assert.Equal(0, coins.UpdateJackpotCap(a => double.PositiveInfinity));
            Assert.Equal(150_000, coins.JackpotPool);
            Assert.Equal(200_000, coins.JackpotCap);
        }

        [Fact]
        public void PayoutsAndShares_WorkOnACappedPool()
        {
            var coins = Even(1_000_000);
            coins.UpdateJackpotCap(a => a.NetWorth);
            coins.AddToJackpot(1_000_000);
            Assert.Equal(60_000, coins.TakeFromJackpot(0.30));
            Assert.Equal(140_000, coins.JackpotPool);
            Assert.Equal(40_000, coins.RemoveFromJackpot(40_000));
            Assert.Equal(100_000, coins.JackpotPool);
        }

        [Fact]
        public void AnOldSaveWithoutBurned_LoadsAsZero()
        {
            var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>("{\"Accounts\":[],\"JackpotPool\":12345.5}");
            Assert.Equal(12345.5, loaded.JackpotPool);
            Assert.Equal(0, loaded.JackpotBurned);
        }

        [Fact]
        public void AfterAWin_ThePoolStartsAgainFromZero_AndRefillsUpToTheCap()
        {
            var coins = Even(1_000_000);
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
            var coins = Even(1_000_000);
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
