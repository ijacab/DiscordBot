using DiscordBot.Services;
using System.Linq;
using Xunit;

namespace Tests
{
    public class TextTableTests
    {
        [Theory]
        [InlineData(3_180, "3,180")]
        [InlineData(99_999, "99,999")]
        [InlineData(1_234_567, "1.23M")]
        public void Count_KeepsShareCountsNarrow(double count, string expected) => Assert.Equal(expected, TextTable.Count(count));

        [Fact]
        public void ThePhoneTables_StayWithinAPhonesWidth()
        {
            //the widest realistic rows of the default `.lb`, `.stocks` and `.portfolio` tables
            var lb = TextTable.Lines(new[] { "Player", "Worth", "Cash" }, new[] { new[] { "10 abcdefghi*", "$999M", "$999M" } }, firstColumnMax: 24);
            var stocks = TextTable.Lines(new[] { "Stock", "Price", "5m", "All" }, new[] { new[] { "DOGE2", "$1,234.57", "-12.3%", "-62.9%" } }, firstColumnMax: 10);
            var holdings = TextTable.Lines(new[] { "Stock", "Shares", "Sells", "Gain" }, new[] { new[] { "DOGE2", TextTable.Count(123_456_789), "$999M", "-62.9%" } }, firstColumnMax: 7);
            foreach (var line in lb.Concat(stocks).Concat(holdings))
                Assert.True(line.Length <= TextTable.PhoneWidth, $"'{line}' is {line.Length} wide");
        }

        [Theory]
        [InlineData(950, "$950")]
        [InlineData(1_000, "$1K")]
        [InlineData(1_234, "$1.23K")]
        [InlineData(12_345, "$12.3K")]
        [InlineData(123_456, "$123K")]
        [InlineData(4_500_000, "$4.5M")]
        [InlineData(1_200_000_000, "$1.2B")]
        [InlineData(3e12, "$3T")]
        [InlineData(-52_733_523, "-$52.7M")]
        [InlineData(0, "$0")]
        public void Short_FitsMoneyInAColumn(double amount, string expected) => Assert.Equal(expected, TextTable.Short(amount));

        [Fact]
        public void Lines_AlignColumns_AndCutLongNames()
        {
            var lines = TextTable.Lines(new[] { "Player", "Worth" }, new[] { new[] { "Alice", "$1M" }, new[] { "AVeryLongPlayerName", "$20K" } }, firstColumnMax: 8);
            Assert.Equal(3, lines.Count);
            Assert.All(lines.Skip(1), l => Assert.True(l.Length <= lines.Max(x => x.Length)));
            Assert.Contains("AVeryLo…", lines[2]);
            Assert.EndsWith("$1M", lines[1]);
            Assert.EndsWith("$20K", lines[2]);
            Assert.Equal(lines[1].Length, lines[2].Length); //right-aligned, so the rows are as wide as each other
        }

        [Fact]
        public void Blocks_RepeatTheHeader_AndFitTheLimit()
        {
            var lines = new[] { "Header" }.Concat(Enumerable.Range(0, 200).Select(i => $"row {i} xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")).ToList();
            var blocks = TextTable.Blocks(lines, 1_000);
            Assert.True(blocks.Count > 1);
            Assert.All(blocks, b => { Assert.True(b.Length <= 1_000); Assert.StartsWith("```\nHeader\n", b); Assert.EndsWith("\n```", b); });
            Assert.Equal(200, blocks.Sum(b => b.Split('\n').Count(l => l.StartsWith("row "))));
        }
    }
}
