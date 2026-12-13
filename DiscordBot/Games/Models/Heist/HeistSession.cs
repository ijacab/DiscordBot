using DiscordBot.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Games.Models.Heist
{
    public enum HeistStage
    {
        /// <summary>The crew is being put together: others can join, the leader breaks in when ready.</summary>
        Planning,
        /// <summary>A room was cleared: the leader grabs the bag and runs, or goes deeper.</summary>
        Deciding,
        /// <summary>The crew got out with the bag: each member chooses in private to split it or to betray the others.</summary>
        Getaway,
        Done
    }

    public enum HeistEnd
    {
        None,
        /// <summary>A room's roll failed: the bag is dropped and every stake goes to the target.</summary>
        Caught,
        /// <summary>Got away and the bag was shared by stake (evenly in the Vault; a solo heist always ends this way).</summary>
        Escaped,
        /// <summary>One member betrayed the rest and took the whole bag.</summary>
        Betrayed,
        /// <summary>Two or more betrayed: they fought over the bag and dropped it, so nobody got anything.</summary>
        Fought,
        /// <summary>The leader called it off before breaking in. Nothing changed hands.</summary>
        CalledOff
    }

    public sealed class HeistMember
    {
        public ulong UserId { get; set; }
        public string Name { get; set; }
        /// <summary>Their crew's power (their best rested cards) when they joined.</summary>
        public double Power { get; set; }
        /// <summary>The card ids of their crew, rested once the heist breaks in.</summary>
        public List<string> CrewCardIds { get; set; } = new List<string>();
        /// <summary>The crew's lead card, for the picture.</summary>
        public string LeadCardId { get; set; }
        /// <summary>What they put up (lost if the crew is caught). 0 means the heist's <see cref="HeistSession.Stake"/>; a heist member can raise it up to
        /// <see cref="RaidRules.MaxStakeMultiple"/> times that for a bigger cut (<see cref="HeistSession.Shares"/>); in the Vault it's a share of their worth.</summary>
        public double Stake { get; set; }
        /// <summary>Their choice at the getaway: null while undecided (counts as splitting).</summary>
        public bool? Betrays { get; set; }
    }

    /// <summary>One of the target's properties (or their stash, or a vault room) the crew has to get through.</summary>
    public sealed class HeistRoom
    {
        public string Label { get; set; }
        /// <summary>Short name for the picture, like "MANSION".</summary>
        public string Kind { get; set; }
        public double Security { get; set; }
        /// <summary>What clearing it adds to the bag.</summary>
        public double Loot { get; set; }
    }

    public sealed class HeistRoll
    {
        public int Room { get; set; }
        public double Attack { get; set; }
        public double Defence { get; set; }
        public double Chance { get; set; }
        public int Needed { get; set; }
        public int Roll { get; set; }
        public bool Won { get; set; }
        public double Loot { get; set; }
    }

    /// <summary>
    /// The rules of one heist, with no money and no Discord: a crew of up to <see cref="MaxCrew"/> players breaks into the target's rooms one
    /// at a time. Each room is a d100 against its security, higher the deeper they go; clearing it adds its loot to the bag. After each room
    /// the leader grabs the bag and runs, or goes deeper. Getting caught drops the bag. A crew that gets out chooses at the getaway, each
    /// in private, to split the bag or betray the others: nobody betrays and it's shared by stake (evenly in the Vault), one betrayer takes the lot, two or more
    /// fight over it and drop it. The money is moved by <see cref="Services.RaidService.SettleHeist"/> when it ends.
    /// </summary>
    public sealed class HeistSession
    {
        public const int MaxCrew = 4;
        /// <summary>A room's own security goes up this much for every room deeper (x 1.25 in the second, x 1.5 in the third...); the target's gang doesn't.</summary>
        public const double DepthStep = 0.25;
        public const int MaxRooms = 5;

        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public ulong TargetId { get; set; }
        public string TargetName { get; set; }
        public ulong LeaderId => Members.Count == 0 ? 0 : Members[0].UserId;
        public string LeaderName => Members.Count == 0 ? "" : Members[0].Name;
        public List<HeistMember> Members { get; } = new List<HeistMember>();
        public List<HeistRoom> Rooms { get; } = new List<HeistRoom>();
        public List<HeistRoll> Rolls { get; } = new List<HeistRoll>();
        /// <summary>The job's usual stake (<see cref="RaidRules.Stake"/>). Nobody has to put up this much: a member's own stake is <see cref="StakeOf"/>, and
        /// the crew's stakes together against this one set how much of the haul they can carry (<see cref="StakeScale"/>).</summary>
        public double Stake { get; set; }
        /// <summary>The target's best cards' power, which every room adds to its security.</summary>
        public double DefenderPower { get; set; }
        /// <summary>How much harder it is because the richest member is richer than the target (1 when they aren't).</summary>
        public double PunchDown { get; set; } = 1;
        /// <summary>The leader is taking revenge: the crew is stronger and the target's protection doesn't count.</summary>
        public bool IsRevenge { get; set; }
        /// <summary>The bag can't pass this (a share of the target's worth). The stakes scale each room's loot instead (<see cref="LootOf"/>).</summary>
        public double BagCap { get; set; } = double.MaxValue;
        /// <summary>A heist on the Most Wanted player also takes this bounty from them if the crew gets away.</summary>
        public double Bounty { get; set; }
        /// <summary>Others can't join (a revenge heist is the leader's own).</summary>
        public bool Solo { get; set; }
        /// <summary>The target had a Shield running when the job was planned: a getaway is soaked up (see <c>RaidService.SettleHeist</c>). A snapshot from planning (a charge may be spent by then); the dashboard hides it once the job is over.</summary>
        public bool TargetShielded { get; set; }
        /// <summary>The Vault: a house target whose loot comes out of the jackpot, open to everyone (<see cref="Services.RaidService.PlanVault"/>).</summary>
        public bool IsVault { get; set; }
        /// <summary>The most members (<see cref="MaxCrew"/> for a player, <see cref="VaultCrew"/> for the Vault).</summary>
        public int Capacity { get; set; } = MaxCrew;
        public const int VaultCrew = 10;

        /// <summary>The most the rooms can hold for this crew: their loot, up to the target's cap, whatever the stakes.</summary>
        public double FullHaul => Math.Min(BagCap, Rooms.Sum(r => r.Loot));

        /// <summary>How much of the <see cref="FullHaul"/> this crew can carry: their stakes added up as a share of the usual stake, at most 1 (always 1 in the Vault).</summary>
        public double StakeScale => IsVault || Stake <= 0 ? 1 : Math.Min(1, Members.Sum(StakeOf) / Stake);

        /// <summary>What clearing <paramref name="room"/> adds to the bag: its loot scaled by the stakes (<see cref="StakeScale"/>), so every dollar staked earns the same whatever the stake and a small stake can't fill the bag in one room.</summary>
        public double LootOf(HeistRoom room) => StakeScale >= 1 ? room.Loot : Math.Floor(room.Loot * StakeScale);

        /// <summary>The most this crew can carry out of all the rooms: <see cref="FullHaul"/> scaled by the stakes (for the dashboard).</summary>
        public double ScaledHaul => IsVault || StakeScale >= 1 ? FullHaul : Math.Floor(FullHaul * StakeScale);

        /// <summary>A stake as a multiple of the usual stake, in whole dollars (any fraction). One rounding rule for the stake menu and the checks.</summary>
        public double StakeAt(double multiple) => Math.Floor(Stake * multiple + 1e-9);

        /// <summary>What <paramref name="member"/> stands to lose if the crew is caught.</summary>
        public double StakeOf(HeistMember member) => member.Stake > 0 ? member.Stake : Stake;

        /// <summary>This member's stake as a multiple of the usual stake (0.25 for a quarter of it, up to <see cref="RaidRules.MaxStakeMultiple"/>).</summary>
        public double StakeMultiple(HeistMember member) => Stake <= 0 ? 1 : StakeOf(member) / Stake;

        public HeistStage Stage { get; set; } = HeistStage.Planning;
        public HeistEnd End { get; set; } = HeistEnd.None;
        public double Bag { get; set; }
        public int RoomsCleared { get; set; }

        public bool IsMember(ulong userId) => Members.Any(m => m.UserId == userId);
        public bool HasMoreRooms => RoomsCleared < Rooms.Count;

        /// <summary>
        /// A real job: every stash room cleared and, for an owner, at least one property (and half the rooms or more); with no property, every room.
        /// Only a real job that gets away takes the Most Wanted bounty and gets the target watched by the cops (a cheap one-room job does neither,
        /// so a friend can't buy someone protection or wipe their bounty for next to nothing). Used by <c>RaidService.SettleHeist</c>.
        /// </summary>
        public bool IsRealJob
        {
            get
            {
                int stashRooms = Rooms.Count(r => r.Kind == "STASH");
                return stashRooms == Rooms.Count
                    ? RoomsCleared >= Rooms.Count
                    : RoomsCleared * 2 >= Rooms.Count && RoomsCleared > stashRooms;
            }
        }

        /// <summary>What a crew has to clear for <see cref="IsRealJob"/>, in words for the dashboard.</summary>
        public string RealJobNeeds
        {
            get
            {
                int stashRooms = Rooms.Count(r => r.Kind == "STASH");
                return stashRooms == Rooms.Count ? "all the rooms" : "the stash rooms and a property";
            }
        }

        public double AttackPower => Members.Sum(m => m.Power) * (IsRevenge ? 1 + RaidRules.RevengeBonus : 1);

        public double DefenceFor(int room) =>
            room < 0 || room >= Rooms.Count ? 0
                : (Rooms[room].Security * (1 + DepthStep * room) + DefenderPower) * PunchDown;

        public double ChanceFor(int room) => RaidRules.WinChance(AttackPower, DefenceFor(room));

        /// <summary>The chance of getting through the next room, or 0 when there is none.</summary>
        public double NextChance => HasMoreRooms ? ChanceFor(RoomsCleared) : 0;

        /// <summary>Adds a member. False (and nothing changes) when they can't join now.</summary>
        public bool TryJoin(HeistMember member)
        {
            if (Stage != HeistStage.Planning || (Solo && Members.Count > 0) || Members.Count >= Capacity || IsMember(member.UserId) || (!IsVault && member.UserId == TargetId)) return false;
            Members.Add(member);
            return true;
        }

        /// <summary>Breaks into the next room: one d100 roll from <paramref name="random"/>. The leader's first break-in and every "go deeper".</summary>
        public HeistRoll Enter(Func<double> random)
        {
            if (End != HeistEnd.None || !HasMoreRooms || (Stage != HeistStage.Planning && Stage != HeistStage.Deciding))
                throw new InvalidOperationException("There's no room to break into now.");
            int room = RoomsCleared;
            double chance = ChanceFor(room);
            int needed = 101 - (int)Math.Round(chance * 100);
            int roll = 100 - (int)Math.Floor(Math.Min(random(), 0.999999) * 100);
            var result = new HeistRoll { Room = room, Attack = AttackPower, Defence = DefenceFor(room), Chance = chance, Needed = needed, Roll = roll, Won = roll >= needed };
            if (result.Won)
            {
                double before = Bag;
                Bag = Math.Min(BagCap, Bag + LootOf(Rooms[room]));
                result.Loot = Bag - before;
                RoomsCleared++;
                Stage = HeistStage.Deciding;
                if (!HasMoreRooms) Run(); //nothing left to rob: out they go
            }
            else
            {
                Bag = 0;
                End = HeistEnd.Caught;
                Stage = HeistStage.Done;
            }
            Rolls.Add(result);
            return result;
        }

        /// <summary>The leader grabs the bag and runs: a solo crew is done, a bigger one goes to the getaway.</summary>
        public void Run()
        {
            if (Stage != HeistStage.Deciding) throw new InvalidOperationException("There's nothing to run with yet.");
            if (Members.Count > 1) Stage = HeistStage.Getaway;
            else Finish();
        }

        /// <summary>A member's private choice at the getaway. They can change it until the getaway ends.</summary>
        public bool Choose(ulong userId, bool betray)
        {
            var member = Members.FirstOrDefault(m => m.UserId == userId);
            if (Stage != HeistStage.Getaway || member == null) return false;
            member.Betrays = betray;
            return true;
        }

        public bool EveryoneChose => Members.All(m => m.Betrays.HasValue);

        /// <summary>Ends the getaway (everyone chose, or time ran out: the undecided split).</summary>
        public void Finish()
        {
            var betrayers = Members.Where(m => m.Betrays == true).ToList();
            End = betrayers.Count == 0 ? HeistEnd.Escaped : betrayers.Count == 1 ? HeistEnd.Betrayed : HeistEnd.Fought;
            Stage = HeistStage.Done;
        }

        public void CallOff()
        {
            if (Stage != HeistStage.Planning) throw new InvalidOperationException("Too late to call it off.");
            End = HeistEnd.CalledOff;
            Stage = HeistStage.Done;
        }

        public IEnumerable<HeistMember> Betrayers => Members.Where(m => m.Betrays == true);

        /// <summary>
        /// What share of what's taken each member gets, once the heist is done: split by stake (evenly in the Vault, whose stakes nobody
        /// chooses), everything to a lone betrayer, or nothing (caught, called off, or a fight). The shares add up to 1, or to 0 when nobody gets anything.
        /// </summary>
        public Dictionary<ulong, double> Shares()
        {
            var shares = Members.ToDictionary(m => m.UserId, _ => 0.0);
            switch (End)
            {
                case HeistEnd.Escaped:
                    double staked = Members.Sum(StakeOf);
                    foreach (var m in Members)
                        shares[m.UserId] = IsVault || staked <= 0 ? 1.0 / Members.Count : StakeOf(m) / staked;
                    break;
                case HeistEnd.Betrayed:
                    shares[Betrayers.Single().UserId] = 1;
                    break;
            }
            return shares;
        }

        /// <summary>True when the crew left with money (the target is robbed): escaped or one betrayer.</summary>
        public bool GotAway => (End == HeistEnd.Escaped || End == HeistEnd.Betrayed) && Bag > 0;
    }
}
