using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using DiscordBot.Text;
using Common.Helpers;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>
    /// `.trade @person 3 for 5 [offer 10k | ask 10k]`: a one for one card swap with optional cash from one side (<see cref="CardTrade"/>).
    /// The other player gets Accept / Decline buttons; the proposer can Cancel. Offers live in memory for <see cref="CardTrade.Lifetime"/>.
    /// </summary>
    public partial class CommandManager
    {
        private readonly ConcurrentDictionary<string, CardTradeOffer> _tradeOffers = new ConcurrentDictionary<string, CardTradeOffer>();

        private static readonly string TradeUsage = "🔁 **Card trade**: `.trade @person 3 for 5` swaps your card #3 for their card #5 if they press Accept (`.gang @person` shows their numbers). "
            + "`.trade @person 3` just gives them your card #3 (they still press Accept, and need room in their gang). "
            + "Add cash from your side with `offer 10k` or ask for some with `ask 10k`. "
            + $"Cash in a trade is taxed like a donation ({CardTrade.CashTaxRate:P0} into the jackpot). Offers last {CardTrade.Lifetime.TotalMinutes:0} minutes and you can have one open at a time.";

        public async Task TradeCommand(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            if (args.Count == 0)
            {
                await message.Channel.SendMessageAsync(TradeUsage);
                return;
            }
            var words = args.Where(a => !a.Equals("for", StringComparison.OrdinalIgnoreCase) && a != "<->" && a != "=>").ToList();
            //words: who, my card, [their card], [cash]. A word after my card that is a number is their card; with none it's a gift
            if (words.Count < 2 || words.Count > 5 || !int.TryParse(words[1].TrimStart('#'), out int myNumber))
                throw new BadSyntaxException();
            int? theirNumber = null;
            int cashAt = 2;
            if (words.Count > 2 && int.TryParse(words[2].TrimStart('#'), out int theirs0))
            {
                theirNumber = theirs0;
                cashAt = 3;
            }
            var cashWords = words.Skip(cashAt).ToList();
            if (cashWords.Count > 2) throw new BadSyntaxException();

            CoinAccount proposer = await _coinService.Get(message.Author.Id, message.Author.Username);
            CoinAccount target = FindRaidTarget(message, words[0]);
            if (target.UserId == proposer.UserId) throw new BadInputException("You can't trade with yourself.");
            EnsureNotBetting(proposer.UserId, "trading cards");

            double cash = 0;
            if (cashWords.Count > 0)
            {
                //"offer 10k" / "give 10k" / "+10k" adds cash from you; "ask 10k" / "want 10k" / "-10k" asks them for it
                string first = cashWords[0].ToLowerInvariant();
                bool adds;
                string amountText;
                if (cashWords.Count == 1 && !(first.Length > 1 && (first[0] == '+' || first[0] == '-'))) throw new BadSyntaxException();
                if (cashWords.Count == 2)
                {
                    if (first is "offer" or "give" or "pay" or "add") adds = true;
                    else if (first is "ask" or "want" or "take") adds = false;
                    else throw new BadSyntaxException();
                    amountText = cashWords[1];
                }
                else if (first.Length > 1 && (first[0] == '+' || first[0] == '-'))
                {
                    adds = first[0] == '+';
                    amountText = cashWords[0].Substring(1);
                }
                else throw new BadSyntaxException();
                var payer = adds ? proposer : target;
                if (!Money.TryParse(amountText, payer.NetWorth, out double amount))
                    throw new BadInputException("That's not an amount. `offer 10k`, `ask 10%`, `offer max`.");
                cash = adds ? amount : -amount;
            }

            CardTradeOffer offer;
            BattlePerson give, want;
            lock (_packLock)
            {
                give = GangRules.At(proposer.Cards, myNumber);
                want = null;
                if (theirNumber.HasValue)
                {
                    var theirs = GangRules.Ordered(target.Cards);
                    if (theirs.Count == 0) throw new BadInputException($"{target.Name} has no gang. `.trade @{target.Name} {myNumber}` gives them the card.");
                    if (theirNumber < 1 || theirNumber > theirs.Count)
                        throw new BadInputException($"{target.Name} has no card #{theirNumber}; they have {theirs.Count}. `.gang @{target.Name}` numbers them.");
                    want = theirs[theirNumber.Value - 1];
                }
                offer = new CardTradeOffer
                {
                    ProposerId = proposer.UserId,
                    ProposerName = proposer.Name,
                    TargetId = target.UserId,
                    TargetName = target.Name,
                    GiveCardId = give.Id,
                    WantCardId = want?.Id,
                    Cash = cash,
                    ExpiresUtc = DateTime.UtcNow + CardTrade.Lifetime,
                };
                var check = CardTrade.Verify(proposer, target, offer, DateTime.UtcNow, askedByProposer: true);
                if (!check.Ok) throw new BadInputException(check.Problem);
                //one open offer each: a new one replaces the old
                foreach (var old in _tradeOffers.Values.Where(o => o.ProposerId == proposer.UserId || o.ExpiresUtc <= DateTime.UtcNow).ToList())
                {
                    old.Done = true;
                    _tradeOffers.TryRemove(old.Id, out _);
                }
                _tradeOffers[offer.Id] = offer;
            }

            var embed = DiscordHelper.GetEmbedBuilder("🔁 Card trade",
                (want != null ? $"**{offer.ProposerName}** offers\n{give.Line()}\nfor **{offer.TargetName}**'s\n{want.Line()}"
                    : $"**{offer.ProposerName}** gives **{offer.TargetName}**\n{give.Line()}")
                + (cash != 0 ? $"\n{CardTrade.CashLine(offer)} *({CardTrade.CashTaxRate:P0} of it goes into the jackpot)*" : "")
                + $"\n\n{offer.TargetName}, press **Accept** within {CardTrade.Lifetime.TotalMinutes:0} minutes.").Build();
            await message.Channel.SendMessageAsync($"🔁 <@{target.UserId}>, {offer.ProposerName} {(want != null ? "wants to trade cards with you" : "wants to give you a card")}.", embed: embed, components: TradeButtons(offer),
                allowedMentions: new AllowedMentions { UserIds = new List<ulong> { target.UserId } });
        }

        private static MessageComponent TradeButtons(CardTradeOffer offer) => new ComponentBuilder()
            .WithButton("✅ Accept", ComponentId.Build(MoneyComponents.Card, "tradeyes", offer.Id), ButtonStyle.Success)
            .WithButton("❌ Decline", ComponentId.Build(MoneyComponents.Card, "tradeno", offer.Id), ButtonStyle.Danger)
            .WithButton("Cancel offer", ComponentId.Build(MoneyComponents.Card, "tradecancel", offer.Id), ButtonStyle.Secondary)
            .Build();

        /// <summary>Accept, Decline and Cancel on a trade offer. Only the target answers, and only the proposer cancels.</summary>
        private async Task TradeComponent(SocketMessageComponent component, string action, string[] args)
        {
            if (args.Length == 0 || !_tradeOffers.TryGetValue(args[0], out var offer) || offer.Done)
            {
                await ReplyPrivately(component, "That offer is gone.");
                return;
            }
            bool isTarget = component.User.Id == offer.TargetId;
            bool isProposer = component.User.Id == offer.ProposerId;
            if (action == "tradecancel" ? !isProposer : !isTarget)
            {
                await ReplyPrivately(component, action == "tradecancel" ? $"Only {offer.ProposerName} can cancel this offer." : $"Only {offer.TargetName} can answer this offer.");
                return;
            }

            if (action != "tradeyes")
            {
                bool closed;
                lock (_packLock)
                {
                    closed = !offer.Done;
                    offer.Done = true;
                }
                _tradeOffers.TryRemove(offer.Id, out _);
                if (!closed)
                {
                    await ReplyPrivately(component, "That offer is gone.");
                    return;
                }
                string text = action == "tradeno" ? $"❌ {offer.TargetName} declined the trade with {offer.ProposerName}." : $"Offer from {offer.ProposerName} cancelled.";
                await component.UpdateAsync(m => { m.Content = text; m.Embed = null; m.Components = new ComponentBuilder().Build(); });
                return;
            }

            await component.DeferAsync();
            try
            {
                EnsureNotBetting(offer.TargetId, "trading cards");
                if (_betManager.InitiatedBetUserIds.Contains(offer.ProposerId))
                    throw new BadInputException($"{offer.ProposerName} has a bet open. Try again when it's done.");
                CoinAccount target = await _coinService.Get(component.User.Id, component.User.Username);
                CoinAccount proposer = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == offer.ProposerId);
                string result;
                lock (_packLock)
                {
                    if (proposer == null) throw new BadInputException("That offer is gone.");
                    var check = CardTrade.Verify(proposer, target, offer, DateTime.UtcNow);
                    if (!check.Ok)
                    {
                        if (check.Fatal) { offer.Done = true; _tradeOffers.TryRemove(offer.Id, out _); }
                        throw new BadInputException(check.Problem);
                    }
                    var give = CardTrade.Gives(proposer, offer);
                    var want = CardTrade.Wants(target, offer);
                    CardTrade.Execute(_coinService.GetAll(), proposer, target, offer);
                    offer.Done = true;
                    _tradeOffers.TryRemove(offer.Id, out _);
                    result = (want != null ? $"🔁 **Trade done!** {offer.ProposerName} gave {give.Line()}\nand {offer.TargetName} gave {want.Line()}"
                        : $"🎁 **Gift accepted!** {offer.ProposerName} gave {offer.TargetName} {give.Line()}")
                        + (offer.Cash != 0 ? $"\n{CardTrade.CashLine(offer)} ({Money.Format(CardTrade.TaxOn(offer.Cash))} to the jackpot)." : "");
                }
                await _coinService.Update();
                if (offer.Cash != 0) MarkActiveFromInteraction(component); //only trades that move money count for the raffle
                try
                {
                    await component.ModifyOriginalResponseAsync(m => { m.Content = result; m.Embed = null; m.Components = new ComponentBuilder().Build(); m.AllowedMentions = AllowedMentions.None; });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Editing a finished trade message failed");
                    await component.FollowupAsync(result, allowedMentions: AllowedMentions.None);
                }
            }
            catch (BadInputException ex)
            {
                await component.FollowupAsync(ex.Message, ephemeral: true);
            }
        }
    }
}
