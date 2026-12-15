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
    /// <summary>`.lien`: debt moved onto a property.</summary>
    public class LienTests
    {
        private static (CoinAccounts Data, CoinAccount Account, PropertyService Properties, CoinService Coins) Setup(double cash = 0, double debt = 0)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotPool = 0;
            var account = new CoinAccount { UserId = 78_001, Name = "borrower", NetWorth = cash, Debt = debt };
            account.Properties.Add(new PropertyHolding { Kind = PropertyKind.House });
            coins.GetAll().Accounts.Add(account);
            return (coins.GetAll(), account, new PropertyService(coins), coins);
        }

        private static double Sale(CoinAccounts data) => PropertyCatalog.SaleValue(PropertyKind.House, data.PropertyIndex);

        [Fact]
        public async Task MovingDebtOntoAProperty_ChangesNoCash_AndNotWorth()
        {
            var (data, account, properties, coins) = Setup(cash: 1_000, debt: 200_000);
            double worthBefore = account.NetWorth + coins.PropertyValue(account) - account.Debt;

            var (holding, moved) = await properties.MoveDebtToLien(account, 1, 150_000);

            Assert.Equal(150_000, moved, 2);
            Assert.Equal(50_000, account.Debt, 2);
            Assert.Equal(150_000, holding.Lien, 2);
            Assert.Equal(1_000, account.NetWorth, 2);
            Assert.Equal(worthBefore, account.NetWorth + coins.PropertyValue(account) - account.Debt, 2); //a lien is just debt in another place
        }

        [Fact]
        public async Task ALien_IsCappedAtHalfTheSaleValue_AndByTheDebt()
        {
            var (data, account, properties, _) = Setup(debt: 10_000_000);
            var (holding, moved) = await properties.MoveDebtToLien(account, 1, 9_000_000);
            Assert.Equal(Sale(data) * PropertyCatalog.LienMaxShare, moved, 1);
            await Assert.ThrowsAsync<BadInputException>(() => properties.MoveDebtToLien(account, 1, 1_000)); //no room left

            var (data2, account2, properties2, _) = Setup(debt: 5_000);
            var (_, moved2) = await properties2.MoveDebtToLien(account2, 1, 9_000_000);
            Assert.Equal(5_000, moved2, 2); //never more than the debt
            Assert.Equal(0, account2.Debt, 2);
        }

        [Fact]
        public async Task WithNoDebt_ThereIsNothingToMove()
        {
            var (_, account, properties, _) = Setup(cash: 5_000);
            await Assert.ThrowsAsync<BadInputException>(() => properties.MoveDebtToLien(account, 1, 1_000));
        }

        [Fact]
        public async Task SellingAProperty_PaysItsLienFirst_AndTheLienGoesIntoTheJackpot()
        {
            var (data, account, properties, coins) = Setup(cash: 0, debt: 100_000);
            await properties.MoveDebtToLien(account, 1, 100_000);

            var (_, proceeds) = await properties.Sell(account, 1);

            Assert.Equal(Sale(data) - 100_000, proceeds, 2);
            Assert.Equal(Sale(data) - 100_000, account.NetWorth, 2);
            Assert.Equal(0, account.Debt, 2);
            Assert.Equal(100_000, coins.JackpotPool, 2);
        }

        [Fact]
        public async Task PayingALien_TakesCash_AndClearsIt()
        {
            var (_, account, properties, coins) = Setup(cash: 30_000, debt: 50_000);
            await properties.MoveDebtToLien(account, 1, 50_000);

            var (holding, paid) = await properties.PayLien(account, 1, 20_000);
            Assert.Equal(20_000, paid, 2);
            Assert.Equal(30_000, holding.Lien, 2);
            Assert.Equal(10_000, account.NetWorth, 2);
            Assert.Equal(20_000, coins.JackpotPool, 2);

            var (_, paidAll) = await properties.PayLien(account, 1, 1e12);
            Assert.Equal(10_000, paidAll, 2); //only what the cash covers
            Assert.Equal(20_000, holding.Lien, 2);
            await Assert.ThrowsAsync<BadInputException>(() => properties.PayLien(account, 1, 5)); //no cash left
        }

        [Fact]
        public void ALien_GrowsAnHour_AndTheLenderTakesAPropertyItHasOutgrown()
        {
            var (data, account, _, _) = Setup();
            account.Properties[0].Lien = 100_000;
            Assert.Empty(PropertyService.AccrueLiensOneHour(data));
            Assert.Equal(100_000 * (1 + PropertyCatalog.LienHourlyInterest), account.Properties[0].Lien, 2);

            account.Properties[0].Lien = Sale(data) * 0.99; //one more hour takes it past the sale value
            var news = PropertyService.AccrueLiensOneHour(data);
            Assert.Single(news);
            Assert.Contains("borrower", news[0]);
            Assert.Empty(account.Properties);
        }

        [Fact]
        public void PropertyValue_IsWhatTheOwnerKeepsAfterTheLien()
        {
            var (data, account, _, coins) = Setup();
            account.Properties[0].Lien = 200_000;
            Assert.Equal(Sale(data) - 200_000, coins.PropertyValue(account), 2);
            account.Properties[0].Lien = Sale(data) * 2; //underwater counts against worth: a lien is debt, not a way out of it
            Assert.Equal(-Sale(data), coins.PropertyValue(account), 2);
        }

        [Fact]
        public async Task SellingUnderwater_PutsTheShortfallBackOnDebt()
        {
            var (data, account, properties, _) = Setup(cash: 0, debt: 0);
            account.Properties[0].Lien = Sale(data) + 30_000;

            var (_, proceeds) = await properties.Sell(account, 1);

            Assert.Equal(0, proceeds, 2);
            Assert.Equal(30_000, account.Debt, 2);
            Assert.Equal(Sale(data), data.JackpotPool, 2); //what the sale paid goes in like any repayment
            Assert.Empty(account.Properties);
        }

        [Fact]
        public void Foreclosure_PutsWhatTheSaleDidntCoverBackOnDebt()
        {
            var (data, account, _, _) = Setup(debt: 1_000);
            double sale = Sale(data);
            account.Properties[0].Lien = sale * 1.5;

            var news = PropertyService.AccrueLiensOneHour(data);

            Assert.Empty(account.Properties);
            Assert.Equal(1_000 + sale * 1.5 * 1.02 - sale, account.Debt, 1);
            Assert.Contains("back on their debt", news[0]);
        }
    }
}
