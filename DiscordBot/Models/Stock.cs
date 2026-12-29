using System;
using System.Collections.Generic;

namespace DiscordBot.Models
{
    /// <summary>What kind of listing a stock is. Safe havens and bonds are not hit the way ordinary stocks are in a crisis.</summary>
    public enum StockRole
    {
        /// <summary>An ordinary company stock, from the random pool.</summary>
        Normal,
        /// <summary>Gold: rallies while the market falls, then fades back to its base.</summary>
        SafeHaven,
        /// <summary>Government bonds: a small steady yield, almost no swing, unaffected by a crisis.</summary>
        Bond
    }

    public class Stock
    {
        public const double MinPrice = 1.00;
        /// <summary>
        /// Crypto can crash far further than other stocks (a mega crash is up to 100,000x down), so its floor is a cent. Prices under a
        /// dollar are kept to 4 decimals (<see cref="RoundPrice"/>).
        /// </summary>
        public const double CryptoMinPrice = 0.01;
        /// <summary>5 minute ticks in a day.</summary>
        public const int TicksPerDay = 24 * 60 / 5;
        /// <summary>Bond yield per hour, as a log move: 0.1% an hour, about 2.4% a day. Scaled to the game's hours (a house's rent is 0.7% an hour), so a bond is a steady holding over a 2 to 4 week season.</summary>
        public const double BondGrowthPerHour = 0.001;
        /// <summary>Bond noise per tick, as a log move. Tiny, so the yield is what shows.</summary>
        public const double BondNoise = 0.0001;
        public const int MinTier = 1;
        public const int MaxTier = 6;
        /// <summary>The crypto tier: calm-ish noise, then sudden bursts of mooning or crashing, and a rebound after a crash.</summary>
        public const int CryptoTier = 6;
        /// <summary>The fresh push a tick gives an idle crypto, as a log move (about ±7%, before <see cref="StepCarry"/> and <see cref="Turbulence"/>). Symmetric in log space, so it has no downward drift.</summary>
        public const double CryptoSwing = 0.072;
        /// <summary>Chance per idle tick that a moon streak starts. Equal to <see cref="CryptoCrashChance"/>.</summary>
        public const double CryptoMoonChance = 0.0225;
        /// <summary>
        /// Chance per idle tick that a crash streak starts. Moons and crashes are equally likely and equally big (in log terms). Bigger
        /// or more frequent moons than crashes made the average crypto price several times its launch price, so holding it was a
        /// money machine and calls on it could never compete.
        /// </summary>
        public const double CryptoCrashChance = 0.0225;
        /// <summary>How many times longer a crash or a moon runs than it used to (its steps are that much smaller, so it is the same size overall).</summary>
        public const int CryptoStreakStretch = 3;
        /// <summary>A streak lasts this many ticks (45 minutes to 2 hours).</summary>
        public const int CryptoStreakMinTicks = 3 * CryptoStreakStretch, CryptoStreakMaxTicks = 8 * CryptoStreakStretch;
        /// <summary>Each tick of a streak moves the price by this log amount (+1.7% to +5% up, or the same down in log terms).</summary>
        public const double CryptoStepMin = 0.05 / CryptoStreakStretch, CryptoStepMax = 0.15 / CryptoStreakStretch;
        /// <summary>Ticks (about 5 hours) of recovery after a crash streak ends: a long bottom, then a rebound.</summary>
        public const int CryptoRecoveryTicks = CryptoBottomTicks + CryptoReboundTicks;
        /// <summary>The first recovery ticks, before the rebound, when the price just sits near the bottom (it was 6; crashes ended too soon).</summary>
        public const int CryptoBottomTicks = 6 * CryptoStreakStretch;
        /// <summary>The last this many recovery ticks are the rebound. The ticks before them are the bottom.</summary>
        public const int CryptoReboundTicks = 40;
        /// <summary>Largest log move per tick at the bottom, up or down.</summary>
        public const double CryptoBottomSwing = 0.032;
        /// <summary>Largest log move per tick while rebounding, up or down.</summary>
        public const double CryptoReboundSwing = 0.048;
        /// <summary>Fraction of the log gap to the base price closed per tick while rebounding. Strong enough to beat the noise.</summary>
        public const double CryptoReboundReversion = 0.06;
        /// <summary>
        /// Mega events: a crypto can boom or crash by 10x up to 100,000x. Each is checked per idle tick, after the small streaks above,
        /// and the two are equally likely. A coin is idle (not in a streak or a recovery) about 32% of the time (streaks and bottoms run longer
        /// than they used to), so a chance of 1 in 185 per idle tick comes to about one boom and one crash every 2 days, or about 10 of
        /// each in a 3 week season.
        /// </summary>
        public const double CryptoMegaChance = 1.0 / 185;
        /// <summary>
        /// The size of a mega event is a log move of at least ln 10 plus an exponential extra, cut off at ln 100,000: every one is at
        /// least 10x, 1 in 10 reaches 100x, 1 in 100 reaches 1,000x, 1 in 1,000 reaches 10,000x, and none passes 100,000x.
        /// </summary>
        public const double CryptoMegaMinLog = 2.302585092994046, CryptoMegaMaxLog = 11.512925464970229;
        /// <summary>A mega move is spread over this many ticks, so the chart ramps. Afterwards it fades back at the normal pull.</summary>
        public const int CryptoMegaMinTicks = 2 * CryptoStreakStretch, CryptoMegaMaxTicks = 6 * CryptoStreakStretch;
        /// <summary>Selling can push a crypto's quote down at most this far (as a fraction of the fair price). Buying has no limit: the market is thin.</summary>
        public const double CryptoMaxSellImpact = 0.95;
        /// <summary>A coin lives this many ticks before it collapses: 3 to 7 days, picked at random when it launches.</summary>
        public const int CryptoMinLifeTicks = 3 * TicksPerDay, CryptoMaxLifeTicks = 7 * TicksPerDay;
        /// <summary>The final collapse takes this many ticks (an hour): the price falls in uneven log steps to its floor, then the coin is gone.</summary>
        public const int CryptoCollapseTicks = 12;
        /// <summary>Pull back to the base price on normal ticks, which bleeds off a moon over a few hours.</summary>
        public const double CryptoMeanReversionRate = 0.03;
        /// <summary>A rough per-tick volatility for crypto, covering the bursts as well as the noise.</summary>
        public const double CryptoTickVolatility = 0.25;
        /// <summary>Shares a crypto is issued with. A thin market, so trades move it more.</summary>
        public const double CryptoSharesOutstanding = 20_000;
        /// <summary>
        /// Fraction of the log gap between the price and <see cref="BasePrice"/> closed on each tick: half of it in about 7 hours. It was 0.05 with
        /// swings 2.5 times as big, which kept prices in the same range but made every chart a band of static instead of a line that wanders.
        /// </summary>
        public const double MeanReversionRate = 0.008;
        /// <summary>The fresh push a tick gives an ordinary stock, as a share of its tier's <see cref="MaxSwingByTier"/>.</summary>
        public const double StepShare = 0.36;
        /// <summary>
        /// The share of a tick's move that carries into the next one, so prices curve instead of zigzagging. Kept low on purpose: a longer
        /// carry would let anyone make money by buying whatever just went up.
        /// </summary>
        public const double StepCarry = 0.1;
        /// <summary>How the size of the swings follows recent swings (quiet spells and busy spells, as in a real market): see <see cref="NextStep"/>.</summary>
        private const double TurbulencePersistence = 0.88, TurbulenceReaction = 0.08, MinTurbulence = 0.25, MaxTurbulence = 5;
        /// <summary>A mega move or the final collapse takes uneven steps: each is up to this much bigger or smaller than an even share of what is left.</summary>
        private const double SlideUnevenness = 0.6;
        /// <summary>One price per 5 minute tick, so this is 7 days.</summary>
        public const int MaxHistoryPoints = 7 * 24 * 12;

