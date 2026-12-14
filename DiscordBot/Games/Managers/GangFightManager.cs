using Discord;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Managers
{
    /// <summary>
    /// Runs gang fights (`.gangfight [ante]`): one lobby per channel with a live dashboard (<see cref="LiveMessage"/>, text in
    /// <see cref="GangFightView"/>), where up to <see cref="GangFight.MaxFighters"/> players put in the same ante and fight with their whole gangs.
    /// The host starts it, or it starts by itself after <see cref="GangFight.LobbyTime"/> (with too few fighters it closes and everyone is paid back).
    /// The rounds replay on the dashboard, then the winner is paid the pot less the jackpot's share through <see cref="BetManager"/> and the strongest
    /// cards earn XP. Each fight has its own gate, so every join, leave, start and timer step runs one at a time. Actions return a refusal to show
    /// the player privately, or null when they worked.
    /// </summary>
    public class GangFightManager
    {
        public const string GameName = "Gang fight";

        private sealed class Live
        {
            public GangFightSession Session;
            public LiveMessage Dashboard;
            public CoinAccounts Season;
            /// <summary>Whose bets are already settled (so a failure part way refunds only the rest).</summary>
            public readonly HashSet<ulong> Settled = new HashSet<ulong>();
            /// <summary>The season each fighter's ante was taken in: a refund into a later season would create money.</summary>
            public readonly Dictionary<ulong, CoinAccounts> PaidIn = new Dictionary<ulong, CoinAccounts>();
            public readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        }

        private readonly CoinService _coinService;
        private readonly BetManager _betManager;
        private readonly ILogger<GangFightManager> _logger;
        private readonly Random _random;
        private readonly Dictionary<string, Live> _fights = new Dictionary<string, Live>();
        /// <summary>When each player's fights that earned XP were (see <see cref="GangFight.XpFightsPerHour"/>). In memory, guarded by <see cref="_sync"/>.</summary>
        private readonly Dictionary<ulong, List<DateTime>> _xpFights = new Dictionary<ulong, List<DateTime>>();
        /// <summary>Guards <see cref="_fights"/>. Never held across an await.</summary>
        private readonly object _sync = new object();

        /// <summary>The pause between rounds (<see cref="GangFight.RoundPause"/>; the tests set it to nothing).</summary>
        public TimeSpan RoundPause { get; set; } = GangFight.RoundPause;
        /// <summary>How long a lobby waits (<see cref="GangFight.LobbyTime"/>; the tests shorten it).</summary>
        public TimeSpan LobbyTime { get; set; } = GangFight.LobbyTime;

        public GangFightManager(CoinService coinService, BetManager betManager, ILogger<GangFightManager> logger = null, Random random = null)
        {
            _coinService = coinService;
            _betManager = betManager;
            _logger = logger;
            _random = random ?? new Random();
        }

        /// <summary>Fights that are open or running, for tests.</summary>
        public int OpenFights { get { lock (_sync) return _fights.Count; } }

        /// <summary>The session with this id, for tests and the dashboard's buttons, or null when it's over.</summary>
        public GangFightSession Find(string fightId)
        {
            lock (_sync) return _fights.TryGetValue(fightId, out var live) ? live.Session : null;
        }

        /// <summary>Opens a lobby in <paramref name="channel"/> with <paramref name="host"/> in it. Returns a refusal, or null.</summary>
        public async Task<string> Open(CoinAccount host, double ante, IMessageChannel channel)
        {
            if (!double.IsFinite(ante) || ante < 1) return "The ante has to be at least a dollar.";
            ante = Math.Floor(ante * 100) / 100;
            Live live;
            lock (_sync)
            {
                if (_fights.Values.Any(f => f.Session.ChannelId == channel.Id))
                    return "There's a gang fight going on in this channel already. Join it with its button.";
                var session = new GangFightSession { ChannelId = channel.Id, HostId = host.UserId, Ante = ante, Stage = GangFightStage.Lobby, Deadline = DateTime.UtcNow + LobbyTime };
                live = new Live { Session = session, Dashboard = new LiveMessage(channel), Season = _coinService.GetAll() };
                _fights[session.Id] = live;
            }
            await live.Gate.WaitAsync();
            try
            {
                string refusal = await Enter(live, host);
                if (refusal != null)
                {
                    Remove(live);
                    return refusal;
                }
                await Publish(live);
                Schedule(live);
            }
            catch
            {
                //whatever went wrong, the channel isn't left locked and the host isn't left with a bet open
                await Abandon(live, "Something went wrong opening the fight.");
                throw;
            }
            finally
            {
                live.Gate.Release();
            }
            return null;
        }

        /// <summary>A button press: join, leave or start. Returns a refusal to show privately, or null.</summary>
        public async Task<string> Act(string fightId, string action, ulong userId, string userName)
        {
            Live live;
            lock (_sync)
            {
                if (!_fights.TryGetValue(fightId, out live)) return "That fight is over.";
            }
            await live.Gate.WaitAsync();
            try
            {
                var s = live.Session;
                lock (_sync)
                {
                    if (!_fights.ContainsKey(s.Id) || s.Stage != GangFightStage.Lobby) return "That fight has already started.";
                }
                switch (action)
                {
                    case "join":
                    {
                        if (s.Find(userId) != null) return "You're already in this fight.";
                        if (s.Fighters.Count >= GangFight.MaxFighters) return $"The fight is full ({GangFight.MaxFighters} gangs).";
                        var account = await _coinService.Get(userId, userName);
                        string refusal = await Enter(live, account);
                        if (refusal != null) return refusal;
                        await Publish(live);
                        return null;
                    }
                    case "leave":
                    {
                        var fighter = s.Find(userId);
                        if (fighter == null) return "You're not in this fight.";
                        await Refund(live, fighter);
                        s.Fighters.Remove(fighter);
                        if (s.Fighters.Count == 0)
                        {
                            s.Stage = GangFightStage.Done;
                            s.End = GangFightEnd.Cancelled;
                            s.CancelReason = "Everyone left, so the fight was called off.";
                            await Publish(live, ended: true);
                            Remove(live);
                            return null;
                        }
                        if (s.HostId == userId) s.HostId = s.Fighters[0].UserId; //the next one in is the host
                        await Publish(live);
                        return null;
                    }
                    case "start":
                    {
                        if (userId != s.HostId) return $"Only {s.Host?.Name} can start it early. It starts by itself in {RaidService.Wait(s.Deadline - DateTime.UtcNow)}.";
                        if (s.Fighters.Count < GangFight.MinFighters) return $"You need at least {GangFight.MinFighters} gangs to fight.";
                        try
                        {
                            await Fight(live);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogError(ex, "Starting a gang fight failed");
                            await Abandon(live, "Something went wrong, so the fight was called off. Anyone not yet paid got their ante back.");
                        }
                        return null;
                    }
                }
                return "That button doesn't do anything.";
            }
            finally
            {
                live.Gate.Release();
            }
        }

        /// <summary>Takes the ante and adds the player. Returns a refusal, or null.</summary>
        private async Task<string> Enter(Live live, CoinAccount account)
        {
            var s = live.Session;
            if (account.Cards.Count == 0) return "You need a gang to fight. Claim a card when one drops in chat.";
            double power = GangFight.GangPower(account.Cards);
            if (power <= 0) return "Your gang has no power.";
            //not enough for the ante? Put in everything you have, like an all-in in poker: you can then win from each gang only as much as you put in
            double stake = Math.Min(s.Ante, Math.Floor(account.NetWorth * 100) / 100);
            if (stake < GangFight.MinStake(s.Ante))
                return $"You need at least {Money.Format(GangFight.MinStake(s.Ante))} in cash to join (a tenth of the ante). You have {Money.Format(account.NetWorth)}.";
            try
            {
                await _betManager.InitiateBet(account, stake);
            }
            catch (BadInputException ex)
            {
                return ex.Message;
            }
            live.PaidIn[account.UserId] = _coinService.GetAll();
            s.Fighters.Add(new GangFightFighter { UserId = account.UserId, Name = account.Name, Power = power, Cards = account.Cards.Count, Stake = stake });
            return null;
        }

        private void Schedule(Live live)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(LobbyTime);
                    await live.Gate.WaitAsync();
                    try
                    {
                        lock (_sync)
                            if (!_fights.ContainsKey(live.Session.Id) || live.Session.Stage != GangFightStage.Lobby) return;
                        if (live.Session.Fighters.Count >= GangFight.MinFighters) await Fight(live);
                        else await Cancel(live);
                    }
                    finally
                    {
                        live.Gate.Release();
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Gang fight timer failed");
                    await Abandon(live, "Something went wrong, so the fight was called off. Anyone not yet paid got their ante back.");
                }
            });
        }

        /// <summary>Nobody (or only one) showed up: everyone gets their ante back.</summary>
        private async Task Cancel(Live live)
        {
            var s = live.Session;
            foreach (var f in s.Fighters.ToList()) await Refund(live, f);
            s.Stage = GangFightStage.Done;
            s.End = GangFightEnd.Cancelled;
            s.CancelReason = "Not enough gangs showed up, so everyone got their ante back.";
            await Publish(live, ended: true);
            Remove(live);
        }

        /// <summary>
        /// Gives back an ante that hasn't been settled: into the account, when it's still the season it was paid in (a `.clear coin` since made
        /// new accounts, and a refund there would create money, so the bet is only released).
        /// </summary>
        private async Task Refund(Live live, GangFightFighter f)
        {
            if (live.Settled.Contains(f.UserId) || !_betManager.InitiatedBetUserIds.Contains(f.UserId)) return;
            if (live.PaidIn.TryGetValue(f.UserId, out var season) && ReferenceEquals(season, _coinService.GetAll()))
                await _betManager.CancelBet(f.UserId, f.Name, f.Stake);
            else
                _betManager.InitiatedBetUserIds.Remove(f.UserId);
        }

        /// <summary>Plays the rounds on the dashboard, then settles. Runs under the fight's gate.</summary>
        private async Task Fight(Live live)
        {
            var s = live.Session;
            //their gangs as they are now (they may have trained or fused since joining)
            foreach (var f in s.Fighters)
            {
                var account = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == f.UserId);
                if (account != null && account.Cards.Count > 0)
                {
                    f.Power = GangFight.GangPower(account.Cards);
                    f.Cards = account.Cards.Count;
                }
            }
            s.Stage = GangFightStage.Fighting;
            s.Rounds.AddRange(GangFight.Run(s.Fighters, _random.NextDouble));
            await Publish(live);
            for (int i = 0; i < s.Rounds.Count; i++)
            {
                if (RoundPause > TimeSpan.Zero) await Task.Delay(RoundPause);
                s.RoundsShown = i + 1;
                if (i < s.Rounds.Count - 1) await Publish(live);
            }
            await Settle(live);
        }

        private async Task Settle(Live live)
        {
            var s = live.Session;
            var winnerId = s.Fighters.Select(f => f.UserId).Except(s.Rounds.Select(r => r.Eliminated)).Single();
            //every stake counts only up to the winner's (a short stack that wins takes from each gang what it put in itself, and the rest of theirs comes back)
            int winnerIndex = s.Fighters.FindIndex(f => f.UserId == winnerId);
            var split = GangFight.Split(s.Fighters.Select(f => f.Stake).ToList(), winnerIndex);
            s.Result = new GangFightResult { WinnerId = winnerId, Payout = split.Payout, WinnerMatched = split.Matched[winnerIndex] };

            var data = _coinService.GetAll();
            if (!ReferenceEquals(live.Season, data) || s.Fighters.Any(f => !live.PaidIn.TryGetValue(f.UserId, out var paid) || !ReferenceEquals(paid, data)))
            {
                //a new season began while they fought: the accounts are new, so nothing is paid or taken (those who joined after it get their ante back)
                foreach (var f in s.Fighters.ToList()) await Refund(live, f);
                s.Result = null;
                s.Stage = GangFightStage.Done;
                s.End = GangFightEnd.Cancelled;
                s.CancelReason = "A new season began, so the fight was called off.";
                await Publish(live, ended: true);
                Remove(live);
                return;
            }

            Exception failure = null;
            for (int i = 0; i < s.Fighters.Count; i++)
            {
                var f = s.Fighters[i];
                try
                {
                    //what nobody could match was never at risk: it goes straight back, and the bet that is settled (stats, jackpot roll, challenges) is only the matched part
                    if (split.Refunds[i] > 0)
                    {
                        var account = data.Accounts.FirstOrDefault(a => a.UserId == f.UserId);
                        if (account != null) account.NetWorth += split.Refunds[i];
                        s.Result.Refunded.Add($"{Format.Sanitize(f.Name)} {Money.Format(split.Refunds[i])}");
                    }
                    await _betManager.ResolveBet(f.UserId, f.Name, split.Matched[i], f.UserId == winnerId ? split.Payout : 0, updateRemote: false, feedJackpot: false, game: GameName);
                    live.Settled.Add(f.UserId);
                }
                catch (Exception ex)
                {
                    failure ??= ex;
                }
                //the first-gamble-of-the-day roll and a jackpot roll happen on every settled bet: show them, and never leave them for another game to show
                string roll = _betManager.TakeDailyRoll(f.UserId)?.ToString();
                string jackpot = _betManager.TakeJackpotWin(f.UserId);
                foreach (var note in new[] { roll, jackpot })
                    if (!string.IsNullOrWhiteSpace(note)) s.Result.Notes.Add($"**{Format.Sanitize(f.Name)}**: {note}");
            }
            //the jackpot's share of every ante (the winner's pot was paid less it). Prize money that was staked is burned, as in a lost bet
            for (int i = 0; i < s.Fighters.Count; i++)
            {
                var f = s.Fighters[i];
                var account = data.Accounts.FirstOrDefault(a => a.UserId == f.UserId);
                if (account == null) continue;
                double added = data.AddToJackpot(split.Rakes[i], account, spent: f.UserId == winnerId ? 0 : split.Matched[i]);
                account.Stats.MoneyFedToJackpot += added;
                s.Result.Rake += added;
            }

            //XP for the strongest cards, a lot for the winner and a little for the rest, but only for a real stake and a few fights an hour
            var now = DateTime.UtcNow;
            lock (_sync)
            {
                lock (RaidService.Sync)
                {
                    foreach (var f in s.Fighters)
                    {
                        var account = data.Accounts.FirstOrDefault(a => a.UserId == f.UserId);
                        if (account == null || split.Matched[s.Fighters.IndexOf(f)] < GangFight.XpMinAnte) continue;
                        if (!_xpFights.TryGetValue(f.UserId, out var recent)) _xpFights[f.UserId] = recent = new List<DateTime>();
                        recent.RemoveAll(t => now - t >= TimeSpan.FromHours(1));
                        if (recent.Count >= GangFight.XpFightsPerHour) continue;
                        recent.Add(now);
                        GangFight.AwardXp(GangFight.XpCards(account.Cards), f.UserId == winnerId ? GangFight.WinnerXp : GangFight.LoserXp, s.Result.LevelUps);
                        s.Result.XpFor.Add(f.Name);
                    }
                }
            }
            await _coinService.Update();

            s.Stage = GangFightStage.Done;
            s.End = GangFightEnd.Played;
            s.RoundsShown = s.Rounds.Count;
            await Publish(live, ended: true);
            Remove(live);
            if (failure != null) _logger?.LogError(failure, "Settling a gang fight failed for someone");
        }

        /// <summary>A step failed: everyone not yet settled gets their ante back, so nobody is stuck with a bet open.</summary>
        private async Task Abandon(Live live, string reason)
        {
            try
            {
                var s = live.Session;
                foreach (var f in s.Fighters.ToList()) await Refund(live, f);
                s.Stage = GangFightStage.Done;
                s.End = GangFightEnd.Cancelled;
                s.CancelReason = reason;
                await Publish(live, ended: true);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Couldn't abandon a gang fight");
            }
            finally
            {
                Remove(live);
            }
        }

        private void Remove(Live live)
        {
            lock (_sync) _fights.Remove(live.Session.Id);
        }

        private async Task Publish(Live live, bool ended = false)
        {
            var s = live.Session;
            var frame = live.Dashboard.NewFrame();
            try
            {
                await live.Dashboard.PublishAsync(frame, new[] { GangFightView.Build(s, s.Deadline - DateTime.UtcNow) }, ended ? new ComponentBuilder().Build() : GangFightView.Buttons(s));
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Couldn't publish gang fight {Id}", s.Id);
            }
        }
    }
}
