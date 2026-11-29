using DiscordBot.Exceptions;
using DiscordBot.Models;
using DiscordBot.Services;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>The seasons saved by `.archiveleaderboard`, read back by `.seasons`. Uses a temp folder, never the real one.</summary>
    [Collection("SeasonArchive")]
    public class SeasonArchiveTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "seasons_" + Guid.NewGuid().ToString("N"));

        public SeasonArchiveTests()
        {
            Directory.CreateDirectory(_folder);
            SeasonArchive.Directory = _folder;
            SeasonArchive.ClearCache();
        }

        public void Dispose()
        {
            SeasonArchive.Directory = null;
            SeasonArchive.ClearCache();
            Directory.Delete(_folder, true);
        }

        private static CoinAccounts Season(params (ulong Id, string Name, double Cash, double Debt)[] players)
        {
            var data = new CoinAccounts { PropertyIndex = 1.0 };
            foreach (var p in players) data.Accounts.Add(new CoinAccount { UserId = p.Id, Name = p.Name, NetWorth = p.Cash, Debt = p.Debt });
            return data;
        }

        [Fact]
        public void Seasons_AreOrderedAndNumberedByTheirNumber_NotTheirText()
        {
            foreach (int n in new[] { 1, 2, 9, 10, 11 })
                File.WriteAllText(Path.Combine(_folder, $"leaderboard_season{n}.json"), JsonConvert.SerializeObject(Season((1, "a", 10, 0))));
            File.WriteAllText(Path.Combine(_folder, "leaderboard_seasonX.json"), "{}"); //not a season
            File.WriteAllText(Path.Combine(_folder, "leaderboard_season3.json.tmp"), "{}");

            Assert.Equal(new[] { 1, 2, 9, 10, 11 }, SeasonArchive.List().Select(e => e.Number));
            Assert.Equal(12, SeasonArchive.NextNumber()); //the old text sort numbered the next one 10 again and overwrote it
        }

        [Fact]
        public void Save_NumbersFromOne_NeverOverwrites_AndRoundTrips()
        {
            Assert.Equal(1, SeasonArchive.NextNumber());
            Assert.Equal(1, SeasonArchive.Save(Season((1, "a", 500, 0))));
            Assert.Equal(2, SeasonArchive.Save(Season((2, "b", 900, 0))));
            Assert.Equal("a", SeasonArchive.Load(1).Accounts.Single().Name);
            Assert.Equal("b", SeasonArchive.Load(2).Accounts.Single().Name);
            Assert.DoesNotContain(Directory.GetFiles(_folder), f => f.EndsWith(".tmp"));
        }

        [Fact]
        public void Load_RefusesAMissingSeason_AndABrokenFile_Clearly()
        {
            var empty = Assert.Throws<BadInputException>(() => SeasonArchive.Load(3));
            Assert.Contains("No seasons", empty.Message);
            SeasonArchive.Save(Season((1, "a", 1, 0)));
            var missing = Assert.Throws<BadInputException>(() => SeasonArchive.Load(3));
            Assert.Contains("There's no season 3", missing.Message);
            Assert.Contains("1", missing.Message);

            File.WriteAllText(Path.Combine(_folder, "leaderboard_season7.json"), "{not json");
            Assert.Contains("couldn't be read", Assert.Throws<BadInputException>(() => SeasonArchive.Load(7)).Message);
        }

        [Fact]
        public void Load_ReadsAnOldFileWithTheSingleCardShape()
        {
            File.WriteAllText(Path.Combine(_folder, "leaderboard_season1.json"),
                "{\"Accounts\":[{\"UserId\":5,\"Name\":\"old\",\"NetWorth\":100,\"RaidStance\":1,\"BattlePerson\":{\"Name\":\"Gary\",\"Level\":3,\"Rarity\":1,\"Ability\":4}}],\"CarriedCards\":{}}");
            var account = SeasonArchive.Load(1).Accounts.Single();
            Assert.Equal("Gary", Assert.Single(account.Cards).Name);
        }

        [Fact]
        public void Worth_IsCashPlusPropertyMinusDebt_AndRankingIsRichestFirst()
        {
            var data = Season((1, "poor", 100, 0), (2, "rich", 5_000, 0), (3, "owner", 0, 0), (4, "indebted", 9_000, 8_500));
            data.Accounts[2].Properties.Add(new PropertyHolding { Kind = PropertyKind.House });
            double house = PropertyCatalog.SaleValue(PropertyKind.House, 1.0);

            Assert.Equal(house, SeasonArchive.WorthOf(data.Accounts[2], data.PropertyIndex), 2);
            Assert.Equal(500, SeasonArchive.WorthOf(data.Accounts[3], data.PropertyIndex));
            Assert.Equal(new[] { "owner", "rich", "indebted", "poor" }, SeasonArchive.Ranked(data).Select(a => a.Name));
        }

        [Fact]
        public void Save_WithTotalWorth_RanksByItSoStocksCount()
        {
            var data = Season((1, "cash", 5_000, 0), (2, "crypto", 100, 0));
            int n = SeasonArchive.Save(data, a => a.UserId == 2 ? 9_000_000 : 5_000); //the crypto player's stocks aren't in the accounts
            var loaded = SeasonArchive.Load(n);
            Assert.True(SeasonArchive.HasStockWorth(loaded));
            Assert.Equal(new[] { "crypto", "cash" }, SeasonArchive.Ranked(loaded).Select(a => a.Name));
            Assert.Equal(9_000_000, SeasonArchive.WorthIn(loaded, loaded.Accounts[1]));
            Assert.Empty(data.ArchivedWorth); //the live save isn't touched

            int old = SeasonArchive.Save(data); //no totals: falls back to cash + property - debt
            Assert.False(SeasonArchive.HasStockWorth(SeasonArchive.Load(old)));
            Assert.Equal(new[] { "cash", "crypto" }, SeasonArchive.Ranked(SeasonArchive.Load(old)).Select(a => a.Name));
        }

        [Fact]
        public void Summary_HasThePlayerCountAndTopThree_AndFindMatchesIdOrName()
        {
            SeasonArchive.Save(Season((1, "alice", 400, 0), (2, "bob", 900, 0), (3, "cara", 700, 0), (4, "dan", 100, 0)));
            var summary = SeasonArchive.Summarise(SeasonArchive.List().Single());
            Assert.Equal(4, summary.Players);
            Assert.Equal(new[] { "bob", "cara", "alice" }, summary.Top.Select(t => t.Name));

            var data = SeasonArchive.Load(1);
            Assert.Equal("cara", SeasonArchive.Find(data, 3, null).Name);
            Assert.Equal("dan", SeasonArchive.Find(data, 0, "@DAN").Name);
            Assert.Equal("alice", SeasonArchive.Find(data, 0, "ali").Name); //the only one starting with it
            Assert.Null(SeasonArchive.Find(data, 0, "zed"));
            Assert.Null(SeasonArchive.Find(data, 99, null));
        }

        [Fact]
        public void AStatsPageFromAnArchive_Renders()
        {
            var data = Season((1, "alice", 400, 0), (2, "bob", 900, 0));
            data.Accounts[0].Stats.RaidsWon = 4;
            var ranked = SeasonArchive.Ranked(data);
            var context = new StatsContext { Rank = ranked.IndexOf(data.Accounts[0]) + 1, Players = ranked.Count, PrestigeDisabled = true, NameOf = id => id.ToString() };
            foreach (var section in StatsReport.Sections)
                Assert.False(string.IsNullOrWhiteSpace(StatsReport.Build(section.Key, data.Accounts[0], context)), section.Key);
            Assert.Equal(2, context.Rank);
        }
    }
}
