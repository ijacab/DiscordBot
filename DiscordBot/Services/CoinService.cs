using Common.Services;
using DiscordBot.Games.Models.Cards;
using DiscordBot.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Services
{
    public class CoinService
    {
        private const string _fileName = "coinaccounts.json";
        private readonly LocalFileService _fileService;
        private readonly AppSettings _appSettings;
        private CoinAccounts _coinAccounts;

        public CoinService(LocalFileService fileService, AppSettings appSettings)
        {
            _fileService = fileService;
            _appSettings = appSettings;
            _coinAccounts = _fileService.GetContent<CoinAccounts>(_fileName).Result;
        }
        public CoinAccounts GetAll()
        {
            return _coinAccounts;
        }

        public double JackpotPool => _coinAccounts.JackpotPool;
        public double JackpotCap => _coinAccounts.JackpotCap;
        public double JackpotBurned => _coinAccounts.JackpotBurned;

        /// <summary>
        /// The jackpot can hold at most this share of all player wealth (the sum of every positive total worth), or
        /// <see cref="JackpotTopPlayerShareCap"/> of the richest player's worth if that is more (a few big players hold most of the wealth,
        /// and a pot smaller than the leader's net worth would never be worth chasing). It used to snowball without
        /// limit: every lost bet, tax and debt repayment fed it, and a winner who re-bet the prize and lost fed it again. Money sent to a full
        /// pool, and whatever a falling cap trims, is burned (<see cref="CoinAccounts.JackpotBurned"/>), which also takes money out of an economy
        /// that pays every account $1,000 an hour.
        /// </summary>
        public const double JackpotWealthShareCap = 0.20;
        /// <summary>The cap is never less than this share of the top player's total worth.</summary>
        public const double JackpotTopPlayerShareCap = 1.50;

        /// <summary>How many minute readings of the cap the pool looks back over: it follows the highest of the last hour, so a dip doesn't burn the pool.</summary>
        public const int JackpotWealthReadings = 60;
        private readonly System.Collections.Generic.Queue<double> _wealthReadings = new System.Collections.Generic.Queue<double>();

        /// <summary>
        /// Works the cap out from everyone's worth, the higher of <see cref="JackpotWealthShareCap"/> of all of it and
        /// <see cref="JackpotTopPlayerShareCap"/> of the richest player's, and trims the pool to it. Returns what was burned by this call. The
        /// cap used is the highest reading in the last <see cref="JackpotWealthReadings"/> calls (an hour of minute loops), so a passing dip (a big
        /// sale's price impact, the daily property step) doesn't burn pool money that wouldn't come back; a lasting fall does lower the cap after the hour.
        /// An unusable reading (no accounts, nothing positive) leaves the cap and the pool alone; an account whose worth isn't a number counts as 0.
        /// </summary>
        public double UpdateJackpotCap(Func<CoinAccount, double> totalWorthOf)
        {
            var accounts = _coinAccounts.Accounts.ToList();
            if (accounts.Count == 0) return 0;
            //one account with a worth that isn't a number counts as nothing, rather than freezing the cap for everyone
            var worths = accounts.Select(a => { double w = totalWorthOf(a); return double.IsFinite(w) ? Math.Max(0, w) : 0; }).ToList();
            //prize money can't be more than what the player is worth: what they lost some other way (a crash, a raid) is no longer theirs to burn
            for (int i = 0; i < accounts.Count; i++)
                accounts[i].PrizeMoney = Math.Min(accounts[i].PrizeMoney, worths[i]);
            double wealth = worths.Sum();
            double top = worths.Max();
            if (!double.IsFinite(wealth) || wealth <= 0) return 0;

            _wealthReadings.Enqueue(Math.Max(wealth * JackpotWealthShareCap, top * JackpotTopPlayerShareCap));
            while (_wealthReadings.Count > JackpotWealthReadings) _wealthReadings.Dequeue();
            double cap = _wealthReadings.Max();

            double before = _coinAccounts.JackpotBurned;
            _coinAccounts.JackpotCap = Math.Floor(cap);
            _coinAccounts.ClampJackpotPool();
            return _coinAccounts.JackpotBurned - before;
        }

        /// <summary>Adds a tax to the jackpot. It is saved with the next Update, which every tax-paying command already does.</summary>
        public void AddToJackpot(double amount, CoinAccount payer = null, double? spent = null) =>
            _coinAccounts.AddToJackpot(amount, payer, spent);

        /// <summary>Takes up to this much out of the jackpot and returns what was there to take. Saved with the next Update.</summary>
        public double RemoveFromJackpot(double amount)
        {
            double taken = Math.Min(Math.Max(0, amount), _coinAccounts.JackpotPool);
            _coinAccounts.JackpotPool -= taken;
            return taken;
        }

        /// <summary>Takes a share of the jackpot and returns it. Saved with the next Update.</summary>
        public double TakeFromJackpot(double fraction)
        {
            double amount = Math.Floor(_coinAccounts.JackpotPool * fraction);
            if (amount <= 0) return 0;
            _coinAccounts.JackpotPool -= amount;
            return amount;
        }

        /// <summary>
        /// True when the bot must not post on its own in this channel: its server lists one channel for that
        /// (<see cref="AppSettings.OnlyAnnounceChannels"/>) and this isn't it or a thread of it. Other servers have no restriction.
        /// Checked when sending, so ids an old save still holds are caught too.
        /// </summary>
        public bool IsQuietChannel(Discord.IChannel channel)
        {
            if (channel is not Discord.IGuildChannel guildChannel) return false;
            if (_appSettings?.OnlyAnnounceChannels == null || !_appSettings.OnlyAnnounceChannels.TryGetValue(guildChannel.GuildId, out ulong allowed)) return false;
            if (channel.Id == allowed) return false;
            return (channel as Discord.WebSocket.SocketThreadChannel)?.ParentChannel?.Id != allowed;
        }

        /// <summary>
        /// The channel to remember when someone uses money in <paramref name="channel"/>: itself, or, in a server that names one channel for the bot's
        /// own posts, that channel (so activity anywhere in the server makes it a place to post, and only then). <paramref name="channel"/> may be null
        /// when it isn't cached; the server is then taken from <paramref name="guildId"/>.
        /// </summary>
        public ulong PostChannelFor(Discord.IChannel channel, ulong channelId, ulong? guildId)
        {
            if (channel != null)
            {
                if (!IsQuietChannel(channel)) return channel.Id;
                guildId = (channel as Discord.IGuildChannel)?.GuildId;
            }
            return guildId.HasValue && _appSettings?.OnlyAnnounceChannels != null && _appSettings.OnlyAnnounceChannels.TryGetValue(guildId.Value, out ulong allowed) ? allowed : channelId;
        }

        /// <summary>Notes that the player just did something with money, and where to post about it (see <see cref="PostChannelFor"/>). Saved with the next Update.</summary>
        public void MarkActive(ulong userId, ulong channelId)
        {
            var account = _coinAccounts.Accounts.Find(a => a.UserId == userId);
            if (account == null) return;
            account.LastActiveUtcTicks = DateTime.UtcNow.Ticks;
            account.LastChannelId = channelId;
            _coinAccounts.LastActiveChannelId = channelId;

            lock (_coinAccounts.ChannelLastActiveUtcTicks)
            {
                var seen = _coinAccounts.ChannelLastActiveUtcTicks;
                seen[channelId] = account.LastActiveUtcTicks;
                if (seen.Count > 100)
                    foreach (ulong old in seen.Where(p => account.LastActiveUtcTicks - p.Value > CoinAccounts.ChannelMemory.Ticks).Select(p => p.Key).ToList())
                        seen.Remove(old);
            }

            var recent = _coinAccounts.RecentActiveChannelIds;
            recent.Remove(channelId);
            recent.Insert(0, channelId);
            if (recent.Count > CoinAccounts.RecentChannelCount)
                recent.RemoveRange(CoinAccounts.RecentChannelCount, recent.Count - CoinAccounts.RecentChannelCount);
        }

        /// <summary>
        /// The last few channels money was used in, newest first. Before any are recorded, the last active channel alone.
        /// Callers skip a channel that <see cref="IsQuietChannel"/> says no to (an old save can still hold one).
        /// </summary>
        public IReadOnlyList<ulong> RecentChannels()
        {
            if (_coinAccounts.RecentActiveChannelIds.Count > 0)
                return _coinAccounts.RecentActiveChannelIds.ToList();
            return _coinAccounts.LastActiveChannelId != 0 ? new List<ulong> { _coinAccounts.LastActiveChannelId } : new List<ulong>();
        }

        /// <summary>
        /// Every channel money was used in within <paramref name="window"/> (newest first, at most <see cref="CoinAccounts.MaxAnnounceChannels"/>).
        /// The recent few are always included, so a bot that was only just updated still has somewhere to post.
        /// </summary>
        public IReadOnlyList<ulong> ActiveChannels(TimeSpan window, DateTime nowUtc)
        {
            long since = nowUtc.Ticks - window.Ticks;
            List<ulong> fresh;
            lock (_coinAccounts.ChannelLastActiveUtcTicks)
                fresh = _coinAccounts.ChannelLastActiveUtcTicks.Where(p => p.Value >= since).OrderByDescending(p => p.Value).Select(p => p.Key).ToList();
            foreach (ulong id in RecentChannels())
                if (!fresh.Contains(id))
                    fresh.Add(id);
            return fresh.Take(CoinAccounts.MaxAnnounceChannels).ToList();
        }

        /// <summary>What the player's houses would sell for right now, after selling costs.</summary>
        public double PropertyValue(CoinAccount account) =>
            account.Properties.Sum(p => PropertyCatalog.SaleValue(p.Kind, _coinAccounts.PropertyIndex));

        /// <summary>Empties the jackpot and returns what was in it. Saved with the next Update.</summary>
        public double TakeJackpot()
        {
            double pool = _coinAccounts.JackpotPool;
            _coinAccounts.JackpotPool = 0;
            return pool;
        }

        public async Task<CoinAccount> Get(ulong userId, string name, double amount = 10000)
        {
            if (!_coinAccounts.Accounts.Exists(a => a.UserId == userId))
                await Add(userId, amount, name);

            return _coinAccounts.Accounts.First(a => a.UserId == userId);
        }

        public async Task<CoinAccount> Add(ulong userId, double netWorth, string name)
        {
            var coinAccount = new CoinAccount()
            {
                Name = name,
                UserId = userId,
                NetWorth = netWorth,
                MostRecentDateBonusMet = DateTimeOffset.UtcNow.ToString("yyyyMMdd")
            };
            _coinAccounts.Accounts.Add(coinAccount);

            string content = Serialize();
            await _fileService.UpdateContent(_fileName, content);
            return coinAccount;
        }

        public async Task Update(ulong userId, double netWorth, string name, bool updateRemote = true)
        {
            bool bonusGranted = false;
            var account = _coinAccounts.Accounts.First(a => a.UserId == userId);
            account.NetWorth = netWorth;
            account.Name = name;

            //update remote with local changes when update remote is true
            if (updateRemote)
            {
                string content = Serialize();
                await _fileService.UpdateContent(_fileName, content);
            }
        }

        /// <summary>
        /// Pays off debt from whatever spare cash each player has, into the jackpot. Called every minute. Players in <paramref name="skipUserIds"/>
        /// have a bet open, so their cash is on the table and is left alone until it resolves.
        /// </summary>
        public async Task RepayDebtsFromCash(IEnumerable<ulong> skipUserIds)
        {
            var skip = new HashSet<ulong>(skipUserIds);
            bool changed = false;
            foreach (var account in _coinAccounts.Accounts.Where(a => a.Debt > 0 && !skip.Contains(a.UserId)))
                changed |= _coinAccounts.RepayFromCash(account) > 0;
            if (changed) await Update();
        }

        /// <summary>Records each account's total worth once per UTC hour, for the .networth graph.</summary>
        public async Task RecordNetWorthHistory(Func<CoinAccount, double> totalWorthOf)
        {
            var hourString = DateTimeOffset.UtcNow.ToString("yyyyMMddHH");
            if (_coinAccounts.LastNetWorthSampleHour == hourString) return;

            foreach (var account in _coinAccounts.Accounts)
            {
                account.NetWorthHistory.Add(totalWorthOf(account));
                _coinAccounts.NoteWorth(account.UserId, account.Name, account.NetWorthHistory[^1], DateTime.UtcNow);
                int excess = account.NetWorthHistory.Count - CoinAccount.MaxNetWorthHistoryPoints;
                if (excess > 0)
                    account.NetWorthHistory.RemoveRange(0, excess);
            }
            _coinAccounts.LastNetWorthSampleHour = hourString;
            await Update();
        }

        /// <summary>
        /// Checks every account's worth against its all-time record. Called every minute (and after each settled bet), so a peak is caught
        /// within the minute rather than at the next hourly sample. Saved with the next update. Returns true if any record rose.
        /// </summary>
        public bool RecordPeaks(Func<CoinAccount, double> totalWorthOf)
        {
            bool raised = false;
            foreach (var account in _coinAccounts.Accounts.ToList())
                raised |= _coinAccounts.NoteWorth(account.UserId, account.Name, totalWorthOf(account), DateTime.UtcNow);
            return raised;
        }

        /// <summary>Folds every account's current worth into the all-time records and returns them best first (names are kept up to date).</summary>
        public List<(WorthRecord Record, ulong UserId)> AllTimeLeaders(Func<CoinAccount, double> totalWorthOf, DateTime nowUtc)
        {
            foreach (var account in _coinAccounts.Accounts.ToList())
            {
                _coinAccounts.NoteWorth(account.UserId, account.Name, totalWorthOf(account), nowUtc);
                if (account.NetWorthHistory.Count > 0) //the last 30 days of hourly samples count too, so the board starts with real peaks
                    _coinAccounts.NoteWorth(account.UserId, account.Name, account.NetWorthHistory.Max(), nowUtc);
            }
            lock (_coinAccounts.AllTimeBest)
                return _coinAccounts.AllTimeBest.OrderByDescending(p => p.Value.Worth).Select(p => (p.Value, p.Key)).ToList();
        }

        public async Task Update()
        {
            await _fileService.UpdateContent(_fileName, Serialize());
        }

        /// <summary>
        /// The save as JSON. Accounts change on several threads (commands, buttons, game loops), so a list can change while it's
        /// being written out; that's retried rather than crashing the save.
        /// </summary>
        private string Serialize()
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    lock (Money.Sync) return JsonConvert.SerializeObject(_coinAccounts);
                }
                catch (InvalidOperationException) when (attempt < 5)
                {
                    System.Threading.Thread.Sleep(5);
                }
            }
        }

        /// <summary>
        /// INTENTIONAL, don't "fix": every account gets this every hour, with the hourly interest (it has always been called the
        /// daily $1,000 but is paid hourly, and the owner likes it that way).
        /// </summary>
        public const double HourlyIncome = 1_000;

        /// <summary>
        /// A new season: every account goes, cash, property, debt and gang cards with it. Only the all-time records and the one-off
        /// face-repair flag stay. The save is written twice, a few seconds apart, so a save of the old season that was already being
        /// written when the clear ran can't be the one left on disk.
        /// </summary>
        public async Task ClearAll()
        {
            lock (Money.Sync)
            {
                var best = new Dictionary<ulong, WorthRecord>(_coinAccounts.AllTimeBest); //records survive a new season
                bool faces = _coinAccounts.CardFaceRepairDone; //a one-off fix, not part of a season
                _coinAccounts = new CoinAccounts { AllTimeBest = best, CardFaceRepairDone = faces };
                _wealthReadings.Clear(); //the new season's wealth starts fresh
            }
            await _fileService.UpdateContent(_fileName, Serialize());
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(ClearRewriteDelay);
                    await Update();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Rewriting the save after a clear failed (the next save writes it anyway): {ex.Message}");
                }
            });
        }

        /// <summary>How long after a clear the save is written again, in the background.</summary>
        public static readonly TimeSpan ClearRewriteDelay = TimeSpan.FromSeconds(3);

        /// <summary>
        /// True when the player has nothing at all: under $1 of cash, no cash held in a bet, no property, and no stocks, shorts or open bet.
        /// Their debt stops growing, or 10% an hour on top of a $1,000 handout would keep them in debt for good, with nothing to play with.
        /// </summary>
        public static bool HasNothing(CoinAccount account, bool holdsStocks) =>
            account.NetWorth < 1 && Money.Held(account.UserId) <= 0 && account.Properties.Count == 0 && !holdsStocks;

        /// <param name="holdsStocks">Whether a player has stocks, shorts or a bet open (the stock market is saved apart and bets are in memory, so the caller supplies it).</param>
        public async Task AddInterest(Func<ulong, bool> holdsStocks)
        {
            var hourDateString = DateTimeOffset.UtcNow.ToString("yyyyMMddHH");
            var dateString = DateTimeOffset.UtcNow.ToString("yyyyMMdd");
            if (_coinAccounts.TimesInterestPaidForList.Contains(hourDateString)) return; //if already paid for the hour, exit

            //debt grows every hour until it is paid off from asset sales or repaid, except for someone with nothing left (they would never get out)
            //(decided first, from a copy: the stock lock can take a while and an account may be added meanwhile, which must not throw half way and grow some debts twice on the retry)
            var growing = _coinAccounts.Accounts.Where(a => a.Debt > 0).ToList().Where(a => !HasNothing(a, holdsStocks(a.UserId))).ToList();
            foreach (var debtor in growing)
                debtor.Debt = CoinAccount.GrowDebtOneHour(debtor.Debt);

            //INTENTIONAL: the $1,000 handout is paid to everyone every hour, not once a day
            foreach (var a in _coinAccounts.Accounts)
            {
                double income = _appSettings.PrestigeDisabled ? HourlyIncome : HourlyIncome * (a.PrestigeLevel + 1);
                Money.Credit(_coinAccounts, a, income);
                a.Stats.DailyIncomeEarned += income;
            }
            _coinAccounts.DateDailyIncrementPaidFor = dateString;

            var accountsToAction = _coinAccounts.Accounts.Where(a => a.MostRecentDateBonusMet == dateString);
            foreach (var account in accountsToAction)
            {
                double interest = CalculateAddedInterest(account);
                Money.Credit(_coinAccounts, account, interest); //interest per hour for those who bet big today
                account.Stats.InterestEarned += interest;
            }
            _coinAccounts.TimesInterestPaidForList.Add(hourDateString);
            string content = Serialize();
            await _fileService.UpdateContent(_fileName, content);
        }

        public double CalculateAddedInterest(CoinAccount account, int fixedAmount = 1000)
        {
            //no prestige means no threshold to scale against: flat interest on net worth
            if (_appSettings.PrestigeDisabled)
                return account.NetWorth * Constants.InterestPercentage / 100;

            double p = account.GetAmountRequiredForNextLevel();
            double x = account.NetWorth;
            double c = Constants.InterestPercentage;
            double y = c - c * x / p;
            double multiplier = y / 100; //0.1 at 0 nw and 0 at p nw
            if (multiplier < 0) multiplier = 0;
            return (fixedAmount * (account.PrestigeLevel + 1)) + (multiplier * account.NetWorth);
        }
    }
}
