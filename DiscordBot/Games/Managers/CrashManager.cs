using Discord;
using DiscordBot.Exceptions;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Managers
{
    /// <summary>
    /// Crash's money and result message. A launch takes the bet, draws the crash point and settles through <see cref="BetManager"/> before
    /// anything is shown (daily roll, jackpot, stats, 25% of losses into the jackpot), then posts one message. Nothing is edited or timed,
    /// so Discord's edit limit can't slow it down.
    /// </summary>
    public class CrashManager
    {
        public const string ComponentGame = "crash";
        private readonly CoinService _coinService;
        private readonly BetManager _betManager;
        private readonly ILogger<CrashManager> _logger;

        public CrashManager(CoinService coinService, BetManager betManager, ILogger<CrashManager> logger)
        {
            _coinService = coinService;
            _betManager = betManager;
            _logger = logger;
        }

        /// <summary>Takes the bet, launches, settles and posts the result. Throws <see cref="BadInputException"/> when the bet is refused.</summary>
        public async Task Launch(CoinAccount account, double bet, double target, IMessageChannel channel, Random random = null)
        {
            double share = Money.ShareOf(bet, account.NetWorth);
            await _betManager.InitiateBet(account, bet);
            double crashAt = CrashGame.CrashPoint((random ?? Random.Shared).NextDouble());
            double winnings = CrashGame.Payout(bet, target, crashAt);
            var resolved = await _betManager.ResolveBet(account.UserId, account.Name, bet, winnings, game: "Crash");

            string extra = string.Join("\n", new[] { _betManager.TakeDailyRoll(account.UserId)?.ToString(), _betManager.TakeJackpotWin(account.UserId) }
                .Where(x => !string.IsNullOrEmpty(x)));
            var embed = Result(account.Name, bet, target, crashAt, resolved.TotalWinnings, account.NetWorth, extra);
            try
            {
                await channel.SendMessageAsync(embed: embed, components: Buttons(account.UserId, share, target), allowedMentions: AllowedMentions.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Posting a crash result for {User} failed; the bet is settled", account.UserId);
                throw new BadInputException($"I couldn't post the rocket here, but it flew: {embed.Title}. Cash: {Money.Format(account.NetWorth)}.");
            }
        }

        private static string X(double multiple) => multiple.ToString("0.##", CultureInfo.InvariantCulture) + "x";

        private static Embed Result(string name, double bet, double target, double crashAt, double paid, double cash, string extra)
        {
            bool won = crashAt >= target;
            string end = crashAt >= CrashGame.MaxMultiplier ? "went to the fucking moon" : crashAt <= 1 ? "blew up on the launch pad" : $"blew at **{X(crashAt)}**";
            string text = won
                ? $"Took **{Money.Format(paid)}** ({Money.Signed(paid - bet)}). The rocket {end}."
                : $"The rocket {end}. {name} got greedy and lost **{Money.Format(bet)}**.";
            return new EmbedBuilder()
                .WithTitle(won ? $"🚀 {name} bailed out at {X(target)}" : $"💥 {name} was aiming for {X(target)}")
                .WithDescription(text + $"\nCash: {Money.Format(cash)}" + (extra.Length > 0 ? "\n" + extra : ""))
                .WithColor(won ? Color.Green : Color.Red)
                .Build();
        }

        /// <summary>Launch again with the same share of the player's cash: at the same bail-out point, or at one of the others.</summary>
        public static MessageComponent Buttons(ulong userId, double share, double target)
        {
            string Id(double t) => ComponentId.Build(ComponentGame, "go", userId.ToString(), share.ToString(CultureInfo.InvariantCulture), t.ToString(CultureInfo.InvariantCulture));
            var builder = new ComponentBuilder().WithButton($"🚀 Again {X(target)} · {Money.ShareLabel(share)}", Id(target), ButtonStyle.Primary);
            foreach (double other in CrashGame.QuickTargets.Where(t => t != target).Take(4))
                builder.WithButton($"{X(other)} ({CrashGame.ChanceToReach(other):0%})", Id(other), ButtonStyle.Secondary);
            return builder.Build();
        }
    }
}
