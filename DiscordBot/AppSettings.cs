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
        /// <summary>Channels the bot never posts on its own in (news, raffle, card drops, the Vault, challenges, patch notes). Commands typed there are still answered.</summary>
        public List<ulong> QuietChannelIds { get; set; } = new List<ulong>();
    }
}
