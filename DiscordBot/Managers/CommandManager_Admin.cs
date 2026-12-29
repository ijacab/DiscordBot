using Microsoft.Extensions.Logging;
using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Models;
using Common.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;
using System.IO;
using Newtonsoft.Json;
using Common.Services;
using System.Reflection;
using DiscordBot.Models;
using DiscordBot.Services;
using DiscordBot.Text;
using DiscordBot.Games.Models.Cards;

namespace DiscordBot.Managers
{
    /// <summary>Bot admin commands: `.clear`, `.start`, `.stop`, bans, disk space.</summary>
    public partial class CommandManager
    {

        private const ulong ScortDebtGiverId = 191119827551780864; //uxh (Wang)
        private const ulong ScortDebtTargetId = 66056020786425856; //scort

        /// <summary>`.scortdebt amount`: only uxh can run it, and it puts that much debt on scort. Both are matched by Discord id.</summary>
        private async Task ScortDebt(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (message.Author.Id != ScortDebtGiverId)
                throw new BadInputException("Only uxh can use that.");
            if (args.Count != 1 || !Money.TryParse(args[0], 0, out double amount) || amount > 1e15)
                throw new BadSyntaxException();

            var target = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == ScortDebtTargetId);
            if (target == null)
                throw new BadInputException("scort has no account yet.");
            lock (Money.Sync)
                Money.ImposeDebt(target, amount);
            await _coinService.Update();
            await message.Channel.SendMessageAsync($"💸 {target.Name} now owes {Money.Format(target.Debt)} ({Money.Format(amount)} more).", allowedMentions: AllowedMentions.None);
        }

        /// <summary>`.scortdebtrevert` (bot admins): clears all of scort's debt and the count of what `.scortdebt` put on it.</summary>
        private async Task ScortDebtRevert(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            var target = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == ScortDebtTargetId);
            if (target == null)
                throw new BadInputException("scort has no account.");
            double cleared = target.Debt;
            lock (Money.Sync)
            {
                target.Debt = 0;
                target.ImposedDebt = 0;
                foreach (var property in target.Properties) property.Lien = 0;
            }
            await _coinService.Update();
            await message.Channel.SendMessageAsync($"🧹 {target.Name}'s debt is gone ({Money.Format(cleared)} cleared).", allowedMentions: AllowedMentions.None);
        }

        private async Task Clear(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count == 0)
                throw new BadInputException("Clear WHAT? `.clear mapping`, `.clear remind`, `.clear coin` (a new season) or `.clear cards` (every gang, now).");
            if (args[0].StartsWith("mapping"))
            {
                await _mappingService.ClearAll();
                _customMappings = await _mappingService.GetAll();
            }
            else if (args[0].StartsWith("remind"))
            {
                await _reminderService.ClearAll();
            }
            else if (args[0].StartsWith("card"))
            {
                int cleared;
                lock (RaidService.Sync)
                {
                    var accounts = _coinService.GetAll().Accounts;
                    cleared = accounts.Sum(a => a.Cards.Count);
                    foreach (var account in accounts) account.Cards.Clear();
                    ClearCardPictures(); //under the card lock, so a card claimed meanwhile keeps its picture
                }
                await _coinService.Update();
                await message.Channel.SendMessageAsync($"Cleared every gang: {cleared:N0} cards gone.");
                return;
            }
            else if (args[0].StartsWith("coin"))
            {
                _coinService.AllTimeLeaders(_worth.TotalWorth, DateTime.UtcNow); //the season's peaks go on the all-time board before the reset
                await _coinService.ClearAll();
                await _stockService.ClearAll();
                ClearCardPictures(); //the gangs went with the accounts, so their pictures are no use
            }
            else
            {
                return;
            }

            await message.Channel.SendMessageAsync($"Cleared all custom {args[0]}");

        }

        /// <summary>Deletes every saved card picture (a new season starts with no cards). One that can't be deleted is left, it is only a picture.</summary>
        private void ClearCardPictures()
        {
            try
            {
                if (!System.IO.Directory.Exists(CardDirectory)) return;
                foreach (var file in System.IO.Directory.GetFiles(CardDirectory))
                {
                    try { System.IO.File.Delete(file); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Couldn't delete card picture {File}", file); }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't clear the card pictures");
            }
        }

        private async Task Start(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count > 0 && args[0].StartsWith("im"))
            {
                _imageSearchStopped = false;
                await message.Channel.SendMessageAsync("Image search enabled.");
                return;
            }

            await message.Channel.SendMessageAsync("I WAKE");
            _stopped = false;
        }

        private async Task Stop(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count > 0 && args[0].StartsWith("im"))
            {
                _imageSearchStopped = true;
                await message.Channel.SendMessageAsync("Image search disabled.");
                return;
            }

            await message.Channel.SendMessageAsync("I SLEEP");
            _stopped = true;
        }

        private async Task GetFreeSpace(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            string path = AppContext.BaseDirectory;
            var drive = new DriveInfo(path);
            double freeGB = drive.AvailableFreeSpace / 1024 / 1024 / 1024;
            await message.Channel.SendMessageAsync($"Free space: {freeGB} GB");
        }

        private async Task Ban(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count == 0)
                throw new BadSyntaxException("you have to say who to ban");
            ulong target = FindPersonId(message, PlayerNames.TryReadId(args[0], out _) ? args[0] : string.Join(" ", args), wholeName: true) ?? throw new BadInputException(UnknownPlayer);

            if (_adminIds.Contains(target))
                throw new BadSyntaxException("you can't ban an admin");

            if (_bannedUserIds.Contains(target))
            {
                await message.Channel.SendMessageAsync($"<@{target}> is already banned");
                return;
            }

            await _banService.Save(_bannedUserIds.Concat(new[] { target }));
            _bannedUserIds.Add(target);
            await message.Channel.SendMessageAsync($"Banned <@{target}>");
        }

        private async Task Unban(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count == 0)
                throw new BadSyntaxException("you have to say who to unban");
            ulong target = FindPersonId(message, PlayerNames.TryReadId(args[0], out _) ? args[0] : string.Join(" ", args), wholeName: true) ?? throw new BadInputException(UnknownPlayer);

            if (!_bannedUserIds.Contains(target))
            {
                await message.Channel.SendMessageAsync($"<@{target}> is not banned");
                return;
            }

            await _banService.Save(_bannedUserIds.Where(id => id != target));
            _bannedUserIds.Remove(target);
            await message.Channel.SendMessageAsync($"Unbanned <@{target}>");
        }
    }
}
