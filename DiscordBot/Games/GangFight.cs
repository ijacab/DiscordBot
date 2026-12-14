using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Games
{
    public enum GangFightStage { Lobby, Fighting, Done }

    /// <summary>How a fight ended: played to the last gang, or never started (too few fighters, or the host left).</summary>
    public enum GangFightEnd { None, Played, Cancelled }

    public sealed class GangFightFighter
    {
        public ulong UserId { get; set; }
        public string Name { get; set; }
        /// <summary>The whole gang's power, with family bonuses (<see cref="RaidRules.TotalPower"/>). Worked out again when the fight starts.</summary>
        public double Power { get; set; }
        public int Cards { get; set; }
        /// <summary>What they put in: the ante, or all their cash when that was less (a short stack).</summary>
        public double Stake { get; set; }
    }

    /// <summary>One round: a gang is taken out, and these are left.</summary>
    public sealed class GangFightRound
    {
        public int Number { get; set; }
        public ulong Eliminated { get; set; }
        public List<ulong> Remaining { get; set; } = new List<ulong>();
    }

    /// <summary>What a played fight paid out and gave.</summary>
    public sealed class GangFightResult
    {
        public ulong WinnerId { get; set; }
        /// <summary>What the winner's ante came back as (the pot less the jackpot's share); everyone else got 0.</summary>
        public double Payout { get; set; }
        /// <summary>The winner's stake that was really at risk (a stake nobody could match came back to them besides).</summary>
        public double WinnerMatched { get; set; }
        /// <summary>Stake a fighter put in beyond what the winner could match, handed back (poker side pot): name and amount.</summary>
        public List<string> Refunded { get; } = new List<string>();
        /// <summary>What went into the jackpot (less than the nominal share when prize money was burned).</summary>
        public double Rake { get; set; }
        public List<string> LevelUps { get; } = new List<string>();
        /// <summary>Who got XP.</summary>
        public List<string> XpFor { get; } = new List<string>();
        /// <summary>Daily roll and jackpot results the fight produced, one line each with the player's name.</summary>
        public List<string> Notes { get; } = new List<string>();
    }

    /// <summary>One `.gangfight`: the lobby, then the rounds, then the result. Pure state; <see cref="Managers.GangFightManager"/> moves the money.</summary>
    public sealed class GangFightSession
    {
        public string Id { get; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public ulong ChannelId { get; set; }
        public ulong HostId { get; set; }
        /// <summary>What every fighter puts in.</summary>
        public double Ante { get; set; }
        public GangFightStage Stage { get; set; }
        public GangFightEnd End { get; set; }
        public List<GangFightFighter> Fighters { get; } = new List<GangFightFighter>();
        public List<GangFightRound> Rounds { get; } = new List<GangFightRound>();
        /// <summary>How many rounds the dashboard has shown so far (they're replayed one at a time).</summary>
        public int RoundsShown { get; set; }
        public GangFightResult Result { get; set; }
        /// <summary>Why a fight that never played was called off (shown on the dashboard).</summary>
        public string CancelReason { get; set; }
        public DateTime Deadline { get; set; }

        public double Pot => Fighters.Sum(f => f.Stake);
        public GangFightFighter Host => Fighters.FirstOrDefault(f => f.UserId == HostId);
        public GangFightFighter Find(ulong userId) => Fighters.FirstOrDefault(f => f.UserId == userId);
        public GangFightFighter Winner => Result == null ? null : Find(Result.WinnerId);

        /// <summary>Out after the rounds shown so far (their place is how many were left when they went).</summary>
        public int? PlaceOf(ulong userId)
        {
            var round = Rounds.Take(RoundsShown).FirstOrDefault(r => r.Eliminated == userId);
            return round == null ? (int?)null : round.Remaining.Count + 1;
        }
    }

    /// <summary>
    /// The rules of a gang fight (`.gangfight`): every fighter's whole gang power sets their odds, and each round one gang is taken out, chosen
    /// with a chance that falls with its power (<see cref="Weight"/>), until one is left. The strongest gang is the favourite but never safe.
    /// </summary>
    public static class GangFight
    {
        public const int MinFighters = 2;
        public const int MaxFighters = 8;
        /// <summary>The share of the pot that goes into the jackpot; the winner gets the rest.</summary>
        public const double RakeShare = 0.10;
        /// <summary>How long a lobby waits before it starts by itself (or closes, with fewer than <see cref="MinFighters"/>).</summary>
        public static readonly TimeSpan LobbyTime = TimeSpan.FromSeconds(120);
        /// <summary>The pause between rounds on the dashboard.</summary>
        public static readonly TimeSpan RoundPause = TimeSpan.FromSeconds(3);
        /// <summary>Card XP for the winner's and the losers' strongest cards (<see cref="GangRules.CrewSize"/> of them each).</summary>
        public const int WinnerXp = CardLevels.RaidWinXp;
        public const int LoserXp = CardLevels.RaidLossXp;
        /// <summary>XP needs a real stake (the fighter's own, so a short stack in a huge fight doesn't qualify) and has a limit, or two accounts could fight for a dollar over and over and level a gang for nothing (training is the way up).</summary>
        public const double XpMinAnte = 1_000;
        /// <summary>A player's fights that earn XP in any hour, one an hour, since two accounts of one person can fight each other for just the jackpot share.</summary>
        public const int XpFightsPerHour = 1;

        /// <summary>How likely a gang is to be taken out next, relative to the others: the odds of a heist room (power to the power of <see cref="RaidRules.OddsExponent"/>), upside down.</summary>
        public static double Weight(double power) => Math.Pow(Math.Max(1, power), -RaidRules.OddsExponent);

        /// <summary>The whole gang's power: every card, with the family bonus.</summary>
        public static double GangPower(IEnumerable<BattlePerson> cards)
        {
            var gang = (cards ?? Enumerable.Empty<BattlePerson>()).ToList();
            return RaidRules.TotalPower(gang, gang);
        }

        /// <summary>The cards that earn the XP: the strongest <see cref="GangRules.CrewSize"/>.</summary>
        public static List<BattlePerson> XpCards(IEnumerable<BattlePerson> cards) => GangRules.Defenders(cards ?? Enumerable.Empty<BattlePerson>());

        /// <summary>The rounds, in order, for these fighters. <paramref name="next"/> gives uniform draws in [0, 1). The last gang left wins.</summary>
        public static List<GangFightRound> Run(IReadOnlyList<GangFightFighter> fighters, Func<double> next)
        {
            var left = fighters.ToList();
            var rounds = new List<GangFightRound>();
            while (left.Count > 1)
            {
                double total = left.Sum(f => Weight(f.Power));
                double pick = next() * total;
                var out_ = left[left.Count - 1];
                double sum = 0;
                foreach (var f in left)
                {
                    sum += Weight(f.Power);
                    if (pick < sum) { out_ = f; break; }
                }
                left.Remove(out_);
                rounds.Add(new GangFightRound { Number = rounds.Count + 1, Eliminated = out_.UserId, Remaining = left.Select(f => f.UserId).ToList() });
            }
            return rounds;
        }

        /// <summary>Each fighter's chance of being the last one left, exactly (a table over who is still in, 8 fighters at most).</summary>
        public static double[] WinChances(IReadOnlyList<double> powers)
        {
            int n = powers.Count;
            if (n == 0) return new double[0];
            if (n > 16) throw new ArgumentException("Too many fighters.");
            var weights = powers.Select(Weight).ToArray();
            var memo = new Dictionary<int, double[]>();
            double[] Solve(int mask)
            {
                if (memo.TryGetValue(mask, out var cached)) return cached;
                var chances = new double[n];
                if ((mask & (mask - 1)) == 0)
                {
                    for (int i = 0; i < n; i++) if ((mask & (1 << i)) != 0) chances[i] = 1;
                }
                else
                {
                    double total = 0;
                    for (int j = 0; j < n; j++) if ((mask & (1 << j)) != 0) total += weights[j];
                    for (int j = 0; j < n; j++)
                    {
                        if ((mask & (1 << j)) == 0) continue;
                        double p = weights[j] / total;
                        var rest = Solve(mask & ~(1 << j));
                        for (int i = 0; i < n; i++) chances[i] += p * rest[i];
                    }
                }
                memo[mask] = chances;
                return chances;
            }
            return Solve((1 << n) - 1);
        }

        /// <summary>The smallest stake that gets someone in: a tenth of the ante (and a dollar), so a lobby can't be filled with dollar alts.</summary>
        public static double MinStake(double ante) => Math.Max(1, Math.Ceiling(ante * MinStakeShare));
        public const double MinStakeShare = 0.10;

        /// <summary>The jackpot's share of one ante (each fighter puts this much of theirs in, so the pot less every share is the winner's).</summary>
        public static double RakeOf(double ante) => Math.Round(ante * RakeShare, 2);

        /// <summary>What the winner is paid: the whole pot less every fighter's jackpot share.</summary>
        public static double PayoutFor(double ante, int fighters) => Math.Round(ante * fighters - RakeOf(ante) * fighters, 2);

        /// <summary>How a fight's stakes are shared once <paramref name="winner"/> has won.</summary>
        public sealed class StakeSplit
        {
            /// <summary>What each fighter really had at risk: their stake, but no more than the winner's (and the winner's, no more than the biggest stake against them).</summary>
            public double[] Matched { get; set; }
            /// <summary>Each fighter's share of the jackpot cut, out of what they had at risk.</summary>
            public double[] Rakes { get; set; }
            /// <summary>What each fighter gets straight back, never at risk: the part of their stake nobody could match (a winner whose stake was the biggest gets the uncontested part back too).</summary>
            public double[] Refunds { get; set; }
            /// <summary>What the winner is paid for the money at risk: all of it less the jackpot cut (their own matched stake included). Their refund comes on top.</summary>
            public double Payout { get; set; }
        }

        /// <summary>
        /// Like a poker side pot: the winner can win from each gang at most what the winner put in themselves, so a short stack who won
        /// takes from everyone up to their own stake, and the bigger stakes' excess comes back. A winner who staked more than anyone else could
        /// match gets that uncontested part back with no cut too. With equal stakes it is the plain pot less the cut.
        /// </summary>
        public static StakeSplit Split(IReadOnlyList<double> stakes, int winner)
        {
            int n = stakes.Count;
            var split = new StakeSplit { Matched = new double[n], Rakes = new double[n], Refunds = new double[n] };
            double cap = stakes[winner];
            double biggestAgainst = 0;
            for (int i = 0; i < n; i++)
                if (i != winner) biggestAgainst = Math.Max(biggestAgainst, stakes[i]);
            for (int i = 0; i < n; i++)
            {
                split.Matched[i] = i == winner ? Math.Min(cap, biggestAgainst) : Math.Min(stakes[i], cap);
                split.Rakes[i] = RakeOf(split.Matched[i]);
                split.Refunds[i] = Math.Round(stakes[i] - split.Matched[i], 2);
            }
            split.Payout = Math.Round(split.Matched.Sum() - split.Rakes.Sum(), 2);
            return split;
        }

        /// <summary>Adds XP to the cards (their raid win/loss record is left alone). Returns the level-ups for the result.</summary>
        public static void AwardXp(IEnumerable<BattlePerson> cards, int xp, List<string> levelUps)
        {
            foreach (var card in cards)
            {
                int before = card.Level;
                CardLevels.AddXp(card, xp);
                if (card.Level > before) levelUps.Add($"⭐ {card.Name} {before} → {card.Level}");
            }
        }
    }
}
