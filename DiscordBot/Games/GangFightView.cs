using Discord;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Games
{
    /// <summary>The gang fight dashboard (<see cref="Managers.GangFightManager"/>): one embed edited in place, fighters in three columns (name, power, win chance).</summary>
    public static class GangFightView
    {
        public const string Prefix = "gf";

        private static string M(double amount) => RaidService.Money(amount);

        public static string Id(string action, GangFightSession s) => ComponentId.Build(Prefix, action, s.Id);

        public static Embed Build(GangFightSession s, TimeSpan timeLeft)
        {
            var embed = new EmbedBuilder().WithTitle("🥊 Gang fight");
            var lines = new List<string>();
            lines.Add($"Ante **{M(s.Ante)}** · pot **{M(s.Pot)}**. Every gang fights with all its cards, one gang is taken out each round (the weakest most often), and the last one standing wins the pot less {GangFight.RakeShare:0%} for the jackpot.");
            if (s.Fighters.Any(f => f.Stake < s.Ante))
                lines.Add("🃏 Some are in short (all-in): stakes only count up to the smallest winner's, so a short stack wins from each gang only what it put in, and the rest comes back.");

            //three columns: who, how strong, and how likely to win. Fighters taken out show their place instead
            var chances = GangFight.WinChances(s.Fighters.Select(f => f.Power).ToList());
            var names = new List<string>();
            var powers = new List<string>();
            var odds = new List<string>();
            for (int i = 0; i < s.Fighters.Count; i++)
            {
                var f = s.Fighters[i];
                int? place = s.PlaceOf(f.UserId);
                bool won = s.Stage == GangFightStage.Done && s.Result != null && s.Result.WinnerId == f.UserId;
                string mark = won ? "🏆" : place != null ? "💀" : f.UserId == s.HostId && s.Stage == GangFightStage.Lobby ? "👑" : "⚔️";
                string shown = Format.Sanitize(f.Name) + (f.Stake < s.Ante ? $" ({M(f.Stake)})" : "");
                names.Add(place != null ? $"{mark} ~~{shown}~~" : $"{mark} {shown}");
                powers.Add($"{f.Power:0} ({f.Cards} card{(f.Cards == 1 ? "" : "s")})");
                odds.Add(place != null ? $"out, {Ordinal(place.Value)}" : s.Stage == GangFightStage.Lobby || s.Stage == GangFightStage.Fighting ? $"{chances[i]:P0}" : won ? "winner" : "-");
            }
            if (s.Fighters.Count > 0)
            {
                embed.AddField("Fighter", string.Join("\n", names), inline: true);
                embed.AddField("Gang power", string.Join("\n", powers), inline: true);
                embed.AddField("Win chance", string.Join("\n", odds), inline: true);
            }

            switch (s.Stage)
            {
                case GangFightStage.Lobby:
                    lines.Add($"**Join** to put in {M(s.Ante)}, or all your cash if you have less, down to a tenth of the ante (2 to {GangFight.MaxFighters} gangs). 👑 {Format.Sanitize(s.Host?.Name ?? "?")} can **start** it now, or it starts <t:{new DateTimeOffset(DateTime.SpecifyKind(s.Deadline, DateTimeKind.Utc)).ToUnixTimeSeconds()}:R>. Win chances change as people join.");
                    break;
                case GangFightStage.Fighting:
                    lines.Add(RoundLog(s));
                    break;
                default:
                    if (s.End == GangFightEnd.Cancelled)
                        lines.Add($"The fight was called off. {s.CancelReason}");
                    else
                    {
                        lines.Add(RoundLog(s));
                        var w = s.Winner;
                        if (w != null && s.Result != null)
                            lines.Add($"🏆 **{Format.Sanitize(w.Name)}** wins **{M(s.Result.Payout)}** (**{Signed(s.Result.Payout - s.Result.WinnerMatched)}** on what was at risk). {M(s.Result.Rake)} went into the jackpot. Every other gang loses what was matched" + (s.Result.Refunded.Count > 0 ? "; stakes nobody could match came back: " + string.Join(", ", s.Result.Refunded) + "." : "."));
                        if (s.Result != null)
                        {
                            if (s.Result.Notes.Count > 0) lines.Add(string.Join("\n", s.Result.Notes));
                            lines.Add(s.Result.XpFor.Count > 0
                                ? $"⭐ Strongest cards earn XP ({GangFight.WinnerXp} for the winner, {GangFight.LoserXp} for the rest): " + string.Join(", ", s.Result.XpFor.Select(Format.Sanitize)) + (s.Result.LevelUps.Count > 0 ? "\n" + string.Join(" ", s.Result.LevelUps) : "")
                                : $"No XP this time: it takes {M(GangFight.XpMinAnte)} or more really at risk, and {GangFight.XpFightsPerHour} fight an hour.");
                        }
                    }
                    break;
            }
            embed.WithDescription(string.Join("\n\n", lines.Where(l => l.Length > 0)));
            embed.WithColor(s.Stage == GangFightStage.Done && s.End == GangFightEnd.Played ? Color.Gold : s.Stage == GangFightStage.Fighting ? Color.Red : Color.DarkGrey);
            return embed.Build();
        }

        private static string RoundLog(GangFightSession s)
        {
            var names = s.Fighters.ToDictionary(f => f.UserId, f => f.Name);
            var lines = s.Rounds.Take(s.RoundsShown).Select(r =>
                $"Round {r.Number}: 💀 **{Format.Sanitize(names.GetValueOrDefault(r.Eliminated, "?"))}**'s gang is taken out ({(r.Remaining.Count == 1 ? "1 left" : r.Remaining.Count + " left")})");
            string text = string.Join("\n", lines);
            return s.Stage == GangFightStage.Fighting && s.RoundsShown == 0 ? "🥊 The gangs square up..." : text;
        }

        public static MessageComponent Buttons(GangFightSession s)
        {
            if (s.Stage != GangFightStage.Lobby) return new ComponentBuilder().Build();
            return new ComponentBuilder()
                .WithButton($"Join ({M(s.Ante)})", Id("join", s), ButtonStyle.Success, disabled: s.Fighters.Count >= GangFight.MaxFighters)
                .WithButton("Start now", Id("start", s), ButtonStyle.Danger)
                .WithButton("Leave", Id("leave", s), ButtonStyle.Secondary)
                .Build();
        }

        private static string Ordinal(int place) => place switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => place + "th" };
        private static string Signed(double amount) => (amount >= 0 ? "+" : "-") + M(Math.Abs(amount));
        private static string Wait(TimeSpan span) => span.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Ceiling(span.TotalSeconds))}s" : RaidService.Wait(span);
    }
}
