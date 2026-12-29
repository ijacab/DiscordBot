# FILETREE.md — navigation map (keep updated when adding/moving files)

```
azure-pipelines.yml            CI/CD on the Pi: .NET 10 SDK, staged publish, deploy, Ready check, rollback
AGENTS.md / FILETREE.md        agent docs
.claude/agents/code-reviewer.md  read-only reviewer agent with this repo's checklist; run before pushing to master

DiscordBot/                    main app (DiscordBot.csproj, .sln lives here)
  Program.cs                   entry; Kestrel + generic host
  Startup.cs                   DI registration, HttpClients, middleware  ← register services here
  ChatWorker.cs                BackgroundService: Ollama install + start MessageHandler
  MessageHandler.cs            Discord event hooks → CommandManager (messages, buttons, select menus, modals); background tasks
  WebAlerterWorker.cs          worker for WebAlerter (disabled in Startup)
  AppSettings.cs               blacklist config + PrestigeDisabled feature flag + OnlyAnnounceChannels (per server, the one channel the bot may post in by itself)
  Constants.cs                 shared constants
  appsettings.json             logging + AppSettings (blacklists)
  mappings.json                custom `.add` commands data
  reminders.json               reminders data
  DiscordBot.service           systemd unit
  Managers/
    CommandManager_Main.cs     ctor, _commands registry, RunCommand dispatch/parsing
    CommandManager_Games.cs    .roulette .blackjack .duckrace handlers (typed paths); .dungeon only says heists replaced it
    CommandManager_Stocks.cs   .stocks .buy .sell .portfolio .stocksthread, .short/.cover
    CommandManager_Property.cs .property .stocksp .lien .buyproperty .sellproperty .autosell
    CommandManager_Economy.cs  leaderboard, net worth graphs, .donate, .jackpot, .stats
    CommandManager_Seasons.cs  .seasons: archived seasons (list, leaderboard, a player's stats)
    CommandManager_PowerUps.cs .pu: power-ups, catalog, using one
    CommandManager_Cards.cs    gangs: .gang (.card), .train, .fuse, .scrap and their buttons
    CommandManager_Challenges.cs  .daily (challenges) and paying finished ones every minute
    CommandManager_Hub.cs      .money (.m): the money hub, a summary with Invest / Casino / Gang / Me panels (hub buttons and the crash form)
    CommandManager_CardTrades.cs  `.trade`: one for one card swaps with optional cash, and their Accept/Decline/Cancel buttons
    CommandManager_CardDrops.cs  card drops in the active chats (first to Claim gets it) and the Vault timer
    CommandManager_Attacks.cs  .attacks: recap of the latest attacks on you
    CommandManager_Suggest.cs  .sug/.suggest: master suggestions list
    CommandManager_ConvoSettings.cs  .convoset: change `.convo` randomness live (ConvoSettings, convo_settings.json)
    CommandManager_Crash.cs    .crash and its Again / other bail-out point buttons
    CommandManager_People.cs   who a command is about: a typed @mention, id or name to an account (Models/PlayerNames.cs)
    CommandManager_Gta.cs      .gta (and `garage`, `cheat`, `help`) and its street / chase / chop shop buttons
    CommandManager_GangFight.cs .gangfight and its Join / Start / Leave buttons
    CommandManager_Fun.cs      .roll .time .img .dbz (searches DuckDuckGo, downloads a working picture, posts it as a file) .face .lang .convo .convolang .scrapeconvo
    CommandManager_Admin.cs    .clear .start .stop .ban .unban, disk space
    CommandManager_Utility.cs  custom commands, reminders, .help, patch notes, paged embeds
    CommandManager_Bot.cs      bot-only cmds: initiatebet, resolvebet, lbjson
    CommandManager_Components.cs  buttons / select menus / modals: gates, ComponentId routing, private replies
    CommandManager_MoneyButtons.cs  money buttons/menus: stocks, power-ups, property, auto-sell, blackjack, duck race
    CommandManager_Slots.cs    .slots and the slot machine's buttons / bet form
    CommandManager_Roulette.cs .roulette and its buttons / bets form (anyone can press them, each plays their own last bets)
    CommandManager_Raids.cs    .raid (plan a heist on a person, status, Most Wanted), heist and revenge buttons
    BetManager.cs              bet init/resolve, bonuses, stats updates
  Games/
    BaseMultiplayerGame.cs     game base class
    BlackjackView.cs           the blackjack table embed (lobby, hands, results), edited in place
    SlotMachine.cs  SlotView.cs   5x5 slot machine rules (7 lines, run pays, jackpot payout) and its embed/buttons
    RouletteView.cs               the roulette result message and buttons (pure text and ids), bet scaling
    Blackjack.cs  Roulette.cs     game rules
    DuckRace.cs                  duck race rules (5 ducks, winner-takes-all)
    CrashGame.cs                 crash rules: crash point (97% payback for any bail-out point), payout
    Gta.cs                       `.gta` rules: cars, wanted stars, chase moves, `GtaRun` (pure; every gamble pays back 97%)
    GtaView.cs  GtaFlavor.cs     `.gta` screens and buttons / its words (districts, radio, cheat codes)
    HeistView.cs                 the heist dashboard text and buttons (planning, rooms, getaway, result)
    GangFight.cs                 `.gangfight` rules: session, elimination rounds, exact win chances, pot and rake
    GangFightView.cs             the gang fight dashboard: three inline columns (fighter, power, win chance) and Join/Start/Leave
    Managers/
      BaseMultiplayerManager.cs   lobby/session base (largest game file); takes a GameContext, one lock for every change
      SlotMachineManager.cs        slot sessions, spin settlement (one or up to 50 at once) and result display
      RouletteManager.cs           roulette: bet parsing, remembered last bets, spin settlement
      GtaManager.cs                `.gta` jobs: stake through BetManager, one move at a time under a gate, idle sweep, settles once
      CrashManager.cs              crash: takes the bet, settles through BetManager at once, posts one result
      HeistManager.cs              heists: one live dashboard each, join/break in/deeper/run/split-or-betray buttons, timers, settles through RaidService
      GangFightManager.cs          gang fights: one lobby per channel, antes through BetManager, replays the rounds, pays the winner, card XP
      BlackjackManager.cs  DuckRaceManager.cs
    Models/
      BasePlayer.cs IPlayer.cs BlackjackPlayer.cs DuckRacePlayer.cs
      GtaSession.cs              one open `.gta` job (rules state, message, street, log)
      GameContext.cs             who acts and where (from a typed command or a button click)
      Card.cs CardDeck.cs DiceRoller.cs RouletteBet.cs
      Heist/HeistSession.cs    heist rules (pure): crew, rooms, depth, bag, caught/escaped, split or betray
      Cards/                   BattlePerson (rarity + level, foil bonus = Power), GangRules (crew, fuse, scrap, battle cries), CardDrops (drop timing and claim rules), CardShop (price of buying a card), CardTrade (swap and cash rules), CardNamer, CardTraits (rarity/foil rolls), CardLevels (power, XP, training)
  Services/
    SeasonArchive.cs           reads and writes the leaderboard_season<N>.json archives (worth, ranking, summaries)
    CoinService.cs             accounts, interest, leaderboard, top account
    RaffleService.cs           hourly rubber-banded raffle; the power-up won goes off straight away (kept for `.pu use` if it can't)
    PropertyService.cs         houses: buy/sell with cash, rent, daily market step; buys back old apartments
    DebtService.cs             `.autosell`: sells stocks, covers shorts, then sells property, every minute to pay off debt
    RaidService.cs             heists: who can go, planning rooms, break in, settling the money (split/betray), revenge, Most Wanted and card training
    WorthService.cs            the one total-worth formula (cash + stocks/bets + property - debt) and leaderboard order
    SuggestionList.cs          the `.sug` master suggestions file (`suggestions.txt`, gitignored)
    AnnouncementQueue.cs       raffle messages that couldn't be sent, retried every minute for 30 minutes
    StockService.cs            fake stock market: 5-min price ticks, buy/sell, portfolios (stockmarket.json)
    PropertyChartCard.cs       `.stocksp` property price graphs from the hourly house index history
    ShortLiquidation.cs        a short closed at its 2x limit, with the message the owner is pinged with
    StockChart.cs              text price graph for `.stocks {symbol}`
    HangWatchdog.cs            restarts the bot (fail fast, systemd restarts) after 10 min offline or with the minute loop stuck
    StockTickerCard.cs         one stock's graph + stats over a window (`.stocks SYMBOL`), and the one-image market board for the live thread
    StatsReport.cs             the nine `.stats` pages, built from CoinAccountStats (pure text)
    StockThreadService.cs      `.stocksthread`: live one-message, one-image market board per server, refreshed each stock tick (stockthreads.json)
    PixelFont.cs               5x7 bitmap font + rectangle fill, shared by the charts and pictures
    PixelSprites.cs            16x16 pixel-art monsters, bosses and items, drawn at scale
    RaidRenderer.cs            the raid result picture: both cards' art, names, power, VS and the dice
    LiveMessage.cs             a dashboard message edited in place: images swapped per frame, embeds, buttons, bump
    ConvoService.cs            LLM conversation (Ollama), the `.convo` fallback outside the scraped server
    ConvoCorpusService.cs      `.scrapeconvo`: background, resumable scrape of the server's history to convo_data/ on the Pi; loads the ConvoModel
    GPTService.cs              GPT/LLM calls
    DuckDuckGoService.cs       image search
    FaceService.cs             thispersondoesnotexist
    MappingService.cs          custom command storage
    ReminderService.cs         reminders storage
    TranslationService.cs      .lang: multi-hop translation back to English (Google gtx endpoint)
    BanService.cs              banned user IDs storage (bans.json in gist)
  Models/
    Command.cs                 command definition
    CoinAccounts.cs CoinAccountStats.cs PrestigeLevel.cs Reminder.cs
    Stock.cs StockMarket.cs    stock + risk tiers (max swing per tick), market/portfolios
    Money.cs                   THE money rules: amount parsing, Credit/Debit/Charge/Seize, held cash, save lock
    LeveragedBet.cs            removed calls/puts: the saved model only, so old markets load (paid out on migration)
    AttackHistory.cs           the per-player attack log (`.attacks`): records and how they read
    SyncSet.cs                 small thread-safe set (open bets)
    MoneyComponents.cs         money button prefixes (stk/pu/prop/debt/card/raid) and ButtonOwner (owner-only buttons)
    RaidRules.cs               heist numbers: crew vs security + gang, punching down, loot (hours of profit), stake, protection, Most Wanted bounty
    StockThread.cs             saved `.stocksthread` state: thread and board message ids per server
    MarketCycle.cs             rare market-wide crashes: phases, per-tick drift for stocks, property moves
    Challenges.cs              daily challenges: dealing a set on the player's own clock, Note from hooks, rewards and streak
    MarketEvents.cs            random good/bad market events that hit some groups (stock tiers, crypto, gold, bonds, houses, businesses): catalog, state machine, drift
    PatchNotes.cs              one-line change log shown by .patchnotes
    ConvoModel.cs              `.convo` generator: word Markov chain over the scraped messages, "user: text" lines
    PowerUp.cs                 raffle power-up catalog and the buffs on accounts
    Property.cs                PropertyCatalog.Types: house tiers and businesses (price, rent, costs, swing, security), the shared market index (apartments: old saves only)
    ConvoService/LLMOptions.cs
    DuckDuckGoService/         ImageResult, ImageSearch
  Installers/OllamaInstaller.cs
  Text/                        NameGenerator.cs, adjectives.txt, names.txt

Common/                        shared net10.0 lib
  Exceptions/                  BadInput, BadSyntax, EnvironmentVariableMissing, NotInGame
  Helpers/                     Discord, Environment, Format, GPT, List, Random, String, TextPaginator helpers
  Models/GistSettings.cs
  Services/                    GistService (remote), IFileService, LocalFileService
  _nanogpt/                    unrelated Python nanoGPT; ignore

WebAlerter/                    StrawmanChecker.cs, Models/StrawmanTrade.cs

Tests/                         xunit: CrashManagerTests (launches settle at once), SuggestionBatchTests (names without a mention, bet shares, text splitting), ButtonAccessTests (other players pressing buttons), CryptoLifecycleTests (coin lifespans, collapse), ChallengeTests, HeistTests (heists, the Vault, card drops), ShortTests, JackpotPrizeTests, MarketEventTests, JackpotUncappedTests, SeasonArchiveTests, ConvoLangTests, FaceServiceTests, TablesAndPotTests (roulette, pot power-ups, all-time records, convo names), BlackjackTests, GPTHelperTests, WebAlerterTests, PropertyTests, PropertyTierTests, PortfolioPropertyTests, GangTests, RaidTests, DebtTests, AutoSellTests, TextPaginatorTests, DiscordConfigTests
```

## Where to look
| Task | File |
|---|---|
| Add/change a command | `Managers/CommandManager_Main.cs` (registry) + handler in `_Games`/`_Methods` |
| Command parsing, prefix, bot filtering | `CommandManager_Main.cs` `RunCommand` |
| Register a service | `Startup.cs` |
| Money/balances/interest | `Services/CoinService.cs`, `Managers/BetManager.cs` |
| Blackjack / roulette / arena logic | `Games/<Game>.cs`, `Games/Managers/` |
| Persistence (Gist/local) | `Common/Services/` |
| Env var access | `Common/Helpers/EnvironmentHelper.cs` |
| `.convo` / server history | `Models/ConvoModel.cs`, `Services/ConvoCorpusService.cs` |
| LLM chat | `Services/ConvoService.cs`, `GPTService.cs`, `Common/Helpers/GPTHelper.cs`, `Installers/OllamaInstaller.cs` |
| Deploy | `azure-pipelines.yml`, `DiscordBot/DiscordBot.service` |
