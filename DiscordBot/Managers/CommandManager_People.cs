using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Models;
using DiscordBot.Services;
using System.Collections.Generic;
using System.Linq;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>Who a command is about: the one place that turns a typed @mention, id or name into a person (<see cref="PlayerNames"/>).</summary>
    public partial class CommandManager
    {
        private const string UnknownPlayer = "I can't find that player. Use their username (as on `.lb`) or @mention them.";

        /// <summary>
        /// The user id of the person named, from the players and the server's members. Null when nobody fits. Only what was typed counts,
        /// never whoever the message replies to. <paramref name="playersOnly"/> leaves out members with no account, so they can't get in the way.
        /// </summary>
        private ulong? FindPersonId(SocketMessage message, string text, bool wholeName = false, bool playersOnly = false)
        {
            var accounts = _coinService.GetAll().Accounts.ToList();
            var playing = accounts.Select(a => a.UserId).ToHashSet();
            var people = accounts.Select(a => (a.UserId, a.Name, (string)null));
            //members after the players, and without bots: nothing takes a bot by name
            var members = (message.Channel as SocketGuildChannel)?.Guild.Users.Where(u => !u.IsBot && (!playersOnly || playing.Contains(u.Id)))
                .Select(u => (u.Id, u.Username, ConvoCorpusService.DisplayNameOf(u))) ?? Enumerable.Empty<(ulong, string, string)>();
            return PlayerNames.Find(text, people.Concat(members), wholeName);
        }

        /// <summary>The account of the person named. Throws <see cref="BadInputException"/> when there's no such player; never creates one.</summary>
        private CoinAccount FindAccount(SocketMessage message, string text)
        {
            ulong? id = FindPersonId(message, text, playersOnly: true);
            CoinAccount found = id.HasValue ? _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == id.Value) : null;
            if (found == null || found.UserId == _botId)
                throw new BadInputException(id.HasValue ? "They've never played." : UnknownPlayer);
            return found;
        }
    }
}