        /// <summary>How far a trade moves the price: impact = this × √(shares traded ÷ shares outstanding). Trading 10% of the shares moves it about 5%.</summary>
        public const double ImpactCoefficient = 0.16;
        /// <summary>Share of the temporary trading impact left after each 5 minute tick, so it fades over a few ticks.</summary>
        public const double ImpactDecayPerTick = 0.5;
        /// <summary>Largest move trading can cause in either direction, as a fraction of the fair price.</summary>
        public const double MaxImpact = 0.5;
        /// <summary>Fixed bid-ask spread as a fraction of the price. Buys pay half of it above the mid, sells receive half below.</summary>
        public const double Spread = 0.0025;
        /// <summary>Tax taken from the gross value of every sale. The money leaves the economy, so churning the same stock costs.</summary>
        public const double SellTaxRate = 0.005;

        /// <summary>The sell tax on a gross sale value, to the cent.</summary>
        public static double TaxOn(double grossSale) => Math.Round(grossSale * SellTaxRate, 2);

        /// <summary>Shares a new stock is issued with. Trades are measured against this, so a bigger float takes more buying to move.</summary>
        public const double DefaultSharesOutstanding = 100_000;

        /// <summary>Max swing (fraction of price, up or down) allowed in a single 5 minute tick for each risk tier.</summary>
        public static readonly IReadOnlyDictionary<int, double> MaxSwingByTier = new Dictionary<int, double>
        {
            { 1, 0.01 },
            { 2, 0.03 },
            { 3, 0.07 },
            { 4, 0.15 },
            { 5, 0.30 },
            { 6, 0.35 } //crypto: the biggest single-tick move, which only a burst reaches
        };

