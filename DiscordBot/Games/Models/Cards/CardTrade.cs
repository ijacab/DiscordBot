using DiscordBot.Models;
using System;
using System.Linq;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Models.Cards
{
    /// <summary>One open offer: <c>.trade @them 3 for 5 offer 10k</c>. Lives in memory until it is answered or runs out.</summary>
    public sealed class CardTradeOffer
    {
        public string Id { get; init; } = Guid.NewGuid().ToString("N").Substring(0, 10);
        public ulong ProposerId { get; init; }
        public string ProposerName { get; init; }
        public ulong TargetId { get; init; }
        public string TargetName { get; init; }
        /// <summary>The proposer's card, by id: numbers move when a gang changes.</summary>
        public string GiveCardId { get; init; }
        /// <summary>The target's card, by id. Null for a gift: the target gives nothing back.</summary>
        public string WantCardId { get; init; }
        public bool IsGift => WantCardId == null;
        /// <summary>Cash on top. Positive: the proposer pays it. Negative: the target pays it (the proposer asks for it). Zero: a plain swap.</summary>
        public double Cash { get; init; }
        public DateTime ExpiresUtc { get; init; }
        /// <summary>Answered, cancelled or replaced. Set under the card lock so two clicks can't both go through.</summary>
        public bool Done { get; set; }
    }

    /// <summary>
    /// Card trading rules: a one for one swap or a gift of one card, with cash from one side if they like. A swap keeps both gangs' sizes; a gift needs room in the receiver's gang.
    /// Cash is taxed like a donation (<see cref="CashTaxRate"/> into the jackpot), so a trade can't move money around tax free.
    /// </summary>
    public static class CardTrade
    {
        /// <summary>How long an offer can be accepted.</summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
        /// <summary>Share of the cash in a trade that goes into the jackpot (the same as the donation tax); the other side gets the rest.</summary>
        public const double CashTaxRate = DiscordBot.Managers.CommandManager.DonationTax;

        /// <summary>The tax on a trade's cash, to the cent.</summary>
        public static double TaxOn(double cash) => Math.Round(Math.Abs(cash) * CashTaxRate, 2);

        public readonly struct Check
        {
            public Check(string problem, bool fatal) { Problem = problem; Fatal = fatal; }
            /// <summary>Null when the trade can go ahead.</summary>
            public string Problem { get; }
            /// <summary>The offer can never go through now (a card is gone), so it is closed rather than left open.</summary>
            public bool Fatal { get; }
            public bool Ok => Problem == null;
        }

        /// <summary>The proposer's card the offer names, or null when it isn't in their gang (any more).</summary>
        public static BattlePerson Gives(CoinAccount proposer, CardTradeOffer offer) => proposer.Cards.FirstOrDefault(c => c.Id == offer.GiveCardId);

        /// <summary>The target's card the offer names, or null (also null for a gift, which names none).</summary>
        public static BattlePerson Wants(CoinAccount target, CardTradeOffer offer) => offer.IsGift ? null : target.Cards.FirstOrDefault(c => c.Id == offer.WantCardId);

        /// <summary>Whether the trade can happen right now. Call it under the card lock, with up to date accounts.</summary>
        public static Check Verify(CoinAccount proposer, CoinAccount target, CardTradeOffer offer, DateTime now, bool askedByProposer = false)
        {
            if (offer.Done) return new Check("That offer is gone.", true);
            if (now >= offer.ExpiresUtc) return new Check("That offer ran out. Ask again with `.trade`.", true);
            if (proposer.UserId == target.UserId) return new Check("You can't trade with yourself.", true);
            if (Gives(proposer, offer) == null) return new Check($"{proposer.Name} doesn't have that card any more.", true);
            if (!offer.IsGift && Wants(target, offer) == null) return new Check($"{target.Name} doesn't have that card any more.", true);
            //a gift adds a card to their gang, so it needs room (a swap keeps both sizes)
            if (offer.IsGift && target.Cards.Count >= GangRules.MaxCards)
                return new Check($"{target.Name}'s gang is full ({GangRules.MaxCards} cards). They need to fuse or scrap first.", false);
            if (offer.Cash > 0 && proposer.NetWorth < offer.Cash)
                return new Check($"{proposer.Name} doesn't have {Money.Format(offer.Cash)} any more.", false);
            if (offer.Cash < 0 && target.NetWorth < -offer.Cash)
                return new Check(askedByProposer ? $"{target.Name} doesn't have {Money.Format(-offer.Cash)}." : $"You need {Money.Format(-offer.Cash)} in cash for this one.", false);
            return new Check(null, false);
        }

        /// <summary>
        /// Moves the cards and the cash. Cash comes out of the payer first, so a refusal there leaves the cards alone; the tax goes to the
        /// jackpot (prize money paid out of it is burned instead, and what is left of it goes with the cash, as with a donation).
        /// </summary>
        public static void Execute(CoinAccounts data, CoinAccount proposer, CoinAccount target, CardTradeOffer offer)
        {
            var give = Gives(proposer, offer);
            var want = Wants(target, offer);
            if (give == null || (!offer.IsGift && want == null)) throw new DiscordBot.Exceptions.BadInputException("A card in this trade is gone.");
            if (offer.IsGift && target.Cards.Count >= GangRules.MaxCards) throw new DiscordBot.Exceptions.BadInputException($"{target.Name}'s gang is full.");

            if (offer.Cash != 0)
            {
                var payer = offer.Cash > 0 ? proposer : target;
                var receiver = offer.Cash > 0 ? target : proposer;
                double amount = Math.Abs(offer.Cash);
                Money.Debit(payer, amount, $"{payer.Name} doesn't have {Money.Format(amount)}.");
                double tax = TaxOn(amount);
                double received = amount - tax;
                double prizeShare = Math.Min(payer.PrizeMoney, amount) / amount;
                data.AddToJackpot(tax, payer, spent: amount);
                receiver.PrizeMoney += received * prizeShare;
                Money.Credit(data, receiver, received);
            }

            proposer.Cards.Remove(give);
            target.Cards.Add(give);
            if (want != null)
            {
                target.Cards.Remove(want);
                proposer.Cards.Add(want);
            }
        }

        /// <summary>Who adds cash, for the offer message and the result. Empty for a plain swap.</summary>
        public static string CashLine(CardTradeOffer offer) =>
            offer.Cash > 0 ? $"💵 **{offer.ProposerName}** adds {Money.Format(offer.Cash)}"
            : offer.Cash < 0 ? $"💵 **{offer.TargetName}** adds {Money.Format(-offer.Cash)}"
            : "";
    }
}
