using DiscordBot.Exceptions;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Games.Models.Cards
{
    /// <summary>
    /// A player's gang: many cards (<see cref="MaxCards"/>), claimed from card drops in chat, fused up a rarity or scrapped for XP. A heist sends the
    /// best <see cref="CrewSize"/> cards that aren't lying low, and the best <see cref="CrewSize"/> always defend.
    /// </summary>
    public static class GangRules
    {
        public const int MaxCards = 15;
        public const int CrewSize = 3;
        /// <summary>A card that went on a raid lies low this long before it can go on another.</summary>
        public static readonly TimeSpan RestTime = TimeSpan.FromHours(1);
        /// <summary>A foil has this much more power.</summary>
        public const double FoilBonus = 0.15;

        /// <summary>Family synergy: each other card in the gang with the same surname adds this much power to a card.</summary>
        public const double FamilyBonusPerRelative = 0.04;

        /// <summary>The last word of a gang name (`Gary "Knuckles" Pemberton` is a Pemberton), or null for a name that is a single word.</summary>
        public static string Surname(BattlePerson card)
        {
            string name = card?.Name?.Trim();
            if (string.IsNullOrEmpty(name)) return null;
            int space = name.LastIndexOf(' ');
            return space < 0 ? null : name.Substring(space + 1);
        }

        /// <summary>How many cards in <paramref name="gang"/> share <paramref name="card"/>'s surname, itself included (1 when it has no relatives).</summary>
        public static int FamilySize(IEnumerable<BattlePerson> gang, BattlePerson card)
        {
            string surname = Surname(card);
            if (surname == null || gang == null) return 1;
            //a copy first (as Ordered does): a claim, fuse or scrap on another thread can change the live list while it's counted
            return Math.Max(1, new List<BattlePerson>(gang).Count(c => string.Equals(Surname(c), surname, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>The power bonus a card gets from its relatives in the gang: 4% each, with no cap (a gang of 15 holds at most 14 relatives, +56%).</summary>
        public static double FamilyBonus(IEnumerable<BattlePerson> gang, BattlePerson card) =>
            (FamilySize(gang, card) - 1) * FamilyBonusPerRelative;

        /// <summary>A card's power with its family bonus from <paramref name="gang"/>.</summary>
        public static double PowerIn(IEnumerable<BattlePerson> gang, BattlePerson card) => card.Power * (1 + FamilyBonus(gang, card));

        /// <summary>The families in a gang (two or more cards with one surname), biggest first.</summary>
        public static List<(string Surname, int Size)> Families(IEnumerable<BattlePerson> gang) =>
            new List<BattlePerson>(gang ?? Enumerable.Empty<BattlePerson>()).Where(c => Surname(c) != null)
                .GroupBy(c => Surname(c), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= 2)
                .Select(g => (g.First() is var first ? Surname(first) : g.Key, g.Count())).OrderByDescending(f => f.Item2).ThenBy(f => f.Item1).ToList();
        /// <summary>How many cards of one rarity fuse into one of the next.</summary>
        public const int FuseCount = 3;
        /// <summary>Scrapping a card gives this much XP per level it had, on top of its rarity's (<see cref="ScrapXp"/>).</summary>
        public const int ScrapXpPerLevel = 25;
        /// <summary>
        /// XP a scrapped card gives by rarity (Common, Rare, Epic, Legendary, Glitched). Kept low on purpose, so training stays the main way to level up.
        /// </summary>
        public static readonly int[] ScrapXpByRarity = { 10, 25, 60, 150, 300 };

        public static string RarityEmoji(CardRarity rarity) =>
            rarity == CardRarity.Glitched ? "🌀" : rarity == CardRarity.Legendary ? "🟨" : rarity == CardRarity.Epic ? "🟪" : rarity == CardRarity.Rare ? "🟦" : "⬜";

        /// <summary>The roster strongest first; ties in a fixed order so the numbers on `.gang` don't jump about.</summary>
        public static List<BattlePerson> Ordered(IEnumerable<BattlePerson> cards) =>
            new List<BattlePerson>(cards ?? Enumerable.Empty<BattlePerson>()).OrderByDescending(c => c.Power).ThenByDescending(c => c.Level).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();

        /// <summary>Who goes on a raid: the strongest cards that aren't lying low.</summary>
        public static List<BattlePerson> Crew(IEnumerable<BattlePerson> cards, DateTime now) =>
            Ordered(cards).Where(c => !c.IsResting(now)).Take(CrewSize).ToList();

        /// <summary>Who defends: the strongest cards, resting or not.</summary>
        public static List<BattlePerson> Defenders(IEnumerable<BattlePerson> cards) => Ordered(cards).Take(CrewSize).ToList();

        /// <summary>The card at a 1-based place in <see cref="Ordered"/>, as `.gang` numbers them.</summary>
        public static BattlePerson At(IList<BattlePerson> cards, int number)
        {
            var ordered = Ordered(cards);
            if (ordered.Count == 0) throw new BadInputException("You don't have a gang yet. Claim a card when one drops in chat.");
            if (number < 1 || number > ordered.Count) throw new BadInputException($"There's no card #{number}. You have {ordered.Count}; `.gang` numbers them.");
            return ordered[number - 1];
        }

        /// <summary>XP that scrapping this card gives another: its rarity's worth plus some for each level.</summary>
        public static int ScrapXp(BattlePerson card)
        {
            return ScrapXpByRarity[Math.Clamp((int)card.Rarity, 0, ScrapXpByRarity.Length - 1)] + ScrapXpPerLevel * card.Level;
        }

        /// <summary>
        /// Fuses the <see cref="FuseCount"/> weakest cards of <paramref name="rarity"/> into one new card of the next rarity, at the lowest
        /// level of the three (so fusing can't carry one trained card up every rarity) and foil if any of them was. Removes them from <paramref name="cards"/> and adds the new one. Returns both.
        /// </summary>
        public static (List<BattlePerson> Used, BattlePerson Made) Fuse(List<BattlePerson> cards, CardRarity rarity, Random random)
        {
            if (rarity == CardRarity.Legendary) return FuseToFoil(cards, random);
            if (rarity > CardRarity.Legendary) throw new BadInputException($"{rarity} is as good as fusing gets: there's nothing to fuse them into.");
            var used = Ordered(cards.Where(c => c.Rarity == rarity)).AsEnumerable().Reverse().Take(FuseCount).ToList();
            if (used.Count < FuseCount)
                throw new BadInputException($"Fusing takes {FuseCount} {rarity} cards and you have {used.Count}.");
            var made = BattlePerson.Pull(random);
            made.Rarity = rarity + 1;
            made.Level = used.Min(c => c.Level);
            made.Foil = used.Any(c => c.Foil);
            foreach (var card in used) cards.Remove(card);
            cards.Add(made);
            return (used, made);
        }

        /// <summary>
        /// Legendary is the top rarity, so fusing it turns <see cref="FuseCount"/> max level plain Legendary cards into one foil Legendary at level 0
        /// (the level resets, so it is a long way back up). Foil cards and cards under max level don't count.
        /// </summary>
        public static (List<BattlePerson> Used, BattlePerson Made) FuseToFoil(List<BattlePerson> cards, Random random)
        {
            var used = Ordered(cards.Where(c => c.Rarity == CardRarity.Legendary && !c.Foil && c.Level >= CardLevels.MaxLevel)).Take(FuseCount).ToList();
            if (used.Count < FuseCount)
                throw new BadInputException($"Fusing Legendaries takes {FuseCount} plain Legendary cards at max level ({CardLevels.MaxLevel}), and you have {used.Count}. The result is a foil Legendary back at level 0.");
            var made = BattlePerson.Pull(random);
            made.Rarity = CardRarity.Legendary;
            made.Level = 0;
            made.Foil = true;
            foreach (var card in used) cards.Remove(card);
            cards.Add(made);
            return (used, made);
        }

        /// <summary>Glitch votes one player can cast a day.</summary>
        public const int GlitchVotesPerDay = 5;
        /// <summary>Only players who used money this recently can vote, so a fresh alt can't.</summary>
        public static readonly TimeSpan GlitchVoterActive = TimeSpan.FromHours(24);

        /// <summary>
        /// One vote that <paramref name="card"/>'s face is glitched. Refused (<see cref="BadInputException"/>) for a repeat vote,
        /// a voter who hasn't used money in <see cref="GlitchVoterActive"/>, or one over <see cref="GlitchVotesPerDay"/> today. A vote from a bot admin
        /// (<paramref name="isAdmin"/>) makes the card <see cref="CardRarity.Glitched"/> on its own; other players' votes are only counted, as a flag for an admin
        /// (so friends and alts can't glitch a card). The owner can flag their own card the same way: their vote is only a flag too. Returns true when this vote made it Glitched.
        /// </summary>
        public static bool VoteGlitch(BattlePerson card, DiscordBot.Models.CoinAccounts.CoinAccount owner, DiscordBot.Models.CoinAccounts.CoinAccount voter, Func<ulong, bool> isAdmin, DateTime now)
        {
            if (card == null || owner == null || !owner.Cards.Contains(card)) throw new BadInputException("That card isn't in the gang any more.");
            if (card.Rarity == CardRarity.Glitched) throw new BadInputException($"{card.Name} is already Glitched.");
            if (voter == null) throw new BadInputException("Only players can vote. Use money once (any bet) and come back.");
            bool adminAgain = isAdmin(voter.UserId) && card.GlitchVoterIds.Contains(voter.UserId);
            //an admin who voted back when a vote alone wasn't enough can press again to confirm it, with no new vote used
            if (adminAgain)
            {
                card.Rarity = CardRarity.Glitched;
                return true;
            }
            if (card.GlitchVoterIds.Contains(voter.UserId)) throw new BadInputException($"You already voted {card.Name} glitched ({VoteCount(card, isAdmin)}).");
            if (now.Ticks - voter.LastActiveUtcTicks > GlitchVoterActive.Ticks)
                throw new BadInputException("Only players who've used money in the last day can vote. Go gamble something first.");
            string today = now.ToString("yyyyMMdd");
            if (voter.GlitchVoteDate != today) { voter.GlitchVoteDate = today; voter.GlitchVotesToday = 0; }
            if (voter.GlitchVotesToday >= GlitchVotesPerDay) throw new BadInputException($"You've used your {GlitchVotesPerDay} glitch votes for today.");

            voter.GlitchVotesToday++;
            card.GlitchVoterIds.Add(voter.UserId);
            if (isAdmin(voter.UserId))
            {
                card.Rarity = CardRarity.Glitched;
                return true;
            }
            return false;
        }

        /// <summary>"2 votes, waiting for a bot admin to confirm".</summary>
        public static string VoteCount(BattlePerson card, Func<ulong, bool> isAdmin)
        {
            if (card.Rarity == CardRarity.Glitched) return "Glitched";
            int votes = card.GlitchVoterIds.Count;
            return $"{votes} vote{(votes == 1 ? "" : "s")}, waiting for a bot admin to confirm";
        }

        /// <summary>Reads a rarity's name or its start ("common", "r", "epic", "glitched"); fusing refuses the ones it can't fuse.</summary>
        public static bool TryParseRarity(string word, out CardRarity rarity)
        {
            string w = (word ?? "").Trim().ToLowerInvariant().TrimEnd('s');
            foreach (CardRarity r in Enum.GetValues(typeof(CardRarity)))
                if (w.Length > 0 && r.ToString().ToLowerInvariant().StartsWith(w)) { rarity = r; return true; }
            rarity = CardRarity.Common;
            return false;
        }

        private static readonly string[] WinCries =
        {
            "SMASH.", "Should've stayed in bed.", "I didn't even warm up.", "Pay up, buttercup.", "Who's next? Anyone? Fucking anyone?",
            "Not today, bitch.", "Easiest money I ever took.", "Check your pockets, genius.", "Thanks for the donation.", "Nice wallet. It's mine now.",
            "Finders keepers, fuckwit.", "Plot twist, dickhead.", "Smoke, mirrors, your money.", "Read 'em and weep.", "The house always wins. I'm the house.",
            "Pay the man, fuckface.", "In and out. Twenty minutes, tops.", "Nobody move, nobody gets hurt.",
        };

        private static readonly string[] LoseCries =
        {
            "Lucky punch. LUCKY.", "That was a warm-up round.", "Fuck. Again.", "Who put that wall there?", "Caught. Classic me.",
            "I'd like to speak to my lawyer.", "Nobody saw that. Right?", "Run. RUN.", "Rigged. Totally rigged.", "I had a plan. It was a bad plan.",
            "Should've cashed out.", "The dice are cursed.", "Somebody call a builder.", "Getaway driver went for a kebab.",
        };

        /// <summary>A line the winning (or losing) side shouts.</summary>
        public static string Cry(bool won, Random random)
        {
            var lines = won ? WinCries : LoseCries;
            return lines[random.Next(lines.Length)];
        }
    }
}
