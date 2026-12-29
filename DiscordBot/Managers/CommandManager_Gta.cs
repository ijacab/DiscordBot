using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using DiscordBot.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>`.gta`: the car-theft getaway ladder (<see cref="GtaGame"/>, <see cref="GtaManager"/>) and its buttons.</summary>
    public partial class CommandManager
    {
        private async Task GameGta(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            string first = args.Count > 0 ? args[0].ToLowerInvariant() : "";
            if (first == "help")
            {
                await message.Channel.SendMessageAsync(GtaView.Help, allowedMentions: AllowedMentions.None);
                return;
            }
            if (first == "garage")
            {
                await GtaGarage(message, string.Join(" ", args.Skip(1)));
                return;
            }
            if (first == "cheat")
            {
                string reply = args.Count > 1 ? GtaFlavor.Cheat(args[1]) : null;
                await message.Channel.SendMessageAsync(reply ?? "🎮 That's not a cheat code. Try one from the old days: `.gta cheat HESOYAM`.", allowedMentions: AllowedMentions.None);
                return;
            }

            if (message.Channel is not SocketGuildChannel) throw new BadInputException("Grand Theft Auto is played in a server channel.");
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            //`.gta` alone is `.gta min`, like crash, blackjack and roulette
            if (!Money.TryParse(args.Count == 0 ? "min" : args[0], account.NetWorth, out double bet))
                throw new BadInputException("That's not a bet. `.gta` alone bets the minimum; or `.gta 1000`, `.gta 10%`, `.gta max`. `.gta help` explains it.");
            await _gtaManager.Start(account, bet, message.Channel);
        }

        /// <summary>`.gta garage [name]`: the cars someone has stolen. Looking up another player never creates an account.</summary>
        private async Task GtaGarage(SocketMessage message, string who)
        {
            CoinAccount account = who.Length == 0
                ? await _coinService.Get(message.Author.Id, message.Author.Username)
                : FindAccount(message, who);
            await message.Channel.SendMessageAsync(embed: GtaView.Garage(account.Name, account.Stats.Gta), allowedMentions: AllowedMentions.None);
        }

        private async Task GtaComponent(SocketMessageComponent component, string action, string[] args)
        {
            if (!await IsOwner(component, args)) return;
            ulong userId = component.User.Id;
            ulong messageId = component.Message.Id;
            int Number(int index) => args.Length > index && int.TryParse(args[index], out int n) ? n : -1;

            //the move is only started after the click is acknowledged (Discord wants an answer within 3 seconds)
            Func<Task> move = action switch
            {
                "steal" => () => _gtaManager.Steal(userId, messageId, Number(1)),
                "chase" => () => _gtaManager.Chase(userId, messageId, Number(1)),
                "race" => () => _gtaManager.Race(userId, messageId),
                "respray" => () => _gtaManager.Respray(userId, messageId),
                "surrender" => () => _gtaManager.Surrender(userId, messageId),
                "sell" => () => _gtaManager.Sell(userId, messageId),
                _ => null,
            };

            if (move != null)
            {
                await component.DeferAsync();
                await move();
                MarkActiveFromInteraction(component);
                return;
            }

            if (action == "repeat" && args.Length > 1 && Money.TryReadShare(args[1], out double share) && component.Channel != null)
            {
                await component.DeferAsync();
                CoinAccount account = await _coinService.Get(userId, component.User.Username);
                await _gtaManager.Start(account, Money.FromShare(share, account.NetWorth), component.Channel);
                MarkActiveFromInteraction(component);
                return;
            }
            await ReplyPrivately(component, "That button doesn't do anything any more.");
        }
    }
}
