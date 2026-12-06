using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Faradid.Core.Enums;
using Faradid.Core.Helpers;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;
using Faradid.Engine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Faradid.Tests;

public sealed class ReportAccuracyTests
{
    [Fact]
    public void PersianDateHelper_ConvertsDec2026ToAzar1405_AndFormatsProjectAge()
    {
        var dec6Utc = new DateTime(2026, 12, 6, 9, 12, 0, DateTimeKind.Utc);

        Assert.Equal("۱۵ آذر ۱۴۰۵", PersianDateHelper.ToPersianDateString(dec6Utc));
        Assert.Equal("1405/09", PersianDateHelper.ToPersianYearMonthCode(dec6Utc));
        Assert.Equal("آذر ۱۴۰۵", PersianDateHelper.AddPersianMonths(dec6Utc, 0).MonthYear);
        Assert.Equal("دی ۱۴۰۵", PersianDateHelper.AddPersianMonths(dec6Utc, 1).MonthYear);
        Assert.Equal("بهمن ۱۴۰۵", PersianDateHelper.AddPersianMonths(dec6Utc, 2).MonthYear);

        var newProjectCreated = dec6Utc.AddDays(-10);
        Assert.Contains("کمتر از ۱ ماه", PersianDateHelper.GetProjectAgeSummary(newProjectCreated, dec6Utc));
    }

    [Fact]
    public async Task GoogleSearchConsoleApiClient_WhenUnconnected_ReturnsZeroMetricsInsteadOfFakeTraffic()
    {
        var http = new HttpClient(new FailingHttpHandler());
        var config = new EmptyConfiguration();
        var client = new GoogleSearchConsoleApiClient(
            http,
            config,
            NullLogger<GoogleSearchConsoleApiClient>.Instance,
            new GscDataParser());

        var end = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        var summary = await client.FetchSearchAnalyticsAsync("newsite-never-connected-test.ir", end.AddDays(-28), end);

        Assert.False(summary.IsLiveData);
        Assert.Equal(0, summary.TotalClicks);
        Assert.Equal(0, summary.TotalImpressions);
        Assert.Empty(summary.TopQueries);
        Assert.Empty(summary.TopPages);
        Assert.Equal("Unconnected_AwaitingGscOrCsv", summary.DataSource);
    }

    [Fact]
    public void ReportPresentationHelper_NeverInventsHistoricalMonths_ForNewOrUnconnectedSite()
    {
        var emptySummary = new GscPeriodSummary { IsLiveData = false };
        Assert.Empty(ReportPresentationHelper.BuildTrafficTrendBuckets(emptySummary));

        var twoWeekSummary = new GscPeriodSummary
        {
            IsLiveData = true,
            DailyMetrics = new List<GscMetricRecord>()
        };
        for (int i = 0; i < 14; i++)
        {
            twoWeekSummary.DailyMetrics.Add(new GscMetricRecord
            {
                Date = new DateTime(2026, 11, 23, 0, 0, 0, DateTimeKind.Utc).AddDays(i),
                Clicks = 2 + i,
                Impressions = 20 + i * 3
            });
        }

        var buckets = ReportPresentationHelper.BuildTrafficTrendBuckets(twoWeekSummary);
        Assert.NotEmpty(buckets);
        Assert.DoesNotContain(buckets, b => b.Label.Contains("اردیبهشت") || b.Label.Contains("فروردین") || b.Label.Contains("شهریور"));
    }

    [Fact]
    public void HtmlReportExporter_NewUnconnectedProject_HasZeroHardcodedAbanOrOrdibeheshtFakeData()
    {
        var genAt = new DateTime(2026, 12, 6, 9, 30, 0, DateTimeKind.Utc);
        var project = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "مکسون",
            Domain = "maxonco.ir",
            ClientName = "سالک گوهری",
            Industry = "آپشن خودرو",
            CreatedAtUtc = genAt
        };

