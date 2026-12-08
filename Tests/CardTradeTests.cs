using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using System;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    public class CardTradeTests
    {
        private static ulong _next = 9_100_000;

        private static (CoinAccounts Data, CoinAccount A, CoinAccount B, BattlePerson CardA, BattlePerson CardB) Setup(double cashA = 10_000, double cashB = 10_000)
        {
            var data = new CoinAccounts();
            var a = new CoinAccount { UserId = _next++, Name = "alice", NetWorth = cashA };
            var b = new CoinAccount { UserId = _next++, Name = "bob", NetWorth = cashB };
            var cardA = RaidTests.AverageCard(3); cardA.Name = "Alice Card";
            var cardB = RaidTests.AverageCard(5); cardB.Name = "Bob Card";
            a.Cards.Add(cardA);
            b.Cards.Add(cardB);
            data.Accounts.Add(a);
            data.Accounts.Add(b);
            return (data, a, b, cardA, cardB);
        }

        private static CardTradeOffer Offer(CoinAccount a, CoinAccount b, BattlePerson give, BattlePerson want, double cash = 0, TimeSpan? lifetime = null) => new CardTradeOffer
        {
            ProposerId = a.UserId, ProposerName = a.Name, TargetId = b.UserId, TargetName = b.Name,
            GiveCardId = give.Id, WantCardId = want.Id, Cash = cash, ExpiresUtc = DateTime.UtcNow + (lifetime ?? CardTrade.Lifetime),
        };

        [Fact]
        public void ASwap_MovesBothCards_AndKeepsGangSizes()
        {
            var (data, a, b, ca, cb) = Setup();
            var offer = Offer(a, b, ca, cb);

            Assert.True(CardTrade.Verify(a, b, offer, DateTime.UtcNow).Ok);
            CardTrade.Execute(data, a, b, offer);

            Assert.Equal(new[] { cb }, a.Cards.ToArray());
            Assert.Equal(new[] { ca }, b.Cards.ToArray());
            Assert.Equal(10_000, a.NetWorth);
            Assert.Equal(10_000, b.NetWorth);
        }

        private static CardTradeOffer Gift(CoinAccount a, CoinAccount b, BattlePerson give, double cash = 0) => new CardTradeOffer
        {
            ProposerId = a.UserId, ProposerName = a.Name, TargetId = b.UserId, TargetName = b.Name,
            GiveCardId = give.Id, WantCardId = null, Cash = cash, ExpiresUtc = DateTime.UtcNow + CardTrade.Lifetime,
        };

        [Fact]
        public void AGift_MovesOneCard_AndAsksNothingBack()
        {
            var (data, a, b, ca, cb) = Setup();
            var offer = Gift(a, b, ca);

            Assert.True(offer.IsGift);
            Assert.True(CardTrade.Verify(a, b, offer, DateTime.UtcNow).Ok);
            CardTrade.Execute(data, a, b, offer);

            Assert.Empty(a.Cards);
            Assert.Equal(2, b.Cards.Count);
            Assert.Contains(ca, b.Cards);
            Assert.Contains(cb, b.Cards);
            Assert.Equal(10_000, a.NetWorth);
            Assert.Equal(10_000, b.NetWorth);
        }

        [Fact]
        public void AGiftToAFullGang_IsRefusedAndNotFatal()
        {
            var (data, a, b, ca, _) = Setup();
            while (b.Cards.Count < GangRules.MaxCards) b.Cards.Add(RaidTests.AverageCard(1));
            var offer = Gift(a, b, ca);

            var check = CardTrade.Verify(a, b, offer, DateTime.UtcNow);
            Assert.False(check.Ok);
            Assert.False(check.Fatal); //they can fuse or scrap and accept
            Assert.Throws<DiscordBot.Exceptions.BadInputException>(() => CardTrade.Execute(data, a, b, offer));
            Assert.Contains(ca, a.Cards);
            Assert.Equal(GangRules.MaxCards, b.Cards.Count);
        }

        [Fact]
        public void ASwapIntoAFullGang_IsFine_BecauseSizesDontChange()
        {
            var (data, a, b, ca, cb) = Setup();
            while (b.Cards.Count < GangRules.MaxCards) b.Cards.Add(RaidTests.AverageCard(1));
            var offer = Offer(a, b, ca, cb);

            Assert.True(CardTrade.Verify(a, b, offer, DateTime.UtcNow).Ok);
            CardTrade.Execute(data, a, b, offer);
            Assert.Equal(GangRules.MaxCards, b.Cards.Count);
            Assert.Contains(ca, b.Cards);
            Assert.DoesNotContain(cb, b.Cards);
        }

        [Fact]
        public void SellingACard_IsAGiftWithCashAsked()
        {
            var (data, a, b, ca, _) = Setup();
            CardTrade.Execute(data, a, b, Gift(a, b, ca, cash: -1_000)); //negative: the target pays

            Assert.Contains(ca, b.Cards);
            Assert.Equal(10_000 + 800, a.NetWorth, 2);
            Assert.Equal(9_000, b.NetWorth, 2);
            Assert.Equal(200, data.JackpotPool, 2);
        }

        [Fact]
        public void CashFromTheProposer_IsTaxedIntoTheJackpot()
        {
            var (data, a, b, ca, cb) = Setup();
            CardTrade.Execute(data, a, b, Offer(a, b, ca, cb, cash: 1_000));

            Assert.Equal(9_000, a.NetWorth, 2);
            Assert.Equal(10_800, b.NetWorth, 2); //1,000 less the 20% tax
            Assert.Equal(200, data.JackpotPool, 2);
        }

        [Fact]
        public void AskingForCash_TakesItFromTheTarget()
        {
            var (data, a, b, ca, cb) = Setup();
            CardTrade.Execute(data, a, b, Offer(a, b, ca, cb, cash: -2_500));

            Assert.Equal(10_000 + 2_000, a.NetWorth, 2);
            Assert.Equal(7_500, b.NetWorth, 2);
            Assert.Equal(500, data.JackpotPool, 2);
            Assert.Equal(CardTrade.TaxOn(-2_500), 500, 2);
        }

        [Fact]
        public void CashPaysTheReceiversDebtFirst()
        {
            var (data, a, b, ca, cb) = Setup();
            b.Debt = 300;
            CardTrade.Execute(data, a, b, Offer(a, b, ca, cb, cash: 1_000));

            Assert.Equal(0, b.Debt, 2);
            Assert.Equal(10_000 + 800 - 300, b.NetWorth, 2);
        }

        [Fact]
        public void NotEnoughCash_IsRefusedAndNotFatal_AndNothingMoves()
        {
            var (data, a, b, ca, cb) = Setup(cashA: 500);
            var offer = Offer(a, b, ca, cb, cash: 1_000);

            var check = CardTrade.Verify(a, b, offer, DateTime.UtcNow);
            Assert.False(check.Ok);
            Assert.False(check.Fatal); //they could still get the cash

            Assert.Throws<DiscordBot.Exceptions.BadInputException>(() => CardTrade.Execute(data, a, b, offer));
            Assert.Equal(new[] { ca }, a.Cards.ToArray());
            Assert.Equal(new[] { cb }, b.Cards.ToArray());
            Assert.Equal(500, a.NetWorth, 2);
        }

        [Fact]
        public void ACardThatIsGone_IsFatal()
        {
            var (data, a, b, ca, cb) = Setup();
            var offer = Offer(a, b, ca, cb);
            b.Cards.Clear(); //scrapped, or traded to someone else

            var check = CardTrade.Verify(a, b, offer, DateTime.UtcNow);
            Assert.False(check.Ok);
            Assert.True(check.Fatal);
        }

        [Fact]
        public void AnExpiredOrFinishedOffer_IsFatal()
        {
            var (_, a, b, ca, cb) = Setup();
            Assert.True(CardTrade.Verify(a, b, Offer(a, b, ca, cb, lifetime: TimeSpan.FromMinutes(-1)), DateTime.UtcNow).Fatal);
            var done = Offer(a, b, ca, cb);
            done.Done = true;
            Assert.True(CardTrade.Verify(a, b, done, DateTime.UtcNow).Fatal);
        }

        [Fact]
        public void PrizeMoneyPaidOut_IsBurnedNotFedBack_AndTheRestGoesWithTheCash()
        {
            var (data, a, b, ca, cb) = Setup();
            a.PrizeMoney = 1_000; //all of it is jackpot money

            CardTrade.Execute(data, a, b, Offer(a, b, ca, cb, cash: 1_000));

            Assert.Equal(0, data.JackpotPool, 2); //the tax would have refilled the pool with its own money
            Assert.Equal(0, a.PrizeMoney, 2);
            Assert.Equal(800, b.PrizeMoney, 2);
        }
    }
}
