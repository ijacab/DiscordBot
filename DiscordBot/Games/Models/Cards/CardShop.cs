using System;
using DiscordBot.Exceptions;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Models.Cards
{
    /// <summary>
    /// Buying a single random card (`.buycard`): the price is a share of the buyer's total worth (never less than <see cref="MinPrice"/>), so it stays
    /// a real cost at any size of wealth, and it goes into the jackpot like training does. The card is rolled with the normal odds; card drops
    /// (<see cref="CardDrops"/>) roll a little better ones, since they cost nothing but speed.
    /// </summary>
    public static class CardShop
    {
        /// <summary>Share of total worth a card costs.</summary>
        public const double PriceShare = 0.05;
        public const double MinPrice = 5_000;

        public static double Price(double totalWorth) => Math.Max(MinPrice, Math.Round(Math.Max(0, totalWorth) * PriceShare, 2));

        /// <summary>Why <paramref name="account"/> can't buy a card at <paramref name="price"/>, or null.</summary>
        public static string Refusal(CoinAccount account, double price)
        {
            if (account.Cards.Count >= GangRules.MaxCards)
                return $"Your gang is full ({GangRules.MaxCards}). `.fuse common` turns {GangRules.FuseCount} into one better card, and `.scrap N` turns one into XP.";
            if (account.NetWorth < price)
                return $"A card costs {DiscordBot.Services.RaidService.Money(price)} ({PriceShare:0%} of your total worth, at least {DiscordBot.Services.RaidService.Money(MinPrice)}) and you have {DiscordBot.Services.RaidService.Money(Math.Max(0, account.NetWorth))} in cash.";
            return null;
        }
    }
}
