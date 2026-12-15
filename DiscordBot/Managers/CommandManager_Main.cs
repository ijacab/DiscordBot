using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games.Managers;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBot.Managers
{
    public partial class CommandManager
    {
        /// <summary>The money commands the hub covers: hidden from `.help` (they still work typed) and listed by `.help money`.</summary>
        private static readonly HashSet<string> HubCommands = new HashSet<string> { "stats", "stocks", "buy", "sell", "short", "cover", "portfolio", "networth", "daily", "news", "property", "powerup", "autosell", "jackpot", "gang", "fuse", "scrap", "raid", "attacks", "train" };

        private List<Command> _commands;
        private readonly ILogger<CommandManager> _logger;
        private readonly AppSettings _appSettings;
        private readonly MappingService _mappingService;
        private readonly ReminderService _reminderService;
        private readonly CoinService _coinService;
        private readonly StockService _stockService;
        private readonly RaffleService _raffleService;
        private readonly PropertyService _propertyService;
        private readonly DebtService _debtService;
        private readonly RaidService _raidService;
        private readonly WorthService _worth;
        private readonly StockThreadService _stockThreadService;
        private readonly DuckDuckGoService _duckDuckGoService;
        private readonly FaceService _faceService;
        private readonly BlackjackManager _blackjackManager;
        private readonly BetManager _betManager;
        private readonly DuckRaceManager _duckRaceManager;
        private readonly HeistManager _heistManager;
        private readonly GangFightManager _gangFightManager;
        private readonly SlotMachineManager _slotMachineManager;
        private readonly RouletteManager _rouletteManager;
        private readonly CrashManager _crashManager;
        private readonly GtaManager _gtaManager;
        private readonly GPTService _gptService;
        private readonly ConvoService _convoService;
        private readonly ConvoCorpusService _convoCorpus;
        private readonly TranslationService _translationService;
        private readonly BanService _banService;
        private HashSet<ulong> _bannedUserIds;
        private Dictionary<string, string> _customMappings;
        private ulong _botId = 205386259026280448;
        private ulong[] _adminIds = new ulong[] { 166477511469957120, 195207667902316544 };
        private int _argCharLimit = 950;
        private int _messageCharLimit = 2000;
        private double _startingAmount = 10000;

        private static readonly HashSet<string> _moneyCommands = new HashSet<string>
        {
            "roulette", "r", "blackjack", "bj", "duckrace", "duck", "slots", "slot", "crash", "gta", "gangfight", "gf",
            "buy", "sell", "short", "cover", "donate", "buyproperty", "sellproperty", "raid", "train", "buycard", "lien"
        };

        private bool _patchNotesChecked;
        private bool _stopped;
        private bool _imageSearchStopped = true;
        public CommandManager(ILogger<CommandManager> logger, AppSettings appSettings,
            MappingService mappingService, ReminderService reminderService, CoinService coinService, StockService stockService, RaffleService raffleService, PropertyService propertyService, DebtService debtService, StockThreadService stockThreadService, DuckDuckGoService duckDuckGoService, FaceService faceService,
            BlackjackManager blackjackManager, BetManager betManager, DuckRaceManager duckRaceManager, HeistManager heistManager, GangFightManager gangFightManager, SlotMachineManager slotMachineManager, RouletteManager rouletteManager, GPTService gptService, ConvoService convoService, ConvoCorpusService convoCorpus,
            TranslationService translationService, BanService banService, RaidService raidService, CrashManager crashManager, GtaManager gtaManager)
        {
            _logger = logger;
            _appSettings = appSettings;
            _mappingService = mappingService;
            _reminderService = reminderService;
            _coinService = coinService;
            _stockService = stockService;
            _raffleService = raffleService;
            _propertyService = propertyService;
            _debtService = debtService;
            _raidService = raidService;
            _worth = new WorthService(coinService, stockService, appSettings);
            _stockThreadService = stockThreadService;
            _duckDuckGoService = duckDuckGoService;
            _faceService = faceService;
            _blackjackManager = blackjackManager;
            _betManager = betManager;
            _duckRaceManager = duckRaceManager;
            _heistManager = heistManager;
            _gangFightManager = gangFightManager;
            _slotMachineManager = slotMachineManager;
            _rouletteManager = rouletteManager;
            _crashManager = crashManager;
            _gtaManager = gtaManager;
            _gptService = gptService;
            _convoService = convoService;
            _convoCorpus = convoCorpus;
            _translationService = translationService;
            _banService = banService;
            _bannedUserIds = new HashSet<ulong>(banService.GetAll().GetAwaiter().GetResult());
            _customMappings =mappingService.GetAll().GetAwaiter().GetResult();//new Dictionary<string, string>(mappingService.GetAll().GetAwaiter().GetResult(), StringComparer.InvariantCultureIgnoreCase);

            //need to add new commands in here as they are created
            _commands = new List<Command>
            {
                new Command("help", Help) { Description = "Lists the commands. `.help <command>` shows one command in full, `.help money` the typed shortcuts for everything in `.money`.", Syntax = "`.help`, `.help <command>` or `.help money`" },
                new Command("custom", CustomList) { Description = "Lists only the custom commands added with `.add`, or just the ones a person added: `.custom @person`.", Syntax = "`.custom` or `.custom @person`" },
                new Command("money", MoneyHub) { Description = "💰 Everything money in one place: your cash, worth, rank, the jackpot, the Vault and your challenges, with buttons for 📈 Invest (stocks, shorts, property, your portfolio), 🎰 Casino (slots, roulette, crash, blackjack, duck race), 🔫 Gang (cards, training, heists) and 👤 Me (stats, power-ups, challenges). Each opens privately for whoever presses it. Shorthand: `.m`", Syntax = "`.money` or `.m`" },
                new Command("m", MoneyHub) { Hidden = true, Syntax = "`.money`" },
                new Command("patchnotes", ShowPatchNotes) { Description = "Shows a short summary of recent changes. Add `all` to see every change.", Syntax = "`.patchnotes` or `.patchnotes all`" },
                new Command("roulette", GameRoulette) { Description = "Plays roulette with virtual money. Bet at least 10% of your cash. Buttons under each result (anyone can press them, for their own bets): spin again, halve or double your bets, or place new ones.", Syntax = "`.roulette red 1000` or `.roulette 17 50 odd 25%`, or the old `.roulette 00-100,Red-100,FirstDozen-10`" },
                new Command("r", GameRoulette) { Hidden = true, Syntax = "`.roulette 00-100,0-300,1-10,36-100,Red-100,Black-200,FirstColumn-50,SecondColumn-300,ThirdColumn-20,Odd-100,Even-50,FirstDozen-10,SecondDozen-10,ThirdDozen-100`" },
                new Command("blackjack", GameBlackjack) { Description = "Plays a multiplayer blackjack game using virtual money. Type '.leaderboard' to see how much money you have", Syntax = "`.bj betAmount` to start where betAmount is the amount you want to bet. For example `.bj 1000`" },
                new Command("bj", GameBlackjack) { Hidden = true, Syntax = "`.bj betAmount` to start where betAmount is the amount you want to bet. For example `.bj 1000`" },
                new Command("duckrace", GameDuckRace) { Description = "Plays a multiplayer duck race using virtual money. You race against the other players and one bot, so more players means a bigger payout. Type '.leaderboard' to see how much money you have", Syntax = "`.duckrace betAmount` to start where betAmount is the amount you want to bet. For example `.duckrace 1000`" },
                new Command("duck", GameDuckRace) { Hidden = true, Syntax = "`.duckrace betAmount` to start where betAmount is the amount you want to bet. For example `.duckrace 1000`" },
                new Command("dungeon", GameDungeon) { Hidden = true },
                new Command("dng", GameDungeon) { Hidden = true },
                new Command("slots", GameSlots) { Description = $"A slot machine with buttons. Pull the lever with Spin, change the bet with Bet ½, Bet x2, Max or Bet…, and cash out when you're done. A 5x5 grid with 7 lines (the 5 rows and both diagonals): your bet is split over them and a line pays for 3, 4 or 5 of a kind from the left. Five 💎 on a line win the jackpot pool (at least x100 your bet). Spin x10 and Spin x50 play many spins at once. {BetManager.JackpotLossShare:P0} of every lost bet goes into the jackpot. Shorthand: `.slot`", Syntax = "`.slots` (bets 1% of your cash), `.slots 1000`, `.slots 10%`, `.slots max`, or add `x50` to play up to 50 spins at once, like `.slots 100 x50`" },
                new Command("crash", GameCrash) { Description = $"🚀 A rocket climbs from 1.00x and blows up at a random point. Hit Cash out before it does and you get your bet times the multiplier; too slow and it's gone. Add a target like `2x` to cash out by itself. Tops out at {Games.CrashGame.MaxMultiplier:0}x and pays back {1 - Games.CrashGame.HouseEdge:P0} on average whatever you do.", Syntax = "`.crash` (the minimum bet), `.crash 1000`, `.crash 10% 2x`, `.crash max 1.5x`, `.crash help`" },
                new Command("gta", GameGta) { Description = $"🚨 Grand Theft Auto: steal cars off the street for a bigger and bigger haul, shake the cops, and sell at the chop shop before you get caught. Bigger cars pay more but are harder to get away with, and every gamble pays back {DiscordBot.Games.GtaGame.Payback:P0} on average. `.gta help` explains it, `.gta garage` shows your collection.", Syntax = "`.gta` (the minimum bet), `.gta 1000`, `.gta max`, `.gta garage [@person]` or `.gta help`" },
                new Command("slot", GameSlots) { Hidden = true, Syntax = "`.slots 1000`" },
                new Command("leaderboard", LeaderboardWithHints) { Description = "Shows the money leaderboard. Shorthand: `.lb`. `.lb alltime` ranks the highest total worth anyone has ever reached, across seasons.", Syntax = "`.leaderboard` or `.leaderboard alltime`" },
                new Command("lb", LeaderboardWithoutHints) { Description = "Shows the money leaderboard.", Syntax = "`.lb` or `.lb alltime`", Hidden = true },
                new Command("stats", Stats) { Hidden = true, Description = "Shows your stats (or someone else's) on one page with a menu to switch: overview, betting, per-game results, stocks, property and debt, jackpot and income, power-ups, dungeon, raids and your card, donations.", Syntax = "`.stats`, `.stats me`, `.stats @someone`, or add a page: `.stats me stocks`" },
                new Command("prestige", Prestige) { Description = "Levels up your account and resets your money to the starting amount.", Syntax = "`.prestige`", Hidden = appSettings.PrestigeDisabled },
                new Command("stocks", Stocks) { Hidden = true, Description = "Shows the stock market, or a price graph for one stock over a time window. Prices change every 5 minutes. Higher risk tiers (3-6) swing more, 6 is crypto. Graphs are green above the launch price and red below.", Syntax = "`.stocks`, `.stocks SYMBOL` or `.stocks SYMBOL 48h`" },
                new Command("scortdebt", ScortDebt) { Hidden = true, Description = "Only uxh can use this: puts that much debt on scort.", Syntax = "`.scortdebt 5000`" },
                new Command("scortdebtrevert", ScortDebtRevert) { Hidden = true, RequiresAdmin = true, Description = "Bot admins only: clears scort's debt.", Syntax = "`.scortdebtrevert`" },
                new Command("stocksthread", StocksThread) { Description = "Bot admins only. Opens a thread here with one live message: a line per stock and one image with every stock's chart, all time and the last 3 hours. Updates every 5 minutes. One per server; running it again moves it and deletes the old thread.", Syntax = "`.stocksthread` or `.stocksthread stop`", RequiresAdmin = true },
                new Command("buy", BuyStock) { Hidden = true, Description = $"Buys whole shares of a stock, or property: `.buy property mansion`, `.buy business casino` or `.buy house`, or one random card for your gang with `.buy card` (cash only, {PropertyCatalog.StampDutyRate:0.#%} stamp duty on top; `.property` lists the {PropertyCatalog.Buyable.Count()} kinds).", Syntax = "`.buy SYMBOL 10`, `.buy SYMBOL 50%` (half your cash), `.buy SYMBOL max`, `.buy property luxury` or `.buy business cafe`" },
                new Command("sell", SellStock) { Hidden = true, Description = $"Sells shares of a stock you own, or a property with `.sell property 1` (`.sell property all` sells them all) at market value less {PropertyCatalog.SellingCostRate:0.#%} for agent commission and marketing.", Syntax = "`.sell SYMBOL 10`, `.sell SYMBOL 50%` (half your shares), `.sell SYMBOL all`, `.sell SYMBOL max`, `.sell property 1` or `.sell property all`" },
                new Command("short", ShortStock) { Hidden = true, Description = $"Bets a stock goes DOWN: sells shares you borrow. Their sale value is held from your cash as margin (plus the {Stock.SellTaxRate:0%} tax); `.cover` buys them back and returns the margin plus the drop, or minus the rise. If the price reaches {Stock.ShortLiquidationMultiple:0}x where you shorted, the short is closed and the margin lost, so you can never lose more than it. Ordinary stocks and crypto only, not while the market is crashing.", Syntax = "`.short SYMBOL 10`, `.short SYMBOL 25%` (a quarter of your cash) or `.short SYMBOL max`" },
                new Command("cover", CoverStock) { Hidden = true, Description = "Buys back shares you shorted and releases your margin, plus profit or minus loss.", Syntax = "`.cover SYMBOL 10`, `.cover SYMBOL 50%`, `.cover SYMBOL all` or `.cover SYMBOL max`" },
                new Command("call", CallsAreGone) { Hidden = true },
                new Command("put", CallsAreGone) { Hidden = true },
                new Command("options", CallsAreGone) { Hidden = true },
                new Command("portfolio", Portfolio) { Hidden = true, Description = "Shows the stocks you own.", Syntax = "`.portfolio`" },
                new Command("pf", Portfolio) { Description = "Shorthand for `.portfolio`.", Syntax = "`.pf`", Hidden = true },
                new Command("networth", NetWorthGraph) { Hidden = true, Description = "Shows a graph of net worth (cash + stocks + property) over the last 30 days, sampled hourly. Add a time like `48h` or `7d` to show just that window, as on `.stocks`. Pass a user to see theirs, or `all` to put everyone on the same graph. Shorthand: `.nw`", Syntax = "`.networth`, `.networth 48h`, `.networth @person 7d` or `.networth all 24h`" },
                new Command("nw", NetWorthGraph) { Description = "Shorthand for `.networth`.", Syntax = "`.nw`, `.nw 48h`, `.nw @person 7d` or `.nw all 24h`", Hidden = true },
                new Command("donate", Donate) { Description = "Donate some of your money to someone else.", Syntax = "`.donate @person 1000`" },
                new Command("daily", Daily) { Hidden = true, Description = $"Your three challenges (win bets, play different games, claim a card, pull off a heist...). Each pays {Challenges.RewardShare:0%} of your worth, and finishing all three adds a streak bonus. A new set comes {Challenges.SetLength.TotalHours:0} hours after the last, on your own clock.", Syntax = "`.daily`" },
                new Command("challenges", Daily) { Hidden = true, Syntax = "`.daily`" },
                new Command("news", News) { Hidden = true, Description = "Shows the latest market event (news that jumps the price of some stocks, crypto, gold, bonds, houses or businesses and not others, good or bad, every few days) and the recent ones.", Syntax = "`.news`" },
                new Command("events", News) { Hidden = true, Syntax = "`.news`" },
                new Command("stocksp", PropertyGraphs) { Description = "Price graphs for property: houses and businesses over time as % change, with every kind's price now and its change. `.stocksp cafe` graphs one kind in dollars. Add a window like `48h` or `7d`. Prices step once a day (and jump with market events), sampled every hour; history starts when the bot first records it each season.", Syntax = "`.stocksp`, `.stocksp 48h`, `.stocksp mansion` or `.stocksp cafe 7d`" },
                new Command("lien", Lien) { Description = $"Moves your debt onto a property you own as a lien, so you don't have to sell it to get out of debt. A lien grows {PropertyCatalog.LienHourlyInterest:0%} an hour instead of {CoinAccounts.CoinAccount.HourlyDebtInterest:0%}, is at most {PropertyCatalog.LienMaxShare:0%} of what the property sells for, and is paid off from the sale if you sell it (it is still debt: what the sale doesn't cover goes back on your debt). `.lien` lists them, `.lien 2 5000` moves $5,000 of debt onto property 2 (`max` for all that fits), and `.lien pay 2 5000` pays it down from cash. A lien left unpaid at the maximum reaches the sale value in about 35 hours, and then the lender takes the property.", Syntax = "`.lien`, `.lien 2 max`, `.lien 2 5000` or `.lien pay 2 max`" },
                new Command("property", Property) { Hidden = true, Description = "Lists every house and business for sale (shack to penthouse, food truck to bank) with price, hourly earnings and security, the market and today's crash risk, and what you own. Rent and takings are paid hourly.", Syntax = "`.property`" },
                new Command("buyproperty", (c, m, a) => BuyProperty(c, m, a)) { Hidden = true, Syntax = "`.buy property`" },
                new Command("sellproperty", SellProperty) { Hidden = true, Syntax = "`.sell property 1`" },
                new Command("letout", RentingIsAutomatic) { Hidden = true },
                new Command("unlet", RentingIsAutomatic) { Hidden = true },
                new Command("powerup", PowerUp) { Hidden = true, Description = "Shows your power-ups. One is drawn every 6 hours among everyone who used money in the 24 hours before, and it goes off the moment it's won (lower on the leaderboard you draw more attacks and catch-up items). One that couldn't go off yet is kept: use it by its number. Shorthand: `.pu`", Syntax = "`.powerup`, `.pu use 2` or `.pu list`" },
                new Command("autosell", AutoSell) { Hidden = true, Description = "When on, your assets are sold automatically to pay off any debt (debt grows 10% every hour, unless you have no cash or assets at all): stocks first, then shorts are covered, and then property.", Syntax = "`.autosell`, `.autosell on` or `.autosell off`" },
                new Command("pu", PowerUp) { Description = "Shorthand for `.powerup`.", Syntax = "`.pu`, `.pu use 2` or `.pu list`", Hidden = true },
                new Command("jp", Jackpot) { Hidden = true, Syntax = "`.jp`" },
                new Command("jackpot", Jackpot) { Hidden = true, Description = $"Shows the jackpot (shorthand `.jp`) and your cut. It fills from {BetManager.JackpotLossShare:P0} of lost bets, taxes and debt repayments. Bet all your cash (up to $10,000) or half of it or more above that for a {BetManager.JackpotWinChance:P0} roll, {BetManager.JackpotRollsPerHour} an hour. Five 💎 on a `.slots` line win it. Each property and stock you hold thins the prize.",Syntax = "`.jackpot`" },
                new Command("face", FaceGenerate) { Syntax = "`.face`", Description = "Gets an AI generated face from thispersondoesnotexist.com and displays it." },
                new Command("time", Time) { Syntax = "`.time utc`" },
                new Command("img", ImageSearch) { Description = "Searches DuckDuckGo for a random image related to a given search query", Hidden = true },
                new Command("dbz", ImageSearchDbz) { Description = "Gets a DBZ image" },
                new Command("buycard", BuyCardCommand) { Hidden = true, Description = $"Buys one random card for your gang. It costs {CardShop.PriceShare:0%} of your total worth (at least {Money.Format(CardShop.MinPrice)}), paid in cash into the jackpot. Cards that drop in chat are a bit more likely to be rare (Rare {CardTraits.DropRareChance:0%}, Epic {CardTraits.DropEpicChance:0%}, Legendary {CardTraits.DropLegendaryChance:0%}) than bought ones (Rare {CardTraits.RareChance:0%}, Epic {CardTraits.EpicChance:0%}, Legendary {CardTraits.LegendaryChance:0%}). `.buy card` does the same.", Syntax = "`.buycard`" },
                new Command("trade", TradeCommand) { Hidden = true, Syntax = "`.trade @person 3 [for 5] [offer 10k | ask 10k]`", Description = $"Swaps one of your cards for one of theirs: `.trade @person 3 for 5` offers your card #3 for their card #5, and it happens if they press Accept (`.gang @person` shows their numbers). Leave out the `for 5` to give the card away: `.trade @person 3` (they need room in their gang). Add cash from your side with `offer 10k`, or ask them for some with `ask 10k`. Cash is taxed like a donation ({CardTrade.CashTaxRate:P0} into the jackpot). Offers last {CardTrade.Lifetime.TotalMinutes:0} minutes, one open at a time." },
                new Command("pack", OpenPackCommand) { Hidden = true, Syntax = "`.pack`" },
                new Command("cardpull", CardPull) { Hidden = true, Syntax = "`.pack`" },
                new Command("gang", GangView) { Hidden = true, Description = $"Shows your gang (up to {GangRules.MaxCards} cards) as one picture and a list: every card strongest first, numbered, with its power and level, your raiding crew (the best {GangRules.CrewSize} not lying low) and defence, and buttons to train and buy a card. New cards come from drops posted in the chats every {CardDrops.MinGap.TotalMinutes:0} to {CardDrops.MaxGap.TotalMinutes:0} minutes: first to press Claim gets it. `.gang N` shows one card, `.gang @someone` someone else's gang and `.gang @someone N` one of their cards, which has a 🌀 vote button for a messed-up face (a bot admin's vote makes it Glitched).", Syntax = "`.gang`, `.gang 3`, `.gang @someone` or `.gang @someone 3`" },
                new Command("card", GangView) { Hidden = true, Syntax = "`.gang`" },
                new Command("cards", GangView) { Hidden = true, Syntax = "`.gang`" },
                new Command("crew", GangView) { Hidden = true, Syntax = "`.gang`" },
                new Command("fuse", Fuse) { Hidden = true, Description = $"Fuses your {GangRules.FuseCount} weakest cards of one rarity into one new card of the next rarity, at the lowest level of the {GangRules.FuseCount} and foil if any of them was. `.fuse legendary` turns {GangRules.FuseCount} plain Legendary cards at max level into one foil Legendary at level 0.", Syntax = "`.fuse common`, `.fuse rare`, `.fuse epic` or `.fuse legendary`" },
                new Command("scrap", Scrap) { Hidden = true, Description = $"Scraps a card for XP into another (your strongest if you don't say): Common {GangRules.ScrapXpByRarity[0]}, Rare {GangRules.ScrapXpByRarity[1]}, Epic {GangRules.ScrapXpByRarity[2]}, Legendary {GangRules.ScrapXpByRarity[3]}, Glitched {GangRules.ScrapXpByRarity[4]}, plus {GangRules.ScrapXpPerLevel} per level it had. Numbers are from `.gang`.", Syntax = "`.scrap 7` or `.scrap 7 into 2`" },
                new Command("raid", Raid) { Hidden = true, Description = $"Plans a heist on anyone: `.raid @person`. Others join the crew (up to {Games.Models.Heist.HeistSession.MaxCrew}). Rooms: two easy stash rooms ({RaidRules.StashShare:0%} of their worth each), plus up to {Games.Models.Heist.HeistSession.MaxRooms - RaidRules.StashRooms} harder ones from their property. Each cleared room fills the bag; grab it or go deeper. Caught = you lose your stake. Got away = split it or betray. Stake any amount from {Money.Format(RaidRules.MinStake)}; bigger stakes carry more. The Most Wanted's bounty is paid to a crew that gets away having cleared all their rooms (stash rooms, and a property if they own one). A Shield soaks up a job that gets away. `.raid` alone shows your status.", Syntax = "`.raid`, `.raid @person`, `.raid @person 0.5x` or `.raid @person 5000`" },
                new Command("heist", Raid) { Hidden = true, Syntax = "`.heist @person`" },
                new Command("gangfight", GangFightCommand) { Description = $"🥊 A multiplayer gang fight. Everyone puts in the same ante (yours sets it, the minimum by default), or all their cash if they have less, down to a tenth of the ante (all-in: a short stack wins from each gang only what it put in, and the rest of the others' stakes comes back), and fights with their whole gang, all cards counting. Each round one gang is taken out, the weakest most often, until one is left, who wins the pot less {Games.GangFight.RakeShare:P0} for the jackpot. The strongest cards earn XP (ante of {Games.GangFight.XpMinAnte:C0} or more, {Games.GangFight.XpFightsPerHour} fight an hour). 2 to {Games.GangFight.MaxFighters} gangs, one fight a channel; it starts when the host presses Start or after {Games.GangFight.LobbyTime.TotalMinutes:0} minutes.", Syntax = "`.gangfight`, `.gangfight 5000` or `.gangfight 10%`" },
                new Command("gf", GangFightCommand) { Hidden = true, Syntax = "`.gangfight`" },
                new Command("attacks", Attacks) { Hidden = true, Description = $"Recaps the latest attacks on you: who hit you, with what (a power-up, a raid or the daily roll steal), what it cost you and when. Shows the last {AttackHistory.DefaultShown} by default and keeps {AttackHistory.MaxKept}. Only the attacks on you, not the ones you made.", Syntax = "`.attacks` or `.attacks 10`" },
                new Command("hits", Attacks) { Hidden = true, Syntax = "`.attacks`" },
                new Command("train", Train) { Hidden = true, Description = $"Trains one of your cards a level for cash (into the jackpot), your strongest unless you give its number from `.gang`. The first level costs {Money.Format(CardLevels.TrainBaseCost)} and each one costs {CardLevels.TrainGrowth - 1:0%} more than the last, less the XP it already has. Max level is {CardLevels.MaxLevel}. `.train max` trains every card as far as your cash goes, the highest level first; `.train 3 max` does that for one card.", Syntax = "`.train`, `.train 3`, `.train max` (whole gang) or `.train 3 max`" },
                new Command("stance", StanceGone) { Hidden = true, Syntax = "`.gang`" },
                new Command("guards", Guards) { Hidden = true, Syntax = "`.gang`" },
                new Command("add", Add) { Description = "Adds (or overwrites if exists) a custom command. When 'key' is typed, 'value' will be displayed.", Syntax = "`.add \"key\" \"value\"`" },
                new Command("remove", Remove) { Description = "Removes a custom command that has been added using .add command.", Syntax = "`.remove \"key\"`" },
                new Command("clear", Clear, hidden: true, requiresAdmin: true),
                new Command("age", Age) { Description = "Displays age of your discord account", Syntax = "`.age`" },
                new Command("remindme", AddReminder) { Syntax = "`.remindme \"reminder for something\" 6 hours`" },
                new Command("roll", Roll) { Syntax = "`.roll 1 100`" },
                new Command("seasons", Seasons) { Description = "Shows the seasons a bot admin archived with `.archiveleaderboard`: the list with each winner, a season's leaderboard, or one player's stats from it (the same pages as `.stats`). Stocks weren't saved in the archives, so worth is cash + property - debt.", Syntax = "`.seasons`, `.seasons 2`, `.seasons 2 me` or `.seasons 2 @person stocks`" },
                new Command("season", Seasons) { Hidden = true, Syntax = "`.seasons`" },
                new Command("archiveleaderboard", ArchiveLeaderboard) { Description = "Saves this season (every account and its stats, plus each player's total worth) as a numbered archive, for `.seasons`. It doesn't reset anything: `.clear coin` does.", Syntax = ".archiveleaderboard", RequiresAdmin = true, Hidden = true },
                new Command("start", Start, hidden: true, requiresAdmin: true),
                new Command("stop", Stop, hidden: true, requiresAdmin: true),
                new Command("freespace", GetFreeSpace, hidden: true, requiresAdmin: true),
                new Command("convo", Convo) { Description = "Makes up a 3 to 10 line conversation between people from this server, learned from the server's chat history. Add some words to set the topic, and the chat keeps coming back to them. Tag one person and it is only them talking, in a shorter chat.", Syntax = "`.convo`, `.convo pizza time`, `.convo @someone` or `.convo @someone pizza`" },
                new Command("suggest", Suggest) { Description = "Adds your idea to the master suggestions list. With nothing after it, shows the whole list (`list` numbers it with names). Delete your own with `delete 3` or `delete mine`. Bot admins can remove any with `clear 3`, `clear 2-4` or `clear @person`, or everything with `clear`.", Syntax = "`.sug make raids less boring`, `.sug`, `.sug list`, `.sug delete 3`" },
                new Command("sug", Suggest) { Hidden = true, Syntax = "`.sug make raids less boring`, `.sug`, `.sug list` or `.sug clear`" },
                new Command("scrapeconvo", ScrapeConvo) { Description = "Bot admins only. Downloads the server's chat history (in the background, onto the Pi) for `.convo`; later runs only fetch new messages.", Syntax = "`.scrapeconvo`, `.scrapeconvo status` or `.scrapeconvo stop`", Hidden = true, RequiresAdmin = true },
                new Command("convoset", ConvoSet) { Description = "Bot admins, and anyone they allow. Shows or changes how wild `.convo` is (chaos, temperature, line count and more) without a deploy. Admins choose who can with `allow @user`, `deny @user` and `users`.", Syntax = "`.convoset`, `.convoset chaos 0.9`, `.convoset reset`, `.convoset allow @user`, `.convoset deny @user` or `.convoset users`", Hidden = true },
                new Command("convolang", ConvoLang) { Description = "A `.convo` where every line has been bounced through `.lang`'s " + TranslationService.HopCount + " far-flung languages and back to English first. Takes the same topic words and tag.", Syntax = "`.convolang`, `.convolang pizza time` or `.convolang @someone`" },
                new Command("lang", Lang) { Description = "Mangles your text by bouncing it through 8 random far-flung languages (Yoruba, Khmer, Latin, Hmong and friends) and back to English.", Syntax = "`.lang some text to mangle`" },
                new Command("ban", Ban) { Syntax = "`.ban @someone`", Hidden = true, RequiresAdmin = true },
                new Command("unban", Unban) { Syntax = "`.unban @someone`", Hidden = true, RequiresAdmin = true },

                //bot commands
                new Command("initiatebet", InitiateBet, hidden: true),
                new Command("resolvebet", ResolveBet, hidden: true),
                new Command("lbjson", GetLeaderboardJson, hidden: true)
            };

        }

        public async Task RunCommand(DiscordSocketClient client, SocketMessage message)
        {
            if (_stopped)
            {
                if (message.Content != ".start")
                {
                    _logger.LogDebug("Bot is stopped at the moment. Run .start to start it up again.");
                    return;
                }
            }

            if (_bannedUserIds.Contains(message.Author.Id))
            {
                if (message.Content.StartsWith('.'))
                    await message.Channel.SendMessageAsync("you are BANNED YOU CANNOT INTERACT WITH BOT");
                return;
            }

            if (message.Author.IsBot &&
                !(message.Content.StartsWith(".initiatebet") || message.Content.StartsWith(".resolvebet"))) //This ignores all non bot commands from bots
                return;

            //custom commands
            string messageCommand;

            if (_customMappings.ContainsKey(message.Content))
            {
                await message.Channel.SendMessageAsync(_customMappings[message.Content]);
            }

            //filtering messages begin here
            if (!message.Content.StartsWith('.')
                || message.Content == "."
                || message.Content == ".."
                || message.Content == "..."
                || message.Content == "....") //this is your prefix
                return;

            try
            {
                EnsureInputContainsOnlyValidCharacters(message.Content);
            }
            catch (BadInputException ex)
            {
                await message.Channel.SendMessageAsync($"{message.Author.Mention} {ex.Message}");
                return;
            }

            int lengthOfCommand;
            if (message.Content.Contains(' '))
                lengthOfCommand = message.Content.IndexOf(' ');
            else
                lengthOfCommand = message.Content.Length;

            messageCommand = message.Content.Substring(1, lengthOfCommand - 1).ToLower();


            //normal commands begin here
            Command commandToExecute = null;
            foreach (var command in _commands)
            {
                if (messageCommand.Equals(command.Name))
                {
                    commandToExecute = command;
                }
            }

            if (commandToExecute != null)
            {
                if (commandToExecute.RequiresAdmin && _adminIds.Contains(message.Author.Id) == false)
                {
                    await message.Channel.SendMessageAsync($"You not admin. FUCK OFF");
                    return;
                }

                try
                {
                    var args = ExtractArguments(message.Content.Substring(lengthOfCommand));
                    foreach (string arg in args)
                    {
                        if (arg.Length > _argCharLimit)
                        {
                            await message.Channel.SendMessageAsync($"{message.Author.Mention} u CAN NOTA RUN COMMAN D THAT LONGER THAN {_argCharLimit} CHARACTER OKAY???? U TRY BREAK ME??? HUH??? try again neck time... nothin pesonnel kiddo");
                            return;
                        }
                    }

                    //execute command
                    await commandToExecute.ExecuteAsync(client, message, args);

                    //only commands that move money count towards the raffle
                    if (_moneyCommands.Contains(commandToExecute.Name) && message.Channel is SocketGuildChannel)
                        _coinService.MarkActive(message.Author.Id, _coinService.PostChannelFor(message.Channel, message.Channel.Id, null));
                }
                catch (Exception ex)
                {
                    string errorMsg = ex.Message.StartsWith("Exception of type") ? "Something went wrong." : ex.Message;

                    if (ex is BadInputException)
                    {
                        await message.Channel.SendMessageAsync($"{message.Author.Mention} {errorMsg}");
                        return;
                    }

                    if (ex is BadSyntaxException)
                    {
                        await message.Channel.SendMessageAsync($"{message.Author.Mention} {errorMsg}\nSyntax is {commandToExecute.Syntax}");
                        return;
                    }

                    throw;
                }
            }
            else
            {
                await message.Channel.SendMessageAsync($"I don't FUCKING know what this command does!");
            }

        }

        /// <summary>
        /// The minute loop. Each step is caught on its own, so one failing (a reminder for a deleted channel, a save that
        /// throws) never stops the rest of them, every minute, forever.
        /// </summary>
        public async Task RunBackgroundTasks(DiscordSocketClient client)
        {
            await Task.WhenAll(
                Safely("reminders", () => SendReminders(client)),
                Safely("interest", () => _coinService.AddInterest(id => _stockService.HasPositions(id) || _betManager.InitiatedBetUserIds.Contains(id))),
                Safely("stock tick", () => _stockService.TickIfDue()),
                Safely("property tick", () => _propertyService.TickIfDue(_stockService.RiskyAssetShare)));

            //a market event that just started moves the stocks and houses now, before anything else runs (so a typed command can't see the news
            //ahead of the prices), and its headline goes out right after
            await Safely("market event", async () =>
            {
                string eventHeadline = await _stockService.ApplyPendingEvent();
                if (eventHeadline != null) await PostToRecentChannels(client, eventHeadline);
            });

            //the .convo model loads in the background once after a start, and the first scrape of the server's history starts by itself
            await Safely("convo", () =>
            {
                _convoCorpus.EnsureLoadStarted();
                _convoCorpus.EnsureScrapeStarted(client);
                return Task.CompletedTask;
            });

            //once: cards that came out of a pack with the same face get new faces (in the background)
            await Safely("card faces", () =>
            {
                if (client.ConnectionState == Discord.ConnectionState.Connected) RepairDuplicateFacesOnce();
                return Task.CompletedTask;
            });

            //redraw the live ticker threads after a new stock tick, in the background so slow uploads never hold up this loop
            _ = Safely("stock threads", () => _stockThreadService.RefreshIfDue(client));

            //market headlines when a crash starts, bottoms out, recovers or ends, in the last few channels money was used in
            await Safely("market news", async () =>
            {
                foreach (var headline in _propertyService.TakeNews().Concat(_stockService.TakeNews()))
                    await PostToRecentChannels(client, headline);
            });

            //a short that hit its limit is told to its owner (the margin is gone, which they'd otherwise only see in .portfolio)
            await Safely("short liquidations", () => AnnounceLiquidations(client));

            await Safely("patch notes", () => AnnouncePatchNotesIfNew(client));
            _ = Safely("patch note thread cleanup", () => CleanPatchNotesFromThreadsOnce(client)); //once, in the background

            //any spare cash goes straight to debt, then players with auto-sell on sell assets for what's left
            await Safely("debt", async () =>
            {
                await _coinService.RepayDebtsFromCash(_betManager.InitiatedBetUserIds);
                foreach (var line in await _debtService.AutoSellForDebts(_betManager.InitiatedBetUserIds))
                {
                    var debtChannel = _coinService.RecentChannels().Select(id => client.GetChannel(id) as IMessageChannel).FirstOrDefault(c => c != null && !_coinService.IsQuietChannel(c));
                    if (debtChannel != null) await debtChannel.SendMessageAsync(line);
                }
            });

            //after interest and stock ticks, so the hourly sample reflects both
            await Safely("net worth history", () => _coinService.RecordNetWorthHistory(_worth.TotalWorth));
            //the house price index, hourly, for the .stocksp graphs (saved with the net worth sample, or with the next update)
            await Safely("property index history", () => { _coinService.RecordPropertyIndexHistory(DateTime.UtcNow); return Task.CompletedTask; });
            //prize money (won from the jackpot) can't be more than the player is worth now
            await Safely("prize money", () => { _coinService.ClampPrizeMoney(_worth.TotalWorth); return Task.CompletedTask; });
            //finished daily challenges are paid
            await Safely("challenges", () => PayChallenges(client));
            //a gang card drops in the active chats every hour or two, first to claim it gets it
            await Safely("card drops", () => RunCardDrops(client));
            //the Vault opens every few hours (so every time zone gets some): a heist on the jackpot that anyone can join
            await Safely("vault", () => RunVaultIfDue(client));
            //whoever is 1st is the Most Wanted, with a bounty growing on their head
            await Safely("most wanted", async () =>
            {
                if (_raidService.UpdateMostWanted(DateTime.UtcNow))
                    await _coinService.Update();
            });
            //all-time records are checked every minute, so a peak isn't lost between hourly samples
            await Safely("all-time records", async () =>
            {
                if (_coinService.RecordPeaks(_worth.TotalWorth))
                    await _coinService.Update();
            });
            //jobs nobody has touched for a few minutes are closed for their owners (their stake is held until then)
            await Safely("idle gta jobs", () => _gtaManager.ExpireIdle(DateTime.UtcNow));
            await Safely("raffle", () => _raffleService.RunIfDue(client, _betManager.InitiatedBetUserIds));
            //kept power-ups go off by themselves the moment they can
            await Safely("kept power-ups", () => _raffleService.ActivateKeptAndAnnounce(client, _betManager.InitiatedBetUserIds));
        }

        private async Task Safely(string step, Func<Task> work)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background step {Step} failed: {Message}", step, ex.Message);
            }
        }

        /// <summary>Sends reminders that are due. One that can't be delivered (deleted channel, DM closed) is dropped, not retried forever.</summary>
        private async Task SendReminders(DiscordSocketClient client)
        {
            var reminders = await _reminderService.GetAll();
            foreach (var reminder in reminders.Where(r => DateTime.Now >= r.TimeToRemind).ToList())
            {
                try
                {
                    string reminderMessage = $"⏰ Oi {reminder.AuthorMention}, you told me to remind you: {reminder.Message}";
                    IMessageChannel channel = client.GetChannel(reminder.ChannelId) as IMessageChannel
                        ?? await client.GetDMChannelAsync(reminder.ChannelId) as IMessageChannel;
                    if (channel != null)
                        await channel.SendMessageAsync(reminderMessage);
                    else
                        _logger.LogWarning("Reminder {Id} dropped: channel {Channel} is gone", reminder.Id, reminder.ChannelId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Reminder {Id} couldn't be sent and was dropped", reminder.Id);
                }
                await _reminderService.Remove(reminder.Id);
            }
        }

        private void EnsureInputContainsOnlyValidCharacters(string input)
        {
            foreach (char c in input)
            {
                if ((Char.IsLetterOrDigit(c) 
                    || !Char.IsWhiteSpace(c)
                    || c != '.') == false)
                {
                    throw new BadInputException();
                }
            }
        }

        private List<string> ExtractArguments(string commandArgumentString)
        {
            //https://stackoverflow.com/a/14655199
            var result = commandArgumentString.Split('"')
                                 .Select((element, index) => index % 2 == 0  // If even index
                                                       ? element.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)  // Split the item
                                                       : new string[] { element })  // Keep the entire item
                                 .SelectMany(element => element).ToList();
            return result;
        }
    }
}
