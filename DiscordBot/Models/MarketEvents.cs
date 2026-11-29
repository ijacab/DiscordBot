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
        /// <summary>The event's move plays out over its run days.</summary>
        Running,
        /// <summary>One day in which part of the move fades back.</summary>
        Aftermath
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

    /// <summary>One kind of market event: who it hits and how hard. Moves are price changes over the run days (+0.4 is up 40%, -0.3 down 30%).</summary>
    public sealed class MarketEvent
    {
        public MarketEvent(int id, string name, EventMood mood, int runDays, string story, (EventTarget Target, double Move)[] effects,
            double indexMove = 0, double houseIncome = 1, double businessIncome = 1, double retrace = MarketEvents.DefaultRetrace)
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
            Retrace = retrace;
        }

        /// <summary>Saved with the market, so never changed or reused: add new events with new numbers.</summary>
        public int Id { get; }
        public string Name { get; }
        public EventMood Mood { get; }
        public int RunDays { get; }
        /// <summary>The headline text. <c>{growth}</c> and the other group names become the group with its live symbol, like "growth stocks (SAMOA)".</summary>
        public string Story { get; }
        public (EventTarget Target, double Move)[] Effects { get; }
        /// <summary>The move in house prices over the run days. Businesses move further, since their prices follow the index to the power <see cref="PropertyCatalog.BusinessVolatility"/>.</summary>
        public double IndexMove { get; }
        /// <summary>Multiplies houses' rent while it runs, and businesses' takings.</summary>
        public double HouseIncome { get; }
        public double BusinessIncome { get; }
        /// <summary>The share of the move (in log terms) that fades back during the aftermath day.</summary>
        public double Retrace { get; }

        public string Emoji => Mood == EventMood.Good ? "📈" : Mood == EventMood.Bad ? "📉" : "⚖️";
    }

    /// <summary>
    /// Random market news besides the crash (<see cref="MarketCycle"/>): booms and busts that hit some investments and not others,
    /// good or bad, about one every two to three days. One runs at a time, and a crash cancels it and blocks new ones. An event runs
    /// <see cref="MarketEvent.RunDays"/> days (stocks drift towards their new price, house prices move, a business or houses earn more or less),
    /// then a day in which part of the move fades back, then the stocks it moved keep their new level as their base.
    /// The state machine draws from the random function only on a day an event could start, after the crash's own draws, so the crash is unaffected.
    /// </summary>
    public static class MarketEvents
    {
        /// <summary>Chance per UTC day, while no event or crash is running, that one starts. With its run and aftermath that is about one every 2.5 to 3 days.</summary>
        public const double DailyChance = 0.75;
        public const int AftermathDays = 1;
        public const double DefaultRetrace = 0.35;
        /// <summary>An event's size next to the table is rolled between these when it starts.</summary>
        public const double MinSize = 0.6;
        public const double MaxSize = 1.4;
        public const int MaxRecent = 8;

        private static MarketEvent E(int id, string name, EventMood mood, int days, string story, (EventTarget, double)[] effects,
            double index = 0, double house = 1, double business = 1, double retrace = DefaultRetrace) =>
            new MarketEvent(id, name, mood, days, story, effects, index, house, business, retrace);

        private static (EventTarget, double) T(EventTarget target, double move) => (target, move);

        /// <summary>
        /// Every event. Good and bad ones are balanced for each group (<c>MarketEventTests</c> checks the average), so an event moves
        /// prices but doesn't push a group steadily up or down over a season.
        /// </summary>
        public static readonly IReadOnlyList<MarketEvent> Catalog = new List<MarketEvent>
        {
            E(1, "Bull market", EventMood.Good, 2,
                "🐂 **A bull market!** Everyone's buying: {lowrisk}, {growth} and {wild} are climbing and {crypto} is riding along, while {gold} slips as nobody wants a safe haven.",
                new[] { T(EventTarget.LowRisk, 0.18), T(EventTarget.Growth, 0.25), T(EventTarget.Wild, 0.35), T(EventTarget.Crypto, 0.25), T(EventTarget.Gold, -0.05) }, index: 0.04),
            E(2, "Growth boom", EventMood.Good, 2,
                "🚀 **A growth boom.** Investors are piling into the exciting stuff: {growth} and {wild} are surging, and {crypto} is dragged up with them.",
                new[] { T(EventTarget.Growth, 0.40), T(EventTarget.Wild, 0.30), T(EventTarget.Crypto, 0.20) }),
            E(3, "Earnings rally", EventMood.Good, 1,
                "💰 **Earnings season is a hit.** {lowrisk} posted huge profits and shot up, and {growth} is following a little behind.",
                new[] { T(EventTarget.LowRisk, 0.25), T(EventTarget.Growth, 0.10) }),
            E(4, "Crypto mania", EventMood.Good, 2,
                "🌕 **Crypto mania!** An ETF got approved and everyone's buying: {crypto} is going to the moon, and {wild} is catching some of the heat.",
                new[] { T(EventTarget.Crypto, 0.90), T(EventTarget.Wild, 0.10) }, retrace: 0.40),
            E(5, "Housing boom", EventMood.Good, 2,
                "🏠 **A housing boom.** Buyers are fighting over houses: house prices are jumping and landlords are charging more, businesses are pulled up too. Bonds ({bonds}) lose a little as money leaves them.",
                new[] { T(EventTarget.Bonds, -0.03) }, index: 0.12, house: 1.10),
            E(6, "Tourism boom", EventMood.Good, 1,
                "🧳 **A tourism boom.** The streets are packed: food trucks, cafés, nightclubs, casinos and banks are taking far more, property is up and {lowrisk} is getting a lift.",
                new[] { T(EventTarget.LowRisk, 0.08) }, index: 0.05, business: 1.40),
            E(7, "Rate cut", EventMood.Good, 2,
                "✂️ **The central bank cut rates.** Borrowing is cheap: {bonds} gains, {lowrisk}, {growth} and {wild} rally and property rises, while {gold} gives a little back.",
                new[] { T(EventTarget.Bonds, 0.05), T(EventTarget.LowRisk, 0.12), T(EventTarget.Growth, 0.15), T(EventTarget.Wild, 0.15), T(EventTarget.Gold, -0.03) }, index: 0.06),
            E(8, "Gold rush", EventMood.Good, 1,
                "🥇 **A gold rush.** The central banks are buying and {gold} is shooting up.",
                new[] { T(EventTarget.Gold, 0.25) }),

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
                new[] { T(EventTarget.Growth, -0.12), T(EventTarget.Wild, -0.15), T(EventTarget.Gold, 0.08) }, index: -0.05, business: 0.5),
            E(13, "Mortgage squeeze", EventMood.Bad, 2,
                "🏚️ **A mortgage squeeze.** Banks stopped lending: house prices are falling, rents are being cut and {lowrisk} is slipping (businesses fall further than houses).",
                new[] { T(EventTarget.LowRisk, -0.05) }, index: -0.10, house: 0.90),
            E(14, "Banking scare", EventMood.Bad, 1,
                "🏦 **A banking scare.** Depositors are panicking: {lowrisk} and {growth} are dropping, property slips, and money is running into {gold} and {bonds}.",
                new[] { T(EventTarget.LowRisk, -0.15), T(EventTarget.Growth, -0.20), T(EventTarget.Gold, 0.12), T(EventTarget.Bonds, 0.03) }, index: -0.04),
            E(15, "Gold slump", EventMood.Bad, 1,
                "🪙 **Gold slumps.** A big holder is dumping and {gold} is falling, with some of that money chasing {crypto} instead.",
                new[] { T(EventTarget.Gold, -0.15), T(EventTarget.Crypto, 0.10) }),
            E(16, "Bond yield spike", EventMood.Bad, 1,
                "🧾 **A bond sell-off.** Yields spiked, so {bonds} lost value, and {lowrisk} fell with it.",
                new[] { T(EventTarget.Bonds, -0.07), T(EventTarget.LowRisk, -0.05) }),

            E(17, "Flight to safety", EventMood.Mixed, 2,
                "🛟 **A flight to safety.** Investors are scared and running to {gold} and {bonds}, selling {growth}, {wild} and {crypto} to do it.",
                new[] { T(EventTarget.Gold, 0.22), T(EventTarget.Bonds, 0.04), T(EventTarget.Growth, -0.10), T(EventTarget.Wild, -0.15), T(EventTarget.Crypto, -0.15) }),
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
        /// The drift a stock gets on each tick: the crash's while one runs, else the running event's on a stock it touches (no pull back to its
        /// base while it runs, like the crash), else none. A bond takes the drift as a price move, since it has no base to be pulled to.
        /// </summary>
        public static MarketDrift DriftFor(Stock stock, CoinAccounts data) => DriftFor(stock, data.MarketPhase, data.CrisisSeverity, data);

        public static MarketDrift DriftFor(Stock stock, CrisisPhase crash, double severity, CoinAccounts data)
        {
            if (crash != CrisisPhase.None) return MarketCycle.DriftFor(stock, crash, severity);
            var ev = data.EventPhase == EventPhase.None ? null : Find(data.ActiveEventId);
            var target = TargetOf(stock);
            if (ev == null || target == null) return MarketDrift.None;

            double total = TotalLog(ev, target.Value, data.EventSize);
            if (total == 0) return MarketDrift.None;
            double perTick = data.EventPhase == EventPhase.Running
                ? total / (ev.RunDays * Stock.TicksPerDay)
                : -total * ev.Retrace / (AftermathDays * Stock.TicksPerDay);
            return new MarketDrift(perTick, 1, false);
        }

        /// <summary>The stocks an event moved keep their new level as their base, so the old one stops pulling them back. Bonds have no base.</summary>
        public static void Rebase(IEnumerable<Stock> stocks, int eventId)
        {
            var ev = Find(eventId);
            if (ev == null) return;
            foreach (var stock in stocks)
            {
                var target = TargetOf(stock);
                if (target != null && stock.Role != StockRole.Bond && ev.Effects.Any(e => e.Target == target))
                    stock.BasePrice = stock.FairPrice;
            }
        }

        /// <summary>Moves the property index for one day of the running event, after the day's normal step. Does nothing when no event runs.</summary>
        public static void StepProperty(CoinAccounts data, ref double index)
        {
            var ev = data.EventPhase == EventPhase.None ? null : Find(data.ActiveEventId);
            if (ev == null || ev.IndexMove == 0) return;
            double total = IndexLog(ev, data.EventSize);
            double log = data.EventPhase == EventPhase.Running ? total / ev.RunDays : -total * ev.Retrace / AftermathDays;
            index = Math.Max(PropertyCatalog.IndexFloor, index * Math.Exp(log));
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
        /// Advances the event by one UTC day: counts the running one down (run, aftermath, end), or starts a new one at random. Returns
        /// a headline to post, or null. Draws from <paramref name="random"/> only when an event could start: the roll, the pick, the size.
        /// </summary>
        /// <param name="namesOf">The live symbols of a group for the headline; null or empty gives just the group's name.</param>
        public static string AdvanceDay(CoinAccounts data, long day, Func<double> random, Func<EventTarget, string> namesOf = null)
        {
            if (data.MarketPhase != CrisisPhase.None)
            {
                //a crash overrides events: any running one is dropped (the crash resets the stocks' base itself), and none start
                Clear(data);
                data.EventResetId = 0;
                return null;
            }

            if (data.EventPhase != EventPhase.None)
            {
                if (Find(data.ActiveEventId) == null)
                {
                    Clear(data); //an event no longer in the table
                }
                else
                {
                    data.EventDaysLeft--;
                    if (data.EventDaysLeft > 0) return null;
                    if (data.EventPhase == EventPhase.Running)
                    {
                        data.EventPhase = EventPhase.Aftermath;
                        data.EventDaysLeft = AftermathDays;
                        return null;
                    }
                    data.EventResetId = data.ActiveEventId;
                    Clear(data);
                    //a new one can start the same day
                }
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
            return $"{story}\n**Over the next {RunLength(ev)}:** {EffectsText(ev, size)}. Part of the move fades back the day after. See `.news`.";
        }

        private static string RunLength(MarketEvent ev) => ev.RunDays == 1 ? "day" : $"{ev.RunDays} days";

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

        /// <summary>One line for `.stocks`, `.property` and `.news` on the running event, or null when none is running.</summary>
        public static string StatusLine(CoinAccounts data)
        {
            var ev = data.EventPhase == EventPhase.None ? null : Find(data.ActiveEventId);
            if (ev == null) return null;
            int days = Math.Max(1, data.EventDaysLeft);
            string when = data.EventPhase == EventPhase.Running
                ? $"about {days} more day{(days == 1 ? "" : "s")} to run, then part of it fades back"
                : "part of the move is fading back today";
            return $"{ev.Emoji} **Market event: {ev.Name}**: {EffectsText(ev, data.EventSize)} ({when}).";
        }
    }
}