        public string Symbol { get; set; }
        public string Name { get; set; }
        public int RiskTier { get; set; }
        /// <summary>The quoted price everyone sees and trades at. This is <see cref="FairPrice"/> plus the trading <see cref="Impact"/>.</summary>
        public double Price { get; set; }
        public double PreviousPrice { get; set; }
        /// <summary>The price the stock is pulled back towards, so percentage swings can't compound into a slide to zero.</summary>
        public double BasePrice { get; set; }
        /// <summary>The price it was listed at. Unlike <see cref="BasePrice"/> (which events and market crashes move) this never changes; 0 on a coin saved before it existed.</summary>
        public double LaunchPrice { get; set; }
        /// <summary>The tick-driven price, before any move caused by trading.</summary>
        public double FairPrice { get; set; }
        /// <summary>Signed temporary move caused by trading, as a fraction of <see cref="FairPrice"/>. Fades on each tick.</summary>
        public double Impact { get; set; }
        /// <summary>Total shares in the market for this stock. Trades are sized against it.</summary>
        public double SharesOutstanding { get; set; } = DefaultSharesOutstanding;
        /// <summary>Ticks of recovery left after a crypto crash streak. 0 when not recovering.</summary>
        public int CrashRecoveryTicks { get; set; }
        /// <summary>Ticks left of a crypto burst: positive for a moon, negative for a crash. 0 when none.</summary>
        public int MomentumTicks { get; set; }
        /// <summary>Ticks left of a crypto mega boom (positive) or mega crash (negative). 0 when none.</summary>
        public int MegaTicks { get; set; }
        /// <summary>The log move each tick of the running mega event (always positive; the sign is on <see cref="MegaTicks"/>).</summary>
        public double MegaStep { get; set; }
        /// <summary>The log move left in the running mega event (always positive). 0 on one saved before it existed, which finishes in even steps of <see cref="MegaStep"/>.</summary>
        public double MegaLogLeft { get; set; }
        /// <summary>The last tick's ordinary log move, part of which carries into the next (<see cref="StepCarry"/>).</summary>
        public double LastStep { get; set; }
        /// <summary>How busy trading is: the variance of the swings, 1 on average.</summary>
        public double Turbulence { get; set; } = 1;
        /// <summary>Ticks this crypto has been listed. Counted by <see cref="StockService"/> (a coin saved before lifespans starts at 0 and gets a full life).</summary>
        public int AgeTicks { get; set; }
        /// <summary>How many ticks this crypto lives before it collapses (<see cref="CryptoMinLifeTicks"/> to <see cref="CryptoMaxLifeTicks"/>). 0 until set.</summary>
        public int LifespanTicks { get; set; }
        /// <summary>Ticks left of the final collapse. 0 when it isn't collapsing.</summary>
        public int CollapseTicksLeft { get; set; }
        /// <summary>The quote when the collapse began, for the headline when the coin is gone.</summary>
        public double CollapseStartPrice { get; set; }
        /// <summary>The collapse has finished: this coin is worth nothing and is about to be taken off the market.</summary>
        public bool Collapsed { get; set; }
        /// <summary>The final collapse is under way.</summary>
        public bool IsCollapsing => CollapseTicksLeft > 0;

