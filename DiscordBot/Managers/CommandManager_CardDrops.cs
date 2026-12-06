using Common.Helpers;
using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>Card drops (<see cref="CardDrops"/>): a card posted in the active chats, first to press Claim gets it.</summary>
    public partial class CommandManager
    {
        private sealed class LiveDrop
        {
            public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            public BattlePerson Card;
            public DateTime Expires;
            public ulong ClaimedBy;
            public string ClaimedName;
            /// <summary>Nobody claimed it in time (set under the card lock, so a claim and the expiry can't both win).</summary>
            public bool Expired;
            /// <summary>What every copy says once it's claimed or gone, so a copy posted after that is edited too.</summary>
            public string EndText;
            public MessageComponent EndButtons;
            public bool Ended => ClaimedBy != 0 || Expired;
            public List<IUserMessage> Messages = new List<IUserMessage>();
        }

        private LiveDrop _drop;
        private bool _dropBusy;

        /// <summary>Every minute: posts a drop when one is due, and ends one nobody claimed in time.</summary>
        private async Task RunCardDrops(DiscordSocketClient client)
        {
            if (client.ConnectionState != ConnectionState.Connected || _dropBusy) return;
            var data = _coinService.GetAll();
            var now = DateTime.UtcNow;

            var drop = _drop;
            if (drop != null && now >= drop.Expires)
            {
                bool expired = false;
                lock (_packLock)
                    if (!drop.Ended) expired = drop.Expired = true;
                if (expired)
                {
                    _drop = null;
                    await EditDrop(drop, $"💨 Nobody claimed **{drop.Card.Name}** in time. It got away.", null);
                    DeleteCardImages(new[] { drop.Card });
                }
            }

            if (data.NextCardDropUtcTicks == 0)
            {
                data.NextCardDropUtcTicks = (now + CardDrops.NextGap(Random.Shared.NextDouble())).Ticks;
                await _coinService.Update();
                return;
            }
            if (now.Ticks < data.NextCardDropUtcTicks || _drop != null) return;

            _dropBusy = true;
            data.NextCardDropUtcTicks = (now + CardDrops.NextGap(Random.Shared.NextDouble())).Ticks;
            await _coinService.Update();
            _ = Task.Run(async () =>
            {
                try { await PostCardDrop(client); }
                catch (Exception ex) { _logger.LogError(ex, "Posting a card drop failed"); }
                finally { _dropBusy = false; }
            });
        }

        private async Task PostCardDrop(DiscordSocketClient client)
        {
            var channels = _coinService.ActiveChannels(CardDrops.ActiveWindow, DateTime.UtcNow).Take(CardDrops.MaxChannels)
                .Select(id => client.GetChannel(id) as IMessageChannel).Where(c => c != null && !_coinService.IsQuietChannel(c)).ToList();
            if (channels.Count == 0) return;

            var card = BattlePerson.Pull(RandomHelper.ThisThreadsRandom, drop: true);
            var face = (await _faceService.FetchDistinct(1, new HashSet<string>())).FirstOrDefault();
            if (face != null)
            {
                Directory.CreateDirectory(CardDirectory);
                string path = Path.Combine(CardDirectory, $"drop_{card.Id}.jpg");
                await File.WriteAllBytesAsync(path, card.Foil ? FoilEffect.Apply(face) : face);
                card.FilePath = path;
            }
            byte[] picture = null;
            try
            {
                using var png = RaidRenderer.RenderStrip(new[] { card });
                picture = png.ToArray();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't draw the card drop");
            }

            var drop = new LiveDrop { Card = card, Expires = DateTime.UtcNow + CardDrops.Lifetime };
            var button = new ComponentBuilder().WithButton("🃏 Claim", Id(MoneyComponents.Card, "claim", drop.Id), ButtonStyle.Success).Build();
            string text = $"A card dropped! {card.Line()}\nFirst to press **Claim** gets it (in any channel). {CardDrops.Lifetime.TotalMinutes:0} minutes before it's gone.";
            var embed = DiscordHelper.GetEmbedBuilder("🃏 Card drop", text);
            if (picture != null) embed.WithImageUrl("attachment://card.png");
            _drop = drop;
            foreach (var channel in channels)
            {
                if (drop.Ended) break; //claimed while it was still being posted
                try
                {
                    IUserMessage sent = picture == null
                        ? await channel.SendMessageAsync(embed: embed.Build(), components: button)
                        : await channel.SendFileAsync(new MemoryStream(picture), "card.png", embed: embed.Build(), components: button);
                    lock (drop.Messages) drop.Messages.Add(sent);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Couldn't post a card drop in {Channel}", channel.Id);
                }
            }
            if (drop.Ended && drop.EndText != null) await EditDrop(drop, drop.EndText, drop.EndButtons); //copies posted after the claim edited the others
        }

        /// <summary>Every minute: opens the Vault when it's due (every <see cref="RaidRules.VaultMinGap"/> to <see cref="RaidRules.VaultMaxGap"/>), its dashboard in the newest active channel.</summary>
        private async Task RunVaultIfDue(DiscordSocketClient client)
        {
            if (client.ConnectionState != ConnectionState.Connected) return;
            var data = _coinService.GetAll();
            var now = DateTime.UtcNow;
            TimeSpan Gap() => RaidRules.VaultMinGap + TimeSpan.FromTicks((long)((RaidRules.VaultMaxGap - RaidRules.VaultMinGap).Ticks * Random.Shared.NextDouble()));
            if (data.NextVaultUtcTicks == 0)
            {
                data.NextVaultUtcTicks = (now + Gap()).Ticks;
                await _coinService.Update();
                return;
            }
            if (now.Ticks < data.NextVaultUtcTicks || _heistManager.VaultOpen) return;
            data.NextVaultUtcTicks = (now + Gap()).Ticks;
            await _coinService.Update();
            var channels = _coinService.ActiveChannels(CardDrops.ActiveWindow, now).Take(CardDrops.MaxChannels)
                .Select(id => client.GetChannel(id) as IMessageChannel).Where(c => c != null && !_coinService.IsQuietChannel(c)).ToList();
            if (channels.Count == 0) return;
            await _heistManager.OpenVault(channels[0], channels.Skip(1));
        }

        /// <summary>The Claim button: the first to press it anywhere gets the card.</summary>
        private async Task ClaimCardDrop(SocketMessageComponent component, string dropId)
        {
            await component.DeferAsync(ephemeral: true);
            var drop = _drop;
            CoinAccount account = await _coinService.Get(component.User.Id, component.User.Username);
            string refusal = null;
            lock (_packLock)
            {
                if (drop == null || drop.Id != dropId || drop.Ended || DateTime.UtcNow >= drop.Expires) refusal = "Too slow, that card's gone.";
                else refusal = CardDrops.ClaimRefusal(account, DateTime.UtcNow);
                if (refusal == null)
                {
                    drop.ClaimedBy = account.UserId;
                    drop.ClaimedName = account.Name;
                    account.Cards.Add(drop.Card);
                    account.LastCardClaimUtcTicks = DateTime.UtcNow.Ticks;
                    Challenges.Note(account, ChallengeKind.ClaimCard, DateTime.UtcNow);
                }
            }
            if (refusal != null)
            {
                await component.FollowupAsync(refusal, ephemeral: true);
                return;
            }
            if (_drop == drop) _drop = null;
            await _coinService.Update();
            MarkActiveFromInteraction(component);
            await component.FollowupAsync($"🃏 **{drop.Card.Name}** joined your gang ({account.Cards.Count}/{GangRules.MaxCards}). `.gang` to see them.", ephemeral: true);
            var glitch = new ComponentBuilder().WithButton(Trim($"🌀 {drop.Card.Name.Split(' ')[0]} glitched?", 80), Id(MoneyComponents.Card, "glitch", account.UserId.ToString(), drop.Card.Id), ButtonStyle.Secondary).Build();
            await EditDrop(drop, $"🃏 **{account.Name}** claimed **{drop.Card.Name}**.", glitch);
        }

        private async Task EditDrop(LiveDrop drop, string content, MessageComponent components)
        {
            drop.EndText = content;
            drop.EndButtons = components;
            List<IUserMessage> messages;
            lock (drop.Messages) messages = drop.Messages.ToList();
            foreach (var message in messages)
            {
                try
                {
                    await message.ModifyAsync(m =>
                    {
                        m.Content = content;
                        m.Components = components ?? new ComponentBuilder().Build();
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Couldn't update a card drop message");
                }
            }
        }
    }
}
