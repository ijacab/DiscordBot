using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DiscordBot.Models
{
    /// <summary>Where the running market event is. None is no event.</summary>
    public enum EventPhase
    {
        None,
        /// <summary>The event is on: its rent and takings changes (if any) apply until its days run out.</summary>
        Running
    }

    /// <summary>The groups of stocks an event can hit. There are no sectors in the market, so a group is a risk tier, crypto or a safe haven.</summary>
    public enum EventTarget
    {
        /// <summary>The tier 3 stock.</summary>
        LowRisk,
        /// <summary>The tier 4 stock.</summary>
        Growth,
        /// <summary>The tier 5 stock.</summary>
        Wild,
        Crypto,
        Gold,
        Bonds
    }

    public enum EventMood { Good, Bad, Mixed }

    /// <summary>One kind of market event: who it hits and how hard. Moves are one-off price changes when it starts (+0.4 is up 40%, -0.3 down 30%).</summary>
    public sealed class MarketEvent
    {
        public MarketEvent(int id, string name, EventMood mood, int runDays, string story, (EventTarget Target, double Move)[] effects,
            double indexMove = 0, double houseIncome = 1, double businessIncome = 1)
        {
            Id = id;
            Name = name;
            Mood = mood;
            RunDays = runDays;
            Story = story;
            Effects = effects;
            IndexMove = indexMove;
            HouseIncome = houseIncome;
            BusinessIncome = businessIncome;
        }

        /// <summary>Saved with the market, so never changed or reused: add new events with new numbers.</summary>
        public int Id { get; }
        public string Name { get; }
        public EventMood Mood { get; }
        /// <summary>How many days the event is on: how long its rent or takings change lasts, and how long before another can start.</summary>
        public int RunDays { get; }
        /// <summary>The headline text. <c>{growth}</c> and the other group names become the group with its live symbol, like "growth stocks (SAMOA)".</summary>
        public string Story { get; }
        public (EventTarget Target, double Move)[] Effects { get; }
        /// <summary>The move in house prices when it starts. Businesses move further, since their prices follow the index to the power <see cref="PropertyCatalog.BusinessVolatility"/>.</summary>
        public double IndexMove { get; }
        /// <summary>Multiplies houses' rent while it runs.</summary>
        public double HouseIncome { get; }
        /// <summary>Multiplies businesses' takings while it runs.</summary>
        public double BusinessIncome { get; }

        public string Emoji => Mood == EventMood.Good ? "📈" : Mood == EventMood.Bad ? "📉" : "⚖️";
    }

    /// <summary>
    /// Random market news besides the crash (<see cref="MarketCycle"/>): shocks that hit some investments and not others, good or bad,
    /// about one every two to three days. The move is one jump when the event starts, before its headline is posted, so the news is
    /// already in the price and there is no trade left in it (a gradual drift, or a fade-back afterwards, would be a sure thing to trade,
    /// and leveraged bets are priced as if nothing drifts). Stocks keep their new level (their base moves too). House prices jump
    /// the same way, and an event can also lift or cut what houses pay or businesses take for its <see cref="MarketEvent.RunDays"/> days.
    /// One runs at a time, never the same one twice running, and a crash cancels it and blocks new ones.
    /// The state machine draws from the random function only on a day an event could start, after the crash's own draws, so the crash is unaffected.
    /// </summary>
    public static class MarketEvents
    {
        /// <summary>Chance per UTC day, while no event or crash is running, that one starts (it can start the day another ends): one every 2.5 days or so.</summary>
        public const double DailyChance = 0.5;
        /// <summary>An event's size next to the table is rolled between these when it starts.</summary>
        public const double MinSize = 0.6;
        public const double MaxSize = 1.4;
        public const int MaxRecent = 8;

        private static MarketEvent E(int id, string name, EventMood mood, int days, string story, (EventTarget, double)[] effects,
            double index = 0, double house = 1, double business = 1) =>
            new MarketEvent(id, name, mood, days, story, effects, index, house, business);

        private static (EventTarget, double) T(EventTarget target, double move) => (target, move);

        /// <summary>
        /// Every event. Good and bad ones are balanced for each group (<c>MarketEventTests</c> checks the average), so an event moves
        /// prices but doesn't push a group steadily up or down over a season.
        /// </summary>
        public static readonly IReadOnlyList<MarketEvent> Catalog = new List<MarketEvent>
        {
            E(1, "Bull market", EventMood.Good, 2,
                "🐂 **A bull market!** Everyone's buying: {lowrisk}, {growth} and {wild} are climbing and {crypto} is riding along, while {gold} slips as nobody wants a safe haven.",
                new[] { T(EventTarget.LowRisk, 0.15), T(EventTarget.Growth, 0.25), T(EventTarget.Wild, 0.35), T(EventTarget.Crypto, 0.25), T(EventTarget.Gold, -0.06) }, index: 0.04),
            E(2, "Growth boom", EventMood.Good, 2,
                "🚀 **A growth boom.** Investors are piling into the exciting stuff: {growth} and {wild} are surging, and {crypto} is dragged up with them.",
                new[] { T(EventTarget.Growth, 0.40), T(EventTarget.Wild, 0.30), T(EventTarget.Crypto, 0.20) }),
            E(3, "Earnings rally", EventMood.Good, 1,
                "💰 **Earnings season is a hit.** {lowrisk} posted huge profits and shot up, and {growth} is following a little behind.",
                new[] { T(EventTarget.LowRisk, 0.20), T(EventTarget.Growth, 0.10) }),
            E(4, "Crypto mania", EventMood.Good, 2,
                "🌕 **Crypto mania!** An ETF got approved and everyone's buying: {crypto} is going to the moon, and {wild} is catching some of the heat.",
                new[] { T(EventTarget.Crypto, 0.90), T(EventTarget.Wild, 0.10) }),
            E(5, "Housing boom", EventMood.Good, 2,
                "🏠 **A housing boom.** Buyers are fighting over houses: house prices are jumping and landlords are charging more, businesses are pulled up too. Bonds ({bonds}) lose a little as money leaves them.",
                new[] { T(EventTarget.Bonds, -0.03) }, index: 0.12, house: 1.10),
            E(6, "Tourism boom", EventMood.Good, 1,
                "🧳 **A tourism boom.** The streets are packed: food trucks, cafés, nightclubs, casinos and banks are taking more, property is up and {lowrisk} is getting a lift.",
                new[] { T(EventTarget.LowRisk, 0.08) }, index: 0.05, business: 1.25),
            E(7, "Rate cut", EventMood.Good, 2,
                "✂️ **The central bank cut rates.** Borrowing is cheap: {bonds} gains, {lowrisk}, {growth} and {wild} rally and property rises, while {gold} gives a little back.",
                new[] { T(EventTarget.Bonds, 0.05), T(EventTarget.LowRisk, 0.12), T(EventTarget.Growth, 0.15), T(EventTarget.Wild, 0.15), T(EventTarget.Gold, -0.03) }, index: 0.06),
            E(8, "Gold rush", EventMood.Good, 1,
                "🥇 **A gold rush.** The central banks are buying and {gold} is shooting up.",
                new[] { T(EventTarget.Gold, 0.20) }),

            E(9, "Crypto ban", EventMood.Bad, 2,
                "🚫 **A crypto crackdown.** An exchange collapsed and regulators are moving in: {crypto} is plunging and {wild} is dragged down.",
                new[] { T(EventTarget.Crypto, -0.55), T(EventTarget.Wild, -0.08) }),
            E(10, "Rate hike", EventMood.Bad, 2,
                "📈 **The central bank hiked rates.** Borrowing is dearer: {bonds}, {lowrisk}, {growth}, {wild} and {crypto} all fall, and so do house prices (businesses even more).",
                new[] { T(EventTarget.Bonds, -0.05), T(EventTarget.LowRisk, -0.08), T(EventTarget.Growth, -0.12), T(EventTarget.Wild, -0.15), T(EventTarget.Crypto, -0.15), T(EventTarget.Gold, -0.03) },
                index: -0.08),
            E(11, "Accounting scandal", EventMood.Bad, 1,
                "🕵️ **An accounting scandal.** {growth} was cooking the books and is crashing, and {wild} is nervous.",
                new[] { T(EventTarget.Growth, -0.30), T(EventTarget.Wild, -0.10) }),
            E(12, "Health scare", EventMood.Bad, 2,
                "🦠 **A health scare.** People are staying home: businesses are earning half as much, house prices dip, {growth} and {wild} are falling and {gold} is rising as a hiding place.",
                new[] { T(EventTarget.Growth, -0.12), T(EventTarget.Wild, -0.15), T(EventTarget.Gold, 0.06) }, index: -0.05, business: 0.5),
            E(13, "Mortgage squeeze", EventMood.Bad, 2,
                "🏚️ **A mortgage squeeze.** Banks stopped lending: house prices are falling, rents are being cut and {lowrisk} is slipping (businesses fall further than houses).",
                new[] { T(EventTarget.LowRisk, -0.05) }, index: -0.10, house: 0.90),
            E(14, "Banking scare", EventMood.Bad, 1,
                "🏦 **A banking scare.** Depositors are panicking: {lowrisk} and {growth} are dropping, property slips, and money is running into {gold} and {bonds}.",
                new[] { T(EventTarget.LowRisk, -0.15), T(EventTarget.Growth, -0.20), T(EventTarget.Gold, 0.08), T(EventTarget.Bonds, 0.03) }, index: -0.04),
            E(15, "Gold slump", EventMood.Bad, 1,
                "🪙 **Gold slumps.** A big holder is dumping and {gold} is falling, with some of that money chasing {crypto} instead.",
                new[] { T(EventTarget.Gold, -0.15), T(EventTarget.Crypto, 0.10) }),
            E(16, "Bond yield spike", EventMood.Bad, 1,
                "🧾 **A bond sell-off.** Yields spiked, so {bonds} lost value, and {lowrisk} fell with it.",
                new[] { T(EventTarget.Bonds, -0.07), T(EventTarget.LowRisk, -0.05) }),

            E(17, "Flight to safety", EventMood.Mixed, 2,
                "🛟 **A flight to safety.** Investors are scared and running to {gold} and {bonds}, selling {growth}, {wild} and {crypto} to do it.",
                new[] { T(EventTarget.Gold, 0.15), T(EventTarget.Bonds, 0.04), T(EventTarget.Growth, -0.10), T(EventTarget.Wild, -0.15), T(EventTarget.Crypto, -0.15) }),
        };

        public static MarketEvent Find(int id) => id == 0 ? null : Catalog.FirstOrDefault(e => e.Id == id);

        /// <summary>The group a stock belongs to for events, or null when it has none (the old tier 1 and 2 ordinary stocks).</summary>
        public static EventTarget? TargetOf(Stock stock)
        {
            if (stock.Role == StockRole.Bond) return EventTarget.Bonds;
            if (stock.Role == StockRole.SafeHaven) return EventTarget.Gold;
            if (stock.IsCrypto) return EventTarget.Crypto;
            switch (stock.RiskTier)
            {
                case 3: return EventTarget.LowRisk;
                case 4: return EventTarget.Growth;
                case 5: return EventTarget.Wild;
                default: return null;
            }
        }

        public static string Label(EventTarget target)
        {
            switch (target)
            {
                case EventTarget.LowRisk: return "low-risk stocks";
                case EventTarget.Growth: return "growth stocks";
                case EventTarget.Wild: return "speculative stocks";
                case EventTarget.Crypto: return "crypto";
                case EventTarget.Gold: return "gold";
                default: return "bonds";
            }
        }

        private static string Token(EventTarget target) => "{" + target.ToString().ToLowerInvariant() + "}";

        /// <summary>The move of <paramref name="ev"/> on a group at <paramref name="size"/>: log-scaled, so a 2x size is a squared move. 0 when it doesn't touch the group.</summary>
        public static double TotalLog(MarketEvent ev, EventTarget target, double size)
        {
            foreach (var effect in ev.Effects)
                if (effect.Target == target) return Math.Log(1 + effect.Move) * size;
            return 0;
        }

        private static double IndexLog(MarketEvent ev, double size) => Math.Log(1 + ev.IndexMove) * size;

        /// <summary>
        /// Applies the event's move to the stocks it touches, once, as a jump: the price and the base it is pulled back to both change,
        /// so the new level holds. Bonds have no base. Old quote kept as the previous price, so `.stocks` shows the jump as the latest change.
        /// </summary>
        public static void Jump(IEnumerable<Stock> stocks, MarketEvent ev, double size)
        {
            foreach (var stock in stocks)
            {
                var target = TargetOf(stock);
                if (target == null) continue;
                double log = TotalLog(ev, target.Value, size);
                if (log == 0) continue;
                double factor = Math.Exp(log);
                stock.PreviousPrice = stock.Price;
                stock.FairPrice = Math.Max(stock.FloorPrice, Math.Round(stock.FairPrice * factor, 4));
                if (stock.Role != StockRole.Bond) stock.BasePrice = Math.Max(stock.FloorPrice, stock.BasePrice * factor);
                if (stock.CrisisAnchor > 0) stock.CrisisAnchor = Math.Max(stock.FloorPrice, stock.CrisisAnchor * factor);
                stock.RefreshQuote();
            }
        }

        /// <summary>Moves the property index by the event that just started. The caller does this once, the day it starts.</summary>
        public static void JumpIndex(MarketEvent ev, double size, ref double index)
        {
            if (ev == null || ev.IndexMove == 0) return;
            index = Math.Max(PropertyCatalog.IndexFloor, index * Math.Exp(IndexLog(ev, size)));
        }

        /// <summary>Identifies the event that started on a day, saved with its pending jump.</summary>
        public static long StampOf(long day, int eventId) => day * 1000 + eventId;

        /// <summary>
        /// About how often an event starts on a UTC day (one every 2.5 days or so, see <see cref="DailyChance"/>), for pricing bets that cross
        /// midnight: the leveraged-bet pricer averages over the jump an event might add.
        /// </summary>
        public const double ApproxStartChancePerDay = 0.4;

        /// <summary>One random day's jump on a stock for the bet pricer: nothing most days, else a random event at a random size (3 draws, always).</summary>
        public static double RandomJumpLog(Stock stock, Func<double> random)
        {
            bool happens = random() < ApproxStartChancePerDay;
            var ev = Catalog[Math.Min(Catalog.Count - 1, (int)(random() * Catalog.Count))];
            double size = MinSize + (MaxSize - MinSize) * random();
            var target = TargetOf(stock);
            return happens && target != null ? TotalLog(ev, target.Value, size) : 0;
        }

        /// <summary>What houses' rent is multiplied by right now (1 when no event is running).</summary>
        public static double HouseIncomeFactor(CoinAccounts data) => IncomeFactor(data, e => e.HouseIncome);

        /// <summary>What a business's takings are multiplied by right now.</summary>
        public static double BusinessIncomeFactor(CoinAccounts data) => IncomeFactor(data, e => e.BusinessIncome);

        private static double IncomeFactor(CoinAccounts data, Func<MarketEvent, double> of)
        {
            if (data.EventPhase != EventPhase.Running) return 1;
            var ev = Find(data.ActiveEventId);
            return ev == null ? 1 : Math.Max(0.05, 1 + (of(ev) - 1) * data.EventSize);
        }

        /// <summary>
        /// Advances the event by one UTC day: counts the running one down, or starts a new one at random (the same day one ends is fine).
        /// A new event also sets <see cref="CoinAccounts.PendingJumpId"/>, which <c>StockService.ApplyPendingEvent</c> turns into the stocks'
        /// move before the headline goes out. Returns the headline to post, or null. Draws from <paramref name="random"/> only when an
        /// event could start: the roll, the pick, the size.
        /// </summary>
        /// <param name="namesOf">The live symbols of a group for the headline; null or empty gives just the group's name.</param>
        public static string AdvanceDay(CoinAccounts data, long day, Func<double> random, Func<EventTarget, string> namesOf = null)
        {
            if (data.MarketPhase != CrisisPhase.None)
            {
                //a crash overrides events: a running one is dropped and none start
                Clear(data);
                data.PendingJumpId = 0;
                return null;
            }

            if (data.EventPhase != EventPhase.None)
            {
                if (Find(data.ActiveEventId) != null)
                {
                    data.EventDaysLeft--;
                    if (data.EventDaysLeft > 0) return null;
                }
                Clear(data); //over (or no longer in the table)
            }

            if (random() >= DailyChance) return null;
            var choices = Catalog.Where(e => e.Id != data.LastEventId).ToList();
            var chosen = choices[Math.Min(choices.Count - 1, (int)(random() * choices.Count))];
            double size = MinSize + (MaxSize - MinSize) * random();

            data.ActiveEventId = chosen.Id;
            data.LastEventId = chosen.Id;
            data.EventPhase = EventPhase.Running;
            data.EventDaysLeft = chosen.RunDays;
            data.EventSize = size;
            data.PendingJumpSize = size;
            data.PendingJumpStamp = StampOf(day, chosen.Id);
            data.PendingJumpId = chosen.Id;

            data.RecentEvents.Insert(0, $"{DateOf(day):d MMM} · {chosen.Emoji} {chosen.Name}");
            if (data.RecentEvents.Count > MaxRecent) data.RecentEvents.RemoveRange(MaxRecent, data.RecentEvents.Count - MaxRecent);
            return Headline(chosen, size, namesOf);
        }

        private static void Clear(CoinAccounts data)
        {
            data.ActiveEventId = 0;
            data.EventPhase = EventPhase.None;
            data.EventDaysLeft = 0;
        }

        private static DateTime DateOf(long day) => DateTime.UnixEpoch.AddDays(day);

        /// <summary>The story with the live symbols filled in, then what moves and by how much.</summary>
        public static string Headline(MarketEvent ev, double size, Func<EventTarget, string> namesOf = null)
        {
            string story = ev.Story;
            foreach (EventTarget target in Enum.GetValues(typeof(EventTarget)))
            {
                string names = namesOf?.Invoke(target);
                string text = string.IsNullOrWhiteSpace(names) ? Label(target) : $"{Label(target)} ({names})";
                story = story.Replace(Token(target), text);
            }
            string income = ev.HouseIncome != 1 || ev.BusinessIncome != 1 ? $" Rent and takings changes last {RunLength(ev)}." : "";
            return $"{story}\n**Prices just moved:** {EffectsText(ev, size)}.{income} See `.news`.";
        }

        private static string RunLength(MarketEvent ev) => ev.RunDays == 1 ? "a day" : $"{ev.RunDays} days";

        private static string Percent(double move) => (move >= 0 ? "+" : "-") + (Math.Abs(move) * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";

        /// <summary>"growth stocks +40%, crypto +20%, houses +9%": what the event does at this size, group by group.</summary>
        public static string EffectsText(MarketEvent ev, double size)
        {
            var parts = new List<string>();
            foreach (var effect in ev.Effects)
                parts.Add($"{Label(effect.Target)} {Percent(Math.Exp(TotalLog(ev, effect.Target, size)) - 1)}");

            if (ev.IndexMove != 0)
            {
                double houses = Math.Exp(IndexLog(ev, size)) - 1;
                double businesses = Math.Pow(1 + houses, PropertyCatalog.BusinessVolatility) - 1;
                parts.Add($"houses {Percent(houses)}");
                parts.Add($"businesses {Percent(businesses)}");
            }
            if (ev.HouseIncome != 1) parts.Add($"house rents {Percent(1 + (ev.HouseIncome - 1) * size - 1)}");
            if (ev.BusinessIncome != 1) parts.Add($"business takings {Percent((1 + (ev.BusinessIncome - 1) * size) - 1)}");
            return string.Join(", ", parts);
        }

        /// <summary>
        /// One line for `.stocks`, `.property` and `.news` on the latest event while it is on, or null when none is. Null too while its
        /// jump hasn't been put on the stocks yet, so nobody sees the news before the prices have moved.
        /// </summary>
        public static string StatusLine(CoinAccounts data)
        {
            var ev = data.EventPhase == EventPhase.None || data.PendingJumpId != 0 ? null : Find(data.ActiveEventId);
            if (ev == null) return null;
            int days = Math.Max(1, data.EventDaysLeft);
            string income = ev.HouseIncome != 1 || ev.BusinessIncome != 1
                ? $" Rent and takings changes last about {days} more day{(days == 1 ? "" : "s")}."
                : "";
            return $"{ev.Emoji} **Latest market event: {ev.Name}**: prices moved {EffectsText(ev, data.EventSize)}.{income}";
        }
    }
}
