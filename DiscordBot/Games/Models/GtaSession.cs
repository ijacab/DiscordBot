using Discord;
using System;
using System.Collections.Generic;
using System.Threading;

namespace DiscordBot.Games.Models
{
    /// <summary>One player's open job: the rules state plus the Discord message it lives on. In memory only (a job lasts minutes).</summary>
    public sealed class GtaSession
    {
        public const int LogLines = 3;

        public GtaSession(ulong userId, string name, double bet, IMessageChannel channel, Random random)
        {
            UserId = userId;
            Name = name;
            Channel = channel;
            Run = new GtaRun(bet);
            District = GtaFlavor.District(random);
            Weather = GtaFlavor.Weather(random);
            Radio = GtaFlavor.Radio(random);
            Street = GtaGame.Street(random);
            LastActivity = DateTime.UtcNow;
        }

        public ulong UserId { get; }
        public string Name { get; }
        /// <summary>The stake as a share of the cash it came from, for the Again button.</summary>
        public double BetShare { get; init; }
        public IMessageChannel Channel { get; }
        public IUserMessage Message { get; set; }
        public GtaRun Run { get; }
        public string District { get; private set; }
        public string Weather { get; private set; }
        public string Radio { get; private set; }
        /// <summary>The cars that can be stolen right now.</summary>
        public List<GtaCar> Street { get; set; }
        public DateTime LastActivity { get; set; }
        public bool Finished { get; set; }
        /// <summary>One move at a time: a double click, a late click and the idle sweep can't overlap.</summary>
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        private readonly Queue<string> _log = new Queue<string>();
        public IReadOnlyCollection<string> Log => _log;

        public void AddLog(string line)
        {
            _log.Enqueue(line);
            while (_log.Count > LogLines) _log.Dequeue();
        }

        /// <summary>You leave the spot: new cars are parked, a new radio station and (sometimes) another district.</summary>
        public void MoveOn(Random random)
        {
            Street = GtaGame.Street(random);
            Radio = GtaFlavor.Radio(random);
            if (random.Next(3) == 0)
            {
                District = GtaFlavor.District(random);
                Weather = GtaFlavor.Weather(random);
            }
        }
    }
}
