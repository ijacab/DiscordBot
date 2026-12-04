using Common.Services;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    public class RaffleAttackTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>Builds a board of active players with the given net worths (cash only), ranked by net worth.</summary>
        private static (CoinService Coins, RaffleService Raffle) Board(params (ulong Id, double Worth)[] players)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var accounts = coins.GetAll().Accounts;
            accounts.Clear();
            foreach (var p in players)
                accounts.Add(new CoinAccount { UserId = p.Id, Name = $"player{p.Id}", NetWorth = p.Worth, LastActiveUtcTicks = Now.Ticks });
            var raffle = new RaffleService(coins, new AppSettings { PrestigeDisabled = true }, a => a.NetWorth - a.Debt);
            return (coins, raffle);
        }

        private static CoinAccount Player(CoinService coins, ulong id) => coins.GetAll().Accounts.First(a => a.UserId == id);

        [Fact]
        public void RedShell_HitsOnlyThePlayerDirectlyAbove()
        {
            var (coins, raffle) = Board((1, 1000), (2, 500), (3, 100));
            var user = Player(coins, 3);
            user.Grant(PowerUpIds.RedShell, Now);

            raffle.ApplyUse(user, 1, Now, () => 0.5);

            Assert.Equal(450, Player(coins, 2).NetWorth, 2);
            Assert.Equal(1000, Player(coins, 1).NetWorth, 2);
            Assert.Equal(150, user.NetWorth, 2);
            Assert.Empty(user.HeldPowerUps);
        }

        [Fact]
        public void RedShell_CannotBeUsedFromFirstPlace()
        {
            var (coins, raffle) = Board((1, 1000), (2, 500));
            var leader = Player(coins, 1);
            leader.Grant(PowerUpIds.RedShell, Now);

            Assert.Throws<BadInputException>(() => raffle.ApplyUse(leader, 1, Now, () => 0.5));
            Assert.Single(leader.HeldPowerUps);
        }

        [Fact]
        public void IsEnteredInNextDraw_TrueWhenActiveWithinTwentyFourHoursBeforeTheDraw()
        {
            //the next draw is at 12:00
            var account = new CoinAccount { LastActiveUtcTicks = Now.AddMinutes(-23 * 60 - 50).Ticks };
            Assert.True(RaffleService.IsEnteredInNextDraw(account, Now.AddMinutes(-5)));
        }

        [Fact]
        public void IsEnteredInNextDraw_FalseWhenLastActivityIsTooOld()
        {
            var account = new CoinAccount { LastActiveUtcTicks = Now.AddMinutes(-24 * 60 - 1).Ticks };
            Assert.False(RaffleService.IsEnteredInNextDraw(account, Now.AddMinutes(-5)));
        }

        [Fact]
        public void IsEnteredInNextDraw_FalseWhenNeverActive()
        {
            Assert.False(RaffleService.IsEnteredInNextDraw(new CoinAccount(), Now));
        }
    }
}
