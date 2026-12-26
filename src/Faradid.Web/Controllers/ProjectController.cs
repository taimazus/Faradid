using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using Faradid.Core.Enums;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;
using Faradid.Web.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Faradid.Web.Controllers;

[Authorize]
public sealed class ProjectController : Controller
{
    private readonly IProjectRepository _repo;
    private readonly ILocalSourceAuditor _auditor;
    private readonly IGscDataParser _gscParser;
    private readonly IComparativeAnalyticsEngine _comparativeEngine;
    private readonly ICompetitorBenchmarkingEngine _competitorEngine;
    private readonly IAiCopilotService _aiCopilot;
    private readonly IReportExporter _exporter;
    private readonly ILogger<ProjectController> _logger;

    public ProjectController(
        IProjectRepository repo,
        ILocalSourceAuditor auditor,
        IGscDataParser gscParser,
        IComparativeAnalyticsEngine comparativeEngine,
        ICompetitorBenchmarkingEngine competitorEngine,
        IAiCopilotService aiCopilot,
        IReportExporter exporter,
        ILogger<ProjectController> logger)
    {
        _repo = repo;
        _auditor = auditor;
        _gscParser = gscParser;
        _comparativeEngine = comparativeEngine;
        _competitorEngine = competitorEngine;
        _aiCopilot = aiCopilot;
        _exporter = exporter;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var allProjects = await _repo.GetAllProjectsAsync();
        var userProjects = UserAccessHelper.FilterProjects(User, allProjects);
        ViewBag.IsAdmin = UserAccessHelper.IsAdmin(User);
        return View(userProjects);
    }