        /// <summary>A lifespan in ticks for a uniform draw in [0, 1): 3 to 7 days.</summary>
        public static int LifespanFor(double u) => CryptoMinLifeTicks + (int)Math.Min(CryptoMaxLifeTicks - CryptoMinLifeTicks, Math.Floor(u * (CryptoMaxLifeTicks - CryptoMinLifeTicks + 1)));

        /// <summary>
        /// Starts the final collapse: every other move stops and the price falls to its floor over <see cref="CryptoCollapseTicks"/> ticks. Nothing
        /// tells the players: it looks like any other mega crash until the coin is gone.
        /// </summary>
        public void BeginCollapse()
        {
            MomentumTicks = 0;
            MegaTicks = 0;
            CrashRecoveryTicks = 0;
            CollapseStartPrice = Price;
            CollapseTicksLeft = CryptoCollapseTicks;
        }

        /// <summary>
        /// During a market crisis, the price an ordinary stock is pulled towards instead of <see cref="BasePrice"/>: where it was when
        /// the crisis began, moved by the crisis drift each tick. 0 outside a crisis (and on saves from before).
        /// </summary>
        public double CrisisAnchor { get; set; }
        /// <summary>Quoted price at each tick, oldest first.</summary>
        public List<double> History { get; set; } = new List<double>();

        public double PercentChange => PreviousPrice <= 0 ? 0 : (Price - PreviousPrice) / PreviousPrice * 100;

        /// <summary>% change of the quote from the launch price (<see cref="BasePrice"/>). Unlike the kept history, this never rolls off.</summary>
        public double AllTimeChange => BasePrice <= 0 ? 0 : (Price - BasePrice) / BasePrice * 100;

        public bool IsCrypto => RiskTier == CryptoTier;

        /// <summary>The lowest this stock's price can go: a dollar, or a cent for crypto.</summary>
        public double FloorPrice => IsCrypto ? CryptoMinPrice : MinPrice;

        /// <summary>Rounds a price to the cent, or to 4 decimals under a dollar, so a cheap crypto isn't bought at a rounded-down price.</summary>
        public static double RoundPrice(double price) => price < 1 ? Math.Round(price, 4) : Math.Round(price, 2);

        /// <summary>A price for text: cents normally, 4 decimals under a dollar (a crashed crypto).</summary>
        public static string FormatPrice(double price) => price < 1 ? price.ToString("N4") : price.ToString("N2");

        /// <summary>Normal, safe haven or bond. Old saved stocks load as Normal.</summary>
        public StockRole Role { get; set; } = StockRole.Normal;

        /// <summary>Marks a safe haven or bond in listings. Null for an ordinary stock.</summary>
        public string TypeEmoji => Role == StockRole.SafeHaven ? "🥇" : Role == StockRole.Bond ? "🏦" : null;

        /// <summary>What kind of listing this is, for headers: "safe haven", "bond", or the tier for ordinary stocks.</summary>
        public string KindLabel => Role == StockRole.SafeHaven ? "safe haven" : Role == StockRole.Bond ? "bond" : $"tier {RiskTier}";

