using DiscordBot.Exceptions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DiscordBot.Models
{
    /// <summary>
    /// Reads who a player typed after a command, so nobody has to be @mentioned: a mention, a user id, a username, or a server display name.
    /// Usernames win over display names (anyone can change theirs to someone else's), and a whole name over the start of one.
    /// </summary>
    public static class PlayerNames
    {
        /// <summary>Discord ids are at least this big; a smaller number is part of a name.</summary>
        public const ulong SmallestId = 10_000_000_000_000_000;

        private static readonly Regex Mention = new Regex(@"^<@!?(\d+)>$");

        /// <summary>A mention or a bare user id.</summary>
        public static bool TryReadId(string text, out ulong id)
        {
            id = 0;
            string t = (text ?? "").Trim();
            var match = Mention.Match(t);
            if (match.Success) return ulong.TryParse(match.Groups[1].Value, out id) && id != 0;
            return ulong.TryParse(t, out id) && id >= SmallestId;
        }

        /// <summary>
        /// The id of the one person <paramref name="text"/> names, or null when nobody fits. Throws <see cref="BadInputException"/> when several do.
        /// <paramref name="wholeName"/> refuses the start of a name, for commands that shouldn't guess (giving money away, bans).
        /// </summary>
        public static ulong? Find(string text, IEnumerable<(ulong Id, string Username, string DisplayName)> people, bool wholeName = false)
        {
            if (TryReadId(text, out ulong id)) return id;
            string name = (text ?? "").Trim().TrimStart('@').Trim();
            if (name.Length == 0) return null;
            var all = people.ToList();
            bool Is(string n) => string.Equals(n, name, StringComparison.OrdinalIgnoreCase);
            bool Starts(string n) => n != null && n.StartsWith(name, StringComparison.OrdinalIgnoreCase);

            var tries = new List<Func<(ulong Id, string Username, string DisplayName), bool>> { p => Is(p.Username), p => Is(p.DisplayName) };
            if (!wholeName) tries.Add(p => Starts(p.Username) || Starts(p.DisplayName));
            foreach (var fits in tries)
            {
                var found = all.Where(fits).GroupBy(p => p.Id).Select(g => g.First()).ToList();
                if (found.Count == 1) return found[0].Id;
                if (found.Count > 1)
                    throw new BadInputException($"More than one player fits \"{name.Replace("@", "")}\": {string.Join(", ", found.Take(5).Select(p => p.Username))}. Use their username or @mention them.");
            }
            return null;
        }
    }
}
