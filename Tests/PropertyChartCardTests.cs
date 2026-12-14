using Common.Services;
using DiscordBot;
using DiscordBot.Models;
using DiscordBot.Services;
using System;
using System.Linq;
using Xunit;

namespace Tests
{
    /// <summary>The `.stocksp` property price graphs: the hourly index history and what is drawn from it.</summary>
    public class PropertyChartCardTests
    {
        [Fact]
        public void IndexSeries_EndsWithTheIndexNow_AndAWindowKeepsTheNewestHours()
        {
            var history = Enumerable.Range(1, 100).Select(i => (double)i).ToList();

            var all = PropertyChartCard.IndexSeries(history, 200, null);
            Assert.Equal(101, all.Count);
            Assert.Equal(200, all[^1]);

            var day = PropertyChartCard.IndexSeries(history, 200, TimeSpan.FromHours(24));
            Assert.Equal(25, day.Count); //24 hours is 25 points
            Assert.Equal(200, day[^1]);
            Assert.Equal(77, day[0]);

            //a window longer than the history shows what there is
            Assert.Equal(101, PropertyChartCard.IndexSeries(history, 200, TimeSpan.FromDays(30)).Count);
        }

        [Fact]
        public void BusinessesMoveMoreThanHouses_AndEveryKindForSaleIsListed()
        {
            var series = new[] { 1.0, 1.2, 1.5 };
            double house = PropertyChartCard.ChangeOf(PropertyChartCard.Prices(PropertyKind.House, series));
            double business = PropertyChartCard.ChangeOf(PropertyChartCard.Prices(PropertyCatalog.Buyable.First(t => t.IsBusiness).Kind, series));
            Assert.Equal(50, house, 1);
            Assert.True(business > house);

            string lines = PropertyChartCard.Lines(series);
            foreach (var type in PropertyCatalog.Buyable) Assert.Contains(type.Name, lines);
            Assert.Equal(PropertyCatalog.Buyable.Count(), lines.Split('\n').Length);
        }

        [Fact]
        public void TheCharts_AreRealPngs()
        {
            var series = Enumerable.Range(0, 30).Select(i => 1 + 0.02 * i).ToList();
            byte[] png = { 0x89, 0x50, 0x4E, 0x47 };
            Assert.Equal(png, PropertyChartCard.OverviewPng(series).Take(4));
            foreach (var type in PropertyCatalog.Buyable)
                Assert.Equal(png, PropertyChartCard.KindPng(type.Kind, series).Take(4));
        }

        [Fact]
        public void TheIndexIsSampledOncePerHour_AndKeepsAMonth()
        {
            var coins = new CoinService(new LocalFileService(), new AppSettings { PrestigeDisabled = true });
            var data = coins.GetAll();
            data.PropertyIndexHistory.Clear();
            data.LastPropertyIndexSampleHour = null;
            var start = new DateTime(2026, 12, 14, 10, 5, 0, DateTimeKind.Utc);

            data.PropertyIndex = 1.5;
            Assert.True(coins.RecordPropertyIndexHistory(start));
            Assert.False(coins.RecordPropertyIndexHistory(start.AddMinutes(40))); //same hour
            data.PropertyIndex = 1.8;
            Assert.True(coins.RecordPropertyIndexHistory(start.AddHours(1)));
            Assert.Equal(new[] { 1.5, 1.8 }, data.PropertyIndexHistory);

            for (int h = 2; h < CoinAccounts.MaxPropertyIndexPoints + 50; h++) coins.RecordPropertyIndexHistory(start.AddHours(h));
            Assert.Equal(CoinAccounts.MaxPropertyIndexPoints, data.PropertyIndexHistory.Count);
        }
    }
}