        /// <summary>Rough standard deviation of one tick's move, as a fraction of the price, once what carries over is counted.</summary>
        public double TickVolatility => IsCrypto ? CryptoTickVolatility : MaxSwingByTier[RiskTier] * StepShare / (1 - StepCarry) / Math.Sqrt(3);

        /// <summary>
        /// The next ordinary log move: a fresh push of up to <paramref name="swing"/> either way (<paramref name="noise"/> in [-1, 1)) plus part of
        /// the last move. The push is bigger after big pushes and smaller after small ones, so charts have calm and busy spells.
        /// </summary>
        private double NextStep(double noise, double swing)
        {
            double turbulence = Turbulence > 0 ? Turbulence : 1;
            LastStep = StepCarry * LastStep + noise * swing * Math.Sqrt(turbulence);
            double next = 1 - TurbulencePersistence - TurbulenceReaction + turbulence * (TurbulencePersistence + TurbulenceReaction * 3 * noise * noise); //3 x noise² is 1 on average
            Turbulence = Math.Clamp(next, MinTurbulence, MaxTurbulence);
            return LastStep;
        }

        /// <summary>One uneven step of a slide with <paramref name="left"/> to go in <paramref name="ticks"/> ticks. The last step takes all that is left.</summary>
        private static double SlideStep(double left, int ticks, double noise) =>
            ticks <= 1 ? left : left / ticks * (1 + SlideUnevenness * noise);

        /// <summary>
        /// Moves the fair price by a random step (<see cref="NextStep"/>), pulls it back towards <see cref="BasePrice"/>,
        /// then lets the trading impact fade. <paramref name="random"/> returns a value in [0, 1).
        /// Crypto works in log space and has bursts: a moon or crash streak of several big steps, then after a crash a short
        /// bottom and a strong rebound. Random draws, in order: the noise, then for a streak tick the step size, or for an idle
        /// tick the event roll (and, if a streak starts, its length and then the first step size).
        /// </summary>
        public void ApplyTick(Func<double> random) => ApplyTick(random, MarketDrift.None);

