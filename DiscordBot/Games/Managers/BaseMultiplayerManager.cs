using Common.Helpers;
using Discord;
using Discord.WebSocket;
using DiscordBot.Exceptions;
using DiscordBot.Games.Models;
using DiscordBot.Managers;
using DiscordBot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static DiscordBot.Models.CoinAccounts;

namespace DiscordBot.Games.Managers
{
    //should be singleton
    public abstract class BaseMultiplayerManager<TGame, TPlayer>
        where TPlayer : BasePlayer, new()
        where TGame : BaseMultiplayerGame<TPlayer>, new()
    {
        public abstract string GameName { get; }
        public abstract string BaseCommand { get; }
        public abstract string[] PlayCommands { get; }

        public List<TGame> Games = new List<TGame>();
        protected int SecondsToForceStartAfter = 30;
        protected int SecondsToForceEndAfter = 90;

        /// <summary>
        /// One change to the games at a time. Typed commands run on the gateway task and button clicks run off it, so without
        /// this a click and a command could change the same game at once.
        /// </summary>
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        protected readonly BetManager _betManager;
        protected readonly DiscordSocketClient _client;
        protected readonly CoinService _coinService;

        public BaseMultiplayerManager(DiscordSocketClient client, BetManager betManager, CoinService coinService)
        {
            _betManager = betManager;
            _client = client;
            _coinService = coinService;
        }

        protected abstract string GetStartMessage(TPlayer player);
        protected abstract string GetEndMessage(TPlayer player, string networthMessage);
        protected virtual string GetDealerEndMessage(TPlayer dealer)
        {
            return "";
        }
        protected virtual Task AnimateGame(TGame game, IEnumerable<TPlayer> players)
        {
            return Task.CompletedTask;
        }

        protected virtual void PostStartActions(TGame game, IEnumerable<TPlayer> players)
        {
        }

        /// <summary>
        /// True when a game's animation is long (seconds). Typed commands run on the gateway task, so awaiting it there stops every
        /// other command and the heartbeats, and it would hold the game lock too. The animation, and whatever follows it, then run
        /// in the background and the command returns straight away.
        /// </summary>
        protected virtual bool AnimateInBackground => false;

        /// <summary>Runs after the game is animated and before the first turn. Can be overridden to post extra messages.</summary>
        protected virtual Task PostStartAsync(TGame game, IEnumerable<TPlayer> players)
        {
            return Task.CompletedTask;
        }

        protected virtual void PreEndActions(TGame game)
        {
        }

        protected virtual void DealerEndGameActions(TGame game)
        {
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, double> _lastBets = new System.Collections.Concurrent.ConcurrentDictionary<ulong, double>();

        private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, double> _lastBetShares = new System.Collections.Concurrent.ConcurrentDictionary<ulong, double>();

        /// <summary>The share of their cash (0 to 1) this player bet in their last finished game (kept in memory), for Play again.</summary>
        public bool TryGetLastBetShare(ulong userId, out double share) => _lastBetShares.TryGetValue(userId, out share) && share > 0;

        /// <summary>The bet this player had in their last finished game (kept in memory), for Play again.</summary>
        public bool TryGetLastBet(ulong userId, out double bet) => _lastBets.TryGetValue(userId, out bet);

        /// <summary>Component id prefix for this game's buttons: the base command, like "bj".</summary>
        public string ButtonPrefix => BaseCommand;

        /// <summary>Joins with all your cash (the same as typing `max`), without asking for an amount.</summary>
        public const string JoinMaxLabel = "Join max";

        /// <summary>Join…, Join max and Start, under a lobby message, and Play again… under the results.</summary>
        public MessageComponent LobbyButtons(string joinLabel = "Join…") => new ComponentBuilder()
            .WithButton(joinLabel, DiscordBot.Models.ComponentId.Build(ButtonPrefix, "join"), ButtonStyle.Success)
            .WithButton(JoinMaxLabel, DiscordBot.Models.ComponentId.Build(ButtonPrefix, "joinmax"), ButtonStyle.Danger)
            .WithButton("Start", DiscordBot.Models.ComponentId.Build(ButtonPrefix, "start"), ButtonStyle.Primary)
            .Build();

        /// <summary>Buttons for a turn, like Hit and Stay. None by default.</summary>
        public virtual MessageComponent PlayButtons => null;

        /// <summary>Buttons under the results. None by default.</summary>
        protected virtual MessageComponent ResultButtons => null;

        /// <summary>Whether money lost in this game goes into the jackpot.</summary>
        protected virtual bool LossesFeedJackpot => true;

        /// <summary>How one player came out of a game, for the results.</summary>
        public sealed class PlayerResult
        {
            public TPlayer Player { get; init; }
            /// <summary>Cash after the bet was settled.</summary>
            public double NetWorth { get; init; }
            /// <summary>The first-gamble-of-the-day roll, or null.</summary>
            public string DailyRoll { get; init; }
            /// <summary>A jackpot win, or null.</summary>
            public string JackpotWin { get; init; }
        }

        /// <summary>Someone created or joined the lobby. By default a new message each time.</summary>
        protected virtual Task AnnounceLobby(TGame game, TPlayer player, GameContext context, bool created)
        {
            string how = $"If anyone else wants to join they need to press Join… or type `.{BaseCommand} betAmount` to join where 'betAmount' is the amount you want to bet. For example `.{BaseCommand} 1000`.\nPress Start or type `.{BaseCommand} start` to start the game.";
            return context.SendEmbed($"{GameName} game {(created ? "created" : "joined")}", how, LobbyButtons());
        }

        /// <summary>
        /// Leaves out channels the bot may not post in on its own (<see cref="AppSettings.OnlyAnnounceChannels"/>) from the channels a game posts new messages in on its own, as long
        /// as some other channel is left: a lobby is global, so someone playing in a quiet channel shouldn't get the bot's posts there because
        /// of a game started elsewhere. When every player is in quiet channels they're all kept, since they are playing there.
        /// </summary>
        protected List<T> NotQuiet<T>(IEnumerable<T> items, Func<T, ulong> channelOf)
        {
            var all = items.ToList();
            var loud = all.Where(i => !_coinService.IsQuietChannel(_client.GetChannel(channelOf(i)))).ToList();
            return loud.Count > 0 ? loud : all;
        }

        /// <summary>The game started and is waiting on the players. By default the start message and how to play, in each channel.</summary>
        protected virtual async Task AnnounceStart(TGame game, IEnumerable<TPlayer> players, TPlayer starter)
        {
            var channels = NotQuiet(players.Select(p => new Tuple<ulong, ulong>(p.ServerId, p.ChannelId)).Distinct(), c => c.Item2);
            string startMsg = GetStartMessage(starter);
            if (!string.IsNullOrWhiteSpace(startMsg))
                await channels.SendMessageToEachChannel($"{GameName} game started", startMsg, _client);

            string playCommands = $"{PlayCommands.CombineListToString(" or ", wordPrefix: $".{BaseCommand} ", wordSurrounder: "`")}";
            string howToPlay = PlayButtons == null ? $"Type {playCommands} to play." : $"Press the buttons or type {playCommands} to play.";
            await channels.SendMessageToEachChannel(GameName, howToPlay, _client, PlayButtons);
        }

        /// <summary>The game is over and paid out. By default one results message in each channel.</summary>
        protected virtual async Task AnnounceResults(TGame game, IReadOnlyList<PlayerResult> results)
        {
            string output = "";
            if (game.GameNeedsDealer)
                output += GetDealerEndMessage(game.Players.First(p => p.IsDealer));
            foreach (var result in results)
            {
                var player = result.Player;
                string bonusLine = player.BaseWinnings > 0 ? $"(+ ${FormatHelper.GetCommaNumber(player.BonusWinnings)} bonus)" : string.Empty;
                string networthLine = $"${FormatHelper.GetCommaNumber(player.BetAmount)} -> ${FormatHelper.GetCommaNumber(player.BaseWinnings)}" +
                    $"\t{bonusLine}" +
                    $"\n\t`Networth is now {FormatHelper.GetCommaNumber(result.NetWorth)}`";
                if (result.DailyRoll != null)
                    networthLine += $"\n\t{result.DailyRoll}";
                if (result.JackpotWin != null)
                    networthLine += $"\n\t{result.JackpotWin}";
                output += GetEndMessage(player, networthLine);
            }

            var channels = NotQuiet(results.Select(r => new Tuple<ulong, ulong>(r.Player.ServerId, r.Player.ChannelId)).Distinct(), c => c.Item2);
            await channels.SendMessageToEachChannel($"{GameName} game results:", output, _client, ResultButtons);
        }

        /// <summary>Runs one change to the games while holding the lock.</summary>
        protected async Task Locked(Func<Task> change)
        {
            await _gate.WaitAsync();
            try
            {
                await change();
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <returns>True if new game created, false if joining existing game.</returns>
        public Task CreateOrJoin(ulong playerId, double inputMoney, GameContext context) =>
            Locked(() => CreateOrJoinLocked(playerId, inputMoney, context));

        private async Task CreateOrJoinLocked(ulong playerId, double inputMoney, GameContext context)
        {
            //try to get the player
            if (TryGetPlayer(playerId, out _))
            {
                var joinedGame = GetExisitingGame(playerId); //get the game that the player is in
                if (joinedGame.Started)
                {
                    string playCommands = $"{PlayCommands.CombineListToString(" or ", wordPrefix: $".{BaseCommand} ", wordSurrounder: "`")}";
                    throw new BadInputException($"You are already in a game. Can only play 1 game at once. \nType {playCommands}.");
                }
                else
                    throw new BadInputException($"You are already in a game but it hasn't started yet. \nType `.{BaseCommand} start` to start or wait for the game to start automatically.");
            }


            if (context.GuildId == 0)
                throw new BadInputException($"{GameName} is played in a server channel.");
            CoinAccount coinAcc = await _coinService.Get(playerId, context.Username);
            double cashBeforeBet = coinAcc.NetWorth;
            await _betManager.InitiateBet(coinAcc, inputMoney, 10);

            var player = new TPlayer()
            {
                UserId = playerId,
                ChannelId = context.Channel.Id,
                ServerId = context.GuildId,
                BetAmount = inputMoney,
                BetShare = cashBeforeBet > 0 ? Math.Min(1, inputMoney / cashBeforeBet) : 0,
                Username = context.Username,
                CoinAccount = coinAcc
            };

            //INTENTIONAL, don't "fix": there is one open lobby for everyone, across channels and servers (results go to each player's channel)
            var openGame = Games.FirstOrDefault(g => g.Started == false);
            if (openGame == null) //if no open games found, create new game
            {
                var newGame = new TGame();
                newGame.Join(player);

                Games.Add(newGame);
                await AnnounceLobby(newGame, player, context, created: true);
            }
            else
            {
                openGame.Join(player);
                await AnnounceLobby(openGame, player, context, created: false);
            }

        }

