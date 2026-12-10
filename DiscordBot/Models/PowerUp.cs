using System;
using System.Collections.Generic;
using System.Linq;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Models
{
    public enum PowerUpKind
    {
        /// <summary>A buff that runs for a set time once used.</summary>
        Timed,
        /// <summary>A buff that is spent a use at a time (and still lapses after a day).</summary>
        Charges,
        /// <summary>Fires the moment it is used.</summary>
        Instant
    }

    public static class PowerUpIds
    {
        public const string HotStreak = "hotstreak";
        public const string GoldenTicket = "goldenticket";
        public const string SafetyNet = "safetynet";
        public const string Shield = "shield";
        public const string BlueShell = "blueshell";
        public const string Pickpocket = "pickpocket";
        public const string Stimulus = "stimulus";
        public const string JackpotDip = "jackpotdip";
        public const string PotShare = "potshare";
        public const string RedShell = "redshell";

        //catch-up: they pull the top of the leaderboard back, and nothing blocks them
        public const string TaxTheRich = "taxtherich";

        public const string Mirror = "mirror";
        public const string TimeMachine = "timemachine";
        public const string Scratchie = "scratchie";
        public const string MusicalChairs = "musicalchairs";

        //debuffs put on a victim; they can't be drawn
    }

    /// <summary>
    /// How the raffle treats a power-up. Players near the top only draw boosts; players further down draw attacks and
    /// catch-up items more often, and catch-up items get much more common when 1st place runs away with it.
    /// </summary>
    public enum PowerUpCategory
    {
        /// <summary>Helps only the player using it.</summary>
        Boost,
        /// <summary>Takes from someone else. Shields and Mirrors work against these.</summary>
        Attack,
        /// <summary>Pulls the leaders back. Nothing blocks them, and the top of the leaderboard can't use them.</summary>
        CatchUp,
        /// <summary>A penalty on a victim. Never drawn.</summary>
        Debuff
    }

    public class PowerUpDefinition
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        /// <summary>Relative chance to be drawn: common 10, uncommon 6, rare 3.</summary>
        public int Weight { get; set; }
        public PowerUpKind Kind { get; set; }
        public PowerUpCategory Category { get; set; } = PowerUpCategory.Boost;
        /// <summary>How long a timed buff runs. For a charge buff, how long its charges last.</summary>
        public TimeSpan Duration { get; set; }
        public int Charges { get; set; }
    }

    /// <summary>A power-up won in a raffle and not used yet.</summary>
    public class HeldPowerUp
    {
        public string Id { get; set; }
        public long ExpiresAtTicks { get; set; }
    }

    /// <summary>A power-up that has been used and is now running.</summary>
    public class ActivePowerUp
    {
        public string Id { get; set; }
        public long ExpiresAtTicks { get; set; }
        /// <summary>Uses left, or <see cref="Unlimited"/> for a timed buff.</summary>
        public int ChargesLeft { get; set; }
        public const int Unlimited = -1;
    }

    public static class PowerUpCatalog
    {
        public const int Common = 10, Uncommon = 6, Rare = 3;

        public static readonly TimeSpan HoldTime = TimeSpan.FromHours(24);
        public const int MaxHeld = 10;

        public const double MusicalChairsMinCap = 10_000;
        public const double HotStreakBonus = 0.5;
        /// <summary>Winning bets a Hot Streak boosts.</summary>
        public const int HotStreakWins = 5;
        /// <summary>A Golden Ticket win pays this many times the normal win.</summary>
        public const double GoldenTicketMultiplier = 3;
        public const double SafetyNetRefund = 0.75;
        public const int SafetyNetCharges = 1;
        /// <summary>A Shield soaks up this many attacks, then it's gone.</summary>
        public const int ShieldCharges = 2;
        /// <summary>An unused Shield runs out after this long. Raffles are rare, so it is long on purpose.</summary>
        public static readonly TimeSpan ShieldDuration = TimeSpan.FromHours(48);
        public const double BlueShellPercent = 0.20;
        public const double PickpocketPercent = 0.06;
        public const int PickpocketVictims = 3;
        public const double StimulusPercent = 0.10;
        public const double StimulusMin = 5_000;
        public const double JackpotDipPercent = 0.30;
        public const double PotSharePercent = 0.40;
        public const double RedShellPercent = 0.10;

        public const double TaxTheRichPercent = 0.10;
        public const int TaxTheRichPayers = 3;

        public static readonly TimeSpan TimeMachineWindow = TimeSpan.FromHours(1);

        /// <summary>Scratchie prizes: (chance, flat amount, share of your net worth). The last row is the whole jackpot.</summary>
        public static readonly IReadOnlyList<(double Chance, double Flat, double WorthShare)> ScratchiePrizes = new List<(double, double, double)>
        {
            (0.60, 5_000, 0),
            (0.30, 5_000, 0.05),
            (0.09, 5_000, 0.20),
            (0.01, 0, 0), //the jackpot
        };

        /// <summary>
        /// How many of the leaderboard count as "the top": 3, but never more than half the board, so on a small server
        /// someone can still draw catch-up items.
        /// </summary>
        public static int TopTier(int rankedCount) => Math.Min(3, Math.Max(1, rankedCount / 2));

        /// <summary>1st place counts as running away when they're worth more than this many times the median active player.</summary>
        public const double RunawayMultiple = 3;

        public static readonly IReadOnlyList<PowerUpDefinition> All = new List<PowerUpDefinition>
        {
            //boosts
            new PowerUpDefinition { Id = PowerUpIds.HotStreak, Name = "Hot Streak", Weight = Common, Kind = PowerUpKind.Charges, Charges = HotStreakWins, Duration = HoldTime,
                Description = "Your next 5 winning bets pay 50% extra." },
            new PowerUpDefinition { Id = PowerUpIds.GoldenTicket, Name = "Golden Ticket", Weight = Rare, Kind = PowerUpKind.Charges, Charges = 1, Duration = HoldTime,
                Description = "Your next winning bet pays triple." },
            new PowerUpDefinition { Id = PowerUpIds.SafetyNet, Name = "Safety Net", Weight = Common, Kind = PowerUpKind.Charges, Charges = SafetyNetCharges, Duration = HoldTime,
                Description = "Your next losing bet refunds 75% of what you lost." },
            new PowerUpDefinition { Id = PowerUpIds.Shield, Name = "Shield", Weight = Uncommon, Kind = PowerUpKind.Charges, Charges = ShieldCharges, Duration = ShieldDuration,
                Description = "Absorbs the next 2 attacks on you (daily roll steal, shells, pickpockets, Musical Chairs, a heist that gets away) for up to 48 hours. An absorbed attack is used up and takes nothing. Catch-up items still get through." },
            new PowerUpDefinition { Id = PowerUpIds.Stimulus, Name = "Stimulus", Weight = Common, Kind = PowerUpKind.Instant,
                Description = "Get 10% of your net worth, at least $5,000." },
            new PowerUpDefinition { Id = PowerUpIds.JackpotDip, Name = "Jackpot Dip", Weight = Rare, Kind = PowerUpKind.Instant,
                Description = "Claim 30% of the jackpot pool." },
            new PowerUpDefinition { Id = PowerUpIds.Mirror, Name = "Mirror", Weight = Uncommon, Kind = PowerUpKind.Charges, Charges = 1, Duration = HoldTime,
                Description = "The next attack on you bounces back: the attacker pays you what they tried to take (Musical Chairs just misses)." },
            new PowerUpDefinition { Id = PowerUpIds.TimeMachine, Name = "Time Machine", Weight = Uncommon, Kind = PowerUpKind.Instant,
                Description = "Undo your last losing bet: get back what you lost, if it was in the last hour." },
            new PowerUpDefinition { Id = PowerUpIds.Scratchie, Name = "Scratchie", Weight = Common, Kind = PowerUpKind.Instant,
                Description = "Scratch it: 60% $5,000, 30% 5% of your net worth, 9% 20% of your net worth, 1% the WHOLE jackpot." },

            //attacks
            new PowerUpDefinition { Id = PowerUpIds.BlueShell, Name = "Blue Shell", Weight = Rare, Kind = PowerUpKind.Instant, Category = PowerUpCategory.Attack,
                Description = "Steal 20% of 1st place's net worth (cash, stocks and property). Any part they can't pay from cash goes on their debt." },
            new PowerUpDefinition { Id = PowerUpIds.Pickpocket, Name = "Pickpocket", Weight = Uncommon, Kind = PowerUpKind.Instant, Category = PowerUpCategory.Attack,
                Description = "Take 6% of the net worth of up to 3 random other active players. Any part they can't pay from cash goes on their debt." },
            new PowerUpDefinition { Id = PowerUpIds.RedShell, Name = "Red Shell", Weight = Uncommon, Kind = PowerUpKind.Instant, Category = PowerUpCategory.Attack,
                Description = "Steal 10% of the net worth of the player directly above you. Any part they can't pay from cash goes on their debt." },
            new PowerUpDefinition { Id = PowerUpIds.MusicalChairs, Name = "Musical Chairs", Weight = Rare, Kind = PowerUpKind.Instant, Category = PowerUpCategory.Attack,
                Description = "Swap cash with a random active player who has more cash than you." },

            //catch-up
            new PowerUpDefinition { Id = PowerUpIds.TaxTheRich, Name = "Tax the Rich", Weight = Uncommon, Kind = PowerUpKind.Instant, Category = PowerUpCategory.CatchUp,
                Description = "The top 3 each pay 10% of their net worth, shared evenly between every other active player, you included. Can't be dodged; what they can't pay in cash goes on their debt." },
            new PowerUpDefinition { Id = PowerUpIds.PotShare, Name = "Pot Share", Weight = Rare, Kind = PowerUpKind.Instant, Category = PowerUpCategory.CatchUp,
                Description = $"Take {PotSharePercent:0%} of the jackpot and split it evenly between the poorest half of active players, you included. Not for the top of the leaderboard." },
        };

        public static string RarityOf(PowerUpDefinition power) =>
            power.Weight >= Common ? "common" : power.Weight >= Uncommon ? "uncommon" : "rare";

        /// <summary>
        /// The draw weight of a power-up for one raffle winner. With no context it is the plain weight. Players in the
        /// top tier only draw boosts. Lower down, attacks and catch-up items get more likely the lower you are, and
        /// catch-up items get much more likely while 1st place is running away.
        /// </summary>
        public static double WeightFor(PowerUpDefinition power, PickContext context)
        {
            if (power.Category == PowerUpCategory.Debuff) return 0;
            if (context == null) return power.Weight;
            if (context.IsTopTier) return power.Category == PowerUpCategory.Boost ? power.Weight : 0;

            double p = Math.Clamp(context.Percentile, 0, 1);
            switch (power.Category)
            {
                case PowerUpCategory.Attack: return power.Weight * (1 + p) * (context.Runaway ? 1.5 : 1);
                case PowerUpCategory.CatchUp: return power.Weight * (1 + 2 * p) * (context.Runaway ? 3 : 1);
                default: return power.Weight;
            }
        }

        public static PowerUpDefinition Find(string id) =>
            All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

        /// <summary>Picks a power-up in proportion to its plain weight. <paramref name="roll"/> is in [0, 1).</summary>
        public static PowerUpDefinition Pick(double roll) => Pick(roll, null);

        /// <summary>Picks a power-up in proportion to its weight for this winner (see <see cref="WeightFor"/>).</summary>
        public static PowerUpDefinition Pick(double roll, PickContext context)
        {
            var weighted = All.Select(p => (Power: p, Weight: WeightFor(p, context))).Where(w => w.Weight > 0).ToList();
            double total = weighted.Sum(w => w.Weight);
            double target = Math.Max(0, Math.Min(0.999999999, roll)) * total;
            double running = 0;
            foreach (var (power, weight) in weighted)
            {
                running += weight;
                if (target < running) return power;
            }
            return weighted[weighted.Count - 1].Power;
        }
    }

    /// <summary>Where a raffle winner stands, for <see cref="PowerUpCatalog.WeightFor"/>.</summary>
    public class PickContext
    {
        /// <summary>In the top of the leaderboard (<see cref="PowerUpCatalog.TopTier"/>): boosts only.</summary>
        public bool IsTopTier { get; set; }
        /// <summary>0 for 1st place up to 1 for last place.</summary>
        public double Percentile { get; set; }
        /// <summary>1st place is worth more than <see cref="PowerUpCatalog.RunawayMultiple"/> times the median active player.</summary>
        public bool Runaway { get; set; }
    }

    /// <summary>Reading and changing the power-ups on an account. Expired entries are dropped whenever they are read.</summary>
    public static class PowerUps
    {
        public static void Prune(this CoinAccount account, DateTime now)
        {
            long ticks = now.Ticks;
            //power-ups that were removed from the game (old saves) go too
            account.HeldPowerUps.RemoveAll(h => h.ExpiresAtTicks <= ticks || PowerUpCatalog.Find(h.Id) == null);
            account.ActivePowerUps.RemoveAll(a => a.ExpiresAtTicks <= ticks || a.ChargesLeft == 0 || PowerUpCatalog.Find(a.Id) == null);
        }

        /// <summary>Adds a won power-up to the account's holdings. When full, the oldest is dropped.</summary>
        public static void Grant(this CoinAccount account, string id, DateTime now)
        {
            account.Prune(now);
            while (account.HeldPowerUps.Count >= PowerUpCatalog.MaxHeld)
                account.HeldPowerUps.RemoveAt(0);
            account.HeldPowerUps.Add(new HeldPowerUp { Id = id, ExpiresAtTicks = (now + PowerUpCatalog.HoldTime).Ticks });
        }

        public static bool IsActive(this CoinAccount account, string id, DateTime now)
        {
            account.Prune(now);
            return account.ActivePowerUps.Any(a => a.Id == id);
        }

        /// <summary>True while a Shield with charges left is running.</summary>
        public static bool IsShielded(this CoinAccount account, DateTime now) => account.IsActive(PowerUpIds.Shield, now);

        /// <summary>A Shield soaks up one attack: true (and a charge spent) when the account had one running, so the attack takes nothing.</summary>
        public static bool AbsorbAttack(this CoinAccount account, DateTime now) => account.TryConsumeCharge(PowerUpIds.Shield, now);

        /// <summary>
        /// The 1-based number of a kept power-up for a Use button made when it was at <paramref name="number"/>: that number if it
        /// still holds <paramref name="id"/>, otherwise the first kept one with that id (the list moved), or 0 if there's none.
        /// </summary>
        public static int FindHeld(this CoinAccount account, int number, string id)
        {
            if (number >= 1 && number <= account.HeldPowerUps.Count && account.HeldPowerUps[number - 1].Id == id)
                return number;
            return account.HeldPowerUps.FindIndex(h => h.Id == id) + 1;
        }

        /// <summary>Spends one use of a charge power-up. False when it isn't running.</summary>
        public static bool TryConsumeCharge(this CoinAccount account, string id, DateTime now)
        {
            account.Prune(now);
            var active = account.ActivePowerUps.FirstOrDefault(a => a.Id == id);
            if (active == null) return false;
            if (active.ChargesLeft > 0)
            {
                active.ChargesLeft--;
                if (active.ChargesLeft == 0) account.ActivePowerUps.Remove(active);
            }
            return true;
        }

        /// <summary>Starts a timed or charge power-up. Using another of the same kind extends the time or adds the charges.</summary>
        public static void Start(this CoinAccount account, PowerUpDefinition power, DateTime now)
        {
            account.Prune(now);
            var existing = account.ActivePowerUps.FirstOrDefault(a => a.Id == power.Id);
            if (power.Kind == PowerUpKind.Timed)
            {
                if (existing != null)
                    existing.ExpiresAtTicks += power.Duration.Ticks;
                else
                    account.ActivePowerUps.Add(new ActivePowerUp { Id = power.Id, ExpiresAtTicks = (now + power.Duration).Ticks, ChargesLeft = ActivePowerUp.Unlimited });
            }
            else
            {
                if (existing != null)
                {
                    existing.ChargesLeft = Math.Max(0, existing.ChargesLeft) + power.Charges; //an old Shield saved as unlimited (-1) counts as none
                    existing.ExpiresAtTicks = (now + power.Duration).Ticks;
                }
                else
                    account.ActivePowerUps.Add(new ActivePowerUp { Id = power.Id, ExpiresAtTicks = (now + power.Duration).Ticks, ChargesLeft = power.Charges });
            }
        }

        /// <summary>
        /// Extra (or refunded) money from the player's power-ups on a resolved bet. <paramref name="baseWinnings"/> is everything
        /// returned to them, including their stake, so a win has baseWinnings above the bet. Spends charges as needed.
        /// </summary>
        public static double BetBonus(this CoinAccount account, double baseWinnings, double betAmount, DateTime now)
        {
            double netGain = baseWinnings - betAmount;
            double bonus = 0;
            if (netGain > 0)
            {
                if (account.TryConsumeCharge(PowerUpIds.HotStreak, now))
                    bonus += netGain * PowerUpCatalog.HotStreakBonus;
                if (account.TryConsumeCharge(PowerUpIds.GoldenTicket, now))
                    bonus += netGain * (PowerUpCatalog.GoldenTicketMultiplier - 1);
            }
            else if (netGain < 0 && account.TryConsumeCharge(PowerUpIds.SafetyNet, now))
            {
                bonus += -netGain * PowerUpCatalog.SafetyNetRefund;
                //it covers one loss: older saves from when it covered 5 lose any charges left
                account.ActivePowerUps.RemoveAll(a => a.Id == PowerUpIds.SafetyNet);
            }
            return bonus;
        }
    }
}