        /// <summary>As <see cref="ApplyTick(Func{double})"/>, with a market-wide crisis drift on top (see <see cref="MarketCycle"/>).</summary>
        public void ApplyTick(Func<double> random, MarketDrift drift)
        {
            double noise = random() * 2 - 1; //uniform in [-1, +1)

            if (IsCrypto && CollapseTicksLeft > 0)
            {
                //the final collapse: uneven log steps to the floor (as a mega crash takes, so it doesn't give itself away), ignoring everything
                //else. The last step lands exactly on it
                double fall = SlideStep(Math.Log(Math.Max(FairPrice, FloorPrice) / FloorPrice), CollapseTicksLeft, noise);
                CollapseTicksLeft--;
                PreviousPrice = Price;
                FairPrice = CollapseTicksLeft == 0 ? FloorPrice : Math.Max(FloorPrice, Math.Round(FairPrice * Math.Exp(-fall), 4));
                Impact *= ImpactDecayPerTick;
                RefreshQuote();
                if (CollapseTicksLeft == 0) Collapsed = true;
                return;
            }

            if (Role == StockRole.Bond)
            {
                //bonds don't round to the cent, or the small daily yield would be lost on every tick
                double bondMoved = FairPrice * Math.Exp(BondGrowthPerHour * 24 / TicksPerDay + noise * BondNoise);
                PreviousPrice = Price;
                FairPrice = Math.Max(MinPrice, bondMoved);
                Impact *= ImpactDecayPerTick;
                RefreshQuote();
                return;
            }

            double moved;
            double reversion = MeanReversionRate;

            if (!IsCrypto)
            {
                moved = FairPrice * Math.Exp(NextStep(noise, MaxSwingByTier[RiskTier] * StepShare * drift.SwingScale));
            }
            else if (MegaTicks != 0)
            {
                //a mega boom or crash in progress: nothing else moves the price
                int direction = Math.Sign(MegaTicks);
                double left = MegaLogLeft > 0 ? MegaLogLeft : MegaStep * Math.Abs(MegaTicks);
                double step = SlideStep(left, Math.Abs(MegaTicks), noise);
                moved = FairPrice * Math.Exp(direction * step);
                MegaLogLeft = left - step;
                MegaTicks -= direction;
                reversion = 0;
            }
            else if (MomentumTicks != 0)
            {
                int direction = Math.Sign(MomentumTicks);
                moved = FairPrice * Math.Exp(direction * StreakStep(random));
                MomentumTicks -= direction;
                if (MomentumTicks == 0 && direction < 0)
                    CrashRecoveryTicks = CryptoRecoveryTicks;
                reversion = 0;
            }
            else if (CrashRecoveryTicks > 0)
            {
                bool bottom = CrashRecoveryTicks > CryptoReboundTicks;
                CrashRecoveryTicks--;
                moved = FairPrice * Math.Exp(noise * (bottom ? CryptoBottomSwing : CryptoReboundSwing));
                reversion = bottom ? 0 : CryptoReboundReversion;
            }
            else
            {
                double roll = random();
                bool crash = roll < CryptoCrashChance;
                bool moon = !crash && roll < CryptoCrashChance + CryptoMoonChance;
                double streakEnd = CryptoCrashChance + CryptoMoonChance;
                bool megaCrash = !crash && !moon && roll < streakEnd + CryptoMegaChance;
                bool megaBoom = !crash && !moon && !megaCrash && roll < streakEnd + 2 * CryptoMegaChance;
                if (megaCrash || megaBoom)
                {
                    //size, then length: a log move of at least ln 10, with an exponential tail, cut off at ln 100,000
                    double size = MegaSize(random());
                    int length = CryptoMegaMinTicks + (int)(random() * (CryptoMegaMaxTicks - CryptoMegaMinTicks + 1));
                    int direction = megaCrash ? -1 : 1;
                    MegaStep = size / length;
                    moved = FairPrice * Math.Exp(direction * MegaStep);
                    MegaTicks = direction * (length - 1); //this tick was the first of the move
                    MegaLogLeft = size - MegaStep;
                    reversion = 0;
                }
                else if (crash || moon)
                {
                    int length = CryptoStreakMinTicks + (int)(random() * (CryptoStreakMaxTicks - CryptoStreakMinTicks + 1));
                    int direction = crash ? -1 : 1;
                    moved = FairPrice * Math.Exp(direction * StreakStep(random));
                    MomentumTicks = direction * (length - 1); //this tick was the first of the streak
                    reversion = 0;
                }
                else
                {
                    moved = FairPrice * Math.Exp(NextStep(noise, CryptoSwing));
                    reversion = CryptoMeanReversionRate;
                }
            }

            moved *= Math.Exp(drift.LogPerTick);
            double target = BasePrice;
            if (drift.AllowReversion)
                CrisisAnchor = 0;
            else if (IsCrypto)
                reversion = 0; //crypto just follows the drift: its noise has no downward pull and its bursts are meant to run
            else
            {
                //during a crisis the price is pulled towards a price that itself follows the crisis drift, not towards the old base,
                //so the typical stock falls by its stated amount and the spread stays as narrow as in normal trading. The noise is
                //symmetric in log terms, so it adds no fall of its own
                if (CrisisAnchor <= 0) CrisisAnchor = FairPrice;
                CrisisAnchor = Math.Max(FloorPrice, CrisisAnchor * Math.Exp(drift.LogPerTick));
                target = CrisisAnchor;
            }
            moved = Math.Max(FloorPrice, moved);
            if (target > 0 && reversion > 0)
                moved *= Math.Pow(target / moved, reversion);

            PreviousPrice = Price;
            //four decimals, so a slow crisis drift on a cheap stock isn't rounded away every tick (the quote is still shown to the cent)
            FairPrice = Math.Max(FloorPrice, Math.Round(moved, 4));
            Impact *= ImpactDecayPerTick;
            RefreshQuote();
        }

