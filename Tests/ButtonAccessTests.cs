using Common.Services;
using Discord;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using DiscordBot.Games.Models;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Discord.WebSocket;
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
    /// Someone else pressing a game's button. Every game must leave the owner's game exactly as it was (no money moved, no state
    /// changed) and say no, and a button must name the person it belongs to.
    /// </summary>
    public class ButtonAccessTests
    {
        private static BetManager Bets(CoinService coins) =>
            new BetManager(coins, new StockService(new LocalFileService(), coins), new AppSettings { PrestigeDisabled = true });

        private static CoinService NewCoins()
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotPool = 0;
            return coins;
        }

        private static CoinAccount Player(CoinService coins, ulong id, double cash = 10_000, int cards = 0)
        {
            var account = new CoinAccount { UserId = id, Name = "p" + id, NetWorth = cash };
            account.JackpotRollHour = DateTime.UtcNow.Ticks / TimeSpan.TicksPerHour;
            account.JackpotRollsThisHour = BetManager.JackpotRollsPerHour;
            account.LastGambleDate = DateTime.UtcNow.ToString("yyyyMMdd");
            for (int i = 0; i < cards; i++) account.Cards.Add(new BattlePerson { Name = $"c{i}", Level = 5 });
            coins.GetAll().Accounts.Add(account);
            return account;
        }

        private static Mock<IMessageChannel> Channel(Mock<IUserMessage> message)
        {
            var channel = new Mock<IMessageChannel>();
            channel.SetupGet(c => c.Id).Returns(555UL);
            channel.Setup(c => c.SendMessageAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Embed>(), It.IsAny<RequestOptions>(), It.IsAny<AllowedMentions>(),
                    It.IsAny<MessageReference>(), It.IsAny<MessageComponent>(), It.IsAny<ISticker[]>(), It.IsAny<Embed[]>(), It.IsAny<MessageFlags>(), It.IsAny<PollProperties>()))
                .ReturnsAsync(message.Object);
            channel.Setup(c => c.SendFilesAsync(It.IsAny<IEnumerable<FileAttachment>>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Embed>(),
                    It.IsAny<RequestOptions>(), It.IsAny<AllowedMentions>(), It.IsAny<MessageReference>(), It.IsAny<MessageComponent>(),
                    It.IsAny<ISticker[]>(), It.IsAny<Embed[]>(), It.IsAny<MessageFlags>(), It.IsAny<PollProperties>()))
                .ReturnsAsync(message.Object);
            return channel;
        }

        private static Mock<IUserMessage> Message(ulong id)
        {
            var message = new Mock<IUserMessage>();
            message.SetupGet(m => m.Id).Returns(id);
            message.Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Returns(Task.CompletedTask);
            return message;
        }

        private static IEnumerable<string> Ids(MessageComponent components) =>
            components.Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).OfType<ButtonComponent>().Select(b => b.CustomId);

        // ---- button owners

        [Fact]
        public void OnlyTheOwnerIsAllowed_AndAMissingOrBrokenOwnerIsRefused()
        {
            Assert.True(ButtonOwner.Allows(5, 5));
            Assert.False(ButtonOwner.Allows(5, 6));
            Assert.False(ButtonOwner.TryRead(Array.Empty<string>(), 0, out _));
            Assert.False(ButtonOwner.TryRead(new[] { "not-a-number" }, 0, out _));
            Assert.False(ButtonOwner.TryRead(new[] { "-4" }, 0, out _));
            Assert.False(ButtonOwner.TryRead(new[] { "" }, 0, out _));
            Assert.True(ButtonOwner.TryRead(new[] { "18446744073709551615" }, 0, out ulong max));
            Assert.Equal(ulong.MaxValue, max);
        }

        [Fact]
        public void EveryOwnerOnlyButton_NamesItsOwner()
        {
            ulong owner = 4_242;

            var slots = SlotView.Buttons(owner, 100, 5_000);
            foreach (string id in Ids(slots))
                AssertOwnedBy(id, owner);

            var run = new GtaRun(1_000);
            var session = new GtaSession(owner, "o", 1_000, new Mock<IMessageChannel>().Object, new Random(1));
            foreach (string id in Ids(GtaView.Buttons(session)))
                AssertOwnedBy(id, owner);
            session.Run.Steal(session.Street[0], 0);
            foreach (string id in Ids(GtaView.Buttons(session)))
                AssertOwnedBy(id, owner);
            foreach (string id in Ids(GtaView.Again(owner, 1.0 / 3)))
                AssertOwnedBy(id, owner);
            foreach (double target in CrashGame.QuickTargets.Append(7.25))
            {
                var crash = Ids(CrashManager.Buttons(ulong.MaxValue - 1, 1.0 / 3, target)).ToList();
                Assert.Equal(crash.Count, crash.Distinct().Count()); //Discord refuses a message with the same id twice
                Assert.All(crash, id => Assert.True(id.Length <= 100, id));
                Assert.All(crash, id => AssertOwnedBy(id, ulong.MaxValue - 1));
            }
            Assert.NotNull(run);
        }

        private static void AssertOwnedBy(string customId, ulong owner)
        {
            Assert.True(ComponentId.TryParse(customId, out _, out _, out string[] args), customId);
            Assert.True(ButtonOwner.TryRead(args, 0, out ulong named), customId);
            Assert.Equal(owner, named);
            Assert.False(ButtonOwner.Allows(named, owner + 1), customId);
        }

        [Fact]
        public void SharedButtons_AreMeantForEveryone()
        {
            //roulette and the lobbies act for whoever presses them, by design: none of them carries an owner
            foreach (string id in Ids(RouletteView.Buttons()))
            {
                Assert.True(ComponentId.TryParse(id, out string game, out _, out string[] args), id);
                Assert.Equal(MoneyComponents.Roulette, game);
                Assert.Empty(args);
            }
        }

        // ---- GTA

        private sealed class GtaTable
        {
            public GtaManager Gta;
            public CoinService Coins;
            public BetManager Bets;
            public Mock<IUserMessage> Message;
            public Mock<IMessageChannel> Channel;
        }

        private static GtaTable GtaSetup(params ulong[] players)
        {
            var coins = NewCoins();
            foreach (var id in players) Player(coins, id);
            var bets = Bets(coins);
            var message = Message(70_000);
            var table = new GtaTable { Coins = coins, Bets = bets, Message = message, Channel = Channel(message) };
            table.Gta = new GtaManager(coins, bets, NullLogger<GtaManager>.Instance) { SuspenseDelay = TimeSpan.Zero, NextRoll = () => 0 };
            return table;
        }

        [Fact]
        public async Task Gta_SomeoneElseCannotMoveMyJob()
        {
            var t = GtaSetup(82_001, 82_002);
            var me = t.Coins.GetAll().Accounts.First(a => a.UserId == 82_001);
            await t.Gta.Start(me, 1_000, t.Channel.Object);
            var session = t.Gta.SessionOf(82_001);
            double haul = session.Run.Haul;
            int edits = t.Message.Invocations.Count(i => i.Method.Name == nameof(IUserMessage.ModifyAsync));

            //they have no job of their own, so every move names nothing they own
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Steal(82_002, 70_000, session.Street[0].Id));
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Sell(82_002, 70_000));
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Race(82_002, 70_000));
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Surrender(82_002, 70_000));
            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Respray(82_002, 70_000));

            Assert.True(t.Gta.IsPlaying(82_001));
            Assert.Equal(haul, session.Run.Haul);
            Assert.Equal(edits, t.Message.Invocations.Count(i => i.Method.Name == nameof(IUserMessage.ModifyAsync)));
            Assert.Equal(9_000, me.NetWorth, 2);
            Assert.Equal(10_000, t.Coins.GetAll().Accounts.First(a => a.UserId == 82_002).NetWorth, 2);
        }

        [Fact]
        public async Task Gta_AnOldMessageCannotMoveTheCurrentJob()
        {
            var t = GtaSetup(82_011);
            var me = t.Coins.GetAll().Accounts.First();
            await t.Gta.Start(me, 1_000, t.Channel.Object);
            var session = t.Gta.SessionOf(82_011);

            await Assert.ThrowsAsync<BadInputException>(() => t.Gta.Steal(82_011, 70_001, session.Street[0].Id)); //another message's button
            Assert.True(t.Gta.IsPlaying(82_011));
            Assert.Contains(82_011UL, t.Bets.InitiatedBetUserIds.ToList());
        }

        [Fact]
        public async Task Gta_TwoPlayersHaveTwoSeparateJobs()
        {
            var coins = NewCoins();
            var a = Player(coins, 82_021);
            var b = Player(coins, 82_022);
            var bets = Bets(coins);
            var msgA = Message(71_000);
            var msgB = Message(72_000);
            var gta = new GtaManager(coins, bets, NullLogger<GtaManager>.Instance) { SuspenseDelay = TimeSpan.Zero, NextRoll = () => 0 };
            await gta.Start(a, 1_000, Channel(msgA).Object);
            await gta.Start(b, 2_000, Channel(msgB).Object);

            var sessionA = gta.SessionOf(82_021);
            sessionA.Street = new List<GtaCar> { GtaGame.CarById(3) };
            await gta.Steal(82_021, 71_000, 3);
            await gta.Sell(82_021, 71_000);

            Assert.False(gta.IsPlaying(82_021));
            Assert.True(gta.IsPlaying(82_022));         //b's job is untouched
            Assert.Contains(82_022UL, bets.InitiatedBetUserIds.ToList());
            Assert.Equal(8_000, b.NetWorth, 2);
            await Assert.ThrowsAsync<BadInputException>(() => gta.Sell(82_021, 72_000)); //a pressing b's message
            Assert.True(gta.IsPlaying(82_022));
        }

        [Fact]
        public async Task Gta_ADoubleClickSellsOnce()
        {
            var t = GtaSetup(82_031);
            var me = t.Coins.GetAll().Accounts.First();
            await t.Gta.Start(me, 1_000, t.Channel.Object);
            t.Gta.SessionOf(82_031).Street = new List<GtaCar> { GtaGame.CarById(3) };
            await t.Gta.Steal(82_031, 70_000, 3);

            var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
            {
                try { await t.Gta.Sell(82_031, 70_000); return true; }
                catch (BadInputException) { return false; }
            }));

            Assert.Equal(1, results.Count(r => r));
            Assert.Equal(9_000 + 4_000, me.NetWorth, 2);
            Assert.DoesNotContain(82_031UL, t.Bets.InitiatedBetUserIds.ToList());
        }

        // ---- slots

        [Fact]
        public void Slots_AMachineIsKeyedByItsMessage_NotByWhoPresses()
        {
            var coins = NewCoins();
            var owner = Player(coins, 82_041);
            Player(coins, 82_042);
            var slots = new SlotMachineManager(coins, Bets(coins), NullLogger<SlotMachineManager>.Instance);
            var session = slots.Open(owner.UserId, owner.Name, 100, 10_000);
            slots.Attach(73_000, session);

            Assert.True(slots.TryGet(73_000, out var found));
            Assert.Equal(82_041UL, found.UserId);                  //the session is the owner's whoever looks it up
            Assert.False(slots.TryGet(73_001, out _));             //an unknown message has no machine
            Assert.Equal(82_041UL, session.UserId);
        }

        // ---- gang fight

        private static (GangFightManager Fights, CoinService Coins, BetManager Bets, Mock<IMessageChannel> Channel) FightSetup(params ulong[] players)
        {
            var coins = NewCoins();
            foreach (var id in players) Player(coins, id, cards: 3);
            var bets = Bets(coins);
            var channel = Channel(Message(42));
            var fights = new GangFightManager(coins, bets, null, new Random(3)) { RoundPause = TimeSpan.Zero, LobbyTime = TimeSpan.FromHours(1) };
            return (fights, coins, bets, channel);
        }

        private static string OnlyFight(GangFightManager fights)
        {
            var field = typeof(GangFightManager).GetField("_fights", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return ((System.Collections.IDictionary)field.GetValue(fights)).Keys.Cast<string>().Single();
        }

        [Fact]
        public async Task GangFight_OnlyTheHostCanStartIt_AndAStrangerCannotLeaveForSomeone()
        {
            var (fights, coins, bets, channel) = FightSetup(83_001, 83_002, 83_003);
            Assert.Null(await fights.Open(coins.GetAll().Accounts[0], 1_000, channel.Object));
            string id = OnlyFight(fights);
            Assert.Null(await fights.Act(id, "join", 83_002, "p2"));

            string refused = await fights.Act(id, "start", 83_002, "p2"); //joined, but not the host
            Assert.Contains("Only", refused);
            Assert.Equal(1, fights.OpenFights);

            Assert.Equal("You're not in this fight.", await fights.Act(id, "leave", 83_003, "p3")); //never joined
            Assert.Equal(2, fights.Find(id).Fighters.Count);
            Assert.Equal(2, bets.InitiatedBetUserIds.Count);          //both antes are still held
            Assert.Equal(10_000, coins.GetAll().Accounts.First(a => a.UserId == 83_003).NetWorth, 2);
        }

        [Fact]
        public async Task GangFight_JoiningTwice_DoesNotTakeASecondAnte()
        {
            var (fights, coins, bets, channel) = FightSetup(83_011, 83_012);
            await fights.Open(coins.GetAll().Accounts[0], 1_000, channel.Object);
            string id = OnlyFight(fights);
            Assert.Null(await fights.Act(id, "join", 83_012, "p2"));
            Assert.Equal("You're already in this fight.", await fights.Act(id, "join", 83_012, "p2"));
            Assert.Equal(9_000, coins.GetAll().Accounts.First(a => a.UserId == 83_012).NetWorth, 2);
            Assert.Equal(2, fights.Find(id).Fighters.Count);
        }

        [Fact]
        public async Task GangFight_APressOnAnOldOrUnknownFight_ChangesNothing()
        {
            var (fights, coins, bets, channel) = FightSetup(83_021, 83_022);
            await fights.Open(coins.GetAll().Accounts[0], 1_000, channel.Object);
            Assert.Equal("That fight is over.", await fights.Act("nope", "join", 83_022, "p2"));
            Assert.Equal("That fight is over.", await fights.Act("nope", "start", 83_021, "p1"));
            Assert.Equal(1, fights.OpenFights);
            Assert.Single(bets.InitiatedBetUserIds);
        }

        [Fact]
        public async Task GangFight_AFinishedFightCannotBeJoinedOrStartedAgain()
        {
            var (fights, coins, bets, channel) = FightSetup(83_031, 83_032, 83_033);
            await fights.Open(coins.GetAll().Accounts[0], 1_000, channel.Object);
            string id = OnlyFight(fights);
            await fights.Act(id, "join", 83_032, "p2");
            await fights.Act(id, "start", 83_031, "p1");
            Assert.Equal(0, fights.OpenFights);

            Assert.Equal("That fight is over.", await fights.Act(id, "join", 83_033, "p3"));
            Assert.Equal("That fight is over.", await fights.Act(id, "start", 83_031, "p1"));
            Assert.Equal(10_000, coins.GetAll().Accounts.First(a => a.UserId == 83_033).NetWorth, 2);
            Assert.Empty(bets.InitiatedBetUserIds);
        }

        // ---- blackjack

        [Fact]
        public async Task Blackjack_AnOutsiderCannotHitStayOrStart()
        {
            var coins = NewCoins();
            var a = Player(coins, 84_001);
            Player(coins, 84_002);
            var bets = Bets(coins);
            var blackjack = new BlackjackManager(new DiscordSocketClient(), bets, coins);
            var channel = Channel(Message(74_000));
            GameContext Context(ulong id) => new GameContext { UserId = id, Username = $"p{id}", Channel = channel.Object, GuildId = 7 };
            try
            {
                await blackjack.CreateOrJoin(84_001, 1_000, Context(84_001));

                await Assert.ThrowsAsync<BadInputException>(() => blackjack.Hit(84_002, Context(84_002)));
                await Assert.ThrowsAsync<BadInputException>(() => blackjack.Stay(84_002, Context(84_002)));
                await Assert.ThrowsAsync<NotInGameException>(() => blackjack.Start(84_002, Context(84_002)));

                Assert.Single(blackjack.Games);
                Assert.False(blackjack.TryGetPlayer(84_002, out _));
                Assert.Equal(9_000, a.NetWorth, 2);
                Assert.Equal(10_000, coins.GetAll().Accounts.First(x => x.UserId == 84_002).NetWorth, 2);
                Assert.Single(bets.InitiatedBetUserIds);
            }
            finally
            {
                bets.InitiatedBetUserIds.Remove(84_001);
            }
        }

        // ---- heists

        [Fact]
        public async Task Heist_OnlyTheLeaderCanBreakInOrCallItOff_AndOutsidersCantChoose()
        {
            var coins = NewCoins();
            var leader = Player(coins, 85_001, 50_000, cards: 3);
            var joiner = Player(coins, 85_002, 50_000, cards: 3);
            Player(coins, 85_003, 50_000, cards: 3);
            var target = Player(coins, 85_099, 200_000, cards: 3);
            var bets = Bets(coins);
            var raids = new RaidService(coins, a => a.NetWorth - a.Debt, new Random(5));
            var heists = new HeistManager(coins, raids, bets, NullLogger<HeistManager>.Instance);
            var channel = Channel(Message(75_000));

            Assert.Null(await heists.Plan(leader, target, channel.Object));
            string id = OnlyHeist(heists);
            Assert.Null(await heists.Act(id, "join", 85_002, "p2"));

            Assert.Contains("Only", await heists.Act(id, "go", 85_002, "p2"));       //a crew member isn't the leader
            Assert.Contains("Only", await heists.Act(id, "go", 85_003, "p3"));       //nor is a stranger
            Assert.Contains("Only", await heists.Act(id, "cancel", 85_002, "p2"));
            Assert.Contains("Only", await heists.Act(id, "cancel", 85_003, "p3"));
            Assert.Contains("Only", await heists.Act(id, "run", 85_002, "p2"));
            Assert.Contains("Only", await heists.Act(id, "deeper", 85_003, "p3"));
            Assert.Equal("You're not in this crew.", await heists.Act(id, "choose", 85_003, "p3", "betray"));
            Assert.Equal("Join the crew first.", await heists.Act(id, "stake", 85_003, "p3", "2"));

            Assert.NotNull(heists.DashboardChannel(id));                            //it's still planned
            Assert.Equal(200_000, target.NetWorth, 2);                              //nothing was taken
            Assert.Equal(2, new[] { leader, joiner }.Count(m => bets.InitiatedBetUserIds.Contains(m.UserId) || m.NetWorth <= 50_000));
        }

        [Fact]
        public async Task Heist_AnOldHeistIdIsOver()
        {
            var coins = NewCoins();
            Player(coins, 85_011);
            var heists = new HeistManager(coins, new RaidService(coins, a => a.NetWorth, new Random(1)), Bets(coins), NullLogger<HeistManager>.Instance);
            Assert.Equal("That job is over.", await heists.Act("gone", "go", 85_011, "p"));
            Assert.Equal("That job is over.", await heists.Act("gone", "join", 85_011, "p"));
        }

        private static string OnlyHeist(HeistManager heists)
        {
            var field = typeof(HeistManager).GetField("_heists", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return ((System.Collections.IDictionary)field.GetValue(heists)).Keys.Cast<string>().Single();
        }
    }
}
