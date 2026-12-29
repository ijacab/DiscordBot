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
    /// <summary>`.crash` end to end with a fake Discord: a launch settles at once, posts one message, and never leaves a bet open.</summary>
    public class CrashManagerTests
    {
        private sealed class FixedRandom : Random
        {
            private readonly double _value;
            public FixedRandom(double value) { _value = value; }
            public override double NextDouble() => _value;
        }

        /// <summary>A random whose first draw makes the rocket blow at about the given point (point = 0.97 / (1 - u)).</summary>
        private static Random Crashing(double at) => new FixedRandom(1 - (1 - CrashGame.HouseEdge) / at);

        private static (CrashManager Crash, BetManager Bets, CoinService Coins, CoinAccount Account, Mock<IMessageChannel> Channel, List<Embed> Posted) Setup(double cash = 10_000, bool sendFails = false)
        {
            var settings = new AppSettings { PrestigeDisabled = true };
            var coins = new CoinService(new LocalFileService(), settings);
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotPool = 0;
            var account = new CoinAccount { UserId = 81_001, Name = "pilot", NetWorth = cash };
            account.JackpotRollHour = DateTime.UtcNow.Ticks / TimeSpan.TicksPerHour; //no random jackpot rolls on the settled bet
            account.JackpotRollsThisHour = BetManager.JackpotRollsPerHour;
            account.LastGambleDate = DateTime.UtcNow.ToString("yyyyMMdd"); //no first-gamble daily roll to muddy the sums
            coins.GetAll().Accounts.Add(account);
            var bets = new BetManager(coins, new StockService(new LocalFileService(), coins), settings);
            var posted = new List<Embed>();
            var channel = new Mock<IMessageChannel>();
            channel.Setup(c => c.SendMessageAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Embed>(), It.IsAny<RequestOptions>(), It.IsAny<AllowedMentions>(),
                    It.IsAny<MessageReference>(), It.IsAny<MessageComponent>(), It.IsAny<ISticker[]>(), It.IsAny<Embed[]>(), It.IsAny<MessageFlags>(), It.IsAny<PollProperties>()))
                .Returns((string t, bool tts, Embed e, RequestOptions o, AllowedMentions a, MessageReference r, MessageComponent c, ISticker[] s, Embed[] es, MessageFlags f, PollProperties p) =>
                {
                    if (sendFails) throw new InvalidOperationException("no permission");
                    posted.Add(e);
                    return Task.FromResult(new Mock<IUserMessage>().Object);
                });
            return (new CrashManager(coins, bets, NullLogger<CrashManager>.Instance), bets, coins, account, channel, posted);
        }

        [Fact]
        public async Task ReachingTheTarget_PaysTheBetTimesIt_WithOneMessage()
        {
            var (crash, bets, _, account, channel, posted) = Setup();
            await crash.Launch(account, 1_000, 2, channel.Object, Crashing(50));
            Assert.Equal(11_000, account.NetWorth, 2);
            Assert.Contains("bailed out at 2x", Assert.Single(posted).Title);
            Assert.Empty(bets.InitiatedBetUserIds.ToList());
        }

        [Fact]
        public async Task BlowingFirst_LosesTheBet_AndFeedsTheJackpot()
        {
            var (crash, bets, coins, account, channel, posted) = Setup();
            await crash.Launch(account, 1_000, 5, channel.Object, Crashing(4.5));
            Assert.Equal(9_000, account.NetWorth, 2);
            Assert.Equal(1_000 * BetManager.JackpotLossShare, coins.JackpotPool, 2);
            Assert.Contains("aiming for 5x", Assert.Single(posted).Title);
            Assert.Empty(bets.InitiatedBetUserIds.ToList());
        }

        [Fact]
        public async Task AResultThatCantBePosted_IsStillSettled_AndSaysWhatHappened()
        {
            var (crash, bets, _, account, channel, _) = Setup(sendFails: true);
            var ex = await Assert.ThrowsAsync<BadInputException>(() => crash.Launch(account, 1_000, 2, channel.Object, Crashing(50)));
            Assert.Contains("bailed out", ex.Message);
            Assert.Equal(11_000, account.NetWorth, 2);
            Assert.Empty(bets.InitiatedBetUserIds.ToList()); //not stuck "already got a bet going"
        }

        [Fact]
        public async Task MoreThanYourCash_IsRefused_AndNothingMoves()
        {
            var (crash, bets, _, account, channel, posted) = Setup(cash: 500);
            await Assert.ThrowsAsync<BadInputException>(() => crash.Launch(account, 1_000, 2, channel.Object));
            Assert.Equal(500, account.NetWorth, 2);
            Assert.Empty(posted);
            Assert.Empty(bets.InitiatedBetUserIds.ToList());
        }
    }
}