        var report = new FaradidMasterReport
        {
            ReportId = Guid.NewGuid(),
            Project = project,
            GeneratedAtUtc = genAt,
            ActivePersona = PersonaView.Executive,
            CurrentPeriod = new GscPeriodSummary
            {
                StartDate = genAt.AddDays(-28).Date,
                EndDate = genAt.Date,
                IsLiveData = false,
                TotalClicks = 0,
                TotalImpressions = 0
            },
            CrawlResult = new SiteCrawlResult
            {
                ProjectId = project.Id,
                Domain = project.Domain,
                CrawledAtUtc = genAt,
                TotalPagesCrawled = 3,
                OverallHealthScore = 88,
                AverageResponseTimeMs = 24,
                Findings = new List<CrawlUrlFinding>
                {
                    new() { Url = "https://maxonco.ir", Title = "خانه - Maxonco", StatusCode = 200, ResponseTimeMs = 20 }
                }
            }
        };

        var html = HtmlReportExporter.GenerateHtmlContent(report);

        Assert.Contains("۱۵ آذر ۱۴۰۵", html);
        Assert.Contains("خانه - Maxonco", html);
        Assert.DoesNotContain("۲۷ آبان ۱۴۰۵", html);
        Assert.DoesNotContain("اردیبهشت", html);
        Assert.DoesNotContain("شهریور ۱۴۰۵", html);
        Assert.DoesNotContain("۸۰.۴٪", html);
        Assert.DoesNotContain("دامنه تخصصی (۲ ساله)", html);
    }

    [Fact]
    public async Task LocalRankTracker_DecodesHtmlEntities_AndDeduplicatesIdenticalCrawlTitles()
    {
        var project = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "مکسون",
            Domain = "maxonco.ir",
            Industry = "آپشن خودرو"
        };

        var fakeCrawler = new StubCrawler(new SiteCrawlResult
        {
            ProjectId = project.Id,
            Domain = project.Domain,
            TotalPagesCrawled = 2,
            Findings = new List<CrawlUrlFinding>
            {
                new() { Url = "https://maxonco.ir", StatusCode = 200, Title = "&#x62E;&#x627;&#x646;&#x647; - Maxonco" },
                new() { Url = "https://maxonco.ir/", StatusCode = 200, Title = "&#x62E;&#x627;&#x646;&#x647; - Maxonco" },
                new() { Url = "https://maxonco.ir/products", StatusCode = 200, Title = "محصولات - Maxonco" }
            }
        });

        var rankFile = Path.Combine(AppContext.BaseDirectory, "App_Data", "local_ranks", $"{project.Id}.json");
        try
        {
            var tracker = new LocalRankTrackerService(NullLogger<LocalRankTrackerService>.Instance, null, fakeCrawler);
            var summary = await tracker.RefreshLocalRanksAsync(project);

            Assert.Equal(2, summary.Keywords.Count);
            Assert.Contains(summary.Keywords, k => k.Keyword == "خانه - Maxonco");
            Assert.DoesNotContain(summary.Keywords, k => k.Keyword.Contains("&#x"));
        }
        finally
        {
            if (File.Exists(rankFile)) File.Delete(rankFile);
        }
    }

    [Fact]
    public void GscProxyHelper_ConfiguresSocks5AndHttpProxyWithCredentials()
    {
        var noProxyConfig = new EmptyConfiguration();
        using var directHandler = GscProxyHelper.CreateHttpMessageHandler(noProxyConfig);
        Assert.Null(directHandler.Proxy);

        var socksConfig = new DictionaryConfiguration(new Dictionary<string, string?>
        {
            ["GoogleSearchConsole:ProxyUrl"] = "socks5://127.0.0.1:1080",
            ["GoogleSearchConsole:ProxyUsername"] = "botuser",
            ["GoogleSearchConsole:ProxyPassword"] = "secret"
        });
        using var socksHandler = GscProxyHelper.CreateHttpMessageHandler(socksConfig);
        Assert.True(socksHandler.UseProxy);
        var webProxy = Assert.IsType<WebProxy>(socksHandler.Proxy);
        Assert.Equal(new Uri("socks5://127.0.0.1:1080"), webProxy.Address);
        var creds = Assert.IsType<NetworkCredential>(webProxy.Credentials);
        Assert.Equal("botuser", creds.UserName);
        Assert.Equal("secret", creds.Password);

        var invalidConfig = new DictionaryConfiguration(new Dictionary<string, string?>
        {
            ["GoogleSearchConsole:ProxyUrl"] = "not-a-valid-url"
        });
        using var fallbackHandler = GscProxyHelper.CreateHttpMessageHandler(invalidConfig);
        Assert.Null(fallbackHandler.Proxy);
    }

    [Fact]
    public async Task GoogleSearchConsoleApiClient_AdjacentBoundarySnapshot_DoesNotLeakCurrentPeriodIntoPreviousPeriod()
    {
        var snapDir = Path.Combine(AppContext.BaseDirectory, "App_Data", "gsc_snapshots");
        Directory.CreateDirectory(snapDir);
        var curEnd = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        var curStart = curEnd.AddDays(-28); // 2026-11-08
        var prevStart = curStart.AddDays(-28); // 2026-10-11
        var domain = "boundarytest.ir";
        var curSnapFile = Path.Combine(snapDir, $"{domain}_{curStart:yyyyMMdd}_{curEnd:yyyyMMdd}.json");

        try
        {
            await File.WriteAllTextAsync(curSnapFile, """
                {
                  "StartDate": "2026-11-08T00:00:00Z",
                  "EndDate": "2026-12-06T00:00:00Z",
                  "IsLiveData": true,
                  "TotalClicks": 99,
                  "TotalImpressions": 500
                }
                """);

            var client = new GoogleSearchConsoleApiClient(
                new HttpClient(new FailingHttpHandler()),
                new EmptyConfiguration(),
                NullLogger<GoogleSearchConsoleApiClient>.Instance,
                new GscDataParser());

            var prevSummary = await client.FetchSearchAnalyticsAsync(domain, prevStart, curStart);
            Assert.False(prevSummary.IsLiveData);
            Assert.Equal(0, prevSummary.TotalClicks);
        }
        finally
        {
            if (File.Exists(curSnapFile)) File.Delete(curSnapFile);
        }
    }

    private sealed class DictionaryConfiguration(Dictionary<string, string?> values) : IConfiguration
    {
        public string? this[string key] { get => values.TryGetValue(key, out var v) ? v : null; set => values[key] = value; }
        public IEnumerable<IConfigurationSection> GetChildren() => Array.Empty<IConfigurationSection>();
        public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);
        public IConfigurationSection GetSection(string key) => throw new NotImplementedException();
    }

    private sealed class FailingHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private sealed class StubCrawler : ISiteCrawlerService
    {
        private readonly SiteCrawlResult _result;
        public StubCrawler(SiteCrawlResult result) => _result = result;
        public Task<SiteCrawlResult> CrawlDomainAsync(ProjectProfile project, int maxPages = 20, CancellationToken ct = default) => Task.FromResult(_result);
        public Task<SiteCrawlResult?> GetLatestCrawlResultAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<SiteCrawlResult?>(_result);
    }

    private sealed class EmptyConfiguration : IConfiguration
    {
        public string? this[string key] { get => null; set { } }
        public IEnumerable<IConfigurationSection> GetChildren() => Array.Empty<IConfigurationSection>();
        public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);
        public IConfigurationSection GetSection(string key) => new EmptySection(key);

        private sealed class EmptySection(string key) : IConfigurationSection
        {
            public string? this[string k] { get => null; set { } }
            public string Key => key;
            public string Path => key;
            public string? Value { get => null; set { } }
            public IEnumerable<IConfigurationSection> GetChildren() => Array.Empty<IConfigurationSection>();
            public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);
            public IConfigurationSection GetSection(string k) => new EmptySection(k);
        }
    }
}
