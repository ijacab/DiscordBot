using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBot.Models
{
    public class PatchNote
    {
        public PatchNote(string date, string text)
        {
            Date = date;
            Text = text;
        }

        /// <summary>UTC date of the change, yyyy-MM-dd.</summary>
        public string Date { get; }
        public string Text { get; }
    }

    /// <summary>
    /// What changed, for the .patchnotes command. Newest first. Add a one-line entry for each significant change.
    /// </summary>
    public static class PatchNotes
    {
        /// <summary>Identifies a note across restarts, for remembering which ones were announced.</summary>
        public static string KeyOf(PatchNote note) => $"{note.Date}|{note.Text}";

        /// <summary>
        /// The notes newer than the one with this key, newest first, at most <paramref name="max"/>. Empty when the key is the
        /// newest note, or isn't in the list (a note was reworded), so a reworded note is never announced again.
        /// </summary>
        public static IReadOnlyList<PatchNote> NewSince(string key, int max)
        {
            int position = PositionOf(key);
            return position <= 0 ? new List<PatchNote>() : All.Take(position).Take(max).ToList();
        }

        /// <summary>How many notes are newer than this key (for "and N more").</summary>
        public static int CountSince(string key) => Math.Max(0, PositionOf(key));

        /// <summary>Where a key sits in <see cref="All"/>, or -1. A retired note's key sits where the note that replaces it as the marker does.</summary>
        private static int PositionOf(string key)
        {
            if (string.IsNullOrEmpty(key)) return -1;
            if (Retired.TryGetValue(key, out string anchor)) key = anchor;
            return All.ToList().FindIndex(n => KeyOf(n) == key);
        }

        /// <summary>
        /// Notes that were taken out ON PURPOSE because the changes they announced were undone (the owner wanted the old behaviour
        /// back): the $1,000 handout stays hourly, donations keep their 1-in-12 6x bonus and blackjack and duck race lobbies stay
        /// shared across channels. Never add them back. A server that had already announced one of them as its newest note carries
        /// that key as its marker, so each is mapped to the newest note still listed that is older than it, and only the notes
        /// above that one are announced.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> Retired = new Dictionary<string, string>
        {
            ["2026-11-20|Fixed: the \"daily\" $1,000 was paid every hour. It's now a $10,000 handout once a day, to anyone who played in the last 3 days."] =
                "2026-11-20|Closed exploits: NaN bets, parking cash in a dungeon to fake an all-in, broke players paying out debt they could never back, and the comeback bonus making betting free money.",
            ["2026-11-20|Donating no longer prints money: the 6x bonus is gone. Instead 1 donation in 12 is tax-free."] =
                "2026-11-20|Closed exploits: NaN bets, parking cash in a dungeon to fake an all-in, broke players paying out debt they could never back, and the comeback bonus making betting free money.",
            ["2026-11-20|Blackjack and duck race lobbies are per channel now and start themselves after 30 seconds."] =
                "2026-11-20|Calls and puts are now simple leveraged bets: `.call TECH 1000 5x 1h`. You see exactly what you win, where you break even and where you're wiped out. `.short` is gone (use a put).",
        };

        public static readonly IReadOnlyList<PatchNote> All = new List<PatchNote>
        {
            new PatchNote("2026-12-29", "🚀 `.crash` is instant: pick a bail-out point (`.crash 1000 5x`) and it flies or blows straight away. No more laggy rocket."),
            new PatchNote("2026-12-29", "🏦 Liens: `.lien pay max` pays all you can and `.lien max` moves all your debt onto property. Spare cash pays liens once an hour, not every minute."),
            new PatchNote("2026-12-29", "👤 Names work without an @: `.pf name`, `.nw name`, `.donate name 1000`, `.stats name`."),
            new PatchNote("2026-12-29", "🎰 Again and Spin buttons (crash, GTA, slots, roulette) repeat the same % of your cash, not the same dollars."),
            new PatchNote("2026-12-29", "🪙 No buying or shorting limits in a crash any more. A dying coin gives no warning, and shorts still open when it dies are paid out."),
            new PatchNote("2026-12-29", "📈 Stocks wander like real charts instead of zigzagging round one price. Net worth graphs start at $0. New: `.stocks all 24h`."),
            new PatchNote("2026-12-29", "🕶️ Gang cards never need a rest, so the Vault can't tire out your crew. `.glitched` lists cards waiting on a glitch check."),
            new PatchNote("2026-12-29", "🏁 No more \"use a power-up\" challenge. The Vault message only reposts if the channel is active, and long lists don't cut numbers in half."),
            new PatchNote("2026-12-22", "🏋️ `.train 3 10` trains card 3 up to level 10 with your cash (as far as it pays)."),
            new PatchNote("2026-12-22", "🏠 Debt that cash doesn't clear goes onto your property as a lien every minute, and cash pays the lien down. Auto-sell only sells when no property can take it."),
            new PatchNote("2026-12-22", "📊 `.stocks SYMBOL` graphs the last day, `.stocks SYMBOL all` the whole history. `.stocks` shows a 1d column, `.stocks all` the all-time one."),
            new PatchNote("2026-12-22", "🏦 A Vault job no longer uses up one of your 3 jobs an hour, and its dashboard is reposted to the bottom of the channel every minute, so gambling doesn't bury it."),
            new PatchNote("2026-12-22", "💸 Selling is cheaper: the spread is 0.25% (was 0.5%) and the sell tax 0.5% (was 1%)."),
            new PatchNote("2026-12-22", "📰 `.news` lists new coins that replace a collapsed one."),
            new PatchNote("2026-12-22", "📜 `.portfolio` shows stocks as text again, each with the price you bought at. `.lb` is the old per-player layout, one short line each."),
            new PatchNote("2026-12-22", "🧩 `.stocks` and `.lb` are now Discord Components V2 boxes: a heading and text under it, with the stock menu under `.stocks`. Other replies are unchanged for now."),
            new PatchNote("2026-12-22", "⏱️ Heists no longer make you wait after a stake change, and `.crash` updates 0.8s slower."),
            new PatchNote("2026-12-22", "📜 `.portfolio` only lists what closed on its own (a short at its limit, a delisted coin) in the last 24 hours, instead of the last few ever."),
            new PatchNote("2026-12-22", "🚀 Crash no longer ends early when Discord refuses one frame, and a Cash out button from an older rocket can't cash a new one. Other players pressing your buttons never touches your game."),
            new PatchNote("2026-12-22", "✂️ Shorter help and result texts, split into paragraphs: `.help` pages, buy/sell/short lines, `.gang`, `.raid`, `.jackpot`, `.gta help`, roulette and lobbies."),
            new PatchNote("2026-12-22", "📱 `.lb`, `.stocks` and `.portfolio` tables are narrower so they stay lined up on a phone. `.lb full` adds stocks, property and debt."),
            new PatchNote("2026-12-22", "🚨 New game `.gta`: steal cars for a bigger haul, shake the cops (3⭐), race, respray, then sell at the chop shop before you get caught. `.gta garage` is your collection."),
            new PatchNote("2026-12-21", "📊 `.lb`, `.stocks` and your `.portfolio` stocks and shorts are now neat tables (rows and columns, short figures like $1.2M) with less text around them."),
            new PatchNote("2026-12-20", "🏦 New `.lien`: move debt onto a property instead of selling it. 2% an hour instead of 10%, up to half its value, paid from the sale. `.lien pay 1 max` clears it."),
            new PatchNote("2026-12-19", "🔥 `.fuse legendary`: 3 plain Legendary cards at max level become one foil Legendary back at level 0."),
            new PatchNote("2026-12-18", "🏋️ `.train max` now trains your whole gang, highest level first. `.gang` shows your gang fight power, and `.portfolio` is shorter about what stocks sell for."),
            new PatchNote("2026-12-17", "🎰 `.slots` is now 5x5 with 7 lines (rows and diagonals); 5 💎 on a line wins the jackpot. Spin x10 or x50 with one press, or `.slots 100 x50`."),
            new PatchNote("2026-12-16", "📊 New `.stocksp`: property price graphs. Houses and businesses over time, every kind's price and change, or `.stocksp cafe 7d` for one. History starts fresh each season."),
            new PatchNote("2026-12-15", "💥 A short that hits its 2x limit now pings you with the price it closed at and the margin lost. Shorts are only checked each 5-minute tick, so a fast boom can pass the limit."),
            new PatchNote("2026-12-15", "🃏 `.gangfight`: short on cash? Join all-in (down to a tenth of the ante). Like a poker side pot, you win from each gang only what you put in, and unmatched stakes come back."),
            new PatchNote("2026-12-15", "🥊 New `.gangfight`: 2-8 players ante the same and fight with whole gangs; one gang falls each round, the last wins the pot less 10% for the jackpot. $1,000+ antes earn card XP once an hour."),
            new PatchNote("2026-12-14", "💀 Crypto collapses are proper news now: how long the coin lived, its launch, peak and fall prices, how many players lost how many shares, shorts closed, and the coin that replaces it."),
            new PatchNote("2026-12-13", "🚀 `.crash` on its own now bets the minimum, like `.bj` and `.roulette`. `.crash help` explains the game."),
            new PatchNote("2026-12-13", "🎯 Heist bounty: paid to a crew that gets away having cleared all their rooms (stash, plus a property if they own one). The result says why one wasn't paid. Raid text is shorter."),
            new PatchNote("2026-12-12", "🕵️ Heist and jackpot text is much shorter. A heist dashboard now warns you when the target has a 🛡️ Shield (a getaway is soaked up and spends a charge)."),
            new PatchNote("2026-12-12", "🚀 The crash rocket's message now updates every 1.5 seconds instead of 2.3."),
            new PatchNote("2026-12-12", "🛡️ Shield now soaks up the next 2 attacks on you (daily roll steal, shells, pickpocket, Musical Chairs, a heist that gets away) for up to 48 hours, instead of blocking everything for 12."),
            new PatchNote("2026-12-12", "🎰 Anyone can win the jackpot, stocks and property included: each property and stock position takes a share off the prize (none pays it all, 4 half). `.jackpot` has a new look and shows your cut."),
            new PatchNote("2026-12-12", "💀 Every crypto collapses to nothing after 3 to 7 days (shares worthless, shorts close where it started falling) and a new coin launches. Crashes last 3x longer; buying into one is capped."),
            new PatchNote("2026-12-12", "🚀 Crash cash-outs pay the multiplier on the frame you saw, not the one running behind it. A blow-up only shows on the next frame, so a click before it appears still pays what was on screen."),
            new PatchNote("2026-12-12", "🌀 You can flag your own card as Glitched too (a bot admin still confirms it)."),
            new PatchNote("2026-12-12", "🎁 You can give a card away: `.trade @person 3` (leave out the `for 5`). They press Accept and need room in their gang. Add `ask 10k` to sell it."),
            new PatchNote("2026-12-12", "🔁 Card trading: `.trade @person 3 for 5` swaps your card #3 for their #5 when they press Accept. Add cash with `offer 10k` or `ask 10k` (20% tax into the jackpot)."),
            new PatchNote("2026-12-12", "🕵️ Heists have no minimum stake: put up any amount from $1 (menu, or `.raid @person 0.5x`). The crew's stakes scale every room's loot: the usual stake or more pays in full."),
            new PatchNote("2026-12-12", "🔫 You can now raid anyone: everyone has two stash rooms of cash and stocks (2% of their worth each). Property adds rooms (7 hours of profit) and a bigger bag (up to 20% of worth, 8% with none)."),
            new PatchNote("2026-12-12", "💸 Selling stocks costs less: the sell tax is 1% (was 2%) and the buy/sell spread 0.5% (was 1%)."),
            new PatchNote("2026-12-12", "🎰 The jackpot has no cap any more, and 25% of every lost bet goes in (was 75%)."),
            new PatchNote("2026-12-12", "🚀 `.crash` no longer lets a late rocket frame cover your cash-out screen, so you see the win. 📈 `.stocks SYMBOL 5t` graphs the last 5 ticks."),
            new PatchNote("2026-12-12", "🃏 Card drops now stay up for 90 minutes (was 30) before they get away."),
            new PatchNote("2026-12-12", "💰 `.portfolio` now shows what each stock really sells for after price impact, spread and tax, and the total for selling everything, not just price x shares."),
            new PatchNote("2026-12-12", "🕵️ Heist rooms now pay 6 hours of a property's profit (was 3), and a robbed player is protected for 16 hours (was 8)."),
            new PatchNote("2026-12-12", "🚀 `.crash` edits the rocket every 2.3 seconds (was 1.3) to keep up with Discord. `.custom @person` lists the custom commands someone added."),
            new PatchNote("2026-12-12", "📖 `.help` now lists short descriptions, `.help <command>` shows one command in full, and `.custom` lists only the custom commands."),
            new PatchNote("2026-12-12", "👪 The family synergy bonus has no limit now: 4% power per relative, so a gang full of one surname gets up to +56%."),
            new PatchNote("2026-12-12", "👪 Family synergy: every other card in your gang with the same surname adds 4% power to a card in heists (up to +20%). `.gang` lists your families."),
            new PatchNote("2026-12-12", "💂 Hiring guards is gone (`.guards` and its button). Your property's security and your best cards still defend it."),
            new PatchNote("2026-12-12", "🃏 Buy a single random card with `.buycard` or the Buy a card button on `.gang`: 5% of your total worth (min $5,000), into the jackpot. Card drops are a bit more likely to be rare."),
            new PatchNote("2026-12-12", "🌀 A bot admin's Glitched? vote now makes a card Glitched on its own. Any card can be looked at after it's claimed: `.gang @someone 3` shows it with the vote button."),
            new PatchNote("2026-12-12", "💳 Debt stops growing while you have no cash and no assets (no stocks, shorts, open bets or property), so being broke can't lock you out of playing."),
            new PatchNote("2026-12-12", "🎟️ The raffle now draws every 6 hours (00:00, 06:00, 12:00, 18:00 UTC), and any money action enters you for the next 24 hours. Auto-sell for debt is now on by default (`.autosell off` to stop it)."),
            new PatchNote("2026-12-12", "🕵️ Heists: raise your stake up to 5x (`.raid @person 3x`, or the stake menu on the dashboard) for a bigger cut of the bag. Get caught and you lose the bigger stake."),
            new PatchNote("2026-12-11", "💰 `.money` (or `.m`) puts everything money in one place: Invest, Casino, Gang and Me buttons, each opening privately for you. The old commands still work: `.help money` lists them."),
            new PatchNote("2026-12-10", "🏁 Daily challenges: `.daily` gives you three, each paying what you put in, up to 2% of your worth, plus a streak bonus for finishing all three. A new set about once a day, on your own clock."),
            new PatchNote("2026-12-10", "Packs are gone: a gang card drops in the active chats every 1-2 hours, and the first to press Claim gets it (one claim every 2 hours each)."),
            new PatchNote("2026-12-10", "🏦 The Vault opens every 4-8 hours for 10 minutes: up to 10 players crack it together for a slice of the jackpot. Get caught and your stakes feed it."),
            new PatchNote("2026-12-09", "Raids are now heists: `.raid @person` and friends can join your crew. Rob their places room by room, go deeper or run, then split the bag or betray the crew."),
            new PatchNote("2026-12-09", "🎯 Most Wanted: whoever is 1st has a bounty growing 1% of their worth an hour (up to 25%), paid to a crew that robs half their places. The dungeon is gone; heists replace it."),
            new PatchNote("2026-12-08", "Shorting is back: `.short SYMBOL 25%` bets a stock goes down (Short/Cover buttons on every stock). Calls and puts are gone; any still open were paid out at their value."),
            new PatchNote("2026-12-08", "Gangs kept from older seasons no longer come back after `.clear coin`, and admins can wipe every gang now with `.clear cards`."),
            new PatchNote("2026-12-08", "Power-ups trimmed from 38 to the 15 most fun (Golden Ticket, Hot Streak, Shield, Scratchie, Blue Shell, Pickpocket...). Removed ones you were holding are gone."),
            new PatchNote("2026-12-07", "Market events: every 2-3 days news hits some investments, good or bad: growth stocks, crypto, gold, bonds, houses or businesses. A crash overrides them. `.news` shows the latest."),
            new PatchNote("2026-12-07", "`.clear coin` now clears everyone's cards too, not only cash and stocks: a new season starts with no gang."),
            new PatchNote("2026-12-07", "Jackpot money can't go back into the jackpot: what you spend of a prize (bets, taxes, fees, debt, donations) is burned. The cap is now 20% of all wealth or 150% of the top player's worth."),
            new PatchNote("2026-12-07", "The jackpot cap is now 20% of all player wealth or 60% of the richest player's worth, whichever is higher, so a few big players no longer leave it tiny. `.jackpot` shows it."),
            new PatchNote("2026-12-07", "The jackpot can no longer snowball: it holds at most 20% of all player wealth, and money that arrives when it is full is burned. `.jackpot` shows the cap."),
            new PatchNote("2026-12-07", "New `.seasons`: lists the archived seasons, `.seasons 2` shows that season's leaderboard, and `.seasons 2 me` your stats from it."),
            new PatchNote("2026-12-06", "Packs now cost 2% / 10% / 33% of your total worth, never less than before. `.portfolio` lists your property by type."),
            new PatchNote("2026-12-06", "Packs give every card its own face, and cards that shared one got new faces. `.gang` shows your whole gang as one picture. Gangs now hold 15 cards."),
            new PatchNote("2026-12-06", "New top rarity 🌀 Glitched: if a card's face came out messed up, press 🌀 Glitched? on it. 3 votes from other players, one a bot admin, upgrade it."),
            new PatchNote("2026-12-05", "Gangs: collect many cards, open packs with `.pack` (street, crew, kingpin), `.fuse` and `.scrap` spares. Card types and stances are gone: rarity, level and foil set power."),
            new PatchNote("2026-12-05", "Raids rob property now: `.raid @person` lists their places, your crew of 3 takes on its security and their gang. Stocks and cash are safe. A robbed place is watched for 8h."),
            new PatchNote("2026-12-05", "Property has tiers now: shack, house, luxury home, mansion, penthouse, plus businesses from a food truck to a bank that earn more but swing harder. See `.property`."),
            new PatchNote("2026-12-05", "New `.convolang`: a `.convo` where every line has been bounced through `.lang` first. Topic words and a tag work the same."),
            new PatchNote("2026-12-04", "Roulette is back to its old result message, with the buttons kept. Anyone can press them to play their own last bets. Convo names are now display names, and `.lb alltime` checks every minute."),
            new PatchNote("2026-12-04", "The hourly jackpot payout is gone. Pot Shot, Pot Share, Jackpot Dip and Scratchie still take shares of it."),
            new PatchNote("2026-12-03", "Bot admins can let others use `.convoset`: `.convoset allow @user`, `deny @user` and `users`."),
            new PatchNote("2026-12-02", "`.roulette` is now one live table: spin again, halve, double or place new bets with buttons. It says \"Your cash is\" now, and `.jp` is short for `.jackpot`."),
            new PatchNote("2026-12-02", "New power-ups that take shares of the jackpot: Pot Shot (10% of the pot) and Pot Share (40% split between the poorest)."),
            new PatchNote("2026-12-02", "`.lb alltime` ranks the highest total worth anyone has ever reached, kept across seasons."),
            new PatchNote("2026-12-02", "Raffle results are now posted in every channel money was used in during the last week."),
            new PatchNote("2026-12-02", "`.sug delete 3` or `.sug delete mine` lets you remove your own suggestions."),
            new PatchNote("2026-12-01", "`.convo @someone` makes a short chat of only that person talking, in their own words. Add topic words after the tag as usual."),
            new PatchNote("2026-11-30", "Squatters now spare 1st place's 2 cheapest rentals, but always move into at least one property."),
            new PatchNote("2026-11-29", "Squatters now move into every property 1st place owns, not just the best one: all their rent comes to you for 12 hours and none of those houses can be sold meanwhile."),
            new PatchNote("2026-11-28", "`.sell property all` sells every house at once. Blackjack Play again now bets the same percentage of your cash as your last bet, not the same dollar amount."),
            new PatchNote("2026-11-27", "`.convo` now shows the name of each speaker in bold."),
            new PatchNote("2026-11-26", "Bot admins can tune `.convo` live with `.convoset`: chaos, temperature, topic pull, line count and more, saved across restarts. `.convoset reset` undoes it."),
            new PatchNote("2026-11-25", "Fixed power-up raffle messages sometimes not appearing: they now try your other recent channels and are retried for 30 minutes if Discord refuses them."),
            new PatchNote("2026-11-25", "`.sug list` numbers the suggestions with who wrote them. Bot admins can remove some: `.sug clear 3`, `.sug clear 2-4` or `.sug clear @person`."),
            new PatchNote("2026-11-24", "New `.sug your idea` adds a suggestion to the master list. `.sug` on its own shows the whole list, and a bot admin can empty it with `.sug clear`."),
            new PatchNote("2026-11-23", "Raid results are shorter: the picture shows the cards and the dice, the text just has the roll, the money and one battle cry."),
            new PatchNote("2026-11-22", "`.convo` history scraping now resumes by itself after a restart, update or error instead of stopping half way, so the whole server history (and random samples of it) gets read."),
            new PatchNote("2026-11-22", "`.scrapeconvo status` now shows how many messages `.convo` really learned from and how old they are (date range, share from the last 30 days and year)."),
            new PatchNote("2026-11-22", "`.convo` is wilder: it now picks rarer follow-up words more often (a temperature setting) and goes off-script more, so the chats are less predictable."),
            new PatchNote("2026-11-22", "Revenge raids always work now, however rich either of you is, but you can only stake up to what they raided you with. Raid results show the d100 you needed and what you rolled."),
            new PatchNote("2026-11-21", "Face Off is gone: raids are the main fight now. Cards got simpler: one Power number, five archetypes (Brute, Guardian, Thief, Trickster, Gambler) with matchups, and funny names."),
            new PatchNote("2026-11-21", "Raids now come with a picture of both cards, battle cries, win streaks and archetype matchups: Brute beats Thief beats Guardian beats Brute. Every card pull also gives your card XP."),
            new PatchNote("2026-11-21", "`.convo` no longer leans on the newest messages while the history is still being read: it learns from a random sample across all of it."),
            new PatchNote("2026-11-20", "Houses earn far less: rent is 0.7% of the price an hour (was 3.5%) and upkeep 0.3% (was 1%). About 0.32% an hour after fees instead of 2.1%, so they're a slow hold, not a money printer."),
            new PatchNote("2026-11-20", "`.dbz` is fixed: it finds a working picture and posts it as an attachment, with more variety each time. `.img` does the same."),
            new PatchNote("2026-11-20", "Houses are bought and sold like stocks now: `.buy property` and `.sell property 1`. `.buyproperty` and `.sellproperty` still work."),
            new PatchNote("2026-11-20", "New `.attacks`: a recap of the latest attacks on you (power-up hits, raids, the daily roll steal), who did it and what it cost."),
            new PatchNote("2026-11-20", "`.pf` is simpler: one line per stock, and your houses as one summary with what they really earn an hour after fees and upkeep."),
            new PatchNote("2026-11-20", "`.cardpull` has a Keep button now. No more typing a long id."),
            new PatchNote("2026-11-20", "New game: `.crash 1000`. The rocket climbs, hit Cash out before it blows. Add `2x` to bail automatically. Pays back 97% however you play it."),
            new PatchNote("2026-11-20", "Closed exploits: NaN bets, parking cash in a dungeon to fake an all-in, broke players paying out debt they could never back, and the comeback bonus making betting free money."),
            new PatchNote("2026-11-20", "Calls and puts are now simple leveraged bets: `.call TECH 1000 5x 1h`. You see exactly what you win, where you break even and where you're wiped out. `.short` is gone (use a put)."),
            new PatchNote("2026-11-19", "Debt auto-sell now sells anything: after stocks it covers shorts and cashes out options worth something, then sells houses."),
            new PatchNote("2026-11-19", "Card levels: XP from raids and Face Off, `.train` buys levels, `.card focus` picks the stat that grows. Your level stays with a new card and resets each season."),
            new PatchNote("2026-11-19", "Raids! `.raid @person 5000`: win twice your stake from them, or lose it to them. Defend with `.stance` and `.guards`, take revenge, chase bounties. `.card` is your control panel."),
            new PatchNote("2026-11-19", ".property now shows today's crash risk: the more of everyone's wealth in stocks and houses, the likelier a crash."),
            new PatchNote("2026-11-19", "Jackpot: 3 rolls an hour each, down from 10."),
            new PatchNote("2026-11-19", "Words after .convo now set the topic: the chat starts with it and keeps coming back to it, e.g. `.convo pizza`."),
            new PatchNote("2026-11-18", ".convo is even more random now."),
            new PatchNote("2026-11-18", ".convo is wilder: more scrambling, and it no longer just repeats things people actually said word for word."),
            new PatchNote("2026-11-18", ".convo now leans on the two main chat channels: about 95% of its people and phrases come from them."),
            new PatchNote("2026-11-18", ".convo now gives everyone their own voice: each line is made only from that person's own messages, so it sounds like them."),
            new PatchNote("2026-11-18", ".convo is a bit more unhinged, and words after it (`.convo pizza`) now steer the chat without being repeated in it."),
            new PatchNote("2026-11-18", ".convo fix: no more robot essays. It now only posts \"user: words\" chats and starts reading the server's history by itself, so it works a few minutes after a restart."),
            new PatchNote("2026-11-18", ".convo now makes up 3 to 10 line chats between server members, learned from the server's own history, and it's deliberately unhinged. Add words to start it: `.convo pizza`."),
            new PatchNote("2026-11-18", "Jackpot: bets over $10,000 now qualify with half your cash or more (up to $10,000 it's still all your cash), and you get 10 rolls an hour, up from 2."),
            new PatchNote("2026-11-18", "Blackjack and duck race lobbies (and blackjack results) have a Join max button: one click bets all your cash, no form."),
            new PatchNote("2026-11-18", "Every power-up now goes off by itself: when won, or as soon as it can (a target appears, a freeze ends, a bet closes). No more `.pu use` needed."),
            new PatchNote("2026-11-18", "Auto-sell now keeps selling until your debt is fully cleared, instead of stopping a little short when its own sales pushed the price down."),
            new PatchNote("2026-11-18", "House prices have no limit now: they can rise or fall as far as they go, and the odd day moves them 10% to 30% or more either way."),
            new PatchNote("2026-11-18", "A property with squatters in can't be sold until they leave (12 hours), so selling and rebuying no longer shakes them off. Auto-sell skips it too."),
            new PatchNote("2026-11-18", "Market crashes now take stocks down by the stated amount. Before, they fell far further (a mild one could wipe out a high-risk stock) and some stocks even rose."),
            new PatchNote("2026-11-18", "Fixed the duck race freezing the bot while it ran: other commands now work during a race."),
            new PatchNote("2026-11-17", "You can now trade by percentage: `.buy MOONX 50%` uses half your cash, `.sell MOONX 50%` sells half your shares. Works for .short, .cover, .call and .put too."),
            new PatchNote("2026-11-16", "Calls can now pay up to 20x their strike (was 10x). Higher would make crypto calls dearer than the coin itself, so buying would always beat them."),
            new PatchNote("2026-11-16", "Crypto can now mega boom or crash 10x to 100,000x about every 2 days each way (min price 1 cent). Big trades move it much more. Calls are capped at 10x their strike."),
            new PatchNote("2026-11-16", "Sped up for a 2-4 week season: a crash now lasts a week, property booms/busts 4-8 days, bonds pay 0.1% an hour and house upkeep is 1% an hour with the rent."),
            new PatchNote("2026-11-16", "Crypto moons and crashes are now equally likely and equally big, so holding crypto is no longer a money machine and calls on it can beat buying."),
            new PatchNote("2026-11-16", "Calls and puts are priced by simulating how the stock really moves: much cheaper on tiers 3-5, dearer below the launch price, and a call pays at most 10x its strike."),
            new PatchNote("2026-11-16", "The bot posts the new patch notes in the last few active channels after an update."),
            new PatchNote("2026-11-16", "Market crashes (GFC) come about every 2 months, more often the more stocks and houses players hold (gold/bonds don't count), and can wipe stocks out up to 99%."),
            new PatchNote("2026-11-16", "The live stock thread is now one message with one image (all-time and 3-hour charts for every stock, like `.stocks`) instead of a message per stock."),
            new PatchNote("2026-11-15", "`.stats` now has nine pages (betting, per-game, stocks, property, jackpot, power-ups, dungeon, donations...) with a menu to switch. New counters start from today."),
            new PatchNote("2026-11-15", "Slot spins show their result instantly now, with no spinning animation."),
            new PatchNote("2026-11-15", "Blackjack's Play again button now deals a new game straight away with your last bet (no form). `.stocks` no longer graphs gold and bonds."),
            new PatchNote("2026-11-15", "New game: `.slots`, a slot machine with Spin / Bet / Max / Cash out buttons. Three 💎 win the jackpot (x100 to x2000 your bet)."),
            new PatchNote("2026-11-15", "75% of every lost bet (and dungeon buy-ins) now goes into the jackpot, but each player only gets 2 jackpot rolls an hour. Face Off is excluded."),
            new PatchNote("2026-11-15", "Blackjack is one table message now, updated as you play: the lobby, the hands with Hit/Stay, then the results. Typed `.bj` commands are tidied away."),
            new PatchNote("2026-11-15", "Buttons: Buy/Sell on `.stocks` and trades, Sell menus and auto-sell on `.portfolio`, Use on `.pu` and raffles, Buy a house on `.property`, Join/Start/Hit/Stay in blackjack and duck race."),
            new PatchNote("2026-11-15", "Nerfs: Safety Net now covers your next losing bet only, and Hot Streak boosts your next 5 winning bets instead of lasting 3 hours."),
            new PatchNote("2026-11-15", "Fixed `.buy max` / `.short max` freezing the whole bot for players with billions. Holdings top out at about 2.1 billion shares per stock, and the bot now restarts itself if it ever hangs."),
            new PatchNote("2026-11-14", "One money action now enters you in every power-up draw for the next 6 hours, not just the next one."),
            new PatchNote("2026-11-14", "`.stocksthread` is bot admins only now, and the existing ticker threads were deleted."),
            new PatchNote("2026-11-14", "`.stocksthread` recent tickers now cover the last 3 hours instead of 1."),
            new PatchNote("2026-11-14", "`.stocksthread` opens a thread with live tickers for every stock: each over all time, then each over the last hour, updated every 5 minutes. `.stocksthread stop` ends it."),
            new PatchNote("2026-11-13", "Debt now grows 10% every hour. Pay it off fast, or turn on `.autosell`."),
            new PatchNote("2026-11-13", "Only houses now: apartments are gone, and any you owned were bought back at full market price. `.buyproperty` buys a house."),
            new PatchNote("2026-11-13", "`.networth` takes a time window like `.stocks`: `.nw 48h`, `.nw @person 7d`, `.nw all 24h`."),
            new PatchNote("2026-11-13", "Debt you pay off goes into the jackpot."),
            new PatchNote("2026-11-12", "Debt now grows 1% every hour. Pay it off or turn on `.autosell`."),
            new PatchNote("2026-11-12", "`.portfolio` shows the rent you earn per hour."),
            new PatchNote("2026-11-12", "`.portfolio` groups your houses and apartments into one line each, with the average you paid."),
            new PatchNote("2026-11-12", "The raffle draws every hour among everyone who used money in the hour before, and power-ups go off the moment they're won."),
            new PatchNote("2026-11-12", "Squatters take one property (1st place's best rental), not all their rent."),
            new PatchNote("2026-11-12", "`.autosell on` sells your stocks and then property automatically to pay off debt."),
            new PatchNote("2026-11-12", "The raffle draws every 30 minutes, and lower on the leaderboard you draw more attacks. Every power-up is about twice as strong."),
            new PatchNote("2026-11-12", "Catch-up power-ups that nothing blocks: Tax the Rich, Audit, Bailout, Squatters and Leech. The rich pay in debt if they're short on cash."),
            new PatchNote("2026-11-12", "New power-ups: Mirror, Golden Parachute, Toll Booth, Time Machine, Echo, Copycat, Scratchie, Rigged Raffle, Heist, Musical Chairs, Sticky Fingers and Freeze Ray."),
            new PatchNote("2026-11-11", "Every property is rented out automatically, including ones you already own. `.letout` and `.unlet` are gone."),
            new PatchNote("2026-11-10", "`.lang` mangles harder: 8 hops through far-flung languages like Yoruba, Khmer and Latin."),
            new PatchNote("2026-11-10", "Face Off is reworked: buttons, a live arena with card art, hidden picks, pick your target, a 20 is always best, and spectators can back a fighter."),
            new PatchNote("2026-11-10", "Dungeon has buttons and a live dashboard. You crawl floor by floor, and at each boss door you fight, sneak past or drink a potion. Bosses are on floors 5 and 10 again."),
            new PatchNote("2026-11-10", "The bot runs on .NET 10 and the latest Discord.Net. Nothing should change in play."),
            new PatchNote("2026-11-09", "`max` works for calls, puts, shorts, sells and covers: it buys or sells as much as you can afford, or everything you hold."),
            new PatchNote("2026-11-09", "Rent is paid hourly: 3.5% of a house's market price per hour, 4% for an apartment, before the agency and vacancy."),
            new PatchNote("2026-11-09", "Tiers 1 and 2 are safe havens only (bonds and gold). Tiers 3-6 hold the ordinary stocks. Holders of the removed stocks are paid out at current value."),
            new PatchNote("2026-11-09", "`.stocks` lists gold (🥇) and bonds (🏦) in their own Safe havens section, and their graphs say what they are."),
            new PatchNote("2026-11-09", "Rare market crash (about once every 2 years): stocks and property fall for weeks, then slowly recover. Gold rises in a crash, and bonds pay a steady yield."),
            new PatchNote("2026-11-09", "Red Shell, Lightning Bolt, Robin Hood and Hostile Takeover take from players above you. `.pu` shows whether you're in the next raffle."),
            new PatchNote("2026-11-09", "`.portfolio` lists all your assets: cash, stocks, property, debt and total."),
            new PatchNote("2026-11-09", "Property says \"rented out\" instead of \"let out\"."),
            new PatchNote("2026-11-09", "`.help` is split across several messages, so it no longer fails on Discord's size limit."),
            new PatchNote("2026-11-09", "Debt is paid off automatically from any spare cash every minute. `.repay` is removed."),
            new PatchNote("2026-11-09", "Stock and property sales pay debt first. Blue Shell and Pickpocket take cash first, then put any shortfall on debt."),
            new PatchNote("2026-11-09", "Houses and apartments: buy with cash, rent out for daily rent after an agency cut. Prices follow one shared market index."),
            new PatchNote("2026-11-08", "Power-ups that take net worth are no longer capped."),
            new PatchNote("2026-11-08", "5-hourly raffle: anyone who used money in the last 24h is entered and wins a power-up. `.pu` lists and uses them."),
            new PatchNote("2026-11-08", "Crypto stock bursts into moons and crashes, and rebounds after a crash."),
            new PatchNote("2026-11-08", "Shorts, call and put options, one stock per risk tier, and graph time windows."),
            new PatchNote("2026-11-08", "Jackpot: an all-in `max` bet with all your money in cash and no stocks can win the pool."),
            new PatchNote("2026-11-07", "Stock trades move the price, with a 1% spread and a 2% sell tax that goes to the jackpot."),
            new PatchNote("2026-11-06", "Dungeon: blocks of 10 floors with checkpoints, solo runs and PvP.")
        };
    }
}
