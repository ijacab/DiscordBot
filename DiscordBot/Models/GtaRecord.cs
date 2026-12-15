using DiscordBot.Games;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Models
{
    /// <summary>One player's `.gta` career (kept on <see cref="CoinAccountStats.Gta"/>, counted from the day it was added). Bets and winnings are in the usual game record under "GTA".</summary>
    public class GtaRecord
    {
        /// <summary>Cars got away with, by <see cref="GtaCar.Id"/> (as text, so the save stays a plain JSON object).</summary>
        public Dictionary<string, int> CarsStolen { get; set; } = new Dictionary<string, int>();
        public int Busts { get; set; }
        /// <summary>Jobs that ended at the chop shop.</summary>
        public int Getaways { get; set; }
        public int ChaseEscapes { get; set; }
        public int Surrenders { get; set; }
        public int RacesWon { get; set; }
        public int RacesLost { get; set; }
        /// <summary>The biggest haul sold in one go.</summary>
        public double BestHaul { get; set; }

        public int Count(GtaCar car) => CarsStolen.TryGetValue(car.Id.ToString(), out int n) ? n : 0;
        public int TotalStolen => CarsStolen.Values.Sum();
        public int Collected => GtaGame.Cars.Count(c => Count(c) > 0);
        /// <summary>Every kind of car stolen at least once.</summary>
        public bool IsLegend => Collected == GtaGame.Cars.Count;

        public void Stole(GtaCar car) => CarsStolen[car.Id.ToString()] = Count(car) + 1;
    }
}
