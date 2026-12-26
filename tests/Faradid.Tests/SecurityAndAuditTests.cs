using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Faradid.AI;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;
using Faradid.Core.Security;
using Faradid.Engine;
using Faradid.Web.Authentication;
using Faradid.Web.Controllers;
using Faradid.Web.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faradid.Tests;

public sealed class SecurityAndAuditTests
{
    [Fact]
    public void UserAccessHelper_RejectsAdminSubstringAndShortDomainSubstring()
    {
        var sneakyUserClaims = new[]
        {
            new Claim(ClaimTypes.Name, "کاربر آزمایشی"),
            new Claim(ClaimTypes.Role, "Client"),
            new Claim("Username", "testadmin"),
            new Claim(ClaimTypes.Email, "user@example.com")
        };
        var sneakyPrincipal = new ClaimsPrincipal(new ClaimsIdentity(sneakyUserClaims, "TestAuth"));
        Assert.False(Faradid.Core.Security.UserAccessHelper.IsAdmin(sneakyPrincipal));

        var shortUserClaims = new[]
        {
            new Claim(ClaimTypes.Name, "TV Shop"),
            new Claim(ClaimTypes.Role, "Client"),
            new Claim("Username", "tv"),
            new Claim(ClaimTypes.Email, "info@other.ir")
        };
        var shortPrincipal = new ClaimsPrincipal(new ClaimsIdentity(shortUserClaims, "TestAuth"));
        var target = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "تعمیر تلویزیون تبریز",
            Domain = "tbztvrepair.ir",
            OwnerUsername = "tbztv",
            OwnerEmail = "service@tbztvrepair.ir"
        };

