using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using DiscordBot.Services;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Gangs: old saves moving into the roster, packs, the crew and defenders, fusing and scrapping.</summary>
    public class GangTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void OldSaves_MoveTheirOneCardIntoTheGang_AndKeepItsLevel()
        {
            string json = "{\"Accounts\":[{\"UserId\":5,\"Name\":\"old\",\"RaidStance\":2,\"RaidProtectedUntilUtcTicks\":5," +
                "\"BattlePerson\":{\"Name\":\"Gary\",\"Level\":12,\"Xp\":7,\"Rarity\":2,\"Ability\":4,\"Foil\":true}}]," +
                "\"CarriedCards\":{\"9\":{\"Name\":\"Kept\",\"Rarity\":3}},\"CarriedGangs\":{\"8\":[{\"Name\":\"Old\"}]}}";
            var data = JsonConvert.DeserializeObject<CoinAccounts>(json);
            var account = data.Accounts.Single();
            var card = Assert.Single(account.Cards);
            Assert.Equal("Gary", card.Name);
            Assert.Equal(12, card.Level);
            Assert.Equal(CardRarity.Epic, card.Rarity);
            Assert.False(string.IsNullOrEmpty(card.Id));
            Assert.Null(account.LegacyCard);

            //and they save in the new shape only, and load back the same
            string saved = JsonConvert.SerializeObject(data);
            Assert.DoesNotContain("\"BattlePerson\"", saved);
            Assert.DoesNotContain("CarriedCards", saved); //gangs kept from an old season are dropped: a new season starts with no cards
            Assert.DoesNotContain("CarriedGangs", saved);
            Assert.DoesNotContain("Kept", saved);
            var again = JsonConvert.DeserializeObject<CoinAccounts>(saved);
            Assert.Equal(card.Id, Assert.Single(again.Accounts.Single().Cards).Id);
        }

        [Fact]
        public void Kingpin_DoublesTheLegendaryChance()
        {
            var random = new Random(7);
            int plain = Enumerable.Range(0, 20_000).Count(_ => CardTraits.RollRarity(random) == CardRarity.Legendary);
            int boosted = Enumerable.Range(0, 20_000).Count(_ => CardTraits.RollRarity(random, 2) == CardRarity.Legendary);
            Assert.InRange(plain / 20_000.0, 0.025, 0.035);
            Assert.InRange(boosted / 20_000.0, 0.05, 0.07);
        }

        [Fact]
        public void TheCrew_IsTheBestRestedCards_AndEveryoneBestDefends()
        {
            var cards = new List<BattlePerson>
            {
                RaidTests.AverageCard(1), RaidTests.AverageCard(30), RaidTests.AverageCard(20), RaidTests.AverageCard(10), RaidTests.AverageCard(5),
            };
            cards[1].RestedUntilUtcTicks = Now.AddMinutes(30).Ticks;
            Assert.Equal(new[] { 20, 10, 5 }, GangRules.Crew(cards, Now).Select(c => c.Level));
            Assert.Equal(new[] { 30, 20, 10 }, GangRules.Defenders(cards).Select(c => c.Level));
            Assert.Equal(30, GangRules.At(cards, 1).Level);
            Assert.Throws<BadInputException>(() => GangRules.At(cards, 6));
        }

        [Fact]
        public void Fuse_TurnsThreeWeakestIntoOneOfTheNextRarity()
        {
            var cards = new List<BattlePerson>
            {
                RaidTests.AverageCard(9), RaidTests.AverageCard(2), RaidTests.AverageCard(4, foil: true), RaidTests.AverageCard(1), RaidTests.AverageCard(0, CardRarity.Rare),
            };
            var (used, made) = GangRules.Fuse(cards, CardRarity.Common, new Random(1));
            Assert.Equal(new[] { 1, 2, 4 }, used.Select(c => c.Level).OrderBy(l => l));
            Assert.Equal(CardRarity.Rare, made.Rarity);
            Assert.Equal(1, made.Level); //the lowest of the three, so fusing can't carry a trained card up
            Assert.True(made.Foil);
            Assert.Equal(3, cards.Count);
            Assert.Contains(made, cards);

            Assert.Throws<BadInputException>(() => GangRules.Fuse(cards, CardRarity.Common, new Random(1))); //only one common left
            Assert.Throws<BadInputException>(() => GangRules.Fuse(cards, CardRarity.Legendary, new Random(1)));
        }

        [Fact]
        public void Scrap_GivesRarityXpPlusSomeForLevels()
        {
            Assert.Equal(GangRules.ScrapXpByRarity[0], GangRules.ScrapXp(RaidTests.AverageCard(0)));
            Assert.Equal(GangRules.ScrapXpByRarity[3] + 10 * GangRules.ScrapXpPerLevel, GangRules.ScrapXp(RaidTests.AverageCard(10, CardRarity.Legendary)));
        }

        [Fact]
        public void TryParseRarity_ReadsWordsAndPlurals()
        {
            Assert.True(GangRules.TryParseRarity("commons", out var common));
            Assert.Equal(CardRarity.Common, common);
            Assert.True(GangRules.TryParseRarity("e", out var epic));
            Assert.Equal(CardRarity.Epic, epic);
            Assert.False(GangRules.TryParseRarity("shiny", out _));
        }

        [Fact]
        public void FusingLegendaries_NeedsMaxLevelPlainOnes_AndMakesAFoilAtLevelZero()
        {
            var max = CardLevels.MaxLevel;
            BattlePerson L(int level, bool foil = false) => RaidTests.AverageCard(level, CardRarity.Legendary, foil);
            var cards = new List<BattlePerson> { L(max), L(max), L(max - 1), L(max, foil: true), L(0) };
            Assert.Throws<BadInputException>(() => GangRules.Fuse(cards, CardRarity.Legendary, new Random(1))); //only two plain ones at max
            Assert.Equal(5, cards.Count);

            cards.Add(L(max));
            var (used, made) = GangRules.Fuse(cards, CardRarity.Legendary, new Random(1));
            Assert.Equal(3, used.Count);
            Assert.All(used, c => Assert.True(c.Level >= max && !c.Foil));
            Assert.Equal(CardRarity.Legendary, made.Rarity);
            Assert.True(made.Foil);
            Assert.Equal(0, made.Level);
            Assert.Equal(4, cards.Count); //6 cards, 3 fused into 1
            Assert.Contains(made, cards);
        }

        [Fact]
        public void Glitched_IsTheStrongest_AndCantBeRolledOrFused()
        {
            Assert.True(RaidTests.AverageCard(0, CardRarity.Glitched).Power > RaidTests.AverageCard(0, CardRarity.Legendary).Power);
            var random = new Random(5);
            Assert.DoesNotContain(Enumerable.Range(0, 20_000).Select(_ => CardTraits.RollRarity(random, 2)), r => r == CardRarity.Glitched);
            var cards = Enumerable.Range(0, 3).Select(_ => RaidTests.AverageCard(0, CardRarity.Legendary)).ToList();
            Assert.Throws<BadInputException>(() => GangRules.Fuse(cards, CardRarity.Legendary, random));
            Assert.True(GangRules.ScrapXp(RaidTests.AverageCard(0, CardRarity.Glitched)) > GangRules.ScrapXp(RaidTests.AverageCard(0, CardRarity.Legendary)));
        }

        private static CoinAccount Player(ulong id) => new CoinAccount { UserId = id, Name = $"p{id}", LastActiveUtcTicks = Now.AddHours(-1).Ticks };

        [Fact]
        public void GlitchVotes_FromPlayersOnlyCount_OneBotAdminVoteMakesItGlitched()
        {
            var owner = Player(1);
            var card = RaidTests.AverageCard(4);
            owner.Cards.Add(card);
            bool IsAdmin(ulong id) => id == 99;

            Assert.False(GangRules.VoteGlitch(card, owner, owner, IsAdmin, Now)); //the owner can flag their own card, but it's only a flag
            Assert.Equal(CardRarity.Common, card.Rarity);
            Assert.Throws<BadInputException>(() => GangRules.VoteGlitch(card, owner, owner, IsAdmin, Now)); //once each, owner included
            Assert.False(GangRules.VoteGlitch(card, owner, Player(2), IsAdmin, Now));
            var three = Player(3);
            Assert.False(GangRules.VoteGlitch(card, owner, three, IsAdmin, Now));
            Assert.Throws<BadInputException>(() => GangRules.VoteGlitch(card, owner, three, IsAdmin, Now)); //once each
            var idle = Player(5);
            idle.LastActiveUtcTicks = Now.AddDays(-3).Ticks;
            Assert.Throws<BadInputException>(() => GangRules.VoteGlitch(card, owner, idle, IsAdmin, Now)); //not active
            Assert.False(GangRules.VoteGlitch(card, owner, Player(4), IsAdmin, Now)); //any number of players, no admin: still not
            Assert.Contains("waiting for a bot admin", GangRules.VoteCount(card, IsAdmin));
            Assert.Equal(CardRarity.Common, card.Rarity);

            Assert.True(GangRules.VoteGlitch(card, owner, Player(99), IsAdmin, Now)); //the admin alone confirms
            Assert.Equal(CardRarity.Glitched, card.Rarity);
            Assert.Equal(4, card.Level);
            Assert.Throws<BadInputException>(() => GangRules.VoteGlitch(card, owner, Player(6), IsAdmin, Now)); //already Glitched
        }

        [Fact]
        public void AnAdmin_FirstVoteAloneMakesItGlitched_EvenOnTheirOwnCard()
        {
            bool IsAdmin(ulong id) => id == 99;
            var owner = Player(1);
            var card = RaidTests.AverageCard(0);
            owner.Cards.Add(card);
            Assert.True(GangRules.VoteGlitch(card, owner, Player(99), IsAdmin, Now));
            Assert.Equal(CardRarity.Glitched, card.Rarity);

            var admin = Player(99);
            var own = RaidTests.AverageCard(0);
            admin.Cards.Add(own);
            Assert.True(GangRules.VoteGlitch(own, admin, admin, IsAdmin, Now));
            Assert.Equal(CardRarity.Glitched, own.Rarity);
        }

        [Fact]
        public void AnAdmin_WhoVotedBeforeTheRuleChanged_CanPressAgainToConfirm()
        {
            bool IsAdmin(ulong id) => id == 99;
            var owner = Player(1);
            var card = RaidTests.AverageCard(0);
            owner.Cards.Add(card);
            card.GlitchVoterIds.Add(99); //an old vote that wasn't enough
            var admin = Player(99);
            Assert.True(GangRules.VoteGlitch(card, owner, admin, IsAdmin, Now));
            Assert.Equal(CardRarity.Glitched, card.Rarity);
            Assert.Equal(0, admin.GlitchVotesToday);
        }

        [Fact]
        public void CardShop_PriceIsAShareOfWorth_WithAFloor()
        {
            Assert.Equal(CardShop.MinPrice, CardShop.Price(0));
            Assert.Equal(CardShop.MinPrice, CardShop.Price(-50_000));
            Assert.Equal(CardShop.MinPrice, CardShop.Price(50_000));
            Assert.Equal(500_000, CardShop.Price(10_000_000), 2);
            Assert.Equal(CardShop.MinPrice * 2, CardShop.Price(2 * CardShop.MinPrice / CardShop.PriceShare), 2);
        }

        [Fact]
        public void CardShop_RefusesAFullGangOrTooLittleCash()
        {
            var rich = new CoinAccount { UserId = 1, NetWorth = 1_000_000 };
            Assert.Null(CardShop.Refusal(rich, 50_000));
            Assert.Contains("costs", CardShop.Refusal(rich, 2_000_000));
            for (int i = 0; i < GangRules.MaxCards; i++) rich.Cards.Add(RaidTests.AverageCard(0));
            Assert.Contains("full", CardShop.Refusal(rich, 50_000));
        }

        [Fact]
        public void CardDrops_RollRarerThanBoughtCards_AndBothKeepTheirOdds()
        {
            var random = new Random(11);
            const int n = 200_000;
            double Share(bool drop, Func<CardRarity, bool> pick) => Enumerable.Range(0, n).Count(_ => pick(CardTraits.RollRarity(random, 1, drop))) / (double)n;
            Assert.InRange(Share(false, r => r == CardRarity.Legendary), 0.027, 0.033);
            Assert.InRange(Share(false, r => r == CardRarity.Common), 0.59, 0.61);
            Assert.InRange(Share(true, r => r == CardRarity.Legendary), 0.037, 0.043);
            Assert.InRange(Share(true, r => r == CardRarity.Epic), 0.133, 0.147);
            Assert.InRange(Share(true, r => r == CardRarity.Rare), 0.26, 0.28);
            Assert.InRange(Share(true, r => r == CardRarity.Common), 0.54, 0.56);
            //only slightly better: no more than a common's worth of shift
            Assert.True(Share(true, r => r != CardRarity.Common) < Share(false, r => r != CardRarity.Common) + 0.07);
        }

        private static BattlePerson Named(string name, int level = 0) { var c = RaidTests.AverageCard(level); c.Name = name; return c; }

        [Fact]
        public void FamilySynergy_FourPercentPerRelative_NoCap_AndOnlyWithASurname()
        {
            var a = Named("Gary \"Knuckles\" Pemberton");
            var gang = new List<BattlePerson> { a, Named("Brenda \"Tiny\" pemberton"), Named("Dave \"Sticky\" Okafor") };
            Assert.Equal("Pemberton", GangRules.Surname(a));
            Assert.Equal(2, GangRules.FamilySize(gang, a));
            Assert.Equal(0.04, GangRules.FamilyBonus(gang, a), 6);
            Assert.Equal(0, GangRules.FamilyBonus(gang, gang[2]), 6);
            Assert.Equal(a.Power * 1.04, GangRules.PowerIn(gang, a), 6);

            var big = Enumerable.Range(0, 9).Select(_ => Named("X \"Y\" Pickles")).ToList();
            Assert.Equal(8 * GangRules.FamilyBonusPerRelative, GangRules.FamilyBonus(big, big[0]), 6); //no cap

            //a one-word name has no surname, so cards named alike by tests or old saves aren't a family
            var plain = new List<BattlePerson> { Named("card1"), Named("card1") };
            Assert.Null(GangRules.Surname(plain[0]));
            Assert.Equal(0, GangRules.FamilyBonus(plain, plain[0]));

            var family = GangRules.Families(gang);
            Assert.Single(family);
            Assert.Equal(("Pemberton", 2), family[0]);
        }

        [Fact]
        public void TotalPower_UsesTheFamilyBonusOnlyWhenGivenTheGang()
        {
            var a = Named("A \"B\" Hargreaves");
            var b = Named("C \"D\" Hargreaves");
            var c = Named("E \"F\" Hargreaves");
            var gang = new List<BattlePerson> { a, b, c };
            double plain = RaidRules.TotalPower(gang);
            Assert.Equal(plain, a.Power + b.Power + c.Power, 6);
            Assert.Equal(plain * 1.08, RaidRules.TotalPower(gang, gang), 6); //each has 2 relatives
            Assert.Equal(a.Power * 1.08, RaidRules.TotalPower(new[] { a }, gang), 6); //a crew of one still gets the whole gang's family
        }

        [Fact]
        public void GlitchVotes_AreCappedPerDay()
        {
            var voter = Player(2);
            for (int i = 0; i < GangRules.GlitchVotesPerDay; i++)
            {
                var owner = Player(10 + (ulong)i);
                owner.Cards.Add(RaidTests.AverageCard(0));
                GangRules.VoteGlitch(owner.Cards[0], owner, voter, _ => false, Now);
            }
            var last = Player(50);
            last.Cards.Add(RaidTests.AverageCard(0));
            Assert.Throws<BadInputException>(() => GangRules.VoteGlitch(last.Cards[0], last, voter, _ => false, Now));
            GangRules.VoteGlitch(last.Cards[0], last, voter, _ => false, Now.AddDays(1).AddHours(-1).Date.AddHours(1)); //a new day
        }

        [Fact]
        public void TheGangPicture_DrawsAFullGangNumbered()
        {
            var cards = Enumerable.Range(0, GangRules.MaxCards).Select(i => RaidTests.AverageCard(i, (CardRarity)(i % 5), foil: i % 4 == 0)).ToList();
            using var picture = RaidRenderer.RenderGrid(cards, 5, numbered: true);
            using var image = SixLabors.ImageSharp.Image.Load(picture);
            Assert.True(image.Width < 900 && image.Height < 800);
            using var one = RaidRenderer.RenderGrid(cards.Take(1).ToList(), 5, numbered: true);
            Assert.True(one.Length > 0);
        }
    }
}
