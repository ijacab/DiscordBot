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
    /// <summary>
    /// `.crash` end to end with a fake Discord: who can cash a rocket out, that a click pays once, that one player's rocket never
    /// touches another's, and that a refused edit doesn't end a flight.
    /// </summary>
    public class CrashManagerTests
    {
        private sealed class Pad
        {
            public CrashManager Crash;
            public BetManager Bets;
            public CoinService Coins;
            public Mock<IMessageChannel> Channel = new Mock<IMessageChannel>();
            public readonly Dictionary<ulong, Mock<IUserMessage>> Messages = new Dictionary<ulong, Mock<IUserMessage>>();
            public readonly List<MessageComponent> Posted = new List<MessageComponent>();
            public DateTime Clock = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            private ulong _nextMessage = 900_000;

            public CoinAccount Add(ulong userId, double cash = 10_000)
            {
                var account = new CoinAccount { UserId = userId, Name = "pilot" + userId, NetWorth = cash };
                account.JackpotRollHour = DateTime.UtcNow.Ticks / TimeSpan.TicksPerHour; //no random jackpot rolls on the settled bet
                account.JackpotRollsThisHour = BetManager.JackpotRollsPerHour;
                account.LastGambleDate = DateTime.UtcNow.ToString("yyyyMMdd"); //no first-gamble daily roll to muddy the sums
                Coins.GetAll().Accounts.Add(account);
                return account;
            }

            public Mock<IUserMessage> NewMessage()
            {
                var message = new Mock<IUserMessage>();
                message.SetupGet(m => m.Id).Returns(++_nextMessage);
                message.Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Returns(Task.CompletedTask);
                return message;
            }
        }

        private static Pad Setup()
        {
            var settings = new AppSettings { PrestigeDisabled = true };
            var pad = new Pad { Coins = new CoinService(new LocalFileService(), settings) };
            pad.Coins.GetAll().Accounts.Clear();
            pad.Coins.GetAll().JackpotPool = 0;
            pad.Bets = new BetManager(pad.Coins, new StockService(new LocalFileService(), pad.Coins), settings);
            pad.Crash = new CrashManager(pad.Coins, pad.Bets, NullLogger<CrashManager>.Instance)
            {
                TickEvery = TimeSpan.FromMilliseconds(15),
                Now = () => pad.Clock,
            };
            pad.Channel.Setup(c => c.SendMessageAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Embed>(), It.IsAny<RequestOptions>(), It.IsAny<AllowedMentions>(),
                    It.IsAny<MessageReference>(), It.IsAny<MessageComponent>(), It.IsAny<ISticker[]>(), It.IsAny<Embed[]>(), It.IsAny<MessageFlags>(), It.IsAny<PollProperties>()))
                .Returns((string t, bool tts, Embed e, RequestOptions o, AllowedMentions a, MessageReference r, MessageComponent c, ISticker[] s, Embed[] es, MessageFlags f, PollProperties p) =>
                {
                    var message = pad.NewMessage();
                    pad.Posted.Add(c);
                    pad.Messages[message.Object.Id] = message;
                    return Task.FromResult(message.Object);
                });
            return pad;
        }

        /// <summary>A random whose first draw makes the rocket blow at about the given point (point = 0.97 / (1 - u)).</summary>
        private static Random Crashing(double at) => new FixedRandom(1 - (1 - CrashGame.HouseEdge) / at);

        private sealed class FixedRandom : Random
        {
            private readonly double _value;
            public FixedRandom(double value) { _value = value; }
            public override double NextDouble() => _value;
        }

        private static async Task<ulong> Launch(Pad pad, CoinAccount account, double bet, double crashAt, double? auto = null)
        {
            await pad.Crash.Launch(account, bet, auto, pad.Channel.Object, Crashing(crashAt));
            return pad.Messages.Keys.Max();
        }

        /// <summary>Waits (up to 5 s) for something the background loop does, instead of sleeping a guessed time.</summary>
        private static async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
            Assert.True(condition(), "timed out waiting");
        }

        private static int Edits(Mock<IUserMessage> message) =>
            message.Invocations.Count(i => i.Method.Name == nameof(IUserMessage.ModifyAsync));

        // ---- who can cash out

        [Fact]
        public async Task SomeoneElsePressing_CannotCashOutMyRocket()
        {
            var pad = Setup();
            var me = pad.Add(81_001);
            pad.Add(81_002);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);

            Assert.False(await pad.Crash.CashOut(81_002, message)); //the other player's id: nothing of theirs to cash out
            Assert.False(await pad.Crash.CashOut(81_002));          //not even without a message id
            Assert.True(pad.Crash.IsFlying(81_001));                //mine is still up
            Assert.Contains(81_001UL, pad.Bets.InitiatedBetUserIds.ToList()); //and my bet is still open
            Assert.Equal(9_000, me.NetWorth, 2);
        }

        [Fact]
        public async Task SomeoneElsePressing_DoesNotStopMyRocketClimbing()
        {
            var pad = Setup();
            var me = pad.Add(81_011);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);

            for (int i = 0; i < 5; i++)
                await pad.Crash.CashOut(81_999, message);
            pad.Clock += TimeSpan.FromSeconds(5);
            await Until(() => Edits(pad.Messages[message]) >= 2); //it kept climbing after other people pressed its button

            Assert.True(pad.Crash.IsFlying(81_011));
        }

        [Fact]
        public async Task TheOwnersClick_PaysTheFrameOnScreen_AndClosesTheBet()
        {
            var pad = Setup();
            var me = pad.Add(81_021);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);
            pad.Clock += TimeSpan.FromSeconds(4);
            await Until(() => Edits(pad.Messages[message]) >= 1); //a frame reaches the channel

            Assert.True(await pad.Crash.CashOut(81_021, message));

            Assert.False(pad.Crash.IsFlying(81_021));
            Assert.DoesNotContain(81_021UL, pad.Bets.InitiatedBetUserIds.ToList());
            Assert.True(me.NetWorth > 9_000, "cashed out above the stake");
            Assert.InRange(me.NetWorth, 9_000 + 1_000 * 1.0 + 1, 9_000 + 1_000 * CrashGame.MultiplierAt(TimeSpan.FromSeconds(4)) + 0.01); //above the stake: a climbing frame was shown
        }

        [Fact]
        public async Task CashingOutTwice_PaysOnce()
        {
            var pad = Setup();
            var me = pad.Add(81_031);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);
            pad.Clock += TimeSpan.FromSeconds(3);
            await Until(() => Edits(pad.Messages[message]) >= 1);

            Assert.True(await pad.Crash.CashOut(81_031, message));
            double afterFirst = me.NetWorth;
            Assert.False(await pad.Crash.CashOut(81_031, message));
            Assert.Equal(afterFirst, me.NetWorth, 2);
        }

        [Fact]
        public async Task ManyClicksAtOnce_FromTheOwnerAndOthers_SettleExactlyOnce()
        {
            var pad = Setup();
            var me = pad.Add(81_041);
            for (ulong other = 81_042; other < 81_050; other++) pad.Add(other);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);
            pad.Clock += TimeSpan.FromSeconds(3);
            await Until(() => Edits(pad.Messages[message]) >= 1);

            var clicks = Enumerable.Range(0, 16).Select(i => Task.Run(() => pad.Crash.CashOut(i % 2 == 0 ? 81_041UL : 81_042UL + (ulong)(i % 7), message))).ToList();
            bool[] results = await Task.WhenAll(clicks);

            Assert.Equal(1, results.Count(r => r)); //only one click settled it: the rest were refused or too late
            Assert.Equal(1, pad.Messages[message].Invocations.Count(i => i.Method.Name == nameof(IUserMessage.ModifyAsync) && FinalEmbed(i)));
            Assert.DoesNotContain(81_041UL, pad.Bets.InitiatedBetUserIds.ToList());
            Assert.All(Enumerable.Range(81_042, 7), id => Assert.Equal(10_000, pad.Coins.GetAll().Accounts.First(a => a.UserId == (ulong)id).NetWorth, 2));
        }

        /// <summary>True for the edit that swapped in the "again" button, i.e. the final screen.</summary>
        private static bool FinalEmbed(IInvocation invocation)
        {
            var props = new MessageProperties();
            ((Action<MessageProperties>)invocation.Arguments[0])(props);
            return props.Components.IsSpecified;
        }

        [Fact]
        public async Task AButtonFromAnotherMessage_CannotCashOutTheCurrentRocket()
        {
            var pad = Setup();
            var me = pad.Add(81_051);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);

            Assert.False(await pad.Crash.CashOut(81_051, message + 777)); //an old flight's message
            Assert.True(pad.Crash.IsFlying(81_051));
            Assert.True(await pad.Crash.CashOut(81_051, message));
        }

        // ---- two rockets at once

        [Fact]
        public async Task TwoPlayersFlying_AreIndependent()
        {
            var pad = Setup();
            var a = pad.Add(81_061);
            var b = pad.Add(81_062);
            ulong ma = await Launch(pad, a, 1_000, crashAt: 50);
            ulong mb = await Launch(pad, b, 2_000, crashAt: 50);
            pad.Clock += TimeSpan.FromSeconds(4);
            await Until(() => Edits(pad.Messages[ma]) >= 1 && Edits(pad.Messages[mb]) >= 1);

            Assert.True(await pad.Crash.CashOut(81_061, ma));
            Assert.False(pad.Crash.IsFlying(81_061));
            Assert.True(pad.Crash.IsFlying(81_062));                           //b is untouched
            Assert.Contains(81_062UL, pad.Bets.InitiatedBetUserIds.ToList());
            Assert.Equal(8_000, b.NetWorth, 2);

            Assert.False(await pad.Crash.CashOut(81_061, mb)); //a pressing b's button does nothing to b
            Assert.True(pad.Crash.IsFlying(81_062));
            Assert.True(await pad.Crash.CashOut(81_062, mb));
        }

        [Fact]
        public async Task AMessageThatCantBePostedForOne_DoesNotAffectTheOther()
        {
            var pad = Setup();
            var a = pad.Add(81_071);
            var b = pad.Add(81_072);
            ulong ma = await Launch(pad, a, 1_000, crashAt: 50);
            ulong mb = await Launch(pad, b, 1_000, crashAt: 50);
            pad.Messages[ma].Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Throws(new InvalidOperationException("gone"));
            pad.Clock += TimeSpan.FromSeconds(2);
            await Until(() => Edits(pad.Messages[mb]) >= 2); //b keeps getting frames while a's edits are refused

            Assert.True(pad.Crash.IsFlying(81_072));
            Assert.True(await pad.Crash.CashOut(81_072, mb));
            Assert.True(b.NetWorth > 9_000);
        }

        [Fact]
        public async Task ASecondRocket_IsRefused_WhileOneIsFlying()
        {
            var pad = Setup();
            var me = pad.Add(81_081);
            await Launch(pad, me, 1_000, crashAt: 50);
            await Assert.ThrowsAsync<BadInputException>(() => pad.Crash.Launch(me, 1_000, null, pad.Channel.Object, Crashing(50)));
            Assert.Equal(9_000, me.NetWorth, 2); //the second stake was never taken
        }

        // ---- the loop

        [Fact]
        public async Task ARocketThatBlows_LosesTheStake_AndFreesThePlayer()
        {
            var pad = Setup();
            var me = pad.Add(81_091);
            ulong message = await Launch(pad, me, 1_000, crashAt: 1.2);
            pad.Clock += TimeSpan.FromSeconds(60); //well past the crash point
            await Until(() => !pad.Crash.IsFlying(81_091) && !pad.Bets.InitiatedBetUserIds.Contains(81_091UL));

            Assert.DoesNotContain(81_091UL, pad.Bets.InitiatedBetUserIds.ToList());
            Assert.Equal(9_000, me.NetWorth, 2);
            Assert.True(pad.Coins.GetAll().JackpotPool > 0, "a lost bet feeds the jackpot");
            Assert.False(await pad.Crash.CashOut(81_091, message)); //pressing it afterwards does nothing
            Assert.Equal(9_000, me.NetWorth, 2);
        }

        [Fact]
        public async Task AnAutoTarget_PaysItself_WithNoClick()
        {
            var pad = Setup();
            var me = pad.Add(81_101);
            await Launch(pad, me, 1_000, crashAt: 50, auto: 2.0);
            pad.Clock += TimeSpan.FromSeconds(10); //e^(0.12 x 10) = 3.3x
            await Until(() => !pad.Crash.IsFlying(81_101) && !pad.Bets.InitiatedBetUserIds.Contains(81_101UL));

            Assert.Equal(9_000 + 2_000, me.NetWorth, 2);
        }

        [Fact]
        public async Task OneRefusedEdit_DoesNotEndTheFlight()
        {
            var pad = Setup();
            var me = pad.Add(81_111);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);
            var edits = pad.Messages[message];
            edits.SetupSequence(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>()))
                .Returns(Task.FromException(new InvalidOperationException("rate limited")))
                .Returns(Task.CompletedTask).Returns(Task.CompletedTask).Returns(Task.CompletedTask).Returns(Task.CompletedTask);
            pad.Clock += TimeSpan.FromSeconds(3);
            await Until(() => Edits(edits) >= 3); //the refused frame and the ones after it

            Assert.True(pad.Crash.IsFlying(81_111), "a single failed frame must not settle the round");
            Assert.True(await pad.Crash.CashOut(81_111, message));
        }

        [Fact]
        public async Task ADeadMessage_EndsTheFlightAfterSeveralRefusedEdits()
        {
            var pad = Setup();
            var me = pad.Add(81_121);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);
            pad.Messages[message].Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Returns(Task.FromException(new InvalidOperationException("deleted")));
            pad.Clock += TimeSpan.FromSeconds(3);
            await Until(() => !pad.Crash.IsFlying(81_121) && !pad.Bets.InitiatedBetUserIds.Contains(81_121UL)); //it doesn't hang open forever

            Assert.DoesNotContain(81_121UL, pad.Bets.InitiatedBetUserIds.ToList());
        }

        [Fact]
        public async Task WhenTheLaunchMessageFails_TheStakeIsReturned_AndNoRoundOpens()
        {
            var pad = Setup();
            var me = pad.Add(81_131);
            pad.Channel.Setup(c => c.SendMessageAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Embed>(), It.IsAny<RequestOptions>(), It.IsAny<AllowedMentions>(),
                    It.IsAny<MessageReference>(), It.IsAny<MessageComponent>(), It.IsAny<ISticker[]>(), It.IsAny<Embed[]>(), It.IsAny<MessageFlags>(), It.IsAny<PollProperties>()))
                .ThrowsAsync(new InvalidOperationException("no permission"));

            await Assert.ThrowsAsync<BadInputException>(() => pad.Crash.Launch(me, 1_000, 1.5, pad.Channel.Object, Crashing(50)));

            Assert.False(pad.Crash.IsFlying(81_131));
            Assert.DoesNotContain(81_131UL, pad.Bets.InitiatedBetUserIds.ToList());
            Assert.Equal(10_000, me.NetWorth, 2);
            Assert.Equal(0, pad.Coins.GetAll().JackpotPool, 2);
            Assert.False(await pad.Crash.CashOut(81_131, 12345)); //no button exists to press
        }

        [Fact]
        public async Task AFinalScreenThatFailsOnce_IsRetried_AndTheMoneyIsPaidOnce()
        {
            var pad = Setup();
            var me = pad.Add(81_151);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);
            pad.Clock += TimeSpan.FromSeconds(3);
            await Until(() => Edits(pad.Messages[message]) >= 1);
            pad.Messages[message].SetupSequence(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>()))
                .Returns(Task.FromException(new InvalidOperationException("hiccup")))
                .Returns(Task.CompletedTask);

            Assert.True(await pad.Crash.CashOut(81_151, message));

            Assert.Equal(1, pad.Messages[message].Invocations.Count(i => i.Method.Name == nameof(IUserMessage.ModifyAsync) && FinalEmbed(i)) - 1); //the first final edit was refused, the retry went through
            Assert.False(await pad.Crash.CashOut(81_151, message));
            Assert.True(me.NetWorth > 9_000);
        }

        // ---- the buttons

        [Fact]
        public async Task TheCashOutButton_CarriesTheOwner_AndTheAgainButtonToo()
        {
            var pad = Setup();
            var me = pad.Add(81_141);
            ulong message = await Launch(pad, me, 1_000, crashAt: 50);

            string flying = pad.Posted[0].Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).OfType<ButtonComponent>().Single().CustomId;
            Assert.True(ComponentId.TryParse(flying, out string game, out string action, out string[] args));
            Assert.Equal(CrashManager.ComponentGame, game);
            Assert.Equal("out", action);
            Assert.True(ButtonOwner.TryRead(args, 0, out ulong owner));
            Assert.Equal(81_141UL, owner);
            Assert.True(ButtonOwner.Allows(owner, 81_141));
            Assert.False(ButtonOwner.Allows(owner, 81_142)); //someone else's click is refused before any money moves

            await pad.Crash.CashOut(81_141, message);
            var final = pad.Messages[message].Invocations.Where(i => i.Method.Name == nameof(IUserMessage.ModifyAsync)).Select(i =>
            {
                var props = new MessageProperties();
                ((Action<MessageProperties>)i.Arguments[0])(props);
                return props;
            }).Last(p => p.Components.IsSpecified);
            string again = final.Components.Value.Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).OfType<ButtonComponent>().Single().CustomId;
            Assert.True(ComponentId.TryParse(again, out _, out string againAction, out string[] againArgs));
            Assert.Equal("again", againAction);
            Assert.True(ButtonOwner.TryRead(againArgs, 0, out ulong againOwner));
            Assert.Equal(81_141UL, againOwner);
        }
    }
}