        public Task Start(ulong playerId, GameContext context) => Locked(() => StartLocked(playerId, context));

        private async Task StartLocked(ulong playerId, GameContext context)
        {
            if (!TryGetPlayer(playerId, out var player))
            {
                throw new NotInGameException();
            }

            if (!IsGameStarted(playerId))
            {
                Guid gameId = Start(playerId);

                //timer on ending the game: anyone who hasn't finished by then stands
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(SecondsToForceEndAfter));
                    try
                    {
                        await Locked(async () =>
                        {
                            if (TryGetExisitingGame(gameId, out var game))
                            {
                                game.Players.ForEach(p => p.IsFinishedPlaying = true);
                                await EndGame(game);
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"{GameName} force-end failed: {ex}");
                    }
                });

                var game = GetExisitingGame(playerId);
                var players = game.Players.Where(p => !p.IsDealer);

                //normally nothing, but can be overridden in child classes
                PostStartActions(game, players);
                if (AnimateInBackground)
                {
                    var playerList = players.ToList();
                    _ = Task.Run(() => AnimateAndContinueAsync(game, playerList, player));
                    return;
                }

                await AnimateGame(game, players);
                await PostStartAsync(game, players);

                if (await EndGameIfAllPlayersFinished(playerId))
                    return;

                await AnnounceStart(game, players, player);
            }
            else
            {
                string playCommands = $"{PlayCommands.CombineListToString(" or ", wordPrefix: $".{BaseCommand} ", wordSurrounder: "`")}";
                await context.SendEmbed("Error", $"The game you are in is already started. Type {playCommands} to play.", PlayButtons);
            }
        }

        /// <summary>
        /// The slow part of starting a game, off the command: animates it without the lock (so other commands and clicks aren't held up),
        /// then takes the lock for the rest. A failed animation must not strand the players' bets, so the game carries on to its end.
        /// </summary>
        private async Task AnimateAndContinueAsync(TGame game, List<TPlayer> players, TPlayer starter)
        {
            try
            {
                await AnimateGame(game, players);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{GameName} animation failed: {ex}");
            }

            try
            {
                await Locked(async () =>
                {
                    //the force-end timer may have ended it meanwhile
                    if (!TryGetExisitingGame(game.GameGuid, out _))
                        return;

                    await PostStartAsync(game, players);
                    if (await EndGameIfAllPlayersFinished(starter.UserId))
                        return;

                    await AnnounceStart(game, players, starter);
                });
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{GameName} could not finish after starting: {ex}");
            }
        }

        /// <summary>
        /// Starts game and returns the game Guid.
        /// </summary>
        private Guid Start(ulong playerId)
        {
            var game = GetExisitingGame(playerId);
            return game.Start();
        }



        public bool IsGameStarted(ulong playerId)
        {
            var game = GetExisitingGame(playerId);
            return game.Started;
        }

        public bool AreAllPlayersInSameGameFinished(TGame game)
        {
            if (game.Players.Where(p => !p.IsDealer).Any(p => !p.IsFinishedPlaying))
                return false;
            else
                return true;
        }

        public bool TryGetPlayer(ulong playerId, out TPlayer player)
        {
            player = default(TPlayer);
            try
            {
                var game = GetExisitingGame(playerId);
                player = game.GetPlayer(playerId);
            }
            catch (Exception)
            {
                return false;
            }

            if (player != null)
                return true;
            else
                return false;
        }

        public TGame GetExisitingGame(ulong playerId)
        {
            var game = Games.FirstOrDefault(g => g.Players.Select(p => p.UserId).Contains(playerId));
            if (game == null) throw new BadInputException("You are not in a game yet. Type '.commandName \\*betAmount\\*' to create/join an open game.");
            return game;
        }

        public TGame GetExisitingGame(Guid gameGuid)
        {
            var game = Games.FirstOrDefault(g => g.GameGuid == gameGuid);
            if (game == null) throw new BadInputException("Game does not exist.");
            return game;
        }

        public bool TryGetExisitingGame(Guid gameGuid, out TGame game)
        {
            game = null;
            try
            {
                game = GetExisitingGame(gameGuid);
            }
            catch (Exception)
            {
                return false;
            }

            if (game != null)
                return true;
            else
                return false;
        }



        /// <returns>True if game ended, false if not.</returns>
        protected async Task<bool> EndGameIfAllPlayersFinished(ulong playerId)
        {
            var game = GetExisitingGame(playerId);

            if (!AreAllPlayersInSameGameFinished(game))
                return false;

            await EndGame(game);
            return true;
        }

        private async Task EndGame(TGame game)
        {
            if (AreAllPlayersInSameGameFinished(game) == false)
                throw new Exception($"{nameof(BaseMultiplayerManager<TGame, TPlayer>.CalculateWinnings)}: Something went wrong. All players should have finished the game before this method is called, but they have not.");

            PreEndActions(game);

            try
            {
                if (game.GameNeedsDealer)
                    DealerEndGameActions(game);

                CalculateWinnings(game);
                Games.Remove(game);

                var players = game.Players.Where(p => !p.IsDealer).ToList();
                foreach (var p in players)
                {
                    _lastBets[p.UserId] = p.BetAmount;
                    _lastBetShares[p.UserId] = p.BetShare;
                }
                await _betManager.ResolveBet(players, LossesFeedJackpot, game: GameName);
                var results = new List<PlayerResult>();
                foreach (var player in players)
                {
                    CoinAccount coinAccount = await _coinService.Get(player.UserId, player.Username);
                    results.Add(new PlayerResult
                    {
                        Player = player,
                        NetWorth = coinAccount.NetWorth,
                        DailyRoll = _betManager.TakeDailyRoll(player.UserId)?.ToString(),
                        JackpotWin = _betManager.TakeJackpotWin(player.UserId),
                    });
                }
                await AnnounceResults(game, results);
            }
            catch (Exception)
            {
                Games.Remove(game);
                throw;
            }
        }

        /// <summary>
        /// Calculates the winnings for each player in the game and sets their BaseWinnings property
        /// </summary>
        private void CalculateWinnings(TGame game)
        {
            foreach (var player in game.Players.Where(p => !p.IsDealer))
            {
                player.BaseWinnings = game.GetWinnings(player);
            }
        }
    }
}
