using System;

namespace DiscordBot.Models
{
    /// <summary>
    /// A call or put from when they were sold (`.call`/`.put`, removed). Kept only so saved markets load: every open one was paid out at
    /// its current value when the market was migrated (<see cref="StockMarket.CloseAllBetsAndOptions"/>), and no new ones are made.
    /// </summary>
    public class LeveragedBet
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 6);
        public ulong UserId { get; set; }
        public ulong ChannelId { get; set; }
        public string Symbol { get; set; }
        public bool IsCall { get; set; }
        public int Leverage { get; set; }
        /// <summary>Everything the player paid.</summary>
        public double Paid { get; set; }
        /// <summary>The part of it that rode. The rest was the fee.</summary>
        public double Stake { get; set; }
        /// <summary>The stock's fair price when the bet was made.</summary>
        public double EntryPrice { get; set; }
        public long OpenedUtcTicks { get; set; }
        public long ExpiresUtcTicks { get; set; }

        public string Kind => IsCall ? "call" : "put";

        /// <summary>A bet paid at most this many times what rode.</summary>
        public const double MaxMultiple = 10;

        /// <summary>What it pays if it closes at this fair price: the stake times (1 + leverage x the move its way), between 0 and 10x the stake.</summary>
        public double ValueAt(double fairPrice)
        {
            double move = EntryPrice <= 0 ? 0 : IsCall ? fairPrice / EntryPrice - 1 : 1 - fairPrice / EntryPrice;
            return Math.Round(Math.Clamp(Stake * (1 + Leverage * move), 0, Stake * MaxMultiple), 2);
        }
    }
}
