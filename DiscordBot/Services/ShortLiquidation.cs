﻿using DiscordBot.Models;

namespace DiscordBot.Services
{
    /// <summary>A short that hit its limit and was closed with the margin lost (<see cref="Stock.ShortLiquidationMultiple"/> times where it was sold). Made by <see cref="StockService"/>, posted by the minute loop.</summary>
    public sealed class ShortLiquidation
    {
        public ShortLiquidation(ulong userId, string symbol, int shares, double entryPrice, double margin, double price)
        {
            UserId = userId;
            Symbol = symbol;
            Shares = shares;
            EntryPrice = entryPrice;
            Margin = margin;
            Price = price;
        }

        public ulong UserId { get; }
        public string Symbol { get; }
        public int Shares { get; }
        public double EntryPrice { get; }
        public double Margin { get; }
        /// <summary>The quote when it was closed (at or above the limit; the market is only checked every tick, so a fast boom can pass it well).</summary>
        public double Price { get; }

        public double LimitPrice => EntryPrice * Stock.ShortLiquidationMultiple;

        /// <summary>The message to the player: what closed, at what price, why, and what they lost.</summary>
        public string Text(string mention) =>
            $"💥 {mention} your short of {Shares:N0} **{Symbol}** was liquidated at ${Stock.FormatPrice(Price)}. " +
            $"It closes at {Stock.ShortLiquidationMultiple:0}x where you sold (${Stock.FormatPrice(EntryPrice)}, so ${Stock.FormatPrice(LimitPrice)}), and the price reached it. " +
            $"The {Money.Format(Margin)} margin is gone: that is the most a short can lose.";

    }
}