    [HttpGet]
    public IActionResult Create([FromServices] Microsoft.Extensions.Configuration.IConfiguration config)
    {
        ViewBag.ServiceAccountEmail = config["GoogleSearchConsole:ServiceAccountEmail"] ?? "indexing-bot@still-manifest-501707-f2.iam.gserviceaccount.com";
        return View(new ProjectProfile());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        ProjectProfile model,
        [FromServices] IGscApiClient gscClient,
        [FromServices] ISiteCrawlerService crawler,
        [FromServices] ILocalRankTrackerService localRankTracker,
        [FromServices] Microsoft.Extensions.Configuration.IConfiguration config,
        string? gscCsvContent = null,
        string? gscSourceType = null,
        string? competitorDomainsText = null)
    {
        ViewBag.ServiceAccountEmail = config["GoogleSearchConsole:ServiceAccountEmail"] ?? "indexing-bot@still-manifest-501707-f2.iam.gserviceaccount.com";

        if (string.IsNullOrWhiteSpace(model.Name) || string.IsNullOrWhiteSpace(model.Domain))
        {
            ModelState.AddModelError("", "نام پروژه و دامنه وب‌سایت الزامی هستند.");
            return View(model);
        }

        // Normalize domain cleanly (strip scheme, www, path, query, whitespace)
        model.Domain = NormalizeDomain(model.Domain);
        if (string.IsNullOrWhiteSpace(model.Domain) || !model.Domain.Contains('.'))
        {
            ModelState.AddModelError(nameof(model.Domain), "لطفاً یک دامنه معتبر وارد فرمایید (مثال: maxonco.ir).");
            return View(model);
        }

        // Prevent duplicate domain registration (including accidental double-click submits)
        var existingProjects = await _repo.GetAllProjectsAsync();
        var duplicate = existingProjects.FirstOrDefault(p =>
            NormalizeDomain(p.Domain).Equals(model.Domain, StringComparison.OrdinalIgnoreCase));
        if (duplicate != null)
        {
            if ((DateTime.UtcNow - duplicate.CreatedAtUtc).TotalSeconds < 60)
            {
                TempData["SuccessMessage"] = $"پروژه «{duplicate.Name}» ({duplicate.Domain}) با موفقیت ثبت شد.";
                return RedirectToAction(nameof(Details), new { id = duplicate.Id });
            }

            ModelState.AddModelError(nameof(model.Domain), $"دامنه «{model.Domain}» قبلاً در سامانه ثبت شده است.");
            return View(model);
        }

        model.Name = model.Name.Trim();
        model.ClientName = string.IsNullOrWhiteSpace(model.ClientName) ? model.Name : model.ClientName.Trim();
        model.Industry = model.Industry?.Trim() ?? string.Empty;
        model.Notes = model.Notes?.Trim() ?? string.Empty;
        model.ContactPhone = string.IsNullOrWhiteSpace(model.ContactPhone) ? null : model.ContactPhone.Trim();
        model.CompetitorDomains = ParseCompetitorDomains(competitorDomainsText, model.Domain);
        model.CreatedAtUtc = DateTime.UtcNow;
        model.UpdatedAtUtc = DateTime.UtcNow;

        // Auto-assign owner to current user only if Admin didn't specify a client username
        if (string.IsNullOrWhiteSpace(model.OwnerUsername) || !UserAccessHelper.IsAdmin(User))
        {
            model.OwnerUsername = User.FindFirst("Username")?.Value ?? User.Identity?.Name ?? "admin";
        }
        else
        {
            model.OwnerUsername = model.OwnerUsername.Trim().ToLowerInvariant();
        }
        if (string.IsNullOrWhiteSpace(model.OwnerEmail))
        {
            model.OwnerEmail = User.FindFirst(ClaimTypes.Email)?.Value ?? "admin@irres.ir";
        }

        if (string.IsNullOrWhiteSpace(model.TargetReportPath) || Path.IsPathRooted(model.TargetReportPath))
        {
            model.TargetReportPath = $"App_Data/exports/{model.Domain}";
        }

        await _repo.SaveProjectAsync(model);

        // Immediately initialize real crawl, local SERP, and first live GSC/CSV report if available
        try
        {
            var crawlResult = await crawler.CrawlDomainAsync(model, 10);
            var localRanks = await localRankTracker.RefreshLocalRanksAsync(model);

            bool hasCsv = !string.IsNullOrWhiteSpace(gscCsvContent);
            if (hasCsv || await gscClient.VerifySiteAccessAsync(model.Domain))
            {
                var report = await BuildAndSaveReportAsync(model, PersonaView.Executive, gscCsvContent, gscClient, localRankTracker, crawlResult, localRanks);
                TempData["SuccessMessage"] = hasCsv
                    ? $"پروژه «{model.Name}» ایجاد و اولین کارنامه بر اساس فایل CSV سرچ کنسول صادر شد."
                    : $"پروژه «{model.Name}» ایجاد و اولین کارنامه واقعی از Google Search Console صادر شد.";
                return RedirectToAction("ViewReport", "Report", new { id = report.ReportId });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Initial auto-sync failed for newly created project {Domain}", model.Domain);
        }

        TempData["SuccessMessage"] = $"پروژه «{model.Name}» با موفقیت ایجاد گردید و خزش اولیه انجام شد. برای دریافت آمار گوگل، دسترسی سرچ کنسول را فعال یا فایل CSV بارگذاری کنید.";
        return RedirectToAction(nameof(Details), new { id = model.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Details(
        Guid id,
        [FromServices] IGscApiClient gscClient,
        [FromServices] ILocalRankTrackerService localRankTracker,
        [FromServices] ISiteCrawlerService crawler,
        [FromServices] ISeoAlarmEngine alarmEngine,
        [FromServices] Microsoft.Extensions.Configuration.IConfiguration config)
    {
        var project = await _repo.GetProjectByIdAsync(id);
        if (project == null) return NotFound();

        if (!UserAccessHelper.CanAccessProject(User, project))
        {
            TempData["ErrorMessage"] = "شما مجوز دسترسی به اطلاعات این پروژه را ندارید.";
            return RedirectToAction(nameof(Index));
        }

        var reports = await _repo.GetReportsByProjectIdAsync(id);
        ViewBag.Reports = reports;
        ViewBag.IsAdmin = UserAccessHelper.IsAdmin(User);
        ViewBag.LocalRanks = await localRankTracker.GetLocalRanksAsync(id);
        ViewBag.CrawlResult = await crawler.GetLatestCrawlResultAsync(id);
        ViewBag.ActiveAlarms = await alarmEngine.GetAlarmsByProjectAsync(id);
        ViewBag.IsGscConnected = await gscClient.VerifySiteAccessAsync(project.Domain);
        ViewBag.GscDiagnostic = await gscClient.GetDiagnosticStatusAsync(project.Domain);
        ViewBag.PageSpeed = HttpContext?.RequestServices.GetService<IPageSpeedService>() is { } ps
            ? await ps.GetCachedAsync(project.Domain)
            : reports.FirstOrDefault(r => r.PageSpeed != null)?.PageSpeed;
        ViewBag.UrlInspection = await ReadCachedUrlInspectionAsync(id)
            ?? reports.FirstOrDefault(r => r.HomeUrlInspection != null)?.HomeUrlInspection;
        ViewBag.ServiceAccountEmail = config["GoogleSearchConsole:ServiceAccountEmail"] ?? "indexing-bot@still-manifest-501707-f2.iam.gserviceaccount.com";

        return View(project);
    }

    [HttpGet]
    public IActionResult GenerateReport(Guid? projectId)
    {
        if (projectId.HasValue)
        {
            return RedirectToAction(nameof(Details), new { id = projectId.Value });
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateReport(
        Guid projectId,
        [FromServices] IGscApiClient gscClient,
        [FromServices] ILocalRankTrackerService localRankTracker,
        [FromServices] ISiteCrawlerService crawler,
        string? gscCsvContent = null,
        string? persona = "Executive")
    {
        try
        {
            var project = await _repo.GetProjectByIdAsync(projectId);
            if (project == null) return NotFound();

            if (!UserAccessHelper.CanAccessProject(User, project))
            {
                TempData["ErrorMessage"] = "شما مجوز صدور یا مشاهده کارنامه این پروژه را ندارید.";
                return RedirectToAction(nameof(Index));
            }

            var activePersona = Enum.TryParse<PersonaView>(persona, true, out var parsedPersona) ? parsedPersona : PersonaView.Executive;

            // Ensure at least one crawl snapshot exists for real on-page diagnostics
            var latestCrawl = await crawler.GetLatestCrawlResultAsync(project.Id);
            if (latestCrawl == null)
            {
                latestCrawl = await crawler.CrawlDomainAsync(project, 10);
            }

            var masterReport = await BuildAndSaveReportAsync(project, activePersona, gscCsvContent, gscClient, localRankTracker, latestCrawl);

            TempData["SuccessMessage"] = masterReport.CurrentPeriod.IsLiveData
                ? $"کارنامه واقعی فَرادید برای {project.Name} از داده‌های زنده سرچ کنسول گوگل صادر گردید."
                : $"کارنامه فنی فَرادید برای {project.Name} بر اساس خزش زنده سایت صادر گردید (در انتظار اتصال سرچ کنسول).";
            return RedirectToAction("ViewReport", "Report", new { id = masterReport.ReportId });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating report for project {ProjectId}", projectId);
            TempData["ErrorMessage"] = $"خطا در صدور کارنامه: {ex.Message}";
            return RedirectToAction(nameof(Details), new { id = projectId });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncGscApi(
        Guid projectId,
        [FromServices] IGscApiClient gscClient,
        [FromServices] ILocalRankTrackerService localRankTracker,
        [FromServices] ISiteCrawlerService crawler)
    {
        try
        {
            var project = await _repo.GetProjectByIdAsync(projectId);
            if (project == null) return NotFound();

            if (!UserAccessHelper.CanAccessProject(User, project))
            {
                TempData["ErrorMessage"] = "شما مجوز همگام‌سازی این پروژه را ندارید.";
                return RedirectToAction(nameof(Index));
            }

            var latestCrawl = await crawler.GetLatestCrawlResultAsync(project.Id) ?? await crawler.CrawlDomainAsync(project, 10);
            var masterReport = await BuildAndSaveReportAsync(project, PersonaView.Comprehensive, null, gscClient, localRankTracker, latestCrawl);

            if (masterReport.CurrentPeriod.IsLiveData)
            {
                TempData["SuccessMessage"] = $"همگام‌سازی زنده با سرچ کنسول گوگل ({masterReport.CurrentPeriod.ResolvedPropertyUrl}) انجام شد و کارنامه واقعی صادر گردید.";
            }
            else
            {
                TempData["ErrorMessage"] = $"دامنه {project.Domain} هنوز در سرچ کنسول به Service Account دسترسی ندارد؛ کارنامه فقط با داده‌های واقعی خزش سایت صادر شد (بدون آمار ساختگی سرچ کنسول).";
            }

            return RedirectToAction("ViewReport", "Report", new { id = masterReport.ReportId });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error syncing GSC API for project {ProjectId}", projectId);
            TempData["ErrorMessage"] = $"خطا در اتصال به API سرچ کنسول گوگل: {ex.Message}";
            return RedirectToAction(nameof(Details), new { id = projectId });
        }
    }

    private async Task<FaradidMasterReport> BuildAndSaveReportAsync(
        ProjectProfile project,
        PersonaView activePersona,
        string? gscCsvContent,
        IGscApiClient gscClient,
        ILocalRankTrackerService localRankTracker,
        SiteCrawlResult? crawlResult = null,
        LocalRankTrackingSummary? localRanks = null)
    {
        var endDate = DateTime.UtcNow.Date;
        var startDate = endDate.AddDays(-28);

        // 1. Ingest live GSC API data (for BOTH current & previous 28-day periods) or CSV
        GscPeriodSummary currentGsc;
        GscPeriodSummary previousGsc;

        if (!string.IsNullOrWhiteSpace(gscCsvContent))
        {
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(gscCsvContent));
            currentGsc = await _gscParser.ParseCsvAsync(stream, "دوره بارگذاری‌شده (CSV)");
            currentGsc.IsLiveData = true;
            currentGsc.DataSource = "فایل CSV بارگذاری‌شده از سرچ کنسول";
            previousGsc = await gscClient.FetchSearchAnalyticsAsync(project.Domain, startDate.AddDays(-28), startDate);
        }
        else
        {
            currentGsc = await gscClient.FetchSearchAnalyticsAsync(project.Domain, startDate, endDate);
            previousGsc = await gscClient.FetchSearchAnalyticsAsync(project.Domain, startDate.AddDays(-28), startDate);
        }

        // 2. Perform Codebase Audit if local path provided and exists on this host
        CodebaseAuditResult? codeAudit = null;
        if (!string.IsNullOrWhiteSpace(project.LocalSourcePath))
        {
            codeAudit = await _auditor.AuditPathAsync(project.LocalSourcePath, project.Id);
        }

        // 3. Sync Local SERP & attach CrawlResult
        localRanks ??= await localRankTracker.RefreshLocalRanksAsync(project);

        // 4. Compute comparative metrics & VPN/Crisis anomalies
        var comparative = _comparativeEngine.ComputeComparison(currentGsc, previousGsc);

        // 5. Benchmark competitors (live-crawled when real competitor domains exist)
        var measuredCompetitors = new List<CompetitorProfile>();
        var compAnalyzer = HttpContext?.RequestServices.GetService<ICompetitorAnalyzerService>();
        if (compAnalyzer != null && ((project.CompetitorDomains?.Count ?? 0) > 0 || !string.IsNullOrWhiteSpace(project.Notes)))
        {
            try
            {
                measuredCompetitors = await compAnalyzer.AnalyzeCompetitorsAsync(project);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Live competitor crawl failed for {Domain}", project.Domain);
            }
        }
        var competitors = _competitorEngine.Benchmark(project, currentGsc, measuredCompetitors);

        // 5.5 Optional real PageSpeed & GSC URL Inspection (non-fatal)
        PageSpeedSummary? pageSpeed = null;
        var psService = HttpContext?.RequestServices.GetService<IPageSpeedService>();
        if (psService != null)
        {
            try
            {
                pageSpeed = await psService.GetCachedAsync(project.Domain) ?? await psService.AnalyzeDomainAsync(project.Domain);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "PageSpeed analysis skipped for {Domain}", project.Domain);
            }
        }

        UrlInspectionResult? homeInspection = null;
        if (currentGsc.IsLiveData)
        {
            try
            {
                homeInspection = await gscClient.InspectUrlAsync(project.Domain, $"https://{project.Domain}/");
                if (homeInspection.IsLiveData)
                {
                    await SaveCachedUrlInspectionAsync(project.Id, homeInspection);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "URL Inspection skipped for {Domain}", project.Domain);
            }
        }

        // 6. Generate AI Copilot strategic synthesis & 4 editorial articles
        var aiReport = await _aiCopilot.GenerateInsightsAsync(project, currentGsc, comparative, competitors, codeAudit);

        // 7. Build Master Report
        var masterReport = new FaradidMasterReport
        {
            ReportId = Guid.NewGuid(),
            Project = project,
            ActivePersona = activePersona,
            GeneratedAtUtc = DateTime.UtcNow,
            CurrentPeriod = currentGsc,
            PreviousPeriod = previousGsc,
            Comparative = comparative,
            CodeAudit = codeAudit,
            CrawlResult = crawlResult,
            LocalRanks = localRanks,
            PageSpeed = pageSpeed,
            HomeUrlInspection = homeInspection,
            Competitors = competitors,
            AiSynthesis = aiReport
        };

        // 8. Export HTML safely to target destination
        var targetDir = !string.IsNullOrWhiteSpace(project.TargetReportPath) && !project.TargetReportPath.StartsWith("F:", StringComparison.OrdinalIgnoreCase)
            ? (Path.IsPathRooted(project.TargetReportPath) ? project.TargetReportPath : Path.Combine(AppContext.BaseDirectory, project.TargetReportPath))
            : Path.Combine(AppContext.BaseDirectory, "App_Data", "exports", project.Domain);

        var exportFile = await _exporter.ExportHtmlAsync(masterReport, targetDir);
        masterReport.ExportPath = exportFile;

        // 9. Save report in repository
        await _repo.SaveReportAsync(masterReport);

        // 10. Evaluate SEO alarms and dispatch notifications if critical alarms fired
        var alarmEngine = HttpContext?.RequestServices.GetService<ISeoAlarmEngine>();
        var notifier = HttpContext?.RequestServices.GetService<INotificationService>();
        if (alarmEngine != null)
        {
            var newAlarms = await alarmEngine.EvaluateAlarmsAsync(project, currentGsc, previousGsc, codeAudit);
            if (notifier != null && newAlarms.Count > 0)
            {
                await notifier.NotifyCriticalAlarmsAsync(project, newAlarms);
            }
        }

        return masterReport;
    }

    private static List<string> ParseCompetitorDomains(string? rawText, string ownDomain)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return new List<string>();
        return rawText
            .Split(new[] { ',', '\r', '\n', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeDomain)
            .Where(d => !string.IsNullOrWhiteSpace(d) && d.Contains('.') && !d.Equals(ownDomain, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
    }

    private async Task<UrlInspectionResult?> ReadCachedUrlInspectionAsync(Guid projectId)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "App_Data", "url_inspection", $"{projectId}.json");
        if (!System.IO.File.Exists(file)) return null;
        try
        {
            var json = await System.IO.File.ReadAllTextAsync(file);
            return System.Text.Json.JsonSerializer.Deserialize<UrlInspectionResult>(json, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed reading cached URL inspection for project {ProjectId}", projectId);
            return null;
        }
    }

    private static async Task SaveCachedUrlInspectionAsync(Guid projectId, UrlInspectionResult inspection)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "App_Data", "url_inspection");
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{projectId}.json");
        await System.IO.File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(inspection, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private static string NormalizeDomain(string? rawDomain)
    {
        var d = (rawDomain ?? string.Empty).Trim().ToLowerInvariant();
        if (d.StartsWith("sc-domain:")) d = d.Substring("sc-domain:".Length);
        d = d.Replace("https://", "").Replace("http://", "");
        var slashIdx = d.IndexOf('/');
        if (slashIdx >= 0) d = d.Substring(0, slashIdx);
        var queryIdx = d.IndexOf('?');
        if (queryIdx >= 0) d = d.Substring(0, queryIdx);
        d = d.TrimEnd('/', '.');
        if (d.StartsWith("www.")) d = d.Substring(4);
        return d;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id)
    {
        var project = await _repo.GetProjectByIdAsync(id);
        if (project != null && !UserAccessHelper.CanAccessProject(User, project))
        {
            TempData["ErrorMessage"] = "شما مجوز حذف این پروژه را ندارید.";
            return RedirectToAction(nameof(Index));
        }

        await _repo.DeleteProjectAsync(id);
        TempData["SuccessMessage"] = "پروژه با موفقیت حذف گردید.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RefreshLocalRanks(Guid projectId, [FromServices] ILocalRankTrackerService localRankTracker)
    {
        var project = await _repo.GetProjectByIdAsync(projectId);
        if (project == null) return NotFound();
        if (!UserAccessHelper.CanAccessProject(User, project))
        {
            TempData["ErrorMessage"] = "شما مجوز به‌روزرسانی رتبه‌های این پروژه را ندارید.";
            return RedirectToAction(nameof(Index));
        }

        await localRankTracker.RefreshLocalRanksAsync(project);
        TempData["SuccessMessage"] = "رتبه‌های محلی پروژه از منابع زنده به‌روزرسانی شد.";
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunPageSpeed(Guid projectId, [FromServices] IPageSpeedService pageSpeedService)
    {
        var project = await _repo.GetProjectByIdAsync(projectId);
        if (project == null) return NotFound();
        if (!UserAccessHelper.CanAccessProject(User, project))
        {
            TempData["ErrorMessage"] = "شما مجوز بررسی سرعت این پروژه را ندارید.";
            return RedirectToAction(nameof(Index));
        }

        var res = await pageSpeedService.AnalyzeDomainAsync(project.Domain);
        if (res?.Mobile?.IsLiveData == true || res?.Desktop?.IsLiveData == true)
        {
            TempData["SuccessMessage"] = $"سنجش واقعی Core Web Vitals انجام شد (موبایل: {res.Mobile?.PerformanceScore ?? 0}/۱۰۰، دسکتاپ: {res.Desktop?.PerformanceScore ?? 0}/۱۰۰).";
        }
        else
        {
            TempData["ErrorMessage"] = res?.Mobile?.ErrorMessage ?? res?.Desktop?.ErrorMessage ?? "دریافت اطلاعات PageSpeed Insights انجام نشد.";
        }
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> InspectHomeUrl(Guid projectId, [FromServices] IGscApiClient gscClient)
    {
        var project = await _repo.GetProjectByIdAsync(projectId);
        if (project == null) return NotFound();
        if (!UserAccessHelper.CanAccessProject(User, project))
        {
            TempData["ErrorMessage"] = "شما مجوز بازرسی ایندکس این پروژه را ندارید.";
            return RedirectToAction(nameof(Index));
        }

        var inspection = await gscClient.InspectUrlAsync(project.Domain, $"https://{project.Domain}/");
        if (inspection.IsLiveData)
        {
            await SaveCachedUrlInspectionAsync(projectId, inspection);
            TempData["SuccessMessage"] = $"وضعیت ایندکس صفحه اصلی دریافت شد: {inspection.CoverageState} ({inspection.Verdict}).";
        }
        else
        {
            TempData["ErrorMessage"] = inspection.ErrorMessage ?? "بازرسی URL از سرچ کنسول انجام نشد.";
        }
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditProject(
        Guid projectId,
        string name,
        string? domain,
        string? clientName,
        string? industry,
        string? localSourcePath,
        string? targetReportPath,
        string? ownerUsername,
        string? ownerEmail,
        string? contactPhone,
        string? competitorDomainsText,
        string? notes,
        [FromServices] ILocalRankTrackerService? localRankTracker = null)
    {
        var project = await _repo.GetProjectByIdAsync(projectId);
        if (project == null) return NotFound();
        if (!UserAccessHelper.CanAccessProject(User, project))
        {
            TempData["ErrorMessage"] = "شما مجوز ویرایش مشخصات این پروژه را ندارید.";
            return RedirectToAction(nameof(Index));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            TempData["ErrorMessage"] = "نام پروژه نمی‌تواند خالی باشد.";
            return RedirectToAction(nameof(Details), new { id = projectId });
        }

        if (UserAccessHelper.IsAdmin(User) && !string.IsNullOrWhiteSpace(domain))
        {
            var normalizedDomain = NormalizeDomain(domain);
            if (!normalizedDomain.Equals(project.Domain, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(normalizedDomain) || !normalizedDomain.Contains('.'))
                {
                    TempData["ErrorMessage"] = "دامنه واردشده معتبر نیست.";
                    return RedirectToAction(nameof(Details), new { id = projectId });
                }
                var existing = await _repo.GetAllProjectsAsync();
                if (existing.Any(p => p.Id != project.Id && NormalizeDomain(p.Domain).Equals(normalizedDomain, StringComparison.OrdinalIgnoreCase)))
                {
                    TempData["ErrorMessage"] = $"دامنه «{normalizedDomain}» قبلاً در پروژه دیگری ثبت شده است.";
                    return RedirectToAction(nameof(Details), new { id = projectId });
                }
                project.Domain = normalizedDomain;
            }
        }

        project.Name = name.Trim();
        project.ClientName = string.IsNullOrWhiteSpace(clientName) ? project.Name : clientName.Trim();
        project.Industry = industry?.Trim() ?? string.Empty;
        project.Notes = notes?.Trim() ?? string.Empty;
        project.ContactPhone = string.IsNullOrWhiteSpace(contactPhone) ? null : contactPhone.Trim();
        project.CompetitorDomains = ParseCompetitorDomains(competitorDomainsText, project.Domain);

        if (UserAccessHelper.IsAdmin(User))
        {
            project.LocalSourcePath = string.IsNullOrWhiteSpace(localSourcePath) ? null : localSourcePath.Trim();
            if (!string.IsNullOrWhiteSpace(targetReportPath))
            {
                project.TargetReportPath = targetReportPath.Trim();
            }
            if (!string.IsNullOrWhiteSpace(ownerUsername))
            {
                project.OwnerUsername = ownerUsername.Trim().ToLowerInvariant();
            }
            if (!string.IsNullOrWhiteSpace(ownerEmail))
            {
                project.OwnerEmail = ownerEmail.Trim();
            }
        }

        project.UpdatedAtUtc = DateTime.UtcNow;
        await _repo.SaveProjectAsync(project);

        if (localRankTracker != null)
        {
            var cachedRanks = await localRankTracker.GetLocalRanksAsync(project.Id);
            if (cachedRanks != null && !cachedRanks.IsSyncedFromGsc)
            {
                await localRankTracker.RefreshLocalRanksAsync(project);
            }
        }

        TempData["SuccessMessage"] = $"مشخصات پروژه «{project.Name}» ({project.Domain}) با موفقیت ذخیره شد.";
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateProjectMeta(Guid projectId, string? competitorDomainsText, string? contactPhone, string? notes)
    {
        var project = await _repo.GetProjectByIdAsync(projectId);
        if (project == null) return NotFound();
        if (!UserAccessHelper.CanAccessProject(User, project))
        {
            TempData["ErrorMessage"] = "شما مجوز ویرایش مشخصات این پروژه را ندارید.";
            return RedirectToAction(nameof(Index));
        }

        project.CompetitorDomains = ParseCompetitorDomains(competitorDomainsText, project.Domain);
        project.ContactPhone = string.IsNullOrWhiteSpace(contactPhone) ? null : contactPhone.Trim();
        if (notes != null)
        {
            project.Notes = notes.Trim();
        }
        project.UpdatedAtUtc = DateTime.UtcNow;
        await _repo.SaveProjectAsync(project);

        TempData["SuccessMessage"] = "دامنه‌های رقیب و اطلاعات پروژه با موفقیت ذخیره شدند.";
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateArticleDraft(Guid projectId, int articleOrder, [FromServices] IAiArticleWriter writer)
    {
        try
        {
            var project = await _repo.GetProjectByIdAsync(projectId);
            if (project == null) return NotFound();
            if (!UserAccessHelper.CanAccessProject(User, project))
            {
                return Json(new { success = false, message = "شما مجوز دسترسی به این پروژه را ندارید." });
            }

            var reports = await _repo.GetReportsByProjectIdAsync(projectId);
            var latestReport = reports.OrderByDescending(r => r.GeneratedAtUtc).FirstOrDefault();

            EditorialArticleRecommendation articlePlan;
            var recommended = latestReport?.AiSynthesis?.EditorialCalendar;
            if (recommended != null && articleOrder >= 1 && articleOrder <= recommended.Count)
            {
                articlePlan = recommended[articleOrder - 1];
            }
            else
            {
                articlePlan = new EditorialArticleRecommendation
                {
                    Title = $"راهنمای جامع و کاربردی {project.Industry} در تبریز",
                    TargetKeyword = project.Industry,
                    UserSearchIntent = "تراکنشی و تجاری (Commercial / Transactional)"
                };
            }

            var draft = await writer.GenerateFullArticleAsync(project, articlePlan);
            return Json(new { success = true, draft });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating AI article draft for project {ProjectId}", projectId);
            return Json(new { success = false, message = ex.Message });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcknowledgeAlarm(Guid alarmId, [FromServices] ISeoAlarmEngine alarmEngine)
    {
        try
        {
            var active = await alarmEngine.GetAllActiveAlarmsAsync();
            var alarm = active.FirstOrDefault(a => a.Id == alarmId);
            if (alarm == null)
            {
                return Json(new { success = false, message = "هشدار یافت نشد." });
            }

            var project = await _repo.GetProjectByIdAsync(alarm.ProjectId);
            if (project == null || !UserAccessHelper.CanAccessProject(User, project))
            {
                return Json(new { success = false, message = "شما مجوز تغییر وضعیت این هشدار را ندارید." });
            }

            await alarmEngine.AcknowledgeAlarmAsync(alarmId);
            return Json(new { success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error acknowledging alarm {AlarmId}", alarmId);
            return Json(new { success = false, message = ex.Message });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunSiteCrawl(Guid projectId, [FromServices] ISiteCrawlerService crawler)
    {
        try
        {
            var project = await _repo.GetProjectByIdAsync(projectId);
            if (project == null) return NotFound();

            if (!UserAccessHelper.CanAccessProject(User, project))
            {
                TempData["ErrorMessage"] = "شما مجوز اجرای خزش این پروژه را ندارید.";
                return RedirectToAction(nameof(Index));
            }

            var crawlResult = await crawler.CrawlDomainAsync(project, 20);
            TempData["SuccessMessage"] = $"خزش آنلاین وب‌سایت با موفقیت انجام شد. نمره سلامت آن‌پیج: {crawlResult.OverallHealthScore}/۱۰۰ ({crawlResult.TotalPagesCrawled} صفحه پایش شد).";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running site crawl for project {ProjectId}", projectId);
            TempData["ErrorMessage"] = $"خطا در خزش آنلاین: {ex.Message}";
        }

        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddLocalKeyword(Guid projectId, string keyword, string? city, [FromServices] ILocalRankTrackerService tracker)
    {
        try
        {
            var project = await _repo.GetProjectByIdAsync(projectId);
            if (project == null) return NotFound();
            if (!UserAccessHelper.CanAccessProject(User, project))
            {
                TempData["ErrorMessage"] = "شما مجوز ویرایش کلیدواژه‌های این پروژه را ندارید.";
                return RedirectToAction(nameof(Index));
            }

            if (!string.IsNullOrWhiteSpace(keyword))
            {
                await tracker.AddCustomKeywordAsync(projectId, keyword.Trim(), string.IsNullOrWhiteSpace(city) ? "تبریز" : city.Trim());
                TempData["SuccessMessage"] = $"کلیدواژه محلی «{keyword}» به ردیاب رتبه‌های تبریز افزوده شد.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding local keyword for project {ProjectId}", projectId);
            TempData["ErrorMessage"] = $"خطا در افزودن کلیدواژه محلی: {ex.Message}";
        }

        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleClientPortal(Guid projectId)
    {
        try
        {
            var project = await _repo.GetProjectByIdAsync(projectId);
            if (project == null) return NotFound();

            if (!UserAccessHelper.CanAccessProject(User, project))
            {
                TempData["ErrorMessage"] = "شما مجوز تغییر تنظیمات دسترسی این پروژه را ندارید.";
                return RedirectToAction(nameof(Index));
            }

            project.IsClientPortalEnabled = !project.IsClientPortalEnabled;
            project.UpdatedAtUtc = DateTime.UtcNow;
            await _repo.SaveProjectAsync(project);

            TempData["SuccessMessage"] = project.IsClientPortalEnabled
                ? "دسترسی به پورتال کارفرما با موفقیت فعال گردید."
                : "پورتال کارفرما با موفقیت غیرفعال و دسترسی عمومی به آن مسدود شد.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling client portal for project {ProjectId}", projectId);
            TempData["ErrorMessage"] = $"خطا در تغییر وضعیت پورتال: {ex.Message}";
        }

        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegenerateClientPortalToken(Guid projectId)
    {
        try
        {
            var project = await _repo.GetProjectByIdAsync(projectId);
            if (project == null) return NotFound();

            if (!UserAccessHelper.CanAccessProject(User, project))
            {
                TempData["ErrorMessage"] = "شما مجوز تغییر تنظیمات دسترسی این پروژه را ندارید.";
                return RedirectToAction(nameof(Index));
            }

            project.ClientPortalToken = Guid.NewGuid().ToString("N");
            project.UpdatedAtUtc = DateTime.UtcNow;
            await _repo.SaveProjectAsync(project);

            TempData["SuccessMessage"] = "توکن امنیتی پورتال بازنشانی شد. کلیه لینک‌های ارسالی قبلی باطل شدند.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error regenerating client portal token for project {ProjectId}", projectId);
            TempData["ErrorMessage"] = $"خطا در بازنشانی توکن: {ex.Message}";
        }

        return RedirectToAction(nameof(Details), new { id = projectId });
    }
}
