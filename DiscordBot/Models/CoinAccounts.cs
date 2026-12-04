using Discord.WebSocket;
using DiscordBot.Games.Models.Cards;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace DiscordBot.Models
{
    public class WorthRecord
    {
        public string Name { get; set; }
        public double Worth { get; set; }
        public long UtcTicks { get; set; }
    }

    public class CoinAccounts
    {
        public List<CoinAccount> Accounts { get; set; } = new List<CoinAccount>();
        public string DateDailyIncrementPaidFor { get; set; }
        public List<string> TimesInterestPaidForList { get; set; } = new List<string>();//looks like e.g. "20210202", "20210203"
        public string LastNetWorthSampleHour { get; set; } //yyyyMMddHH (UTC) of the most recent net worth history sample
        /// <summary>Every tax collected (sell tax, donation tax) and every debt repayment. An all-in bet has a small chance to win the whole pool.</summary>
        public double JackpotPool
        {
            get => _jackpotPool;
            set
            {
                //the pool can't pass its cap: whatever would go over is burned (a share of all player wealth or of the top player's, see CoinService.UpdateJackpotCap)
                if (value > JackpotCap)
                {
                    JackpotBurned = Math.Round(JackpotBurned + (value - JackpotCap), 2);
                    value = JackpotCap;
                }
                _jackpotPool = value;
            }
        }
        private double _jackpotPool;

        /// <summary>Trims the pool to the cap (after the cap fell), burning the excess.</summary>
        public void ClampJackpotPool() => JackpotPool = _jackpotPool;

        /// <summary>The most the pool may hold (<c>CoinService.JackpotWealthShareCap</c> of all player wealth or <c>JackpotTopPlayerShareCap</c> of the top player's, whichever is more), set every minute. Not saved; unlimited until first worked out.</summary>
        [Newtonsoft.Json.JsonIgnore] public double JackpotCap { get; set; } = double.PositiveInfinity;
        /// <summary>Everything that was sent to a full jackpot and burned, in total since the first cap.</summary>
        public double JackpotBurned { get; set; }

        /// <summary>Sends incoming money to the account's debt first; what pays the debt goes into the jackpot. Returns what's left for cash.</summary>
        public double PayDebtFrom(CoinAccount account, double amount)
        {
            double before = account.Debt;
            double left = account.PayDebtFrom(amount);
            account.Stats.DebtRepaid += before - account.Debt;
            AddDebtRepaymentToJackpot(before - account.Debt, account);
            return left;
        }

        /// <summary>Pays off as much of the account's debt as its spare cash covers, into the jackpot. Returns how much was paid.</summary>
        public double RepayFromCash(CoinAccount account)
        {
            double paid = account.RepayFromCash();
            account.Stats.DebtRepaid += paid;
            AddDebtRepaymentToJackpot(paid, account);
            return paid;
        }

        /// <summary>Debt paid off goes into the jackpot (less any of it that was jackpot prize money, see <see cref="AddToJackpot"/>).</summary>
        public void AddDebtRepaymentToJackpot(double paid, CoinAccount payer = null) => AddToJackpot(paid, payer);

        /// <summary>
        /// The one way money goes into the jackpot. <paramref name="payer"/> is the player it came out of. Money that a player won from the
        /// jackpot (<see cref="CoinAccount.PrizeMoney"/>) can't go back into it: it is treated as the first money they spend, and the part of
        /// this payment that comes out of it is burned instead of added. <paramref name="spent"/> is what the payer parted with in all, when
        /// only a share of it goes to the jackpot (a lost bet: 75% of the loss), so the prize money is used up by the whole outlay. Returns
        /// what really went in.
        /// </summary>
        public double AddToJackpot(double amount, CoinAccount payer = null, double? spent = null)
        {
            if (!(amount > 0)) return 0;
            double burn = 0;
            if (payer != null && payer.PrizeMoney > 0)
            {
                double outlay = Math.Max(amount, spent ?? amount);
                double tainted = Math.Min(payer.PrizeMoney, outlay);
                burn = amount * (tainted / outlay);
                payer.PrizeMoney = Math.Max(0, payer.PrizeMoney - tainted);
            }
            double added = Math.Round(amount - burn, 2);
            JackpotPool = Math.Round(JackpotPool + added, 2);
            return added;
        }

        /// <summary>The hourly raffle slot that was last drawn, so each slot is drawn once.</summary>
        public long LastRaffleSlot { get; set; }
        /// <summary>The channel of the last money command, where raffle winners are announced.</summary>
        public ulong LastActiveChannelId { get; set; }
        /// <summary>The last few channels money was used in, newest first. Market crash news and patch notes go to all of them.</summary>
        public List<ulong> RecentActiveChannelIds { get; set; } = new List<ulong>();
        public const int RecentChannelCount = 3;
        /// <summary>
        /// The highest total worth each player has ever reached, kept across seasons (`.clear coin` keeps it). Checked every hour and
        /// whenever the all-time leaderboard is shown.
        /// </summary>
        public Dictionary<ulong, WorthRecord> AllTimeBest { get; set; } = new Dictionary<ulong, WorthRecord>();

        /// <summary>Raises the player's record if <paramref name="worth"/> beats it. Returns true when it did.</summary>
        public bool NoteWorth(ulong userId, string name, double worth, DateTime nowUtc)
        {
            if (!double.IsFinite(worth) || worth <= 0) return false;
            lock (AllTimeBest)
            {
                if (AllTimeBest.TryGetValue(userId, out var record))
                {
                    record.Name = name;
                    if (worth <= record.Worth) return false;
                    record.Worth = worth;
                    record.UtcTicks = nowUtc.Ticks;
                    return true;
                }
                AllTimeBest[userId] = new WorthRecord { Name = name, Worth = worth, UtcTicks = nowUtc.Ticks };
                return true;
            }
        }

        /// <summary>When money was last used in each channel (UTC ticks), kept for <see cref="ChannelMemory"/>. Raffle results go to every channel used in the last week.</summary>
        public Dictionary<ulong, long> ChannelLastActiveUtcTicks { get; set; } = new Dictionary<ulong, long>();
        public static readonly TimeSpan ChannelMemory = TimeSpan.FromDays(30);
        /// <summary>The most channels one raffle message goes to.</summary>
        public const int MaxAnnounceChannels = 20;
        /// <summary>The newest patch note (<see cref="PatchNotes.KeyOf"/>) already announced after a restart.</summary>
        public string LastAnnouncedPatch { get; set; }
        /// <summary>Set once the old patch note posts in threads have been deleted (<c>CommandManager.CleanPatchNotesFromThreadsOnce</c>), so it only scans once.</summary>
        public bool PatchNotesThreadCleanupDone { get; set; }
        /// <summary>How bad the running market crash is, 0 (mild) to 1 (brutal). Rolled when it starts.</summary>
        public double CrisisSeverity { get; set; }
        /// <summary>The shared property market index. 1.0 is the base national median; see <see cref="PropertyCatalog"/>.</summary>
        public double PropertyIndex { get; set; } = 1.0;
        /// <summary>+1 for a boom, -1 for a bust.</summary>
        public int PropertyTrendDirection { get; set; } = 1;
        public int PropertyTrendDaysLeft { get; set; }
        /// <summary>The UTC day (days since 1970) the market was last stepped. Stepped once a day.</summary>
        public long LastPropertyDay { get; set; }
        /// <summary>No longer used: holding costs are charged hourly, with the rent. Kept so old saves load.</summary>
        public long LastRentDay { get; set; }
        /// <summary>The UTC hour (hours since 1970) rent was last paid up to.</summary>
        public long LastRentHour { get; set; }
        /// <summary>Where the market is in a rare crash. None is normal trading. See <see cref="MarketCycle"/>.</summary>
        public CrisisPhase MarketPhase { get; set; } = CrisisPhase.None;
        public int MarketPhaseDaysLeft { get; set; }
        /// <summary>The first UTC day another crash may start (days since 1970).</summary>
        public long NextCrisisAllowedDay { get; set; }
        /// <summary>Set when a crash ends, so stocks take their new level as their base on the next tick.</summary>
        public bool CrisisResetPending { get; set; }
        /// <summary>Who is 1st on the leaderboard now (the Most Wanted, with a bounty on their head), and since when (UTC ticks); 0 for nobody.</summary>
        /// <summary>When the next card drop is due (UTC ticks), and the next Vault (<c>CardDrops</c>, <c>HeistManager</c>); 0 means set one.</summary>
        public long NextCardDropUtcTicks { get; set; }
        public long NextVaultUtcTicks { get; set; }
        public ulong MostWantedUserId { get; set; }
        public long MostWantedSinceUtcTicks { get; set; }
        /// <summary>The market event that is on (<see cref="MarketEvents"/>), 0 for none. Ids are saved, so they are never reused.</summary>
        public int ActiveEventId { get; set; }
        public EventPhase EventPhase { get; set; } = EventPhase.None;
        public int EventDaysLeft { get; set; }
        /// <summary>How big the running event is next to its table (0.6 to 1.4), rolled when it starts.</summary>
        public double EventSize { get; set; } = 1;
        /// <summary>An event that has started but whose move hasn't been put on the stocks yet (<c>StockService.ApplyPendingEvent</c>, which runs before the headline is posted), 0 for none.</summary>
        public int PendingJumpId { get; set; }
        public double PendingJumpSize { get; set; } = 1;
        /// <summary>Identifies the pending jump (<see cref="MarketEvents.StampOf"/>), so one that was already put on the stocks before a restart isn't applied twice.</summary>
        public long PendingJumpStamp { get; set; }
        /// <summary>The last event that started, so the same one doesn't come twice running.</summary>
        public int LastEventId { get; set; }
        /// <summary>The latest events that started (newest first, at most <see cref="MarketEvents.MaxRecent"/>), for `.news`.</summary>
        public List<string> RecentEvents { get; set; } = new List<string>();
        /// <summary>Set once every gang's cards that shared a face have been given new ones (<c>CommandManager.RepairDuplicateFacesOnce</c>).</summary>
        public bool CardFaceRepairDone { get; set; }
        /// <summary>
        /// Each player's total worth (cash + stocks + property - debt) when a season was archived (<c>SeasonArchive.Save</c>), by user id. Only
        /// archive files carry it: stocks aren't saved in the accounts, so the archive keeps the worth that includes them.
        /// </summary>
        public Dictionary<ulong, double> ArchivedWorth { get; set; } = new Dictionary<ulong, double>();
        public bool ShouldSerializeArchivedWorth() => ArchivedWorth.Count > 0;
        //old saves kept every gang from the last season ("CarriedGangs", before that "CarriedCards") and handed it back when the account
        //was made again. A new season now starts with no cards, so those are no longer read: they are dropped on the next save

        public class CoinAccount
        {
            public string Name { get; set; }
            public ulong UserId { get; set; }
            public double NetWorth { get; set; }
            /// <summary>
            /// How much of this player's money still came out of the jackpot (what they won from it). When they spend money that would go to the
            /// jackpot (lost bets, taxes, fees, debt repayments) this is used up first and that part is burned, so prize money never goes back in.
            /// Donating passes it on to the receiver.
            /// </summary>
            public double PrizeMoney { get; set; }
            public double NetWinningsToday { get; set; } = 0;
            public string MostRecentDateBonusMet { get; set; }
            public int PrestigeLevel { get; set; } = 0;
            public CoinAccountStats Stats { get; set; } = new CoinAccountStats();
            /// <summary>The player's gang: up to <see cref="GangRules.MaxCards"/> cards, each with its own level (<see cref="GangRules"/>).</summary>
            public List<BattlePerson> Cards { get; set; } = new List<BattlePerson>();
            /// <summary>Old saves: the one card a player had. Moved into <see cref="Cards"/> when loaded, never written.</summary>
            [Newtonsoft.Json.JsonProperty("BattlePerson")]
            public BattlePerson LegacyCard { get; set; }
            public bool ShouldSerializeLegacyCard() => false;

            [System.Runtime.Serialization.OnDeserialized]
            private void MoveOldCard(System.Runtime.Serialization.StreamingContext context)
            {
                if (LegacyCard != null && !Cards.Exists(c => c.Id == LegacyCard.Id))
                    Cards.Add(LegacyCard);
                LegacyCard = null;
            }

            /// <summary>Glitch votes cast today (<see cref="GangRules.VoteGlitch"/>), and the UTC day (yyyyMMdd) they're for.</summary>
            public string GlitchVoteDate { get; set; }
            public int GlitchVotesToday { get; set; }
            public string LastGambleDate { get; set; } //yyyyMMdd (UTC) of the most recent resolved gamble
            /// <summary>Their current three challenges (<see cref="Challenges"/>), when they were dealt, when that set was fully paid, and the streak.</summary>
            public List<Challenge> Challenges { get; set; } = new List<Challenge>();
            public long ChallengeSetUtcTicks { get; set; }
            public long ChallengeSetPaidUtcTicks { get; set; }
            public long LastChallengeSetDoneUtcTicks { get; set; }
            public int ChallengeStreak { get; set; }
            /// <summary>When this player last claimed a card drop (UTC ticks): one claim per <c>CardDrops.ClaimCooldown</c>.</summary>
            public long LastCardClaimUtcTicks { get; set; }
            /// <summary>The channel this player last used money in (<c>CoinService.MarkActive</c>), where their own news (challenges) is posted.</summary>
            public ulong LastChannelId { get; set; }
            /// <summary>The UTC hour (hours since 1970) of the player's last jackpot roll, and how many they've used in it. See <see cref="Managers.BetManager.TryUseJackpotRoll"/>.</summary>
            public long JackpotRollHour { get; set; }
            public int JackpotRollsThisHour { get; set; }

            /// <summary>When (UTC ticks) the player last did something with money. Within 24 hours before a draw enters the raffle (RaffleService.EntryWindow).</summary>
            public long LastActiveUtcTicks { get; set; }
            /// <summary>Power-ups won in the raffle and not used yet.</summary>
            public List<HeldPowerUp> HeldPowerUps { get; set; } = new List<HeldPowerUp>();
            /// <summary>Power-ups that have been used and are running.</summary>
            public List<ActivePowerUp> ActivePowerUps { get; set; } = new List<ActivePowerUp>();
            /// <summary>What the player lost on their last losing bet, and when (UTC ticks), for Time Machine.</summary>
            public double LastLossAmount { get; set; }
            public long LastLossUtcTicks { get; set; }
            /// <summary>Houses the player owns. Bought with cash only. Old saves may still hold apartments until they're bought back.</summary>
            public List<PropertyHolding> Properties { get; set; } = new List<PropertyHolding>();

            /// <summary>Money owed, from power-ups that take more than the player's cash. Counts against net worth and grows with interest.</summary>
            public double Debt { get; set; }
            /// <summary>Saved opposite to <see cref="AutoSellForDebt"/> so that it is on for everyone by default, including accounts saved before it was.</summary>
            public bool AutoSellDisabled { get; set; }
            /// <summary>On by default (`.autosell off` to stop it): stocks and then property are sold every minute to pay off any debt (<see cref="Services.DebtService"/>).</summary>
            [Newtonsoft.Json.JsonIgnore]
            public bool AutoSellForDebt { get => !AutoSellDisabled; set => AutoSellDisabled = !value; }
            /// <summary>The latest attacks on this player, newest first (<see cref="AttackHistory"/>), for `.attacks`.</summary>
            public List<AttackRecord> RecentAttacks { get; set; } = new List<AttackRecord>();

            //raids (`.raid`, Services/RaidService.cs)
            /// <summary>Raids won in a row. A lost raid resets it.</summary>
            public int RaidStreak { get; set; }
            /// <summary>Hired guards (`.guards`) defend until then (UTC ticks).</summary>
            public long GuardsUntilUtcTicks { get; set; }
            /// <summary>When the player's own raids happened (UTC ticks), for the hourly limit.</summary>
            public List<long> RecentRaidUtcTicks { get; set; } = new List<long>();
            /// <summary>The last time this player raided each target (UTC ticks), for the once-per-6-hours rule.</summary>
            public Dictionary<ulong, long> LastRaidOnUtcTicks { get; set; } = new Dictionary<ulong, long>();
            /// <summary>Players who raided this one and can be raided back once, with revenge's bonus.</summary>
            public List<RevengeToken> RevengeTokens { get; set; } = new List<RevengeToken>();
            /// <summary>Old saves: money set aside from this player's raid loot as a bounty. Paid back to them once (<c>RaidService.UpdateMostWanted</c>).</summary>
            public double Bounty { get; set; }
            /// <summary>After a crew robbed this player, nobody can rob them again until then (UTC ticks), except with revenge.</summary>
            public long HeistProtectedUntilUtcTicks { get; set; }

            /// <summary>Interest on debt every hour (it nearly doubles every 7 hours). High on purpose: pay it off.</summary>
            public const double HourlyDebtInterest = 0.10;

            /// <summary>Debt after one hour of interest.</summary>
            public static double GrowDebtOneHour(double debt) =>
                debt <= 0 ? 0 : Math.Round(debt * (1 + HourlyDebtInterest), 2);

            /// <summary>Pays off as much debt as the spare cash covers. Returns how much was paid.</summary>
            public double RepayFromCash()
            {
                if (Debt <= 0 || NetWorth <= 0) return 0;
                double paid = Math.Round(Math.Min(Debt, Math.Floor(NetWorth * 100) / 100), 2);
                if (paid <= 0) return 0;
                Debt = Math.Round(Debt - paid, 2);
                NetWorth -= paid;
                return paid;
            }

            /// <summary>Sends incoming money to the debt first. Returns what is left over for cash.</summary>
            public double PayDebtFrom(double amount)
            {
                if (amount <= 0 || Debt <= 0) return Math.Max(0, amount);
                double paid = Math.Min(Debt, amount);
                Debt = Math.Round(Debt - paid, 2);
                return amount - paid;
            }

            public const int MaxNetWorthHistoryPoints = 30 * 24; //30 days of hourly samples
            /// <summary>Total worth (cash + stocks) sampled once an hour, oldest first. Used for the .networth graph.</summary>
            public List<double> NetWorthHistory { get; set; } = new List<double>();

            /// <summary>
            /// The net worth used as the "ceiling" for bonuses and interest scaling.
            /// With prestige disabled this is always the level 0 amount.
            /// </summary>
            public double GetPrestigeThreshold(bool prestigeDisabled)
            {
                if (!prestigeDisabled) return GetAmountRequiredForNextLevel();
                return new CoinAccount().GetAmountRequiredForNextLevel();
            }

            public double GetAmountRequiredForNextLevel()
            {
                const int baseAmount = 100000;
                double amount;
                if (PrestigeLevel == 0)
                {
                    amount = baseAmount;
                }
                else
                {
                    amount = baseAmount * Math.Pow(10, PrestigeLevel);
                }
                return amount;
            }
        }
    }
}
