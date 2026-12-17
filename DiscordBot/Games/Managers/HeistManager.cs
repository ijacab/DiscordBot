using Discord;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Games.Models.Heist;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Managers
{
    /// <summary>
    /// Runs heists (`.raid @person`): one live dashboard per heist (<see cref="LiveMessage"/>, text in <see cref="HeistView"/>) that crews join,
    /// break in, go deeper, run and choose at the getaway with buttons. The rules are in <see cref="HeistSession"/> and the money in
    /// <see cref="RaidService"/>; no money moves until the heist ends, so a restart in the middle loses nothing. Every step has a timer
    /// (planning breaks in by itself, an undecided leader grabs the bag, the undecided split), so a heist always ends (planning that can't break in tries again a few times, then is called off). Each heist has its own lock, so one
    /// heist's uploads never hold up another.
    /// Actions return a refusal to show the player privately, or null when they worked.
    /// </summary>
    public class HeistManager
    {
        public static readonly TimeSpan PlanningTime = TimeSpan.FromSeconds(90);
        /// <summary>How often the Vault dashboard is reposted to the bottom of its channel.</summary>
        public static readonly TimeSpan VaultRepostEvery = TimeSpan.FromMinutes(1);
        public static readonly TimeSpan DecideTime = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan GetawayTime = TimeSpan.FromSeconds(30);

        /// <summary>After anyone changes their stake, nobody can break in for this long (and the timer waits at least this long), so the crew sees their new cut.</summary>
        public static readonly TimeSpan StakeNotice = TimeSpan.FromSeconds(15);

        /// <summary>When the planning timer can't break in (someone has a bet open), it tries again this often, up to <see cref="PlanningRetries"/> times, then calls it off.</summary>
        public static readonly TimeSpan PlanningRetry = TimeSpan.FromSeconds(20);
        public const int PlanningRetries = 3;

        private sealed class Live
        {
            public HeistSession Session;
            public LiveMessage Dashboard;
            public int Version;
            public DateTime Deadline;
            public byte[] Picture;
            /// <summary>The season it was planned in: a `.clear coin` since means it settles nothing.</summary>
            public CoinAccounts Season;
            public int Retries;
            /// <summary>No break-in before this (a stake just changed, <see cref="StakeNotice"/>).</summary>
            public DateTime NoBreakInBefore;
            /// <summary>One heist's steps run one at a time; other heists don't wait for it.</summary>
            public readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        }

        private readonly CoinService _coinService;
        private readonly RaidService _raidService;
        private readonly BetManager _betManager;
        private readonly ILogger<HeistManager> _logger;
        private readonly Dictionary<string, Live> _heists = new Dictionary<string, Live>();
        /// <summary>Guards <see cref="_heists"/> and every crew list, for the checks across heists (busy, being robbed). Never held across an await.</summary>
        private readonly object _sync = new object();

        public HeistManager(CoinService coinService, RaidService raidService, BetManager betManager, ILogger<HeistManager> logger = null)
        {
            _coinService = coinService;
            _raidService = raidService;
            _betManager = betManager;
            _logger = logger;
        }

        private CoinAccount Account(ulong userId) => _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == userId);

        /// <summary>The channel a heist's dashboard is in, or null when it's over.</summary>
        public IMessageChannel DashboardChannel(string heistId)
        {
            lock (_sync) return _heists.TryGetValue(heistId, out var live) ? live.Dashboard.Channel : null;
        }

        private bool BeingRobbed(ulong userId) => _heists.Values.Any(h => h.Session.TargetId == userId);

        /// <summary>Plans a heist on <paramref name="target"/> and posts its dashboard in <paramref name="channel"/>.</summary>
        public async Task<string> Plan(CoinAccount leader, CoinAccount target, IMessageChannel channel, double stakeMultiple = 1, double stakeAmount = 0)
        {
            Live live;
            lock (_sync)
            {
                if (_betManager.InitiatedBetUserIds.Contains(leader.UserId)) return "Finish your bet before planning a job.";
                if (_betManager.InitiatedBetUserIds.Contains(target.UserId)) return $"{target.Name} has a bet open. Try again when it's done.";
                if (_heists.Values.Any(h => h.Session.IsMember(leader.UserId))) return "You're already in a job. Finish that one first.";
                if (BeingRobbed(target.UserId)) return $"Someone's already robbing {target.Name}. Join their crew, or wait.";
                HeistSession session;
                try
                {
                    session = _raidService.PlanHeist(leader, target, DateTime.UtcNow, stakeMultiple, stakeAmount);
                }
                catch (BadInputException ex)
                {
                    return ex.Message;
                }
                live = new Live { Session = session, Dashboard = new LiveMessage(channel), Deadline = DateTime.UtcNow + PlanningTime, Season = _coinService.GetAll() };
                _heists[session.Id] = live;
            }
            await live.Gate.WaitAsync();
            try
            {
                await Publish(live);
                Schedule(live, PlanningTime);
            }
            finally
            {
                live.Gate.Release();
            }
            return null;
        }

        /// <summary>Whether a Vault job is being planned or run right now.</summary>
        public bool VaultOpen
        {
            get { lock (_sync) return _heists.Values.Any(h => h.Session.IsVault); }
        }

        /// <summary>
        /// Opens the Vault for <see cref="RaidRules.VaultPlanningTime"/>: its dashboard goes in <paramref name="main"/>, and a note with a Join button
        /// in every other channel. The first to join leads (decides when to run; can only break in early once the crew is full, so a player online when it opens can't take it alone). A leader who can't go at break-in is dropped and the next member leads. Nobody joining closes it quietly.
        /// </summary>
        public async Task<bool> OpenVault(IMessageChannel main, IEnumerable<IMessageChannel> others)
        {
            Live live;
            lock (_sync)
            {
                if (_heists.Values.Any(h => h.Session.IsVault)) return false;
                var session = _raidService.PlanVault(_coinService.JackpotPool);
                if (session == null) return false;
                live = new Live { Session = session, Dashboard = new LiveMessage(main), Deadline = DateTime.UtcNow + RaidRules.VaultPlanningTime, Season = _coinService.GetAll() };
                _heists[session.Id] = live;
            }
            await live.Gate.WaitAsync();
            try
            {
                await Publish(live);
                var join = new ComponentBuilder().WithButton("Join the Vault job", ComponentId.Build(HeistView.Prefix, "join", live.Session.Id), ButtonStyle.Success).Build();
                foreach (var channel in others)
                {
                    try
                    {
                        await channel.SendMessageAsync($"🏦 **The Vault is open** for {RaidRules.VaultPlanningTime.TotalMinutes:0} minutes, in **#{main.Name}**: rob the jackpot together " +
                            $"(each room {RaidRules.VaultRoomJackpotShare:0%} of it, up to {HeistSession.VaultCrew} of you). Join from here.", components: join);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Couldn't announce the Vault in {Channel}", channel.Id);
                    }
                }
                Schedule(live, RaidRules.VaultPlanningTime);
                KeepVaultInView(live);
                return true;
            }
            finally
            {
                live.Gate.Release();
            }
        }

        /// <summary>Handles a dashboard button. <paramref name="choice"/> is "split" or "betray" at the getaway.</summary>
        public async Task<string> Act(string heistId, string action, ulong userId, string userName, string choice = null)
        {
            Live live;
            lock (_sync)
                if (!_heists.TryGetValue(heistId, out live)) return "That job is over.";
            await live.Gate.WaitAsync();
            try
            {
                lock (_sync)
                    if (!_heists.ContainsKey(heistId)) return "That job is over.";
                var s = live.Session;
                var target = Account(s.TargetId);
                if (target == null && !s.IsVault) return "Their account is gone.";
                switch (action)
                {
                    case "join":
                    {
                        if (_betManager.InitiatedBetUserIds.Contains(userId)) return "Finish your bet before joining a job.";
                        var member = await _coinService.Get(userId, userName);
                        lock (_sync)
                        {
                            if (_heists.Values.Any(h => h != live && h.Session.IsMember(userId))) return "You're already in another job.";
                            try { _raidService.JoinHeist(s, member, target, DateTime.UtcNow); }
                            catch (BadInputException ex) { return ex.Message; }
                        }
                        await Publish(live);
                        return null;
                    }
                    case "stake":
                    {
                        if (!double.TryParse(choice, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double multiple)) return "Pick a stake from the menu.";
                        var member = Account(userId);
                        if (member == null) return "Join the crew first.";
                        string refused = null;
                        lock (_sync)
                        {
                            try { _raidService.SetStake(s, member, multiple); }
                            catch (BadInputException ex) { refused = ex.Message; }
                        }
                        if (refused == null)
                        {
                            //everyone's cut just changed: give the crew a moment to see it before anyone can break in
                            var now = DateTime.UtcNow;
                            live.NoBreakInBefore = now + StakeNotice;
                            if (live.Deadline < live.NoBreakInBefore)
                            {
                                live.Version++;
                                live.Deadline = live.NoBreakInBefore;
                                Schedule(live, StakeNotice);
                            }
                        }
                        await Publish(live); //a refused pick redraws the menu too, so it doesn't keep showing the refused stake
                        return refused;
                    }
                    case "go":
                        if (s.Stage != HeistStage.Planning) return "They're already inside.";
                        if (s.Members.Count == 0) return "Nobody's in the crew yet. Join first.";
                        if (userId != s.LeaderId) return $"Only {s.LeaderName} can break in.";
                        if (DateTime.UtcNow < live.NoBreakInBefore) return $"Someone just changed their stake. Give the crew {HeistView.Wait(live.NoBreakInBefore - DateTime.UtcNow)} to see their cut.";
                        if (s.IsVault && s.Members.Count < s.Capacity) return $"The Vault waits for everyone who wants in: it breaks in by itself, or once the crew is full ({s.Capacity}).";
                        return await BreakIn(live, byTimer: false);
                    case "cancel":
                        if (s.IsVault) return "The Vault can't be called off. It closes by itself if nobody joins.";
                        if (userId != s.LeaderId) return $"Only {s.LeaderName} can call it off.";
                        if (s.Stage != HeistStage.Planning) return "Too late to call it off: you're inside.";
                        s.CallOff();
                        await Finish(live);
                        return null;
                    case "run":
                        if (userId != s.LeaderId) return $"Only {s.LeaderName} decides when to run.";
                        if (s.Stage != HeistStage.Deciding) return "Not now.";
                        s.Run();
                        await Advance(live);
                        return null;
                    case "deeper":
                        if (userId != s.LeaderId) return $"Only {s.LeaderName} decides whether to go deeper.";
                        try { _raidService.GoDeeper(s); }
                        catch (BadInputException ex) { return ex.Message; }
                        await Advance(live);
                        return null;
                    case "choose":
                        if (!s.IsMember(userId)) return "You're not in this crew.";
                        if (!s.Choose(userId, choice == "betray")) return "Too late to choose.";
                        if (s.EveryoneChose)
                        {
                            s.Finish();
                            await Finish(live);
                        }
                        else
                        {
                            live.Version++;
                            await Publish(live);
                            Schedule(live, live.Deadline - DateTime.UtcNow);
                        }
                        return choice == "betray"
                            ? "🔪 You'll betray them. (You can still change your mind until the getaway ends.)"
                            : "🤝 You'll split it. (You can still change your mind until the getaway ends.)";
                }
                return "That button doesn't do anything any more.";
            }
            finally
            {
                live.Gate.Release();
            }
        }

        /// <summary>
        /// The leader (or the planning timer) breaks in. Caller holds the heist's gate. When the timer can't go (the leader or the target has a
        /// bet open) it tries again in <see cref="PlanningRetry"/>, and after <see cref="PlanningRetries"/> tries calls the job off, so a heist
        /// never hangs in planning.
        /// </summary>
        private async Task<string> BreakIn(Live live, bool byTimer)
        {
            var s = live.Session;
            if (s.Stage != HeistStage.Planning) return "They're already inside.";
            var target = Account(s.TargetId);
            if (s.IsVault && s.Members.Count == 0)
            {
                s.CallOff();
                await Finish(live, "Nobody joined, so the Vault closed.");
                return null;
            }
            //the Vault never waits on its leader: one with a bet open just drops out below and the next member leads
            string wait = !s.IsVault && _betManager.InitiatedBetUserIds.Contains(s.LeaderId) ? $"{s.LeaderName} has a bet open."
                : !s.IsVault && _betManager.InitiatedBetUserIds.Contains(s.TargetId) ? $"{s.TargetName} has a bet open."
                : null;
            if (wait != null)
            {
                if (!byTimer) return wait + " Try again when it's done.";
                if (++live.Retries > PlanningRetries)
                {
                    s.CallOff();
                    await Finish(live, wait + " The job was called off.");
                    return null;
                }
                live.Version++;
                live.Deadline = DateTime.UtcNow + PlanningRetry;
                await Publish(live, note: wait + $" Trying again in {PlanningRetry.TotalSeconds:0}s.");
                Schedule(live, PlanningRetry);
                return null;
            }
            List<CoinAccount> members;
            lock (_sync)
            {
                //anyone else with a bet open drops out, and so does anyone whose account went
                members = s.Members.Select(m => Account(m.UserId)).Where(a => a != null)
                    .Where(a => (!s.IsVault && a.UserId == s.LeaderId) || !_betManager.InitiatedBetUserIds.Contains(a.UserId)).ToList();
                s.Members.RemoveAll(m => members.All(a => a.UserId != m.UserId));
                try
                {
                    _raidService.BreakIn(s, members, target, DateTime.UtcNow);
                }
                catch (BadInputException ex)
                {
                    if (s.Stage != HeistStage.Planning) return ex.Message;
                    s.CallOff();
                    wait = ex.Message;
                }
            }
            if (s.End == HeistEnd.CalledOff)
            {
                await Finish(live, wait);
                return wait;
            }
            await Advance(live);
            return null;
        }

        /// <summary>After a roll or a run: show it, and set the next timer or end it. Caller holds the heist's gate.</summary>
        private async Task Advance(Live live)
        {
            var s = live.Session;
            live.Picture = DrawLastRoll(s);
            if (s.Stage == HeistStage.Done)
            {
                await Finish(live);
                return;
            }
            var wait = s.Stage == HeistStage.Getaway ? GetawayTime : DecideTime;
            live.Version++;
            live.Deadline = DateTime.UtcNow + wait;
            await Publish(live);
            Schedule(live, wait);
        }

        /// <summary>Settles the money, shows the result, pings the target and forgets the heist. Caller holds the heist's gate.</summary>
        private async Task Finish(Live live, string note = null)
        {
            var s = live.Session;
            lock (_sync) _heists.Remove(s.Id);
            live.Version++;
            RaidService.HeistSettlement settled = null;
            var target = Account(s.TargetId);
            var members = s.Members.Select(m => Account(m.UserId)).Where(a => a != null).ToList();
            if (!ReferenceEquals(live.Season, _coinService.GetAll()))
            {
                note = "A new season started, so nothing changed hands.";
            }
            else if ((target != null || s.IsVault) && s.End != HeistEnd.CalledOff)
            {
                try
                {
                    settled = _raidService.SettleHeist(s, members, target, DateTime.UtcNow);
                    await _coinService.Update();
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Settling heist {Id} failed", s.Id);
                }
            }
            await Publish(live, settled, note);

            if (settled == null || s.End == HeistEnd.CalledOff || s.Rolls.Count == 0 || s.IsVault) return;
            try
            {
                string line = s.GotAway && settled.Payouts.Count > 0
                    ? $"<@{s.TargetId}> a crew led by {s.LeaderName} robbed you of {RaidService.Money(settled.Taken + settled.BountyTaken)}."
                    : s.End == HeistEnd.Caught
                        ? $"<@{s.TargetId}> a crew led by {s.LeaderName} broke in but got caught: you keep {RaidService.Money(settled.StakesLost)} of their stakes."
                        : s.GotAway
                            ? $"<@{s.TargetId}> a crew led by {s.LeaderName} broke in and got out, but found nothing to take."
                            : $"<@{s.TargetId}> a crew broke into your place but fought over the bag and dropped it.";
                var components = s.GotAway && settled.Payouts.Count > 0 && !s.IsRevenge
                    ? new ComponentBuilder().WithButton("🔥 Revenge…", ComponentId.Build(MoneyComponents.Raid, "revenge", s.TargetId.ToString(), s.LeaderId.ToString()), ButtonStyle.Danger).Build()
                    : null;
                await live.Dashboard.Channel.SendMessageAsync(line, components: components, allowedMentions: new AllowedMentions { UserIds = new List<ulong> { s.TargetId } });
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Couldn't tell the target about heist {Id}", s.Id);
            }
        }

        /// <summary>When the timer runs out: planning breaks in, an undecided leader grabs the bag, the getaway ends with the undecided splitting.</summary>
        private void Schedule(Live live, TimeSpan wait)
        {
            int version = live.Version;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
                    await live.Gate.WaitAsync();
                    try
                    {
                        lock (_sync)
                            if (live.Version != version || !_heists.ContainsKey(live.Session.Id)) return;
                        var s = live.Session;
                        switch (s.Stage)
                        {
                            case HeistStage.Planning:
                                await BreakIn(live, byTimer: true);
                                break;
                            case HeistStage.Deciding:
                                s.Run();
                                await Advance(live);
                                break;
                            case HeistStage.Getaway:
                                s.Finish();
                                await Finish(live);
                                break;
                        }
                    }
                    finally
                    {
                        live.Gate.Release();
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Heist timer failed");
                    await Abandon(live);
                }
            });
        }

        /// <summary>
        /// Reposts the Vault dashboard every <see cref="VaultRepostEvery"/> (a new message at the bottom, the old one deleted) so gambling
        /// can't bury it. Runs until the Vault is over (<see cref="Finish"/> removes it from the heists).
        /// </summary>
        private void KeepVaultInView(Live live)
        {
            if (!live.Session.IsVault) return;
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    await Task.Delay(VaultRepostEvery);
                    lock (_sync)
                        if (!_heists.ContainsKey(live.Session.Id)) return;
                    await live.Gate.WaitAsync();
                    try
                    {
                        lock (_sync)
                            if (!_heists.ContainsKey(live.Session.Id)) return;
                        await Publish(live, bump: true);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Couldn't repost the Vault dashboard");
                    }
                    finally
                    {
                        live.Gate.Release();
                    }
                }
            });
        }

        /// <summary>
        /// A timer step failed: the heist ends with no money moved, so its crew aren't stuck "already in a job" and its target "already being
        /// robbed" until a restart.
        /// </summary>
        private async Task Abandon(Live live)
        {
            try
            {
                await live.Gate.WaitAsync();
                try
                {
                    lock (_sync)
                        if (!_heists.Remove(live.Session.Id)) return;
                    live.Version++;
                    await Publish(live, note: "Something went wrong, so the job ended. No money moved.", ended: true);
                }
                finally
                {
                    live.Gate.Release();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Couldn't end a failed heist");
            }
        }

        /// <param name="ended">The heist was abandoned mid-way: no countdown, no buttons.</param>
        private async Task Publish(Live live, RaidService.HeistSettlement settled = null, string note = null, bool ended = false, bool bump = false)
        {
            var s = live.Session;
            var frame = live.Dashboard.NewFrame();
            string text = ended ? "" : HeistView.Text(s, live.Deadline - DateTime.UtcNow, settled);
            if (note != null) text += $"{(text.Length > 0 ? "\n" : "")}❌ {note}";
            var embed = new EmbedBuilder().WithTitle(HeistView.Title(s)).WithDescription(text)
                .WithColor(s.End == HeistEnd.Caught || s.End == HeistEnd.Fought ? Color.Red : s.GotAway ? Color.Green : Color.DarkGrey);
            if (live.Picture != null) embed.WithImageUrl(frame.Add("heist", live.Picture));
            try
            {
                var components = ended ? new ComponentBuilder().Build() : HeistView.Buttons(s);
                if (bump) await live.Dashboard.BumpAsync(frame, new[] { embed.Build() }, components); //a new message at the bottom, the old one deleted
                else await live.Dashboard.PublishAsync(frame, new[] { embed.Build() }, components);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Couldn't publish heist {Id}", s.Id);
            }
        }

        /// <summary>The last room as a picture: the leader's crew card against the room and the target's best card. Null if it can't be drawn.</summary>
        private byte[] DrawLastRoll(HeistSession s)
        {
            var roll = s.Rolls.LastOrDefault();
            if (roll == null) return null;
            try
            {
                var leader = Account(s.LeaderId);
                var target = Account(s.TargetId);
                var lead = leader?.Cards.FirstOrDefault(c => c.Id == s.Members[0].LeadCardId);
                var guard = target == null ? null : GangRules.Defenders(target.Cards).FirstOrDefault();
                var room = s.Rooms[roll.Room];
                var scene = new RaidScene
                {
                    Attacker = new RaidSide { Name = lead?.Name ?? s.LeaderName, Kind = $"CREW OF {s.Members.Count}", Level = lead?.Level ?? 0, Rarity = lead?.Rarity ?? CardRarity.Common, Power = roll.Attack, ArtPath = lead?.FilePath, Winner = roll.Won },
                    Defender = new RaidSide { Name = guard?.Name ?? s.TargetName, Kind = room.Kind, Level = guard?.Level ?? 0, Rarity = guard?.Rarity ?? CardRarity.Common, Power = roll.Defence, ArtPath = guard?.FilePath, Winner = !roll.Won },
                    Banner = roll.Won ? $"ROOM {roll.Room + 1} CLEARED" : "CAUGHT",
                    Won = roll.Won,
                    Needed = roll.Needed,
                    Roll = roll.Roll,
                    Footer = roll.Won ? $"BAG {RaidService.Money(s.Bag)}" : "BAG DROPPED",
                };
                using var png = RaidRenderer.Render(scene);
                return png.ToArray();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Couldn't draw the heist picture");
                return null;
            }
        }
    }
}
