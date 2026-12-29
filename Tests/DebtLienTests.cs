using Common.Services;
using DiscordBot;
using DiscordBot.Models;
using DiscordBot.Services;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Debt goes onto property as a lien first (every minute), cash pays liens down, and auto-sell only gets what no property can take.</summary>
    public class DebtLienTests
    {
        private static (CoinAccounts Data, CoinAccount Account, DebtService Debt) Setup(double cash, double debt)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotPool = 0;
            var account = new CoinAccount { UserId = 79_001, Name = "indebted", NetWorth = cash, Debt = debt };
            account.Properties.Add(new PropertyHolding { Kind = PropertyKind.House });
            coins.GetAll().Accounts.Add(account);
            var stocks = new StockService(new LocalFileService(), coins);
            return (coins.GetAll(), account, new DebtService(coins, stocks, new PropertyService(coins)));
        }

        [Fact]
        public async Task SmallDebt_MovesOntoAProperty_AndNoAutoSellIsNeeded()
        {
            var (data, account, debt) = Setup(cash: 0, debt: 1_000);
            var lines = await debt.MoveDebtOntoLiens(Enumerable.Empty<ulong>());
            Assert.Equal(0, account.Debt, 2);
            Assert.Equal(1_000, account.Properties[0].Lien, 2);
            Assert.Single(lines);
        }

        [Fact]
        public async Task BigDebt_MovesWhatTheProperty_CanTake_AndTheRestIsLeftForAutoSell()
        {
            var (data, account, debt) = Setup(cash: 0, debt: 100_000_000);
            double room = PropertyCatalog.LienRoom(account.Properties[0], data.PropertyIndex);
            await debt.MoveDebtOntoLiens(Enumerable.Empty<ulong>());
            Assert.Equal(room, account.Properties[0].Lien, 2);
            Assert.Equal(100_000_000 - room, account.Debt, 2);
            Assert.True(account.Debt > 0); //auto-sell handles this
        }

        [Fact]
        public async Task PlayersWithABetOpen_AreSkipped()
        {
            var (_, account, debt) = Setup(cash: 0, debt: 1_000);
            await debt.MoveDebtOntoLiens(new[] { account.UserId });
            Assert.Equal(1_000, account.Debt, 2);
            Assert.Equal(0, account.Properties[0].Lien, 2);
        }

        [Fact]
        public async Task CashPaysTheLienDown_AndNoMore_ThanItHas()
        {
            var (_, account, debt) = Setup(cash: 300, debt: 0);
            account.Properties[0].Lien = 1_000;
            await debt.PayLiensHourly(Enumerable.Empty<ulong>(), System.DateTime.UtcNow);
            Assert.Equal(700, account.Properties[0].Lien, 2);
            Assert.Equal(0, account.NetWorth, 2);
        }

        [Fact]
        public async Task LiensArePaidFromCash_OnceAnHour_NotEveryMinute()
        {
            var (_, account, debt) = Setup(cash: 300, debt: 0);
            account.Properties[0].Lien = 1_000;
            var now = new System.DateTime(2030, 1, 1, 12, 5, 0, System.DateTimeKind.Utc);
            await debt.PayLiensHourly(new[] { account.UserId }, now); //a bet is open: not yet
            Assert.Equal(1_000, account.Properties[0].Lien, 2);
            await debt.PayLiensHourly(Enumerable.Empty<ulong>(), now);
            Assert.Equal(700, account.Properties[0].Lien, 2);

            account.NetWorth = 200;
            await debt.PayLiensHourly(Enumerable.Empty<ulong>(), now.AddMinutes(1));
            Assert.Equal(200, account.NetWorth, 2); //theirs until the next hour
            await debt.PayLiensHourly(Enumerable.Empty<ulong>(), now.AddHours(1));
            Assert.Equal(500, account.Properties[0].Lien, 2);
        }
    }
}
