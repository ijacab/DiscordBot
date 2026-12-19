using Common.Services;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Games.Models.Heist;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Heists: crews robbing a player room by room, going deeper, getting caught, splitting or betraying, and the Most Wanted.</summary>
    public class HeistTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

        private sealed class FixedRandom : Random
        {
            private readonly double[] _values;
            private int _next;
            public FixedRandom(params double[] values) { _values = values; }
            public override double NextDouble() => _values[Math.Min(_next++, _values.Length - 1)];
        }

        private static List<BattlePerson> Gang(int count, int level = 0) => Enumerable.Range(0, count).Select(i => new BattlePerson { Name = $"c{i}", Level = level }).ToList();

        private static double Worth(CoinAccount x) => x.NetWorth - x.Debt + x.Properties.Sum(p => PropertyCatalog.SaleValue(p.Kind, 1.0));

        private static double Total(CoinService coins) => coins.GetAll().Accounts.Sum(x => x.NetWorth - x.Debt);

        /// <summary>Breaks in and keeps going deeper until every room is cleared (a stash room comes first, so a heist has at least two rooms).</summary>
        private static void BreakInAndClearAll(RaidService raids, HeistSession s, List<CoinAccount> crew, CoinAccount target, DateTime now)
        {
            raids.BreakIn(s, crew, target, now);
            while (s.Stage == HeistStage.Deciding) raids.GoDeeper(s);
        }

        /// <summary>Players 1..n (n-1 robbers and the target, the last one), each with a gang; the target owns <paramref name="places"/>.</summary>
        private static (CoinService Coins, RaidService Raids, List<CoinAccount> Crew, CoinAccount Target) Setup(int robbers, PropertyKind[] places, params double[] rolls)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var data = coins.GetAll();
            data.Accounts.Clear();
            data.PropertyIndex = 1.0;
            data.MostWantedUserId = 0;
            data.MostWantedSinceUtcTicks = 0;
            var crew = Enumerable.Range(1, robbers).Select(i => new CoinAccount { UserId = (ulong)i, Name = $"robber{i}", NetWorth = 50_000, Cards = Gang(3, 10) }).ToList();
            var target = new CoinAccount { UserId = 99, Name = "target", NetWorth = 200_000, Cards = Gang(3) };
            foreach (var kind in places) target.Properties.Add(new PropertyHolding { Kind = kind });
            data.Accounts.AddRange(crew);
            data.Accounts.Add(target);
            return (coins, new RaidService(coins, Worth, new FixedRandom(rolls.Length == 0 ? new[] { 0.0 } : rolls)), crew, target);
        }

        // ---- the rules alone

        private static HeistSession Session(int members, params double[] loots)
        {
            var s = new HeistSession { TargetId = 99, TargetName = "target", Stake = 100 };
            for (int i = 0; i < members; i++) s.Members.Add(new HeistMember { UserId = (ulong)(i + 1), Name = $"m{i}", Power = 100 });
            foreach (double loot in loots) s.Rooms.Add(new HeistRoom { Label = "room", Kind = "HOUSE", Security = 50, Loot = loot });
            return s;
        }

        [Fact]
        public void EveryRoomDeeper_IsHarder()
        {
            var s = Session(1, 100, 100, 100);
            Assert.True(s.ChanceFor(1) < s.ChanceFor(0));
            Assert.True(s.ChanceFor(2) < s.ChanceFor(1));
            Assert.Equal((50 * (1 + HeistSession.DepthStep * 2)), s.DefenceFor(2), 6);
        }

        [Fact]
        public void ClearingRooms_FillsTheBag_UpToItsCap_AndTheLastRoomEndsIt()
        {
            var s = Session(1, 100, 200, 300);
            s.BagCap = 250;
            Assert.True(s.Enter(() => 0).Won);
            Assert.Equal(HeistStage.Deciding, s.Stage);
            s.Enter(() => 0);
            Assert.Equal(250, s.Bag); //capped
            s.Enter(() => 0);
            Assert.Equal(HeistStage.Done, s.Stage); //no rooms left: out they go (solo, so no getaway)
            Assert.Equal(HeistEnd.Escaped, s.End);
            Assert.True(s.GotAway);
        }

        [Fact]
        public void GettingCaught_DropsTheWholeBag()
        {
            var s = Session(2, 100, 100);
            s.Enter(() => 0);
            var roll = s.Enter(() => 0.99); //a d100 of 1
            Assert.False(roll.Won);
            Assert.Equal(HeistEnd.Caught, s.End);
            Assert.Equal(0, s.Bag);
            Assert.All(s.Shares().Values, share => Assert.Equal(0, share));
        }

        [Fact]
        public void TheGetaway_SplitsEvenly_OneBetrayerTakesItAll_TwoFightAndDropIt()
        {
            HeistSession Out(params bool?[] choices)
            {
                var s = Session(choices.Length, 300);
                s.Enter(() => 0); //the only room: straight to the getaway
                Assert.Equal(HeistStage.Getaway, s.Stage);
                for (int i = 0; i < choices.Length; i++)
                    if (choices[i].HasValue) s.Choose((ulong)(i + 1), choices[i].Value);
                s.Finish();
                return s;
            }

            var fair = Out(false, null, false); //no choice counts as splitting
            Assert.Equal(HeistEnd.Escaped, fair.End);
            Assert.All(fair.Shares().Values, share => Assert.Equal(1.0 / 3, share, 6));

            var betrayed = Out(false, true, false);
            Assert.Equal(HeistEnd.Betrayed, betrayed.End);
            Assert.Equal(1, betrayed.Shares()[2]);
            Assert.True(betrayed.GotAway);

            var fight = Out(true, true, false);
            Assert.Equal(HeistEnd.Fought, fight.End);
            Assert.All(fight.Shares().Values, share => Assert.Equal(0, share));
            Assert.False(fight.GotAway);
        }

        [Fact]
        public void Joining_HasAFullCrew_NoTarget_AndNoOneOnARevengeJob()
        {
            var s = Session(HeistSession.MaxCrew);
            Assert.False(s.TryJoin(new HeistMember { UserId = 50 }));
            var t = Session(1);
            Assert.False(t.TryJoin(new HeistMember { UserId = 99 })); //the target
            Assert.True(t.TryJoin(new HeistMember { UserId = 50 }));
            Assert.False(t.TryJoin(new HeistMember { UserId = 50 })); //twice
            var solo = Session(1);
            solo.Solo = true;
            Assert.False(solo.TryJoin(new HeistMember { UserId = 50 }));
        }

        // ---- with money

        [Fact]
        public void APlan_StartsWithAStash_ThenTheirPropertiesCheapestFirst_AtMostFiveRooms()
        {
            var (_, raids, crew, target) = Setup(1, new[] { PropertyKind.Mansion, PropertyKind.Shack, PropertyKind.House, PropertyKind.Cafe, PropertyKind.Bank, PropertyKind.Luxury });
            crew[0].NetWorth = 10_000_000; //the stake is half an average room
            var s = raids.PlanHeist(crew[0], target, Now);

            Assert.Equal(HeistSession.MaxRooms, s.Rooms.Count);
            //the easy stash rooms first, then the properties as extra rooms, the best loot deepest
            Assert.All(s.Rooms.Take(RaidRules.StashRooms), r =>
            {
                Assert.Equal("STASH", r.Kind);
                Assert.Equal(RaidRules.StashLoot(Worth(target)), r.Loot);
                Assert.Equal(RaidRules.StashSecurity, r.Security);
            });
            var props = s.Rooms.Skip(RaidRules.StashRooms).ToList();
            Assert.Equal(HeistSession.MaxRooms - RaidRules.StashRooms, props.Count);
            Assert.Equal(props.Select(r => r.Loot).OrderBy(l => l), props.Select(r => r.Loot));
            Assert.DoesNotContain(props, r => r.Kind == "STASH");
            Assert.Equal(Math.Floor(Worth(target) * RaidRules.MaxLootShare), s.BagCap);
            Assert.Equal(RaidRules.Stake(s.Rooms.Average(r => r.Loot)), s.Stake);
            Assert.Equal(crew[0].UserId, s.LeaderId);
        }

        [Fact]
        public void APlan_OnSomeoneWithNoProperty_HasTwoStashRooms_AndASmallerBag()
        {
            var (_, raids, crew, target) = Setup(1, new PropertyKind[0]);
            var s = raids.PlanHeist(crew[0], target, Now);
            Assert.Equal(RaidRules.StashRooms, s.Rooms.Count);
            Assert.All(s.Rooms, r =>
            {
                Assert.Equal("STASH", r.Kind);
                Assert.Equal(RaidRules.StashSecurity, r.Security);
                Assert.Equal(RaidRules.StashLoot(Worth(target)), r.Loot);
            });
            Assert.Equal(Math.Floor(Worth(target) * RaidRules.StashMaxLootShare), s.BagCap);
            Assert.True(s.Rooms.Sum(r => r.Loot) <= s.BagCap); //the rooms never hold more than the cap
        }

        [Fact]
        public void APlan_IsRefused_ForAPlayerWithNothing_OrNoGang()
        {
            var (_, raids, crew, target) = Setup(1, new PropertyKind[0]);
            target.NetWorth = 0; //no cash, no stocks, no property: nothing worth taking
            Assert.Throws<BadInputException>(() => raids.PlanHeist(crew[0], target, Now));
            target.NetWorth = 100_000;
            target.Debt = 100_000; //worth nothing after their debt
            Assert.Throws<BadInputException>(() => raids.PlanHeist(crew[0], target, Now));
            target.Debt = 0;
            target.Properties.Add(new PropertyHolding { Kind = PropertyKind.House });
            target.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            Assert.NotNull(raids.PlanHeist(crew[0], target, Now)); //a Shield doesn't refuse the plan any more: it soaks up a job that gets away
            target.ActivePowerUps.Clear();
            crew[0].Cards.Clear();
            Assert.Throws<BadInputException>(() => raids.PlanHeist(crew[0], target, Now));
        }

        [Fact]
        public void ACaughtCrew_PaysEveryStakeToTheTarget_AndMoneyIsConserved()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.99); //a d100 of 1: caught
            double before = Total(coins);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.JoinHeist(s, crew[1], target, Now);
            raids.BreakIn(s, crew, target, Now);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(HeistEnd.Caught, s.End);
            Assert.Equal(s.Stake * 2, settled.StakesLost, 2);
            Assert.Equal(200_000 + s.Stake * 2, target.NetWorth, 2);
            Assert.Equal(before, Total(coins), 2);
            Assert.Equal(0, target.HeistProtectedUntilUtcTicks); //nothing was taken
            Assert.All(crew, a => Assert.Equal(1, a.Stats.RaidsLost));
        }

        [Fact]
        public void ACrewThatGetsAway_TakesTheBag_ProtectsTheTarget_AndGivesThemRevenge()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House, PropertyKind.Shack }, 0.0);
            double before = Total(coins);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.BreakIn(s, crew, target, Now);
            raids.GoDeeper(s);
            raids.GoDeeper(s);
            s.Run(); //grab and run after three of the four rooms: both stashes and a property, a real job
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(HeistEnd.Escaped, s.End);
            Assert.True(settled.Taken > 0);
            Assert.Equal(s.Bag, settled.Taken, 2);
            Assert.Equal(50_000 + settled.Taken, crew[0].NetWorth, 2);
            Assert.Equal(before, Total(coins), 2);
            Assert.True(target.HeistProtectedUntilUtcTicks > Now.Ticks);
            Assert.Contains(target.RevengeTokens, t => t.UserId == crew[0].UserId);
            Assert.Equal("Heist", target.RecentAttacks[0].Source);
            //the crew is resting and the target is protected now
            Assert.Throws<BadInputException>(() => raids.PlanHeist(crew[0], target, Now.AddMinutes(1)));
        }

        [Fact]
        public void OneBetrayer_TakesTheWholeBag_TheRestGetNothing()
        {
            var (coins, raids, crew, target) = Setup(3, new[] { PropertyKind.House }, 0.0);
            double before = Total(coins);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.JoinHeist(s, crew[1], target, Now);
            raids.JoinHeist(s, crew[2], target, Now);
            BreakInAndClearAll(raids, s, crew, target, Now);
            Assert.Equal(HeistStage.Getaway, s.Stage);
            s.Choose(2, betray: true);
            s.Finish();
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(settled.Taken, settled.Payouts[2], 2);
            Assert.Equal(50_000, crew[0].NetWorth, 2);
            Assert.Equal(50_000 + settled.Taken, crew[1].NetWorth, 2);
            Assert.Equal(before, Total(coins), 2);
        }

        [Fact]
        public void RobbingOneCheapRoomOfThree_DoesntProtectTheTarget_OrTakeTheirBounty()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House, PropertyKind.Shack, PropertyKind.Mansion }, 0.0);
            crew[0].NetWorth = 10_000_000; //a Mansion's loot makes the stake big
            var data = coins.GetAll();
            data.MostWantedUserId = target.UserId;
            data.MostWantedSinceUtcTicks = Now.AddHours(-5).Ticks;
            var s = raids.PlanHeist(crew[0], target, Now);
            Assert.True(s.Bounty > 0);
            raids.BreakIn(s, crew, target, Now);
            s.Run(); //one room of four (the stash)
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.True(settled.Taken > 0);
            Assert.Equal(0, settled.BountyTaken);
            Assert.False(settled.Protected);
            Assert.Equal(0, target.HeistProtectedUntilUtcTicks);
            //the crew is told why, in the dashboard before the job and in the result after it
            Assert.Contains("stash rooms and a property", s.RealJobNeeds);
            Assert.Contains("stash rooms and a property", settled.BountyNote);
            s.End = HeistEnd.Escaped;
            Assert.Contains("No bounty", HeistView.Text(s, TimeSpan.Zero, settled));
        }

        [Fact]
        public void TheBounty_IsNotPaidWhenTheTargetStoppedBeingTheMostWanted_AndTheCrewIsTold()
        {
            var (coins, raids, crew, target) = Setup(1, new PropertyKind[0], 0.0);
            crew[0].NetWorth = 10_000_000;
            var data = coins.GetAll();
            data.MostWantedUserId = target.UserId;
            data.MostWantedSinceUtcTicks = Now.AddHours(-5).Ticks;
            var s = raids.PlanHeist(crew[0], target, Now);
            Assert.True(s.Bounty > 0);
            Assert.Contains("bounty", HeistView.Text(s, TimeSpan.FromSeconds(30)));
            BreakInAndClearAll(raids, s, crew, target, Now);
            data.MostWantedUserId = 0; //someone else took the top spot while they were inside
            var settled = raids.SettleHeist(s, crew, target, Now);
            Assert.Equal(0, settled.BountyTaken);
            Assert.Contains("isn't the Most Wanted", settled.BountyNote);
        }

        [Fact]
        public void TheBetrayed_ScoreNoWin_AndGetNoRevengeTokenOnThem()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.0);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.JoinHeist(s, crew[1], target, Now);
            BreakInAndClearAll(raids, s, crew, target, Now);
            s.Choose(2, betray: true);
            s.Finish();
            raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(0, crew[0].Stats.RaidsWon);
            Assert.Equal(1, crew[1].Stats.RaidsWon);
            Assert.DoesNotContain(target.RevengeTokens, t => t.UserId == crew[0].UserId);
            Assert.Contains(target.RevengeTokens, t => t.UserId == crew[1].UserId);
        }

        [Fact]
        public void ACaughtMemberWhoSpentTheirStake_StillOwesIt_ButTheTargetOnlyGetsWhatTheirAssetsBack()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.99);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.BreakIn(s, crew, target, Now);
            Assert.Equal(HeistEnd.Caught, s.End);
            crew[0].NetWorth = 0; //spent it all during the job (training, say); nothing else backs a debt
            double targetBefore = target.NetWorth;
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(0, settled.StakesLost, 2); //nothing is created for the target
            Assert.Equal(targetBefore, target.NetWorth, 2);
            Assert.Equal(s.Stake, crew[0].Debt, 2); //but getting caught isn't free: the stake goes on their debt
        }

        [Fact]
        public void AGetawayFromSomeoneWithNothingToTake_PaysNobody_ProtectsNobody_AndCountsAsADefence()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.0);
            var s = raids.PlanHeist(crew[0], target, Now);
            BreakInAndClearAll(raids, s, crew, target, Now); //every room cleared: a solo crew is out with the bag
            Assert.True(s.GotAway);
            target.NetWorth = 0;
            target.Debt = 10_000_000; //nothing they own backs any more debt
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Empty(settled.Payouts);
            Assert.False(settled.Protected);
            Assert.Equal(0, target.HeistProtectedUntilUtcTicks);
            Assert.Empty(target.RevengeTokens);
            Assert.Equal(1, target.Stats.DefencesWon);
            Assert.Equal(0, target.Stats.DefencesLost);
        }

        [Fact]
        public void AShield_SoaksUpAJobThatGotAway_NothingMoves_AndOneChargeIsSpent()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.0);
            target.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            double before = Total(coins);
            var s = raids.PlanHeist(crew[0], target, Now);
            BreakInAndClearAll(raids, s, crew, target, Now);
            Assert.True(s.GotAway);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.True(settled.ShieldAbsorbed);
            Assert.Empty(settled.Payouts);
            Assert.False(settled.Protected);
            Assert.Empty(target.RevengeTokens);
            Assert.Equal(0, settled.Taken);
            Assert.Equal(200_000, target.NetWorth, 2);
            Assert.Equal(50_000, crew[0].NetWorth, 2); //the stake was never spent
            Assert.Equal(before, Total(coins), 2);
            Assert.Equal(1, target.ActivePowerUps.Single(a => a.Id == PowerUpIds.Shield).ChargesLeft);
            Assert.Equal(1, target.Stats.DefencesWon);
        }

        [Fact]
        public void TheDashboard_WarnsTheCrewWhenTheTargetHasAShield()
        {
            var (_, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.0);
            var plain = raids.PlanHeist(crew[0], target, Now);
            Assert.False(plain.TargetShielded);
            Assert.DoesNotContain("Shield", HeistView.Text(plain, TimeSpan.FromSeconds(60)));

            var (_, raids2, crew2, target2) = Setup(1, new[] { PropertyKind.House }, 0.0);
            target2.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            var shielded = raids2.PlanHeist(crew2[0], target2, Now);
            Assert.True(shielded.TargetShielded);
            Assert.Contains("had a Shield", HeistView.Text(shielded, TimeSpan.FromSeconds(60)));
            shielded.Stage = HeistStage.Done;
            Assert.DoesNotContain("had a Shield", HeistView.Text(shielded, TimeSpan.FromSeconds(0)));
        }

        [Fact]
        public void AShield_DoesNotSoakUpACaughtCrew()
        {
            var (_, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.99); //caught
            target.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.BreakIn(s, crew, target, Now);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.False(settled.ShieldAbsorbed);
            Assert.Equal(2, target.ActivePowerUps.Single(a => a.Id == PowerUpIds.Shield).ChargesLeft); //a caught crew costs the Shield nothing
        }

        // ---- staking more

        [Fact]
        public void ABiggerStake_TakesABiggerCut_AndTheTargetLosesTheSame()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.0);
            double before = Total(coins);
            var s = raids.PlanHeist(crew[0], target, Now, stakeMultiple: 3);
            raids.JoinHeist(s, crew[1], target, Now);
            Assert.Equal(3 * s.Stake, s.StakeOf(s.Members[0]), 2);
            raids.BreakIn(s, crew, target, Now);
            s.Finish(); //nobody chose: they split
            double r1 = crew[0].NetWorth, r2 = crew[1].NetWorth, t = target.NetWorth;
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(0.75 * settled.Taken, settled.Payouts[crew[0].UserId], 1);
            Assert.Equal(0.25 * settled.Taken, settled.Payouts[crew[1].UserId], 1);
            Assert.Equal(settled.Taken, crew[0].NetWorth - r1 + crew[1].NetWorth - r2, 2);
            Assert.Equal(before, Total(coins), 2);
        }

        [Fact]
        public void ACaughtCrew_EachPaysTheirOwnStake_ToTheTarget()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.99);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.JoinHeist(s, crew[1], target, Now);
            raids.SetStake(s, crew[1], 4);
            double r1 = crew[0].NetWorth, r2 = crew[1].NetWorth, t = target.NetWorth;
            raids.BreakIn(s, crew, target, Now);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(HeistEnd.Caught, s.End);
            Assert.Equal(s.Stake, r1 - crew[0].NetWorth, 2);
            Assert.Equal(4 * s.Stake, r2 - crew[1].NetWorth, 2);
            Assert.Equal(5 * s.Stake, target.NetWorth - t, 2);
            Assert.Equal(5 * s.Stake, settled.StakesLost, 2);
        }

        [Fact]
        public void RaisingAStake_IsRefused_PastTheMax_WithoutTheCash_OnceInside_ForOutsiders_AndInTheVault()
        {
            var (coins, raids, crew, target) = Setup(3, new[] { PropertyKind.House, PropertyKind.House }, 0.0);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.JoinHeist(s, crew[1], target, Now);
            Assert.Throws<BadInputException>(() => raids.SetStake(s, crew[0], RaidRules.MaxStakeMultiple + 1));
            Assert.Throws<BadInputException>(() => raids.SetStake(s, crew[0], 0));
            Assert.Throws<BadInputException>(() => raids.SetStake(s, crew[0], 0.5 / s.Stake)); //half a dollar
            Assert.Throws<BadInputException>(() => raids.SetStake(s, crew[2], 2)); //not in the crew
            crew[1].NetWorth = s.Stake * 2;
            Assert.Throws<BadInputException>(() => raids.SetStake(s, crew[1], 3));
            raids.SetStake(s, crew[0], 3);
            raids.SetStake(s, crew[0], 1);
            Assert.Equal(s.Stake, s.StakeOf(s.Members[0]), 2); //1x is back to the usual stake
            raids.BreakIn(s, crew.Take(2).ToList(), target, Now);
            Assert.Throws<BadInputException>(() => raids.SetStake(s, crew[0], 2));

            var (_, vaultRaids, vaultCrew) = VaultSetup(1, 1_000_000);
            var vault = vaultRaids.PlanVault(1_000_000);
            vaultRaids.JoinHeist(vault, vaultCrew[0], null, Now);
            Assert.Throws<BadInputException>(() => vaultRaids.SetStake(vault, vaultCrew[0], 2));
        }

        [Fact]
        public void AMemberWhoRaisedThenSpentTheCash_IsDroppedAtTheBreakIn()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.0);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.JoinHeist(s, crew[1], target, Now);
            crew[1].NetWorth = 1_000_000;
            raids.SetStake(s, crew[1], 5);
            crew[1].NetWorth = s.Stake * 2;
            raids.BreakIn(s, crew, target, Now);
            Assert.Single(s.Members);
            Assert.Equal(crew[0].UserId, s.LeaderId);
        }

        [Fact]
        public void AnAmountTyped_BecomesAMultiple_AnyFractionUpToTheMax()
        {
            Assert.Equal(0.5, RaidService.MultipleFor(50, 100));
            Assert.Equal(2.99, RaidService.MultipleFor(299, 100), 6);
            Assert.Equal(RaidRules.MaxStakeMultiple, RaidService.MultipleFor(1_000_000, 100));
        }

        // ---- no minimum stake: the bag scales with the stakes

        [Fact]
        public void ThereIsNoMinimumStake_ALeaderOrJoinerWithLessCashStakesWhatTheyHave_ButNeedsADollar()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.Mansion }, 0.0);
            crew[0].NetWorth = 10_000_000; //the usual stake is what the rooms say, whatever the crew has
            var usual = raids.PlanHeist(crew[0], target, Now);
            crew[0].Cards.ForEach(c => c.RestedUntilUtcTicks = 0);

            crew[1].NetWorth = 500.5;
            Assert.True(crew[1].NetWorth < usual.Stake);
            raids.JoinHeist(usual, crew[1], target, Now);
            Assert.Equal(500, usual.StakeOf(usual.Members[1])); //all their cash in whole dollars, not the usual stake
            Assert.True(usual.StakeScale < 1 || usual.Members.Sum(usual.StakeOf) >= usual.Stake);

            var (_, raids2, crew2, target2) = Setup(2, new[] { PropertyKind.Mansion }, 0.0);
            crew2[1].NetWorth = 0.5; //under a dollar
            var plan = raids2.PlanHeist(crew2[0], target2, Now);
            Assert.Throws<BadInputException>(() => raids2.JoinHeist(plan, crew2[1], target2, Now));
            crew2[1].NetWorth = 1;
            raids2.JoinHeist(plan, crew2[1], target2, Now);
            Assert.Equal(1, plan.StakeOf(plan.Members[1]));
        }

        [Fact]
        public void TheBag_ScalesWithTheCrewsStake_AFullStakeCarriesTheWholeHaul()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House, PropertyKind.Shack }, 0.0);
            var full = raids.PlanHeist(crew[0], target, Now);
            Assert.Equal(1, full.StakeScale);
            Assert.Equal(full.FullHaul, full.ScaledHaul);

            crew[0].Cards.ForEach(c => c.RestedUntilUtcTicks = 0);
            var half = raids.PlanHeist(crew[0], target, Now.AddHours(1), stakeMultiple: 0.5);
            Assert.Equal(0.5, half.StakeScale, 2);
            Assert.Equal(Math.Floor(half.FullHaul * half.StakeScale), half.ScaledHaul);
            Assert.Equal(Math.Floor(half.Stake * 0.5), half.StakeOf(half.Members[0]));

            var big = raids.PlanHeist(crew[0], target, Now.AddHours(2), stakeMultiple: 5);
            Assert.Equal(1, big.StakeScale); //more than the usual stake carries no more than all of it
            Assert.Equal(big.FullHaul, big.ScaledHaul);
        }

        [Fact]
        public void StakesPoolAcrossTheCrew()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.0);
            var s = raids.PlanHeist(crew[0], target, Now, stakeMultiple: 0.5);
            Assert.Equal(0.5, s.StakeScale, 2);
            raids.JoinHeist(s, crew[1], target, Now); //the usual stake on top of half of it
            Assert.Equal(1, s.StakeScale);
            Assert.Equal(s.FullHaul, s.ScaledHaul);
        }

        [Fact]
        public void AHalfStakeHeist_TakesHalfTheHaul_HalfTheBountyAndHalfTheProtection_AndMoneyIsConserved()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House, PropertyKind.Shack }, 0.0);
            crew[0].NetWorth = 10_000_000;
            var data = coins.GetAll();
            data.MostWantedUserId = target.UserId;
            data.MostWantedSinceUtcTicks = Now.AddHours(-5).Ticks;
            double before = Total(coins);
            var s = raids.PlanHeist(crew[0], target, Now, stakeMultiple: 0.5);
            Assert.True(s.Bounty > 0);
            BreakInAndClearAll(raids, s, crew, target, Now);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.True(settled.Taken > 0);
            Assert.True(settled.Taken <= Math.Floor(s.FullHaul * 0.5) + 1);
            Assert.Equal(Math.Floor(s.Bounty * 0.5), settled.BountyTaken, 0);
            Assert.True(settled.Protected);
            double protectedTicks = target.HeistProtectedUntilUtcTicks - Now.Ticks;
            Assert.InRange(protectedTicks, RaidRules.PropertyProtection.Ticks * 0.45, RaidRules.PropertyProtection.Ticks * 0.55); //about half the usual protection
            Assert.Equal(before, Total(coins), 2);
        }

        [Fact]
        public void EveryDollarStaked_EarnsTheSameAfterTheFirstRoom_WhateverTheStake()
        {
            double Ratio(double multiple)
            {
                var s = new HeistSession { TargetId = 99, TargetName = "t", Stake = 50 };
                s.Members.Add(new HeistMember { UserId = 1, Name = "m", Power = 1e9, Stake = 50 * multiple });
                for (int i = 0; i < 5; i++) s.Rooms.Add(new HeistRoom { Label = "r", Kind = "HOUSE", Security = 1, Loot = 100 });
                s.Enter(() => 0.0);
                return s.Bag / s.StakeOf(s.Members[0]);
            }
            Assert.Equal(Ratio(1), Ratio(0.5), 1);
            Assert.Equal(Ratio(1), Ratio(0.2), 1);
            Assert.Equal(2, Ratio(1), 6); //a usual stake is half a room's loot
        }

        [Fact]
        public void AStakeADollarShort_ProtectsAlmostAsLong_AsAFullOne()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House, PropertyKind.Shack }, 0.0);
            crew[0].NetWorth = 10_000_000;
            double usual = raids.PlanHeist(crew[0], target, Now).Stake; //just planning, to read the usual stake
            var near = raids.PlanHeist(crew[0], target, Now, stakeAmount: usual - 1);
            BreakInAndClearAll(raids, near, crew, target, Now);
            var settled = raids.SettleHeist(near, crew, target, Now);
            Assert.True(settled.Protected);
            double hours = (target.HeistProtectedUntilUtcTicks - Now.Ticks) / (double)TimeSpan.TicksPerHour;
            Assert.True(hours > RaidRules.PropertyProtection.TotalHours * 0.9, $"protected {hours:0.0} h");
        }

        [Fact]
        public void ATinyStakeCaught_LosesOnlyThatStake()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.99);
            double r = crew[0].NetWorth, t = target.NetWorth, before = Total(coins);
            var s = raids.PlanHeist(crew[0], target, Now, stakeAmount: 10);
            Assert.Equal(10, s.StakeOf(s.Members[0]));
            raids.BreakIn(s, crew, target, Now);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(HeistEnd.Caught, s.End);
            Assert.Equal(10, r - crew[0].NetWorth, 2);
            Assert.Equal(10, target.NetWorth - t, 2);
            Assert.Equal(before, Total(coins), 2);
        }

        [Fact]
        public void AStakeUnderADollar_OrPastTheMax_IsRefused_AndASoloRevengeCanSetOne()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.0);
            Assert.Throws<BadInputException>(() => raids.PlanHeist(crew[0], target, Now, stakeAmount: 0.4));
            Assert.Throws<BadInputException>(() => raids.PlanHeist(crew[0], target, Now, stakeMultiple: RaidRules.MaxStakeMultiple + 1));
            var s = raids.PlanHeist(crew[0], target, Now, stakeAmount: 5);
            Assert.Equal(5, s.StakeOf(s.Members[0]));
            raids.SetStake(s, crew[0], 0.25);
            Assert.Equal(Math.Floor(s.Stake * 0.25), s.StakeOf(s.Members[0]));
        }

        [Fact]
        public void ALoneBetrayer_StillTakesTheWholeBag_WhateverTheStakes_AndTheVaultSplitsEvenly()
        {
            var s = Session(2, 1000);
            s.Members[0].Stake = 500; //5x
            s.End = HeistEnd.Betrayed;
            s.Members[1].Betrays = true;
            Assert.Equal(1, s.Shares()[2]);

            var vault = Session(2, 1000);
            vault.IsVault = true;
            vault.Members[0].Stake = 900;
            vault.Members[1].Stake = 100;
            vault.End = HeistEnd.Escaped;
            Assert.All(vault.Shares().Values, v => Assert.Equal(0.5, v, 6));
        }

        [Fact]
        public void ARichMemberJoining_RaisesThePunchDown_OfAPoorLeadersCrew()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.0);
            target.NetWorth = 20_000;
            crew[0].NetWorth = 15_000;
            crew[1].NetWorth = 10_000_000;
            var s = raids.PlanHeist(crew[0], target, Now);
            Assert.Equal(1, s.PunchDown);
            raids.JoinHeist(s, crew[1], target, Now);
            Assert.True(s.PunchDown > 1);
        }

        [Fact]
        public void AFightOverTheBag_TakesNothing()
        {
            var (coins, raids, crew, target) = Setup(2, new[] { PropertyKind.House }, 0.0);
            var s = raids.PlanHeist(crew[0], target, Now);
            raids.JoinHeist(s, crew[1], target, Now);
            BreakInAndClearAll(raids, s, crew, target, Now);
            s.Choose(1, true);
            s.Choose(2, true);
            s.Finish();
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.Equal(0, settled.Taken);
            Assert.Equal(200_000, target.NetWorth, 2);
            Assert.Equal(0, target.HeistProtectedUntilUtcTicks);
        }

        [Fact]
        public void TheMostWanted_IsFirstPlace_TheirBountyGrows_AndAGetawayTakesIt()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.0);
            Assert.True(raids.UpdateMostWanted(Now));
            Assert.Equal(target.UserId, coins.GetAll().MostWantedUserId);
            Assert.Equal(0, raids.MostWantedBountyOn(target, Now));
            double worth = Worth(target);
            Assert.Equal(Math.Floor(worth * 0.05), raids.MostWantedBountyOn(target, Now.AddHours(5)), 2);
            Assert.Equal(Math.Floor(worth * RaidRules.MostWantedMaxBounty), raids.MostWantedBountyOn(target, Now.AddHours(100)), 2);

            var later = Now.AddHours(5);
            var s = raids.PlanHeist(crew[0], target, later);
            Assert.True(s.Bounty > 0);
            BreakInAndClearAll(raids, s, crew, target, later);
            var settled = raids.SettleHeist(s, crew, target, later);
            Assert.Equal(s.Bounty, settled.BountyTaken, 2);
            Assert.Equal(settled.Taken + settled.BountyTaken, settled.Payouts[crew[0].UserId], 2);
            Assert.Equal(0, raids.MostWantedBountyOn(target, later)); //paid: it starts again
        }

        [Fact]
        public void OldRaidBounties_ArePaidBackToTheirOwners_Once()
        {
            var (coins, raids, crew, _) = Setup(1, new PropertyKind[0]);
            crew[0].Bounty = 1_234;
            raids.UpdateMostWanted(Now);
            Assert.Equal(51_234, crew[0].NetWorth, 2);
            Assert.Equal(0, crew[0].Bounty);
        }

        [Fact]
        public void RobbingSomeoneWithNoProperty_TakesTheStashFromTheirCash_AndMoneyIsConserved()
        {
            var (coins, raids, crew, target) = Setup(1, new PropertyKind[0], 0.0); //every room cleared
            double before = Total(coins);
            double targetBefore = target.NetWorth;
            var s = raids.PlanHeist(crew[0], target, Now);
            BreakInAndClearAll(raids, s, crew, target, Now);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.True(settled.Taken > 0);
            Assert.True(settled.Taken <= s.BagCap + settled.BountyTaken); //never more than the bag
            Assert.Equal(targetBefore - settled.Taken, target.NetWorth, 2);
            Assert.Equal(before, Total(coins), 2); //the robber's gain is the target's loss
        }

        [Fact]
        public void OneStashRoom_IsNotARealJob_SoItNeitherProtectsNorTakesTheBounty()
        {
            foreach (var places in new[] { new PropertyKind[0], new[] { PropertyKind.House } })
            {
                var (coins, raids, crew, target) = Setup(1, places, 0.0);
                crew[0].NetWorth = 10_000_000;
                var data = coins.GetAll();
                data.MostWantedUserId = target.UserId;
                data.MostWantedSinceUtcTicks = Now.AddHours(-5).Ticks;
                var s = raids.PlanHeist(crew[0], target, Now);
                Assert.True(s.Bounty > 0);
                raids.BreakIn(s, crew, target, Now);
                if (places.Length > 0) raids.GoDeeper(s); //both stash rooms of a house owner: still no property touched
                s.Run();
                var settled = raids.SettleHeist(s, crew, target, Now);

                Assert.True(settled.Taken > 0);
                Assert.Equal(0, settled.BountyTaken);
                Assert.False(settled.Protected);
            }
        }

        [Fact]
        public void EveryStashRoomOfSomeoneWithNoProperty_IsARealJob_ThatTakesTheBounty()
        {
            var (coins, raids, crew, target) = Setup(1, new PropertyKind[0], 0.0);
            crew[0].NetWorth = 10_000_000;
            var data = coins.GetAll();
            data.MostWantedUserId = target.UserId;
            data.MostWantedSinceUtcTicks = Now.AddHours(-5).Ticks;
            var s = raids.PlanHeist(crew[0], target, Now);
            BreakInAndClearAll(raids, s, crew, target, Now);
            var settled = raids.SettleHeist(s, crew, target, Now);

            Assert.True(settled.BountyTaken > 0);
            Assert.True(settled.Protected);
        }

        [Fact]
        public void Revenge_OnARaiderWithNoProperty_UsesTheStashRooms_AndIsTheirsAlone()
        {
            var (coins, raids, crew, target) = Setup(1, new[] { PropertyKind.House }, 0.0);
            var first = raids.PlanHeist(crew[0], target, Now);
            BreakInAndClearAll(raids, first, crew, target, Now);
            var settled = raids.SettleHeist(first, crew, target, Now);
            var robber = crew[0];

            var revenge = raids.PlanHeist(target, robber, Now.AddMinutes(5)); //the robber owns no property
            Assert.True(revenge.IsRevenge && revenge.Solo);
            Assert.Equal(target.UserId, Assert.Single(revenge.Members).UserId); //the avenger leads it alone
            Assert.Equal(RaidRules.StashRooms, revenge.Rooms.Count);
            Assert.All(revenge.Rooms, r => Assert.Equal("STASH", r.Kind));
            Assert.Equal(RaidRules.StashLoot(Worth(robber)), revenge.Rooms[0].Loot);
            double tookThen = target.RevengeTokens.Single(t => t.UserId == robber.UserId).Stake / RaidRules.StakeShare;
            Assert.Equal(Math.Min(Math.Floor(Worth(robber) * RaidRules.StashMaxLootShare), Math.Floor(tookThen)), revenge.BagCap); //hit back for what they took
        }

        // ---- the Vault

        private static double TotalWithJackpot(CoinService coins) => Total(coins) + coins.JackpotPool;

        private static (CoinService Coins, RaidService Raids, List<CoinAccount> Crew) VaultSetup(int robbers, double jackpot, params double[] rolls)
        {
            var (coins, raids, crew, _) = Setup(robbers, new PropertyKind[0], rolls);
            coins.GetAll().JackpotPool = jackpot;
            foreach (var a in crew) a.PrizeMoney = 0;
            return (coins, raids, crew);
        }

        [Fact]
        public void TheVault_HasFiveRoomsWorthAShareOfTheJackpotEach_AndNeedsAJackpot()
        {
            var (_, raids, _) = VaultSetup(1, 1_000_000);
            var s = raids.PlanVault(1_000_000);
            Assert.True(s.IsVault);
            Assert.Equal(RaidRules.VaultRooms, s.Rooms.Count);
            Assert.All(s.Rooms, r => Assert.Equal(1_000_000 * RaidRules.VaultRoomJackpotShare, r.Loot, 2));
            Assert.Equal(HeistSession.VaultCrew, s.Capacity);
            Assert.Null(raids.PlanVault(100)); //not worth robbing
        }

        [Fact]
        public void JoiningTheVault_StakesAShareOfYourWorth_AndNeedsAGang()
        {
            var (_, raids, crew) = VaultSetup(2, 1_000_000);
            var s = raids.PlanVault(1_000_000);
            raids.JoinHeist(s, crew[0], null, Now);
            Assert.Equal(RaidRules.VaultStake(50_000), s.Members[0].Stake);
            Assert.Equal(RaidRules.VaultMinStake, RaidRules.VaultStake(10_000));
            crew[1].Cards.Clear();
            Assert.Throws<BadInputException>(() => raids.JoinHeist(s, crew[1], null, Now));
        }

        [Fact]
        public void JoiningTheVault_DoesNotUseUpAnHoursRaidJob_AndIsNotStoppedByThree()
        {
            var (_, raids, crew) = VaultSetup(1, 1_000_000);
            var s = raids.PlanVault(1_000_000);
            crew[0].RecentRaidUtcTicks.AddRange(new long[] { Now.Ticks, Now.Ticks, Now.Ticks }); //three heists this hour
            raids.JoinHeist(s, crew[0], null, Now); //the Vault isn't a raid, so it still goes
            Assert.Equal(3, crew[0].RecentRaidUtcTicks.Count);
        }

        [Fact]
        public void AVaultLeaderWhoCantGoAtTheBreakIn_IsDropped_AndTheNextMemberLeads()
        {
            var (_, raids, crew) = VaultSetup(2, 1_000_000, 0.0);
            var s = raids.PlanVault(1_000_000);
            raids.JoinHeist(s, crew[0], null, Now);
            raids.JoinHeist(s, crew[1], null, Now);
            crew[0].NetWorth = 0; //spent the stake while it was being planned
            raids.BreakIn(s, crew, null, Now);

            Assert.Single(s.Members);
            Assert.Equal(crew[1].UserId, s.LeaderId);
            Assert.NotEqual(HeistStage.Planning, s.Stage);
        }

        [Fact]
        public void ACaughtVaultCrew_FeedsItsStakesToTheJackpot()
        {
            var (coins, raids, crew) = VaultSetup(2, 1_000_000, 0.99);
            double before = TotalWithJackpot(coins);
            var s = raids.PlanVault(coins.JackpotPool);
            raids.JoinHeist(s, crew[0], null, Now);
            raids.JoinHeist(s, crew[1], null, Now);
            raids.BreakIn(s, crew, null, Now);
            var settled = raids.SettleHeist(s, crew, null, Now);

            Assert.Equal(HeistEnd.Caught, s.End);
            Assert.Equal(1_000_000 + settled.StakesLost, coins.JackpotPool, 2);
            Assert.Equal(before, TotalWithJackpot(coins), 2);
        }

        [Fact]
        public void ACrewThatCracksTheVault_TakesTheBagOutOfTheJackpot_AsPrizeMoney()
        {
            var (coins, raids, crew) = VaultSetup(2, 1_000_000, 0.0);
            double before = TotalWithJackpot(coins);
            var s = raids.PlanVault(coins.JackpotPool);
            raids.JoinHeist(s, crew[0], null, Now);
            raids.JoinHeist(s, crew[1], null, Now);
            raids.BreakIn(s, crew, null, Now);
            s.Run();
            s.Finish(); //nobody chose: they split
            var settled = raids.SettleHeist(s, crew, null, Now);

            Assert.Equal(s.Rooms[0].Loot, settled.Taken, 2);
            Assert.Equal(1_000_000 - settled.Taken, coins.JackpotPool, 2);
            Assert.All(crew, a => Assert.Equal(settled.Taken / 2, a.PrizeMoney, 2)); //jackpot money can't go back in
            Assert.Equal(before, TotalWithJackpot(coins), 2);
            Assert.True(s.Rooms[0].Security > RaidRules.VaultBaseSecurity); //it rose with the crew
        }

        // ---- card drops

        [Fact]
        public void CardDrops_ComeEveryOneToTwoHours()
        {
            Assert.Equal(CardDrops.MinGap, CardDrops.NextGap(0));
            Assert.Equal(CardDrops.MaxGap, CardDrops.NextGap(1));
            Assert.InRange(CardDrops.NextGap(0.5), CardDrops.MinGap, CardDrops.MaxGap);
        }

        [Fact]
        public void ClaimingADrop_IsRefusedWithAFullGang_OrTooSoonAfterTheLast()
        {
            var account = new CoinAccount { UserId = 1, Name = "a" };
            Assert.Null(CardDrops.ClaimRefusal(account, Now));
            account.LastCardClaimUtcTicks = Now.AddMinutes(-30).Ticks;
            Assert.NotNull(CardDrops.ClaimRefusal(account, Now));
            Assert.Null(CardDrops.ClaimRefusal(account, Now.Add(CardDrops.ClaimCooldown)));
            account.LastCardClaimUtcTicks = 0;
            account.Cards.AddRange(Gang(GangRules.MaxCards));
            Assert.NotNull(CardDrops.ClaimRefusal(account, Now));
        }
    }
}
