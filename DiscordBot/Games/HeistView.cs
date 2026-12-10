using Discord;
using DiscordBot.Games.Models.Heist;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Games
{
    /// <summary>The heist dashboard's text and buttons (<see cref="Managers.HeistManager"/>), one embed edited in place as the job goes on.</summary>
    public static class HeistView
    {
        public const string Prefix = "heist";

        private static string Id(string action, HeistSession s, params string[] more) =>
            ComponentId.Build(Prefix, action, new[] { s.Id }.Concat(more).ToArray());

        private static string M(double amount) => RaidService.Money(amount);
        private static string Pct(double chance) => RaidService.ChancePercent(chance) + "%";

        public static string Title(HeistSession s)
        {
            string job = s.IsVault ? "🏦 Vault job" : s.IsRevenge ? "🔥 Revenge job" : "🕵️ Heist";
            switch (s.Stage)
            {
                case HeistStage.Planning: return $"{job} on {s.TargetName}: planning";
                case HeistStage.Deciding: return $"{job} on {s.TargetName}: inside";
                case HeistStage.Getaway: return $"{job} on {s.TargetName}: the getaway";
                default: return $"{job} on {s.TargetName}: {EndWord(s.End)}";
            }
        }

        private static string EndWord(HeistEnd end) => end switch
        {
            HeistEnd.Caught => "caught",
            HeistEnd.Escaped => "got away",
            HeistEnd.Betrayed => "betrayed",
            HeistEnd.Fought => "a fight over the bag",
            HeistEnd.CalledOff => "called off",
            _ => "over",
        };

        /// <summary>The dashboard text. <paramref name="settled"/> is the money once it's over.</summary>
        public static string Text(HeistSession s, TimeSpan timeLeft, RaidService.HeistSettlement settled = null)
        {
            var lines = new List<string>();
            lines.Add($"**Crew** ({s.Members.Count}/{(s.Solo ? 1 : s.Capacity)}): " + (s.Members.Count == 0 ? "nobody yet" : "") +
                string.Join(", ", s.Members.Select((m, i) => $"{(i == 0 ? "👑 " : "")}{m.Name} ({m.Power:0}{(!s.IsVault && Math.Abs(s.StakeMultiple(m) - 1) > 0.01 ? $", {M(s.StakeOf(m))} stake" : "")})")) + $" · power **{s.AttackPower:0}**" +
                (s.IsRevenge ? $" (🔥 +{RaidRules.RevengeBonus:0%})" : ""));
            if (s.IsVault)
            {
                lines.Add($"**The Vault**: {s.Rooms.Count} rooms, each worth **{M(s.Rooms[0].Loot)}** of the jackpot · security {RaidRules.VaultBaseSecurity:0} + {RaidRules.VaultSecurityPerMember:0} per member, harder deeper in");
                lines.Add($"Stake: {RaidRules.VaultStakeShare:0%} of your worth (at least {M(RaidRules.VaultMinStake)}), into the jackpot if you're caught. What you take is jackpot money: it can't go back in.");
            }
            else
            {
            lines.Add($"**{s.TargetName}**: {s.Rooms.Count} room{(s.Rooms.Count == 1 ? "" : "s")} to rob · gang {s.DefenderPower:0}" +
                (s.PunchDown > 1 ? $" · {RaidService.Pct(s.PunchDown - 1)} harder (the crew is richer)" : "") +
                (s.Bounty > 0 ? $" · 🎯 Most Wanted: **{M(s.Bounty)}** bounty on top (scaled by your stakes) if you rob half their rooms or more" : ""));
            lines.Add($"Rooms: " + string.Join(" → ", s.Rooms.Select((r, i) => $"{i + 1}. {r.Label} +{M(r.Loot)}")));
            lines.Add($"The usual stake is **{M(s.Stake)}**, paid to {s.TargetName} if you're caught (what you can't cover goes on your debt), but there's no minimum: stake any amount from {M(RaidRules.MinStake)} up to {RaidRules.MaxStakeMultiple}x. " +
                $"The crew's stakes set how much of the haul you can carry: **{Pct(s.StakeScale)}** of it now, so the bag holds up to **{M(s.ScaledHaul)}** (of {M(s.FullHaul)}). " +
                (s.StakeScale >= 1 ? "" : "Every room's loot, the Most Wanted bounty and the target's protection afterwards are scaled the same way; stakes that add up to the usual one carry it all. ") +
                (s.Solo ? "" : "The bag is shared by stake, so a bigger stake is a bigger cut once others are in (and a bigger loss if caught)."));
            if (!s.Solo && s.Members.Count > 1 && s.Members.Any(m => Math.Abs(s.StakeMultiple(m) - 1) > 0.01))
            {
                double staked = s.Members.Sum(s.StakeOf);
                lines.Add("Cut if you get away: " + string.Join(", ", s.Members.Select(m => $"{m.Name} {M(s.StakeOf(m))} ({Pct(s.StakeOf(m) / staked)})")));
            }
            }

            if (s.Rolls.Count > 0)
            {
                lines.Add("");
                foreach (var roll in s.Rolls)
                {
                    var room = s.Rooms[roll.Room];
                    lines.Add($"{(roll.Won ? "✅" : "🚨")} Room {roll.Room + 1}: {room.Label} · needed **{roll.Needed}+** ({Pct(roll.Chance)}), rolled **{roll.Roll}**" +
                        (roll.Won ? $" · +{M(roll.Loot)}" : " · caught!"));
                }
                lines.Add($"💰 **Bag: {M(s.Bag)}**");
            }

            lines.Add("");
            switch (s.Stage)
            {
                case HeistStage.Planning when s.IsVault:
                    lines.Add($"Anyone with a gang can **join** (up to {s.Capacity}). The first to join leads. It breaks in by itself in {Wait(timeLeft)} (or as soon as the crew is full and the leader says go)" +
                        (s.Members.Count > 0 ? $"; room 1 is about **{Pct(RaidRules.WinChance(s.AttackPower, RaidRules.VaultBaseSecurity + RaidRules.VaultSecurityPerMember * s.Members.Count))}** with this crew." : "."));
                    break;
                case HeistStage.Planning:
                    lines.Add(s.Solo
                        ? $"👑 {s.LeaderName}, break in when ready ({Wait(timeLeft)}, then it goes anyway)."
                        : $"Anyone with a gang can **join** at the job's stake, then raise their own with the menu. 👑 {s.LeaderName} breaks in when ready; it goes by itself in {Wait(timeLeft)}. " +
                          $"Room 1 is a **{Pct(s.ChanceFor(0))}** chance with this crew. A room's security goes up {HeistSession.DepthStep:0%} for every room deeper, and the loot gets bigger.");
                    break;
                case HeistStage.Deciding:
                    double next = Math.Max(0, Math.Min(s.BagCap, s.Bag + s.LootOf(s.Rooms[s.RoomsCleared])) - s.Bag);
                    lines.Add($"👑 {s.LeaderName}: **grab the bag and run**, or **go deeper** into room {s.RoomsCleared + 1} of {s.Rooms.Count} " +
                        $"(**{Pct(s.NextChance)}** for +{M(next)}, caught means the whole bag is dropped)" +
                        (next < 1 ? ". ⚠️ The bag is full: going deeper can only lose it" : "") + $". Grabs by itself in {Wait(timeLeft)}.");
                    break;
                case HeistStage.Getaway:
                    int chose = s.Members.Count(m => m.Betrays.HasValue);
                    lines.Add($"🚐 Out with **{M(s.Bag)}**{(s.Bounty > 0 ? $" (+ the {M(Math.Floor(s.Bounty * s.StakeScale))} bounty, scaled by your stakes, if they're still Most Wanted and you robbed half their rooms or more)" : "")}. Each of you chooses in private: **🤝 split** or **🔪 betray**. " +
                        $"Nobody betrays: {(s.IsVault ? "even shares" : "shared by stake")}. One betrays: they take it all. Two or more: you fight and drop it. " +
                        $"{chose}/{s.Members.Count} chosen · {Wait(timeLeft)} left (no choice = split).");
                    break;
                default:
                    lines.Add(Outcome(s, settled));
                    break;
            }
            return string.Join("\n", lines);
        }

        private static string Outcome(HeistSession s, RaidService.HeistSettlement settled)
        {
            switch (s.End)
            {
                case HeistEnd.CalledOff:
                    return "The job was called off. Nothing happened.";
                case HeistEnd.Caught:
                    if (settled == null) return "🚓 **Caught!** The bag is dropped.";
                    return s.IsVault
                        ? $"🚓 **Caught!** The bag is dropped and {M(settled?.StakesLost ?? 0)} in stakes goes into the jackpot."
                        : $"🚓 **Caught!** The bag is dropped and {s.TargetName} keeps {M(settled.StakesLost)} in stakes.";
                case HeistEnd.Fought:
                    return $"🔪 **{string.Join(" and ", s.Betrayers.Select(b => b.Name))} all tried to betray the crew.** They fought over the bag in the van and dropped it. Nobody gets anything.";
                default:
                    if (settled == null) return "";
                    if (settled.ShieldAbsorbed) return $"🛡️ They got out, but {s.TargetName}'s Shield soaked up the whole job. Nobody got anything.";
                    if (settled.Payouts.Count == 0) return s.IsVault ? "🚐 They got out, but the jackpot was empty." : $"🚐 They got out, but {s.TargetName} had nothing to take.";
                    var paid = string.Join(", ", settled.Payouts.Where(p => p.Value > 0).Select(p => $"{s.Members.FirstOrDefault(m => m.UserId == p.Key)?.Name} {M(p.Value)}"));
                    if (s.IsVault)
                    {
                        string vaultTook = $"Took **{M(settled.Taken)}** out of the jackpot.";
                        return s.End == HeistEnd.Betrayed
                            ? $"🔪 **{s.Betrayers.Single().Name} betrayed the crew** and drove off with everything. {vaultTook} {paid}."
                            : $"🎉 **Cracked the Vault!** {vaultTook} Shared: {paid}.";
                    }
                    string took = $"Took **{M(settled.Taken + settled.BountyTaken)}** from {s.TargetName}" +
                        (settled.BountyTaken > 0 ? $" (🎯 {M(settled.BountyTaken)} of it the Most Wanted bounty)" : "") +
                        (settled.ToDebt > 0 ? $", {M(settled.ToDebt)} of it on their debt" : "") + ".";
                    return s.End == HeistEnd.Betrayed
                        ? $"🔪 **{s.Betrayers.Single().Name} betrayed the crew** and drove off with everything. {took} {paid}."
                        : $"🎉 **Got away!** {took} Shared: {paid}." +
                          (settled.Protected ? $" {s.TargetName} is watched by the cops for {RaidRules.PropertyProtection.TotalHours:0} hours." : "") +
                          (s.IsRevenge ? "" : $" {s.TargetName} can take revenge on the crew for {RaidRules.RevengeWindow.TotalHours:0} hours.");
            }
        }

        /// <summary>The stake menu's choices, as multiples of the job's usual stake (any amount can be typed with `.raid @person 5000`).</summary>
        public static readonly double[] StakeChoices = { 0.05, 0.1, 0.25, 0.5, 1, 2, 3, 5 };

        public static MessageComponent Buttons(HeistSession s)
        {
            var builder = new ComponentBuilder();
            switch (s.Stage)
            {
                case HeistStage.Planning:
                    if (!s.Solo && s.Members.Count < s.Capacity)
                        builder.WithButton("Join crew", Id("join", s), ButtonStyle.Success);
                    if (!s.IsVault || s.Members.Count >= s.Capacity) //the Vault waits for everyone who wants in, unless it's full
                        builder.WithButton("Break in", Id("go", s), ButtonStyle.Danger);
                    if (!s.IsVault) builder.WithButton("Call off", Id("cancel", s), ButtonStyle.Secondary);
                    if (!s.IsVault)
                    {
                        var stakes = new SelectMenuBuilder().WithCustomId(Id("stake", s)).WithPlaceholder("Your stake… (any amount: more carries more, and a bigger cut)");
                        foreach (double k in StakeChoices)
                        {
                            double amount = s.StakeAt(k);
                            if (amount < RaidRules.MinStake) continue;
                            stakes.AddOption($"{(k == 1 ? "1x (usual)" : k < 1 ? $"{k:P0}" : $"{k:0}x")} · {M(amount)}", k.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                k == 1 ? "The usual stake: a full haul on your own" : k < 1 ? "A smaller stake: a smaller bag" : $"{k:0} times the usual stake: a bigger cut");
                        }
                        builder.WithSelectMenu(stakes, 1);
                    }
                    break;
                case HeistStage.Deciding:
                    builder.WithButton($"Grab {M(s.Bag)} and run", Id("run", s), ButtonStyle.Success);
                    builder.WithButton($"Go deeper ({Pct(s.NextChance)})", Id("deeper", s), ButtonStyle.Danger);
                    break;
                case HeistStage.Getaway:
                    builder.WithButton("🤝 Split", Id("choose", s, "split"), ButtonStyle.Success);
                    builder.WithButton("🔪 Betray", Id("choose", s, "betray"), ButtonStyle.Danger);
                    break;
                default:
                    return null;
            }
            return builder.Build();
        }

        public static string Wait(TimeSpan span) => span.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Ceiling(span.TotalSeconds))}s" : RaidService.Wait(span);
    }
}
