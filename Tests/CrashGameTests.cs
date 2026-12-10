using Common.Helpers;
using Discord;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using System;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using Xunit;

namespace Tests
{
    public class CrashGameTests
    {
        [Fact]
        public async Task ClimbingFrame_IsNotSentOnceTheRoundIsFinished()
        {
            var message = new Mock<IUserMessage>();
            message.Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Returns(Task.CompletedTask);
            var round = new CrashRound { UserId = 1, Name = "t", Bet = 100, CrashAt = 5, LaunchedAt = DateTime.UtcNow, Message = message.Object };

            await CrashManager.Tick(round, 1.5);
            message.Verify(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>()), Times.Once);

            round.Finished = true; // the player cashed out: the final screen is up and must stay
            await CrashManager.Tick(round, 1.6);
            message.Verify(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>()), Times.Once);
        }

        [Theory]
        [InlineData("5t", 25)]
        [InlineData("1T", 5)]
        [InlineData("2h", 120)]
        public void StockWindow_ReadsTicksAndDurations(string text, int minutes)
        {
            Assert.True(DurationParser.TryParseWindow(text, TimeSpan.FromMinutes(5), out var span));
            Assert.Equal(TimeSpan.FromMinutes(minutes), span);
        }

        [Theory]
        [InlineData("0t")]
        [InlineData("t")]
        [InlineData("1.5t")]
        [InlineData("5x")]
        public void StockWindow_RejectsBadTicks(string text)
        {
            Assert.False(DurationParser.TryParseWindow(text, TimeSpan.FromMinutes(5), out _));
        }

        [Theory]
        [InlineData(1.5)]
        [InlineData(2)]
        [InlineData(5)]
        [InlineData(20)]
        public void EveryTarget_PaysBackTheSameOnAverage(double target)
        {
            var random = new Random(4_242);
            const int launches = 400_000;
            double paid = 0;
            for (int i = 0; i < launches; i++)
                if (CrashGame.CrashPoint(random.NextDouble()) >= target) paid += target;
            Assert.InRange(paid / launches, 0.95, 0.99); //97%, give or take the sampling
        }

        [Fact]
        public void AFewBlowUpOnThePad_AndNoneGoPastTheCap()
        {
            var random = new Random(9);
            var points = Enumerable.Range(0, 200_000).Select(_ => CrashGame.CrashPoint(random.NextDouble())).ToList();
            Assert.InRange(points.Count(p => p <= 1) / 200_000.0, 0.025, 0.035);
            Assert.All(points, p => Assert.InRange(p, 1, CrashGame.MaxMultiplier));
        }

        [Fact]
        public void Multiplier_ClimbsFromOne()
        {
            Assert.Equal(1, CrashGame.MultiplierAt(TimeSpan.Zero));
            Assert.InRange(CrashGame.MultiplierAt(TimeSpan.FromSeconds(6)), 2.0, 2.1);
            Assert.Equal(CrashGame.MaxMultiplier, CrashGame.MultiplierAt(TimeSpan.FromMinutes(5)));
        }

        [Fact]
        public void CashedAt_PaysTheAutoTargetTheClockOrNothing()
        {
            var auto = new CrashRound { Bet = 100, CrashAt = 3, AutoCashOut = 2 };
            Assert.Equal(2, CrashManager.CashedAt(auto, 2.3));            //the loop noticed late: still the target
            var tooGreedy = new CrashRound { Bet = 100, CrashAt = 1.8, AutoCashOut = 2 };
            Assert.Null(CrashManager.CashedAt(tooGreedy, 1.9));            //blew before the target
            var manual = new CrashRound { Bet = 100, CrashAt = 3 };
            Assert.Equal(1.5, CrashManager.CashedAt(manual, 1.5));
            Assert.Null(CrashManager.CashedAt(manual, 3));
            var moon = new CrashRound { Bet = 100, CrashAt = CrashGame.MaxMultiplier };
            Assert.Equal(CrashGame.MaxMultiplier, CrashManager.CashedAt(moon, CrashGame.MaxMultiplier));
        }

        [Fact]
        public void AClick_PaysTheFrameOnScreen_NotTheClock()
        {
            var shownRound = new CrashRound { Bet = 100, CrashAt = 3, Message = new Mock<IUserMessage>().Object, Shown = 1.5 };
            Assert.Equal(1.5, CrashManager.CashedAt(shownRound, 2.2, clicked: true));   //the clock ran ahead: pays what was shown
            var blownUnseen = new CrashRound { Bet = 100, CrashAt = 1.8, Message = new Mock<IUserMessage>().Object, Shown = 1.5 };
            Assert.Equal(1.5, CrashManager.CashedAt(blownUnseen, 2.2, clicked: true));  //it blew, but the player hasn't been shown that
            var onThePad = new CrashRound { Bet = 100, CrashAt = 1.0, Message = new Mock<IUserMessage>().Object };
            Assert.Null(CrashManager.CashedAt(onThePad, 1.0, clicked: true));           //blew up on the launch frame
            var noMessage = new CrashRound { Bet = 100, CrashAt = 3 };
            Assert.Equal(1.4, CrashManager.CashedAt(noMessage, 1.4, clicked: true));    //nothing was shown: the clock stands in
        }

        [Fact]
        public async Task Tick_RecordsTheFrameOnlyOnceItWasSent()
        {
            var message = new Mock<IUserMessage>();
            message.SetupSequence(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>()))
                .Returns(Task.CompletedTask).Returns(Task.FromException(new InvalidOperationException("edit failed")));
            var round = new CrashRound { UserId = 1, Name = "t", Bet = 100, CrashAt = 9, LaunchedAt = DateTime.UtcNow, Message = message.Object };
            Assert.Equal(1.0, round.Shown);
            await CrashManager.Tick(round, 1.4);
            Assert.Equal(1.4, round.Shown);
            await Assert.ThrowsAsync<InvalidOperationException>(() => CrashManager.Tick(round, 1.7));
            Assert.Equal(1.4, round.Shown); //the player never saw 1.7
        }

        [Fact]
        public void ClickingOnFrames_StillPaysBackNinetySevenPercent()
        {
            //A player who always clicks on the first frame at or above a target: frames are only sent while the rocket is up.
            var random = new Random(12345);
            foreach (double target in new[] { 1.0, 1.5, 2.0, 5.0 })
            {
                double paid = 0; int rounds = 400_000;
                for (int i = 0; i < rounds; i++)
                {
                    double crashAt = CrashGame.CrashPoint(random.NextDouble());
                    double frame = 1.0; //the launch frame
                    double t = 0;
                    while (frame < target && CrashGame.MultiplierAt(TimeSpan.FromSeconds(t + CrashGame.TickEvery.TotalSeconds)) < crashAt)
                    {
                        t += CrashGame.TickEvery.TotalSeconds;
                        frame = CrashGame.MultiplierAt(TimeSpan.FromSeconds(t));
                    }
                    if (frame >= target && frame < crashAt) paid += frame; //clicked on a frame they saw
                    else if (frame >= target && target <= 1.0 && crashAt > 1.0) paid += frame;
                }
                Assert.InRange(paid / rounds, 0.95, 0.99);
            }
        }

        [Theory]
        [InlineData("2x", 2)]
        [InlineData("1.5", 1.5)]
        public void Targets_Parse(string text, double expected)
        {
            Assert.True(CrashGame.TryParseTarget(text, out double t));
            Assert.Equal(expected, t);
        }

        [Theory]
        [InlineData("1x")]
        [InlineData("0.5x")]
        [InlineData("NaNx")]
        [InlineData("500x")]
        public void BadTargets_DontParse(string text) => Assert.False(CrashGame.TryParseTarget(text, out _));
    }
}
