using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DiscordBot.Services
{
    /// <summary>
    /// Plain-text tables for Discord: a code block with every column lined up, so a list of players or stocks reads as rows and columns
    /// instead of one long sentence per line. Pure text, so it can be tested.
    /// </summary>
    public static class TextTable
    {
        /// <summary>Money as a short figure that fits a column: $950, $12.3K, $4.5M, $1.2B, $3T, up to $9.9Qi.</summary>
        public static string Short(double amount)
        {
            if (double.IsNaN(amount) || double.IsInfinity(amount)) return "$?";
            double abs = Math.Abs(amount);
            string sign = amount < 0 ? "-" : "";
            if (abs < 1_000) return $"{sign}${abs:0}";
            string[] units = { "K", "M", "B", "T", "Qa", "Qi" };
            double value = abs;
            int unit = -1;
            while (value >= 1_000 && unit < units.Length - 1)
            {
                value /= 1_000;
                unit++;
            }
            //three significant figures: 1.23K, 12.3K, 123K
            string number = value < 10 ? value.ToString("0.00") : value < 100 ? value.ToString("0.0") : value.ToString("0");
            if (number.Contains('.')) number = number.TrimEnd('0').TrimEnd('.');
            return $"{sign}${number}{units[unit]}";
        }

        /// <summary>A count as a short figure: 3,180 stays as it is, 1,234,567 becomes 1.23M (so a column of share counts stays narrow).</summary>
        public static string Count(double count)
        {
            if (count < 100_000) return count.ToString("N0");
            return Short(count).Replace("$", "");
        }

        /// <summary>
        /// Phones show about 30 characters of a code block before a line wraps and wrecks the columns. Tables built for every channel
        /// keep each line to this, and wider ones are only sent when the player asks for them.
        /// </summary>
        public const int PhoneWidth = 30;

        /// <summary>
        /// Lines the rows up under the headers. The first column is left-aligned and cut to <paramref name="firstColumnMax"/> characters,
        /// the others are right-aligned. Returns the rows as lines, header first (not wrapped in a code block).
        /// </summary>
        public static List<string> Lines(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, int firstColumnMax = 12)
        {
            var body = rows.Select(r => r.Select((cell, i) => i == 0 && cell.Length > firstColumnMax ? cell.Substring(0, firstColumnMax - 1) + "…" : cell).ToList()).ToList();
            var widths = headers.Select((h, i) => Math.Max(h.Length, body.Count == 0 ? 0 : body.Max(r => i < r.Count ? r[i].Length : 0))).ToList();

            string Row(IReadOnlyList<string> cells)
            {
                var line = new StringBuilder();
                for (int i = 0; i < headers.Count; i++)
                {
                    string cell = i < cells.Count ? cells[i] : "";
                    if (i > 0) line.Append(' ');
                    line.Append(i == 0 ? cell.PadRight(widths[i]) : cell.PadLeft(widths[i]));
                }
                return line.ToString().TrimEnd();
            }

            var lines = new List<string> { Row(headers) };
            lines.AddRange(body.Select(Row));
            return lines;
        }

        /// <summary>Wraps lines in a code block, as one string.</summary>
        public static string Block(IEnumerable<string> lines) => "```\n" + string.Join("\n", lines) + "\n```";

        /// <summary>
        /// Splits table lines into code blocks that each fit <paramref name="maxChars"/>, repeating the header (the first line) on every one,
        /// so a long table can go out as several embeds.
        /// </summary>
        public static List<string> Blocks(IReadOnlyList<string> lines, int maxChars = 3_500)
        {
            var blocks = new List<string>();
            if (lines.Count == 0) return blocks;
            string header = lines[0];
            var current = new List<string> { header };
            int length = header.Length + 1;
            foreach (string line in lines.Skip(1))
            {
                if (length + line.Length + 1 > maxChars - 10 && current.Count > 1)
                {
                    blocks.Add(Block(current));
                    current = new List<string> { header };
                    length = header.Length + 1;
                }
                current.Add(line);
                length += line.Length + 1;
            }
            blocks.Add(Block(current));
            return blocks;
        }
    }
}
