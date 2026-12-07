using System;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Models.Cards
{
    /// <summary>
    /// Card drops (they replaced packs): every <see cref="MinGap"/> to <see cref="MaxGap"/>, around the clock so every time zone sees some,
    /// one card is posted in every channel money was used in during the last <see cref="ActiveWindow"/>, and the first player anywhere to
    /// press Claim gets it. Unclaimed after <see cref="Lifetime"/> it's gone. A player can claim once per <see cref="ClaimCooldown"/>, so
    /// someone always online can't take them all. The posting is in <c>CommandManager_CardDrops.cs</c>.
    /// </summary>
    public static class CardDrops
    {
        public static readonly TimeSpan MinGap = TimeSpan.FromMinutes(60);
        public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(120);
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(90);
        public static readonly TimeSpan ClaimCooldown = TimeSpan.FromHours(2);
        public static readonly TimeSpan ActiveWindow = TimeSpan.FromHours(24);
        public const int MaxChannels = 20;

        /// <summary>How long until the next drop, for a uniform draw <paramref name="u"/> in [0, 1).</summary>
        public static TimeSpan NextGap(double u) => MinGap + TimeSpan.FromTicks((long)((MaxGap - MinGap).Ticks * Math.Clamp(u, 0, 1)));

        /// <summary>Why <paramref name="account"/> can't claim a drop now, or null.</summary>
        public static string ClaimRefusal(CoinAccount account, DateTime now)
        {
            if (account.Cards.Count >= GangRules.MaxCards)
                return $"Your gang is full ({GangRules.MaxCards}). `.fuse common` turns {GangRules.FuseCount} into one better card, and `.scrap N` turns one into XP.";
            var wait = new DateTime(account.LastCardClaimUtcTicks, DateTimeKind.Utc) + ClaimCooldown - now;
            if (account.LastCardClaimUtcTicks > 0 && wait > TimeSpan.Zero)
                return $"You claimed one recently. Leave some for the others: you can claim again in {(wait.TotalMinutes >= 60 ? $"{(int)wait.TotalHours}h {wait.Minutes}m" : $"{Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes))}m")}.";
            return null;
        }
    }
}