        Assert.False(Faradid.Core.Security.UserAccessHelper.CanAccessProject(shortPrincipal, target));
    }

    [Fact]
    public async Task AiArticleWriter_ForClientDomain_DoesNotLeakOtherPhoneNumbers_AndOutputsValidJsonLdContext()
    {
        var writer = new AiArticleWriter(NullLogger<AiArticleWriter>.Instance);
        var project = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "مکسون",
            Domain = "maxonco.ir",
            Industry = "ابزار دقیق"
        };
        var plan = new EditorialArticleRecommendation
        {
            Order = 1,
            Title = "راهنمای ابزار دقیق مکسون",
            TargetKeyword = "ابزار دقیق"
        };

        var draft = await writer.GenerateFullArticleAsync(project, plan);

        Assert.DoesNotContain("09367764146", draft.HtmlContent);
        Assert.DoesNotContain("041-33360852", draft.HtmlContent);
        Assert.Contains("\"@context\"", draft.SchemaJsonLd);
        Assert.Contains("\"@type\"", draft.SchemaJsonLd);
    }

    [Fact]
    public void CompetitorBenchmarking_WithoutRegisteredCompetitors_DoesNotInventFakeDomains()
    {
        var engine = new CompetitorBenchmarkingEngine();
        var project = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "مکسون",
            Domain = "maxonco.ir",
            Industry = "ابزار دقیق"
        };
        var gsc = new GscPeriodSummary
        {
            PeriodName = "۲۸ روزه",
            TotalImpressions = 100,
            TotalClicks = 5,
            AverageCtr = 0.05,
            AveragePosition = 8.0
        };

        var report = engine.Benchmark(project, gsc, Array.Empty<CompetitorProfile>());

        Assert.Empty(report.Competitors);
        Assert.DoesNotContain("market-leader-peer.ir", report.MarketPositionSummary);
    }

    [Fact]
    public void JsonFileProjectRepository_EmptyReportsDir_DoesNotGenerateFakePresetReports()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"faradid_repo_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var env = new TestWebHostEnvironment(tempRoot);
            var repo = new JsonFileProjectRepository(env, NullLogger<JsonFileProjectRepository>.Instance);
            var reportsDir = Path.Combine(tempRoot, "App_Data", "reports");

            Assert.Empty(Directory.GetFiles(reportsDir, "*.json"));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task AccountController_DirectLogin_RejectsUnknownDefaultPassword()
    {
        var controller = BuildAccountController();
        var res = await controller.DirectLogin("arbitrary_user_999", "Sahand@123");

        var redirect = Assert.IsType<RedirectToActionResult>(res);
        Assert.Equal("Login", redirect.ActionName);
        Assert.NotNull(controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task AccountController_SsoCallback_RejectsMismatchedState()
    {
        var fakeAuth = new ThrowingOnExchangeAuthClient();
        var controller = BuildAccountController(fakeAuth);
        controller.HttpContext.Session.SetString("SSO_STATE", "expected-state-123");

        var res = await controller.SsoCallback("auth-code-xyz", "tampered-state-999", null);

        var redirect = Assert.IsType<RedirectToActionResult>(res);
        Assert.Equal("Login", redirect.ActionName);
        Assert.False(fakeAuth.ExchangeCalled);
        Assert.NotNull(controller.TempData["ErrorMessage"]);
    }

    private static AccountController BuildAccountController(ICentralAuthClient? auth = null)
    {
        var controller = new AccountController(
            auth ?? new ThrowingOnExchangeAuthClient(),
            NullLogger<AccountController>.Instance);

        var httpContext = new DefaultHttpContext
        {
            Session = new InMemorySession()
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, new DummyTempDataProvider());
        return controller;
    }

    [Fact]
    public async Task ProjectController_IDOR_BlocksUnauthorizedClient_OnMutatingActions()
    {
        var ownedProject = new ProjectProfile { Id = Guid.NewGuid(), Domain = "spinora.ir", OwnerUsername = "spinora" };
        var foreignProject = new ProjectProfile { Id = Guid.NewGuid(), Domain = "maxonco.ir", OwnerUsername = "maxonco" };
        var repo = new InMemoryRepo(new[] { ownedProject, foreignProject });
        var controller = new ProjectController(
            repo,
            new LocalSourceAuditor(),
            new GscDataParser(),
            new ComparativeAnalyticsEngine(),
            new CompetitorBenchmarkingEngine(),
            new FaradidAiCopilot(),
            new HtmlReportExporter(),
            NullLogger<ProjectController>.Instance);

        var clientPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Client"),
            new Claim("Username", "spinora"),
            new Claim(ClaimTypes.Email, "support@spinora.ir")
        }, "TestAuth"));
        var httpContext = new DefaultHttpContext { User = clientPrincipal };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, new DummyTempDataProvider());

        // Attempt to generate article for foreign project
        var genRes = await controller.GenerateArticleDraft(foreignProject.Id, 1, new AiArticleWriter(NullLogger<AiArticleWriter>.Instance));
        var jsonRes = Assert.IsType<JsonResult>(genRes);
        Assert.Contains("false", System.Text.Json.JsonSerializer.Serialize(jsonRes.Value), StringComparison.OrdinalIgnoreCase);

        // Attempt to add keyword to foreign project
        var kwTracker = new SpyRankTracker();
        var kwRes = await controller.AddLocalKeyword(foreignProject.Id, "هک", "تهران", kwTracker);
        Assert.False(kwTracker.AddCalled);

        // Attempt to acknowledge alarm belonging to foreign project
        var alarmEngine = new StubAlarmEngine(foreignProject.Id);
        var alarmId = alarmEngine.ForeignAlarmId;
        await controller.AcknowledgeAlarm(alarmId, alarmEngine);
        Assert.False(alarmEngine.Acknowledged);
    }

    [Fact]
    public async Task HomeController_Index_FiltersActiveAlarmsToAccessibleProjectsOnly()
    {
        var ownedProject = new ProjectProfile { Id = Guid.NewGuid(), Domain = "spinora.ir", OwnerUsername = "spinora" };
        var foreignProject = new ProjectProfile { Id = Guid.NewGuid(), Domain = "maxonco.ir", OwnerUsername = "maxonco" };
        var repo = new InMemoryRepo(new[] { ownedProject, foreignProject });
        var controller = new HomeController(repo);
        var clientPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Client"),
            new Claim("Username", "spinora")
        }, "TestAuth"));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = clientPrincipal } };

        var alarmEngine = new StubAlarmEngine(foreignProject.Id, ownedProject.Id);
        await controller.Index(alarmEngine);

        IReadOnlyList<SeoAlertLog> activeAlarms = Assert.IsAssignableFrom<IReadOnlyList<SeoAlertLog>>((object)controller.ViewBag.ActiveAlarms);
        Assert.All(activeAlarms, a => Assert.Equal(ownedProject.Id, a.ProjectId));
    }

    [Fact]
    public async Task RealCompetitorAnalyzerService_BlocksPrivateIpAndLocalhostSsrfTargets()
    {
        int httpCalls = 0;
        var handler = new CountingHttpHandler(() => httpCalls++);
        var analyzer = new RealCompetitorAnalyzerService(
            new System.Net.Http.HttpClient(handler),
            NullLogger<RealCompetitorAnalyzerService>.Instance);

        var project = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "تست",
            Domain = "maxonco.ir",
            CompetitorDomains = new List<string>
            {
                "127.0.0.1",
                "169.254.169.254",
                "192.168.1.1",
                "localhost.local",
                "evil.internal"
            }
        };

        var results = await analyzer.AnalyzeCompetitorsAsync(project);

        Assert.Empty(results);
        Assert.Equal(0, httpCalls);
    }

    [Fact]
    public void LocalAuthVerifier_VerifiesPbkdf2HashAndMultipleHashes()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2("MyStrongPass#1", salt, 100_000, HashAlgorithmName.SHA256, 32);
        var encoded = $"pbkdf2-sha256$100000${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";

        var user = new LocalAuthUserConfig
        {
            Username = "admin",
            PasswordHashes = new List<string> { encoded }
        };

        Assert.True(LocalAuthVerifier.VerifyPassword(user, "MyStrongPass#1"));
        Assert.False(LocalAuthVerifier.VerifyPassword(user, "wrong"));
    }

    [Fact]
    public void NosratiUser_HasAdminAccess_ForEditingProjects()
    {
        var ssoPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "nosrati-id"),
            new Claim(ClaimTypes.Name, "خانم مهندس سلوی نصرتی بیگزاده"),
            new Claim(ClaimTypes.Email, "nosrati@irres.ir"),
            new Claim("Username", "nosrati"),
            new Claim(ClaimTypes.Role, "Client")
        }, "TestAuth"));

        Assert.True(Faradid.Core.Security.UserAccessHelper.IsAdmin(ssoPrincipal));
    }

    [Fact]
    public async Task SpinoraSeedProject_ReflectsGamificationWheelAndNotSismooni_AndAutoMigratesPoisonedJson()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"faradid_spinora_test_{Guid.NewGuid():N}");
        var appData = Path.Combine(tempRoot, "App_Data");
        Directory.CreateDirectory(appData);
        try
        {
            var poisoned = new List<ProjectProfile>
            {
                new()
                {
                    Id = Guid.Parse("44444444-4444-4444-4444-444444444444"),
                    Name = "اسپینورا (Spinora)",
                    Domain = "spinora.ir",
                    ClientName = "مجموعه سیسمونی و کالای نوزاد اسپینورا",
                    Industry = "سیسمونی نوزاد، کالسکه و صندلی خودرو کودک",
                    Notes = "فروشگاه آنلاین محصولات لوکس و استاندارد مادر و کودک",
                    OwnerUsername = "spinora"
                }
            };
            await File.WriteAllTextAsync(Path.Combine(appData, "projects.json"), System.Text.Json.JsonSerializer.Serialize(poisoned));

            var env = new TestWebHostEnvironment(tempRoot);
            var repo = new JsonFileProjectRepository(env, NullLogger<JsonFileProjectRepository>.Instance);
            var spinora = await repo.GetProjectByIdAsync(Guid.Parse("44444444-4444-4444-4444-444444444444"));

            Assert.NotNull(spinora);
            Assert.DoesNotContain("سیسمونی", spinora!.Industry);
            Assert.DoesNotContain("سیسمونی", spinora.ClientName);
            Assert.DoesNotContain("مادر و کودک", spinora.Notes);
            Assert.Contains("گردونه شانس", spinora.Industry);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task HtmlReportExporter_FormatsKeywordRanksWithActualDecimal_NeverLiteralDotOne()
    {
        var proj = new ProjectProfile { Id = Guid.NewGuid(), Name = "یونارک دیسک تراش", Domain = "yonarak.com", ClientName = "یونارک", Industry = "دیسک تراش" };
        var gsc = new GscPeriodSummary
        {
            IsLiveData = true,
            TotalClicks = 581,
            TotalImpressions = 11266,
            AverageCtr = 0.0516,
            AveragePosition = 5.6,
            TopQueries = new List<GscDimensionAggregate>
            {
                new() { Key = "یوناراک", Clicks = 31, Impressions = 38, Position = 1.3, Ctr = 0.815 },
                new() { Key = "معایب تراش دیسک درجا", Clicks = 8, Impressions = 152, Position = 4.3, Ctr = 0.052 }
            }
        };
        var report = new FaradidMasterReport
        {
            Project = proj,
            CurrentPeriod = gsc,
            Comparative = new ComparativeMetrics(),
            LocalRanks = new LocalRankTrackingSummary
            {
                ProjectId = proj.Id,
                Domain = "yonarak.com",
                IsSyncedFromGsc = true,
                DataSource = "Google Search Console API (sc-domain:yonarak.com)",
                Keywords = new List<LocalKeywordRank>
                {
                    new() { Keyword = "یوناراک", TargetCity = "تبریز", CurrentRank = 1.3, PreviousRank = 1.3, BestPerformingUrl = "https://yonarak.com/" },
                    new() { Keyword = "معایب تراش دیسک درجا", TargetCity = "تبریز", CurrentRank = 4.3, PreviousRank = 4.3, BestPerformingUrl = "https://yonarak.com/blog/test/" }
                }
            },
            Competitors = new CompetitorBenchmarkReport(),
            AiSynthesis = await new FaradidAiCopilot().GenerateInsightsAsync(proj, gsc, new ComparativeMetrics(), new CompetitorBenchmarkReport(), null)
        };

        var html = HtmlReportExporter.GenerateHtmlContent(report);

        Assert.Contains("1.3", html);
        Assert.Contains("4.3", html);
        Assert.Contains("5.6", html);
        Assert.Contains("5.16٪", html);

        var localSectionIdx = html.IndexOf("فهرست کلیدواژه‌های محلی و عناوین رصدشده", StringComparison.Ordinal);
        Assert.True(localSectionIdx > 0);
        var localSection = html.Substring(localSectionIdx, Math.Min(1500, html.Length - localSectionIdx));
        Assert.Contains(">1.3<", localSection);
        Assert.Contains(">4.3<", localSection);
        Assert.DoesNotContain(">1.1<", localSection);
        Assert.DoesNotContain(">4.1<", localSection);
    }

    [Fact]
    public async Task ProjectController_EditProject_UpdatesFieldsForAuthorizedUser_AndRejectsUnauthorizedUser()
    {
        var project = new ProjectProfile
        {
            Id = Guid.NewGuid(),
            Name = "اسپینورا قدیم",
            Domain = "spinora.ir",
            ClientName = "سیسمونی",
            Industry = "سیسمونی نوزاد",
            OwnerUsername = "spinora"
        };
        var repo = new InMemoryRepo(new[] { project });
        var controller = new ProjectController(
            repo,
            new LocalSourceAuditor(),
            new GscDataParser(),
            new ComparativeAnalyticsEngine(),
            new CompetitorBenchmarkingEngine(),
            new FaradidAiCopilot(),
            new HtmlReportExporter(),
            NullLogger<ProjectController>.Instance);

        // 1. Unauthorized user blocked
        var intruder = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Client"),
            new Claim("Username", "otherclient")
        }, "TestAuth"));
        var ctx1 = new DefaultHttpContext { User = intruder };
        controller.ControllerContext = new ControllerContext { HttpContext = ctx1 };
        controller.TempData = new TempDataDictionary(ctx1, new DummyTempDataProvider());

        await controller.EditProject(project.Id, "هک", null, null, "هک", null, null, null, null, null, null, null);
        Assert.Equal("اسپینورا قدیم", project.Name);

        // 2. Authorized specialist (nosrati) updates project cleanly
        var nosrati = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("Username", "nosrati"),
            new Claim(ClaimTypes.Email, "nosrati@irres.ir")
        }, "TestAuth"));
        var ctx2 = new DefaultHttpContext { User = nosrati };
        controller.ControllerContext = new ControllerContext { HttpContext = ctx2 };
        controller.TempData = new TempDataDictionary(ctx2, new DummyTempDataProvider());

        await controller.EditProject(
            project.Id,
            "اسپینورا (Spinora)",
            "spinora.ir",
            "پلتفرم گردونه شانس اسپینورا",
            "ساخت گردونه شانس آنلاین و افزایش فروش",
            @"F:\Projects\Spinora.ir",
            "App_Data/exports/spinora",
            "spinora",
            "support@spinora.ir",
            null,
            "competitor1.ir",
            "یادداشت به‌روزشده");

        Assert.Equal("اسپینورا (Spinora)", project.Name);
        Assert.Equal("پلتفرم گردونه شانس اسپینورا", project.ClientName);
        Assert.Equal("ساخت گردونه شانس آنلاین و افزایش فروش", project.Industry);
        Assert.Equal("یادداشت به‌روزشده", project.Notes);
        Assert.Contains("competitor1.ir", project.CompetitorDomains);
    }

    private sealed class CountingHttpHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly Action _onCall;
        public CountingHttpHandler(Action onCall) => _onCall = onCall;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            _onCall();
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    private sealed class InMemoryRepo : IProjectRepository
    {
        private readonly List<ProjectProfile> _projects;
        public InMemoryRepo(IEnumerable<ProjectProfile> projects) => _projects = projects.ToList();
        public Task<IReadOnlyList<ProjectProfile>> GetAllProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProjectProfile>>(_projects);
        public Task<ProjectProfile?> GetProjectByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_projects.FirstOrDefault(p => p.Id == id));
        public Task SaveProjectAsync(ProjectProfile project, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveReportAsync(FaradidMasterReport report, CancellationToken ct = default) => Task.CompletedTask;
        public Task<FaradidMasterReport?> GetReportByIdAsync(Guid reportId, CancellationToken ct = default) => Task.FromResult<FaradidMasterReport?>(null);
        public Task<IReadOnlyList<FaradidMasterReport>> GetReportsByProjectIdAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FaradidMasterReport>>(Array.Empty<FaradidMasterReport>());
    }

    private sealed class SpyRankTracker : ILocalRankTrackerService
    {
        public bool AddCalled { get; private set; }
        public Task<LocalRankTrackingSummary> GetOrUpdateLocalRanksAsync(ProjectProfile project, CancellationToken ct = default) => Task.FromResult(new LocalRankTrackingSummary());
        public Task<LocalRankTrackingSummary> RefreshLocalRanksAsync(ProjectProfile project, CancellationToken ct = default) => Task.FromResult(new LocalRankTrackingSummary());
        public Task<LocalRankTrackingSummary?> GetLocalRanksAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<LocalRankTrackingSummary?>(null);
        public Task AddCustomKeywordAsync(Guid projectId, string keyword, string city = "ایران", CancellationToken ct = default) { AddCalled = true; return Task.CompletedTask; }
        public Task RemoveCustomKeywordAsync(Guid projectId, string keyword, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubAlarmEngine : ISeoAlarmEngine
    {
        public Guid ForeignAlarmId { get; } = Guid.NewGuid();
        public Guid OwnedAlarmId { get; } = Guid.NewGuid();
        public bool Acknowledged { get; private set; }
        private readonly List<SeoAlertLog> _alarms = new();
        public StubAlarmEngine(Guid foreignProjectId, Guid? ownedProjectId = null)
        {
            _alarms.Add(new SeoAlertLog { Id = ForeignAlarmId, ProjectId = foreignProjectId, Domain = "maxonco.ir", Title = "Foreign" });
            if (ownedProjectId.HasValue)
            {
                _alarms.Add(new SeoAlertLog { Id = OwnedAlarmId, ProjectId = ownedProjectId.Value, Domain = "spinora.ir", Title = "Owned" });
            }
        }
        public Task<IReadOnlyList<SeoAlertLog>> EvaluateAlarmsAsync(ProjectProfile project, GscPeriodSummary current, GscPeriodSummary? previous, CodebaseAuditResult? audit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SeoAlertLog>>(Array.Empty<SeoAlertLog>());
        public Task<IReadOnlyList<SeoAlertLog>> GetAlarmsByProjectAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SeoAlertLog>>(_alarms.Where(a => a.ProjectId == projectId).ToList());
        public Task<IReadOnlyList<SeoAlertLog>> GetAllActiveAlarmsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SeoAlertLog>>(_alarms);
        public Task AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default) { Acknowledged = true; return Task.CompletedTask; }
    }

    private sealed class ThrowingOnExchangeAuthClient : ICentralAuthClient
    {
        public bool ExchangeCalled { get; private set; }
        public CentralAuthConfig GetConfig() => new();
        public string BuildAuthorizeUrl(string state, string? returnUrl = null) => "https://auth.irres.ir";
        public Task<CentralAuthResult<CentralAuthTokenBundle>> ExchangeSsoCodeAsync(string code, string? redirectUri = null, CancellationToken ct = default)
        {
            ExchangeCalled = true;
            throw new InvalidOperationException("Should not be called on invalid SSO state");
        }
    }

    private sealed class TestWebHostEnvironment : IWebHostEnvironment
    {
        public TestWebHostEnvironment(string root) => ContentRootPath = root;
        public string ApplicationName { get; set; } = "Faradid.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class InMemorySession : ISession
    {
        private readonly Dictionary<string, byte[]> _store = new();
        public string Id => "test-session";
        public bool IsAvailable => true;
        public IEnumerable<string> Keys => _store.Keys;
        public void Clear() => _store.Clear();
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string key) => _store.Remove(key);
        public void Set(string key, byte[] value) => _store[key] = value;
        public bool TryGetValue(string key, out byte[] value) => _store.TryGetValue(key, out value!);
    }

    private sealed class DummyTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
