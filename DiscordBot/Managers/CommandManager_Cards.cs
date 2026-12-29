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
    /// <summary>Gangs: `.gang` (`.card`), `.train`, `.fuse` and `.scrap`, card drops (`CommandManager_CardDrops.cs`), and their buttons.</summary>
    public partial class CommandManager
    {
        private const string CardDirectory = "card_images";

        /// <summary>The card lock: card drops, fusing and scrapping change the card list under it, and heists read it.</summary>
        private static object _packLock => RaidService.Sync; //the same lock raids take, since both change and read the card list

        // ---- typed commands

        /// <summary>`.pack`/`.cardpull`: packs are gone, cards drop in chat now (<see cref="CardDrops"/>).</summary>
        public Task OpenPackCommand(DiscordSocketClient client, SocketMessage message, List<string> args) =>
            message.Channel.SendMessageAsync($"Packs are gone. A card drops in the active chats every {CardDrops.MinGap.TotalMinutes:0} to {CardDrops.MaxGap.TotalMinutes:0} minutes: the first to press **Claim** gets it. Or buy one yourself with `.buycard`.");

        /// <summary>Players with a card being bought now: one at a time each, so two purchases can't fetch the same face or spend the same cash.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, bool> _buyingCards = new System.Collections.Concurrent.ConcurrentDictionary<ulong, bool>();

        /// <summary>`.buycard` (also `.buy card`): the face is a slow web call, so it runs off the gateway and reports its own errors.</summary>
        public Task BuyCardCommand(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            _ = Task.Run(() => BuyCardAndPost(message.Author, message.Channel, null, 0));
            return Task.CompletedTask;
        }

        /// <summary>A refusal goes back privately when it came from a button (<paramref name="click"/>), else to the channel.</summary>
        private async Task BuyCardAndPost(IUser user, IMessageChannel channel, SocketMessageComponent click, double shownPrice)
        {
            bool mine = _buyingCards.TryAdd(user.Id, true);
            var bought = new BoughtCard();
            try
            {
                if (!mine) throw new BadInputException("You're already buying a card. Wait for it.");
                using (channel.EnterTypingState())
                    await BuyCard(user, channel, shownPrice, bought);
                if (click != null) await click.FollowupAsync("🃏 Bought: it's posted in the channel.", ephemeral: true);
            }
            catch (BadInputException ex)
            {
                try
                {
                    if (click != null) await click.FollowupAsync(ex.Message, ephemeral: true);
                    else await channel.SendMessageAsync($"{user.Mention} {ex.Message}", allowedMentions: AllowedMentions.None);
                }
                catch (Exception) { }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Buying a card failed");
                string text = bought.Charged
                    ? $"🃏 Bought for {RaidService.Money(bought.Price)}, but the message about it failed. The card is in your gang: `.gang`."
                    : "The card printer shat itself. Nothing was charged. Try again in a bit.";
                try
                {
                    if (click != null) await click.FollowupAsync(text, ephemeral: true);
                    else await channel.SendMessageAsync($"{user.Mention} {text}", allowedMentions: AllowedMentions.None);
                }
                catch (Exception) { }
            }
            finally
            {
                if (mine) _buyingCards.TryRemove(user.Id, out _);
            }
        }

        /// <summary>What a card purchase has done so far, so a failure after the charge says so.</summary>
        private sealed class BoughtCard
        {
            public bool Charged;
            public double Price;
        }

        /// <param name="shownPrice">The price on the button that was pressed (0 for a typed command): a card that now costs more is refused instead of charged, since net worth moves.</param>
        private async Task BuyCard(IUser user, IMessageChannel channel, double shownPrice, BoughtCard bought)
        {
            CoinAccount account = await _coinService.Get(user.Id, user.Username);
            double firstPrice = CardShop.Price(_worth.TotalWorth(account));
            string refusal = CardShop.Refusal(account, firstPrice);
            if (refusal != null) throw new BadInputException(refusal);
            if (shownPrice > 0 && firstPrice > shownPrice) throw new BadInputException(StalePrice(shownPrice, firstPrice));

            //get the face before charging, so nobody pays when the image service is down
            var face = (await _faceService.FetchDistinct(1, FaceHashes(account))).FirstOrDefault();
            if (face == null) throw new BadInputException("The face printer is down, so nothing was bought or charged. Try again in a bit.");

            var card = BattlePerson.Pull(RandomHelper.ThisThreadsRandom);
            Directory.CreateDirectory(CardDirectory);
            string path = Path.Combine(CardDirectory, $"{user.Id}_{card.Id}.jpg");
            await File.WriteAllBytesAsync(path, card.Foil ? FoilEffect.Apply(face) : face);
            card.FilePath = path;

            double price;
            try
            {
                lock (_packLock)
                {
                    price = CardShop.Price(_worth.TotalWorth(account)); //again: worth and cash may have moved while the face downloaded
                    refusal = CardShop.Refusal(account, price);
                    if (refusal != null) throw new BadInputException(refusal);
                    if (shownPrice > 0 && price > shownPrice)
                        throw new BadInputException(StalePrice(shownPrice, price));
                    Money.Debit(account, price);
                    _coinService.AddToJackpot(price, account);
                    account.Stats.CardsBought++;
                    account.Stats.CardShopSpent += price;
                    account.Cards.Add(card);
                    bought.Charged = true;
                    bought.Price = price;
                }
            }
            catch (Exception)
            {
                DeleteCardImages(new[] { card });
                throw;
            }
            await _coinService.Update();

            var embed = DiscordHelper.GetEmbedBuilder($"🃏 {user.Username} bought a card", $"{card.Line()}\n{RaidService.Money(price)} spent, into the jackpot. Your gang has {account.Cards.Count}/{GangRules.MaxCards} cards. `.gang` to see them.");
            MemoryStream picture = null;
            try
            {
                picture = RaidRenderer.RenderStrip(new[] { card });
                embed.WithImageUrl("attachment://card.png");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't draw the bought card");
            }
            if (picture != null)
            {
                using (picture)
                    await channel.SendFileAsync(picture, "card.png", embed: embed.Build(), allowedMentions: AllowedMentions.None);
            }
            else await channel.SendMessageAsync(embed: embed.Build(), allowedMentions: AllowedMentions.None);
        }

        private static string StalePrice(double shown, double now) =>
            $"That button said {RaidService.Money(shown)}, but a card now costs {RaidService.Money(now)}. Nothing was charged: `.gang` has fresh buttons, or type `.buycard`.";

        /// <summary>The old `.cardpull`.</summary>
        public Task CardPull(DiscordSocketClient client, SocketMessage message, List<string> args) => OpenPackCommand(client, message, new List<string>());

        /// <summary>
        /// The keys a card's face is known by: a plain card's picture and what it would look like as a foil, or a foil's picture as saved.
        /// Two cards with a key in common have the same face, foil or not (the foil effect always gives the same picture for a face).
        /// </summary>
        private static List<string> FaceKeys(BattlePerson card, bool withFoil = true)
        {
            try
            {
                if (string.IsNullOrEmpty(card.FilePath) || !File.Exists(card.FilePath)) return new List<string>();
                byte[] bytes = File.ReadAllBytes(card.FilePath);
                var keys = new List<string> { FaceService.HashOf(bytes) };
                if (withFoil && !card.Foil) keys.Add(FaceService.HashOf(FoilEffect.Apply(bytes)));
                return keys;
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        /// <summary>The hash of every face in a gang as saved, so a new face can be checked against them (a pack compares plain faces; the foil keys are only worth working out for the repair).</summary>
        private static HashSet<string> FaceHashes(CoinAccount account)
        {
            List<BattlePerson> cards;
            lock (_packLock) cards = account.Cards.ToList();
            return new HashSet<string>(cards.SelectMany(c => FaceKeys(c, withFoil: false)));
        }

        private bool _faceRepairStarted;

        /// <summary>
        /// Once after the deploy that fixed packs handing out the same face: in every gang (and every gang waiting from last season), each
        /// card whose face matches another's, foil or not, gets a new face; the first keeps its own. Runs in the background. A new face is
        /// written to a temp file first and only moved into place, under the card lock, if the card is still in the gang. The flag is only
        /// saved once every gang was checked and every new face arrived, so a failure is tried again after the next restart.
        /// </summary>
        private void RepairDuplicateFacesOnce()
        {
            if (_faceRepairStarted || _coinService.GetAll().CardFaceRepairDone) return;
            _faceRepairStarted = true;
            _ = Task.Run(async () =>
            {
                int changed = 0;
                bool complete = true;
                var data = _coinService.GetAll();
                List<(ulong Owner, List<BattlePerson> Cards)> gangs;
                lock (_packLock)
                    gangs = data.Accounts.Select(a => (a.UserId, a.Cards)).ToList();

                foreach (var (owner, gang) in gangs)
                {
                    try
                    {
                        List<BattlePerson> cards;
                        lock (_packLock) cards = GangRules.Ordered(gang);
                        var seen = new HashSet<string>();
                        var dupes = new List<BattlePerson>();
                        foreach (var card in cards)
                        {
                            var keys = FaceKeys(card);
                            if (keys.Count == 0) continue;
                            if (keys.Any(seen.Contains)) dupes.Add(card);
                            else seen.UnionWith(keys);
                        }
                        if (dupes.Count == 0) continue;

                        var faces = await _faceService.FetchDistinct(dupes.Count, seen);
                        Directory.CreateDirectory(CardDirectory);
                        for (int i = 0; i < dupes.Count; i++)
                        {
                            if (faces[i] == null)
                            {
                                complete = false;
                                continue;
                            }
                            var card = dupes[i];
                            string path = Path.Combine(CardDirectory, $"{owner}_{card.Id}.jpg");
                            string temp = path + ".new";
                            await File.WriteAllBytesAsync(temp, card.Foil ? FoilEffect.Apply(faces[i]) : faces[i]);
                            lock (_packLock)
                            {
                                if (!gang.Contains(card))
                                {
                                    File.Delete(temp); //scrapped or fused while the face downloaded
                                    continue;
                                }
                                File.Move(temp, path, overwrite: true);
                                RaidRenderer.ForgetArt(card.FilePath);
                                RaidRenderer.ForgetArt(path);
                                card.FilePath = path;
                            }
                            changed++;
                        }
                        await _coinService.Update();
                    }
                    catch (Exception ex)
                    {
                        complete = false;
                        _logger.LogError(ex, "Repairing duplicate card faces failed for {Owner}", owner);
                    }
                }

                try
                {
                    if (complete)
                    {
                        data.CardFaceRepairDone = true;
                        await _coinService.Update();
                    }
                    _logger.LogInformation("Gave {Changed} cards that shared a face a new one ({State})", changed, complete ? "done" : "will try again after a restart");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Saving the card face repair failed");
                }
            });
        }

        private static void DeleteCardImages(IEnumerable<BattlePerson> cards)
        {
            foreach (var card in cards)
            {
                RaidRenderer.ForgetArt(card.FilePath);
                try
                {
                    if (!string.IsNullOrEmpty(card.FilePath) && File.Exists(card.FilePath)) File.Delete(card.FilePath);
                }
                catch (Exception) { }
            }
        }

        /// <summary>`.gang [@someone]`: the roster, strongest first, numbered for `.train`, `.scrap` and `.gang N`. `.gang N` shows one card.</summary>
        private async Task GangView(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            var now = DateTime.UtcNow;
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            if (args.Count >= 1 && args[0].Equals("stance", StringComparison.OrdinalIgnoreCase))
            {
                await StanceGone(client, message, args);
                return;
            }
            if (args.Count == 1 && int.TryParse(args[0].TrimStart('#'), out int number))
            {
                await ShowCard(message.Channel, account, GangRules.At(account.Cards, number), number);
                return;
            }
            if (args.Count == 2 && int.TryParse(args[1].TrimStart('#'), out int theirNumber))
            {
                //`.gang @someone 3`: look at one of their cards, claimed long ago or not, and vote it Glitched from there
                CoinAccount theirs = FindAccount(message, args[0]);
                BattlePerson theirCard;
                lock (_packLock)
                {
                    var theirOrdered = GangRules.Ordered(theirs.Cards);
                    if (theirOrdered.Count == 0) throw new BadInputException($"{theirs.Name} has no gang.");
                    if (theirNumber < 1 || theirNumber > theirOrdered.Count) throw new BadInputException($"{theirs.Name} has no card #{theirNumber}; they have {theirOrdered.Count}. `.gang @{theirs.Name}` numbers them.");
                    theirCard = theirOrdered[theirNumber - 1];
                }
                await ShowCard(message.Channel, theirs, theirCard, theirNumber, viewerId: account.UserId);
                return;
            }
            CoinAccount shown = account;
            if (args.Count >= 1)
                shown = FindAccount(message, args[0]);

            bool own = shown.UserId == account.UserId;
            var embed = DiscordHelper.GetEmbedBuilder(own ? "🕶️ Your gang" : $"🕶️ {shown.Name}'s gang", GangText(shown, now, own));
            var components = own ? GangButtons(account, now) : CardPicker(shown);
            List<BattlePerson> ordered;
            lock (_packLock) ordered = GangRules.Ordered(shown.Cards);
            //the whole gang as one picture, numbered as the list is, drawn off the gateway (decoding up to 15 faces takes a moment on the Pi);
            //the text alone if it can't be drawn
            _ = Task.Run(async () =>
            {
                MemoryStream picture = null;
                try
                {
                    if (ordered.Count > 0)
                    {
                        try
                        {
                            picture = RaidRenderer.RenderGrid(ordered, GangColumns, numbered: true);
                            embed.WithImageUrl("attachment://gang.png");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Couldn't draw the gang picture");
                        }
                    }
                    if (picture != null)
                        await message.Channel.SendFileAsync(picture, "gang.png", embed: embed.Build(), components: components);
                    else
                        await message.Channel.SendMessageAsync(embed: embed.Build(), components: components);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Posting the gang failed");
                }
                finally
                {
                    picture?.Dispose();
                }
            });
        }

        /// <summary>Cards per row in the `.gang` picture: 15 cards make 5 by 3.</summary>
        private const int GangColumns = 5;

        private string GangText(CoinAccount account, DateTime now, bool own)
        {
            var lines = new List<string>();
            var ordered = GangRules.Ordered(account.Cards);
            if (ordered.Count == 0)
                return own ? "No gang yet. A card drops in the active chats every hour or two: press **Claim** first to get it." : $"{account.Name} has no gang.";

            var crew = GangRules.Crew(account.Cards);
            lines.Add($"**{ordered.Count}/{GangRules.MaxCards} cards** · heist and defence power **{RaidRules.TotalPower(crew, account.Cards):0}** (your best {crew.Count}; your places add security)\n⚔️ Gang fight power **{GangFight.GangPower(account.Cards):0}**");
            var families = GangRules.Families(ordered);
            if (families.Count > 0)
                lines.Add($"👪 Family bonus ({GangRules.FamilyBonusPerRelative:0%} power per relative with the same surname): " +
                    string.Join(", ", families.Select(f => $"{f.Surname} x{f.Size} (+{(f.Size - 1) * GangRules.FamilyBonusPerRelative:0%})")));
            if (own)
            {
                account.RecentRaidUtcTicks.RemoveAll(t => now.Ticks - t >= TimeSpan.TicksPerHour);
                account.RevengeTokens.RemoveAll(t => t.ExpiresUtcTicks <= now.Ticks);
                lines.Add($"Heists left this hour: {Math.Max(0, RaidRules.RaidsPerHour - account.RecentRaidUtcTicks.Count)} of {RaidRules.RaidsPerHour}" +
                    (account.RevengeTokens.Count > 0 ? " · 🔥 revenge on " + string.Join(", ", account.RevengeTokens.Select(r => r.Name)) : ""));
            }
            lines.Add("");
            for (int i = 0; i < ordered.Count; i++)
            {
                lines.Add($"`{i + 1,2}` {ordered[i].Line()}");
            }
            if (own)
                lines.Add("\n`.gang N` · `.train N` · `.fuse common` · `.scrap N into M` · `.trade @someone N for M` · `.raid @someone`");
            var s = account.Stats;
            lines.Add($"Raids won {s.RaidsWon} / lost {s.RaidsLost} · defences won {s.DefencesWon} / lost {s.DefencesLost}" + (account.RaidStreak >= 2 ? $" · 🔥 {account.RaidStreak} jobs in a row" : ""));
            return string.Join("\n", lines);
        }

        private async Task ShowCard(IMessageChannel channel, CoinAccount owner, BattlePerson card, int number, SocketMessageComponent component = null, ulong? viewerId = null)
        {
            //training and scrapping are the viewer's own business: `.train N` acts on their own card #N, so someone else's card shows neither
            bool mine = viewerId == null || viewerId == owner.UserId;
            double family = GangRules.FamilyBonus(owner.Cards, card);
            string text = card.GetSummary() + (family > 0 ? $"\n👪 +{family:0%} power in a heist: {GangRules.FamilySize(owner.Cards, card) - 1} relative(s) in the gang ({GangRules.Surname(card)})." : "") + (mine && card.Level < CardLevels.MaxLevel ? $"\nTraining to level {card.Level + 1}: {RaidService.Money(CardLevels.TrainCost(card))} (`.train {number}`)" : "") +
                (mine ? $"\nScraps for {GangRules.ScrapXp(card)} XP." : "") +
                (card.Rarity == CardRarity.Glitched ? "" : $"\n🌀 Face messed up? Flag it Glitched (you can flag your own too) and a bot admin confirms it, the top rarity ({GangRules.VoteCount(card, IsBotAdmin)}).");
            var vote = card.Rarity == CardRarity.Glitched ? null : new ComponentBuilder()
                .WithButton("🌀 Glitched?", Id(MoneyComponents.Card, "glitch", owner.UserId.ToString(), card.Id), ButtonStyle.Secondary).Build();
            var embed = DiscordHelper.GetEmbedBuilder($"#{number} {card.Name} ({owner.Name})", text);
            bool art = !string.IsNullOrEmpty(card.FilePath) && File.Exists(card.FilePath);
            if (art) embed.WithImageUrl("attachment://" + Path.GetFileName(card.FilePath));
            if (component != null)
            {
                if (art)
                {
                    using var image = File.OpenRead(card.FilePath);
                    await component.FollowupWithFileAsync(image, Path.GetFileName(card.FilePath), embed: embed.Build(), components: vote, ephemeral: true);
                }
                else await component.FollowupAsync(embed: embed.Build(), components: vote, ephemeral: true);
                return;
            }
            if (art)
            {
                using var image = File.OpenRead(card.FilePath);
                await channel.SendFileAsync(image, Path.GetFileName(card.FilePath), embed: embed.Build(), components: vote);
            }
            else await channel.SendMessageAsync(embed: embed.Build(), components: vote);
        }

        /// <summary>`.train [N] [max]`: trains card N (your strongest when there's no number) a level, or as many as your cash pays for. `.train max` alone trains the whole gang, highest level first.</summary>
        private async Task Train(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            bool max = args.Any(a => a.Equals("max", StringComparison.OrdinalIgnoreCase) || a.Equals("all", StringComparison.OrdinalIgnoreCase));
            var numbers = args.Where(a => int.TryParse(a.TrimStart('#'), out _)).ToList();
            if (args.Count > numbers.Count + (max ? 1 : 0)) throw new BadSyntaxException();
            if (max && numbers.Count == 0)
            {
                await message.Channel.SendMessageAsync(await TrainAllText(account), components: GangButtons(account, DateTime.UtcNow));
                return;
            }
            if (numbers.Count == 2 && max) throw new BadSyntaxException();
            var card = numbers.Count == 0 ? GangRules.Ordered(account.Cards).FirstOrDefault() : GangRules.At(account.Cards, int.Parse(numbers[0].TrimStart('#')));
            int? toLevel = numbers.Count == 2 ? int.Parse(numbers[1].TrimStart('#')) : null; //`.train N level`: train card N up to that level
            await message.Channel.SendMessageAsync(await TrainText(account, card, max, toLevel), components: GangButtons(account, DateTime.UtcNow));
        }

        private async Task<string> TrainText(CoinAccount account, BattlePerson card, bool max, int? toLevel = null)
        {
            if (card == null) throw new BadInputException("You don't have a gang to train. Claim a card when one drops in chat.");
            int before = card.Level;
            int levelsWanted = 1;
            if (toLevel is int target)
            {
                if (target < 1 || target > CardLevels.MaxLevel) throw new BadInputException($"Level must be between 1 and {CardLevels.MaxLevel}.");
                if (target <= card.Level) throw new BadInputException($"{card.Name} is already level {card.Level}.");
                levelsWanted = target - card.Level;
            }
            else if (max) levelsWanted = CardLevels.MaxLevel;
            var (levels, cost) = _raidService.Train(account, card, levelsWanted);
            Challenges.Note(account, ChallengeKind.TrainCard, DateTime.UtcNow, size: cost);
            await _coinService.Update();
            string next = card.Level >= CardLevels.MaxLevel ? "Max level!" : $"Next level costs {RaidService.Money(CardLevels.TrainCost(card))}.";
            return $"🏋️ {account.Name} trained **{card.Name}** {before} → **{card.Level}** ({levels} level{(levels == 1 ? "" : "s")}) for {RaidService.Money(cost)}, into the jackpot. {next}";
        }

        /// <summary>
        /// `.train max`: trains every card that isn't max level as far as your cash goes, the highest level first (ties in gang order). A card
        /// whose next level you can't pay for is skipped, since a lower one may be cheaper.
        /// </summary>
        private async Task<string> TrainAllText(CoinAccount account)
        {
            var cards = GangRules.Ordered(account.Cards).Where(c => c.Level < CardLevels.MaxLevel).OrderByDescending(c => c.Level).ToList();
            if (account.Cards.Count == 0) throw new BadInputException("You don't have a gang to train. Claim a card when one drops in chat.");
            if (cards.Count == 0) throw new BadInputException($"Every card is already max level ({CardLevels.MaxLevel}).");

            var lines = new List<string>();
            double total = 0;
            foreach (var card in cards)
            {
                int before = card.Level;
                try
                {
                    var (levels, cost) = _raidService.Train(account, card, CardLevels.MaxLevel);
                    total += cost;
                    lines.Add($"**{card.Name}** {before} → **{card.Level}** · {RaidService.Money(cost)}");
                }
                catch (BadInputException) when (lines.Count > 0 || cards.Count > 1)
                {
                    //can't pay for this card's next level; the cards after it are lower, so cheaper
                }
            }
            if (lines.Count == 0)
                throw new BadInputException($"You can't afford the next level of any card. The cheapest is {RaidService.Money(cards.Min(c => CardLevels.TrainCost(c)))} and you have {RaidService.Money(Math.Max(0, account.NetWorth))} in cash.");

            Challenges.Note(account, ChallengeKind.TrainCard, DateTime.UtcNow, size: total);
            await _coinService.Update();
            return $"🏋️ {account.Name} trained {lines.Count} card{(lines.Count == 1 ? "" : "s")} for {RaidService.Money(total)}, into the jackpot, highest level first:\n" + string.Join("\n", lines);
        }

        /// <summary>`.fuse common|rare|epic`: three of your weakest of that rarity become one card of the next.</summary>
        private async Task Fuse(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count != 1 || !GangRules.TryParseRarity(args[0], out CardRarity rarity)) throw new BadSyntaxException();
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            List<BattlePerson> used;
            BattlePerson made;
            lock (_packLock)
                (used, made) = GangRules.Fuse(account.Cards, rarity, RandomHelper.ThisThreadsRandom);
            //the new card takes the best face of the three, so it keeps a picture without another download
            var face = used.OrderByDescending(c => c.Level).FirstOrDefault(c => !string.IsNullOrEmpty(c.FilePath) && File.Exists(c.FilePath));
            if (face != null)
            {
                string path = Path.Combine(CardDirectory, $"{message.Author.Id}_{made.Id}.jpg");
                if (made.Foil && !face.Foil) //a plain face on a new foil card gets the foil sheen, off the gateway task
                {
                    byte[] plain = await File.ReadAllBytesAsync(face.FilePath);
                    await File.WriteAllBytesAsync(path, await Task.Run(() => FoilEffect.Apply(plain)));
                }
                else
                    File.Copy(face.FilePath, path, true);
                made.FilePath = path;
            }
            DeleteCardImages(used);
            await _coinService.Update();
            await message.Channel.SendMessageAsync($"🔥 {account.Name} fused {string.Join(", ", used.Select(c => c.Name))} into {made.Line()}.", allowedMentions: AllowedMentions.None);
        }

        /// <summary>`.scrap N [into M]`: card N is gone and card M (your strongest other card) gets its XP.</summary>
        private async Task Scrap(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            var words = args.Where(a => !a.Equals("into", StringComparison.OrdinalIgnoreCase) && !a.Equals("to", StringComparison.OrdinalIgnoreCase)).ToList();
            if (words.Count < 1 || words.Count > 2 || !words.All(w => int.TryParse(w.TrimStart('#'), out _))) throw new BadSyntaxException();
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            string line;
            BattlePerson scrapped;
            lock (_packLock)
            {
                scrapped = GangRules.At(account.Cards, int.Parse(words[0].TrimStart('#')));
                var into = words.Count == 2 ? GangRules.At(account.Cards, int.Parse(words[1].TrimStart('#')))
                    : GangRules.Ordered(account.Cards).FirstOrDefault(c => c != scrapped);
                if (into == null) throw new BadInputException("That's your only card, so there's nothing to give its XP to.");
                if (into == scrapped) throw new BadInputException("A card can't be scrapped into itself.");
                int xp = GangRules.ScrapXp(scrapped);
                account.Cards.Remove(scrapped);
                line = $"♻️ {account.Name} scrapped {scrapped.Name}. **{into.Name}**: {CardLevels.AddXp(into, xp)}.";
            }
            DeleteCardImages(new[] { scrapped });
            await _coinService.Update();
            await message.Channel.SendMessageAsync(line, allowedMentions: AllowedMentions.None);
        }

        /// <summary>The old `.stance`: stances are gone.</summary>
        private Task StanceGone(DiscordSocketClient client, SocketMessage message, List<string> args) =>
            message.Channel.SendMessageAsync("Stances are gone. Heists rob your property now: each place's security and your best cards defend it.");

        // ---- buttons

        private bool IsBotAdmin(ulong userId) => _adminIds.Contains(userId);

        /// <summary>A glitch vote from a button: privately says where the vote stands, and publicly when it turned the card Glitched.</summary>
        private async Task GlitchVote(SocketMessageComponent component, string[] args)
        {
            await component.DeferAsync(ephemeral: true); //answer first: the save below can take longer than Discord waits
            var owner = args.Length > 0 && ulong.TryParse(args[0], out ulong ownerId) ? _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == ownerId) : null;
            string cardId = args.Length > 1 ? args[1] : null;
            //looked up, never made: a passer-by who clicks shouldn't get an account (they can't vote without one anyway)
            CoinAccount voter = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == component.User.Id);
            bool glitched;
            BattlePerson card;
            string count;
            try
            {
                lock (_packLock)
                {
                    card = owner?.Cards.FirstOrDefault(c => c.Id == cardId);
                    glitched = GangRules.VoteGlitch(card, owner, voter, IsBotAdmin, DateTime.UtcNow);
                    count = GangRules.VoteCount(card, IsBotAdmin);
                }
            }
            catch (BadInputException ex)
            {
                await ReplyPrivately(component, ex.Message);
                return;
            }
            await _coinService.Update();
            await component.FollowupAsync(glitched ? $"🌀 Your vote made {card.Name} Glitched!" : $"🌀 Vote counted for {card.Name}: {count}.", ephemeral: true);
            if (glitched && component.Channel != null)
                await component.Channel.SendMessageAsync($"🌀 **{card.Name}** is **GLITCHED**! A bot admin confirmed it: {owner.Name}'s card is now the top rarity, power {card.Power:0}.", allowedMentions: AllowedMentions.None);
        }

        /// <summary>The most flagged cards `.glitched` lists.</summary>
        private const int MaxFlagged = 20;

        /// <summary>`.glitched`: the cards players flagged as glitched that no bot admin has confirmed yet, most votes first.</summary>
        private async Task GlitchedList(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            List<(CoinAccount Owner, BattlePerson Card, int Number, int Votes)> flagged;
            lock (_packLock)
                flagged = _coinService.GetAll().Accounts
                    .SelectMany(a => GangRules.Ordered(a.Cards).Select((c, i) => (Owner: a, Card: c, Number: i + 1, Votes: c.GlitchVoterIds.Count)))
                    .Where(f => f.Votes > 0 && f.Card.Rarity != CardRarity.Glitched)
                    .OrderByDescending(f => f.Votes).ToList();
            if (flagged.Count == 0)
            {
                await message.Channel.SendMessageAsync("🌀 No cards are waiting on a glitch check. Flag one with the 🌀 button on `.gang 3`.");
                return;
            }
            var lines = flagged.Take(MaxFlagged)
                .Select(f => $"**{f.Card.Name}** · {f.Votes} vote{(f.Votes == 1 ? "" : "s")} · `.gang {f.Owner.Name} {f.Number}`").ToList();
            if (flagged.Count > MaxFlagged) lines.Add($"…and {flagged.Count - MaxFlagged} more.");
            lines.Add("\nA bot admin's press of 🌀 on the card makes it Glitched.");
            await message.Channel.SendMessageAsync(embed: DiscordHelper.GetEmbedBuilder("🌀 Waiting on a glitch check", string.Join("\n", lines)).Build());
        }

        private MessageComponent GangButtons(CoinAccount account, DateTime now)
        {
            string owner = account.UserId.ToString();
            var builder = new ComponentBuilder();
            var strongest = GangRules.Ordered(account.Cards).FirstOrDefault();
            if (strongest != null)
            {
                bool max = strongest.Level >= CardLevels.MaxLevel;
                builder.WithButton(Trim(max ? "#1 is max level" : $"Train #1 · {RaidService.Money(CardLevels.TrainCost(strongest))}", 80), Id(MoneyComponents.Card, "train", owner), ButtonStyle.Success, disabled: max, row: 1);
                builder.WithButton("Train all max", Id(MoneyComponents.Card, "trainmax", owner), ButtonStyle.Success, disabled: account.Cards.All(c => c.Level >= CardLevels.MaxLevel), row: 1);
            }
            if (account.Cards.Count < GangRules.MaxCards)
            {
                double price = CardShop.Price(_worth.TotalWorth(account));
                builder.WithButton(Trim($"Buy a card · {RaidService.Money(price)}", 80), Id(MoneyComponents.Card, "buy", owner, Math.Ceiling(price).ToString("0")), ButtonStyle.Secondary, row: 1);
            }
            var picker = CardPickerMenu(account);
            if (picker != null) builder.WithSelectMenu(picker, 2);
            return builder.Build();
        }

        /// <summary>A menu to look at one of a player's cards (privately, for whoever picks).</summary>
        private static MessageComponent CardPicker(CoinAccount account)
        {
            var menu = CardPickerMenu(account);
            return menu == null ? null : new ComponentBuilder().WithSelectMenu(menu).Build();
        }

        private static SelectMenuBuilder CardPickerMenu(CoinAccount account)
        {
            var ordered = GangRules.Ordered(account.Cards);
            if (ordered.Count == 0) return null;
            var menu = new SelectMenuBuilder().WithCustomId(Id(MoneyComponents.Card, "view", account.UserId.ToString())).WithPlaceholder("Look at a card…");
            for (int i = 0; i < ordered.Count && i < 25; i++)
                menu.AddOption(Trim($"{i + 1}. {ordered[i].Name}", 100), ordered[i].Id, Trim($"{(ordered[i].Foil ? "Foil " : "")}{ordered[i].Rarity} · Lv {ordered[i].Level} · power {ordered[i].Power:0}", 100));
            return menu;
        }

        private async Task CardComponent(SocketMessageComponent component, string action, string[] args)
        {
            if (action == "view")
            {
                //anyone can look at anyone's cards
                var owner = args.Length > 0 && ulong.TryParse(args[0], out ulong ownerId) ? _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == ownerId) : null;
                string cardId = component.Data.Values?.FirstOrDefault();
                var ordered = GangRules.Ordered(owner?.Cards);
                int index = ordered.FindIndex(c => c.Id == cardId);
                if (index < 0)
                {
                    await ReplyPrivately(component, "That card isn't in the gang any more.");
                    return;
                }
                await component.DeferAsync(ephemeral: true);
                await ShowCard(component.Channel, owner, ordered[index], index + 1, component, component.User.Id);
                return;
            }
            if (action == "claim")
            {
                await ClaimCardDrop(component, args.Length > 0 ? args[0] : "");
                return;
            }
            if (action == "glitch")
            {
                await GlitchVote(component, args);
                return;
            }
            if (action == "tradeyes" || action == "tradeno" || action == "tradecancel")
            {
                await TradeComponent(component, action, args);
                return;
            }
            if (action == "keep" || action == "stance")
            {
                await ReplyPrivately(component, action == "keep" ? "Cards go straight into your gang now. `.gang` to see them." : "Stances are gone. Your property's security and best cards defend it now.");
                return;
            }
            if (!await IsOwner(component, args)) return;
            CoinAccount account = await _coinService.Get(component.User.Id, component.User.Username);
            switch (action)
            {
                case "pack":
                    await ReplyPrivately(component, "Packs are gone. Cards drop in chat now: the first to press Claim gets it.");
                    return;
                case "gang":
                    await component.DeferAsync(ephemeral: true);
                    await component.FollowupAsync(embed: DiscordHelper.GetEmbedBuilder("🕶️ Your gang", GangText(account, DateTime.UtcNow, true)).Build(), ephemeral: true);
                    return;
                case "train":
                case "trainmax":
                    await component.DeferAsync();
                    await component.FollowupAsync(action == "trainmax"
                        ? await TrainAllText(account)
                        : await TrainText(account, GangRules.Ordered(account.Cards).FirstOrDefault(), false), allowedMentions: AllowedMentions.None);
                    MarkActiveFromInteraction(component);
                    return;
                case "buy":
                    await component.DeferAsync(ephemeral: true);
                    double.TryParse(args.Length > 1 ? args[1] : "0", out double shown);
                    MarkActiveFromInteraction(component);
                    _ = Task.Run(() => BuyCardAndPost(component.User, component.Channel, component, shown));
                    return;
                case "guards":
                    await ReplyPrivately(component, "Guards are gone. Your property's security and your best cards defend it.");
                    return;
            }
            await ReplyPrivately(component, "That button doesn't do anything any more.");
        }
    }
}
