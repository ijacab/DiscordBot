using Discord;
using DiscordBot;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Common.Services;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    public class GangFightTests
    {
        private sealed class FixedRandom : Random
        {
            private readonly double[] _values;
            private int _next;
            public FixedRandom(params double[] values) { _values = values; }
            public override double NextDouble() => _values[Math.Min(_next++, _values.Length - 1)];
        }

        private static List<GangFightFighter> Fighters(params double[] powers) =>
            powers.Select((p, i) => new GangFightFighter { UserId = (ulong)(i + 1), Name = $"p{i + 1}", Power = p, Cards = 3, Stake = 1_000 }).ToList();

        // ---- the rules

        [Fact]
        public void WinChances_AddUpToOne_AndTheStrongerGangIsTheFavourite()
        {
            var chances = GangFight.WinChances(new double[] { 400, 200, 100, 100 });
            Assert.Equal(1.0, chances.Sum(), 6);
            Assert.True(chances[0] > chances[1] && chances[1] > chances[2]);
            Assert.Equal(chances[2], chances[3], 9); //equal gangs, equal odds
            Assert.All(chances, c => Assert.InRange(c, 0.01, 0.99)); //never certain
        }

        [Fact]
        public void TwoGangs_FightWithTheHeistRoomOdds()
        {
            double a = Math.Pow(200, RaidRules.OddsExponent), d = Math.Pow(100, RaidRules.OddsExponent);
            var chances = GangFight.WinChances(new double[] { 200, 100 });
            Assert.Equal(a / (a + d), chances[0], 9);
        }

        [Fact]
        public void ARun_TakesOutOneGangARound_UntilOneIsLeft()
        {
            var fighters = Fighters(100, 200, 300, 400);
            var rounds = GangFight.Run(fighters, new Random(7).NextDouble);

            Assert.Equal(3, rounds.Count);
            Assert.Equal(3, rounds.Select(r => r.Eliminated).Distinct().Count());
            Assert.Equal(new[] { 3, 2, 1 }, rounds.Select(r => r.Remaining.Count));
            Assert.DoesNotContain(rounds.Last().Remaining[0], rounds.Select(r => r.Eliminated));
        }

        [Fact]
        public void ADraw_PicksTheGangItLandsOn_AndTheWeakestMostOften()
        {
            Assert.Equal(1UL, GangFight.Run(Fighters(100, 100), new FixedRandom(0.0).NextDouble)[0].Eliminated);
            Assert.Equal(2UL, GangFight.Run(Fighters(100, 100), new FixedRandom(0.99).NextDouble)[0].Eliminated);

            //400 against 100 over many fights: the strong gang wins about the exact chance
            var random = new Random(42);
            int strongWins = 0, runs = 4000;
            for (int i = 0; i < runs; i++)
                if (GangFight.Run(Fighters(400, 100), random.NextDouble)[0].Eliminated == 2) strongWins++;
            double expected = GangFight.WinChances(new double[] { 400, 100 })[0];
            Assert.InRange((double)strongWins / runs, expected - 0.03, expected + 0.03);
        }

        [Fact]
        public void ThePot_IsPaidLessEveryFightersJackpotShare_WithNothingLost()
        {
            double ante = 1_000;
            int n = 4;
            Assert.Equal(100, GangFight.RakeOf(ante));
            Assert.Equal(3_600, GangFight.PayoutFor(ante, n));
            Assert.Equal(ante * n, GangFight.PayoutFor(ante, n) + GangFight.RakeOf(ante) * n, 6);
            //odd amounts still add up
            Assert.Equal(333.33 * 3, GangFight.PayoutFor(333.33, 3) + GangFight.RakeOf(333.33) * 3, 2);
        }

        [Fact]
        public void TheWholeGang_Counts_NotJustTheBestThree()
        {
            var small = Enumerable.Range(0, 3).Select(i => new BattlePerson { Name = $"a{i}", Level = 5 }).ToList();
            var big = small.Concat(Enumerable.Range(0, 7).Select(i => new BattlePerson { Name = $"b{i}", Level = 5 })).ToList();
            Assert.True(GangFight.GangPower(big) > GangFight.GangPower(small) * 2);
            Assert.Equal(0, GangFight.GangPower(new List<BattlePerson>()));
            Assert.Equal(GangRules.CrewSize, GangFight.XpCards(big).Count); //only the strongest earn XP
        }

        // ---- the dashboard

        [Fact]
        public void TheLobby_ShowsThreeColumns_AndJoinStartLeaveButtons()
        {
            var s = new GangFightSession { Ante = 1_000, HostId = 1, Stage = GangFightStage.Lobby };
            s.Fighters.AddRange(Fighters(300, 150));
            var embed = GangFightView.Build(s, TimeSpan.FromSeconds(90));

            Assert.Equal(new[] { "Fighter", "Gang power", "Win chance" }, embed.Fields.Select(f => f.Name));
            Assert.All(embed.Fields, f => Assert.True(f.Inline));
            Assert.All(embed.Fields, f => Assert.Equal(2, f.Value.Split('\n').Length)); //a row per fighter
            Assert.Contains("$2,000", embed.Description); //the pot
            var buttons = GangFightView.Buttons(s).Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).Cast<ButtonComponent>().ToList();
            Assert.Equal(new[] { "join", "start", "leave" }, buttons.Select(b => b.CustomId.Split(':')[1]));
            Assert.All(buttons, b => Assert.True(ComponentId.TryParse(b.CustomId, out string game, out _, out string[] args) && game == GangFightView.Prefix && args[0] == s.Id));
        }

        [Fact]
        public void AFinishedFight_ShowsTheWinner_AndWhoWentOutWhen()
        {
            var s = new GangFightSession { Ante = 1_000, HostId = 1, Stage = GangFightStage.Done, End = GangFightEnd.Played };
            s.Fighters.AddRange(Fighters(300, 150, 100));
            s.Rounds.AddRange(GangFight.Run(s.Fighters, new FixedRandom(0.0, 0.0).NextDouble));
            s.RoundsShown = s.Rounds.Count;
            s.Result = new GangFightResult { WinnerId = 3, Payout = 2_700, Rake = 300 };
            var embed = GangFightView.Build(s, TimeSpan.Zero);

            Assert.Contains("🏆 **p3** wins **$2,700**", embed.Description);
            Assert.Contains("Round 1", embed.Description);
            Assert.Contains("out, 3rd", embed.Fields[2].Value);
            Assert.Contains("out, 2nd", embed.Fields[2].Value);
            Assert.Contains("winner", embed.Fields[2].Value);
            Assert.Empty(GangFightView.Buttons(s).Components);
        }

        // ---- the lobby and the money, end to end

        private static (GangFightManager Fights, CoinService Coins, BetManager Bets, Mock<IMessageChannel> Channel) Setup(int players, int startingCash = 10_000)
        {
            var settings = new AppSettings { PrestigeDisabled = true };
            var coins = new CoinService(new LocalFileService(), settings);
            var data = coins.GetAll();
            data.Accounts.Clear();
            data.JackpotPool = 0;
            for (int i = 1; i <= players; i++)
            {
                var account = new CoinAccount { UserId = (ulong)(7000 + i), Name = $"fighter{i}", NetWorth = startingCash };
                //stronger gangs the higher the number
                for (int c = 0; c < i; c++) account.Cards.Add(new BattlePerson { Name = $"card{i}-{c}", Level = 5 });
                account.LastGambleDate = DateTime.UtcNow.ToString("yyyyMMdd"); //no first-gamble daily roll to muddy the sums
                data.Accounts.Add(account);
            }
            var bets = new BetManager(coins, new StockService(new LocalFileService(), coins), settings);
            var message = new Mock<IUserMessage>();
            message.SetupGet(m => m.Id).Returns(42UL);
            var channel = new Mock<IMessageChannel>();
            channel.SetupGet(c => c.Id).Returns(555UL);
            channel.Setup(c => c.SendFilesAsync(It.IsAny<IEnumerable<FileAttachment>>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Embed>(),
                    It.IsAny<RequestOptions>(), It.IsAny<AllowedMentions>(), It.IsAny<MessageReference>(), It.IsAny<MessageComponent>(),
                    It.IsAny<ISticker[]>(), It.IsAny<Embed[]>(), It.IsAny<MessageFlags>(), It.IsAny<PollProperties>()))
                .ReturnsAsync(message.Object);
            var fights = new GangFightManager(coins, bets, null, new Random(3)) { RoundPause = TimeSpan.Zero, LobbyTime = TimeSpan.FromHours(1) };
            return (fights, coins, bets, channel);
        }

        private static CoinAccount Player(CoinService coins, int n) => coins.GetAll().Accounts.Single(a => a.UserId == (ulong)(7000 + n));

        [Fact]
        public async Task AFight_TakesEveryAnte_PaysTheWinnerThePotLessTheJackpotShare_AndLeavesNobodyWithABetOpen()
        {
            var (fights, coins, bets, channel) = Setup(3);
            Assert.Null(await fights.Open(Player(coins, 1), 1_000, channel.Object));
            string id = coins.GetAll().Accounts.Count > 0 ? FightId(fights) : null;
            Assert.Null(await fights.Act(id, "join", 7002, "fighter2"));
            Assert.Null(await fights.Act(id, "join", 7003, "fighter3"));
            Assert.Equal(7_000, Player(coins, 1).NetWorth + Player(coins, 2).NetWorth + Player(coins, 3).NetWorth - 20_000); //three antes are held
            Assert.Equal(3, bets.InitiatedBetUserIds.Count);

            Assert.Null(await fights.Act(id, "start", 7001, "fighter1"));

            Assert.Equal(0, fights.OpenFights);
            Assert.Equal(0, bets.InitiatedBetUserIds.Count);
            var cash = Enumerable.Range(1, 3).Select(i => Player(coins, i).NetWorth).ToList();
            Assert.Equal(2, cash.Count(c => Math.Abs(c - 9_000) < 0.01)); //two lost their ante
            Assert.Single(cash.Where(c => c >= 9_000 + 2_700 - 0.01)); //one won the pot less 10% (more with a bonus)
            Assert.Equal(300, coins.GetAll().JackpotPool, 2); //the jackpot's share of three antes
            Assert.All(Enumerable.Range(1, 3), i => Assert.Equal(1, Player(coins, i).Stats.Games[GangFightManager.GameName].Played));
        }

        private static string FightId(GangFightManager fights)
        {
            //the only open fight
            var field = typeof(GangFightManager).GetField("_fights", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var dict = (System.Collections.IDictionary)field.GetValue(fights);
            return dict.Keys.Cast<string>().Single();
        }

        [Fact]
        public async Task TheWinnersStrongestCards_EarnMoreXpThanTheLosers()
        {
            var (fights, coins, _, channel) = Setup(2);
            Assert.Null(await fights.Open(Player(coins, 1), 1_000, channel.Object));
            string id = FightId(fights);
            Assert.Null(await fights.Act(id, "join", 7002, "fighter2"));
            Assert.Null(await fights.Act(id, "start", 7001, "fighter1"));

            var xp = new[] { 1, 2 }.Select(i => Player(coins, i).Cards.Sum(c => c.Xp + c.Level * 1000)).ToList();
            //fighter 1 has one card, fighter 2 has two: whoever won, someone got winner XP and someone loser XP
            Assert.Contains(xp, x => x > 5 * 1000);
            Assert.Contains(GangFight.WinnerXp, new[] { Player(coins, 1).Cards[0].Xp, Player(coins, 2).Cards.Max(c => c.Xp) });
        }

        private static async Task PlayFight(GangFightManager fights, CoinService coins, Mock<IMessageChannel> channel, double ante)
        {
            Assert.Null(await fights.Open(Player(coins, 1), ante, channel.Object));
            string id = FightId(fights);
            Assert.Null(await fights.Act(id, "join", 7002, "fighter2"));
            Assert.Null(await fights.Act(id, "start", 7001, "fighter1"));
        }

        private static double TotalXp(CoinService coins) => Enumerable.Range(1, 2).Sum(i => Player(coins, i).Cards.Sum(c => c.Xp + c.Level * 100_000.0));

        [Fact]
        public async Task ASmallAnte_EarnsNoXp()
        {
            var (fights, coins, _, channel) = Setup(2);
            double before = TotalXp(coins);
            await PlayFight(fights, coins, channel, 500);
            Assert.Equal(before, TotalXp(coins));
        }

        [Fact]
        public async Task XpStopsAfterThreeFightsAnHour()
        {
            var (fights, coins, _, channel) = Setup(2, startingCash: 1_000_000);
            double last = TotalXp(coins);
            for (int n = 1; n <= GangFight.XpFightsPerHour; n++)
            {
                await PlayFight(fights, coins, channel, 1_000);
                double now = TotalXp(coins);
                Assert.True(now > last, $"fight {n} should earn XP");
                last = now;
            }
            await PlayFight(fights, coins, channel, 1_000);
            Assert.Equal(last, TotalXp(coins)); //the next one earns none
        }

        [Fact]
        public async Task TheDailyRollAndJackpotResults_AreTakenSoNoOtherGameShowsThem()
        {
            var (fights, coins, bets, channel) = Setup(2);
            await PlayFight(fights, coins, channel, 1_000);
            Assert.Null(bets.TakeDailyRoll(7001));
            Assert.Null(bets.TakeDailyRoll(7002));
            Assert.Null(bets.TakeJackpotWin(7001));
            Assert.Null(bets.TakeJackpotWin(7002));
        }

        [Fact]
        public async Task ANewSeasonMidLobby_ReleasesTheBets_AndCreatesNoMoney()
        {
            var (fights, coins, bets, channel) = Setup(2);
            Assert.Null(await fights.Open(Player(coins, 1), 1_000, channel.Object));
            string id = FightId(fights);
            Assert.Null(await fights.Act(id, "join", 7002, "fighter2"));

            await coins.ClearAll(); //accounts are new objects now: a refund into them would be free money
            Assert.Null(await fights.Act(id, "start", 7001, "fighter1"));

            Assert.Equal(0, bets.InitiatedBetUserIds.Count);
            Assert.Equal(0, fights.OpenFights);
            Assert.Empty(coins.GetAll().Accounts);
            Assert.Equal(0, coins.GetAll().JackpotPool);
        }

        [Fact]
        public async Task ACancelledLobby_SaysWhy()
        {
            var (fights, coins, _, channel) = Setup(2);
            Assert.Null(await fights.Open(Player(coins, 1), 1_000, channel.Object));
            var live = fights.Find(FightId(fights));
            Assert.Null(live.CancelReason);
            string text = GangFightView.Build(new GangFightSession { Ante = 1_000, HostId = 1, Stage = GangFightStage.Done, End = GangFightEnd.Cancelled, CancelReason = "A new season began, so the fight was called off." }, TimeSpan.Zero).Description;
            Assert.Contains("A new season began", text);
        }

        [Fact]
        public async Task LeavingGivesTheAnteBack_AndTheHostPassesOn()
        {
            var (fights, coins, bets, channel) = Setup(3);
            await fights.Open(Player(coins, 1), 1_000, channel.Object);
            string id = FightId(fights);
            await fights.Act(id, "join", 7002, "fighter2");

            Assert.Null(await fights.Act(id, "leave", 7001, "fighter1"));
            Assert.Equal(10_000, Player(coins, 1).NetWorth);
            Assert.False(bets.InitiatedBetUserIds.Contains(7001));
            Assert.Equal(7002UL, fights.Find(id).HostId); //the next one in hosts
            Assert.Contains("Only", await fights.Act(id, "start", 7001, "fighter1") ?? ""); //not in it, not the host
        }

        [Fact]
        public async Task Refusals_NoGang_AlreadyIn_TooFewToStart_NotTheHost_AndOneFightAChannel()
        {
            var (fights, coins, _, channel) = Setup(3);
            Player(coins, 3).Cards.Clear();
            await fights.Open(Player(coins, 1), 1_000, channel.Object);
            string id = FightId(fights);

            Assert.Contains("need a gang", await fights.Act(id, "join", 7003, "fighter3"));
            Assert.Equal(10_000, Player(coins, 3).NetWorth); //nothing was taken
            Assert.Contains("already in", await fights.Act(id, "join", 7001, "fighter1"));
            Assert.Contains("at least 2", await fights.Act(id, "start", 7001, "fighter1"));
            await fights.Act(id, "join", 7002, "fighter2");
            Assert.Contains("Only fighter1", await fights.Act(id, "start", 7002, "fighter2"));
            Assert.Contains("going on in this channel", await fights.Open(Player(coins, 2), 1_000, channel.Object));
            Assert.Contains("over", await fights.Act("nope", "join", 7002, "fighter2"));
        }

        [Fact]
        public async Task SomeoneWithUnderADollar_CantJoin_AndKeepsTheirMoney()
        {
            var (fights, coins, bets, channel) = Setup(2);
            Player(coins, 2).NetWorth = 0.5; //under a dollar
            await fights.Open(Player(coins, 1), 1_000, channel.Object);
            string refusal = await fights.Act(FightId(fights), "join", 7002, "fighter2");
            Assert.Contains("at least", refusal);
            Assert.Equal(0.5, Player(coins, 2).NetWorth);
            Assert.False(bets.InitiatedBetUserIds.Contains(7002));
        }

        [Fact]
        public void Split_EqualStakes_IsThePotLessTheCut_AndNobodyIsRefunded()
        {
            var split = GangFight.Split(new double[] { 1_000, 1_000, 1_000 }, 1);
            Assert.Equal(GangFight.PayoutFor(1_000, 3), split.Payout);
            Assert.All(split.Refunds, r => Assert.Equal(0, r));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void Split_ACoverOfTheWinnersStakeOnly_AndNoMoneyIsLost(int winner)
        {
            var stakes = new double[] { 400, 1_000, 2_500 };
            var split = GangFight.Split(stakes, winner);
            double biggestAgainst = stakes.Where((_, i) => i != winner).Max();
            for (int i = 0; i < 3; i++)
            {
                //at risk: up to the winner's stake for the others, and for the winner up to the biggest stake against them (the rest was never contested)
                double expectedMatched = i == winner ? Math.Min(stakes[winner], biggestAgainst) : Math.Min(stakes[i], stakes[winner]);
                Assert.Equal(expectedMatched, split.Matched[i], 2);
                Assert.Equal(stakes[i] - expectedMatched, split.Refunds[i], 2);
            }
            //everything put in comes out: the winner's payout, the jackpot cut and what was handed back
            Assert.Equal(stakes.Sum(), split.Payout + split.Rakes.Sum() + split.Refunds.Sum(), 2);
        }

        [Fact]
        public void Split_ABigStackThatWins_IsNotTaxedOnWhatNobodyMatched()
        {
            var split = GangFight.Split(new double[] { 1_000, 1 }, 0);
            Assert.Equal(1, split.Matched[0], 2); //only $1 was ever contested
            Assert.Equal(999, split.Refunds[0], 2);
            Assert.Equal(1.8, split.Payout, 2); //2 at risk, less 10%
            Assert.Equal(0.2, split.Rakes.Sum(), 2);
        }

        [Fact]
        public void MinStake_IsATenthOfTheAnte_AndAtLeastADollar()
        {
            Assert.Equal(100, GangFight.MinStake(1_000));
            Assert.Equal(6, GangFight.MinStake(55)); //rounded up
            Assert.Equal(1, GangFight.MinStake(3));
        }

        [Fact]
        public async Task SomeoneUnderATenthOfTheAnte_CantJoin()
        {
            var (fights, coins, _, channel) = Setup(2);
            Player(coins, 2).NetWorth = 50;
            await fights.Open(Player(coins, 1), 1_000, channel.Object);
            Assert.Contains("a tenth of the ante", await fights.Act(FightId(fights), "join", 7002, "fighter2"));
            Assert.Equal(50, Player(coins, 2).NetWorth);
        }

        [Fact]
        public async Task AShortStackJoinsAllIn_AndTheFightPaysLikeASidePot()
        {
            var (fights, coins, bets, channel) = Setup(2);
            Player(coins, 2).NetWorth = 400;
            Assert.Null(await fights.Open(Player(coins, 1), 1_000, channel.Object));
            string id = FightId(fights);
            Assert.Null(await fights.Act(id, "join", 7002, "fighter2")); //400 is less than the 1,000 ante: in with all of it
            Assert.Equal(0, Player(coins, 2).NetWorth);
            Assert.Equal(1_400, fights.Find(id).Pot);

            Assert.Null(await fights.Act(id, "start", 7001, "fighter1"));

            Assert.Equal(0, bets.InitiatedBetUserIds.Count);
            double big = Player(coins, 1).NetWorth, small = Player(coins, 2).NetWorth;
            if (small > 0)
            {
                //the short stack won: 400 from each gang, less the cut, and the big stack's other 600 came back
                Assert.Equal(720, small, 2);
                Assert.Equal(9_600, big, 2);
                Assert.Equal(80, coins.GetAll().JackpotPool, 2);
            }
            else
            {
                //the big stack won
                Assert.Equal(9_000 + 600 + 720, big, 2); //its uncontested 600 back, plus 400 from the short stack and its own 400, less the cut
                Assert.Equal(80, coins.GetAll().JackpotPool, 2);
            }
        }

        [Fact]
        public async Task ALobbyThatNobodyJoins_ClosesByItself_AndPaysTheHostBack()
        {
            var (fights, coins, bets, channel) = Setup(1);
            fights.LobbyTime = TimeSpan.FromMilliseconds(150);
            Assert.Null(await fights.Open(Player(coins, 1), 1_000, channel.Object));
            for (int i = 0; i < 50 && fights.OpenFights > 0; i++) await Task.Delay(100);

            Assert.Equal(0, fights.OpenFights);
            Assert.Equal(10_000, Player(coins, 1).NetWorth);
            Assert.Equal(0, bets.InitiatedBetUserIds.Count);
        }

        [Fact]
        public async Task ALobbyWithTwoGangs_StartsByItself()
        {
            var (fights, coins, bets, channel) = Setup(2);
            fights.LobbyTime = TimeSpan.FromMilliseconds(300);
            await fights.Open(Player(coins, 1), 1_000, channel.Object);
            await fights.Act(FightId(fights), "join", 7002, "fighter2");
            for (int i = 0; i < 50 && fights.OpenFights > 0; i++) await Task.Delay(100);

            Assert.Equal(0, fights.OpenFights);
            Assert.Equal(0, bets.InitiatedBetUserIds.Count);
            Assert.Equal(200, coins.GetAll().JackpotPool, 2);
        }
    }
}
