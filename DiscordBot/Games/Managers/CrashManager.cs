using Discord;
using DiscordBot.Exceptions;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Managers
{
    /// <summary>One player's launch. Lives in memory; it's over in under a minute.</summary>
    public sealed class CrashRound
    {
        public ulong UserId { get; init; }
        public string Name { get; init; }
        public double Bet { get; init; }
        public double CrashAt { get; init; }
        public double? AutoCashOut { get; init; }
        public DateTime LaunchedAt { get; init; }
        public IUserMessage Message { get; set; }
        /// <summary>
        /// The multiplier on the last frame that reached the channel (1.00 on the launch frame). A click pays this, not the clock,
        /// because the clock runs ahead of what Discord shows. Only set under <see cref="Gate"/>, after the edit went through.
        /// </summary>
        public double Shown { get; set; } = 1.00;
        public bool Finished { get; set; }
        /// <summary>One settle at a time: a click and the loop can't both pay.</summary>
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);
    }

    /// <summary>
    /// Crash's money and flow. The bet goes through <see cref="BetManager"/> like every other game (daily roll, jackpot, stats,
    /// 25% of losses into the jackpot), and the round's message is edited as the rocket climbs.
    /// </summary>
    public class CrashManager
    {
        public const string ComponentGame = "crash";
        private readonly CoinService _coinService;
        private readonly BetManager _betManager;
        private readonly ILogger<CrashManager> _logger;
        private readonly ConcurrentDictionary<ulong, CrashRound> _rounds = new ConcurrentDictionary<ulong, CrashRound>();

        /// <summary>This many frames in a row that Discord refused end the round (at the clock), so a dead message can't keep it open.</summary>
        public const int MaxFailedFrames = 5;
        /// <summary>How often the message is edited. Tests make it short.</summary>
        public TimeSpan TickEvery { get; set; } = CrashGame.TickEvery;
        /// <summary>The clock the rocket climbs by. Tests set their own.</summary>
        public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

        public CrashManager(CoinService coinService, BetManager betManager, ILogger<CrashManager> logger)
        {
            _coinService = coinService;
            _betManager = betManager;
            _logger = logger;
        }

        /// <summary>Takes the bet and launches. The round runs in the background until it crashes or is cashed out.</summary>
        public async Task Launch(CoinAccount account, double bet, double? autoCashOut, IMessageChannel channel, Random random = null)
        {
            if (_rounds.ContainsKey(account.UserId))
                throw new BadInputException("You've already got a rocket in the air, you lunatic. Cash out or watch it burn first.");
            await _betManager.InitiateBet(account, bet);
            var round = new CrashRound
            {
                UserId = account.UserId,
                Name = account.Name,
                Bet = bet,
                CrashAt = CrashGame.CrashPoint((random ?? Random.Shared).NextDouble()),
                AutoCashOut = autoCashOut,
                LaunchedAt = Now(),
            };
            try
            {
                round.Message = await channel.SendMessageAsync(embed: Flying(round, 1.00), components: CashOutButton(round));
            }
            catch (Exception ex)
            {
                //no message means no Cash out button, so the player could never play the round: give the stake back
                _logger.LogWarning(ex, "Crash message failed; refunding the stake");
                await _betManager.CancelBet(account.UserId, account.Name, bet);
                throw new BadInputException("I couldn't post the rocket here (check my Send Messages and Embed Links permissions). Your bet was returned.");
            }
            //only now can a button exist, so a click from an older flight can't reach this round while its message is still being sent
            _rounds[account.UserId] = round;
            _ = Task.Run(() => Fly(round));
        }

        private async Task Fly(CrashRound round)
        {
            try
            {
                int failedFrames = 0;
                while (!round.Finished)
                {
                    await Task.Delay(TickEvery);
                    double now = CrashGame.MultiplierAt(Now() - round.LaunchedAt);
                    if (now >= round.CrashAt || (round.AutoCashOut.HasValue && now >= round.AutoCashOut.Value) || now >= CrashGame.MaxMultiplier)
                    {
                        await Settle(round, clicked: false);
                        return;
                    }
                    try
                    {
                        await Tick(round, now);
                        failedFrames = 0;
                    }
                    catch (Exception ex) when (++failedFrames < MaxFailedFrames)
                    {
                        //one refused edit (a rate limit, a hiccup) is skipped: the player's click still pays the last frame that arrived
                        _logger.LogWarning(ex, "Crash frame for {User} failed ({Count} in a row)", round.UserId, failedFrames);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Crash round for {User} failed; settling", round.UserId);
                await Settle(round, clicked: false);
            }
        }

        /// <summary>
        /// One climbing frame. It holds the round's gate and checks <see cref="CrashRound.Finished"/> first, so a frame that was
        /// still being sent when the player cashed out can't land after the final screen and overwrite it.
        /// </summary>
        public static async Task Tick(CrashRound round, double now)
        {
            if (round.Message == null) return;
            await round.Gate.WaitAsync();
            try
            {
                if (round.Finished) return;
                await round.Message.ModifyAsync(m => m.Embed = Flying(round, now));
                round.Shown = now; //only once the player can actually see it
            }
            finally
            {
                round.Gate.Release();
            }
        }

        /// <summary>True while the player has a rocket in the air.</summary>
        public bool IsFlying(ulong userId) => _rounds.ContainsKey(userId);

        /// <summary>
        /// The Cash out button. It only ever ends the clicker's own rocket (rounds are keyed by player, so someone else pressing a
        /// button can't touch it), and when the click names a message it must be that rocket's message, so a button from an
        /// earlier flight can't cash a new one. False when there's nothing of theirs to cash out.
        /// </summary>
        public async Task<bool> CashOut(ulong userId, ulong? messageId = null)
        {
            if (!_rounds.TryGetValue(userId, out var round)) return false;
            if (messageId.HasValue && round.Message != null && round.Message.Id != messageId.Value) return false;
            return await Settle(round, clicked: true);
        }

        /// <summary>
        /// Ends the round once. A click pays the multiplier on the last frame the player saw (<see cref="CrashRound.Shown"/>),
        /// as long as that frame was below the crash point; a crash is only revealed by the next frame, so a click in between
        /// still pays what was on screen. The loop ends it at the auto cash-out, the cap or the crash, all by the clock.
        /// </summary>
        private async Task<bool> Settle(CrashRound round, bool clicked)
        {
            await round.Gate.WaitAsync();
            try
            {
                if (round.Finished) return false;
                round.Finished = true;
                _rounds.TryRemove(round.UserId, out _);

                double now = CrashGame.MultiplierAt(Now() - round.LaunchedAt);
                double? cashedAt = CashedAt(round, now, clicked);
                double winnings = cashedAt.HasValue ? Math.Floor(round.Bet * cashedAt.Value * 100) / 100 : 0;
                await _betManager.ResolveBet(round.UserId, round.Name, round.Bet, winnings, game: "Crash");
                CoinAccount account = await _coinService.Get(round.UserId, round.Name);
                string extra = string.Join("\n", new[] { _betManager.TakeDailyRoll(round.UserId)?.ToString(), _betManager.TakeJackpotWin(round.UserId) }
                    .Where(x => !string.IsNullOrEmpty(x)));
                if (round.Message != null)
                {
                    var embed = cashedAt.HasValue ? Landed(round, cashedAt.Value, winnings, account.NetWorth, extra) : Crashed(round, account.NetWorth, extra);
                    //the final screen is what takes the live button away, so a refused edit is tried once more
                    for (int attempt = 1; ; attempt++)
                    {
                        try
                        {
                            await round.Message.ModifyAsync(m => { m.Embed = embed; m.Components = AgainButton(round); });
                            break;
                        }
                        catch (Exception ex) when (attempt < 2)
                        {
                            _logger.LogWarning(ex, "Final crash screen for {User} failed; trying again", round.UserId);
                            await Task.Delay(500);
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Settling a crash round for {User} failed", round.UserId);
                return true; //the round is over (and its bet closed or logged) either way
            }
            finally
            {
                round.Gate.Release();
            }
        }

        /// <summary>
        /// Where the round ended for the player, or null when it blew up first. An auto cash-out the rocket got to pays at the
        /// target, even if the loop noticed a moment late; reaching the cap pays the cap. A click pays the frame on screen
        /// (<see cref="CrashRound.Shown"/>) if it was below the crash point, so what the player sees is what they get (the payback
        /// stays <see cref="CrashGame.HouseEdge"/> under 100%: every frame is only ever sent while the rocket is still up). With no
        /// message to show (the send failed) the clock stands in. The loop failing pays the clock if it hasn't blown yet.
        /// </summary>
        public static double? CashedAt(CrashRound round, double now, bool clicked = false)
        {
            if (round.AutoCashOut is double auto && auto <= round.CrashAt && auto <= now) return auto;
            if (now >= CrashGame.MaxMultiplier && round.CrashAt >= CrashGame.MaxMultiplier) return CrashGame.MaxMultiplier;
            if (clicked)
            {
                double shown = round.Message == null ? now : round.Shown;
                return shown < round.CrashAt ? shown : null;
            }
            if (now < round.CrashAt) return now;
            return null;
        }

        // ---- the message

        private static string Bar(double multiplier)
        {
            int filled = (int)Math.Clamp(Math.Round(Math.Log(multiplier) / Math.Log(CrashGame.MaxMultiplier) * 12), 0, 12);
            return new string('▰', filled) + new string('▱', 12 - filled);
        }

        private static Embed Flying(CrashRound r, double now)
        {
            string auto = r.AutoCashOut.HasValue ? $"\nAuto cash-out at **{r.AutoCashOut.Value:0.00}x**." : "";
            return new EmbedBuilder()
                .WithTitle($"🚀 {r.Name}'s rocket · {Money.Format(r.Bet)} on board")
                .WithDescription($"# {now:0.00}x\n{Bar(now)} 🚀\nCash out for **{Money.Format(Math.Floor(r.Bet * now * 100) / 100)}**, what you see is what you get. It could blow any second.{auto}")
                .WithColor(Color.Gold)
                .Build();
        }

        private static Embed Landed(CrashRound r, double at, double winnings, double cash, string extra) => new EmbedBuilder()
            .WithTitle($"💰 {r.Name} bailed out at {at:0.00}x")
            .WithDescription($"Took **{Money.Format(winnings)}** ({Money.Signed(winnings - r.Bet)}). The rocket went on to {(r.CrashAt >= CrashGame.MaxMultiplier ? "the fucking moon" : $"blow at {r.CrashAt:0.00}x")}.\nCash: {Money.Format(cash)}" + (extra.Length > 0 ? "\n" + extra : ""))
            .WithColor(Color.Green)
            .Build();

        private static Embed Crashed(CrashRound r, double cash, string extra) => new EmbedBuilder()
            .WithTitle(r.CrashAt <= 1 ? $"💥 Blew up on the launch pad" : $"💥 CRASHED at {r.CrashAt:0.00}x")
            .WithDescription($"{r.Name} got greedy and lost **{Money.Format(r.Bet)}**. Should've bailed, dickhead.\nCash: {Money.Format(cash)}" + (extra.Length > 0 ? "\n" + extra : ""))
            .WithColor(Color.Red)
            .Build();

        private static MessageComponent CashOutButton(CrashRound r) => new ComponentBuilder()
            .WithButton("💰 Cash out", ComponentId.Build(ComponentGame, "out", r.UserId.ToString()), ButtonStyle.Success)
            .Build();

        private static MessageComponent AgainButton(CrashRound r) => new ComponentBuilder()
            .WithButton($"🚀 Again · {Money.Format(r.Bet)}", ComponentId.Build(ComponentGame, "again", r.UserId.ToString(), r.Bet.ToString(System.Globalization.CultureInfo.InvariantCulture),
                r.AutoCashOut?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""), ButtonStyle.Primary)
            .Build();
    }
}
