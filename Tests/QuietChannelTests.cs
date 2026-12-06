using Common.Services;
using DiscordBot;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Linq;
using Xunit;

namespace Tests
{
    /// <summary>Channels in AppSettings.QuietChannelIds never get the bot's own posts (news, raffle, drops, the Vault, challenges).</summary>
    public class QuietChannelTests
    {
        private const ulong Quiet = 871_960_465_775_935_568;
        private const ulong Loud = 100_200_300;

        private static CoinService Service(out CoinAccounts.CoinAccount player)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true, QuietChannelIds = { Quiet } });
            var data = coins.GetAll();
            data.Accounts.Clear();
            data.RecentActiveChannelIds.Clear();
            data.ChannelLastActiveUtcTicks.Clear();
            data.LastActiveChannelId = 0;
            player = new CoinAccounts.CoinAccount { UserId = 950_001, Name = "chatter" };
            data.Accounts.Add(player);
            return coins;
        }

        [Fact]
        public void MoneyUsedInAQuietChannel_StillCountsAsActivity_ButIsNeverSomewhereToPost()
        {
            var coins = Service(out var player);

            coins.MarkActive(player.UserId, Quiet);

            Assert.True(player.LastActiveUtcTicks > 0);
            Assert.Empty(coins.RecentChannels());
            Assert.Empty(coins.ActiveChannels(TimeSpan.FromDays(1), DateTime.UtcNow));
            Assert.Equal(0UL, player.LastChannelId);

            coins.MarkActive(player.UserId, Loud);
            coins.MarkActive(player.UserId, Quiet);
            Assert.Equal(new[] { Loud }, coins.RecentChannels());
            Assert.Equal(new[] { Loud }, coins.ActiveChannels(TimeSpan.FromDays(1), DateTime.UtcNow));
            Assert.Equal(Loud, player.LastChannelId);
        }

        [Fact]
        public void ASaveThatAlreadyHoldsTheChannel_IsFilteredWhenRead()
        {
            var coins = Service(out var player);
            var data = coins.GetAll();
            data.RecentActiveChannelIds.AddRange(new[] { Quiet, Loud });
            data.ChannelLastActiveUtcTicks[Quiet] = DateTime.UtcNow.Ticks;
            data.ChannelLastActiveUtcTicks[Loud] = DateTime.UtcNow.AddMinutes(-5).Ticks;
            data.LastActiveChannelId = Quiet;

            Assert.Equal(new[] { Loud }, coins.RecentChannels());
            Assert.Equal(new[] { Loud }, coins.ActiveChannels(TimeSpan.FromDays(1), DateTime.UtcNow));
            Assert.True(coins.IsQuiet(Quiet));
            Assert.False(coins.IsQuiet(Loud));
        }
    }
}
