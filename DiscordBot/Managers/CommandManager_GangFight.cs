using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>`.gangfight`: a multiplayer fight between whole gangs (<see cref="Games.Managers.GangFightManager"/>), joined with buttons.</summary>
    public partial class CommandManager
    {
        private async Task GangFightCommand(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (message.Channel is not SocketGuildChannel) throw new BadInputException("Gang fights are held in a server channel.");
            if (args.Count > 1) throw new BadSyntaxException();
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            //`.gangfight` alone is `.gangfight min`, like the other games
            if (!Money.TryParse(args.Count == 0 ? "min" : args[0], account.NetWorth, out double ante))
                throw new BadInputException("That's not an ante. `.gangfight` alone puts in the minimum; or `.gangfight 5000`, `.gangfight 10%`.");
            //off the gateway task: it posts the dashboard, which can wait on Discord
            var channel = message.Channel;
            _ = Task.Run(async () =>
            {
                try
                {
                    string refusal = await _gangFightManager.Open(account, ante, channel);
                    if (refusal != null) await channel.SendMessageAsync(refusal, allowedMentions: AllowedMentions.None);
                }
                catch (System.Exception ex)
                {
                    _logger.LogError(ex, "Opening a gang fight failed");
                }
            });
        }

        private async Task GangFightComponent(SocketMessageComponent component, string action, string[] args)
        {
            if (args.Length < 1)
            {
                await ReplyPrivately(component, "That button doesn't do anything any more.");
                return;
            }
            //the dashboard edit is the answer to every press
            await component.DeferAsync();
            string refusal = await _gangFightManager.Act(args[0], action, component.User.Id, component.User.Username);
            if (refusal != null) await component.FollowupAsync(refusal, ephemeral: true);
            else MarkActiveFromInteraction(component);
        }
    }
}
