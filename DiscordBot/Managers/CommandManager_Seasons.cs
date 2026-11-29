using Microsoft.Extensions.Logging;
using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Models;
using DiscordBot.Services;
using Common.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>`.seasons`: the leaderboards and player stats from seasons saved by `.archiveleaderboard` (<see cref="SeasonArchive"/>).</summary>
    public partial class CommandManager
    {
        private const int SeasonListSize = 15;
        private const int SeasonBoardSize = 20;
        private const string SeasonStocksNote = "Seasons archived before total worth was saved count cash + property - debt only (stocks weren't saved).";
        private const string SeasonWorthNote = "Worth is the total (cash, stocks, property less debt) taken when the season was archived.";

        /// <summary>
        /// `.seasons` lists the archived seasons, `.seasons 2` is that season's leaderboard and `.seasons 2 @person [page]` one player's stats
        /// from it. Reading and parsing the files runs off the gateway task, with its own error replies.
        /// </summary>
        private Task Seasons(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count > 3) throw new BadSyntaxException();
            if (args.Count >= 1 && !int.TryParse(args[0].TrimStart('#'), out _)) throw new BadSyntaxException();
            _ = Task.Run(async () =>
            {
                try
                {
                    if (args.Count == 0) await message.Channel.SendMessageAsync(embed: SeasonListEmbed());
                    else
                    {
                        int number = int.Parse(args[0].TrimStart('#'));
                        if (args.Count == 1) await message.Channel.SendMessageAsync(embed: SeasonBoardEmbed(number, message.Author.Id));
                        else
                        {
                            var (embed, menu) = SeasonStatsEmbed(number, args[1], args.Count > 2 ? args[2] : null, message);
                            await message.Channel.SendMessageAsync(embed: embed, components: menu);
                        }
                    }
                }
                catch (BadInputException ex)
                {
                    try { await message.Channel.SendMessageAsync($"{message.Author.Mention} {ex.Message}", allowedMentions: AllowedMentions.None); }
                    catch (Exception) { }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Reading a season archive failed");
                    try { await message.Channel.SendMessageAsync("Couldn't read the season archive. Try again in a bit."); }
                    catch (Exception) { }
                }
            });
            return Task.CompletedTask;
        }

        private static string Medal(int place) => place == 1 ? "🥇" : place == 2 ? "🥈" : place == 3 ? "🥉" : $"{place}.";

        /// <summary>An embed whose text is split into fields of a few rows each, so no field passes Discord's limit and no row is cut.</summary>
        private static Embed RowsEmbed(string title, IReadOnlyList<string> rows, int rowsPerField, string footer)
        {
            var embed = new EmbedBuilder().WithTitle(title).WithColor(Color.DarkPurple);
            for (int i = 0; i < rows.Count; i += rowsPerField)
            {
                string text = string.Join("\n", rows.Skip(i).Take(rowsPerField));
                embed.AddField(i == 0 ? "⠀" : "⠀", text.Length > 1000 ? text.Substring(0, 1000) : text);
            }
            if (!string.IsNullOrEmpty(footer)) embed.WithFooter(footer.Length > 2000 ? footer.Substring(0, 2000) : footer);
            return embed.Build();
        }

        private Embed SeasonListEmbed()
        {
            var seasons = SeasonArchive.List();
            if (seasons.Count == 0)
                throw new BadInputException("No seasons have been archived yet. A bot admin saves one with `.archiveleaderboard`.");
            var rows = new List<string>();
            foreach (var entry in seasons.OrderByDescending(e => e.Number).Take(SeasonListSize))
            {
                string when = entry.ArchivedUtc.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
                try
                {
                    var summary = SeasonArchive.Summarise(entry);
                    string top = string.Join(" · ", summary.Top.Select((t, i) => $"{Medal(i + 1)} {Format.Sanitize(t.Name)} {Money.Format(t.Worth)}"));
                    rows.Add($"**Season {entry.Number}** · {when} · {summary.Players} players" + (top.Length > 0 ? $"\n  {top}" : ""));
                }
                catch (BadInputException)
                {
                    rows.Add($"**Season {entry.Number}** · {when} · file couldn't be read");
                }
            }
            if (seasons.Count > SeasonListSize) rows.Add($"…and {seasons.Count - SeasonListSize} older.");
            rows.Add("`.seasons 2` is that season's leaderboard, `.seasons 2 @person` a player's stats from it.");
            return RowsEmbed("🗓️ Seasons", rows, 4, SeasonStocksNote);
        }

        private Embed SeasonBoardEmbed(int number, ulong userId)
        {
            var data = SeasonArchive.Load(number);
            var ranked = SeasonArchive.Ranked(data);
            if (ranked.Count == 0) throw new BadInputException($"Season {number} has no players.");
            var rows = new List<string>();
            for (int i = 0; i < ranked.Count && i < SeasonBoardSize; i++)
            {
                var account = ranked[i];
                var parts = new List<string> { $"💵 {Money.Format(account.NetWorth)}" };
                double property = account.Properties.Sum(p => PropertyCatalog.SaleValue(p.Kind, data.PropertyIndex));
                if (property > 0) parts.Add($"🏠 {Money.Format(property)}");
                if (account.Debt > 0) parts.Add($"💳 -{Money.Format(account.Debt)}");
                rows.Add($"{Medal(i + 1)} **{Format.Sanitize(account.Name ?? "unknown")}**: {Money.Format(SeasonArchive.WorthIn(data, account))}\n  ↳ {string.Join(" · ", parts)}");
            }
            int me = ranked.FindIndex(a => a.UserId == userId);
            if (me >= SeasonBoardSize)
                rows.Add($"…you were {me + 1} with {Money.Format(SeasonArchive.WorthIn(data, ranked[me]))}.");
            return RowsEmbed($"🗓️ Season {number} · {ranked.Count} players", rows, 5, SeasonArchive.HasStockWorth(data) ? SeasonWorthNote : SeasonStocksNote);
        }

        /// <summary>One player's stats page from a season, and the page menu.</summary>
        private (Embed Embed, MessageComponent Menu) SeasonStatsEmbed(int number, string who, string page, SocketMessage message)
        {
            var data = SeasonArchive.Load(number);
            CoinAccount account;
            if (who.StartsWith("me", StringComparison.OrdinalIgnoreCase) && who.Length == 2) account = SeasonArchive.Find(data, message.Author.Id, null);
            else if (DiscordHelper.TryGetUserId(who, out ulong userId)) account = SeasonArchive.Find(data, userId, null);
            else account = SeasonArchive.Find(data, 0, who);
            if (account == null)
                throw new BadInputException($"{(who.Equals("me", StringComparison.OrdinalIgnoreCase) ? "You weren't" : $"{who} wasn't")} playing in season {number}. `.seasons {number}` lists who was.");

            StatsReport.Section section = StatsReport.Sections[0];
            if (page != null)
                section = StatsReport.Find(page) ?? throw new BadInputException($"There's no stats page called {page}. Pages: {string.Join(", ", StatsReport.Sections.Select(s => s.Key))}.");
            return (SeasonStatsPage(number, data, account, section), SeasonStatsMenu(number, account.UserId, section.Key));
        }

        private Embed SeasonStatsPage(int number, CoinAccounts data, CoinAccount account, StatsReport.Section section)
        {
            var ranked = SeasonArchive.Ranked(data);
            double index = data.PropertyIndex;
            var archived = SeasonArchive.List().FirstOrDefault(e => e.Number == number)?.ArchivedUtc ?? DateTime.UtcNow;
            var context = new StatsContext
            {
                StocksValue = 0,
                PropertyValue = account.Properties.Sum(p => PropertyCatalog.SaleValue(p.Kind, index)),
                HourlyRent = account.Properties.Sum(p => PropertyCatalog.NetRentPerHour(p.Kind, index)),
                Rank = ranked.IndexOf(account) + 1,
                Players = ranked.Count,
                JackpotPool = data.JackpotPool,
                EnteredDraws = 0,
                PrestigeDisabled = _appSettings.PrestigeDisabled,
                Now = archived,
                NameOf = id => data.Accounts.FirstOrDefault(a => a.UserId == id)?.Name ?? id.ToString(),
            };
            string text = StatsReport.Build(section.Key, account, context) + $"\n\n*Season {number} archive. Stock holdings, the jackpot's live roll count and raffle entries weren't saved, so those read as none.*";
            return DiscordHelper.GetEmbedBuilder($"{account.Name} · Season {number} · {section.Emoji} {section.Label}", text).Build();
        }

        private static MessageComponent SeasonStatsMenu(int number, ulong accountId, string current)
        {
            var menu = new SelectMenuBuilder()
                .WithCustomId(ComponentId.Build(MoneyComponents.Stats, "season", number.ToString(), accountId.ToString()))
                .WithPlaceholder($"Season {number} stats…");
            foreach (var section in StatsReport.Sections)
                menu.AddOption(section.Label, section.Key, emote: new Emoji(section.Emoji), isDefault: section.Key == current);
            return new ComponentBuilder().WithSelectMenu(menu).Build();
        }

        /// <summary>The page picker under a season's stats message. Public, like `.stats`.</summary>
        private async Task SeasonStatsComponent(SocketMessageComponent component, string[] args)
        {
            if (args.Length < 2 || !int.TryParse(args[0], out int number) || !ulong.TryParse(args[1], out ulong accountId) || component.Data.Values.Count == 0)
            {
                await ReplyPrivately(component, "That menu doesn't do anything any more.");
                return;
            }
            await component.DeferAsync();
            try
            {
                var data = SeasonArchive.Load(number);
                var account = SeasonArchive.Find(data, accountId, null);
                if (account == null)
                {
                    await component.FollowupAsync("That player isn't in that season any more.", ephemeral: true);
                    return;
                }
                var section = StatsReport.Find(component.Data.Values.First()) ?? StatsReport.Sections[0];
                Embed embed = SeasonStatsPage(number, data, account, section);
                MessageComponent menu = SeasonStatsMenu(number, accountId, section.Key);
                await component.Message.ModifyAsync(m =>
                {
                    m.Embed = embed;
                    m.Components = menu;
                });
            }
            catch (BadInputException ex)
            {
                await component.FollowupAsync(ex.Message, ephemeral: true);
            }
        }
    }
}
