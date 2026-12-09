using Common.Helpers;
using Discord;
using Microsoft.Extensions.Logging;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>
    /// Heists: `.raid` (your status, revenge and the Most Wanted), `.raid @person` (plan a heist on them), and the heist buttons.
    /// The job itself runs in <see cref="Games.Managers.HeistManager"/>; the rules are in <see cref="Games.Models.Heist.HeistSession"/>,
    /// <see cref="RaidService"/> and <see cref="RaidRules"/>.
    /// </summary>
    public partial class CommandManager
    {
        // ---- typed commands

        /// <summary>`.raid` (your status, revenge, the Most Wanted) or `.raid @person` (plan a heist on them; others can join).</summary>
        private async Task Raid(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            var now = DateTime.UtcNow;
            CoinAccount attacker = await _coinService.Get(message.Author.Id, message.Author.Username);
            if (args.Count == 0)
            {
                await message.Channel.SendMessageAsync(embed: DiscordHelper.GetEmbedBuilder("🕵️ Heists", RaidOverview(attacker, now)).Build());
                return;
            }
            //the last word is the stake when it reads as one (3x, 5000); the rest is who (a mention, an id or a name, which can have spaces)
            var stake = args.Count > 1 ? StakeFrom(args[^1], attacker) : null;
            var who = stake == null ? args : args.Take(args.Count - 1).ToList();
            CoinAccount target;
            try { target = FindRaidTarget(message, string.Join(" ", who)); }
            catch (BadInputException) when (who.Count > 1) { target = FindRaidTarget(message, who[0]); } //as before: the first word alone
            var (multiple, amount) = stake ?? (1, 0.0);
            //off the gateway task: planning posts a dashboard, which can wait on Discord
            _ = Task.Run(async () =>
            {
                try
                {
                    string refusal = await _heistManager.Plan(attacker, target, message.Channel, multiple, amount);
                    if (refusal != null) await message.Channel.SendMessageAsync(refusal, allowedMentions: AllowedMentions.None);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Planning a heist failed");
                }
            });
        }

        /// <summary>The old `.guards`: hiring guards was removed.</summary>
        private Task Guards(DiscordSocketClient client, SocketMessage message, List<string> args) =>
            message.Channel.SendMessageAsync("Guards are gone. Your best cards and your property's security defend you.");

        /// <summary>
        /// The stake in `.raid @person 3x` or `0.25x` (a multiple of the job's usual stake, up to <see cref="RaidRules.MaxStakeMultiple"/>) or
        /// `.raid @person 5000` (an amount, turned into a multiple once the usual stake is known: <see cref="RaidService.MultipleFor"/>). No minimum.
        /// </summary>
        private static (double Multiple, double Amount)? StakeFrom(string text, CoinAccount attacker)
        {
            text = (text ?? "").Trim().ToLowerInvariant();
            if (text.EndsWith("x") && double.TryParse(text.TrimEnd('x'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double multiple))
            {
                if (!(multiple > 0) || multiple > RaidRules.MaxStakeMultiple) throw new BadInputException($"You can stake up to {RaidRules.MaxStakeMultiple}x the job's usual stake (`.raid @person 0.5x` is half of it).");
                return (multiple, 0);
            }
            if (!Money.TryParse(text, attacker.NetWorth, out double amount)) return null; //not a stake: part of the name
            return (1, amount);
        }

        /// <summary>A player to raid: a mention, an id, or the name on their account.</summary>
        private CoinAccount FindRaidTarget(SocketMessage message, string text)
        {
            var accounts = _coinService.GetAll().Accounts;
            ulong id = 0;
            var mentioned = message.MentionedUsers.FirstOrDefault();
            if (mentioned != null)
            {
                if (mentioned.IsBot) throw new BadInputException("Bots don't have anything to raid.");
                id = mentioned.Id;
            }
            else
            {
                var match = Regex.Match(text ?? "", @"^<@!?(\d+)>$");
                if (match.Success) ulong.TryParse(match.Groups[1].Value, out id);
                else ulong.TryParse(text, out id);
            }

            CoinAccount found = id != 0 ? accounts.FirstOrDefault(a => a.UserId == id) : null;
            if (found == null && id == 0)
            {
                string name = (text ?? "").Trim().TrimStart('@');
                found = accounts.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
                if (found == null)
                {
                    var starts = accounts.Where(a => a.Name != null && a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (starts.Count == 1) found = starts[0];
                    else if (starts.Count > 1) throw new BadInputException($"More than one player starts with \"{name}\": {string.Join(", ", starts.Take(5).Select(a => a.Name))}. Use more of the name or @mention them.");
                }
            }
            if (found == null || found.UserId == _botId)
                throw new BadInputException("I can't find that player. @mention them, or use the name on the leaderboard.");
            return found;
        }

        private string RaidOverview(CoinAccount account, DateTime now)
        {
            var data = _coinService.GetAll();
            account.RecentRaidUtcTicks.RemoveAll(t => now.Ticks - t >= TimeSpan.TicksPerHour);
            account.RevengeTokens.RemoveAll(t => t.ExpiresUtcTicks <= now.Ticks);
            var lines = new List<string>
            {
                $"**Jobs left this hour:** {Math.Max(0, RaidRules.RaidsPerHour - account.RecentRaidUtcTicks.Count)} of {RaidRules.RaidsPerHour} · **your crew:** {RaidService.GangLabel(account, now)}",
            };
            var wanted = data.Accounts.FirstOrDefault(a => a.UserId == data.MostWantedUserId);
            if (wanted != null)
                lines.Add($"🎯 **Most Wanted:** {wanted.Name}, bounty **{RaidService.Money(_raidService.MostWantedBountyOn(wanted, now))}** for a crew that robs them " +
                    $"(it grows {RaidRules.MostWantedBountyPerHour:0%} of their worth an hour at the top, up to {RaidRules.MostWantedMaxBounty:0%}).");
            if (account.RevengeTokens.Count > 0)
                lines.Add("🔥 **Revenge ready on:** " + string.Join(", ", account.RevengeTokens.Select(r => $"{r.Name} ({RaidService.Wait(new DateTime(r.ExpiresUtcTicks) - now)} left)")));
            if (account.HeistProtectedUntilUtcTicks > now.Ticks)
                lines.Add($"🚓 The cops are watching your place for {RaidService.Wait(new DateTime(account.HeistProtectedUntilUtcTicks) - now)} after a robbery.");
            lines.Add($"\n`.raid @person` plans a heist on anyone: every player has two stash rooms of cash and stocks ({RaidRules.StashShare:0%} of their worth each, easy to crack), and their properties are extra rooms ({RaidRules.LootHours:0} hours of profit each) that also let the bag hold up to {RaidRules.MaxLootShare:0%} of their worth ({RaidRules.StashMaxLootShare:0%} with no property). Anyone can join the crew (up to {Games.Models.Heist.HeistSession.MaxCrew}); each room you get through adds its loot " +
                $"to the bag, and every room deeper is harder. Grab the bag and run, or push your luck. Stake any amount (no minimum): the crew's stakes set how much of the haul you can carry, and you lose yours if you're caught. Got away: you each choose in private to split or betray. " +
                "`.gang` for your cards.");
            return string.Join("\n", lines);
        }

        // ---- clicks

        /// <summary>The Revenge button under a heist result: the robbed player plans a revenge job on the leader.</summary>
        private async Task RaidComponent(SocketMessageComponent component, string action, string[] args)
        {
            if (action != "revenge")
            {
                await ReplyPrivately(component, "Raids are heists now: `.raid @person` plans one.");
                return;
            }
            if (!await IsOwner(component, args)) return;
            if (args.Length < 2 || !ulong.TryParse(args[1], out ulong targetId) || component.Channel == null)
            {
                await ReplyPrivately(component, "That button doesn't do anything any more.");
                return;
            }
            CoinAccount target = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == targetId);
            if (target == null)
            {
                await ReplyPrivately(component, "That player isn't playing any more.");
                return;
            }
            await component.DeferAsync(ephemeral: true);
            CoinAccount avenger = await _coinService.Get(component.User.Id, component.User.Username);
            string refusal = await _heistManager.Plan(avenger, target, component.Channel);
            await component.FollowupAsync(refusal ?? $"🔥 Revenge job on {target.Name} planned below.", ephemeral: true);
            if (refusal == null) MarkActiveFromInteraction(component);
        }

        private Task RaidModal(SocketModal modal, string action, string[] args) =>
            ReplyPrivately(modal, "Raids are heists now: `.raid @person` plans one.");

        /// <summary>Heist dashboard buttons (`heist:action:id[:choice]`).</summary>
        private async Task HeistComponent(SocketMessageComponent component, string action, string[] args)
        {
            if (args.Length < 1)
            {
                await ReplyPrivately(component, "That button doesn't do anything any more.");
                return;
            }
            //the dashboard edit is the answer to every press but a getaway choice, which is answered privately
            if (action == "choose") await component.DeferAsync(ephemeral: true);
            else await component.DeferAsync();
            string choice = action == "stake" ? component.Data.Values?.FirstOrDefault() : args.Length > 1 ? args[1] : null; //the stake menu sends its pick as a value
            string result = await _heistManager.Act(args[0], action, component.User.Id, component.User.Username, choice);
            if (result != null)
                await component.FollowupAsync(result, ephemeral: true);
            else if (action == "join" && _heistManager.DashboardChannel(args[0]) is IMessageChannel dashboard && dashboard.Id != component.Channel?.Id)
                await component.FollowupAsync($"You're in the crew. The job runs from its dashboard in **#{dashboard.Name}**: it breaks in by itself when the timer runs out.", ephemeral: true);
            if (result == null && (action == "join" || action == "go" || action == "deeper")) MarkActiveFromInteraction(component);
        }
    }
}
