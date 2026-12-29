using Common.Helpers;
using DiscordBot.Exceptions;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Player suggestions: naming people without a mention, bets as a share of cash, text that never splits a number, and challenges without power-ups.</summary>
    public class SuggestionBatchTests
    {
        private static readonly (ulong, string, string)[] People =
        {
            (100_000_000_000_000_001, "loz", null), (100_000_000_000_000_002, "lozza99", "Big Loz"), (100_000_000_000_000_003, "uxh", "Dave"),
            (100_000_000_000_000_004, "dave_real", "loz"), (100_000_000_000_000_003, "uxh", null),
        };

        [Theory]
        [InlineData("loz", 1)]              //a username beats someone's display name and the start of another
        [InlineData("@LOZ", 1)]
        [InlineData("lozz", 2)]
        [InlineData("big loz", 2)]          //a display name with a space
        [InlineData("dave", 3)]             //the whole display name beats the start of a username
        [InlineData("<@100000000000000009>", 9)]
        [InlineData("<@!100000000000000009>", 9)]
        [InlineData("100000000000000009", 9)]
        public void Names_FindTheRightPerson(string text, int last) =>
            Assert.Equal(100_000_000_000_000_000UL + (ulong)last, PlayerNames.Find(text, People));

        [Fact]
        public void Names_ThatFitNobodyOrSeveral_DontGuess()
        {
            Assert.Null(PlayerNames.Find("nobody", People));
            Assert.Null(PlayerNames.Find("", People));
            Assert.Null(PlayerNames.Find("12345", People)); //too small for an id
            Assert.Contains("More than one", Assert.Throws<BadInputException>(() => PlayerNames.Find("lo", People)).Message);
            Assert.Null(PlayerNames.Find("lozz", People, wholeName: true)); //money never goes to the start of a name
        }

        [Fact]
        public void Shares_FollowTheCash()
        {
            double share = Money.ShareOf(1_234, 5_678.91);
            Assert.Equal(1_234, Money.FromShare(share, 5_678.91));
            Assert.Equal(1, Money.FromShare(0.001, 50));
            Assert.Equal(0, Money.FromShare(1, 0.5)); //under a dollar: no bet
            Assert.Equal(99, Money.FromShare(1, 99.99));
            Assert.Equal("10% of cash", Money.ShareLabel(0.1));
            Assert.Equal("all in", Money.ShareLabel(1));
            Assert.False(Money.TryReadShare("1000", out _)); //an old button's flat bet
            Assert.False(Money.TryReadShare("NaN", out _));
            Assert.True(Money.TryReadShare(share.ToString(System.Globalization.CultureInfo.InvariantCulture), out double read));
            Assert.Equal(share, read);
        }

        [Fact]
        public void LongText_IsSplitBetweenLines_NeverInsideANumber()
        {
            var lines = Enumerable.Range(1, 200).Select(i => $"{i}. House · worth $123,456,789 · rent $1,234").ToList();
            var embed = DiscordHelper.GetEmbedBuilder("t", string.Join("\n", lines));
            var shown = new[] { embed.Description ?? "" }.Concat(embed.Fields.Select(f => f.Value.ToString()))
                .SelectMany(t => t.Split('\n')).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            Assert.NotEmpty(shown);
            Assert.All(shown, l => Assert.Contains(l, lines));
        }

        [Fact]
        public void Challenges_NeverAskForAPowerUp_AndSwapOneDealtBefore()
        {
            var now = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            for (int seed = 0; seed < 50; seed++)
            {
                var account = new CoinAccount { UserId = 1, Name = "a" };
                Challenges.EnsureDealt(account, now, new Random(seed));
                Assert.DoesNotContain(account.Challenges, c => c.Kind == ChallengeKind.UsePowerUp);

                account.Challenges[0].Kind = ChallengeKind.UsePowerUp; //a set dealt before the change
                Assert.True(Challenges.EnsureDealt(account, now, new Random(seed)));
                Assert.DoesNotContain(account.Challenges, c => c.Kind == ChallengeKind.UsePowerUp);
                Assert.Equal(account.Challenges.Count, account.Challenges.Select(c => c.Kind).Distinct().Count());
            }
        }

        [Fact]
        public void MoneyCharts_StartAtZero_UnlessSomethingIsNegative()
        {
            Assert.Equal(0, StockChart.Floor(5_000, 1_000, true));
            Assert.Equal(0, StockChart.Floor(500, 1_000, true));
            Assert.Equal(-300, StockChart.Floor(-300, 1_000, true));
            Assert.Equal(4_000, StockChart.Floor(5_000, 1_000, false)); //a price chart zooms in
            Assert.Equal(0, StockChart.Floor(5, 1_000, false)); //but never shows a price below 0
        }
    }
}
