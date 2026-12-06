using System;
using System.Collections.Generic;
using System.Linq;
using Faradid.Core.Helpers;
using Faradid.Core.Models;

namespace Faradid.Engine;

public sealed class TrafficTrendBucket
{
    public string Label { get; init; } = string.Empty;
    public string SubLabel { get; init; } = string.Empty;
    public long Impressions { get; init; }
    public long Clicks { get; init; }
    public int BarHeightPx { get; init; }
    public bool IsHighlight { get; init; }
    public bool IsDip { get; init; }
}

public sealed class DeviceSummaryView
{
    public double MobilePercent { get; init; }
    public long MobileImpressions { get; init; }
    public long MobileClicks { get; init; }
    public double DesktopPercent { get; init; }
    public long DesktopImpressions { get; init; }
    public long DesktopClicks { get; init; }
    public double TabletPercent { get; init; }
    public long TabletImpressions { get; init; }
    public long TabletClicks { get; init; }
    public bool HasData { get; init; }
}

public static class ReportPresentationHelper
{
    public static List<TrafficTrendBucket> BuildTrafficTrendBuckets(GscPeriodSummary? gsc)
    {
        if (gsc == null || gsc.DailyMetrics.Count == 0)
        {
            return new List<TrafficTrendBucket>();
        }

        var daily = gsc.DailyMetrics
            .Where(d => d.Date != DateTime.MinValue)
            .GroupBy(d => d.Date.Date)
            .Select(g => new
            {
                Date = g.Key,
                Clicks = g.Sum(x => x.Clicks),
                Impressions = g.Sum(x => x.Impressions)
            })
            .OrderBy(x => x.Date)
            .ToList();

        if (daily.Count == 0)
        {
            return new List<TrafficTrendBucket>();
        }

        var spanDays = (daily[^1].Date - daily[0].Date).TotalDays;
        var distinctMonths = daily
            .Select(d =>
            {
                var (y, m, _) = PersianDateHelper.GetPersianYmd(d.Date);
                return (y, m);
            })
            .Distinct()
            .Count();

        var rawBuckets = new List<(string Label, long Impressions, long Clicks, int DayCount)>();

        if (spanDays > 45 && distinctMonths >= 2)
        {
            var grouped = daily.GroupBy(d =>
            {
                var (y, m, _) = PersianDateHelper.GetPersianYmd(d.Date);
                return (y, m);
            });

            foreach (var g in grouped)
            {
                var name = PersianDateHelper.GetMonthName(g.Key.m);
                rawBuckets.Add((name, g.Sum(x => x.Impressions), g.Sum(x => x.Clicks), g.Count()));
            }
        }
        else if (daily.Count <= 10)
        {
            foreach (var d in daily)
            {
                rawBuckets.Add((PersianDateHelper.ToPersianShortDate(d.Date), d.Impressions, d.Clicks, 1));
            }
        }
        else
        {
            int bucketSize = Math.Max(1, (int)Math.Ceiling(daily.Count / 4.0));
            for (int i = 0; i < daily.Count; i += bucketSize)
            {
                var slice = daily.Skip(i).Take(bucketSize).ToList();
                var startLabel = PersianDateHelper.ToPersianShortDate(slice[0].Date);
                var endLabel = PersianDateHelper.ToPersianShortDate(slice[^1].Date);
                var label = slice.Count == 1 ? startLabel : $"{startLabel} تا {endLabel}";
                rawBuckets.Add((label, slice.Sum(x => x.Impressions), slice.Sum(x => x.Clicks), slice.Count));
            }
        }

        long maxImp = Math.Max(1, rawBuckets.Max(b => b.Impressions));
        double avgImp = rawBuckets.Average(b => b.Impressions);

        var result = new List<TrafficTrendBucket>(rawBuckets.Count);
        for (int i = 0; i < rawBuckets.Count; i++)
        {
            var b = rawBuckets[i];
            int height = (int)Math.Clamp(Math.Round((double)b.Impressions / maxImp * 115.0), 16, 120);
            double dailyAvg = b.DayCount > 0 ? (double)b.Impressions / b.DayCount : b.Impressions;
            bool isLastPeak = i == rawBuckets.Count - 1 && b.Impressions >= avgImp;
            bool isDip = rawBuckets.Count >= 3 && b.Impressions < avgImp * 0.65;

            result.Add(new TrafficTrendBucket
            {
                Label = b.Label,
                SubLabel = PersianDateHelper.ToPersianDigits($"روزانه {dailyAvg:0.0}"),
                Impressions = b.Impressions,
                Clicks = b.Clicks,
                BarHeightPx = height,
                IsHighlight = isLastPeak,
                IsDip = isDip
            });
        }

        return result;
    }

    public static DeviceSummaryView BuildDeviceSummary(GscPeriodSummary? gsc)
    {
        if (gsc == null || gsc.DeviceBreakdown.Count == 0)
        {
            return new DeviceSummaryView { HasData = false };
        }

        var mob = gsc.DeviceBreakdown.FirstOrDefault(d => d.Key.Equals("MOBILE", StringComparison.OrdinalIgnoreCase));
        var desk = gsc.DeviceBreakdown.FirstOrDefault(d => d.Key.Equals("DESKTOP", StringComparison.OrdinalIgnoreCase));
        var tab = gsc.DeviceBreakdown.FirstOrDefault(d => d.Key.Equals("TABLET", StringComparison.OrdinalIgnoreCase));

        long totalImp = gsc.DeviceBreakdown.Sum(d => d.Impressions);
        long totalClicks = gsc.DeviceBreakdown.Sum(d => d.Clicks);
        if (totalImp == 0 && totalClicks == 0)
        {
            return new DeviceSummaryView { HasData = false };
        }

        double Share(GscDimensionAggregate? d)
        {
            if (d == null) return 0;
            if (d.SharePercentage > 0) return Math.Round(d.SharePercentage, 1);
            if (totalImp > 0) return Math.Round((double)d.Impressions / totalImp * 100.0, 1);
            return 0;
        }

        return new DeviceSummaryView
        {
            HasData = true,
            MobilePercent = Share(mob),
            MobileImpressions = mob?.Impressions ?? 0,
            MobileClicks = mob?.Clicks ?? 0,
            DesktopPercent = Share(desk),
            DesktopImpressions = desk?.Impressions ?? 0,
            DesktopClicks = desk?.Clicks ?? 0,
            TabletPercent = Share(tab),
            TabletImpressions = tab?.Impressions ?? 0,
            TabletClicks = tab?.Clicks ?? 0
        };
    }

    public static string FormatPeriodRange(GscPeriodSummary? gsc)
    {
        if (gsc == null || gsc.StartDate == DateTime.MinValue || gsc.EndDate == DateTime.MinValue)
        {
            return "در انتظار همگام‌سازی";
        }
        return $"{PersianDateHelper.ToPersianDateString(gsc.StartDate)} الی {PersianDateHelper.ToPersianDateString(gsc.EndDate)}";
    }
}
