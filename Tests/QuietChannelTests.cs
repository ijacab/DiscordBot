using Common.Services;
using Discord;
using DiscordBot;
using DiscordBot.Models;
using DiscordBot.Services;
using Moq;
using System;
using System.Linq;
using Xunit;

namespace Tests
{
    /// <summary>
    /// A server named in AppSettings.OnlyAnnounceChannels only lets the bot post on its own (news, raffle, drops, the Vault, challenges) in
    /// that one channel. Servers not listed have no restriction.
    /// </summary>
    public class QuietChannelTests
    {
        private const ulong RestrictedServer = 187_621_924_342_333_441;
        private const ulong OnlyChannel = 871_960_465_775_935_568;
        private const ulong OtherChannelSameServer = 111_111;
        private const ulong OtherServer = 222_222;
        private const ulong OtherServerChannel = 333_333;

        private static CoinService Service(out CoinAccounts.CoinAccount player)
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings
            {
                PrestigeDisabled = true,
                OnlyAnnounceChannels = { [RestrictedServer] = OnlyChannel }
            });
            var data = coins.GetAll();
            data.Accounts.Clear();
            data.RecentActiveChannelIds.Clear();
            data.ChannelLastActiveUtcTicks.Clear();
            data.LastActiveChannelId = 0;
            player = new CoinAccounts.CoinAccount { UserId = 950_001, Name = "chatter" };
            data.Accounts.Add(player);
            return coins;
        }

        private static IChannel Channel(ulong server, ulong id)
        {
            var channel = new Mock<ITextChannel>();
            channel.SetupGet(c => c.Id).Returns(id);
            channel.SetupGet(c => c.GuildId).Returns(server);
            return channel.Object;
        }

        [Fact]
        public void OnlyTheNamedChannel_CanBePostedInOnItsOwn_InARestrictedServer()
        {
            var coins = Service(out _);

            Assert.False(coins.IsQuietChannel(Channel(RestrictedServer, OnlyChannel)));
            Assert.True(coins.IsQuietChannel(Channel(RestrictedServer, OtherChannelSameServer)));
            Assert.False(coins.IsQuietChannel(Channel(OtherServer, OtherServerChannel)));
            Assert.False(coins.IsQuietChannel(null));
            Assert.False(coins.IsQuietChannel(new Mock<IDMChannel>().Object));
        }

        [Fact]
        public void MoneyUsedInAChannelTheBotCantPostIn_StillCountsAsActivity_ButIsNeverSomewhereToPost()
        {
            var coins = Service(out var player);

            coins.MarkActive(player.UserId, OtherChannelSameServer, canPost: false);

            Assert.True(player.LastActiveUtcTicks > 0);
            Assert.Equal(0UL, player.LastChannelId);
            Assert.DoesNotContain(OtherChannelSameServer, coins.RecentChannels());
            Assert.DoesNotContain(OtherChannelSameServer, coins.ActiveChannels(TimeSpan.FromDays(1), DateTime.UtcNow));

            coins.MarkActive(player.UserId, OtherServerChannel);
            Assert.Equal(OtherServerChannel, player.LastChannelId);
            Assert.Contains(OtherServerChannel, coins.ActiveChannels(TimeSpan.FromDays(1), DateTime.UtcNow));
        }

        [Fact]
        public void TheNamedChannel_IsAlwaysAPlaceToPost_EvenWhenNobodyUsedMoneyThere()
        {
            var coins = Service(out var player);
            coins.MarkActive(player.UserId, OtherServerChannel);

            Assert.Contains(OnlyChannel, coins.RecentChannels());
            Assert.Contains(OnlyChannel, coins.ActiveChannels(TimeSpan.FromDays(1), DateTime.UtcNow));
            Assert.Equal(OtherServerChannel, coins.RecentChannels().First()); //real activity still comes first
        }
    }
}