        /// <summary>The log size of a mega event for a uniform draw <paramref name="u"/> in [0, 1): at least ln 10, an exponential tail, cut off at ln 100,000.</summary>
        public static double MegaSize(double u) => Math.Min(CryptoMegaMinLog - Math.Log(1 - u), CryptoMegaMaxLog);

        private static double StreakStep(Func<double> random) => CryptoStepMin + random() * (CryptoStepMax - CryptoStepMin);

        /// <summary>
        /// The fill price for a trade of <paramref name="shares"/> (negative to sell) and the impact it would leave.
        /// The mid fill is the midpoint of the quote before and after the move, so a big order pays for part of its own impact.
        /// The spread is then added on a buy or taken off on a sell, so a round trip always costs <see cref="Spread"/>.
        /// Does not change the stock.
        /// </summary>
        public (double Fill, double NewImpact) PreviewTrade(int shares) => PreviewTrade(shares, Spread);

        /// <summary>As <see cref="PreviewTrade(int)"/> with a different spread.</summary>
        public (double Fill, double NewImpact) PreviewTrade(int shares, double spread)
        {
            if (IsCrypto) return PreviewCryptoTrade(shares, spread);

            double move = ImpactCoefficient * Math.Sqrt(Math.Abs(shares) / SharesOutstanding) * Math.Sign(shares);
            double newImpact = Math.Max(-MaxImpact, Math.Min(MaxImpact, Impact + move));
            double after = PriceAt(FairPrice, newImpact);
            double mid = (Price + after) / 2;
            double fill = Math.Max(MinPrice, mid * (1 + Math.Sign(shares) * spread / 2));
            return (RoundPrice(fill), newImpact);
        }

        /// <summary>
        /// A crypto trade. The market is thin and a mega boom can multiply the price, so trading impact has no 50% cap: buying follows
        /// the square-root law all the way, and selling can push the quote down at most <see cref="CryptoMaxSellImpact"/>. The fill is
        /// the average price along the impact curve (not the midpoint), so a big order pays for its own impact.
        /// </summary>
        private (double Fill, double NewImpact) PreviewCryptoTrade(int shares, double spread)
        {
            double quantity = Math.Abs((double)shares);
            double scale = ImpactCoefficient * Math.Sqrt(quantity / SharesOutstanding);
            double newImpact, averageImpact;
            if (shares >= 0)
            {
                newImpact = Impact + scale;
                averageImpact = Impact + scale * 2.0 / 3.0;
            }
            else
            {
                newImpact = Math.Max(-CryptoMaxSellImpact, Impact - scale);
                //shares that can be sold before the quote reaches its lowest; beyond that the rest sell at that lowest price
                double headroom = Impact + CryptoMaxSellImpact;
                double untilFloor = headroom <= 0 ? 0 : SharesOutstanding * Math.Pow(headroom / ImpactCoefficient, 2);
                if (quantity <= untilFloor || quantity == 0)
                {
                    averageImpact = Impact - scale * 2.0 / 3.0;
                }
                else
                {
                    double areaAboveFloor = Impact * untilFloor - ImpactCoefficient * (2.0 / 3.0) * Math.Pow(untilFloor, 1.5) / Math.Sqrt(SharesOutstanding);
                    averageImpact = (areaAboveFloor - (quantity - untilFloor) * CryptoMaxSellImpact) / quantity;
                }
            }

            double mid = Math.Max(FloorPrice, FairPrice * (1 + averageImpact));
            double fill = Math.Max(FloorPrice, mid * (1 + Math.Sign(shares) * spread / 2));
            return (RoundPrice(fill), newImpact);
        }

        /// <summary>Records a trade's impact on the quoted price and returns the price it filled at.</summary>
        public double ApplyTrade(int shares)
        {
            var (fill, newImpact) = PreviewTrade(shares);
            Impact = newImpact;
            RefreshQuote();
            return fill;
        }

