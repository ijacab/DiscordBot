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
        public void Payout_IsTheBetTimesTheTarget_OrNothing()
        {
            Assert.Equal(200, CrashGame.Payout(100, 2, 2));      //got exactly there
            Assert.Equal(200, CrashGame.Payout(100, 2, 57.3));   //the target, not where it blew
            Assert.Equal(0, CrashGame.Payout(100, 2, 1.99));
            Assert.Equal(0, CrashGame.Payout(100, 1.01, 1));     //blew up on the pad
            Assert.Equal(10_000, CrashGame.Payout(100, CrashGame.MaxMultiplier, CrashGame.CrashPoint(0.9999999)));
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
