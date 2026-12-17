using Common.Helpers;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Games.Models.Heist;
using DiscordBot.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Services
{
    /// <summary>
    /// Heists (`.raid`): a crew of players robs another player's properties room by room (<see cref="HeistSession"/>); this service checks
    /// who can go, plans the rooms, breaks in and moves the money when it ends. Rules and numbers are in <see cref="RaidRules"/>, gangs in
    /// <see cref="GangRules"/>, levels in <see cref="CardLevels"/>. Also the Most Wanted bounty and training. Changes accounts in
    /// memory; the caller saves with <see cref="CoinService.Update()"/>.
    /// </summary>
    public class RaidService
    {
        private static readonly object _lock = new object();

        /// <summary>The lock raids take. Card drop claims, fusing and scrapping change the card list under it too.</summary>
        public static object Sync => _lock;

        private readonly CoinService _coinService;
        private readonly Func<CoinAccount, double> _totalWorth;
        private readonly Random _random;

        public RaidService(CoinService coinService, StockService stockService, AppSettings appSettings)
            : this(coinService, new WorthService(coinService, stockService, appSettings).TotalWorth, new Random())
        {
        }

        public RaidService(CoinService coinService, Func<CoinAccount, double> totalWorth, Random random)
        {
            _coinService = coinService;
            _totalWorth = totalWorth;
            _random = random;
        }

        public double TotalWorth(CoinAccount account) => _totalWorth(account);

        /// <summary>Why <paramref name="member"/> can't rob <paramref name="target"/> right now, or null. <paramref name="revenge"/> is the leader's revenge on them.</summary>
        public string HeistRefusal(CoinAccount member, CoinAccount target, DateTime now, bool revenge, double stake)
        {
            Prune(member, now);
            Prune(target, now);
            if (member.UserId == target.UserId) return "You can't rob yourself, genius.";
            string crew = CrewRefusal(member, now);
            if (crew != null) return crew;
            if (!revenge && member.LastRaidOnUtcTicks.TryGetValue(target.UserId, out long last))
                return $"You hit {target.Name} recently. Leave them alone for {Wait(new DateTime(last, DateTimeKind.Utc) + RaidRules.PairCooldown - now)}.";
            if (!revenge && target.HeistProtectedUntilUtcTicks > now.Ticks)
                return $"The cops are watching {target.Name} after the last robbery. Try again in {Wait(new DateTime(target.HeistProtectedUntilUtcTicks, DateTimeKind.Utc) - now)}.";
            double needed = Math.Max(RaidRules.MinStake, stake);
            if (member.NetWorth < needed)
                return $"Your stake is {Money(needed)} in cash (lost to {target.Name} if you're caught), and you have {Money(Math.Max(0, member.NetWorth))}. There's no minimum, but you need at least {Money(RaidRules.MinStake)}.";
            return null;
        }

        /// <summary>Why <paramref name="member"/> has no crew to send right now (no gang, all resting, out of jobs this hour), or null.</summary>
        private static string CrewRefusal(CoinAccount member, DateTime now, bool hourlyLimit = true)
        {
            if (member.Cards.Count == 0) return "You need a gang to rob anyone. Grab a card when one drops in chat.";
            if (GangRules.Crew(member.Cards, now).Count == 0)
            {
                long ready = member.Cards.Min(c => c.RestedUntilUtcTicks);
                return $"Your whole gang is lying low after the last job. The first is ready in {Wait(new DateTime(ready, DateTimeKind.Utc) - now)}.";
            }
            if (hourlyLimit && member.RecentRaidUtcTicks.Count >= RaidRules.RaidsPerHour)
            {
                long next = member.RecentRaidUtcTicks.Min() + TimeSpan.TicksPerHour;
                return $"You've done {RaidRules.RaidsPerHour} jobs this hour. The next one is in {Wait(new DateTime(next, DateTimeKind.Utc) - now)}.";
            }
            return null;
        }

        /// <summary>Why <paramref name="member"/> can't join the Vault job, or null.</summary>
        public string VaultRefusal(CoinAccount member, DateTime now, double stake)
        {
            Prune(member, now);
            string crew = CrewRefusal(member, now, hourlyLimit: false); //the Vault doesn't use up the hour's raid jobs
            if (crew != null) return crew;
            if (member.NetWorth < stake)
                return $"The Vault needs a {Money(stake)} stake in cash ({RaidRules.VaultStakeShare:0%} of your worth, lost to the jackpot if you're caught), and you have {Money(Math.Max(0, member.NetWorth))}.";
            return null;
        }

        /// <summary>
        /// The Vault, with no crew yet: <see cref="RaidRules.VaultRooms"/> rooms, each worth <see cref="RaidRules.VaultRoomJackpotShare"/> of the
        /// jackpot now. Their security is set when the crew breaks in (it rises with the crew). Null when the jackpot is too small to bother.
        /// </summary>
        public HeistSession PlanVault(double jackpot)
        {
            double loot = Math.Floor(Math.Max(0, jackpot) * RaidRules.VaultRoomJackpotShare);
            if (loot < 100) return null;
            var session = new HeistSession { TargetId = 0, TargetName = "the Vault", IsVault = true, Capacity = HeistSession.VaultCrew, BagCap = loot * RaidRules.VaultRooms };
            for (int i = 0; i < RaidRules.VaultRooms; i++)
                session.Rooms.Add(new HeistRoom { Label = $"🏦 vault room {i + 1}", Kind = "VAULT", Security = RaidRules.VaultBaseSecurity, Loot = loot });
            return session;
        }

        /// <summary>
        /// Plans a heist by <paramref name="leader"/> on <paramref name="target"/>: <see cref="RaidRules.StashRooms"/> stash rooms (cash and
        /// stocks, a share of their worth each) and then their properties as extra rooms (at most <see cref="HeistSession.MaxRooms"/> in all, picked at
        /// random and cheapest first, so the best loot is deepest in), the stake, the defence and any Most Wanted bounty. Someone with no property has a
        /// smaller bag cap, and a revenge job on a raider with no property can take at most twice the token's stake. Throws when it can't happen.
        /// </summary>
        /// <param name="stakeMultiple">The leader's stake as a multiple of the job's usual stake (0.25 to 5). With neither this nor an amount it is the usual stake, or all their cash when that's less.</param>
        /// <param name="stakeAmount">Or the leader's stake as an amount (above 0), turned into a multiple by <see cref="MultipleFor"/>.</param>
        public HeistSession PlanHeist(CoinAccount leader, CoinAccount target, DateTime now, double stakeMultiple = 1, double stakeAmount = 0)
        {
            lock (_lock)
            {
                Prune(leader, now);
                var token = leader.RevengeTokens.FirstOrDefault(t => t.UserId == target.UserId);
                bool revenge = token != null;
                double targetWorth = _totalWorth(target);
                var session = new HeistSession
                {
                    TargetId = target.UserId,
                    TargetName = target.Name,
                    IsRevenge = revenge,
                    Solo = revenge,
                    DefenderPower = RaidRules.TotalPower(GangRules.Defenders(target.Cards), target.Cards),
                    PunchDown = revenge ? 1 : RaidRules.PunchDownMultiplier(_totalWorth(leader), targetWorth),
                    BagCap = Math.Floor(Math.Max(0, targetWorth) * (target.Properties.Count > 0 ? RaidRules.MaxLootShare : RaidRules.StashMaxLootShare)),
                    Bounty = MostWantedBountyOn(target, now),
                    TargetShielded = target.IsShielded(now),
                };

                double index = _coinService.GetAll().PropertyIndex;
                double stash = RaidRules.StashLoot(targetWorth);
                //everyone has the stash rooms first (the easiest ones): a cash stash and a stock account, a small share of their worth each
                for (int i = 0; i < RaidRules.StashRooms; i++)
                    session.Rooms.Add(new HeistRoom { Label = i == 0 ? "💰 cash stash" : "📈 stock account", Kind = "STASH", Security = RaidRules.StashSecurity, Loot = stash });
                if (target.Properties.Count > 0)
                {
                    //an owner's properties come on top as extra rooms, cheapest first so the best loot is deepest
                    foreach (var place in target.Properties.OrderBy(_ => _random.Next()).Take(HeistSession.MaxRooms - RaidRules.StashRooms)
                        .Select(p => p.Kind).OrderBy(k => PropertyCatalog.ProfitPerHour(k, index)))
                    {
                        session.Rooms.Add(new HeistRoom
                        {
                            Label = PropertyCatalog.Label(place),
                            Kind = PropertyCatalog.DisplayName(place).ToUpperInvariant(),
                            Security = PropertyCatalog.TypeOf(place).Security,
                            Loot = Math.Floor(Math.Max(0, PropertyCatalog.ProfitPerHour(place, index) * RaidRules.LootHours)),
                        });
                    }
                }
                if (revenge && target.Properties.Count == 0)
                    session.BagCap = Math.Min(session.BagCap, Math.Floor(token.Stake / RaidRules.StakeShare)); //hit back for about what they took, no more
                double averageLoot = session.Rooms.Count == 0 ? 0 : session.Rooms.Average(r => r.Loot);
                session.Stake = RaidRules.Stake(Math.Min(averageLoot, session.BagCap));

                //no minimum: the leader's stake is what they chose, or the usual one (all their cash when that's less)
                double multiple = stakeAmount > 0 ? MultipleFor(stakeAmount, session.Stake) : stakeMultiple;
                double leaderStake = stakeAmount > 0 || stakeMultiple != 1
                    ? StakeFor(session, multiple)
                    : Math.Min(session.Stake, Math.Floor(Math.Max(0, leader.NetWorth)));
                string refusal = HeistRefusal(leader, target, now, revenge, leaderStake);
                if (refusal != null) throw new BadInputException(refusal);
                if (session.Rooms.Sum(r => r.Loot) < 1 || session.BagCap < 1)
                    throw new BadInputException($"{target.Name} has nothing worth taking.");
                var leading = MemberFor(leader, now);
                session.TryJoin(leading);
                leading.Stake = leaderStake == session.Stake ? 0 : leaderStake;
                return session;
            }
        }

        /// <summary>
        /// A heist member raises (or lowers) their own stake to <paramref name="multiple"/> times the heist's stake while it's planned, for a
        /// bigger cut of the bag at the getaway (it's shared by stake) and a bigger loss if caught. Throws with the reason when they can't.
        /// </summary>
        /// <summary>An amount as a multiple of the job's usual stake: any fraction, at most <see cref="RaidRules.MaxStakeMultiple"/> (0 for nonsense, which <see cref="StakeFor"/> refuses).</summary>
        public static double MultipleFor(double amount, double stake) =>
            stake <= 0 || !double.IsFinite(amount) ? 1 : Math.Clamp(amount / stake, 0, RaidRules.MaxStakeMultiple);

        /// <summary>The stake in whole dollars for a multiple of the job's usual stake. Throws when it comes to less than <see cref="RaidRules.MinStake"/> or more than the most.</summary>
        private static double StakeFor(HeistSession session, double multiple)
        {
            if (!double.IsFinite(multiple) || multiple > RaidRules.MaxStakeMultiple + 1e-9)
                throw new BadInputException($"You can stake up to {RaidRules.MaxStakeMultiple}x the job's usual stake ({Money(session.Stake * RaidRules.MaxStakeMultiple)}).");
            double amount = session.StakeAt(multiple);
            if (amount < RaidRules.MinStake) throw new BadInputException($"The smallest stake is {Money(RaidRules.MinStake)}.");
            return amount;
        }

        /// <summary>Sets a crew member's own stake to a multiple of the job's usual stake (any amount from $1), while it's planned. A smaller crew stake carries a smaller bag.</summary>
        public void SetStake(HeistSession session, CoinAccount member, double multiple)
        {
            lock (_lock) ApplyStake(session, member, multiple);
        }

        private static void ApplyStake(HeistSession session, CoinAccount account, double multiple)
        {
            if (session.IsVault) throw new BadInputException("The Vault's stake is set by your worth.");
            if (session.Stage != HeistStage.Planning) throw new BadInputException("Too late, you're already inside.");
            var member = session.Members.FirstOrDefault(m => m.UserId == account.UserId);
            if (member == null) throw new BadInputException("Join the crew first.");
            double stake = StakeFor(session, multiple);
            if (account.NetWorth < stake)
                throw new BadInputException($"A stake of {Money(stake)} is that much in cash, and you have {Money(Math.Max(0, account.NetWorth))}.");
            member.Stake = stake == session.Stake ? 0 : stake;
        }

        private static HeistMember MemberFor(CoinAccount account, DateTime now)
        {
            var crew = GangRules.Crew(account.Cards, now);
            return new HeistMember
            {
                UserId = account.UserId,
                Name = account.Name,
                Power = RaidRules.TotalPower(crew, account.Cards),
                CrewCardIds = crew.Select(c => c.Id).ToList(),
                LeadCardId = crew.FirstOrDefault()?.Id,
            };
        }

        /// <summary>Adds <paramref name="member"/> to the crew while it's being planned. Throws with the reason when they can't join.</summary>
        public void JoinHeist(HeistSession session, CoinAccount member, CoinAccount target, DateTime now)
        {
            lock (_lock)
            {
                if (session.IsVault)
                {
                    if (session.Stage != HeistStage.Planning) throw new BadInputException("Too late, they've already broken in.");
                    if (session.IsMember(member.UserId)) throw new BadInputException("You're already in this crew.");
                    if (session.Members.Count >= session.Capacity) throw new BadInputException($"The crew is full ({session.Capacity}).");
                    double stake = RaidRules.VaultStake(_totalWorth(member));
                    string vault = VaultRefusal(member, now, stake);
                    if (vault != null) throw new BadInputException(vault);
                    var joining = MemberFor(member, now);
                    joining.Stake = stake;
                    session.TryJoin(joining);
                    return;
                }
                if (session.Solo) throw new BadInputException("This is a revenge job: it's theirs alone.");
                if (session.Stage != HeistStage.Planning) throw new BadInputException("Too late, they've already broken in.");
                if (session.IsMember(member.UserId)) throw new BadInputException("You're already in this crew.");
                if (session.Members.Count >= session.Capacity) throw new BadInputException($"The crew is full ({session.Capacity}).");
                double joinStake = Math.Min(session.Stake, Math.Floor(Math.Max(0, member.NetWorth))); //the usual stake, or all their cash when that's less
                string refusal = HeistRefusal(member, target, now, false, joinStake);
                if (refusal != null) throw new BadInputException(refusal);
                var joiner = MemberFor(member, now);
                if (session.TryJoin(joiner))
                {
                    joiner.Stake = joinStake == session.Stake ? 0 : joinStake;
                    session.PunchDown = Math.Max(session.PunchDown, RaidRules.PunchDownMultiplier(_totalWorth(member), _totalWorth(target))); //by the richest member, so the rich can't hide behind a poor leader
                }
            }
        }

        /// <summary>
        /// The crew breaks in: every member's job counts (hourly limit and the 6-hour gap on this target), their crews lie low, the leader's
        /// revenge is used up, then the first room is rolled. Members who can no longer go (their cards went, they spent the stake) drop out
        /// first; the leader dropping out stops a heist (in the Vault the next member leads instead). Returns the first room's roll.
        /// </summary>
        public HeistRoll BreakIn(HeistSession session, IReadOnlyList<CoinAccount> members, CoinAccount target, DateTime now)
        {
            lock (_lock)
            {
                if (session.Stage != HeistStage.Planning) throw new BadInputException("They're already inside.");
                foreach (var account in members)
                {
                    bool leader = account.UserId == session.LeaderId;
                    var member = session.Members.First(m => m.UserId == account.UserId);
                    string refusal = session.IsVault
                        ? VaultRefusal(account, now, session.StakeOf(member))
                        : HeistRefusal(account, target, now, leader && session.IsRevenge, session.StakeOf(member));
                    if (refusal == null) continue;
                    if (leader && !session.IsVault) throw new BadInputException(refusal);
                    session.Members.RemoveAll(m => m.UserId == account.UserId); //in the Vault the next member leads
                }
                if (session.Members.Count == 0) throw new BadInputException(session.IsVault ? "Nobody in the crew could still go, so the Vault closed." : "Nobody in the crew could still go.");
                foreach (var member in session.Members)
                {
                    var account = members.First(a => a.UserId == member.UserId);
                    var fresh = MemberFor(account, now); //their crew as it is now
                    member.Power = fresh.Power;
                    member.CrewCardIds = fresh.CrewCardIds;
                    member.LeadCardId = fresh.LeadCardId;
                    if (!session.IsVault) account.RecentRaidUtcTicks.Add(now.Ticks); //the Vault isn't a raid, so it doesn't use up one of the hour's jobs
                    Challenges.Note(account, ChallengeKind.JoinJob, now, size: session.IsVault ? session.StakeOf(member) : Math.Min(session.StakeOf(member), session.Stake)); //what they put in, never more than the usual stake, so raising can't farm the reward
                    if (target != null) account.LastRaidOnUtcTicks[target.UserId] = now.Ticks;
                    foreach (var card in account.Cards.Where(c => member.CrewCardIds.Contains(c.Id)))
                        card.RestedUntilUtcTicks = (now + GangRules.RestTime).Ticks;
                }
                if (!session.IsVault && !session.IsRevenge && target != null)
                {
                    double targetWorth = _totalWorth(target);
                    session.PunchDown = session.Members.Max(m => RaidRules.PunchDownMultiplier(_totalWorth(members.First(a => a.UserId == m.UserId)), targetWorth));
                }
                if (session.IsVault)
                    foreach (var room in session.Rooms)
                        room.Security = RaidRules.VaultBaseSecurity + RaidRules.VaultSecurityPerMember * session.Members.Count;
                return session.Enter(_random.NextDouble);
            }
        }

        /// <summary>Goes one room deeper (the leader's "go deeper").</summary>
        public HeistRoll GoDeeper(HeistSession session)
        {
            lock (_lock)
            {
                if (session.Stage != HeistStage.Deciding) throw new BadInputException("There's no deeper to go.");
                return session.Enter(_random.NextDouble);
            }
        }

        /// <summary>What a finished heist did with the money.</summary>
        public sealed class HeistSettlement
        {
            /// <summary>Taken from the target: the bag (cash first, then debt), and the Most Wanted bounty on top.</summary>
            public double Taken { get; set; }
            public double ToDebt { get; set; }
            public double BountyTaken { get; set; }
            /// <summary>Why a bounty that was on the target wasn't paid (the job fell short of a real one, or they lost the top spot), or null.</summary>
            public string BountyNote { get; set; }
            /// <summary>What each member got.</summary>
            public Dictionary<ulong, double> Payouts { get; } = new Dictionary<ulong, double>();
            /// <summary>The stakes the target got from a caught crew.</summary>
            public double StakesLost { get; set; }
            /// <summary>The target's Shield soaked the job up (a charge was spent): the crew got away with nothing.</summary>
            public bool ShieldAbsorbed { get; set; }
            /// <summary>The target is now watched by the cops (<see cref="RaidRules.PropertyProtection"/>): only after a real job.</summary>
            public bool Protected { get; set; }
            public int CrewXpEach { get; set; }
            public int DefenderXpEach { get; set; }
            public List<string> LevelUps { get; } = new List<string>();
        }

        /// <summary>
        /// A caught member pays their stake in full (<see cref="PayStake"/>). Returns the part to hand on: what their cash and assets back.
        /// The rest goes on their debt all the same (repaid into the jackpot later), so spending the stake mid-job doesn't make getting caught free,
        /// and money is never created for whoever receives it.
        /// </summary>
        private double PayStake(CoinAccount account, double stake)
        {
            if (stake <= 0) return 0;
            var (paid, _) = Take(account, stake);
            double unbacked = Math.Round(stake - paid, 2);
            if (unbacked > 0) DiscordBot.Models.Money.Charge(account, unbacked);
            return paid;
        }

        /// <summary>
        /// Moves the money once a heist is done. Caught: every member pays the stake in full (<see cref="PayStake"/>), and the target gets the
        /// part their assets back. Got away: the bag (and the Most Wanted bounty, after a real job on the Most Wanted) is taken from the target
        /// (cash, then only as much debt as their assets back) and paid by the shares (<see cref="HeistSession.Shares"/>) to members still here;
        /// a real job (see <c>realJob</c> in <see cref="SettleHeist"/>) protects the target for <see cref="RaidRules.PropertyProtection"/>, and the target gets a revenge
        /// token on each member who was paid. A fight over the bag, or a target with nothing to take, moves nothing. Also stats, streaks, XP and the attack log.
        /// </summary>
        public HeistSettlement SettleHeist(HeistSession session, IReadOnlyList<CoinAccount> members, CoinAccount target, DateTime now)
        {
            lock (_lock)
            {
                var result = new HeistSettlement();
                if (session.End == HeistEnd.CalledOff || session.End == HeistEnd.None) return result;
                if (session.IsVault) return SettleVault(session, members, result);
                if (session.IsRevenge) //used up now, not at the break-in, so a restart mid-heist doesn't lose it
                    members.FirstOrDefault(a => a.UserId == session.LeaderId)?.RevengeTokens.RemoveAll(t => t.UserId == target.UserId);
                var data = _coinService.GetAll();
                var crews = members.ToDictionary(a => a.UserId, a =>
                {
                    var ids = session.Members.FirstOrDefault(m => m.UserId == a.UserId)?.CrewCardIds ?? new List<string>();
                    return a.Cards.Where(c => ids.Contains(c.Id)).ToList();
                });
                var defenders = GangRules.Defenders(target.Cards);
                string source = session.IsRevenge ? "Revenge heist" : "Heist";
                bool raidedUp = members.Any(a => _totalWorth(a) < _totalWorth(target));

                if (session.End == HeistEnd.Caught)
                {
                    foreach (var account in members)
                    {
                        var member = session.Members.FirstOrDefault(m => m.UserId == account.UserId);
                        double owed = member == null ? session.Stake : session.StakeOf(member);
                        double paid = PayStake(account, owed);
                        DiscordBot.Models.Money.Credit(data, target, paid);
                        result.StakesLost += paid;
                        account.Stats.RaidsLost++;
                        account.Stats.RaidMoneyLost += owed;
                        account.RaidStreak = 0;
                    }
                    target.Stats.DefencesWon++;
                    target.Stats.RaidMoneyWon += result.StakesLost;
                    AttackHistory.Record(target, session.LeaderId, session.LeaderName, source, -result.StakesLost,
                        $"a crew of {members.Count} got caught inside, you kept their stakes", now);
                    result.CrewXpEach = CardLevels.RaidLossXp;
                    result.DefenderXpEach = CardLevels.DefenceWinXp;
                    foreach (var crew in crews.Values) GiveXp(crew, result.CrewXpEach, won: false, result.LevelUps);
                    GiveXp(defenders, result.DefenderXpEach, won: true, result.LevelUps);
                    return result;
                }

                //they got out: the money moves unless they fought over the bag. Only members who are still here can be paid.
                var payees = session.Shares().Where(p => p.Value > 0 && members.Any(a => a.UserId == p.Key)).ToList();
                if (session.GotAway && payees.Count > 0 && Math.Min(session.Bag, session.BagCap) >= 1 && target.AbsorbAttack(now))
                {
                    //a Shield soaks up a job that got away and would have taken something (not one that was caught): nothing is taken, nobody is
                    //paid or marked. Even a cheap one-room job spends a charge, since taking is the attack
                    result.ShieldAbsorbed = true;
                    payees.Clear();
                    AttackHistory.Record(target, session.LeaderId, session.LeaderName, source, 0, $"a crew of {members.Count} got away, but your 🛡️ Shield soaked it up", now);
                }
                if (session.GotAway && payees.Count > 0)
                {
                    //a real job gets the target watched by the cops and pays the Most Wanted bounty; robbing one cheap room doesn't, so a friend
                    //can't buy someone protection or wipe their bounty for next to nothing: half the rooms or more, and for an owner at least one
                    //property (the stash rooms come first), for someone with no property every stash room. A crew whose stakes fall short of the
                    //usual stake carries a smaller bag (each room's loot is scaled) and gets the bounty and the protection scaled the same way,
                    //so a job's gain per dollar staked and per hour of protection never depends on the stake
                    bool realJob = session.IsRealJob;
                    double scale = session.StakeScale;
                    var (taken, toDebt) = Take(target, Math.Min(session.Bag, session.BagCap));
                    result.Taken = taken;
                    result.ToDebt = toDebt;
                    if (session.Bounty > 0 && !realJob)
                        result.BountyNote = $"No bounty: a crew has to clear {session.RealJobNeeds}, and this one stopped short.";
                    else if (session.Bounty > 0 && data.MostWantedUserId != target.UserId)
                        result.BountyNote = $"No bounty: {target.Name} isn't the Most Wanted any more.";
                    if (realJob && session.Bounty > 0 && data.MostWantedUserId == target.UserId)
                    {
                        var (bounty, bountyDebt) = Take(target, Math.Floor(session.Bounty * scale));
                        result.BountyTaken = bounty;
                        result.ToDebt += bountyDebt;
                        if (bounty > 0) data.MostWantedSinceUtcTicks = now.Ticks; //paid: it starts growing again from nothing
                    }
                    double total = result.Taken + result.BountyTaken;
                    if (total <= 0) payees.Clear(); //nothing to take: nobody's paid, and it counts as a defence
                    result.Protected = realJob && total > 0;
                    double weights = payees.Sum(p => p.Value);
                    double paidOut = 0;
                    for (int i = 0; i < payees.Count; i++)
                    {
                        double amount = i == payees.Count - 1 ? Math.Round(total - paidOut, 2) : Math.Floor(total * payees[i].Value / weights * 100) / 100;
                        paidOut += amount;
                        if (amount <= 0) continue;
                        var payee = members.First(a => a.UserId == payees[i].Key);
                        result.Payouts[payee.UserId] = amount;
                        Challenges.Note(payee, ChallengeKind.PullHeist, DateTime.UtcNow, size: amount);
                        DiscordBot.Models.Money.Credit(data, payee, amount);
                        payee.Stats.RaidMoneyWon += amount;
                    }
                    if (result.Protected) target.HeistProtectedUntilUtcTicks = (now + TimeSpan.FromTicks((long)(RaidRules.PropertyProtection.Ticks * scale))).Ticks;
                    if (total > 0)
                    {
                        target.Stats.DefencesLost++;
                        target.Stats.RaidMoneyLost += total;
                        AttackHistory.Record(target, session.LeaderId, session.LeaderName, source, total,
                            result.ToDebt > 0 ? $"a crew of {members.Count} robbed you, {Money(result.ToDebt)} of it went on your debt" : $"a crew of {members.Count} robbed you", now);
                        if (!session.IsRevenge)
                        {
                            //revenge on whoever got money, for what they got
                            foreach (var paid in result.Payouts.Where(p => p.Value > 0))
                            {
                                var account = members.First(a => a.UserId == paid.Key);
                                target.RevengeTokens.RemoveAll(t => t.UserId == account.UserId);
                                target.RevengeTokens.Add(new RevengeToken { UserId = account.UserId, Name = account.Name, ExpiresUtcTicks = (now + RaidRules.RevengeWindow).Ticks, Stake = Math.Max(1, Math.Round(paid.Value * RaidRules.StakeShare, 2)) });
                            }
                        }
                    }
                }
                //only those who came away with money score a win; the betrayed and a crew that fought score neither
                var winners = members.Where(a => result.Payouts.TryGetValue(a.UserId, out double got) && got > 0).ToList();
                foreach (var account in winners)
                {
                    account.Stats.RaidsWon++;
                    account.RaidStreak++;
                    account.Stats.BestRaidStreak = Math.Max(account.Stats.BestRaidStreak, account.RaidStreak);
                }
                if (winners.Count == 0)
                {
                    target.Stats.DefencesWon++;
                    return result;
                }
                result.CrewXpEach = CardLevels.RaidWinXp + (raidedUp ? CardLevels.RaidUpBonusXp : 0);
                result.DefenderXpEach = CardLevels.DefenceLossXp;
                foreach (var account in winners) GiveXp(crews[account.UserId], result.CrewXpEach, won: true, result.LevelUps);
                GiveXp(defenders, result.DefenderXpEach, won: false, result.LevelUps);
                return result;
            }
        }

        /// <summary>
        /// The Vault's money: a caught crew's stakes go into the jackpot (less any of it that was prize money, which is burned); a crew that
        /// gets away takes the bag out of the jackpot (at most what's there), paid as prize money so it can't go back in. Caller holds the lock.
        /// </summary>
        private HeistSettlement SettleVault(HeistSession session, IReadOnlyList<CoinAccount> members, HeistSettlement result)
        {
            var data = _coinService.GetAll();
            var crews = members.ToDictionary(a => a.UserId, a =>
            {
                var ids = session.Members.FirstOrDefault(m => m.UserId == a.UserId)?.CrewCardIds ?? new List<string>();
                return a.Cards.Where(c => ids.Contains(c.Id)).ToList();
            });
            if (session.End == HeistEnd.Caught)
            {
                foreach (var account in members)
                {
                    var member = session.Members.FirstOrDefault(m => m.UserId == account.UserId);
                    double owed = member == null ? session.Stake : session.StakeOf(member);
                    double stake = PayStake(account, owed);
                    _coinService.AddToJackpot(stake, account);
                    result.StakesLost += stake;
                    account.Stats.RaidsLost++;
                    account.Stats.RaidMoneyLost += owed;
                    account.RaidStreak = 0;
                }
                result.CrewXpEach = CardLevels.RaidLossXp;
                foreach (var crew in crews.Values) GiveXp(crew, result.CrewXpEach, won: false, result.LevelUps);
                return result;
            }
            if (session.GotAway)
            {
                result.Taken = _coinService.RemoveFromJackpot(Math.Min(session.Bag, session.BagCap));
                var payees = session.Shares().Where(s => s.Value > 0).ToList();
                double paidOut = 0;
                for (int i = 0; i < payees.Count; i++)
                {
                    double amount = i == payees.Count - 1 ? Math.Round(result.Taken - paidOut, 2) : Math.Floor(result.Taken * payees[i].Value * 100) / 100;
                    paidOut += amount;
                    var payee = members.FirstOrDefault(a => a.UserId == payees[i].Key);
                    if (payee == null || amount <= 0) continue;
                    result.Payouts[payee.UserId] = amount;
                    Challenges.Note(payee, ChallengeKind.PullHeist, DateTime.UtcNow, size: amount);
                    DiscordBot.Models.Money.CreditPrize(data, payee, amount);
                    payee.Stats.RaidMoneyWon += amount;
                }
            }
            var winners = members.Where(a => result.Payouts.TryGetValue(a.UserId, out double got) && got > 0).ToList();
            foreach (var account in winners)
            {
                account.Stats.RaidsWon++;
                account.RaidStreak++;
                account.Stats.BestRaidStreak = Math.Max(account.Stats.BestRaidStreak, account.RaidStreak);
            }
            result.CrewXpEach = CardLevels.RaidWinXp;
            foreach (var account in winners) GiveXp(crews[account.UserId], result.CrewXpEach, won: true, result.LevelUps);
            return result;
        }

        /// <summary>The bounty on <paramref name="target"/> if they're the Most Wanted, else 0.</summary>
        public double MostWantedBountyOn(CoinAccount target, DateTime now)
        {
            var data = _coinService.GetAll();
            if (data.MostWantedUserId != target.UserId || data.MostWantedSinceUtcTicks <= 0) return 0;
            double hours = (now.Ticks - data.MostWantedSinceUtcTicks) / (double)TimeSpan.TicksPerHour;
            return RaidRules.MostWantedBounty(hours, _totalWorth(target));
        }

        /// <summary>
        /// Called every minute: whoever is 1st on the leaderboard is the Most Wanted, and their bounty grows from when they got there.
        /// Also pays back the old raid bounties (from before heists) to the players they were kept from, once. Returns true when anything changed.
        /// </summary>
        public bool UpdateMostWanted(DateTime now)
        {
            lock (_lock)
            {
                var data = _coinService.GetAll();
                bool changed = false;
                foreach (var account in data.Accounts.Where(a => a.Bounty > 0))
                {
                    DiscordBot.Models.Money.Credit(data, account, account.Bounty);
                    account.Bounty = 0;
                    changed = true;
                }
                var top = data.Accounts.Select(a => (Account: a, Worth: _totalWorth(a))).Where(x => x.Worth > 0)
                    .OrderByDescending(x => x.Worth).Select(x => x.Account).FirstOrDefault();
                ulong id = top?.UserId ?? 0;
                if (id != data.MostWantedUserId)
                {
                    data.MostWantedUserId = id;
                    data.MostWantedSinceUtcTicks = id == 0 ? 0 : now.Ticks;
                    changed = true;
                }
                return changed;
            }
        }

        /// <summary>The chance as a whole percent, which is what the roll really uses, so the shown odds and the roll always agree.</summary>
        public static int ChancePercent(double chance) => (int)Math.Round(chance * 100);

        private static void GiveXp(List<BattlePerson> cards, int xp, bool won, List<string> levelUps)
        {
            foreach (var card in cards)
            {
                int before = card.Level;
                CardLevels.AddXp(card, xp);
                if (won) card.Wins++;
                else card.Losses++;
                if (card.Level > before) levelUps.Add($"⭐ {card.Name} {before} → {card.Level}");
            }
        }

        /// <summary>Takes up to <paramref name="amount"/> from the account: cash first, the rest on their debt, but only as much debt as their other assets back. Returns (taken, debt part).</summary>
        private (double Taken, double ToDebt) Take(CoinAccount account, double amount) =>
            DiscordBot.Models.Money.Seize(account, null, amount, DiscordBot.Models.Money.DebtRoom(account, _totalWorth(account)));

        /// <summary>Trains one of the player's cards up to <paramref name="maxLevels"/> levels with their cash, into the jackpot.</summary>
        public (int Levels, double Cost) Train(CoinAccount account, BattlePerson card, int maxLevels)
        {
            lock (_lock)
            {
                if (card == null || !account.Cards.Contains(card)) throw new BadInputException("You don't have that card. `.gang` lists yours.");
                if (card.Level >= CardLevels.MaxLevel) throw new BadInputException($"{card.Name} is already max level ({CardLevels.MaxLevel}).");
                double next = CardLevels.TrainCost(card);
                if (account.NetWorth < next)
                    throw new BadInputException($"Training {card.Name} to level {card.Level + 1} costs {Money(next)} and you have {Money(Math.Max(0, account.NetWorth))} in cash.");
                var (levels, cost) = CardLevels.Train(card, account.NetWorth, maxLevels);
                DiscordBot.Models.Money.Debit(account, cost);
                account.Stats.CardTrainingSpent += cost;
                _coinService.AddToJackpot(cost, account);
                return (levels, cost);
            }
        }

        private static void Prune(CoinAccount account, DateTime now)
        {
            account.RecentRaidUtcTicks.RemoveAll(t => now.Ticks - t >= TimeSpan.TicksPerHour);
            account.RevengeTokens.RemoveAll(t => t.ExpiresUtcTicks <= now.Ticks);
            foreach (var key in account.LastRaidOnUtcTicks.Where(p => now.Ticks - p.Value >= RaidRules.PairCooldown.Ticks).Select(p => p.Key).ToList())
                account.LastRaidOnUtcTicks.Remove(key);
        }

        /// <summary>A player's gang as a short phrase: "a crew of 3 (power 142)", or that they have none.</summary>
        public static string GangLabel(CoinAccount account, DateTime now)
        {
            if (account.Cards.Count == 0) return "no gang";
            var crew = GangRules.Crew(account.Cards, now);
            return crew.Count == 0 ? $"{account.Cards.Count} cards, all lying low" : $"a crew of {crew.Count} (power {RaidRules.TotalPower(crew, account.Cards):0})";
        }

        public static string Money(double amount) => "$" + FormatHelper.GetCommaNumber(Math.Round(amount, 2));
        public static string Pct(double share) => (share * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";

        public static string Wait(TimeSpan span)
        {
            if (span < TimeSpan.FromMinutes(1)) return "under a minute";
            if (span.TotalHours >= 1) return $"{(int)span.TotalHours}h {span.Minutes}m";
            return $"{(int)Math.Ceiling(span.TotalMinutes)} min";
        }
    }
}
