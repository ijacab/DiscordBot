using DiscordBot.Exceptions;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Games
{
    /// <summary>A car on the street. <see cref="Multiple"/> is what stealing it does to your haul; <see cref="Heat"/> is the wanted stars it adds.</summary>
    public sealed record GtaCar(int Id, string Emoji, string Name, double Multiple, int Heat, int Weight);

    /// <summary>A way of shaking the cops when they are on you. It pays <see cref="Multiple"/> times the haul if it works.</summary>
    public sealed record GtaChaseMove(int Id, string Emoji, string Name, string Verb, double Multiple);

    public enum GtaStepKind { Steal, Chase, Race, Respray, Surrender }

    /// <summary>What one move did. The haul and stars before and after let the view tell the story without knowing the rules.</summary>
    public sealed record GtaStep(GtaStepKind Kind, bool Survived, double HaulBefore, double HaulAfter, int StarsBefore, int StarsAfter,
        GtaCar Car = null, GtaChaseMove Move = null, double Chance = 1);

    /// <summary>
    /// Grand Theft Auto (`.gta`): a getaway ladder. Put a stake up and steal cars off the street; every car you get away with multiplies
    /// your haul, every one that gets you caught takes it all. The cops get angrier with every theft (wanted stars), and with three
    /// stars they are on you until you shake them or give up some of the haul. Sell the haul at the chop shop when you've had enough.
    /// <para>
    /// Every gamble in here is priced the same way: the chance of getting away is <see cref="Payback"/> / the multiple it pays, so any
    /// one of them is worth 97% of the haul on average, whatever you choose and in whatever order. The fees (respray, surrender) and the
    /// cap only ever take more, so no plan beats <see cref="Payback"/>.
    /// </para>
    /// </summary>
    public static class GtaGame
    {
        /// <summary>What every gamble returns on average (the house keeps the rest).</summary>
        public const double Payback = 0.97;
        /// <summary>The haul stops here (times the stake); reaching it sells the lot on the spot.</summary>
        public const double MaxMultiple = 100;
        /// <summary>Stars at which the cops are on you: no stealing, racing or selling until they are shaken.</summary>
        public const int WantedAt = 3;
        public const int MaxStars = 5;
        /// <summary>Giving yourself up to the cops costs this share of the haul and clears every star.</summary>
        public const double SurrenderFee = 0.12;
        /// <summary>A respray at the Pay 'n' Spray costs this share of the haul and takes a star off.</summary>
        public const double RespraySplash = 0.05;
        /// <summary>The street race pays this multiple.</summary>
        public const double RaceMultiple = 2;
        /// <summary>How many cars are parked on the street at a time.</summary>
        public const int StreetSize = 5;
        /// <summary>A job left alone this long is sold off for the player (their stake is held until then).</summary>
        public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(3);

        public static readonly IReadOnlyList<GtaCar> Cars = new List<GtaCar>
        {
            new GtaCar(0, "🛵", "Scooter", 1.3, 0, 5),
            new GtaCar(1, "🚗", "Sedan", 1.8, 1, 5),
            new GtaCar(2, "🚙", "SUV", 2.5, 1, 4),
            new GtaCar(3, "🏎️", "Sports car", 4, 2, 3),
            new GtaCar(4, "🚚", "Armored truck", 8, 2, 2),
            new GtaCar(5, "🚓", "Cop car", 12, 3, 2),
            new GtaCar(6, "🚁", "Helicopter", 25, 3, 1),
            new GtaCar(7, "🪖", "Army tank", 60, 4, 1),
        };

        public static readonly IReadOnlyList<GtaChaseMove> ChaseMoves = new List<GtaChaseMove>
        {
            new GtaChaseMove(0, "🛣️", "Back alleys", "slip down the back alleys", 1),
            new GtaChaseMove(1, "🚧", "Roadblock", "ram the roadblock", 1.5),
            new GtaChaseMove(2, "🌉", "Bridge jump", "launch off the bridge", 3),
        };

        public static GtaCar CarById(int id) => Cars.FirstOrDefault(c => c.Id == id);
        public static GtaChaseMove MoveById(int id) => ChaseMoves.FirstOrDefault(m => m.Id == id);

        /// <summary>The chance a gamble that pays <paramref name="multiple"/> comes off.</summary>
        public static double ChanceOf(double multiple) => multiple <= Payback ? 1 : Payback / multiple;

        /// <summary>Money kept to whole cents, rounded down (the epsilon keeps 12.34 x 1.0 from losing a cent to floating point).</summary>
        public static double Cents(double amount) => Math.Floor(amount * 100 + 1e-7) / 100;

        /// <summary>The cars parked on the street right now: <see cref="StreetSize"/> different ones, picked by weight, cheapest first.</summary>
        public static List<GtaCar> Street(Random random)
        {
            var pool = Cars.ToList();
            var picked = new List<GtaCar>();
            while (picked.Count < StreetSize && pool.Count > 0)
            {
                int roll = random.Next(pool.Sum(c => c.Weight));
                var car = pool.First(c => (roll -= c.Weight) < 0);
                pool.Remove(car);
                picked.Add(car);
            }
            return picked.OrderBy(c => c.Multiple).ToList();
        }
    }

    /// <summary>One player's job: the stake, the haul so far and the heat. Pure state; money is handled by <c>GtaManager</c>.</summary>
    public sealed class GtaRun
    {
        public GtaRun(double bet)
        {
            if (!double.IsFinite(bet) || bet <= 0) throw new ArgumentOutOfRangeException(nameof(bet));
            Bet = bet;
            Haul = bet;
        }

        public double Bet { get; }
        /// <summary>What the chop shop would pay now. Starts at the stake (before the first car, there's nothing to sell).</summary>
        public double Haul { get; private set; }
        public int Stars { get; private set; }
        /// <summary>Cars got away with so far.</summary>
        public int Steals { get; private set; }
        /// <summary>The last car stolen (for the picture), or null.</summary>
        public GtaCar LastCar { get; private set; }
        /// <summary>Caught: the haul is gone.</summary>
        public bool Busted { get; private set; }

        public bool HasCar => Steals > 0;
        public bool Hunted => Stars >= GtaGame.WantedAt;
        public double Cap => GtaGame.Cents(Bet * GtaGame.MaxMultiple);
        public bool AtCap => Haul >= Cap;
        public double Multiple => Haul / Bet;

        /// <summary>Steals <paramref name="car"/>. <paramref name="roll"/> is a uniform number in [0, 1).</summary>
        public GtaStep Steal(GtaCar car, double roll)
        {
            RequireLive();
            if (Hunted) throw new BadInputException("The cops are on you: no stealing until you shake them or give yourself up.");
            return Gamble(GtaStepKind.Steal, car.Multiple, roll, Math.Min(GtaGame.MaxStars, Stars + car.Heat), car, null);
        }

        /// <summary>Tries to shake the cops with <paramref name="move"/>; it works and clears every star, or you're caught.</summary>
        public GtaStep Chase(GtaChaseMove move, double roll)
        {
            RequireLive();
            if (!Hunted) throw new BadInputException("The cops aren't after you.");
            return Gamble(GtaStepKind.Chase, move.Multiple, roll, 0, null, move);
        }

        /// <summary>A street race for double the haul or nothing.</summary>
        public GtaStep Race(double roll)
        {
            RequireLive();
            RequireCarAndFreedom("race");
            return Gamble(GtaStepKind.Race, GtaGame.RaceMultiple, roll, Stars, null, null);
        }

        /// <summary>The Pay 'n' Spray: a fee off the haul and one star gone. Only worth it before the cops are on you.</summary>
        public GtaStep Respray()
        {
            RequireLive();
            RequireCarAndFreedom("respray");
            if (Stars < 1) throw new BadInputException("You're not wanted, so there's nothing to spray over.");
            return Pay(GtaStepKind.Respray, GtaGame.RespraySplash, Stars - 1);
        }

        /// <summary>Gives yourself up: a fee off the haul and every star gone.</summary>
        public GtaStep Surrender()
        {
            RequireLive();
            if (!Hunted) throw new BadInputException("The cops aren't after you.");
            return Pay(GtaStepKind.Surrender, GtaGame.SurrenderFee, 0);
        }

        /// <summary>
        /// What the chop shop pays, and ends the job. Not with the cops on your tail or with no car, unless <paramref name="force"/>
        /// (the haul hit the cap or the job went idle: the fence collects it himself).
        /// </summary>
        public double Sell(bool force = false)
        {
            RequireLive();
            if (!HasCar) throw new BadInputException("You haven't stolen anything yet. Pick a car off the street.");
            if (Hunted && !force) throw new BadInputException("You can't walk into the chop shop with the cops behind you. Shake them first.");
            return Haul;
        }

        private GtaStep Gamble(GtaStepKind kind, double multiple, double roll, int starsAfterWin, GtaCar car, GtaChaseMove move)
        {
            double before = Haul;
            int starsBefore = Stars;
            double chance = GtaGame.ChanceOf(multiple);
            if (roll >= chance)
            {
                Busted = true;
                Haul = 0;
                return new GtaStep(kind, false, before, 0, starsBefore, Stars, car, move, chance);
            }

            Haul = Math.Min(Cap, GtaGame.Cents(before * multiple));
            Stars = starsAfterWin;
            if (kind == GtaStepKind.Steal)
            {
                Steals++;
                LastCar = car;
            }
            return new GtaStep(kind, true, before, Haul, starsBefore, Stars, car, move, chance);
        }

        private GtaStep Pay(GtaStepKind kind, double fee, int starsAfter)
        {
            double before = Haul;
            int starsBefore = Stars;
            Haul = GtaGame.Cents(before * (1 - fee));
            Stars = starsAfter;
            return new GtaStep(kind, true, before, Haul, starsBefore, Stars);
        }

        private void RequireLive()
        {
            if (Busted) throw new BadInputException("That job's over.");
        }

        private void RequireCarAndFreedom(string what)
        {
            if (!HasCar) throw new BadInputException($"Steal a car first, then you can {what}.");
            if (Hunted) throw new BadInputException("The cops are on you. Shake them first.");
        }
    }
}
