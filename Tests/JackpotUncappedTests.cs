using Common.Services;
using DiscordBot;
using DiscordBot.Models;
using DiscordBot.Services;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>The jackpot has no cap: it keeps what it is sent. Only prize money is clamped to what its owner is worth.</summary>
    public class JackpotUncappedTests
    {
        private static CoinService Make(params double[] cash)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotPool = 0;
            for (int i = 0; i < cash.Length; i++)
                coins.GetAll().Accounts.Add(new CoinAccount { UserId = (ulong)(i + 1), Name = $"p{i}", NetWorth = cash[i] });
            return coins;
        }

        [Fact]
        public void ThePoolKeepsEverythingItIsSent_NoMatterHowRichTheServerIs()
        {
            var coins = Make(1_000, 1_000);
            coins.AddToJackpot(1_000_000_000);
            coins.ClampPrizeMoney(a => a.NetWorth);
            Assert.Equal(1_000_000_000, coins.JackpotPool);
        }

        [Fact]
        public void PayoutsAndShares_WorkOnAnyPool()
        {
            var coins = Make(1_000);
            coins.AddToJackpot(1_000_000);
            Assert.Equal(300_000, coins.TakeFromJackpot(0.30));
            Assert.Equal(700_000, coins.JackpotPool);
            Assert.Equal(40_000, coins.RemoveFromJackpot(40_000));
            Assert.Equal(660_000, coins.JackpotPool);
        }

        [Fact]
        public void AfterAWin_ThePoolStartsAgainFromZero()
        {
            var coins = Make(1_000);
            coins.AddToJackpot(1_000_000);
            Assert.Equal(1_000_000, coins.TakeJackpot());
            Assert.Equal(0, coins.JackpotPool);
            coins.AddToJackpot(30_000);
            Assert.Equal(30_000, coins.JackpotPool);
        }

        [Fact]
        public void AnOldSaveWithTheOldCapFields_StillLoads()
        {
            var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>("{\"Accounts\":[],\"JackpotPool\":12345.5,\"JackpotBurned\":900}");
            Assert.Equal(12345.5, loaded.JackpotPool);
        }

        [Fact]
        public void AFiniteCapNeverComesBack_InTheSave()
        {
            var coins = Make(1_000);
            coins.AddToJackpot(500);
            Assert.DoesNotContain("JackpotCap", Newtonsoft.Json.JsonConvert.SerializeObject(coins.GetAll()));
        }

        [Fact]
        public void NoPlayers_LeavesThePoolAlone()
        {
            var coins = Make();
            coins.AddToJackpot(5_000);
            coins.ClampPrizeMoney(a => a.NetWorth);
            Assert.Equal(5_000, coins.JackpotPool);
        }
    }
}
