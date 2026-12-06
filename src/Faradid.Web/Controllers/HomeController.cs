using System;
using System.Linq;
using System.Threading.Tasks;
using Faradid.Core.Interfaces;
using Faradid.Web.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Faradid.Web.Controllers;

public sealed class HomeController : Controller
{
    private readonly IProjectRepository _repo;

    public HomeController(IProjectRepository repo)
    {
        _repo = repo;
    }

    public async Task<IActionResult> Index([FromServices] ISeoAlarmEngine? alarmEngine)
    {
        // Intercept incoming SSO authorization codes redirected to site root
        if (Request.Query.ContainsKey("code"))
        {
            var code = Request.Query["code"].ToString();
            var state = Request.Query["state"].ToString();
            var error = Request.Query["error"].ToString();
            return RedirectToAction("SsoCallback", "Account", new { code, state, error });
        }

        if (User.Identity?.IsAuthenticated != true)
        {
            return RedirectToAction("Login", "Account");
        }

        var allProjects = await _repo.GetAllProjectsAsync();
        var userProjects = UserAccessHelper.FilterProjects(User, allProjects);

        ViewBag.TotalProjects = allProjects.Count;
        ViewBag.UserProjectsCount = userProjects.Count;
        ViewBag.IsAdmin = UserAccessHelper.IsAdmin(User);
        var allowedProjectIds = userProjects.Select(p => p.Id).ToHashSet();
        var allAlarms = alarmEngine != null ? await alarmEngine.GetAllActiveAlarmsAsync() : Array.Empty<Faradid.Core.Models.SeoAlertLog>();
        var activeAlarms = UserAccessHelper.IsAdmin(User)
            ? allAlarms
            : allAlarms.Where(a => allowedProjectIds.Contains(a.ProjectId)).ToList();
        ViewBag.ActiveAlarms = activeAlarms;
        ViewBag.ActiveAlarmsCount = activeAlarms.Count;

        int liveReportsCount = 0;
        double healthSum = 0;
        int healthCount = 0;
        foreach (var proj in userProjects)
        {
            var reports = await _repo.GetReportsByProjectIdAsync(proj.Id);
            var latest = reports.FirstOrDefault();
            if (latest != null)
            {
                if (latest.CurrentPeriod.IsLiveData) liveReportsCount++;
                var score = latest.CrawlResult?.OverallHealthScore ?? latest.CodeAudit?.TechnicalHealthScore;
                if (score.HasValue && score.Value > 0)
                {
                    healthSum += score.Value;
                    healthCount++;
                }
            }
        }
        ViewBag.LiveReportsCount = liveReportsCount;
        ViewBag.AvgHealthScore = healthCount > 0 ? (int)Math.Round(healthSum / healthCount) : 0;

        return View(userProjects);
    }

    public IActionResult About()
    {
        return View();
    }
}
