using System;

namespace DiscordBot.Games
{
    /// <summary>
    /// Crash (`.crash`): you pick a bail-out point (2x, 5x...) and the rocket blows up at a random one. If it gets to yours you win your
    /// bet times it; if it blows first the bet is gone. The crash point is drawn so that P(it reaches m) = (1 - <see cref="HouseEdge"/>) / m,
    /// so whatever you aim for, you get back 97% on average. <see cref="HouseEdge"/> of launches blow up on the pad.
    /// </summary>
    public static class CrashGame
    {
        public const double HouseEdge = 0.03;
        /// <summary>The rocket never goes past this, so it's the highest bail-out point.</summary>
        public const double MaxMultiplier = 100;
        /// <summary>The bail-out point when the player doesn't pick one.</summary>
        public const double DefaultTarget = 2;
        /// <summary>The bail-out points offered as buttons under a result.</summary>
        public static readonly double[] QuickTargets = { 1.5, 2, 3, 5, 10 };

        /// <summary>Where a launch blows up, from a uniform random number in [0, 1).</summary>
        public static double CrashPoint(double uniform)
        {
            uniform = Math.Clamp(uniform, 0, 0.9999999);
            double point = (1 - HouseEdge) / (1 - uniform);
            if (point < 1) return 1; //blew up on the pad
            return Math.Min(MaxMultiplier, Math.Max(1.01, Math.Floor(point * 100) / 100)); //anything that gets off the pad reaches 1.01x
        }

        /// <summary>A target like "2x", "1.5x" or "2": where to bail out. Must be above 1x and at most the cap.</summary>
        public static bool TryParseTarget(string text, out double target)
        {
            target = 0;
            string t = (text ?? "").Trim().ToLowerInvariant().TrimEnd('x');
            return double.TryParse(t, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out target)
                && double.IsFinite(target) && target >= 1.01 && target <= MaxMultiplier;
        }

        /// <summary>What a launch pays: the bet times the target when it got there, else nothing.</summary>
        public static double Payout(double bet, double target, double crashPoint) => crashPoint >= target ? Math.Floor(bet * target * 100 + 1e-6) / 100 : 0;

        /// <summary>The chance a launch gets to <paramref name="multiplier"/>.</summary>
        public static double ChanceToReach(double multiplier) => multiplier <= 1 ? 1 : Math.Min(1, (1 - HouseEdge) / multiplier);
    }
}
