using System;
using System.Collections.Generic;
using System.Linq;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Models
{
    /// <summary>Saved as numbers: add new kinds at the end.</summary>
    public enum ChallengeKind
    {
        WinBets,
        PlayGames,
        BetTotal,
        ClaimCard,
        TrainCard,
        PullHeist,
        JoinJob,
        BuyStock,
        ShortStock,
        BuyProperty,
        UsePowerUp,
    }

    /// <summary>One of a player's three challenges: what to do, how far they are, and whether it's been paid.</summary>
    public sealed class Challenge
    {
        public ChallengeKind Kind { get; set; }
        public double Target { get; set; }
        public double Progress { get; set; }
        /// <summary>The games played so far, for "play different games".</summary>
        public List<string> Seen { get; set; } = new List<string>();
        public bool Done => Progress >= Target;
        /// <summary>The money put into it so far (bets, buys, stakes, training, loot): the reward is at most this (<see cref="Challenges.RewardFor"/>).</summary>
        public double Size { get; set; }
        /// <summary>Done by something that costs nothing but is scarce (a card drop, a power-up), so it pays the full reward whatever its size.</summary>
        public bool FullReward { get; set; }
        /// <summary>What it paid.</summary>
        public double PaidAmount { get; set; }
        /// <summary>The reward has been paid (by <see cref="Challenges.PayDone"/>).</summary>
        public bool Paid { get; set; }
    }

    /// <summary>
    /// Daily challenges, on each player's own clock (players are in different time zones, so nothing resets at one shared hour): three
    /// challenges are dealt when they first use money, and a new three once <see cref="SetLength"/> has passed since the last were dealt
    /// (20 hours, not 24, so someone who plays a bit earlier one day still gets a set: a set is only dealt when they next play, so a full day would
    /// drift later and later). Hooks call <see cref="Note"/> where things happen, with the money involved; the minute loop pays what's done
    /// (<see cref="PayDone"/>): each one <see cref="RewardShare"/> of the player's worth, but never more than the money they put into it (so a
    /// one-share buy can't pay a rich player 2% of everything), and at least <see cref="MinReward"/>. Finishing all three adds a bonus of
    /// <see cref="StreakBonusPerSet"/> of worth per set in the streak (sets finished within <see cref="StreakWindow"/> of the last), up to
    /// <see cref="MaxStreak"/>, and at most what the set's three paid. A set isn't replaced while one of its challenges is done but not paid yet.
    /// </summary>
    public static class Challenges
    {
        public const int PerSet = 3;
        public static readonly TimeSpan SetLength = TimeSpan.FromHours(20);
        public static readonly TimeSpan StreakWindow = TimeSpan.FromHours(48);
        public const double RewardShare = 0.02;
        public const double MinReward = 2_000;
        public const double StreakBonusPerSet = 0.01;
        public const int MaxStreak = 5;
        private static readonly object Sync = new object();
        /// <summary>The kinds dealt. Power-ups are rare and mostly go off by themselves, so "use a power-up" isn't one any more (the kind stays because it is saved).</summary>
        public static readonly IReadOnlyList<ChallengeKind> Dealt = Enum.GetValues(typeof(ChallengeKind)).Cast<ChallengeKind>().Where(k => k != ChallengeKind.UsePowerUp).ToList();

        public static double Reward(double worth) => Math.Floor(Math.Max(MinReward, Math.Max(0, worth) * RewardShare));

        /// <summary>What a finished challenge pays: <see cref="Reward"/>, held to the money put into it unless it's a <see cref="Challenge.FullReward"/> one.</summary>
        public static double RewardFor(Challenge c, double worth)
        {
            double full = Reward(worth);
            return c.FullReward ? full : Math.Floor(Math.Max(MinReward, Math.Min(full, c.Size)));
        }

        public static double StreakBonus(double worth, int streak) =>
            Math.Floor(Math.Max(MinReward, Math.Max(0, worth) * StreakBonusPerSet * Math.Clamp(streak, 1, MaxStreak)));

        /// <summary>The text of a challenge, with its progress.</summary>
        public static string Describe(Challenge c)
        {
            string what = c.Kind switch
            {
                ChallengeKind.WinBets => $"Win {c.Target:0} bets",
                ChallengeKind.PlayGames => $"Play {c.Target:0} different games",
                ChallengeKind.BetTotal => $"Bet {Money.Format(c.Target)} in total",
                ChallengeKind.ClaimCard => "Claim a card drop",
                ChallengeKind.TrainCard => "Train a card",
                ChallengeKind.PullHeist => "Get away from a heist with money",
                ChallengeKind.JoinJob => "Break into somewhere (a heist or the Vault)",
                ChallengeKind.BuyStock => "Buy a stock",
                ChallengeKind.ShortStock => "Short a stock",
                ChallengeKind.BuyProperty => "Buy a property",
                ChallengeKind.UsePowerUp => "Use a power-up",
                _ => c.Kind.ToString(),
            };
            string progress = c.Kind == ChallengeKind.BetTotal
                ? $"{Money.Format(Math.Min(c.Progress, c.Target))}/{Money.Format(c.Target)}"
                : $"{Math.Min(c.Progress, c.Target):0}/{c.Target:0}";
            return $"{(c.Done ? "✅" : "⬜")} {what} ({progress})";
        }

        /// <summary>
        /// Whether the player is due a new set (none yet, or the last was dealt <see cref="SetLength"/> ago), and none of the old set is waiting
        /// to be paid (the minute loop pays it first, so a finished challenge is never thrown away).
        /// </summary>
        public static bool Due(CoinAccount account, DateTime now) =>
            account.Challenges.Count == 0 || (now.Ticks - account.ChallengeSetUtcTicks >= SetLength.Ticks && !account.Challenges.Any(c => c.Done && !c.Paid));

        /// <summary>Deals a new set of three different challenges. The betting total is scaled to their cash.</summary>
        public static void Deal(CoinAccount account, DateTime now, Random random)
        {
            account.Challenges = Dealt.OrderBy(_ => random.Next()).Take(PerSet).Select(k => New(k, account)).ToList();
            account.ChallengeSetUtcTicks = now.Ticks;
        }

        private static Challenge New(ChallengeKind kind, CoinAccount account) => new Challenge
        {
            Kind = kind,
            Target = kind switch
            {
                ChallengeKind.WinBets => 3,
                ChallengeKind.PlayGames => 3,
                ChallengeKind.BetTotal => Math.Max(5_000, Math.Round(Math.Max(0, account.NetWorth) / 1_000) * 1_000),
                _ => 1,
            },
        };

        /// <summary>Swaps an unfinished challenge of a kind that isn't dealt any more for another one, so a set dealt before the change can still be finished.</summary>
        private static bool SwapRetired(CoinAccount account, Random random)
        {
            bool swapped = false;
            for (int i = 0; i < account.Challenges.Count; i++)
            {
                if (account.Challenges[i].Done || Dealt.Contains(account.Challenges[i].Kind)) continue;
                var kind = Dealt.Where(k => account.Challenges.All(c => c.Kind != k)).OrderBy(_ => random.Next()).First();
                account.Challenges[i] = New(kind, account);
                swapped = true;
            }
            return swapped;
        }

        /// <summary>Deals a new set if one is due, or swaps out a retired challenge. True when anything changed.</summary>
        public static bool EnsureDealt(CoinAccount account, DateTime now, Random random = null)
        {
            lock (Sync)
            {
                if (!Due(account, now)) return SwapRetired(account, random ?? Random.Shared);
                Deal(account, now, random ?? Random.Shared);
                return true;
            }
        }

        /// <summary>
        /// Something happened that a challenge may count: deals a new set first if one is due, then adds <paramref name="amount"/> to a matching
        /// challenge (for PlayGames, <paramref name="tag"/> is the game and only a new one counts). <paramref name="size"/> is the money put in
        /// (the bet, the buy, the stake, the loot), which caps the reward; null for a free but scarce thing that pays in full. Cheap and safe to call anywhere.
        /// </summary>
        public static void Note(CoinAccount account, ChallengeKind kind, DateTime now, double amount = 1, string tag = null, Random random = null, double? size = null)
        {
            if (account == null) return;
            lock (Sync)
            {
                if (Due(account, now)) Deal(account, now, random ?? Random.Shared);
                else SwapRetired(account, random ?? Random.Shared);
                foreach (var c in account.Challenges.Where(c => c.Kind == kind && !c.Done))
                {
                    if (size.HasValue) c.Size += Math.Max(0, size.Value); //every bet counts towards the reward, not only a game's first
                    else c.FullReward = true;
                    if (kind == ChallengeKind.PlayGames)
                    {
                        if (string.IsNullOrEmpty(tag) || c.Seen.Contains(tag)) continue;
                        c.Seen.Add(tag);
                        c.Progress++;
                    }
                    else c.Progress += amount;
                }
            }
        }

        /// <summary>
        /// Pays every finished challenge not paid yet (new money, debt first), and the streak bonus when a whole set is done. Returns one line
        /// per payout to announce. <paramref name="worth"/> is the player's total worth.
        /// </summary>
        public static List<string> PayDone(CoinAccounts data, CoinAccount account, double worth, DateTime now)
        {
            var lines = new List<string>();
            lock (Sync)
            {
                foreach (var c in account.Challenges.Where(c => c.Done && !c.Paid))
                {
                    double reward = RewardFor(c, worth);
                    Money.Credit(data, account, reward);
                    c.Paid = true;
                    c.PaidAmount = reward;
                    lines.Add($"🏁 **{account.Name}** finished a challenge: {Describe(c).Substring(2)} · +{Money.Format(reward)}");
                }
                if (lines.Count > 0 && account.Challenges.Count == PerSet && account.Challenges.All(c => c.Paid) && account.ChallengeSetPaidUtcTicks < account.ChallengeSetUtcTicks)
                {
                    bool kept = account.LastChallengeSetDoneUtcTicks > 0 && now.Ticks - account.LastChallengeSetDoneUtcTicks <= StreakWindow.Ticks;
                    account.ChallengeStreak = kept ? Math.Min(MaxStreak, account.ChallengeStreak + 1) : 1;
                    account.LastChallengeSetDoneUtcTicks = now.Ticks;
                    account.ChallengeSetPaidUtcTicks = now.Ticks;
                    double bonus = Math.Min(StreakBonus(worth, account.ChallengeStreak), Math.Max(MinReward, account.Challenges.Sum(c => c.PaidAmount)));
                    Money.Credit(data, account, bonus);
                    lines.Add($"🔥 **{account.Name}** finished all three! Streak {account.ChallengeStreak}: +{Money.Format(bonus)} bonus.");
                }
            }
            return lines;
        }
    }
}
