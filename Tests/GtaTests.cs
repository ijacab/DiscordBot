using Common.Services;
using Discord;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>`.gta`: the rules (pure) and the money flow around them.</summary>
    public class GtaTests
    {
        private static GtaCar Car(int id) => GtaGame.CarById(id);

        //---- rules ----

        [Fact]
        public void EveryGamble_IsPricedAtThePayback()
        {
            foreach (double multiple in GtaGame.Cars.Select(c => c.Multiple).Concat(GtaGame.ChaseMoves.Select(m => m.Multiple)).Append(GtaGame.RaceMultiple))
            {
                double chance = GtaGame.ChanceOf(multiple);
                Assert.InRange(chance, 0.001, 1);
                if (multiple > GtaGame.Payback)
                    Assert.Equal(GtaGame.Payback, chance * multiple, 9);
            }
        }

        [Fact]
        public void AnyOneMove_IsWorthLessThanTheHaulItRisks()
        {
            double haul = 12_345.67;
            foreach (var car in GtaGame.Cars)
            {
                var run = new GtaRun(haul);
                var step = run.Steal(car, 0);
                Assert.True(step.Chance * step.HaulAfter <= GtaGame.Payback * haul + step.Chance * 0.01, car.Name);
            }
            var raced = new GtaRun(haul);
            raced.Steal(Car(0), 0);
            double before = raced.Haul;
            var race = raced.Race(0);
            Assert.True(race.Chance * race.HaulAfter <= GtaGame.Payback * before + 0.01);
        }

        [Theory]
        [InlineData(0, 1)] //scooter, then sell
        [InlineData(1, 1)] //sedan, then sell
        [InlineData(0, 3)] //three scooters, then sell
        public void NoPlan_BeatsThePayback(int carId, int steals)
        {
            var random = new Random(1234 + carId * 10 + steals);
            double staked = 0, returned = 0;
            for (int i = 0; i < 200_000; i++)
            {
                var run = new GtaRun(100);
                staked += 100;
                for (int k = 0; k < steals && !run.Busted; k++) run.Steal(Car(carId), random.NextDouble());
                returned += run.Busted ? 0 : run.Sell();
            }
            double rate = returned / staked;
            Assert.InRange(rate, Math.Pow(GtaGame.Payback, steals) - 0.015, Math.Pow(GtaGame.Payback, steals) + 0.015);
        }

        [Fact]
        public void AGetaway_MultipliesTheHaul_AndHeatsThingsUp()
        {
            var run = new GtaRun(1_000);
            var step = run.Steal(Car(3), 0.0); //sports car: x4, 2 stars
            Assert.True(step.Survived);
            Assert.Equal(4_000, run.Haul, 2);
            Assert.Equal(2, run.Stars);
            Assert.Equal(1, run.Steals);
            Assert.False(run.Hunted);
        }

        [Fact]
        public void GettingCaught_TakesTheWholeHaul()
        {
            var run = new GtaRun(1_000);
            var step = run.Steal(Car(0), 0.99);
            Assert.False(step.Survived);
            Assert.True(run.Busted);
            Assert.Equal(0, run.Haul);
            Assert.Throws<BadInputException>(() => run.Steal(Car(0), 0));
        }

        [Fact]
        public void WithTheCopsOnYou_NothingElseWorksUntilTheyAreShaken()
        {
            var run = new GtaRun(1_000);
            run.Steal(Car(3), 0); //2 stars
            run.Steal(Car(2), 0); //+1 = 3 stars
            Assert.True(run.Hunted);

            Assert.Throws<BadInputException>(() => run.Steal(Car(0), 0));
            Assert.Throws<BadInputException>(() => run.Race(0));
            Assert.Throws<BadInputException>(() => run.Respray());
            Assert.Throws<BadInputException>(() => run.Sell());
            Assert.Equal(run.Haul, run.Sell(force: true), 2); //the idle sweep / the cap
        }

        [Fact]
        public void ShakingTheCops_ClearsTheStars_AndAFailureCostsEverything()
        {
            var run = new GtaRun(1_000);
            run.Steal(Car(5), 0); //cop car: 3 stars
            double haul = run.Haul;
            var bridge = GtaGame.MoveById(2);

            var step = run.Chase(bridge, 0);
            Assert.True(step.Survived);
            Assert.Equal(0, run.Stars);
            Assert.Equal(haul * 3, run.Haul, 2);

            var caught = new GtaRun(1_000);
            caught.Steal(Car(5), 0);
            Assert.False(caught.Chase(bridge, 0.9).Survived);
            Assert.True(caught.Busted);
            Assert.Throws<BadInputException>(() => new GtaRun(1_000).Chase(bridge, 0)); //not hunted
        }

        [Fact]
        public void Surrender_CostsAFee_AndClearsTheStars()
        {
            var run = new GtaRun(1_000);
            run.Steal(Car(5), 0);
            double haul = run.Haul;
            run.Surrender();
            Assert.Equal(0, run.Stars);
            Assert.Equal(haul * (1 - GtaGame.SurrenderFee), run.Haul, 2);
        }

        [Fact]
        public void Respray_TakesOneStarOff_ForAFee_AndNeedsHeat()
        {
            var run = new GtaRun(1_000);
            Assert.Throws<BadInputException>(() => run.Respray()); //no car
            run.Steal(Car(1), 0); //1 star
            double haul = run.Haul;
            run.Respray();
            Assert.Equal(0, run.Stars);
            Assert.Equal(haul * (1 - GtaGame.RespraySplash), run.Haul, 2);
            Assert.Throws<BadInputException>(() => run.Respray()); //not wanted any more
        }

        [Fact]
        public void TheHaul_StopsAtTheCap()
        {
            var run = new GtaRun(100);
            run.Steal(Car(7), 0); //x60
            run.Chase(GtaGame.MoveById(0), 0);
            run.Steal(Car(1), 0); //x1.8 would be 108
            Assert.Equal(10_000, run.Haul, 2);
            Assert.True(run.AtCap);
        }

        [Fact]
        public void TheStreet_HasFiveDifferentCars_CheapestFirst()
        {
            for (int seed = 0; seed < 200; seed++)
            {
                var street = GtaGame.Street(new Random(seed));
                Assert.Equal(GtaGame.StreetSize, street.Count);
                Assert.Equal(street.Count, street.Select(c => c.Id).Distinct().Count());
                Assert.Equal(street.OrderBy(c => c.Multiple).Select(c => c.Id), street.Select(c => c.Id));
            }
        }

        [Fact]
        public void CashCents_AreNeverRoundedUp()
        {
            Assert.Equal(12.34, GtaGame.Cents(12.34), 9);
            Assert.Equal(12.33, GtaGame.Cents(12.339), 9);
            var run = new GtaRun(0.99);
            run.Steal(Car(1), 0);
            Assert.Equal(1.78, run.Haul, 9); //0.99 x 1.8 = 1.782
        }

        [Fact]
        public void TheGarage_CountsKindsStolen_AndNamesALegend()
        {
            var record = new GtaRecord();
            foreach (var car in GtaGame.Cars.Take(GtaGame.Cars.Count - 1)) record.Stole(car);
            Assert.False(record.IsLegend);
            record.Stole(GtaGame.Cars.Last());
            record.Stole(GtaGame.Cars.Last());
            Assert.True(record.IsLegend);
            Assert.Equal(GtaGame.Cars.Count + 1, record.TotalStolen);
        }

        [Fact]
        public void CheatCodes_AreJustJokes()
        {
            Assert.NotNull(GtaFlavor.Cheat("hesoyam"));
            Assert.Null(GtaFlavor.Cheat("notacode"));
        }

        //---- what it looks like ----

        [Fact]
        public void TheScreens_FitDiscordsLimits()
        {
            Assert.True(GtaView.Help.Length <= 2000, $"help is {GtaView.Help.Length} characters");
            var channel = new Mock<IMessageChannel>();
            for (int seed = 0; seed < 100; seed++)
            {
                var random = new Random(seed);
                var session = new DiscordBot.Games.Models.GtaSession(7, "a long long long long name", 123_456_789.12, channel.Object, random);
                for (int stars = 0; stars < 2; stars++)
                {
                    var embed = GtaView.Playing(session);
                    Assert.InRange(embed.Description.Length, 1, 4000);
                    var rows = GtaView.Buttons(session).Components.OfType<ActionRowComponent>().ToList();
                    Assert.InRange(rows.Count, 1, 5);
                    foreach (var button in rows.SelectMany(r => r.Components).OfType<ButtonComponent>())
                    {
                        Assert.InRange(button.Label.Length, 1, 80);
                        Assert.InRange(button.CustomId.Length, 1, 100);
                    }
                    Assert.All(rows, r => Assert.InRange(r.Components.Count, 1, 5));
                    if (stars > 0) break;
                    var step = session.Run.Steal(session.Street.Last(), 0); //a big car: the next screen is the chase
                    session.AddLog(GtaFlavor.Describe(step, random));
                }
            }
        }

        [Fact]
        public void TheChaseScreen_OffersTheChaseMoves_AndSurrender()
        {
            var session = new DiscordBot.Games.Models.GtaSession(7, "a", 1_000, new Mock<IMessageChannel>().Object, new Random(1));
            session.Run.Steal(Car(5), 0);
            var ids = GtaView.Buttons(session).Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).OfType<ButtonComponent>().Select(b => b.CustomId).ToList();
            Assert.Equal(GtaGame.ChaseMoves.Count + 1, ids.Count);
            Assert.Contains(ids, id => id.StartsWith("gta:surrender:"));
            Assert.DoesNotContain(ids, id => id.StartsWith("gta:steal:"));
        }

        //---- money and flow ----

        private sealed class Table
        {
            public GtaManager Gta;
            public BetManager Bets;
            public CoinAccount Account;
            public Mock<IUserMessage> Message;
            public Mock<IMessageChannel> Channel;
            public Queue<double> Rolls = new Queue<double>();
        }

        private static Table Setup(ulong userId, double cash = 10_000)
        {
            var settings = new AppSettings { PrestigeDisabled = true };
            var coins = new CoinService(new LocalFileService(), settings);
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotPool = 0;
            var account = new CoinAccount { UserId = userId, Name = "thief", NetWorth = cash };
            account.JackpotRollHour = DateTime.UtcNow.Ticks / TimeSpan.TicksPerHour; //no random 3% jackpot rolls on the settled bet
            account.JackpotRollsThisHour = BetManager.JackpotRollsPerHour;
            coins.GetAll().Accounts.Add(account);
            var bets = new BetManager(coins, new StockService(new LocalFileService(), coins), settings);

            var table = new Table { Bets = bets, Account = account, Message = new Mock<IUserMessage>(), Channel = new Mock<IMessageChannel>() };
            table.Message.SetupGet(m => m.Id).Returns(userId + 5_000);
            table.Message.Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Returns(Task.CompletedTask);
            table.Channel.Setup(c => c.SendMessageAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Embed>(), It.IsAny<RequestOptions>(), It.IsAny<AllowedMentions>(),
                    It.IsAny<MessageReference>(), It.IsAny<MessageComponent>(), It.IsAny<ISticker[]>(), It.IsAny<Embed[]>(), It.IsAny<MessageFlags>(), It.IsAny<PollProperties>()))
                .ReturnsAsync(table.Message.Object);
            table.Gta = new GtaManager(coins, bets, NullLogger<GtaManager>.Instance) { SuspenseDelay = TimeSpan.Zero };
            table.Gta.NextRoll = () => table.Rolls.Count > 0 ? table.Rolls.Dequeue() : 0;
            return table;
        }

        [Fact]
        public async Task AStakeIsTaken_AndASecondJobIsRefused()
        {
            var t = Setup(79_001);
            await t.Gta.Start(t.Account, 1_000, t.Channel.Object);
            Assert.Equal(9_000, t.Account.NetWorth, 2);
            Assert.True(t.Gta.IsPlaying(79_001));
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Start(t.Account, 1_000, t.Channel.Object));
        }

        [Fact]
        public async Task StealingAndSelling_PaysTheHaul_AndClosesTheBet()
        {
            var t = Setup(79_002);
            await t.Gta.Start(t.Account, 1_000, t.Channel.Object);
            var session = t.Gta.SessionOf(79_002);
            session.Street = new List<GtaCar> { Car(3) };

            await t.Gta.Steal(79_002, 79_002 + 5_000, 3); //roll 0: gets away, x4
            await t.Gta.Sell(79_002, 79_002 + 5_000);

            Assert.Equal(9_000 + 4_000, t.Account.NetWorth, 2);
            Assert.False(t.Gta.IsPlaying(79_002));
            Assert.DoesNotContain(79_002UL, t.Bets.InitiatedBetUserIds.ToList());
            Assert.Equal(1, t.Account.Stats.Gta.Getaways);
            Assert.Equal(1, t.Account.Stats.Gta.Count(Car(3)));
            Assert.Equal(4_000, t.Account.Stats.Gta.BestHaul, 2);
            Assert.True(t.Account.Stats.Games.ContainsKey("GTA"));
        }

        [Fact]
        public async Task GettingCaught_LosesTheStake_AndClosesTheBet()
        {
            var t = Setup(79_003);
            await t.Gta.Start(t.Account, 1_000, t.Channel.Object);
            t.Gta.SessionOf(79_003).Street = new List<GtaCar> { Car(0) };
            t.Rolls.Enqueue(0.99);

            await t.Gta.Steal(79_003, 79_003 + 5_000, 0);

            Assert.Equal(9_000, t.Account.NetWorth, 2);
            Assert.False(t.Gta.IsPlaying(79_003));
            Assert.Equal(1, t.Account.Stats.Gta.Busts);
            Assert.DoesNotContain(79_003UL, t.Bets.InitiatedBetUserIds.ToList());
        }

        [Fact]
        public async Task ACapHaul_IsSoldOnTheSpot()
        {
            var t = Setup(79_004);
            await t.Gta.Start(t.Account, 100, t.Channel.Object);
            var session = t.Gta.SessionOf(79_004);
            ulong message = 79_004 + 5_000;

            session.Street = new List<GtaCar> { Car(7) };
            await t.Gta.Steal(79_004, message, 7); //x60, 4 stars: the cops are on you
            await t.Gta.Chase(79_004, message, 0);
            session.Street = new List<GtaCar> { Car(1) };
            await t.Gta.Steal(79_004, message, 1); //x1.8 would pass the cap

            Assert.False(t.Gta.IsPlaying(79_004));
            Assert.Equal(10_000 - 100 + 10_000, t.Account.NetWorth, 2);
        }

        [Fact]
        public async Task AnOldMessageOrACarThatLeft_IsRefused_WithoutChangingAnything()
        {
            var t = Setup(79_005);
            await t.Gta.Start(t.Account, 1_000, t.Channel.Object);
            t.Gta.SessionOf(79_005).Street = new List<GtaCar> { Car(0) };

            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Steal(79_005, 1, 0)); //another message
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Steal(79_005, 79_005 + 5_000, 7)); //not on this street
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Sell(79_005, 79_005 + 5_000)); //nothing to sell
            Assert.True(t.Gta.IsPlaying(79_005));
            Assert.Equal(0, t.Gta.SessionOf(79_005).Run.Steals);
        }

        [Fact]
        public async Task AJobLeftAlone_WithNoCar_GivesTheStakeBack()
        {
            var t = Setup(79_006);
            await t.Gta.Start(t.Account, 1_000, t.Channel.Object);
            Assert.Equal(0, await t.Gta.ExpireIdle(DateTime.UtcNow)); //still fresh

            Assert.Equal(1, await t.Gta.ExpireIdle(DateTime.UtcNow + GtaGame.IdleLimit + TimeSpan.FromSeconds(1)));
            Assert.Equal(10_000, t.Account.NetWorth, 2);
            Assert.False(t.Gta.IsPlaying(79_006));
            Assert.DoesNotContain(79_006UL, t.Bets.InitiatedBetUserIds.ToList());
        }

        [Fact]
        public async Task AJobLeftAlone_WithTheCopsOnYou_PaysTheSurrenderFeeBeforeSelling()
        {
            var t = Setup(79_007);
            await t.Gta.Start(t.Account, 1_000, t.Channel.Object);
            var session = t.Gta.SessionOf(79_007);
            session.Street = new List<GtaCar> { Car(5) };
            await t.Gta.Steal(79_007, 79_007 + 5_000, 5); //x12, 3 stars
            double haul = session.Run.Haul;

            await t.Gta.ExpireIdle(DateTime.UtcNow + GtaGame.IdleLimit + TimeSpan.FromSeconds(1));

            Assert.Equal(9_000 + GtaGame.Cents(haul * (1 - GtaGame.SurrenderFee)), t.Account.NetWorth, 2);
            Assert.Equal(1, t.Account.Stats.Gta.Surrenders);
            Assert.False(t.Gta.IsPlaying(79_007));
        }

        [Fact]
        public async Task ACaughtJobThatNeverSettled_IsSettledAsLost_NotRefunded()
        {
            var t = Setup(79_008);
            await t.Gta.Start(t.Account, 1_000, t.Channel.Object);
            t.Gta.SessionOf(79_008).Run.Steal(Car(0), 0.99); //caught, but the settle step never ran

            await t.Gta.ExpireIdle(DateTime.UtcNow + GtaGame.IdleLimit + TimeSpan.FromSeconds(1));

            Assert.Equal(9_000, t.Account.NetWorth, 2);
            Assert.Equal(1, t.Account.Stats.Gta.Busts);
            Assert.False(t.Gta.IsPlaying(79_008));
            Assert.DoesNotContain(79_008UL, t.Bets.InitiatedBetUserIds.ToList());
        }
    }
}
