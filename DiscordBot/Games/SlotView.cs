using Common.Helpers;
using Discord;
using DiscordBot.Games.Managers;
using DiscordBot.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DiscordBot.Games
{
    /// <summary>What the machine message shows at one moment. The manager builds one per spin.</summary>
    public sealed class SlotScreen
    {
        /// <summary>[reel][row] as in <see cref="SlotResult.Window"/>, or null for a machine that hasn't spun yet.</summary>
        public SlotSymbol[][] Window { get; init; }
        /// <summary>The lines that paid on the grid shown, so their rows get arrows.</summary>
        public IReadOnlyList<LineWin> Wins { get; init; }
        /// <summary>One line under the window: the result, or what is happening.</summary>
        public string Status { get; init; }
        public Color Colour { get; init; } = Color.DarkGrey;
        public string Name { get; init; }
        public double Bet { get; init; }
        public double Cash { get; init; }
        public int Spins { get; init; }
        public double SessionNet { get; init; }
        /// <summary>Daily roll and jackpot lines, shown under the result.</summary>
        public string[] Notes { get; init; } = Array.Empty<string>();
    }

    /// <summary>The slot machine's embed and buttons. Pure text and ids, so it can be tested without Discord.</summary>
    public static class SlotView
    {
        public const string Title = "🎰 Lucky Slots";
        private const string Blank = "❔";
        public const int SpinTen = 10;
        public const int SpinFifty = 50;

        /// <summary>The window of five reels and five rows. A row that has a winning line on it gets arrows.</summary>
        public static string Window(SlotSymbol[][] window, IEnumerable<LineWin> wins = null)
        {
            var winningRows = new HashSet<int>((wins ?? Enumerable.Empty<LineWin>()).Where(w => w.Line < SlotResult.Rows).Select(w => w.Line));
            var text = new StringBuilder();
            for (int row = 0; row < SlotResult.Rows; row++)
            {
                bool line = winningRows.Contains(row);
                string symbols = string.Join(" ┃ ", Enumerable.Range(0, SlotResult.Reels)
                    .Select(reel => window == null ? Blank : SlotMachine.Emoji(window[reel][row])));
                text.AppendLine(line ? $"▶️ {symbols} ◀️" : $"▫️ {symbols} ▫️");
            }
            return text.ToString().TrimEnd();
        }

        public static Embed Build(SlotScreen screen)
        {
            var text = new StringBuilder();
            text.AppendLine(Window(screen.Window, screen.Wins));
            text.AppendLine();
            text.Append(screen.Status);
            foreach (string note in screen.Notes.Where(n => !string.IsNullOrEmpty(n)))
                text.Append("\n").Append(note);

            string session = screen.SessionNet == 0 ? "$0" : $"{(screen.SessionNet > 0 ? "+" : "-")}${FormatHelper.GetCommaNumber(Math.Abs(screen.SessionNet))}";
            return new EmbedBuilder()
                .WithAuthor(screen.Name == null ? Title : $"{Title} · {screen.Name}")
                .WithDescription(text.ToString())
                .AddField("Pays per line (x its share of your bet)", PayTable(), false)
                .WithColor(screen.Colour)
                .WithFooter($"Bet ${FormatHelper.GetCommaNumber(screen.Bet)} · Cash ${FormatHelper.GetCommaNumber(screen.Cash)} · Session {session} · {screen.Spins} spin{(screen.Spins == 1 ? "" : "s")}")
                .Build();
        }

        /// <summary>The paytable, from the same numbers the machine pays by.</summary>
        public static string PayTable()
        {
            string Row(SlotSymbol s) => $"{SlotMachine.Emoji(s)} x{SlotMachine.PayFor(s, 3):0} · x{SlotMachine.PayFor(s, 4):0} · x{SlotMachine.PayFor(s, 5):0}";
            return "Your bet is split over 7 lines: the 5 rows and both diagonals. A line pays for 3, 4 or 5 of a kind in a row from the left (x its share of the bet).\n"
                + string.Join("\n", new[] { SlotSymbol.Seven, SlotSymbol.Star, SlotSymbol.Bell, SlotSymbol.Grape, SlotSymbol.Orange, SlotSymbol.Lemon, SlotSymbol.Cherry }.Select(Row)) + "\n"
                + $"💎 x{SlotMachine.PayFor(SlotSymbol.Diamond, 3):0} · x{SlotMachine.PayFor(SlotSymbol.Diamond, 4):0} · 💎💎💎💎💎 **JACKPOT**: takes the pool, from x{SlotMachine.JackpotFloorMultiple:0} up to x{SlotMachine.JackpotCapMultiple:0} your whole bet\n"
                + $"🍒🍒 x{SlotMachine.TwoCherriesMultiple:0} · 🍒 on the left reel x{SlotMachine.LeftCherryMultiple:0.#}";
        }

        /// <summary>What won, in words: the best line, and how many more paid.</summary>
        public static string Describe(SlotResult result)
        {
            var paying = result.Wins.OrderByDescending(w => w.Jackpot).ThenByDescending(w => w.Multiple).ToList();
            if (paying.Count == 0)
                return "No luck";
            LineWin best = paying[0];
            string where = best.Line >= SlotResult.Rows ? $" on the {SlotMachine.LineName(best.Line)}" : "";
            string more = paying.Count > 1 ? $" + {paying.Count - 1} more line{(paying.Count == 2 ? "" : "s")}" : "";
            return best.Label + where + more;
        }

        /// <summary>The result line and colour for a finished spin.</summary>
        public static (string Status, Color Colour) Outcome(SlotResult result, double bet, double totalPaid, double bonus)
        {
            double net = totalPaid - bet;
            if (result.Jackpot)
                return ($"💎 **JACKPOT!** You won **${FormatHelper.GetCommaNumber(totalPaid)}**!", Color.Magenta);
            if (result.Multiple <= 0)
                return ($"💥 {Describe(result)} · **-${FormatHelper.GetCommaNumber(bet)}**", Color.Red);

            string bonusText = bonus > 0 ? $" (+${FormatHelper.GetCommaNumber(bonus)} bonus)" : "";
            if (net <= 0)
            {
                string back = net == 0 ? "bet back" : $"**-${FormatHelper.GetCommaNumber(-net)}**";
                return ($"↩️ {Describe(result)} · x{result.Multiple:0.##} · {back}{bonusText}", Color.Orange);
            }
            return ($"🎉 {Describe(result)} · x{result.Multiple:0.##} · **+${FormatHelper.GetCommaNumber(net)}**{bonusText}", Color.Gold);
        }

        /// <summary>The result of a run of spins pressed at once: the totals, the best win, and why it stopped early if it did.</summary>
        public static (string Status, Color Colour) BatchOutcome(SlotBatch batch)
        {
            double net = batch.TotalPaid - batch.TotalBet;
            string sign = net >= 0 ? "+" : "-";
            var text = new StringBuilder();
            text.Append($"🎰 **{batch.Spins}** spin{(batch.Spins == 1 ? "" : "s")}");
            if (batch.Spins < batch.Asked)
                text.Append($" of {batch.Asked}");
            text.Append($" · bet ${FormatHelper.GetCommaNumber(batch.TotalBet)} · paid ${FormatHelper.GetCommaNumber(batch.TotalPaid)} · **{sign}${FormatHelper.GetCommaNumber(Math.Abs(net))}**");
            text.Append($"\n{batch.WinningSpins} won");
            if (batch.BestWin != null && batch.BestMultiple > 0)
                text.Append($" · best: {Describe(batch.BestWin)} (x{batch.BestMultiple:0.##})");
            if (batch.Jackpots > 0)
                text.Append($"\n💎 **JACKPOT!** {batch.Jackpots} hit. It paid **${FormatHelper.GetCommaNumber(batch.JackpotPaid)}**.");
            if (batch.StoppedBecause != null)
                text.Append($"\n⏹️ {batch.StoppedBecause}");
            Color colour = batch.Jackpots > 0 ? Color.Magenta : net > 0 ? Color.Gold : net == 0 ? Color.Orange : Color.Red;
            return (text.ToString(), colour);
        }

        /// <summary>Spin, change the bet, or cash out. Every id carries the owner, so only they can press them.</summary>
        public static MessageComponent Buttons(ulong ownerId, double bet, double cash)
        {
            string owner = ownerId.ToString();
            string Id(string action) => ComponentId.Build(MoneyComponents.Slots, action, owner);
            bool broke = cash < 1;
            return new ComponentBuilder()
                .WithButton($"Spin ${FormatHelper.GetCommaNumber(Math.Min(bet, Math.Max(1, Math.Floor(cash))))}", Id("spin"), ButtonStyle.Success, new Emoji("🎰"), disabled: broke, row: 0)
                .WithButton("Bet ½", Id("half"), ButtonStyle.Secondary, row: 0)
                .WithButton("Bet x2", Id("double"), ButtonStyle.Secondary, row: 0)
                .WithButton("Max", Id("max"), ButtonStyle.Danger, row: 0)
                .WithButton($"Spin x{SpinTen}", Id("spin10"), ButtonStyle.Success, new Emoji("🎰"), disabled: broke, row: 1)
                .WithButton($"Spin x{SpinFifty}", Id("spin50"), ButtonStyle.Success, new Emoji("🎰"), disabled: broke, row: 1)
                .WithButton("Bet…", Id("bet"), ButtonStyle.Secondary, row: 1)
                .WithButton("Cash out", Id("cash"), ButtonStyle.Primary, row: 1)
                .Build();
        }

        /// <summary>The bet after a ½, x2 or max press: at least $1 and never more than the cash.</summary>
        public static double NextBet(string action, double bet, double cash)
        {
            double ceiling = Math.Max(1, Math.Floor(cash));
            double next = action == "half" ? Math.Floor(bet / 2) : action == "double" ? bet * 2 : action == "max" ? ceiling : bet;
            return Math.Clamp(next, 1, ceiling);
        }
    }
}
