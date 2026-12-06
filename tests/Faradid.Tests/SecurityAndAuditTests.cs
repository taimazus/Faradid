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
