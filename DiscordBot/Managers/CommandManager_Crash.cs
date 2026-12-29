using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using DiscordBot.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>`.crash`: the rocket game (<see cref="CrashGame"/>, <see cref="CrashManager"/>) and its buttons.</summary>
    public partial class CommandManager
    {
        private async Task GameCrash(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count > 0 && args[0].Equals("help", StringComparison.OrdinalIgnoreCase))
            {
                await message.Channel.SendMessageAsync($"🚀 **Crash**: `.crash 1000 5x` launches a rocket with $1,000 on board and bails out at 5x. "
                    + "If it gets there you win your bet times 5; if it blows up first, it's gone. "
                    + $"`.crash` alone bets the minimum ({Money.MinBetShare:P0} of your cash), and without a bail-out point it's {CrashGame.DefaultTarget:0.##}x. It goes up to {CrashGame.MaxMultiplier:0}x. "
                    + $"Whatever you aim for, it pays back {1 - CrashGame.HouseEdge:P0} on average, and {CrashGame.HouseEdge:P0} of rockets blow up on the pad.");
                return;
            }
            if (message.Channel is not SocketGuildChannel) throw new BadInputException("Crash is played in a server channel.");
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            var (bet, target) = CrashBet(args, account.NetWorth);
            //off the gateway task: it saves and posts the result, which can wait on Discord. The checks above ran here, so typos still answer at once
            var channel = message.Channel;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _crashManager.Launch(account, bet, target, channel);
                }
                catch (BadInputException ex)
                {
                    await channel.SendMessageAsync(ex.Message, allowedMentions: AllowedMentions.None);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Launching a crash round failed");
                }
            });
        }

        /// <summary>Reads "1000 5x", "10%", "5x" (the minimum bet) or nothing (the minimum bet at <see cref="CrashGame.DefaultTarget"/>).</summary>
        private static (double Bet, double Target) CrashBet(IReadOnlyList<string> words, double cash)
        {
            string betText = "min", targetText = null;
            if (words.Count == 1 && words[0].EndsWith("x", StringComparison.OrdinalIgnoreCase) && !words[0].Equals("max", StringComparison.OrdinalIgnoreCase)) targetText = words[0];
            else if (words.Count > 0) (betText, targetText) = (words[0], words.Count > 1 ? words[1] : null);
            if (!Money.TryParse(betText, cash, out double bet))
                throw new BadInputException("That's not a bet. `.crash` alone bets the minimum; or `.crash 1000 2x`, `.crash 10% 5x`, `.crash max`. `.crash help` explains it.");
            double target = CrashGame.DefaultTarget;
            if (targetText != null && !CrashGame.TryParseTarget(targetText, out target))
                throw new BadInputException($"The bail-out point is a multiplier like `2x`, from 1.01x to {CrashGame.MaxMultiplier:0}x.");
            return (bet, target);
        }

        private async Task CrashComponent(SocketMessageComponent component, string action, string[] args)
        {
            if (!await IsOwner(component, args)) return;
            switch (action)
            {
                case "go":
                {
                    if (args.Length < 3 || !Money.TryReadShare(args[1], out double share) || !CrashGame.TryParseTarget(args[2], out double target) || component.Channel == null)
                        break;
                    await component.DeferAsync();
                    CoinAccount account = await _coinService.Get(component.User.Id, component.User.Username);
                    await _crashManager.Launch(account, Money.FromShare(share, account.NetWorth), target, component.Channel);
                    MarkActiveFromInteraction(component);
                    return;
                }
                case "out":
                case "again":
                    await ReplyPrivately(component, "Rockets work differently now: pick where to bail out first, like `.crash 1000 2x`.");
                    return;
            }
            await ReplyPrivately(component, "That button doesn't do anything any more.");
        }
    }
}
