using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Games
{
    public enum SlotSymbol { Cherry, Lemon, Orange, Grape, Bell, Star, Seven, Diamond }

    /// <summary>What one payline showed and paid. <see cref="Multiple"/> is a multiple of that line's share of the bet.</summary>
    public sealed class LineWin
    {
        /// <summary>Index into <see cref="SlotMachine.Lines"/>.</summary>
        public int Line { get; init; }
        public SlotSymbol Symbol { get; init; }
        /// <summary>How many of the same symbol there are in a row from the left.</summary>
        public int Run { get; init; }
        public double Multiple { get; init; }
        public bool Jackpot { get; init; }
        public string Label { get; init; }
    }

    /// <summary>What one spin showed: five reels, each with the symbols on its five rows, and every line that paid.</summary>
    public sealed class SlotResult
    {
        public const int Reels = 5;
        public const int Rows = 5;
        /// <summary>The row the reel's stop sits on; the rows above and below show its neighbours on the strip.</summary>
        public const int MiddleRow = 2;

        /// <summary>Where each reel stopped on its strip.</summary>
        public int[] Stops { get; init; }
        /// <summary>The window: [reel][row].</summary>
        public SlotSymbol[][] Window { get; init; }
        /// <summary>Every line that paid (a jackpot line included), in line order.</summary>
        public IReadOnlyList<LineWin> Wins { get; init; } = Array.Empty<LineWin>();
        /// <summary>
        /// What comes back as a multiple of the whole bet, counting the stake: the lines' pays added up and divided by the number of lines
        /// (the bet is split evenly). 0 is a loss. A jackpot line is not in here; the pool pays it (see <see cref="SlotMachine.JackpotPayout"/>).
        /// </summary>
        public double Multiple { get; init; }
        public bool Jackpot { get; init; }
        public string Label { get; init; }
    }

    /// <summary>
    /// A five-reel, five-row slot machine, as pure rules with the Random injected. Every reel is the same weighted strip of
    /// <see cref="StripLength"/> stops, rotated so the reels don't line up. The bet is split over <see cref="Lines"/> (the five rows
    /// and the two diagonals), and each line pays by how many of the same symbol it has in a row from the left. Five diamonds on a line
    /// win the jackpot pool (see <see cref="JackpotFloorMultiple"/> and <see cref="JackpotCapMultiple"/>). The reels are independent, so
    /// every line is a draw of five symbols from the same mix, and the return is worked out exactly from that (<see cref="ReturnToPlayer"/>).
    /// </summary>
    public static class SlotMachine
    {
        public const int StripLength = 30;
        /// <summary>Five diamonds on a line always pay at least this many times the whole bet.</summary>
        public const double JackpotFloorMultiple = 100;
        /// <summary>...and take at most this many times the bet from the pool, so a $1 spin can't take millions.</summary>
        public const double JackpotCapMultiple = 1000;

        /// <summary>For each line, the row it reads on each reel.</summary>
        public static readonly IReadOnlyList<int[]> Lines = new[]
        {
            new[] { 0, 0, 0, 0, 0 }, new[] { 1, 1, 1, 1, 1 }, new[] { 2, 2, 2, 2, 2 }, new[] { 3, 3, 3, 3, 3 }, new[] { 4, 4, 4, 4, 4 },
            new[] { 0, 1, 2, 3, 4 }, new[] { 4, 3, 2, 1, 0 },
        };

        public static string LineName(int line) => line switch
        {
            5 => "↘ diagonal",
            6 => "↗ diagonal",
            _ => $"row {line + 1}",
        };

        /// <summary>How many of the strip's stops each symbol takes.</summary>
        private static readonly Dictionary<SlotSymbol, int> Counts = new Dictionary<SlotSymbol, int>
        {
            [SlotSymbol.Cherry] = 6, [SlotSymbol.Lemon] = 5, [SlotSymbol.Orange] = 5, [SlotSymbol.Grape] = 4,
            [SlotSymbol.Bell] = 3, [SlotSymbol.Star] = 2, [SlotSymbol.Seven] = 2, [SlotSymbol.Diamond] = 3,
        };

        /// <summary>A line pays this many times its share of the bet for 3, 4 and 5 of a kind (five diamonds are the jackpot).</summary>
        private static readonly Dictionary<SlotSymbol, double[]> RunPays = new Dictionary<SlotSymbol, double[]>
        {
            [SlotSymbol.Cherry] = new double[] { 5, 20, 80 },
            [SlotSymbol.Lemon] = new double[] { 9, 32, 130 },
            [SlotSymbol.Orange] = new double[] { 13, 55, 210 },
            [SlotSymbol.Grape] = new double[] { 22, 95, 320 },
            [SlotSymbol.Bell] = new double[] { 47, 188, 630 },
            [SlotSymbol.Star] = new double[] { 90, 325, 1270 },
            [SlotSymbol.Seven] = new double[] { 180, 650, 2500 },
            [SlotSymbol.Diamond] = new double[] { 200, 820, 0 },
        };

        /// <summary>Two cherries from the left, and one on the left reel alone, pay a little.</summary>
        public const double TwoCherriesMultiple = 2;
        public const double LeftCherryMultiple = 0.5;

        /// <summary>What a run of 3, 4 or 5 of a symbol pays on one line (a multiple of the line's share of the bet).</summary>
        public static double PayFor(SlotSymbol symbol, int run) => RunPays[symbol][run - 3];

        public static string Emoji(SlotSymbol symbol)
        {
            switch (symbol)
            {
                case SlotSymbol.Cherry: return "🍒";
                case SlotSymbol.Lemon: return "🍋";
                case SlotSymbol.Orange: return "🍊";
                case SlotSymbol.Grape: return "🍇";
                case SlotSymbol.Bell: return "🔔";
                case SlotSymbol.Star: return "⭐";
                case SlotSymbol.Seven: return "7️⃣";
                default: return "💎";
            }
        }

        /// <summary>How many stops of each symbol every reel's strip has.</summary>
        public static int CountOf(SlotSymbol symbol) => Counts[symbol];

        private static readonly SlotSymbol[][] Strips = Enumerable.Range(0, SlotResult.Reels).Select(BuildStrip).ToArray();

        /// <summary>Spreads each symbol evenly round the strip, then turns it a different amount for each reel.</summary>
        private static SlotSymbol[] BuildStrip(int reel)
        {
            var spread = Counts
                .SelectMany(c => Enumerable.Range(0, c.Value).Select(k => (Position: (k + 0.5) / c.Value, Symbol: c.Key)))
                .OrderBy(p => p.Position).ThenBy(p => p.Symbol)
                .Select(p => p.Symbol)
                .ToArray();
            int turn = reel * 7;
            return Enumerable.Range(0, StripLength).Select(i => spread[(i + turn) % StripLength]).ToArray();
        }

        public static SlotResult Spin(Random random)
        {
            var stops = new int[SlotResult.Reels];
            for (int i = 0; i < stops.Length; i++)
                stops[i] = random.Next(StripLength);
            return At(stops);
        }

        /// <summary>The result for particular stops. Spin uses this, and so do the tests.</summary>
        public static SlotResult At(int[] stops)
        {
            var window = new SlotSymbol[SlotResult.Reels][];
            for (int reel = 0; reel < window.Length; reel++)
                window[reel] = Enumerable.Range(0, SlotResult.Rows).Select(row => SymbolAt(reel, stops[reel] + row - SlotResult.MiddleRow)).ToArray();

            var wins = new List<LineWin>();
            for (int line = 0; line < Lines.Count; line++)
            {
                int[] rows = Lines[line];
                SlotSymbol[] symbols = Enumerable.Range(0, SlotResult.Reels).Select(reel => window[reel][rows[reel]]).ToArray();
                LineWin win = Evaluate(symbols, line);
                if (win.Multiple > 0 || win.Jackpot)
                    wins.Add(win);
            }

            double multiple = wins.Where(w => !w.Jackpot).Sum(w => w.Multiple) / Lines.Count;
            bool jackpot = wins.Any(w => w.Jackpot);
            LineWin best = wins.OrderByDescending(w => w.Jackpot).ThenByDescending(w => w.Multiple).FirstOrDefault();
            return new SlotResult
            {
                Stops = stops,
                Window = window,
                Wins = wins,
                Multiple = multiple,
                Jackpot = jackpot,
                Label = best?.Label ?? "No luck",
            };
        }

        /// <summary>A symbol anywhere on a reel's strip, wrapping round. Used for the symbols above and below the middle, and for spinning frames.</summary>
        public static SlotSymbol SymbolAt(int reel, int stop)
        {
            int length = Strips[reel].Length;
            return Strips[reel][((stop % length) + length) % length];
        }

        /// <summary>What one line of five symbols pays: the run of the same symbol from the left, 3 or more (or the cherries' small pays).</summary>
        public static LineWin Evaluate(SlotSymbol[] line, int lineIndex = 0)
        {
            SlotSymbol first = line[0];
            int run = 1;
            while (run < line.Length && line[run] == first)
                run++;

            if (run >= 3)
            {
                if (first == SlotSymbol.Diamond && run == SlotResult.Reels)
                    return new LineWin { Line = lineIndex, Symbol = first, Run = run, Multiple = 0, Jackpot = true, Label = "💎💎💎💎💎 JACKPOT" };
                string emoji = SlotMachine.Emoji(first);
                string label = run == 3 ? $"Three {emoji}" : run == 4 ? $"Four {emoji}" : $"Five {emoji}";
                return new LineWin { Line = lineIndex, Symbol = first, Run = run, Multiple = PayFor(first, run), Label = label };
            }
            if (first == SlotSymbol.Cherry)
            {
                return run == 2
                    ? new LineWin { Line = lineIndex, Symbol = first, Run = run, Multiple = TwoCherriesMultiple, Label = "Two 🍒" }
                    : new LineWin { Line = lineIndex, Symbol = first, Run = run, Multiple = LeftCherryMultiple, Label = "🍒 on the left" };
            }
            return new LineWin { Line = lineIndex, Symbol = first, Run = run, Multiple = 0, Label = "No luck" };
        }

        /// <summary>The odds of one line of five symbols paying each way, from the strip's symbol mix. Reels are independent.</summary>
        private static double LineReturn(out double jackpotChance)
        {
            double Chance(SlotSymbol s) => Counts[s] / (double)StripLength;
            double total = 0;
            foreach (SlotSymbol s in Counts.Keys)
            {
                double p = Chance(s);
                for (int run = 3; run <= SlotResult.Reels; run++)
                {
                    if (s == SlotSymbol.Diamond && run == SlotResult.Reels)
                        continue; //the jackpot, counted apart
                    double reach = Math.Pow(p, run) * (run < SlotResult.Reels ? 1 - p : 1); //exactly this run
                    total += reach * PayFor(s, run);
                }
            }
            double cherry = Chance(SlotSymbol.Cherry);
            total += cherry * cherry * (1 - cherry) * TwoCherriesMultiple;
            total += cherry * (1 - cherry) * LeftCherryMultiple;
            jackpotChance = Math.Pow(Chance(SlotSymbol.Diamond), SlotResult.Reels);
            return total;
        }

        /// <summary>
        /// What the bet gets back on average without the jackpot pool (a jackpot counts at its floor), worked out exactly from the
        /// symbol mix: the bet is split evenly over the lines, so the return is one line's average, plus the jackpot's floor.
        /// Below 1 means the house wins over time.
        /// </summary>
        public static double ReturnToPlayer()
        {
            double line = LineReturn(out double jackpotChance);
            return line + Lines.Count * jackpotChance * JackpotFloorMultiple;
        }

        /// <summary>The chance a spin hits the jackpot: five diamonds on any line (lines overlap too little for it to matter).</summary>
        public static double JackpotChancePerSpin()
        {
            LineReturn(out double jackpotChance);
            return Lines.Count * jackpotChance;
        }

        /// <summary>The extra return if every jackpot paid its cap instead of its floor.</summary>
        public static double ExtraReturnAtJackpotCap() => JackpotChancePerSpin() * (JackpotCapMultiple - JackpotFloorMultiple);

        /// <summary>What a jackpot pays: the pool, but at least the floor and at most the cap. Only the part from the pool is taken from it.</summary>
        public static double JackpotPayout(double bet, double pool) =>
            Math.Clamp(pool, bet * JackpotFloorMultiple, bet * JackpotCapMultiple);
    }
}
