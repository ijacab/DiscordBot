using DiscordBot.Exceptions;
using DiscordBot.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Services
{
    /// <summary>
    /// The seasons saved by `.archiveleaderboard`: each is the whole <see cref="CoinAccounts"/> save as
    /// <c>leaderboard_season&lt;N&gt;.json</c> in the bot's working directory. The stock market isn't in them (it's saved apart), so a
    /// season's worth is cash + property - debt. Pure file handling, no Discord.
    /// </summary>
    public static class SeasonArchive
    {
        public const string FilePrefix = "leaderboard_season";
        public const string FileExtension = ".json";
        private const int CacheSize = 3;

        /// <summary>Where the files are. Tests point it at a temp folder.</summary>
        public static string Directory { get; set; } = null;

        private static string Folder => Directory ?? System.IO.Directory.GetCurrentDirectory();
        private static string PathOf(int number) => System.IO.Path.Combine(Folder, $"{FilePrefix}{number}{FileExtension}");

        public sealed record Entry(int Number, string Path, DateTime ArchivedUtc);

        /// <summary>One season in the list: how many players and who was on top.</summary>
        public sealed record Summary(int Players, List<(string Name, double Worth)> Top);

        /// <summary>Every archived season, oldest first. Ordered by the number, not the text ("season10" comes after "season9").</summary>
        public static List<Entry> List()
        {
            if (!System.IO.Directory.Exists(Folder)) return new List<Entry>();
            var found = new List<Entry>();
            foreach (string file in System.IO.Directory.GetFiles(Folder, $"{FilePrefix}*{FileExtension}"))
            {
                var match = Regex.Match(System.IO.Path.GetFileName(file), $"^{FilePrefix}([0-9]{{1,6}}){Regex.Escape(FileExtension)}$");
                if (match.Success) found.Add(new Entry(int.Parse(match.Groups[1].Value), file, File.GetLastWriteTimeUtc(file)));
            }
            return found.OrderBy(e => e.Number).ToList();
        }

        /// <summary>The number the next archive gets: one more than the highest so far.</summary>
        public static int NextNumber() => List().Select(e => e.Number).DefaultIfEmpty(0).Max() + 1;

        private static readonly object _saveLock = new object();

        /// <summary>
        /// Saves a season under the next number, through a temp file, never over an existing one. <paramref name="totalWorth"/> (the live total
        /// worth, with stocks) is written beside the accounts as <see cref="CoinAccounts.ArchivedWorth"/>, since the stock market isn't part of
        /// the file. The accounts are serialised under <see cref="Money.Sync"/>, like the real save. Returns the number.
        /// </summary>
        public static int Save(CoinAccounts data, Func<CoinAccount, double> totalWorth = null)
        {
            //the worth is worked out first: it takes the stock lock, which must not be taken inside Money.Sync
            Dictionary<ulong, double> worth = null;
            if (totalWorth != null)
            {
                worth = new Dictionary<ulong, double>();
                foreach (var account in data.Accounts.ToList()) worth[account.UserId] = Math.Round(totalWorth(account), 2);
            }
            string json;
            lock (Money.Sync) json = JsonConvert.SerializeObject(data);
            if (worth != null)
            {
                var document = Newtonsoft.Json.Linq.JObject.Parse(json);
                document["ArchivedWorth"] = Newtonsoft.Json.Linq.JObject.FromObject(worth.ToDictionary(p => p.Key.ToString(), p => p.Value));
                json = document.ToString(Formatting.None);
            }

            lock (_saveLock)
            {
                System.IO.Directory.CreateDirectory(Folder);
                int number = NextNumber();
                string path = PathOf(number);
                string temp = path + ".tmp";
                try
                {
                    File.WriteAllText(temp, json);
                    File.Move(temp, path, overwrite: false);
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                return number;
            }
        }

        private static readonly object _cacheLock = new object();
        private static readonly List<(string Path, DateTime Written, CoinAccounts Data)> _cache = new List<(string, DateTime, CoinAccounts)>();
        private static readonly Dictionary<string, (DateTime Written, Summary Summary)> _summaries = new Dictionary<string, (DateTime, Summary)>();

        /// <summary>Reads a season. Throws <see cref="BadInputException"/> when there's no such season or its file can't be read.</summary>
        public static CoinAccounts Load(int number)
        {
            var entry = List().FirstOrDefault(e => e.Number == number)
                ?? throw new BadInputException(NoSuchSeason(number));
            lock (_cacheLock)
            {
                var hit = _cache.FirstOrDefault(c => c.Path == entry.Path && c.Written == entry.ArchivedUtc);
                if (hit.Data != null) return hit.Data;
            }
            CoinAccounts data;
            try
            {
                data = JsonConvert.DeserializeObject<CoinAccounts>(File.ReadAllText(entry.Path));
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException)
            {
                throw new BadInputException($"Season {number}'s file couldn't be read.");
            }
            if (data?.Accounts == null) throw new BadInputException($"Season {number}'s file couldn't be read.");
            lock (_cacheLock)
            {
                _cache.RemoveAll(c => c.Path == entry.Path);
                _cache.Add((entry.Path, entry.ArchivedUtc, data));
                while (_cache.Count > CacheSize) _cache.RemoveAt(0);
            }
            return data;
        }

        private static string NoSuchSeason(int number)
        {
            var all = List();
            return all.Count == 0 ? "No seasons have been archived yet." : $"There's no season {number}. Archived seasons: {string.Join(", ", all.Select(e => e.Number))}.";
        }

        /// <summary>What a player was worth: cash + property (at the given property index) - debt. This leaves out stocks, which aren't in the accounts.</summary>
        public static double WorthOf(CoinAccount account, double propertyIndex) =>
            account.NetWorth + account.Properties.Sum(p => PropertyCatalog.SaleValue(p.Kind, propertyIndex)) - account.Debt;

        /// <summary>A player's worth in that season: the total saved when it was archived (with stocks) if there is one, else <see cref="WorthOf"/>.</summary>
        public static double WorthIn(CoinAccounts data, CoinAccount account) =>
            data.ArchivedWorth != null && data.ArchivedWorth.TryGetValue(account.UserId, out double saved) ? saved : WorthOf(account, data.PropertyIndex);

        /// <summary>Whether the season's worth includes stocks (it was archived after the total was saved).</summary>
        public static bool HasStockWorth(CoinAccounts data) => data.ArchivedWorth != null && data.ArchivedWorth.Count > 0;

        /// <summary>The season's players, richest first.</summary>
        public static List<CoinAccount> Ranked(CoinAccounts data) =>
            data.Accounts.OrderByDescending(a => WorthIn(data, a)).ThenBy(a => a.UserId).ToList();

        /// <summary>The player count and top three of a season, remembered until its file changes.</summary>
        public static Summary Summarise(Entry entry)
        {
            lock (_cacheLock)
                if (_summaries.TryGetValue(entry.Path, out var known) && known.Written == entry.ArchivedUtc) return known.Summary;
            var data = Load(entry.Number);
            var summary = new Summary(data.Accounts.Count, Ranked(data).Take(3).Select(a => (a.Name ?? "unknown", WorthIn(data, a))).ToList());
            lock (_cacheLock) _summaries[entry.Path] = (entry.ArchivedUtc, summary);
            return summary;
        }

        /// <summary>Finds a player in a season by user id, or by name (exactly, or the only one starting with it, ignoring case).</summary>
        public static CoinAccount Find(CoinAccounts data, ulong userId, string name)
        {
            if (userId != 0) return data.Accounts.FirstOrDefault(a => a.UserId == userId);
            name = (name ?? "").Trim().TrimStart('@');
            if (name.Length == 0) return null;
            var exact = data.Accounts.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var starts = data.Accounts.Where(a => a.Name != null && a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
            return starts.Count == 1 ? starts[0] : null;
        }

        /// <summary>For tests: forgets what was read.</summary>
        public static void ClearCache()
        {
            lock (_cacheLock)
            {
                _cache.Clear();
                _summaries.Clear();
            }
        }
    }
}
