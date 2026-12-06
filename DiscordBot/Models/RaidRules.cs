using DiscordBot.Games.Models.Cards;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Models
{
    /// <summary>Someone who raided this player, who can be raided back once with revenge's bonus until it expires.</summary>
    public class RevengeToken
    {
        public ulong UserId { get; set; }
        public string Name { get; set; }
        public long ExpiresUtcTicks { get; set; }
        /// <summary>Half of what they took (their stake share of it): a revenge heist on someone with no property robs their stash of up to twice this.</summary>
        public double Stake { get; set; }
    }

    /// <summary>
    /// The numbers behind heists (`.raid`, <see cref="Services.RaidService"/>, <see cref="Games.Models.Heist.HeistSession"/>). A crew (each
    /// member's best rested cards) robs a player's properties room by room. Each room's chance comes from the crew's total power against the
    /// property's security plus the target's best cards (more when the crew's richest member is richer than the target). A room's loot is a few hours of
    /// that property's profit, so property earns less only as much as it gets robbed, and stocks and cash can't be robbed at all. Every member
    /// stakes half a room's loot: the stakes go to the target if the crew is caught.
    /// </summary>
    public static class RaidRules
    {
        /// <summary>How strongly a power lead turns into odds.</summary>
        public const double OddsExponent = 1.2;
        public const double MinChance = 0.05;
        public const double MaxChance = 0.95;

        public const double RevengeBonus = 0.25;
        /// <summary>The defence rises this much for each doubling of how much richer the raider is than the target...</summary>
        public const double PunchDownPerDoubling = 0.20;
        /// <summary>...up to this much, so the rich can't farm the poor.</summary>
        public const double MaxPunchDown = 1.0;

        /// <summary>Each room a crew gets through takes this many hours of that property's profit (rent or takings after the agency and upkeep).</summary>
        public const double LootHours = 6;
        /// <summary>Each member puts up this share of an average room's loot as a stake, which the owner keeps if the crew is caught.</summary>
        public const double StakeShare = 0.5;
        /// <summary>A heist member can raise their own stake up to this many times the heist's stake, for a bigger cut of the bag (shared by stake).</summary>
        public const int MaxStakeMultiple = 5;
        /// <summary>A heist's bag never holds more than this share of the target's worth.</summary>
        public const double MaxLootShare = 0.20;

        /// <summary>Heists a player can lead or join an hour.</summary>
        public const int RaidsPerHour = 3;
        public static readonly TimeSpan PairCooldown = TimeSpan.FromHours(6);
        /// <summary>A player robbed successfully can't be robbed again for this long (revenge ignores it).</summary>
        public static readonly TimeSpan PropertyProtection = TimeSpan.FromHours(16);

        //the Vault: a heist on the house, open to everyone every few hours, whose loot comes out of the jackpot
        public static readonly TimeSpan VaultMinGap = TimeSpan.FromHours(4);
        public static readonly TimeSpan VaultMaxGap = TimeSpan.FromHours(8);
        public static readonly TimeSpan VaultPlanningTime = TimeSpan.FromMinutes(10);
        public const int VaultRooms = 5;
        /// <summary>Each vault room adds this share of the jackpot to the bag.</summary>
        public const double VaultRoomJackpotShare = 0.06;
        /// <summary>A vault room's security is this plus <see cref="VaultSecurityPerMember"/> for each member, so a bigger crew isn't a sure thing.</summary>
        public const double VaultBaseSecurity = 150;
        public const double VaultSecurityPerMember = 60;
        /// <summary>Each member stakes this share of their worth, at least <see cref="VaultMinStake"/>; a caught crew's stakes go into the jackpot.</summary>
        public const double VaultStakeShare = 0.02;
        public const double VaultMinStake = 1_000;

        public static double VaultStake(double worth) => Math.Max(VaultMinStake, Math.Ceiling(Math.Max(0, worth) * VaultStakeShare));

        /// <summary>The Most Wanted (1st place) has a bounty of this share of their worth for every hour at the top...</summary>
        public const double MostWantedBountyPerHour = 0.01;
        /// <summary>...up to this share.</summary>
        public const double MostWantedMaxBounty = 0.25;

        /// <summary>The bounty on the Most Wanted after <paramref name="hoursAtTop"/> hours at the top, worth <paramref name="worth"/>.</summary>
        public static double MostWantedBounty(double hoursAtTop, double worth) =>
            Math.Floor(Math.Max(0, worth) * Math.Min(MostWantedMaxBounty, MostWantedBountyPerHour * Math.Floor(Math.Max(0, hoursAtTop))));
        public static readonly TimeSpan RevengeWindow = TimeSpan.FromHours(24);

        /// <summary>
        /// The most of a property's profit heists can take: one full loot every protection window (the target is protected after any heist
        /// gets away, and each property is at most one room), with every room getting through. <c>RaidTests</c> checks every kind still beats a bond even then.
        /// </summary>
        public static double WorstCaseDrainShare => LootHours / PropertyProtection.TotalHours;

        /// <summary>
        /// The cards' power added up. With the whole <paramref name="gang"/> they come from, each card also gets its family bonus
        /// (<see cref="GangRules.FamilyBonus"/>: 4% for each other card in the gang with its surname); without it there's no bonus.
        /// </summary>
        public static double TotalPower(IEnumerable<BattlePerson> cards, IEnumerable<BattlePerson> gang = null)
        {
            var snapshot = gang == null ? null : new List<BattlePerson>(gang); //the gang list may be changing on another thread
            return new List<BattlePerson>(cards ?? Enumerable.Empty<BattlePerson>()).Sum(c => snapshot == null ? c.Power : GangRules.PowerIn(snapshot, c));
        }

        /// <summary>The raiding crew's power: their cards added up, and revenge's bonus. Leaves out the family bonus; heists use <see cref="TotalPower"/> with the gang.</summary>
        public static double AttackPower(IEnumerable<BattlePerson> crew, bool revenge) => TotalPower(crew) * (revenge ? 1 + RevengeBonus : 1);

        /// <summary>A defence: a place's security plus the owner's best cards, then the punching-down bonus.</summary>
        public static double DefencePower(IEnumerable<BattlePerson> defenders, double security, double punchDown) =>
            (TotalPower(defenders) + security) * punchDown;

        /// <summary>How much harder the defence is because the raider is richer than the target. 1 when they aren't.</summary>
        public static double PunchDownMultiplier(double attackerWorth, double targetWorth)
        {
            if (attackerWorth <= 0 || attackerWorth <= targetWorth) return 1;
            if (targetWorth <= 0) return 1 + MaxPunchDown;
            return 1 + Math.Min(MaxPunchDown, PunchDownPerDoubling * Math.Log2(attackerWorth / targetWorth));
        }

        public static double WinChance(double attackPower, double defencePower)
        {
            double a = Math.Pow(Math.Max(1, attackPower), OddsExponent);
            double d = Math.Pow(Math.Max(1, defencePower), OddsExponent);
            return Math.Clamp(a / (a + d), MinChance, MaxChance);
        }

        /// <summary>What robbing this property takes: <see cref="LootHours"/> of its profit at today's prices, at most a fifth of the owner's worth.</summary>
        public static double Loot(PropertyKind kind, double index, double targetWorth) =>
            Math.Floor(Math.Max(0, Math.Min(PropertyCatalog.ProfitPerHour(kind, index) * LootHours, Math.Max(0, targetWorth) * MaxLootShare)));

        /// <summary>The stake for a heist whose rooms average this much loot: half of it, at least $1.</summary>
        public static double Stake(double loot) => Math.Max(1, Math.Ceiling(loot * StakeShare));
    }
}
