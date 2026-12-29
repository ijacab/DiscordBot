using Common.Helpers;
using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using DiscordBot.Games.Models;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Managers
{
    /// <summary>
    /// The money hub, `.money` (`.m`): one place for everything money. A public summary with four buttons; each opens a private panel for
    /// whoever pressed it (Invest, Casino, Gang, Me) whose buttons and menus call the same code as the typed commands, which still work.
    /// </summary>
    public partial class CommandManager
    {
        public const string HubPrefix = "hub";

        private static string HubId(string action, params string[] args) => ComponentId.Build(HubPrefix, action, args);

        private static MessageComponent HubButtons() => new ComponentBuilder()
            .WithButton("📈 Invest", HubId("invest"), ButtonStyle.Primary)
            .WithButton("🎰 Casino", HubId("casino"), ButtonStyle.Primary)
            .WithButton("🔫 Gang", HubId("gang"), ButtonStyle.Primary)
            .WithButton("👤 Me", HubId("me"), ButtonStyle.Secondary)
            .Build();

        /// <summary>`.money`: your summary and the four sections.</summary>
        private async Task MoneyHub(DiscordSocketClient client, SocketMessage message, List<string> args)
        {
            CoinAccount account = await _coinService.Get(message.Author.Id, message.Author.Username);
            await message.Channel.SendMessageAsync(embed: HubEmbed(account), components: HubButtons());
        }

        private Embed HubEmbed(CoinAccount account)
        {
            var data = _coinService.GetAll();
            var now = DateTime.UtcNow;
            var ranked = _worth.Ranked().ToList();
            int rank = ranked.FindIndex(a => a.UserId == account.UserId) + 1;
            var lines = new List<string>
            {
                $"💵 Cash **{Money.Format(account.NetWorth)}** · worth **{Money.Format(_worth.TotalWorth(account))}**" + (rank > 0 ? $" · #{rank} of {ranked.Count}" : "") +
                    (account.Debt > 0 ? $" · 💳 debt {Money.Format(account.Debt)}" : ""),
                $"🎰 Jackpot **{Money.Format(_coinService.JackpotPool)}**",
            };
            var wanted = data.Accounts.FirstOrDefault(a => a.UserId == data.MostWantedUserId);
            if (wanted != null) lines.Add($"🎯 Most Wanted: **{wanted.Name}**, bounty {Money.Format(_raidService.MostWantedBountyOn(wanted, now))}");
            lines.Add(_heistManager.VaultOpen ? "🏦 **The Vault is open right now!**"
                : data.NextVaultUtcTicks > now.Ticks ? $"🏦 The Vault opens in about {RaidService.Wait(new DateTime(data.NextVaultUtcTicks, DateTimeKind.Utc) - now)}" : "🏦 The Vault opens every few hours");
            if (data.NextCardDropUtcTicks > now.Ticks)
                lines.Add($"🃏 Next card drop in about {RaidService.Wait(new DateTime(data.NextCardDropUtcTicks, DateTimeKind.Utc) - now)}");
            if (account.Challenges.Count > 0 && !Challenges.Due(account, now))
                lines.Add($"🏁 Challenges: {account.Challenges.Count(c => c.Done)}/{account.Challenges.Count} done (`.daily`)");
            string market = MarketEvents.StatusLine(data);
            if (data.MarketPhase != CrisisPhase.None) lines.Add("⚠️ **A market crash is under way.**");
            else if (market != null) lines.Add(market);
            lines.Add("\nPick a section: your panel opens privately. (The old commands still work: `.help`.)");
            return DiscordHelper.GetEmbedBuilder($"💰 {account.Name}'s money", string.Join("\n", lines)).Build();
        }

        private async Task HubComponent(SocketMessageComponent component, string action, string[] args)
        {
            var user = component.User;
            if (component.GuildId == null && (action == "crash" || action == "gta" || action == "slots" || action == "roulette" || action == "heist"))
            {
                await ReplyPrivately(component, "That's played in a server channel, not in DMs.");
                return;
            }
            switch (action)
            {
                case "crash":
                    await component.RespondWithModalAsync(AmountModal(HubId("crashamt"), "Launch a rocket", "Your bet, and a bail-out like 5x", "1000, 10% or max, then 5x"));
                    return;
                case "gta":
                    await component.RespondWithModalAsync(AmountModal(HubId("gtaamt"), "Start a job", "Your stake"));
                    return;
                case "slots":
                {
                    if (component.Channel == null) break;
                    await component.DeferAsync(ephemeral: true);
                    CoinAccount account = await _coinService.Get(user.Id, user.Username);
                    if (Math.Floor(account.NetWorth) < 1) throw new BadInputException("You're out of cash to bet. Wait for the hourly $1,000.");
                    double bet = SlotMachineManager.DefaultBet(account.NetWorth);
                    SlotSession session = _slotMachineManager.Open(account.UserId, user.Username, bet, account.NetWorth);
                    var posted = await component.Channel.SendMessageAsync(embed: SlotView.Build(_slotMachineManager.Idle(session, account.NetWorth)),
                        components: SlotView.Buttons(account.UserId, bet, account.NetWorth));
                    _slotMachineManager.Attach(posted.Id, session);
                    await component.FollowupAsync("🎰 Your machine is below.", ephemeral: true);
                    return;
                }
                case "roulette":
                    if (component.Channel == null) break;
                    await component.DeferAsync(ephemeral: true);
                    await component.Channel.SendMessageAsync(RouletteView.HowToBet + " Pressing **Spin again** plays your own last bets, at the same % of your cash.", components: RouletteView.Buttons());
                    await component.FollowupAsync("🎡 The table is below.", ephemeral: true);
                    return;
                case "heist":
                {
                    string picked = component.Data.Values?.FirstOrDefault();
                    if (!ulong.TryParse(picked, out ulong targetId) || component.Channel == null) break;
                    await component.DeferAsync(ephemeral: true);
                    var target = _coinService.GetAll().Accounts.FirstOrDefault(a => a.UserId == targetId);
                    if (target == null || targetId == _botId)
                    {
                        await component.FollowupAsync("They don't play, so they have nothing to rob.", ephemeral: true);
                        return;
                    }
                    CoinAccount leader = await _coinService.Get(user.Id, user.Username);
                    string refusal = await _heistManager.Plan(leader, target, component.Channel);
                    await component.FollowupAsync(refusal ?? $"🕵️ Heist on {target.Name} planned below. Others can join your crew.", ephemeral: true);
                    if (refusal == null) MarkActiveFromInteraction(component);
                    return;
                }
            }

            await component.DeferAsync(ephemeral: true);
            CoinAccount me = await _coinService.Get(user.Id, user.Username);
            switch (action)
            {
                case "invest":
                    await component.FollowupAsync(embed: InvestPanel(me), components: InvestComponents(me), ephemeral: true);
                    return;
                case "portfolio":
                    foreach (var page in PagedEmbeds($"{me.Name}'s portfolio", PortfolioLines(me, own: true)))
                        await component.FollowupAsync(embed: page, ephemeral: true);
                    return;
                case "news":
                    await component.FollowupAsync(NewsText(), ephemeral: true);
                    return;
                case "casino":
                    await component.FollowupAsync(embed: DiscordHelper.GetEmbedBuilder("🎰 Casino",
                        $"Jackpot **{Money.Format(_coinService.JackpotPool)}**. Pick a game: slots and roulette open in the channel, crash, GTA, blackjack and the duck race ask for your bet.").Build(),
                        components: CasinoButtons(), ephemeral: true);
                    return;
                case "jackpot":
                    await component.FollowupAsync(JackpotText(component.User.Id), ephemeral: true);
                    return;
                case "gang":
                    await component.FollowupAsync(embed: DiscordHelper.GetEmbedBuilder("🔫 Your gang", GangText(me, DateTime.UtcNow, true) + "\n\n" + RaidOverview(me, DateTime.UtcNow)).Build(),
                        components: GangHubComponents(me), ephemeral: true);
                    return;
                case "me":
                    await component.FollowupAsync(embed: MePanel(me), components: MeButtons(me), ephemeral: true);
                    return;
                case "stats":
                    await component.FollowupAsync(embed: StatsEmbed(me, StatsReport.Sections[0]), ephemeral: true);
                    return;
                case "pu":
                {
                    var now = DateTime.UtcNow;
                    me.Prune(now);
                    var parts = SplitForMessages(PowerUpView(me, now)); //ten kept power-ups pass 2,000 characters
                    for (int i = 0; i < parts.Count; i++)
                        await component.FollowupAsync(parts[i], components: i == parts.Count - 1 ? PowerUpButtons(me) : null, ephemeral: true);
                    return;
                }
                case "daily":
                    await component.FollowupAsync(embed: DiscordHelper.GetEmbedBuilder($"🏁 {me.Name}'s challenges", await DailyText(me)).Build(), ephemeral: true);
                    return;
            }
            await component.FollowupAsync("That button doesn't do anything any more.", ephemeral: true);
        }

        private async Task HubModal(SocketModal modal, string action, string[] args)
        {
            if ((action != "crashamt" && action != "gtaamt") || modal.Channel == null || modal.GuildId == null)
            {
                await ReplyPrivately(modal, "That form doesn't do anything any more.");
                return;
            }
            await modal.DeferAsync(ephemeral: true);
            CoinAccount account = await _coinService.Get(modal.User.Id, modal.User.Username);
            string text = modal.Data.Components.FirstOrDefault(c => c.CustomId == "amount")?.Value?.Trim() ?? "";
            if (action == "crashamt")
            {
                var (crashBet, target) = CrashBet(text.Split(' ', StringSplitOptions.RemoveEmptyEntries), account.NetWorth);
                await _crashManager.Launch(account, crashBet, target, modal.Channel);
                MarkActiveFromInteraction(modal);
                await modal.FollowupAsync("🚀 Your rocket is below.", ephemeral: true);
                return;
            }
            if (!Money.TryParse(text, account.NetWorth, out double bet))
            {
                await modal.FollowupAsync("That's not a bet. Try 1000, 10% or max.", ephemeral: true);
                return;
            }
            await _gtaManager.Start(account, bet, modal.Channel);
            MarkActiveFromInteraction(modal);
            await modal.FollowupAsync("🚨 Your job is below.", ephemeral: true);
        }

        private Embed InvestPanel(CoinAccount account)
        {
            double stocks = _stockService.GetPortfolioValue(account.UserId);
            double property = _coinService.PropertyValue(account);
            string text = $"💵 Cash {Money.Format(account.NetWorth)} · 📈 stocks {Money.Format(stocks)} · 🏘️ property {Money.Format(property)}\n" +
                "Pick a stock to buy, sell or short it, or a property to buy. " + (MarketEvents.StatusLine(_coinService.GetAll()) ?? "");
            return DiscordHelper.GetEmbedBuilder("📈 Invest", text).Build();
        }

        private MessageComponent InvestComponents(CoinAccount account)
        {
            var builder = new ComponentBuilder();
            var stockMenu = new SelectMenuBuilder().WithCustomId(Id(MoneyComponents.Stock, "pick")).WithPlaceholder("Trade a stock…");
            foreach (var stock in StockTickerCard.Ordered(_stockService.GetMarket().Stocks).Take(25))
                stockMenu.AddOption(Trim($"{stock.Symbol} · ${Stock.FormatPrice(stock.Price)}", 100), stock.Symbol, Trim(stock.Name, 100));
            if (stockMenu.Options.Count > 0) builder.WithSelectMenu(stockMenu, 0);
            double index = _coinService.GetAll().PropertyIndex;
            var propertyMenu = new SelectMenuBuilder().WithCustomId(Id(MoneyComponents.Property, "buykind")).WithPlaceholder("Buy a property…");
            foreach (var type in PropertyCatalog.Buyable)
                propertyMenu.AddOption(Trim($"{type.Name} · {Money.Format(Math.Round(PropertyCatalog.BuyCost(type.Kind, index)))}", 100), type.Kind.ToString(),
                    Trim($"About {Money.Format(Math.Round(PropertyCatalog.ProfitPerHour(type.Kind, index)))} an hour after costs", 100), new Emoji(type.Emoji));
            builder.WithSelectMenu(propertyMenu, 1);
            builder.WithButton("My portfolio", HubId("portfolio"), ButtonStyle.Secondary, row: 2);
            builder.WithButton("News", HubId("news"), ButtonStyle.Secondary, row: 2);
            if (account.Debt > 0) builder.WithButton(AutoSellButtonBuilder(account).WithEmote(null), row: 2);
            return builder.Build();
        }

        private MessageComponent CasinoButtons() => new ComponentBuilder()
            .WithButton("🎰 Slots", HubId("slots"), ButtonStyle.Success, row: 0)
            .WithButton("🎡 Roulette", HubId("roulette"), ButtonStyle.Success, row: 0)
            .WithButton("🚀 Crash…", HubId("crash"), ButtonStyle.Success, row: 0)
            .WithButton("🚨 GTA…", HubId("gta"), ButtonStyle.Success, row: 0)
            .WithButton("🃏 Blackjack…", ComponentId.Build(_blackjackManager.ButtonPrefix, "join"), ButtonStyle.Primary, row: 1)
            .WithButton("🦆 Duck race…", ComponentId.Build(_duckRaceManager.ButtonPrefix, "join"), ButtonStyle.Primary, row: 1)
            .WithButton("💰 Jackpot", HubId("jackpot"), ButtonStyle.Secondary, row: 1)
            .Build();

        private MessageComponent GangHubComponents(CoinAccount account)
        {
            var builder = new ComponentBuilder();
            var heist = new SelectMenuBuilder().WithCustomId(HubId("heist")).WithPlaceholder("🕵️ Plan a heist on…").WithType(ComponentType.UserSelect).WithMinValues(1).WithMaxValues(1);
            builder.WithSelectMenu(heist, 0);
            string owner = account.UserId.ToString();
            var strongest = GangRules.Ordered(account.Cards).FirstOrDefault();
            if (strongest != null && strongest.Level < CardLevels.MaxLevel)
                builder.WithButton(Trim($"Train #1 · {RaidService.Money(CardLevels.TrainCost(strongest))}", 80), Id(MoneyComponents.Card, "train", owner), ButtonStyle.Success, row: 1);
            var picker = CardPickerMenu(account);
            if (picker != null) builder.WithSelectMenu(picker, 2);
            return builder.Build();
        }

        private Embed MePanel(CoinAccount account)
        {
            var now = DateTime.UtcNow;
            var (hits, net) = AttackHistory.Last24Hours(account, now);
            string text = $"🎟️ Power-ups kept: {account.HeldPowerUps.Count}\n" +
                $"⚔️ Attacks on you in the last 24 hours: {hits}{(net > 0 ? $", {Money.Format(net)} lost" : "")} (`.attacks`)\n" +
                $"🏁 Challenge streak: {account.ChallengeStreak}\n" +
                "Donate with `.donate name amount`, see the leaderboard with `.lb`.";
            return DiscordHelper.GetEmbedBuilder($"👤 {account.Name}", text).Build();
        }

        private static MessageComponent MeButtons(CoinAccount account) => new ComponentBuilder()
            .WithButton("📊 Stats", HubId("stats"), ButtonStyle.Secondary)
            .WithButton("🎟️ Power-ups", HubId("pu"), ButtonStyle.Secondary)
            .WithButton("🏁 Challenges", HubId("daily"), ButtonStyle.Secondary)
            .Build();
    }
}