        /// <summary>
        /// The largest number of shares whose cost fits in <paramref name="cash"/>, and no more than <paramref name="maxShares"/>.
        /// Cost rises with size because of impact, so this searches rather than dividing. Buying pushes the fill up, so the
        /// price is an upper bound.
        /// </summary>
        public int MaxAffordableShares(double cash) => MaxAffordableShares(cash, Spread);

        public int MaxAffordableShares(double cash, double spread, int maxShares = int.MaxValue)
        {
            if (cash < Price || maxShares < 1) return 0;
            //long, so the midpoint can't overflow: with billions of cash the top of the range is int.MaxValue,
            //and an int search there wrapped negative and never finished, freezing the bot
            long low = 0;
            long high = (long)Math.Min(maxShares, Math.Floor(cash / Price));
            while (low < high)
            {
                long mid = low + (high - low + 1) / 2;
                double cost = Math.Round(mid * PreviewTrade((int)mid, spread).Fill, 2);
                if (cost <= cash) low = mid;
                else high = mid - 1;
            }
            return (int)low;
        }

        /// <summary>
        /// The most shares one short can sell: enough to push the quote down <see cref="MaxShortImpact"/> at most. A bigger short would sell
        /// far below the fair price (crypto sells all the way to its floor), so its margin would be tiny next to what buying back costs, and the
        /// price drifting back to fair would close it on its own.
        /// </summary>
        public int MaxShortTradeShares => (int)Math.Min(int.MaxValue, Math.Floor(SharesOutstanding * Math.Pow(MaxShortImpact / ImpactCoefficient, 2)));

        /// <summary>The furthest one short may push the quote down (see <see cref="MaxShortTradeShares"/>).</summary>
        public const double MaxShortImpact = 0.3;

        /// <summary>A short is closed, its margin lost, when the price reaches this many times its entry.</summary>
        public const double ShortLiquidationMultiple = 2;

        /// <summary>
        /// The largest number of shares that can be shorted with <paramref name="cash"/>: the margin (the sale value) plus the
        /// sale tax must fit. Selling pushes the fill down, so this searches rather than dividing.
        /// </summary>
        public int MaxShortableShares(double cash, int maxShares = int.MaxValue)
        {
            if (cash <= 0 || maxShares < 1) return 0;
            //long for the same reason as MaxAffordableShares
            long low = 0;
            long high = (long)Math.Min(maxShares, Math.Floor(cash / FloorPrice));
            while (low < high)
            {
                long mid = low + (high - low + 1) / 2;
                double gross = Math.Round(mid * PreviewTrade(-(int)mid).Fill, 2);
                if (gross + TaxOn(gross) <= cash) low = mid;
                else high = mid - 1;
            }
            return (int)low;
        }

        /// <summary>Shares in one option contract.</summary>
        public const int OptionContractSize = 100;
        /// <summary>An option pays at most this many times its strike per share (a call can only win up to 20x the price it was bought at). A higher cap makes a crypto call dearer than the coin itself, so it could never beat buying (a 6 hour call costs about 67% of the price at 10x, 99% at 30x, 220% at 1,000x), and rare crypto booms would stop the price being found accurately by simulation.</summary>
        public const double MaxOptionPayoutMultiple = 20;
        /// <summary>Fee taken when an old option is cashed out early for debt, into the jackpot.</summary>
        public const double OptionFeeRate = 0.02;

        /// <summary>The quote for a fair price and impact, never below <paramref name="floor"/> (a dollar unless it's a crypto).</summary>
        public static double PriceAt(double fairPrice, double impact, double floor = MinPrice) =>
            Math.Max(floor, RoundPrice(fairPrice * (1 + impact)));

        public void RefreshQuote() => Price = PriceAt(FairPrice, Impact, FloorPrice);

        public void RecordHistory()
        {
            History.Add(Price);
            if (History.Count > MaxHistoryPoints)
                History.RemoveRange(0, History.Count - MaxHistoryPoints);
        }
    }
}
