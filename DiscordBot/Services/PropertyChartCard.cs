﻿using DiscordBot.Models;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DiscordBot.Services
{
    /// <summary>
    /// The `.stocksp` graphs: property prices over time. Every price follows the one shared index (<see cref="CoinAccounts.PropertyIndex"/>;
    /// houses move with it, businesses as the index to a power), which is sampled once an hour, so a kind's chart is just its price at each
    /// sample. Pure, so it can be tested without Discord.
    /// </summary>
    public static class PropertyChartCard
    {
        /// <summary>Time between points: one per hourly sample.</summary>
        public static readonly TimeSpan Step = TimeSpan.FromHours(1);

        /// <summary>
        /// The index at each hourly point, oldest first, ending with the index right now (so the chart is never behind). Limited to the
        /// last <paramref name="window"/> when given (the newest points), or all of it.
        /// </summary>
        public static List<double> IndexSeries(IReadOnlyList<double> history, double currentIndex, TimeSpan? window)
        {
            var points = history.ToList();
            points.Add(currentIndex);
            if (window.HasValue)
            {
                int wanted = (int)Math.Max(2, window.Value.Ticks / Step.Ticks + 1);
                if (wanted < points.Count) points = points.Skip(points.Count - wanted).ToList();
            }
            return points;
        }

        /// <summary>A kind's price at each index point.</summary>
        public static List<double> Prices(PropertyKind kind, IReadOnlyList<double> indexSeries) =>
            indexSeries.Select(i => PropertyCatalog.Price(kind, i)).ToList();

        /// <summary>% change from the first point to the last.</summary>
        public static double ChangeOf(IReadOnlyList<double> points) =>
            points.Count < 2 || points[0] <= 0 ? 0 : (points[points.Count - 1] - points[0]) / points[0] * 100;

        /// <summary>One line per kind for sale: its price now, and how far it moved over the points drawn.</summary>
        public static string Lines(IReadOnlyList<double> indexSeries)
        {
            string span = StockChart.FormatSpan(indexSeries.Count, Step);
            return string.Join("\n", PropertyCatalog.Buyable.Select(type =>
            {
                var prices = Prices(type.Kind, indexSeries);
                double change = ChangeOf(prices);
                return $"{type.Emoji} **{type.Name}** ${Common.Helpers.FormatHelper.GetCommaNumber(Math.Round(prices[prices.Count - 1]))} · {(change > 0 ? "📈" : change < 0 ? "📉" : "➖")} {change:+0.0;-0.0;0.0}% over {span}";
            }));
        }

        /// <summary>Houses and businesses side by side as % change, the way the stock grid shows stocks, so the two read together.</summary>
        public static byte[] OverviewPng(IReadOnlyList<double> indexSeries)
        {
            var house = Prices(PropertyKind.House, indexSeries);
            var business = Prices(PropertyCatalog.Buyable.First(t => t.IsBusiness).Kind, indexSeries);
            var charts = new List<MemoryStream>();
            try
            {
                foreach (var prices in new[] { house, business })
                {
                    double first = prices[0];
                    var series = new List<IReadOnlyList<double>> { prices.Select(p => first <= 0 ? 0 : (p - first) / first * 100).ToList() };
                    charts.Add(StockChart.RenderMultiPng(series, Step, StockChart.FormatPercentLabel, StockChart.ColourForChange(ChangeOf(prices))));
                }
                using var grid = StockChart.RenderGridPng(charts, new[] { "HOUSES", "BUSINESSES" }, 2);
                return grid.ToArray();
            }
            finally
            {
                foreach (var chart in charts) chart.Dispose();
            }
        }

        /// <summary>One kind's price in dollars.</summary>
        public static byte[] KindPng(PropertyKind kind, IReadOnlyList<double> indexSeries)
        {
            var prices = Prices(kind, indexSeries);
            using var chart = StockChart.RenderPng(prices, Step, StockChart.ColourForChange(ChangeOf(prices)));
            return chart.ToArray();
        }
    }
}
