using Common.Services;
using DiscordBot;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static DiscordBot.Models.CoinAccounts;

namespace Tests
{
    /// <summary>Raids: crews robbing property. The odds, the money (conserved), the limits, revenge, and that property still pays.</summary>
    public class RaidTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>A plain card at a level.</summary>
        public static BattlePerson AverageCard(int level, CardRarity rarity = CardRarity.Common, bool foil = false) => new BattlePerson
        {
            Name = $"card{level}",
            Level = level,
            Rarity = rarity,
            Foil = foil,
        };

        private static List<BattlePerson> Gang(int count, int level = 0) => Enumerable.Range(0, count).Select(_ => AverageCard(level)).ToList();

        private sealed class FixedRandom : Random
        {
            private readonly double[] _values;
            private int _next;
            public FixedRandom(params double[] values) { _values = values; }
            public override double NextDouble() => _values[Math.Min(_next++, _values.Length - 1)];
        }

        /// <summary>
        /// A raider with three level 0 cards and a target with three and a house, worth their cash plus property at the base index,
        /// and a raid service rolling <paramref name="rolls"/> (0 is a d100 of 100, 0.99 a 1).
        /// </summary>
        private static (CoinService Coins, RaidService Raids, CoinAccount A, CoinAccount B, PropertyHolding House) Setup(double aCash, double bCash, params double[] rolls)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            coins.GetAll().Accounts.Clear();
            coins.GetAll().PropertyIndex = 1.0;
            var a = new CoinAccount { UserId = 1, Name = "raider", NetWorth = aCash, Cards = Gang(3) };
            var b = new CoinAccount { UserId = 2, Name = "target", NetWorth = bCash, Cards = Gang(3) };
            var house = new PropertyHolding { Kind = PropertyKind.House };
            b.Properties.Add(house);
            coins.GetAll().Accounts.Add(a);
            coins.GetAll().Accounts.Add(b);
            var raids = new RaidService(coins, Worth, new FixedRandom(rolls.Length == 0 ? new[] { 0.5 } : rolls));
            return (coins, raids, a, b, house);
        }

        private static double Worth(CoinAccount x) => x.NetWorth - x.Debt + x.Properties.Sum(p => PropertyCatalog.SaleValue(p.Kind, 1.0));

        private static double Total(CoinService coins) => coins.GetAll().Accounts.Sum(x => x.NetWorth - x.Debt + x.Bounty);

        [Fact]
        public void Odds_ComeFromTheCrewAgainstSecurityPlusTheGang()
        {
            var crew = Gang(3, 10);
            double even = RaidRules.WinChance(RaidRules.AttackPower(crew, false), RaidRules.DefencePower(Gang(3, 10), 0, false, 1));
            Assert.Equal(0.5, even, 6);

            double house = RaidRules.WinChance(RaidRules.AttackPower(crew, false), RaidRules.DefencePower(Gang(3, 10), PropertyCatalog.TypeOf(PropertyKind.House).Security, false, 1));
            double penthouse = RaidRules.WinChance(RaidRules.AttackPower(crew, false), RaidRules.DefencePower(Gang(3, 10), PropertyCatalog.TypeOf(PropertyKind.Penthouse).Security, false, 1));
            double guarded = RaidRules.WinChance(RaidRules.AttackPower(crew, false), RaidRules.DefencePower(Gang(3, 10), PropertyCatalog.TypeOf(PropertyKind.House).Security, true, 1));
            Assert.True(house < even);
            Assert.True(penthouse < house);
            Assert.True(guarded < house);

            //a bigger, stronger crew does better, and an undefended food truck is easy
            Assert.True(RaidRules.WinChance(RaidRules.AttackPower(Gang(3, 30), false), RaidRules.DefencePower(Gang(3, 0), 60, false, 1)) > 0.6);
            Assert.InRange(RaidRules.WinChance(RaidRules.AttackPower(Gang(1, 0), false), RaidRules.DefencePower(new List<BattlePerson>(), PropertyCatalog.TypeOf(PropertyKind.FoodTruck).Security, false, 1)), 0.6, 0.8);
            Assert.Equal(RaidRules.MaxChance, RaidRules.WinChance(10_000, 1));
            Assert.Equal(RaidRules.MinChance, RaidRules.WinChance(1, 10_000));
        }

        [Fact]
        public void Foils_AndRarity_AddPower()
        {
            Assert.Equal(AverageCard(5).Power * (1 + GangRules.FoilBonus), AverageCard(5, foil: true).Power, 6);
            Assert.True(AverageCard(0, CardRarity.Legendary).Power > AverageCard(0, CardRarity.Epic).Power);
            Assert.Equal(AverageCard(3).Power * 3, RaidRules.TotalPower(Gang(3, 3)), 6);
        }

        [Fact]
        public void PunchingDown_IsHarder_AndPunchingUpIsnt()
        {
            Assert.Equal(1, RaidRules.PunchDownMultiplier(100, 1_000));
            Assert.Equal(1, RaidRules.PunchDownMultiplier(1_000, 1_000));
            Assert.Equal(1.2, RaidRules.PunchDownMultiplier(2_000, 1_000), 6);
            Assert.Equal(1 + RaidRules.MaxPunchDown, RaidRules.PunchDownMultiplier(1e12, 1_000));
            Assert.Equal(1 + RaidRules.MaxPunchDown, RaidRules.PunchDownMultiplier(1_000, 0));
        }

        [Fact]
        public void Loot_IsHoursOfProfit_CappedAtAFifthOfTheirWorth_AndTheStakeIsHalf()
        {
            double profit = PropertyCatalog.ProfitPerHour(PropertyKind.Mansion, 1.0);
            Assert.Equal(Math.Floor(profit * RaidRules.LootHours), RaidRules.Loot(PropertyKind.Mansion, 1.0, 1e9));
            Assert.Equal(1_000, RaidRules.Loot(PropertyKind.Mansion, 1.0, 5_000));
            Assert.Equal(0, RaidRules.Loot(PropertyKind.Mansion, 1.0, -5_000));
            Assert.Equal(500, RaidRules.Stake(1_000));
            Assert.Equal(1, RaidRules.Stake(0));
        }

        [Fact]
        public void EveryKind_StillBeatsABond_EvenRobbedAsOftenAsPossible()
        {
            //the worst case: one loot every protection window, every raid getting through and no failed stakes coming back
            foreach (var type in PropertyCatalog.Buyable)
            {
                double price = PropertyCatalog.Price(type.Kind, 1.0);
                double left = PropertyCatalog.ProfitPerHour(type.Kind, 1.0) * (1 - RaidRules.WorstCaseDrainShare) / price;
                Assert.True(left >= Stock.BondGrowthPerHour, $"{type.Name} keeps {left:P3} an hour");
            }
        }

        /// <summary>All the XP a card has earned, counting its levels.</summary>
        private static int TotalXp(BattlePerson card) => Enumerable.Range(0, card.Level).Sum(CardLevels.XpToNext) + card.Xp;

        [Fact]
        public void Guards_CostTwoPercentIntoTheJackpot_AndBookUpTo24HoursAhead()
        {
            var (coins, raids, a, _, _) = Setup(100_000, 100_000);
            double jackpot = coins.JackpotPool;
            Assert.Equal(2_000, raids.HireGuards(a, Now));
            Assert.Equal(98_000, a.NetWorth);
            Assert.Equal(jackpot + 2_000, coins.JackpotPool, 6);
            Assert.Equal(Now.AddHours(6).Ticks, a.GuardsUntilUtcTicks);
            raids.HireGuards(a, Now);
            raids.HireGuards(a, Now);
            raids.HireGuards(a, Now);
            Assert.Equal(Now.AddHours(24).Ticks, a.GuardsUntilUtcTicks);
            Assert.Throws<BadInputException>(() => raids.HireGuards(a, Now));
        }
    }
}
