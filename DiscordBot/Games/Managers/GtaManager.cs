using Discord;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Managers
{
    /// <summary>
    /// `.gta`'s money and flow. The stake is taken through <see cref="BetManager"/> when the job starts (so the daily roll, jackpot,
    /// stats and challenges behave like any game) and settled once, when the haul is sold, the player is caught or the job goes idle.
    /// Every move is decided by <see cref="GtaRun"/> first and only then shown, so a failed edit can't change a result or lose money.
    /// </summary>
    public class GtaManager
    {
        public const string ComponentGame = GtaView.Prefix;
        private readonly CoinService _coinService;
        private readonly BetManager _betManager;
        private readonly ILogger<GtaManager> _logger;
        private readonly ConcurrentDictionary<ulong, GtaSession> _sessions = new ConcurrentDictionary<ulong, GtaSession>();
        private readonly Random _random = new Random();

        public GtaManager(CoinService coinService, BetManager betManager, ILogger<GtaManager> logger)
        {
            _coinService = coinService;
            _betManager = betManager;
            _logger = logger;
        }

        /// <summary>How long the "jimmying the lock…" frame stays up before the result (the result is already decided).</summary>
        public TimeSpan SuspenseDelay { get; set; } = TimeSpan.FromSeconds(1.2);
        /// <summary>A uniform number in [0, 1) for every gamble. Replaceable, so tests can decide them.</summary>
        public Func<double> NextRoll { get; set; } = () => Random.Shared.NextDouble();

        public bool IsPlaying(ulong userId) => _sessions.ContainsKey(userId);
        public GtaSession SessionOf(ulong userId) => _sessions.TryGetValue(userId, out var s) ? s : null;

        /// <summary>Takes the stake and posts the job. The job waits for the player's clicks (and is sold off if they walk away).</summary>
        public async Task Start(CoinAccount account, double bet, IMessageChannel channel)
        {
            if (_sessions.ContainsKey(account.UserId))
                throw new BadInputException("You've already got a job going. Finish it at the chop shop first.");
            double share = Money.ShareOf(bet, account.NetWorth);
            await _betManager.InitiateBet(account, bet);
            var session = new GtaSession(account.UserId, account.Name, bet, channel, _random) { BetShare = share };
            _sessions[account.UserId] = session;
            try
            {
                session.Message = await channel.SendMessageAsync(embed: GtaView.Playing(session), components: GtaView.Buttons(session));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Posting a GTA job failed; giving the stake back");
                _sessions.TryRemove(account.UserId, out _);
                await _betManager.CancelBet(account.UserId, account.Name, bet);
                throw new BadInputException("I couldn't post the job, so your stake is back.");
            }
        }

        // ---- the moves

        public Task Steal(ulong userId, ulong messageId, int carId) => Play(userId, messageId, session =>
        {
            var car = session.Street.FirstOrDefault(c => c.Id == carId) ?? throw new BadInputException("That car's gone.");
            return (session.Run.Steal(car, NextRoll()), GtaFlavor.Suspense(GtaStepKind.Steal, car, null), true);
        });

        public Task Chase(ulong userId, ulong messageId, int moveId) => Play(userId, messageId, session =>
        {
            var move = GtaGame.MoveById(moveId) ?? throw new BadInputException("That's not a way out.");
            return (session.Run.Chase(move, NextRoll()), GtaFlavor.Suspense(GtaStepKind.Chase, null, move), true);
        });

        public Task Race(ulong userId, ulong messageId) => Play(userId, messageId, session =>
            (session.Run.Race(NextRoll()), GtaFlavor.Suspense(GtaStepKind.Race, null, null), false));

        public Task Respray(ulong userId, ulong messageId) => Play(userId, messageId, session => (session.Run.Respray(), null, false));

        public Task Surrender(ulong userId, ulong messageId) => Play(userId, messageId, session => (session.Run.Surrender(), null, false));

        /// <summary>The chop shop: sells the haul and ends the job.</summary>
        public async Task Sell(ulong userId, ulong messageId)
        {
            var session = Find(userId, messageId);
            await session.Gate.WaitAsync();
            try
            {
                if (session.Finished) throw new BadInputException("That job's over.");
                await SettleSold(session, session.Run.Sell(), "");
            }
            finally
            {
                session.Gate.Release();
            }
        }

        /// <summary>
        /// Runs one move under the job's gate: the rules decide it, the log and career are updated, a suspense frame shows, then the result
        /// (or the end screen, when the job is over: caught, or a haul at the cap that the fence buys on the spot).
        /// </summary>
        private async Task Play(ulong userId, ulong messageId, Func<GtaSession, (GtaStep Step, string Suspense, bool MovesOn)> move)
        {
            var session = Find(userId, messageId);
            await session.Gate.WaitAsync();
            try
            {
                if (session.Finished) throw new BadInputException("That job's over.");
                var (step, suspense, movesOn) = move(session); //an illegal move throws here and changes nothing
                session.LastActivity = DateTime.UtcNow;
                try
                {
                    //bookkeeping and wording: the move is already decided, so a failure here must not stop it being settled below
                    Record((await _coinService.Get(userId, session.Name)).Stats.Gta, step);
                    session.AddLog(GtaFlavor.Describe(step, _random));
                    if (step.Survived && movesOn) session.MoveOn(_random);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Recording a GTA move for {User} failed", userId);
                }

                if (suspense != null && SuspenseDelay > TimeSpan.Zero)
                {
                    await TryEdit(session, GtaView.Suspense(session, suspense), null);
                    await Task.Delay(SuspenseDelay);
                }

                if (session.Run.Busted)
                    await SettleBusted(session);
                else if (session.Run.AtCap)
                    await SettleSold(session, session.Run.Sell(force: true), $"\n🏦 The haul hit the {GtaGame.MaxMultiple:0}x cap, so the fence bought the lot on the spot.");
                else
                    await TryEdit(session, GtaView.Playing(session), GtaView.Buttons(session));
            }
            finally
            {
                session.Gate.Release();
            }
        }

        /// <summary>Counts what a step did on the player's career.</summary>
        public static void Record(GtaRecord record, GtaStep step)
        {
            switch (step.Kind)
            {
                case GtaStepKind.Steal when step.Survived: record.Stole(step.Car); break;
                case GtaStepKind.Chase when step.Survived: record.ChaseEscapes++; break;
                case GtaStepKind.Race: if (step.Survived) record.RacesWon++; else record.RacesLost++; break;
                case GtaStepKind.Surrender: record.Surrenders++; break;
            }
        }

        // ---- the end

        private async Task SettleSold(GtaSession session, double paid, string why)
        {
            paid = GtaGame.Cents(paid);
            CoinAccount account = await _coinService.Get(session.UserId, session.Name); //before the job is closed, so a failure here leaves it to be retried
            session.Finished = true;
            _sessions.TryRemove(session.UserId, out _);
            account.Stats.Gta.Getaways++;
            account.Stats.Gta.BestHaul = Math.Max(account.Stats.Gta.BestHaul, paid);
            string extra = await Resolve(session, paid);
            await TryEdit(session, GtaView.Sold(session, paid, account.NetWorth, extra, why), GtaView.Again(session.UserId, session.BetShare));
        }

        private async Task SettleBusted(GtaSession session)
        {
            CoinAccount account = await _coinService.Get(session.UserId, session.Name);
            session.Finished = true;
            _sessions.TryRemove(session.UserId, out _);
            account.Stats.Gta.Busts++;
            string extra = await Resolve(session, 0);
            await TryEdit(session, GtaView.Busted(session, account.NetWorth, extra), GtaView.Again(session.UserId, session.BetShare));
        }

        /// <summary>The one place the job's money moves: the stake is settled as a normal bet that paid <paramref name="paid"/>.</summary>
        private async Task<string> Resolve(GtaSession session, double paid)
        {
            try
            {
                await _betManager.ResolveBet(session.UserId, session.Name, session.Run.Bet, paid, game: "GTA");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Settling a GTA job for {User} failed", session.UserId);
            }
            return string.Join("\n", new[] { _betManager.TakeDailyRoll(session.UserId)?.ToString(), _betManager.TakeJackpotWin(session.UserId) }.Where(x => !string.IsNullOrEmpty(x)));
        }

        /// <summary>
        /// Called every minute: a job nobody has touched for <see cref="GtaGame.IdleLimit"/> is closed for them. With no car yet the stake
        /// goes back; otherwise the haul is sold (after the surrender fee if the cops were on them, so walking away is never a way to skip it).
        /// Returns how many were closed.
        /// </summary>
        public async Task<int> ExpireIdle(DateTime utcNow)
        {
            int closed = 0;
            foreach (var session in _sessions.Values.Where(s => utcNow - s.LastActivity > GtaGame.IdleLimit).ToList())
            {
                if (!await session.Gate.WaitAsync(0)) continue; //a move is running right now
                try
                {
                    if (session.Finished || utcNow - session.LastActivity <= GtaGame.IdleLimit) continue;
                    try
                    {
                        await CloseIdle(session);
                        closed++;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Closing an idle GTA job for {User} failed", session.UserId);
                    }
                }
                finally
                {
                    session.Gate.Release();
                }
            }
            return closed;
        }

        private async Task CloseIdle(GtaSession session)
        {
            var run = session.Run;
            if (run.Busted) //a move that was caught but never got to settle
            {
                await SettleBusted(session);
                return;
            }
            if (!run.HasCar)
            {
                await _betManager.CancelBet(session.UserId, session.Name, run.Bet);
                session.Finished = true;
                _sessions.TryRemove(session.UserId, out _);
                CoinAccount account = await _coinService.Get(session.UserId, session.Name);
                await TryEdit(session, GtaView.Refunded(session, account.NetWorth), GtaView.Again(session.UserId, session.BetShare));
                return;
            }
            if (run.Hunted)
            {
                var fine = run.Surrender();
                session.AddLog(GtaFlavor.Describe(fine, _random));
                Record((await _coinService.Get(session.UserId, session.Name)).Stats.Gta, fine);
            }
            await SettleSold(session, run.Sell(), $"\n⏳ You walked away, so the fence sold it for you.");
        }

        // ---- plumbing

        private GtaSession Find(ulong userId, ulong messageId)
        {
            if (!_sessions.TryGetValue(userId, out var session) || session.Message == null || session.Message.Id != messageId)
                throw new BadInputException("That job's over. Start another with `.gta`.");
            return session;
        }

        /// <summary>Shows a frame. The result is already decided and any money is already settled, so a failed edit is only logged.</summary>
        private async Task TryEdit(GtaSession session, Embed embed, MessageComponent components)
        {
            if (session.Message == null) return;
            try
            {
                await session.Message.ModifyAsync(m =>
                {
                    m.Embed = embed;
                    m.Components = components ?? new ComponentBuilder().Build();
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Editing a GTA job for {User} failed", session.UserId);
            }
        }
    }
}
