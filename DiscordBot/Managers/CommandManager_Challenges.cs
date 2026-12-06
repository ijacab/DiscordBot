using Common.Helpers;
using Discord;
using Discord.WebSocket;
using DiscordBot.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>Daily challenges (<see cref="Challenges"/>): `.daily`, and paying finished ones from the minute loop.</summary>
    public partial class CommandManager
    {
        /// <summary>`.daily` (`.challenges`): your three challenges, your streak and when the next set comes.</summary>
        private async Task Daily(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            await message.Channel.SendMessageAsync(embed: DiscordHelper.GetEmbedBuilder($"🏁 {account.Name}'s challenges", await DailyText(account)).Build());
        }

        /// <summary>The challenges text, dealing a new set first if one is due.</summary>
        private async Task<string> DailyText(CoinAccount account)
        {
            var now = DateTime.UtcNow;
            if (Challenges.EnsureDealt(account, now))
                await _coinService.Update();
            double worth = _worth.TotalWorth(account);
            var lines = account.Challenges.Select(Challenges.Describe).ToList();
            var next = new DateTime(account.ChallengeSetUtcTicks, DateTimeKind.Utc) + Challenges.SetLength - now;
            lines.Add("");
            lines.Add($"Each pays what you put into it (the bets, the buy, the stake, the loot) up to **{Money.Format(Challenges.Reward(worth))}** ({Challenges.RewardShare:0%} of your worth), " +
                $"at least {Money.Format(Challenges.MinReward)}; a card drop or a power-up pays it in full. All three add a streak bonus of " +
                $"{Challenges.StreakBonusPerSet:0%} of your worth per set in a row (up to {Challenges.MaxStreak}, and at most what the three paid). Streak: **{account.ChallengeStreak}**.");
            lines.Add($"New challenges in {(next.TotalHours >= 1 ? $"{(int)next.TotalHours}h {next.Minutes}m" : $"{Math.Max(1, (int)Math.Ceiling(next.TotalMinutes))}m")} (on your own clock, not midnight). Keep the streak by finishing a set within {Challenges.StreakWindow.TotalHours:0}h of the last.");
            return string.Join("\n", lines);
        }

        /// <summary>Every minute: pays finished challenges and says so in the channel each player last used money in (else the newest active one).</summary>
        private async Task PayChallenges(DiscordSocketClient client)
        {
            var data = _coinService.GetAll();
            var now = DateTime.UtcNow;
            var byChannel = new Dictionary<ulong, List<string>>();
            IMessageChannel Postable(ulong id) => id != 0 && client.GetChannel(id) is IMessageChannel c && !_coinService.IsQuietChannel(c) ? c : null;
            ulong fallback = _coinService.RecentChannels().FirstOrDefault(id => Postable(id) != null);
            foreach (var account in data.Accounts.Where(a => a.Challenges.Any(c => c.Done && !c.Paid)).ToList())
            {
                var paid = Challenges.PayDone(data, account, _worth.TotalWorth(account), now);
                if (paid.Count == 0) continue;
                ulong channelId = Postable(account.LastChannelId) != null ? account.LastChannelId : fallback;
                if (!byChannel.TryGetValue(channelId, out var lines)) byChannel[channelId] = lines = new List<string>();
                lines.AddRange(paid);
            }
            if (byChannel.Count == 0) return;
            await _coinService.Update();
            foreach (var (channelId, lines) in byChannel)
            {
                if (client.GetChannel(channelId) is not IMessageChannel channel || _coinService.IsQuietChannel(channel)) continue;
                try
                {
                    await channel.SendMessageAsync(string.Join("\n", lines.Take(10)), allowedMentions: AllowedMentions.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Couldn't announce challenges in {Channel}", channelId);
                }
            }
        }
    }
}
