using DiscordBot.Models;
using System;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Daily challenges: dealt on the player's own clock, counted by hooks, paid once, with a streak bonus.</summary>
    public class ChallengeTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);

        private static CoinAccount Dealt(params ChallengeKind[] kinds)
        {
            var account = new CoinAccount { UserId = 1, Name = "p", NetWorth = 20_000 };
            account.Challenges = kinds.Select(k => new Challenge { Kind = k, Target = k == ChallengeKind.BetTotal ? 5_000 : k == ChallengeKind.WinBets || k == ChallengeKind.PlayGames ? 3 : 1 }).ToList();
            account.ChallengeSetUtcTicks = Now.Ticks;
            return account;
        }

        [Fact]
        public void ASet_IsDealtOnTheFirstUse_ThreeDifferentOnes_AndANewOneADayLater()
        {
            var account = new CoinAccount { UserId = 1, Name = "p", NetWorth = 20_000 };
            Assert.True(Challenges.Due(account, Now));
            Challenges.Note(account, ChallengeKind.BuyStock, Now, random: new Random(1));
            Assert.Equal(Challenges.PerSet, account.Challenges.Select(c => c.Kind).Distinct().Count());
            Assert.False(Challenges.Due(account, Now.AddHours(19)));
            Assert.True(Challenges.Due(account, Now.AddHours(20))); //the player's own clock, whatever the time zone; 20 hours so playing a bit earlier tomorrow still gets a set
        }

        [Fact]
        public void Hooks_CountProgress_AndDifferentGamesOnlyOnce()
        {
            var account = Dealt(ChallengeKind.PlayGames, ChallengeKind.BetTotal, ChallengeKind.WinBets);
            Challenges.Note(account, ChallengeKind.PlayGames, Now, tag: "Slots");
            Challenges.Note(account, ChallengeKind.PlayGames, Now, tag: "Slots");
            Challenges.Note(account, ChallengeKind.PlayGames, Now, tag: "Roulette");
            Challenges.Note(account, ChallengeKind.BetTotal, Now, 3_000);
            Challenges.Note(account, ChallengeKind.BetTotal, Now, 3_000);
            Challenges.Note(account, ChallengeKind.ClaimCard, Now); //not one of theirs

            Assert.Equal(2, account.Challenges[0].Progress);
            Assert.True(account.Challenges[1].Done);
            Assert.False(account.Challenges[2].Done);
        }

        [Fact]
        public void FinishedOnes_ArePaidOnce_AndAWholeSetPaysTheStreakBonus()
        {
            var data = new CoinAccounts();
            var account = Dealt(ChallengeKind.BuyStock, ChallengeKind.ShortStock, ChallengeKind.ClaimCard);
            data.Accounts.Add(account);
            double worth = 1_000_000;

            Challenges.Note(account, ChallengeKind.BuyStock, Now);
            var first = Challenges.PayDone(data, account, worth, Now);
            Assert.Single(first);
            Assert.Equal(20_000 + Challenges.Reward(worth), account.NetWorth, 2);
            Assert.Empty(Challenges.PayDone(data, account, worth, Now)); //paid once

            Challenges.Note(account, ChallengeKind.ShortStock, Now);
            Challenges.Note(account, ChallengeKind.ClaimCard, Now);
            var rest = Challenges.PayDone(data, account, worth, Now);
            Assert.Equal(3, rest.Count); //two challenges and the bonus
            Assert.Equal(1, account.ChallengeStreak);
            Assert.Equal(20_000 + 3 * Challenges.Reward(worth) + Challenges.StreakBonus(worth, 1), account.NetWorth, 2);
        }

        [Fact]
        public void TheStreak_GrowsForSetsFinishedWithinTwoDays_UpToItsCap_AndResetsAfter()
        {
            var data = new CoinAccounts();
            var account = Dealt();
            data.Accounts.Add(account);
            void FinishASet(DateTime at)
            {
                account.Challenges = new[] { ChallengeKind.BuyStock, ChallengeKind.ShortStock, ChallengeKind.ClaimCard }
                    .Select(k => new Challenge { Kind = k, Target = 1, Progress = 1 }).ToList();
                account.ChallengeSetUtcTicks = at.Ticks;
                Challenges.PayDone(data, account, 100_000, at);
            }
            for (int day = 0; day < 7; day++) FinishASet(Now.AddDays(day));
            Assert.Equal(Challenges.MaxStreak, account.ChallengeStreak);
            FinishASet(Now.AddDays(10)); //missed more than two days
            Assert.Equal(1, account.ChallengeStreak);
        }

        [Fact]
        public void AReward_IsHeldToTheMoneyPutIn_UnlessItsAScarceFreeThing()
        {
            var data = new CoinAccounts();
            var account = Dealt(ChallengeKind.BuyStock, ChallengeKind.ShortStock, ChallengeKind.ClaimCard);
            data.Accounts.Add(account);
            double worth = 100_000_000; //a full reward would be 2,000,000

            Challenges.Note(account, ChallengeKind.BuyStock, Now, size: 12); //one cheap share
            Challenges.Note(account, ChallengeKind.ShortStock, Now, size: 5_000_000);
            Challenges.Note(account, ChallengeKind.ClaimCard, Now);
            Challenges.PayDone(data, account, worth, Now);

            Assert.Equal(Challenges.MinReward, account.Challenges[0].PaidAmount);
            Assert.Equal(Challenges.Reward(worth), account.Challenges[1].PaidAmount);
            Assert.Equal(Challenges.Reward(worth), account.Challenges[2].PaidAmount);
            double paid = account.Challenges.Sum(c => c.PaidAmount);
            Assert.True(account.NetWorth - 20_000 <= paid + Math.Min(Challenges.StreakBonus(worth, 1), paid) + 0.01); //the bonus is at most what the three paid
        }

        [Fact]
        public void AFinishedChallengeNotPaidYet_KeepsTheSet_UntilItsPaid()
        {
            var data = new CoinAccounts();
            var account = Dealt(ChallengeKind.BuyStock, ChallengeKind.ShortStock, ChallengeKind.ClaimCard);
            data.Accounts.Add(account);
            Challenges.Note(account, ChallengeKind.BuyStock, Now.AddHours(19.99), size: 50_000);
            var later = Now.AddHours(21);

            Assert.False(Challenges.Due(account, later));
            Challenges.Note(account, ChallengeKind.WinBets, later, size: 100); //would deal a new set if it were due
            Assert.Equal(ChallengeKind.BuyStock, account.Challenges[0].Kind);
            Assert.Single(Challenges.PayDone(data, account, 1_000_000, later));
            Assert.True(Challenges.Due(account, later));
        }

        [Fact]
        public void OldSaves_HaveNoChallenges_AndGetASetWhenTheyNextPlay()
        {
            var data = Newtonsoft.Json.JsonConvert.DeserializeObject<CoinAccounts>("{\"Accounts\":[{\"UserId\":3,\"Name\":\"old\",\"NetWorth\":5}]}");
            Assert.Empty(data.Accounts[0].Challenges);
            Assert.True(Challenges.EnsureDealt(data.Accounts[0], Now));
            Assert.Equal(Challenges.PerSet, data.Accounts[0].Challenges.Count);
        }
    }
}
