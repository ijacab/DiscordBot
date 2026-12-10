using Common.Services;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    public class RaffleTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);

        private static CoinAccount Account(ulong id, double cash = 10_000, bool active = true) => new CoinAccount
        {
            UserId = id,
            Name = "user" + id,
            NetWorth = cash,
            LastActiveUtcTicks = active ? (Now - TimeSpan.FromMinutes(10)).Ticks : 0
        };

        private static RaffleService Service(params CoinAccount[] accounts)
        {
            //no Update is called, so the real coin file is never written
            var coinService = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coinService.GetAll().Accounts.Clear();
            coinService.GetAll().Accounts.AddRange(accounts);
            coinService.GetAll().JackpotPool = 0;
            coinService.GetAll().LastRaffleSlot = 0;
            return new RaffleService(coinService, new AppSettings { PrestigeDisabled = true }, a => a.NetWorth);
        }

        private static void Hold(CoinAccount account, string id) => account.Grant(id, Now);

        [Fact]
        public void Catalog_HasFifteenUniquePowerUps()
        {
            Assert.Equal(15, PowerUpCatalog.All.Count);
            Assert.Equal(PowerUpCatalog.All.Count, PowerUpCatalog.All.Select(p => p.Id).Distinct().Count());
            Assert.All(PowerUpCatalog.All, p => Assert.True(p.Weight > 0 && !string.IsNullOrEmpty(p.Description)));
        }

        [Fact]
        public void Pick_FollowsTheWeights()
        {
            Assert.Equal(PowerUpCatalog.All[0].Id, PowerUpCatalog.Pick(0).Id);
            Assert.Equal(PowerUpCatalog.All.Last().Id, PowerUpCatalog.Pick(0.9999999).Id);
        }

        [Fact]
        public void Slots_AreSixHoursLong()
        {
            var start = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc);
            long slot = RaffleService.SlotOf(start);
            Assert.Equal(slot, RaffleService.SlotOf(start.AddMinutes(359)));
            Assert.Equal(slot + 1, RaffleService.SlotOf(start.AddMinutes(360)));
            Assert.Equal(slot, RaffleService.SlotOf(RaffleService.NextRaffleUtc(start).AddSeconds(-1)));
            Assert.Equal(TimeSpan.FromHours(6), RaffleService.NextRaffleUtc(start.AddMinutes(360)) - RaffleService.NextRaffleUtc(start));
            Assert.Equal(start.AddHours(6), RaffleService.NextRaffleUtc(start));
            Assert.True(RaffleService.NextRaffleUtc(Now) > Now);
        }

        [Fact]
        public void Draw_OnlyEntersPlayersActiveInTheTwentyFourHoursBefore()
        {
            var stale = Account(1, active: false);
            var old = Account(2); old.LastActiveUtcTicks = (Now - TimeSpan.FromMinutes(24 * 60 + 1)).Ticks;
            var fresh = Account(3);
            var service = Service(stale, old, fresh);

            var result = service.Draw(Now, () => 0);

            Assert.NotNull(result);
            Assert.Equal(3UL, result.Winner.UserId);
            Assert.Equal(1, result.Entrants);
        }

        [Fact]
        public void OneAction_EntersTheNextFourDraws()
        {
            //acted at 11:30: entered in the 12:00, 18:00, 00:00 and 06:00 draws, not the 12:00 one a day later
            var player = Account(1); player.LastActiveUtcTicks = Now.AddMinutes(-30).Ticks;
            for (int draw = 0; draw < 4; draw++)
                Assert.True(RaffleService.IsEnteredIn(player, Now.AddHours(6 * draw)));
            Assert.False(RaffleService.IsEnteredIn(player, Now.AddHours(24)));
            Assert.Equal(4, RaffleService.MaxEnteredDraws);
            Assert.Equal(4, RaffleService.EnteredDrawCount(player, Now.AddMinutes(-30)));
            Assert.Equal(1, RaffleService.EnteredDrawCount(player, Now.AddHours(12).AddMinutes(10)));
            Assert.Equal(0, RaffleService.EnteredDrawCount(new CoinAccount(), Now));
        }

        [Fact]
        public void Draw_IsMeasuredFromTheDrawTimeNotWhenTheLoopRuns()
        {
            //acted 23h59m before the 12:00 draw, which the minute loop only got to at 12:02
            var player = Account(1); player.LastActiveUtcTicks = (Now - TimeSpan.FromMinutes(23 * 60 + 59)).Ticks;
            Assert.NotNull(Service(player).Draw(Now.AddMinutes(2), () => 0));

            //acted at 12:01, after the 12:00 draw ran: entered in the 18:00 one
            var late = Account(2); late.LastActiveUtcTicks = Now.AddMinutes(1).Ticks;
            Assert.True(RaffleService.IsEnteredInNextDraw(late, Now.AddMinutes(1)));
            var service = Service(late);
            service.Draw(Now, () => 0);
            Assert.NotNull(service.Draw(Now.AddHours(6).AddMinutes(1), () => 0));
        }

        [Fact]
        public void Draw_StillHappensAfterShorterSlotsWereSaved()
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            coins.GetAll().Accounts.Add(Account(1));
            coins.GetAll().LastRaffleSlot = RaffleService.SlotOf(Now) * 2 + 1; //a 30 minute slot number from the old schedule
            var service = new RaffleService(coins, new AppSettings { PrestigeDisabled = true }, a => a.NetWorth);

            Assert.NotNull(service.Draw(Now, () => 0));
            Assert.Equal(RaffleService.SlotOf(Now), coins.GetAll().LastRaffleSlot);
            Assert.Null(service.Draw(Now.AddMinutes(10), () => 0));
        }

        [Fact]
        public void Draw_PowerUpGoesOffStraightAway()
        {
            var player = Account(1);
            var service = Service(player);

            var result = service.Draw(Now, () => 0);

            Assert.Null(result.Kept);
            Assert.False(string.IsNullOrEmpty(result.Effect));
            Assert.Empty(player.HeldPowerUps);
            Assert.True(player.IsActive(result.Prize.Id, Now) || result.Prize.Kind == PowerUpKind.Instant);
            Assert.Contains("went off", RaffleService.Announcement(result));
        }

        [Fact]
        public void Draw_WinnerWithABetOpenKeepsThePowerUp()
        {
            var player = Account(1);
            var service = Service(player);

            var result = service.Draw(Now, () => 0, new[] { 1UL });

            Assert.NotNull(result.Kept);
            Assert.Single(player.HeldPowerUps);
            Assert.Contains("kept", RaffleService.Announcement(result));
        }

        [Fact]
        public void Draw_NobodyActive_GivesNothing()
        {
            var service = Service(Account(1, active: false));
            Assert.Null(service.Draw(Now, () => 0));
        }

        [Fact]
        public void Draw_HappensOncePerSlot()
        {
            var player = Account(1);
            var service = Service(player);

            Assert.NotNull(service.Draw(Now, () => 0));
            Assert.Null(service.Draw(Now.AddMinutes(10), () => 0));
            Assert.Null(service.Draw(Now.AddMinutes(359), () => 0));
            player.LastActiveUtcTicks = Now.AddMinutes(30).Ticks;
            Assert.NotNull(service.Draw(Now.AddMinutes(360), () => 0));
        }

        [Fact]
        public void Held_ExpiresAfterADayAndIsCapped()
        {
            var player = Account(1);
            Hold(player, PowerUpIds.Stimulus);
            player.Prune(Now.AddHours(23));
            Assert.Single(player.HeldPowerUps);
            player.Prune(Now.AddHours(25));
            Assert.Empty(player.HeldPowerUps);

            for (int i = 0; i < PowerUpCatalog.MaxHeld + 3; i++) Hold(player, PowerUpIds.Stimulus);
            Assert.Equal(PowerUpCatalog.MaxHeld, player.HeldPowerUps.Count);
        }

        [Fact]
        public void Charges_RunOut()
        {
            var player = Account(1);
            player.Start(PowerUpCatalog.Find(PowerUpIds.SafetyNet), Now);
            for (int i = 0; i < PowerUpCatalog.SafetyNetCharges; i++)
                Assert.True(player.TryConsumeCharge(PowerUpIds.SafetyNet, Now));
            Assert.False(player.TryConsumeCharge(PowerUpIds.SafetyNet, Now));
            Assert.False(player.IsActive(PowerUpIds.SafetyNet, Now));
        }

        [Fact]
        public void BetBonus_HotStreakAddsHalfOfTheNextFiveWins()
        {
            var player = Account(1);
            player.Start(PowerUpCatalog.Find(PowerUpIds.HotStreak), Now);
            Assert.Equal(0, player.BetBonus(baseWinnings: 0, betAmount: 1_000, Now)); //a loss doesn't use one
            for (int i = 0; i < 5; i++)
                Assert.Equal(500, player.BetBonus(baseWinnings: 2_000, betAmount: 1_000, Now));
            Assert.Equal(0, player.BetBonus(baseWinnings: 2_000, betAmount: 1_000, Now));
            Assert.False(player.IsActive(PowerUpIds.HotStreak, Now));
        }

        [Fact]
        public void BetBonus_OldTimedHotStreakRunsUntilItExpires()
        {
            var player = Account(1);
            player.ActivePowerUps.Add(new ActivePowerUp { Id = PowerUpIds.HotStreak, ExpiresAtTicks = Now.AddHours(2).Ticks, ChargesLeft = ActivePowerUp.Unlimited });
            for (int i = 0; i < 8; i++)
                Assert.Equal(500, player.BetBonus(2_000, 1_000, Now));
            Assert.Equal(0, player.BetBonus(2_000, 1_000, Now.AddHours(3)));
        }

        [Fact]
        public void BetBonus_GoldenTicketTriplesOneWin_WithNoCap()
        {
            var player = Account(1);
            player.Start(PowerUpCatalog.Find(PowerUpIds.GoldenTicket), Now);
            Assert.Equal(0, player.BetBonus(0, 1_000, Now)); //a loss keeps the ticket
            Assert.Equal(2_000, player.BetBonus(2_000, 1_000, Now));
            Assert.Equal(0, player.BetBonus(2_000, 1_000, Now)); //used up

            player.Start(PowerUpCatalog.Find(PowerUpIds.GoldenTicket), Now);
            Assert.Equal(198_000_000, player.BetBonus(100_000_000, 1_000_000, Now)); //extra is twice the win, however big
        }

        [Fact]
        public void BetBonus_SafetyNetRefundsThreeQuartersOfOneLoss()
        {
            var player = Account(1);
            player.Start(PowerUpCatalog.Find(PowerUpIds.SafetyNet), Now);
            Assert.Equal(0, player.BetBonus(2_000, 1_000, Now)); //a win doesn't use it
            Assert.Equal(750, player.BetBonus(0, 1_000, Now));
            Assert.Equal(0, player.BetBonus(0, 1_000, Now));
        }

        [Fact]
        public void BetBonus_OldSafetyNetWithFiveChargesCoversOneLoss()
        {
            var player = Account(1);
            player.ActivePowerUps.Add(new ActivePowerUp { Id = PowerUpIds.SafetyNet, ExpiresAtTicks = Now.AddHours(20).Ticks, ChargesLeft = 5 });
            Assert.Equal(750, player.BetBonus(0, 1_000, Now));
            Assert.Equal(0, player.BetBonus(0, 1_000, Now));
            Assert.False(player.IsActive(PowerUpIds.SafetyNet, Now));
        }

        [Fact]
        public void Shield_SoaksUpTwoAttacks_ThenIsGone()
        {
            var player = Account(1);
            player.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            Assert.True(player.IsShielded(Now.AddHours(30))); //an unused Shield keeps for 48 hours
            Assert.True(player.AbsorbAttack(Now));
            Assert.True(player.IsShielded(Now));
            Assert.True(player.AbsorbAttack(Now));
            Assert.False(player.IsShielded(Now));
            Assert.False(player.AbsorbAttack(Now));
        }

        [Fact]
        public void Shield_RunsOutAfterTwoDaysUnused()
        {
            var player = Account(1);
            player.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            Assert.True(player.IsShielded(Now.AddHours(47)));
            Assert.False(player.IsShielded(Now.AddHours(49)));
        }

        [Fact]
        public void Use_RejectsBadNumbers_AndKeepsTheList()
        {
            var player = Account(1);
            var service = Service(player);
            Assert.Throws<BadInputException>(() => service.ApplyUse(player, 1, Now, () => 0)); //nothing held

            Hold(player, PowerUpIds.Stimulus);
            Assert.Throws<BadInputException>(() => service.ApplyUse(player, 0, Now, () => 0));
            Assert.Throws<BadInputException>(() => service.ApplyUse(player, 2, Now, () => 0));
            Assert.Single(player.HeldPowerUps);
        }

        [Fact]
        public void Stimulus_HasAFloorButNoCeiling()
        {
            var poor = Account(1, cash: 100);
            var rich = Account(2, cash: 10_000_000);
            var service = Service(poor, rich);
            Hold(poor, PowerUpIds.Stimulus);
            Hold(rich, PowerUpIds.Stimulus);

            service.ApplyUse(poor, 1, Now, () => 0);
            service.ApplyUse(rich, 1, Now, () => 0);

            Assert.Equal(5_100, poor.NetWorth);
            Assert.Equal(11_000_000, rich.NetWorth); //10% of 10M, no ceiling
        }

        [Fact]
        public void BlueShell_StealsTwentyPercentFromFirst()
        {
            var leader = Account(1, cash: 100_000);
            var player = Account(2, cash: 1_000);
            var service = Service(leader, player);
            Hold(player, PowerUpIds.BlueShell);

            service.ApplyUse(player, 1, Now, () => 0);

            Assert.Equal(80_000, leader.NetWorth);
            Assert.Equal(21_000, player.NetWorth);
        }

        [Fact]
        public void BlueShell_IsRefusedForFirstPlace_AndKept()
        {
            var leader = Account(1, cash: 100_000);
            var other = Account(2, cash: 1_000);
            var service = Service(leader, other);
            Hold(leader, PowerUpIds.BlueShell);

            Assert.Throws<BadInputException>(() => service.ApplyUse(leader, 1, Now, () => 0));
            Assert.Single(leader.HeldPowerUps);
            Assert.Equal(100_000, leader.NetWorth);
        }

        [Fact]
        public void BlueShell_IsSoakedUpByAShield_AndUsedUp()
        {
            var leader = Account(1, cash: 100_000);
            var player = Account(2, cash: 1_000);
            leader.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            var service = Service(leader, player);
            Hold(player, PowerUpIds.BlueShell);

            string effect = service.ApplyUse(player, 1, Now, () => 0);

            Assert.Contains("Shield", effect);
            Assert.Equal(100_000, leader.NetWorth); //nothing taken
            Assert.Equal(1_000, player.NetWorth);
            Assert.Empty(player.HeldPowerUps); //the shell is spent
            Assert.True(leader.IsShielded(Now)); //one charge left
            Assert.False(leader.ActivePowerUps.Single(a => a.Id == PowerUpIds.Shield).ChargesLeft > 1);
        }

        [Fact]
        public void Pickpocket_TakesSixPercentFromEachVictim_AShieldSoaksUpItsShare()
        {
            var thief = Account(1, cash: 1_000);
            var rich = Account(2, cash: 10_000_000);
            var normal = Account(3, cash: 10_000);
            var shielded = Account(4, cash: 10_000);
            var inactive = Account(5, cash: 10_000, active: false);
            shielded.Start(PowerUpCatalog.Find(PowerUpIds.Shield), Now);
            var service = Service(thief, rich, normal, shielded, inactive);
            Hold(thief, PowerUpIds.Pickpocket);

            service.ApplyUse(thief, 1, Now, () => 0.5);

            Assert.Equal(10_000_000 - 600_000, rich.NetWorth);
            Assert.Equal(10_000 - 600, normal.NetWorth);
            Assert.Equal(10_000, shielded.NetWorth);
            Assert.Equal(10_000, inactive.NetWorth);
            Assert.Equal(1, shielded.ActivePowerUps.Single(a => a.Id == PowerUpIds.Shield).ChargesLeft); //it soaked up its share
            Assert.Equal(1_000 + 600_000 + 600, thief.NetWorth);
        }

        [Fact]
        public void JackpotDip_TakesThirtyPercentOfThePool()
        {
            var player = Account(1);
            var service = Service(player);
            service_Pool(service, 1_000);
            Hold(player, PowerUpIds.JackpotDip);

            service.ApplyUse(player, 1, Now, () => 0);

            Assert.Equal(10_300, player.NetWorth);
        }

        [Fact]
        public void JackpotDip_EmptyPoolIsRefused_AndKept()
        {
            var player = Account(1);
            var service = Service(player);
            Hold(player, PowerUpIds.JackpotDip);

            Assert.Throws<BadInputException>(() => service.ApplyUse(player, 1, Now, () => 0));
            Assert.Single(player.HeldPowerUps);
        }

        private static void service_Pool(RaffleService service, double amount)
        {
            //the service shares the CoinService it was built with, reached through the accounts it holds
            var field = typeof(RaffleService).GetField("_coinService", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            ((CoinService)field.GetValue(service)).GetAll().JackpotPool = amount;
        }

        [Fact]
        public void Stock_NoSpreadWithInsiderTrader()
        {
            var stock = new Stock { Symbol = "X", RiskTier = 5, Price = 10, FairPrice = 10, PreviousPrice = 10, BasePrice = 10 };
            Assert.True(stock.PreviewTrade(10, 0).Fill < stock.PreviewTrade(10).Fill);
            Assert.True(stock.PreviewTrade(-10, 0).Fill > stock.PreviewTrade(-10).Fill);
        }

        [Fact]
        public void Shield_RunsThenExpires_AndStacksCharges()
        {
            var player = Account(1);
            var shield = PowerUpCatalog.Find(PowerUpIds.Shield);
            player.Start(shield, Now);
            Assert.True(player.IsActive(PowerUpIds.Shield, Now.AddHours(47.9)));
            Assert.False(player.IsActive(PowerUpIds.Shield, Now.AddHours(48.1)));

            player.Start(shield, Now.AddHours(10)); //using another adds its charges and restarts the clock
            player.Start(shield, Now.AddHours(10));
            Assert.True(player.IsActive(PowerUpIds.Shield, Now.AddHours(40)));
            Assert.True(player.IsActive(PowerUpIds.Shield, Now.AddHours(57)));
            Assert.Equal(4, player.ActivePowerUps.Single(a => a.Id == PowerUpIds.Shield).ChargesLeft);
            Assert.False(player.IsActive(PowerUpIds.Shield, Now.AddHours(59)));
        }

        [Fact]
        public void Use_PicksTheNumberedItem_AndShiftsTheRest()
        {
            var player = Account(1);
            var service = Service(player);
            Hold(player, PowerUpIds.Shield);
            Hold(player, PowerUpIds.Stimulus);
            Hold(player, PowerUpIds.HotStreak);

            service.ApplyUse(player, 2, Now, () => 0); //the Stimulus

            Assert.Equal(new[] { PowerUpIds.Shield, PowerUpIds.HotStreak }, player.HeldPowerUps.Select(h => h.Id));
            Assert.Equal(15_000, player.NetWorth); //Stimulus: 10% of $10,000 is under the $5,000 floor
        }

        [Fact]
        public void Use_TimedBuffMovesToActive()
        {
            var player = Account(1);
            var service = Service(player);
            Hold(player, PowerUpIds.Shield);

            service.ApplyUse(player, 1, Now, () => 0);

            Assert.Empty(player.HeldPowerUps);
            Assert.True(player.IsActive(PowerUpIds.Shield, Now));
        }

        [Fact]
        public void TheCatalogIsTrimmedTo15_AndRemovedPowerUpsInOldSavesAreDropped()
        {
            Assert.Equal(15, PowerUpCatalog.All.Count);
            var player = Account(1);
            player.HeldPowerUps.Add(new HeldPowerUp { Id = "copycat", ExpiresAtTicks = Now.AddHours(5).Ticks });
            player.HeldPowerUps.Add(new HeldPowerUp { Id = PowerUpIds.Shield, ExpiresAtTicks = Now.AddHours(5).Ticks });
            player.ActivePowerUps.Add(new ActivePowerUp { Id = "frozen", ExpiresAtTicks = Now.AddHours(1).Ticks, ChargesLeft = ActivePowerUp.Unlimited });
            player.ActivePowerUps.Add(new ActivePowerUp { Id = "squatted", ExpiresAtTicks = Now.AddHours(1).Ticks, ChargesLeft = ActivePowerUp.Unlimited });

            player.Prune(Now);

            Assert.Equal(new[] { PowerUpIds.Shield }, player.HeldPowerUps.Select(h => h.Id));
            Assert.Empty(player.ActivePowerUps);
        }
    }
}
