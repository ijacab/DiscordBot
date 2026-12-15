using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games.Managers;
using DiscordBot.Games;
using DiscordBot.Models;
using Microsoft.Extensions.Logging;
using DiscordBot.Games.Models.Cards;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>
    /// Buttons, select menus and modals. Custom ids are built with <see cref="ComponentId"/> ("game:action:args"), and the
    /// game prefix picks the handler. Discord needs every interaction answered within 3 seconds, so handlers acknowledge
    /// first: DeferAsync for actions that change a dashboard, DeferAsync(ephemeral) for private views, or a modal as the
    /// very first response. Refusals and errors go back privately to the person who clicked.
    /// </summary>
    public partial class CommandManager
    {
        public async Task RunComponent(SocketMessageComponent component)
        {
            if (!await PassesGates(component))
                return;

            if (!ComponentId.TryParse(component.Data.CustomId, out string game, out string action, out string[] args))
            {
                await ReplyPrivately(component, "That button doesn't do anything any more.");
                return;
            }

            try
            {
                switch (game)
                {
                    case HeistView.Prefix:
                        await HeistComponent(component, action, args);
                        break;
                    case GangFightView.Prefix:
                        await GangFightComponent(component, action, args);
                        break;
                    case HubPrefix:
                        await HubComponent(component, action, args);
                        break;
                    case "dng":
                        await ReplyPrivately(component, "The dungeon is gone: heists replaced it. `.raid @person` plans one.");
                        break;
                    case MoneyComponents.Slots:
                        await SlotComponent(component, action, args);
                        break;
                    case MoneyComponents.Roulette:
                        await RouletteComponent(component, action, args);
                        break;
                    case CrashManager.ComponentGame:
                        await CrashComponent(component, action, args);
                        break;
                    case GtaManager.ComponentGame:
                        await GtaComponent(component, action, args);
                        break;
                    case MoneyComponents.Stats:
                        await StatsComponent(component, action, args);
                        break;
                    case MoneyComponents.Stock:
                    case MoneyComponents.PowerUp:
                    case MoneyComponents.Property:
                    case MoneyComponents.Debt:
                        await MoneyComponent(component, game, action, args);
                        break;
                    case MoneyComponents.Card:
                        await CardComponent(component, action, args);
                        break;
                    case MoneyComponents.Raid:
                        await RaidComponent(component, action, args);
                        break;
                    default:
                        if (IsLobbyGame(game))
                            await LobbyGameComponent(component, game, action);
                        else
                            await ReplyPrivately(component, "That button doesn't do anything any more.");
                        break;
                }
            }
            catch (Exception ex)
            {
                await ReportInteractionError(component, ex);
            }
        }

        public async Task RunModal(SocketModal modal)
        {
            if (!await PassesGates(modal))
                return;

            if (!ComponentId.TryParse(modal.Data.CustomId, out string game, out string action, out string[] args))
            {
                await ReplyPrivately(modal, "That form doesn't do anything any more.");
                return;
            }

            try
            {
                switch (game)
                {
                    case MoneyComponents.Slots:
                        await SlotModal(modal, action, args);
                        break;
                    case MoneyComponents.Roulette:
                        await RouletteModal(modal, action, args);
                        break;
                    case MoneyComponents.Stock:
                        await StockModal(modal, action, args);
                        break;
                    case MoneyComponents.Raid:
                        await RaidModal(modal, action, args);
                        break;
                    case HubPrefix:
                        await HubModal(modal, action, args);
                        break;
                    default:
                        if (IsLobbyGame(game))
                            await LobbyGameModal(modal, game, action);
                        else
                            await ReplyPrivately(modal, "That form doesn't do anything any more.");
                        break;
                }
            }
            catch (Exception ex)
            {
                await ReportInteractionError(modal, ex);
            }
        }

        private static Modal AmountModal(string customId, string title, string label, string placeholder = "1000, 10% or max")
        {
            return new ModalBuilder()
                .WithTitle(title)
                .WithCustomId(customId)
                .AddTextInput(label, "amount", TextInputStyle.Short, placeholder: placeholder, minLength: 1, maxLength: 20, required: true)
                .Build();
        }

        /// <summary>The same checks typed commands get: the bot is running, the user isn't banned, and isn't a bot.</summary>
        private async Task<bool> PassesGates(SocketInteraction interaction)
        {
            if (interaction.User.IsBot)
                return false;
            if (_stopped)
            {
                await ReplyPrivately(interaction, "The bot is stopped at the moment.");
                return false;
            }
            if (_bannedUserIds.Contains(interaction.User.Id))
            {
                await ReplyPrivately(interaction, "you are BANNED YOU CANNOT INTERACT WITH BOT");
                return false;
            }
            return true;
        }

        /// <summary>Game clicks count as money activity for the raffle, like typed game commands in a server channel.</summary>
        private void MarkActiveFromInteraction(SocketInteraction interaction)
        {
            if (interaction.GuildId.HasValue && interaction.ChannelId.HasValue)
                _coinService.MarkActive(interaction.User.Id, _coinService.PostChannelFor(interaction.Channel, interaction.ChannelId.Value, interaction.GuildId));
        }

        private async Task ReportInteractionError(SocketInteraction interaction, Exception ex)
        {
            if (ex is BadInputException)
            {
                await ReplyPrivately(interaction, ex.Message);
                return;
            }
            _logger.LogError(ex, "Interaction {Id} failed: {Message}", (interaction as SocketMessageComponent)?.Data.CustomId ?? (interaction as SocketModal)?.Data.CustomId, ex.Message);
            await ReplyPrivately(interaction, "Something went wrong.");
        }

        /// <summary>Answers only the person who clicked. Works whether or not the interaction was acknowledged yet.</summary>
        private static async Task ReplyPrivately(SocketInteraction interaction, string text)
        {
            try
            {
                if (interaction.HasResponded)
                    await interaction.FollowupAsync(text, ephemeral: true);
                else
                    await interaction.RespondAsync(text, ephemeral: true);
            }
            catch (Exception)
            {
                //the interaction expired, so there's no one left to tell
            }
        }
    }
}
