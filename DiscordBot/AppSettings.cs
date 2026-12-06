using System;
using System.Collections.Generic;
using System.Text;

namespace DiscordBot
{
    public class AppSettings
    {
        public List<string> BlackListedWords { get; set; } = new List<string>();
        public List<ulong> BlackListedIds { get; set; } = new List<ulong>();
        public bool PrestigeDisabled { get; set; } = true;
        /// <summary>
        /// Server id -> the one channel the bot may post in on its own there (news, raffle, card drops, the Vault, challenges, patch notes).
        /// Commands and clicks in the server's other channels are still answered. A server not listed has no restriction.
        /// </summary>
        public Dictionary<ulong, ulong> OnlyAnnounceChannels { get; set; } = new Dictionary<ulong, ulong>();
    }
}
