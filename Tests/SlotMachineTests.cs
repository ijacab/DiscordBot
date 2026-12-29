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
    public class SlotMachineTests
    {
        private static SlotSymbol[] Line(params SlotSymbol[] symbols) => symbols;

        /// <summary>A line with a run of n of the symbol from the left, then something else (a lemon, or a cherry for lemons).</summary>
        private static SlotSymbol[] Run(SlotSymbol symbol, int n)
        {
            SlotSymbol other = symbol == SlotSymbol.Bell ? SlotSymbol.Star : SlotSymbol.Bell;
            return Enumerable.Range(0, SlotResult.Reels).Select(i => i < n ? symbol : other).ToArray();
        }

        [Theory]
        [InlineData(SlotSymbol.Seven, 3, 180)]
        [InlineData(SlotSymbol.Seven, 4, 650)]
        [InlineData(SlotSymbol.Seven, 5, 2500)]
        [InlineData(SlotSymbol.Star, 3, 90)]
        [InlineData(SlotSymbol.Bell, 4, 188)]
        [InlineData(SlotSymbol.Grape, 5, 320)]
        [InlineData(SlotSymbol.Orange, 3, 13)]
        [InlineData(SlotSymbol.Lemon, 4, 32)]
        [InlineData(SlotSymbol.Cherry, 3, 5)]
        [InlineData(SlotSymbol.Diamond, 3, 200)]
        [InlineData(SlotSymbol.Diamond, 4, 820)]
        public void ARun_PaysByTheTable(SlotSymbol symbol, int run, double multiple)
        {
            LineWin win = SlotMachine.Evaluate(Run(symbol, run));
            Assert.Equal(multiple, win.Multiple);
            Assert.Equal(run, win.Run);
            Assert.False(win.Jackpot);
        }

        [Fact]
        public void FiveDiamonds_AreTheJackpot_ButThreeAndFourAreNot()
        {
            LineWin win = SlotMachine.Evaluate(Run(SlotSymbol.Diamond, 5));
            Assert.True(win.Jackpot);
            Assert.Contains("JACKPOT", win.Label);
            Assert.False(SlotMachine.Evaluate(Run(SlotSymbol.Diamond, 4)).Jackpot);
            Assert.False(SlotMachine.Evaluate(Run(SlotSymbol.Diamond, 3)).Jackpot);
        }

        [Fact]
        public void OnlyARunFromTheLeftPays()
        {
            var o = SlotSymbol.Orange;
            Assert.Equal(0, SlotMachine.Evaluate(Line(SlotSymbol.Bell, o, o, o, o)).Multiple);
            Assert.Equal(0, SlotMachine.Evaluate(Line(o, o, SlotSymbol.Bell, o, o)).Multiple);
            Assert.Equal(0, SlotMachine.Evaluate(Line(o, o, SlotSymbol.Bell, SlotSymbol.Star, SlotSymbol.Lemon)).Multiple);
        }

        [Fact]
        public void Cherries_PayASmallAmount()
        {
            var c = SlotSymbol.Cherry;
            Assert.Equal(2, SlotMachine.Evaluate(Line(c, c, SlotSymbol.Lemon, SlotSymbol.Bell, SlotSymbol.Star)).Multiple);
            Assert.Equal(0.5, SlotMachine.Evaluate(Line(c, SlotSymbol.Lemon, c, SlotSymbol.Bell, SlotSymbol.Star)).Multiple);
            Assert.Equal(0, SlotMachine.Evaluate(Line(SlotSymbol.Lemon, c, c, SlotSymbol.Bell, SlotSymbol.Star)).Multiple); //only the left reel counts
        }

        private static double Chance(SlotSymbol s) => SlotMachine.CountOf(s) / (double)SlotMachine.StripLength;

        [Fact]
        public void TheHouseWins_ButNotByMuch()
        {
            double rtp = SlotMachine.ReturnToPlayer();
            Assert.InRange(rtp, 0.90, 0.96);
            //even if every jackpot paid the most it can, the machine still doesn't give money away
            Assert.True(rtp + SlotMachine.ExtraReturnAtJackpotCap() < 1);
        }

        [Fact]
        public void TheReturn_MatchesGoingThroughEveryLineOfSymbols()
        {
            //every combination of 5 symbols on a line, weighted by how likely it is (reels are independent), one line's average is the spin's
            var symbols = Enum.GetValues<SlotSymbol>();
            double expected = 0;
            for (int a = 0; a < symbols.Length; a++)
            for (int b = 0; b < symbols.Length; b++)
            for (int c = 0; c < symbols.Length; c++)
            for (int d = 0; d < symbols.Length; d++)
            for (int e = 0; e < symbols.Length; e++)
            {
                var line = new[] { symbols[a], symbols[b], symbols[c], symbols[d], symbols[e] };
                LineWin win = SlotMachine.Evaluate(line);
                double chance = line.Aggregate(1.0, (p, s) => p * Chance(s));
                expected += chance * (win.Jackpot ? SlotMachine.JackpotFloorMultiple * SlotMachine.Lines.Count : win.Multiple);
            }
            Assert.Equal(expected, SlotMachine.ReturnToPlayer(), 9);
        }

        [Fact]
        public void TheJackpot_IsRareButReachable()
        {
            double perSpin = SlotMachine.JackpotChancePerSpin();
            Assert.InRange(1 / perSpin, 5_000, 60_000);
            Assert.Equal(3, SlotMachine.CountOf(SlotSymbol.Diamond));
        }

        [Fact]
        public void EveryReel_HasTheSameSymbolsInTheSameAmounts_ButDifferentOrders()
        {
            var counts = Enumerable.Range(0, SlotResult.Reels).Select(reel =>
                Enumerable.Range(0, SlotMachine.StripLength).GroupBy(i => SlotMachine.SymbolAt(reel, i)).OrderBy(g => g.Key).Select(g => g.Count()).ToArray()).ToList();
            Assert.All(counts, c => Assert.Equal(counts[0], c));
            Assert.Equal(SlotMachine.StripLength, counts[0].Sum());
            Assert.Equal(8, counts[0].Length);
            Assert.NotEqual(Enumerable.Range(0, 30).Select(i => SlotMachine.SymbolAt(0, i)), Enumerable.Range(0, 30).Select(i => SlotMachine.SymbolAt(1, i)));
        }

        [Fact]
        public void Window_IsFiveByFive_ShowsTheNeighboursAndWrapsRound()
        {
            SlotResult result = SlotMachine.At(new[] { 0, 5, 29, 10, 15 });
            Assert.Equal(SlotResult.Reels, result.Window.Length);
            Assert.All(result.Window, reel => Assert.Equal(SlotResult.Rows, reel.Length));
            Assert.Equal(SlotMachine.SymbolAt(0, -2), result.Window[0][0]); //wraps back past the start of the strip
            Assert.Equal(SlotMachine.SymbolAt(0, 0), result.Window[0][SlotResult.MiddleRow]);
            Assert.Equal(SlotMachine.SymbolAt(0, 2), result.Window[0][4]);
            Assert.Equal(SlotMachine.SymbolAt(2, 31), result.Window[2][4]); //past the end of the strip
        }

        [Fact]
        public void ThereAreSevenLines_FiveRowsAndTwoDiagonals()
        {
            Assert.Equal(7, SlotMachine.Lines.Count);
            Assert.All(SlotMachine.Lines, rows => Assert.Equal(SlotResult.Reels, rows.Length));
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, SlotMachine.Lines[5]);
            Assert.Equal(new[] { 4, 3, 2, 1, 0 }, SlotMachine.Lines[6]);
        }

        [Fact]
        public void ASpin_PaysEveryLineThatWon_AndSplitsTheBetOverTheLines()
        {
            //find stops where some line pays, then check the spin adds the lines up and divides by the number of lines
            SlotResult result = SlotMachine.At(StopsFor(r => r.Wins.Count(w => !w.Jackpot) >= 2));
            double expected = result.Wins.Where(w => !w.Jackpot).Sum(w => w.Multiple) / SlotMachine.Lines.Count;
            Assert.Equal(expected, result.Multiple, 9);
            Assert.All(result.Wins, w =>
            {
                int[] rows = SlotMachine.Lines[w.Line];
                var line = Enumerable.Range(0, SlotResult.Reels).Select(reel => result.Window[reel][rows[reel]]).ToArray();
                Assert.Equal(SlotMachine.Evaluate(line, w.Line).Multiple, w.Multiple);
            });
        }

        [Theory]
        [InlineData(10, 0, 1_000)] //an empty pool still pays the floor
        [InlineData(10, 5_000, 5_000)]
        [InlineData(10, 1e12, 10_000)] //and a small bet can't take a huge pool
        public void JackpotPayout_IsThePoolBetweenTheFloorAndTheCap(double bet, double pool, double expected)
        {
            Assert.Equal(expected, SlotMachine.JackpotPayout(bet, pool));
        }

        //---- the manager, with a real bet system and no Discord ----

        /// <summary>A Random whose next stops are chosen by the test.</summary>
        private sealed class FixedRandom : Random
        {
            private readonly Queue<int> _values;
            public FixedRandom(params int[] values) => _values = new Queue<int>(values);
            public override int Next(int maxValue) => _values.Dequeue();
        }

        private static int[] StopsFor(Func<SlotResult, bool> wanted)
        {
            var random = new Random(12345); //the same search every run
            for (int tries = 0; tries < 5_000_000; tries++)
            {
                var stops = Enumerable.Range(0, SlotResult.Reels).Select(_ => random.Next(SlotMachine.StripLength)).ToArray();
                if (wanted(SlotMachine.At(stops)))
                    return stops;
            }
            throw new InvalidOperationException("no stops found");
        }

        private static (SlotMachineManager Slots, CoinService Coins, BetManager Bets, CoinAccount Account, SlotSession Session) Setup(double cash = 10_000, double pool = 0, double bet = 1_000)
        {
            var settings = new AppSettings { PrestigeDisabled = true };
            var coins = new CoinService(new LocalFileService(), settings);
            coins.GetAll().Accounts.Clear();
            coins.GetAll().JackpotPool = pool;
            var account = new CoinAccount { UserId = 5, Name = "spinner", NetWorth = cash };
            account.JackpotRollHour = DateTime.UtcNow.Ticks / TimeSpan.TicksPerHour; //no random 3% jackpot rolls on bets (they'd make the totals chancy)
            account.JackpotRollsThisHour = BetManager.JackpotRollsPerHour;
            coins.GetAll().Accounts.Add(account);
            var bets = new BetManager(coins, new StockService(new LocalFileService(), coins), settings);
            var slots = new SlotMachineManager(coins, bets, NullLogger<SlotMachineManager>.Instance);
            return (slots, coins, bets, account, slots.Open(5, "spinner", bet, cash));
        }

        [Fact]
        public async Task ALosingSpin_TakesTheBetAndFeedsTheJackpot()
        {
            var (slots, coins, bets, account, session) = Setup();
            SlotSpin spin = await slots.Spin(session, new FixedRandom(StopsFor(r => r.Multiple == 0 && !r.Jackpot)));

            Assert.Equal(9_000, account.NetWorth, 2);
            Assert.Equal(250, coins.JackpotPool, 2);
            Assert.Equal(-1_000, session.SessionNet, 2);
            Assert.Equal(1, session.Spins);
            Assert.Equal(0, spin.TotalPaid);
            Assert.DoesNotContain(5UL, bets.InitiatedBetUserIds); //no bet left open
        }

        [Fact]
        public async Task AWinningSpin_PaysTheMultiple()
        {
            var (slots, coins, _, account, session) = Setup(bet: 100);
            int[] stops = StopsFor(r => r.Multiple > 1 && !r.Jackpot);
            double multiple = SlotMachine.At(stops).Multiple;
            await slots.Spin(session, new FixedRandom(stops));
            Assert.Equal(10_000 - 100 + Math.Floor(100 * multiple), account.NetWorth, 2);
            Assert.Equal(0, coins.JackpotPool, 2);
        }

        [Fact]
        public async Task FiveDiamonds_TakeThePool()
        {
            var (slots, coins, _, account, session) = Setup(bet: 100, pool: 50_000);
            SlotSpin spin = await slots.Spin(session, new FixedRandom(StopsFor(r => r.Jackpot && r.Multiple == 0)));

            Assert.Equal(0, coins.JackpotPool, 2);
            Assert.Equal(50_000, spin.TotalPaid, 2);
            Assert.Equal(10_000 - 100 + 50_000, account.NetWorth, 2);
        }

        [Fact]
        public async Task FiveDiamonds_WithAnEmptyPool_StillPayTheFloor()
        {
            var (slots, coins, _, account, session) = Setup(bet: 100, pool: 10);
            await slots.Spin(session, new FixedRandom(StopsFor(r => r.Jackpot && r.Multiple == 0)));
            Assert.Equal(0, coins.JackpotPool, 2);
            Assert.Equal(10_000 - 100 + 100 * SlotMachine.JackpotFloorMultiple, account.NetWorth, 2);
        }

        [Fact]
        public async Task ABetCantBeBiggerThanYourCash_AndNoCashIsRefused()
        {
            var (slots, _, _, account, session) = Setup(cash: 50, bet: 1_000);
            await slots.Spin(session, new FixedRandom(StopsFor(r => r.Multiple == 0 && !r.Jackpot)));
            Assert.Equal(50, session.Bet);
            Assert.Equal(0, account.NetWorth, 2);

            await Assert.ThrowsAsync<BadInputException>(() => slots.Spin(session, new FixedRandom(0, 0, 0, 0, 0)));
        }

        [Fact]
        public async Task SpinningWhileABetIsOpen_IsRefusedWithoutTakingMoney()
        {
            var (slots, _, bets, account, session) = Setup();
            await bets.InitiateBet(account, 500); //e.g. sitting in a blackjack game
            await Assert.ThrowsAsync<BadInputException>(() => slots.Spin(session, new FixedRandom(0, 0, 0, 0, 0)));
            Assert.Equal(9_500, account.NetWorth, 2);
        }

        [Fact]
        public async Task Play_ShowsTheResultWithOneEdit_AndRefusesASecondSpinAtOnce()
        {
            var (slots, _, _, _, session) = Setup(bet: 10);
            var message = new Mock<IUserMessage>();
            message.Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Returns(Task.CompletedTask);

            Assert.True(await slots.Play(message.Object, session));
            message.Verify(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>()), Times.Once);

            await session.Gate.WaitAsync();
            Assert.False(await slots.Play(message.Object, session)); //still spinning
            session.Gate.Release();
        }

        //---- many spins at once ----

        private static FixedRandom Repeat(int[] stops, int times) => new FixedRandom(Enumerable.Range(0, times).SelectMany(_ => stops).ToArray());

        [Fact]
        public async Task ManySpins_AreEachSettledAsTheirOwnBet_AndAddUp()
        {
            var (slots, coins, bets, account, session) = Setup(cash: 100_000, bet: 100);
            int[] loss = StopsFor(r => r.Multiple == 0 && !r.Jackpot);
            SlotBatch batch = await slots.SpinMany(session, 10, Repeat(loss, 10));

            Assert.Equal(10, batch.Spins);
            Assert.Equal(1_000, batch.TotalBet, 2);
            Assert.Equal(0, batch.TotalPaid, 2);
            Assert.Equal(99_000, account.NetWorth, 2);
            Assert.Equal(250, coins.JackpotPool, 2); //25% of every lost bet, ten times 100... but only counted once settled
            Assert.Equal(10, session.Spins);
            Assert.Equal(-1_000, session.SessionNet, 2);
            Assert.Null(batch.StoppedBecause);
            Assert.DoesNotContain(5UL, bets.InitiatedBetUserIds);
        }

        [Fact]
        public async Task ManySpins_AreCappedAtFifty()
        {
            var (slots, _, _, _, session) = Setup(cash: 1_000_000, bet: 10);
            int[] loss = StopsFor(r => r.Multiple == 0 && !r.Jackpot);
            SlotBatch batch = await slots.SpinMany(session, 5_000, Repeat(loss, 60));
            Assert.Equal(SlotMachineManager.MaxSpinsAtOnce, batch.Spins);
            Assert.Equal(50, SlotMachineManager.MaxSpinsAtOnce);
        }

        [Fact]
        public async Task ManySpins_StopWhenTheCashRunsOut()
        {
            var (slots, _, _, account, session) = Setup(cash: 250, bet: 100);
            int[] loss = StopsFor(r => r.Multiple == 0 && !r.Jackpot);
            SlotBatch batch = await slots.SpinMany(session, 20, Repeat(loss, 20));

            Assert.Equal(3, batch.Spins); //100, 100 and the last 50
            Assert.Equal(250, batch.TotalBet, 2);
            Assert.Equal(0, account.NetWorth, 2);
            Assert.NotNull(batch.StoppedBecause);
        }

        [Fact]
        public async Task ManySpins_StopAtTheJackpot()
        {
            var (slots, coins, _, account, session) = Setup(cash: 10_000, bet: 100, pool: 50_000);
            int[] jackpot = StopsFor(r => r.Jackpot && r.Multiple == 0);
            int[] loss = StopsFor(r => r.Multiple == 0 && !r.Jackpot);
            SlotBatch batch = await slots.SpinMany(session, 5, new FixedRandom(jackpot.Concat(loss).Concat(loss).ToArray()));

            Assert.Equal(1, batch.Spins);
            Assert.Equal(1, batch.Jackpots);
            Assert.Equal(50_000, batch.JackpotPaid, 2);
            Assert.Contains("jackpot", batch.StoppedBecause, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, coins.JackpotPool, 2);
            Assert.Equal(10_000 - 100 + 50_000, account.NetWorth, 2);
        }

        [Fact]
        public async Task ManySpins_RefuseTheFirstSpin_WhenABetIsOpen()
        {
            var (slots, _, bets, account, session) = Setup();
            await bets.InitiateBet(account, 500);
            await Assert.ThrowsAsync<BadInputException>(() => slots.SpinMany(session, 10, Repeat(new[] { 0, 0, 0, 0, 0 }, 10)));
            Assert.Equal(9_500, account.NetWorth, 2);
        }

        [Fact]
        public async Task PlayMany_ShowsTheTotalsWithOneEdit()
        {
            var (slots, _, _, _, session) = Setup(cash: 100_000, bet: 10);
            var message = new Mock<IUserMessage>();
            message.Setup(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>())).Returns(Task.CompletedTask);

            Assert.True(await slots.PlayMany(message.Object, session, 20));
            message.Verify(m => m.ModifyAsync(It.IsAny<Action<MessageProperties>>(), It.IsAny<RequestOptions>()), Times.Once);
            Assert.Equal(20, session.Spins); //unless a jackpot ended it early, which at 1 in 14,000 a spin would be very unlucky

            await session.Gate.WaitAsync();
            Assert.False(await slots.PlayMany(message.Object, session, 20)); //still spinning
            session.Gate.Release();
        }

        [Fact]
        public void TheBatchSummary_SaysWhatHappened()
        {
            var batch = new SlotBatch { Asked = 50, Spins = 12, TotalBet = 1_200, TotalPaid = 900, WinningSpins = 3, StoppedBecause = "You're out of cash to bet." };
            var (status, colour) = SlotView.BatchOutcome(batch);
            Assert.Contains("12", status);
            Assert.Contains("of 50", status);
            Assert.Contains("-$300", status);
            Assert.Contains("out of cash", status);
            Assert.Equal(Color.Red, colour);
        }

        [Fact]
        public void TheBet_IsAShareOfTheCash_AndFollowsIt()
        {
            var (_, _, _, _, session) = Setup(cash: 10_000, bet: 1_000);
            session.Refresh(20_000);
            Assert.Equal(2_000, session.Bet);
            session.Refresh(500);
            Assert.Equal(50, session.Bet);
            session.Refresh(10_000); //shrinking and growing back loses nothing
            Assert.Equal(1_000, session.Bet);
            session.SetBet(10_000, 10_000);
            session.Refresh(1_234.56);
            Assert.Equal(1_234, session.Bet);
        }

        [Fact]
        public void Sessions_AreOnePerPlayer_AndCloseWhenIdle()
        {
            var (slots, _, _, _, first) = Setup();
            slots.Attach(100, first);
            Assert.True(slots.TryGet(100, out _));

            var second = slots.Open(5, "spinner", 10, 1_000);
            slots.Attach(200, second); //their earlier machine closes
            Assert.False(slots.TryGet(100, out _));
            Assert.True(slots.TryGet(200, out _));

            second.LastUsed = DateTime.UtcNow - SlotMachineManager.IdleLimit - TimeSpan.FromMinutes(1);
            Assert.False(slots.TryGet(200, out _));
        }

        [Theory]
        [InlineData(0.5, 1_000, 1)]
        [InlineData(1_000, 10_000, 1_000)]
        [InlineData(50_000, 10_000, 10_000)]
        [InlineData(5, 0.4, 1)]
        public void ClampBet_StaysBetweenOneDollarAndYourCash(double wanted, double cash, double expected)
        {
            Assert.Equal(expected, SlotMachineManager.ClampBet(wanted, cash));
        }

        [Fact]
        public void DefaultBet_IsOnePercentOfCash()
        {
            Assert.Equal(100, SlotMachineManager.DefaultBet(10_000));
            Assert.Equal(1, SlotMachineManager.DefaultBet(30));
        }

        //---- the look and the buttons ----

        [Fact]
        public void Window_IsFiveRows_WithArrowsOnTheRowsThatWon()
        {
            SlotResult result = SlotMachine.At(StopsFor(r => r.Wins.Count == 1 && r.Wins[0].Line < SlotResult.Rows));
            string[] rows = SlotView.Window(result.Window, result.Wins).Split('\n').Select(r => r.TrimEnd('\r')).ToArray();
            Assert.Equal(5, rows.Length);
            Assert.Single(rows.Where(r => r.StartsWith("▶️")));
            Assert.StartsWith("▶️", rows[result.Wins[0].Line]);
            Assert.DoesNotContain("▶️", SlotView.Window(result.Window)); //no arrows with nothing won
            Assert.Contains("❔", SlotView.Window(null)); //a machine that hasn't spun
        }

        [Fact]
        public void Outcome_SaysWhatHappened()
        {
            SlotResult loss = SlotMachine.At(StopsFor(r => r.Multiple == 0 && !r.Jackpot));
            SlotResult win = SlotMachine.At(StopsFor(r => r.Multiple > 0 && !r.Jackpot));
            SlotResult jackpot = SlotMachine.At(StopsFor(r => r.Jackpot && r.Multiple == 0));

            Assert.Contains("-$100", SlotView.Outcome(loss, 100, 0, 0).Status);
            Assert.Equal(Color.Red, SlotView.Outcome(loss, 100, 0, 0).Colour);
            Assert.Contains("+$700", SlotView.Outcome(win, 100, 800, 0).Status);
            Assert.Equal(Color.Gold, SlotView.Outcome(win, 100, 800, 0).Colour);
            Assert.Contains("bet back", SlotView.Outcome(win, 100, 100, 0).Status);
            Assert.Contains("-$40", SlotView.Outcome(win, 100, 60, 0).Status); //some of it back, still a loss
            Assert.Contains("JACKPOT", SlotView.Outcome(jackpot, 100, 50_000, 0).Status);
            Assert.Equal(Color.Magenta, SlotView.Outcome(jackpot, 100, 50_000, 0).Colour);
        }

        [Fact]
        public void Embed_ShowsTheBetCashAndSession()
        {
            var embed = SlotView.Build(new SlotScreen { Bet = 1_000, Cash = 9_000, Spins = 3, SessionNet = -2_500, Status = "x", Name = "Sam" });
            Assert.Contains("Bet $1,000", embed.Footer.Value.Text);
            Assert.Contains("Cash $9,000", embed.Footer.Value.Text);
            Assert.Contains("-$2,500", embed.Footer.Value.Text);
            Assert.Contains("3 spins", embed.Footer.Value.Text);
            Assert.Contains("x2500", embed.Fields.Single().Value);
        }

        [Fact]
        public void Buttons_FitAndCarryTheOwner()
        {
            const ulong owner = ulong.MaxValue;
            var buttons = SlotView.Buttons(owner, 1_000, 5_000).Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).OfType<ButtonComponent>().ToList();

            Assert.Equal(8, buttons.Count);
            Assert.All(buttons, b =>
            {
                Assert.True(b.CustomId.Length <= ComponentId.MaxLength);
                Assert.True(ComponentId.TryParse(b.CustomId, out string game, out _, out string[] args));
                Assert.Equal(MoneyComponents.Slots, game);
                Assert.True(ButtonOwner.TryRead(args, 0, out ulong id) && id == owner);
            });
            Assert.False(buttons.First(b => b.CustomId.Contains(":spin:")).IsDisabled);
        }

        [Fact]
        public void Spin_IsDisabledWhenBroke()
        {
            var buttons = SlotView.Buttons(1, 1, 0.5).Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).OfType<ButtonComponent>();
            Assert.True(buttons.First(b => b.CustomId.Contains(":spin:")).IsDisabled);
        }

        [Theory]
        [InlineData("half", 1_000, 10_000, 500)]
        [InlineData("half", 1, 10_000, 1)]
        [InlineData("double", 6_000, 10_000, 10_000)]
        [InlineData("double", 100, 10_000, 200)]
        [InlineData("max", 100, 7_500.9, 7_500)]
        public void BetButtons_ChangeTheBetWithinYourCash(string action, double bet, double cash, double expected)
        {
            Assert.Equal(expected, SlotView.NextBet(action, bet, cash));
        }
    }
}
