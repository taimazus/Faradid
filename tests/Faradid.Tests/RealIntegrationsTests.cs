using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faradid.AI;
using Faradid.Core.Models;
using Faradid.Engine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faradid.Tests;

public sealed class RealIntegrationsTests
{
    [Fact]
    public async Task PageSpeedService_ParsesGooglePsiV5Payload_AndCachesResult()
    {
        var psiJson = """
        {
          "lighthouseResult": {
            "categories": { "performance": { "score": 0.87 } },
            "audits": {
              "largest-contentful-paint": { "numericValue": 2150.0 },
              "cumulative-layout-shift": { "numericValue": 0.045 },
              "first-contentful-paint": { "numericValue": 1120.0 },
              "server-response-time": { "numericValue": 185.0 }
            }
          }
        }
        """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(psiJson, Encoding.UTF8, "application/json")
        });
        var config = new ConfigurationBuilder().Build();
        var service = new PageSpeedService(new HttpClient(handler), config, NullLogger<PageSpeedService>.Instance);

        var summary = await service.AnalyzeDomainAsync($"test-{Guid.NewGuid():N}.ir");

        Assert.NotNull(summary);
        Assert.NotNull(summary!.Mobile);
        Assert.NotNull(summary.Desktop);
        Assert.True(summary.Mobile!.IsLiveData);
        Assert.Equal(87, summary.Mobile.PerformanceScore);
        Assert.Equal(2.15, summary.Mobile.LcpSeconds, 2);
        Assert.Equal(0.045, summary.Mobile.Cls, 3);
        Assert.Equal(185.0, summary.Mobile.TtfbMs, 1);

        var cached = await service.GetCachedAsync(summary.Domain);
        Assert.NotNull(cached);
        Assert.Equal(87, cached!.Mobile!.PerformanceScore);
    }

    [Fact]
    public async Task RealCompetitorAnalyzerService_CrawlsCompetitorHtml_AndMeasuresRealScores()
    {
        var compHtml = """
        <!doctype html>
        <html lang="fa"><head>
          <title>بهترین تجهیزات صنعتی تبریز و تهران</title>
          <meta name="description" content="فروش تخصصی تجهیزات صنعتی و ابزار دقیق با ضمانت معتبر شرکتی و ارسال به سراسر ایران." />
          <link rel="canonical" href="https://comp-real.ir/" />
          <script type="application/ld+json">{"@context":"https://schema.org","@type":"Organization"}</script>
        </head><body><h1>تجهیزات صنعتی</h1><p>متن نمونه واقعی</p></body></html>
        """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(compHtml, Encoding.UTF8, "text/html")
        });
        var analyzer = new RealCompetitorAnalyzerService(new HttpClient(handler), NullLogger<RealCompetitorAnalyzerService>.Instance);
        var project = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "مکسون",
            Domain = "maxonco.ir",
            CompetitorDomains = new List<string> { "comp-real.ir" }
        };

        var results = await analyzer.AnalyzeCompetitorsAsync(project);

        Assert.Single(results);
        Assert.True(results[0].IsLiveMeasured);
        Assert.Equal("comp-real.ir", results[0].Domain);
        Assert.True(results[0].HasSchema);
        Assert.True(results[0].TechnicalScore > 0);
        Assert.Contains("بهترین تجهیزات صنعتی", results[0].PageTitle);

        // Ensure CompetitorBenchmarkingEngine uses measured scores rather than static defaults
        var bench = new CompetitorBenchmarkingEngine().Benchmark(project, new GscPeriodSummary
        {
            TotalClicks = 10,
            TotalImpressions = 200,
            AverageCtr = 0.05,
            AveragePosition = 6.0
        }, results);

        Assert.NotEqual(70.0, bench.ComparisonAxes[2].CompetitorScores[results[0].Name]);
    }

    [Fact]
    public async Task GscClient_InspectUrlAsync_CallsGoogleUrlInspectionEndpoint()
    {
        var tempSa = Path.Combine(Path.GetTempPath(), $"sa_inspect_{Guid.NewGuid():N}.json");
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();
        await File.WriteAllTextAsync(tempSa, JsonSerializer.Serialize(new
        {
            client_email = "test@proj.iam.gserviceaccount.com",
            private_key = pem,
            token_uri = "https://oauth2.googleapis.com/token"
        }));

        try
        {
            string? inspectedBody = null;
            var handler = new StubHttpHandler(req =>
            {
                var uri = req.RequestUri!.ToString();
                if (uri.Contains("oauth2.googleapis.com/token"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"access_token":"tok123","expires_in":3600}""", Encoding.UTF8, "application/json")
                    };
                }
                if (uri.Contains("webmasters/v3/sites"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"siteEntry":[{"siteUrl":"sc-domain:maxonco.ir","permissionLevel":"siteFullUser"}]}""", Encoding.UTF8, "application/json")
                    };
                }
                if (uri.Contains("urlInspection/index:inspect"))
                {
                    inspectedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                        {
                          "inspectionResult": {
                            "indexStatusResult": {
                              "verdict": "PASS",
                              "coverageState": "Submitted and indexed",
                              "googleCanonical": "https://maxonco.ir/",
                              "userCanonical": "https://maxonco.ir/",
                              "lastCrawlTime": "2026-12-05T10:15:00Z"
                            }
                          }
                        }
                        """, Encoding.UTF8, "application/json")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["GoogleSearchConsole:ServiceAccountKeyJsonPath"] = tempSa })
                .Build();
            var client = new GoogleSearchConsoleApiClient(new HttpClient(handler), config, NullLogger<GoogleSearchConsoleApiClient>.Instance, new GscDataParser());

            var inspection = await client.InspectUrlAsync("maxonco.ir", "https://maxonco.ir/");

            Assert.True(inspection.IsLiveData);
            Assert.True(inspection.IsIndexed);
            Assert.Equal("PASS", inspection.Verdict);
            Assert.Contains("sc-domain:maxonco.ir", inspectedBody);
        }
        finally
        {
            if (File.Exists(tempSa)) File.Delete(tempSa);
        }
    }

    [Fact]
    public async Task FaradidAiCopilot_WithGeminiAndOpenAiConfig_CallsExternalLlmAndParsesJson()
    {
        var aiJson = """
        {
          "executiveSummary": "خلاصه هوشمند واقعی جمنای برای دامنه هدف",
          "deepDiveAnalysis": "تحلیل عمیق داده‌های سرچ کنسول",
          "tacticalRoadmap": "نقشه راه عملیاتی ۹۰ روزه",
          "editorialCalendar": [
            { "order": 1, "title": "مقاله ۱", "targetKeyword": "تست ۱", "userSearchIntent": "تجاری", "targetWordCount": 2400, "priorityScore": 95, "strategicReasoning": "دلیل ۱", "contentPillars": ["بخش ۱"] },
            { "order": 2, "title": "مقاله ۲", "targetKeyword": "تست ۲", "userSearchIntent": "اطلاعاتی", "targetWordCount": 2200, "priorityScore": 90, "strategicReasoning": "دلیل ۲", "contentPillars": ["بخش ۲"] },
            { "order": 3, "title": "مقاله ۳", "targetKeyword": "تست ۳", "userSearchIntent": "تجاری", "targetWordCount": 2100, "priorityScore": 88, "strategicReasoning": "دلیل ۳", "contentPillars": ["بخش ۳"] },
            { "order": 4, "title": "مقاله ۴", "targetKeyword": "تست ۴", "userSearchIntent": "مقایسه‌ای", "targetWordCount": 2000, "priorityScore": 85, "strategicReasoning": "دلیل ۴", "contentPillars": ["بخش ۴"] }
          ]
        }
        """;

        string? calledHost = null;
        var handler = new StubHttpHandler(req =>
        {
            calledHost = req.RequestUri!.ToString();
            if (calledHost.Contains("generativelanguage.googleapis.com"))
            {
                var geminiEnvelope = JsonSerializer.Serialize(new
                {
                    candidates = new[]
                    {
                        new { content = new { parts = new[] { new { text = aiJson } } } }
                    }
                });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(geminiEnvelope, Encoding.UTF8, "application/json")
                };
            }
            if (calledHost.Contains("chat/completions"))
            {
                var openAiEnvelope = JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content = aiJson } } }
                });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(openAiEnvelope, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });

        var geminiConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Provider"] = "Gemini",
            ["AI:ApiKey"] = "test-gemini-key"
        }).Build();

        var copilot = new FaradidAiCopilot(new HttpClient(handler), geminiConfig, NullLogger<FaradidAiCopilot>.Instance);
        var project = new ProjectProfile { Id = Guid.NewGuid(), Name = "تست", Domain = "test.ir", Industry = "صنعت" };
        var gsc = new GscPeriodSummary { TotalClicks = 10, TotalImpressions = 100 };
        var comp = new ComparativeMetrics();
        var bench = new CompetitorBenchmarkReport();

        var result = await copilot.GenerateInsightsAsync(project, gsc, comp, bench, null);

        Assert.Contains("generativelanguage.googleapis.com", calledHost);
        Assert.Contains("خلاصه هوشمند واقعی جمنای", result.ExecutiveSummary);
        Assert.Equal(4, result.EditorialCalendar.Count);

        // Verify OpenAI-compatible provider path as well
        var openAiConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Provider"] = "OpenAI",
            ["AI:ApiKey"] = "sk-test-openai",
            ["AI:Model"] = "gpt-4o-mini"
        }).Build();
        var openAiCopilot = new FaradidAiCopilot(new HttpClient(handler), openAiConfig, NullLogger<FaradidAiCopilot>.Instance);
        var openAiResult = await openAiCopilot.GenerateInsightsAsync(project, gsc, comp, bench, null);

        Assert.Contains("api.openai.com/v1/chat/completions", calledHost);
        Assert.Equal(4, openAiResult.EditorialCalendar.Count);
    }

    [Fact]
    public async Task NotificationService_SendsTelegramAndBaleWebhooks_WhenConfigured()
    {
        var hitUrls = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            hitUrls.Add(req.RequestUri!.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""") };
        });

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:Telegram:Enabled"] = "true",
            ["Notifications:Telegram:BotToken"] = "123:tg",
            ["Notifications:Telegram:ChatId"] = "999",
            ["Notifications:Bale:Enabled"] = "true",
            ["Notifications:Bale:BotToken"] = "456:bale",
            ["Notifications:Bale:ChatId"] = "888"
        }).Build();

        var service = new FaradidNotificationService(new HttpClient(handler), config, NullLogger<FaradidNotificationService>.Instance);
        var project = new ProjectProfile { Id = Guid.NewGuid(), Name = "مکسون", Domain = "maxonco.ir" };
        var alarms = new List<SeoAlertLog>
        {
            new() { ProjectId = project.Id, Domain = "maxonco.ir", Title = "افت شدید", Severity = SeoAlertSeverity.Critical, Message = "تست" }
        };

        await service.NotifyCriticalAlarmsAsync(project, alarms);

        Assert.Contains(hitUrls, u => u.Contains("api.telegram.org/bot123:tg/sendMessage"));
        Assert.Contains(hitUrls, u => u.Contains("tapi.bale.ai/bot456:bale/sendMessage"));
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }
}
