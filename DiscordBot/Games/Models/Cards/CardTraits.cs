using System;

namespace DiscordBot.Games.Models.Cards
{
    public enum CardRarity
    {
        Common,
        Rare,
        Epic,
        Legendary,
        /// <summary>A face the site messed up, voted up by players (<see cref="GangRules.VoteGlitch"/>). Never rolled or fused.</summary>
        Glitched
    }

    /// <summary>How a card is rolled: its rarity and whether it's a foil.</summary>
    public static class CardTraits
    {
        public const double LegendaryChance = 0.03;
        public const double EpicChance = 0.12;
        public const double RareChance = 0.25;

        /// <summary>Card drops roll a little better: Common 55%, Rare 27%, Epic 14%, Legendary 4%.</summary>
        public const double DropLegendaryChance = 0.04;
        public const double DropEpicChance = 0.14;
        public const double DropRareChance = 0.27;

        /// <summary>
        /// Common 60%, Rare 25%, Epic 12%, Legendary 3% (times <paramref name="legendaryBoost"/>, taken from the commons); for a card
        /// <paramref name="drop"/> the slightly better odds above.
        /// </summary>
        public static CardRarity RollRarity(Random random, double legendaryBoost = 1, bool drop = false)
        {
            double roll = random.NextDouble();
            double legendary = (drop ? DropLegendaryChance : LegendaryChance) * legendaryBoost;
            double epic = drop ? DropEpicChance : EpicChance;
            double rare = drop ? DropRareChance : RareChance;
            if (roll < legendary) return CardRarity.Legendary;
            if (roll < legendary + epic) return CardRarity.Epic;
            if (roll < legendary + epic + rare) return CardRarity.Rare;
            return CardRarity.Common;
        }

        /// <summary>A foil has the holographic picture and <see cref="GangRules.FoilBonus"/> more power. Roughly 1 in 20 cards.</summary>
        public const double FoilChance = 0.05;

        public static bool RollFoil(Random random) => random.NextDouble() < FoilChance;
    }
}
