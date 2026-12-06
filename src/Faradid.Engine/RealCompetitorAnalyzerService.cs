using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Faradid.Core.Enums;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;
using Microsoft.Extensions.Logging;

namespace Faradid.Engine;

public sealed class RealCompetitorAnalyzerService : ICompetitorAnalyzerService
{
    private readonly HttpClient _http;
    private readonly ILogger<RealCompetitorAnalyzerService> _logger;

    public RealCompetitorAnalyzerService(HttpClient http, ILogger<RealCompetitorAnalyzerService> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<List<CompetitorProfile>> AnalyzeCompetitorsAsync(ProjectProfile project, CancellationToken ct = default)
    {
        var domains = CollectTargetDomains(project);
        var results = new List<CompetitorProfile>();

        foreach (var dom in domains.Take(5))
        {
            results.Add(await AnalyzeSingleDomainAsync(project.Id, dom, ct));
        }

        return results;
    }

    private static List<string> CollectTargetDomains(ProjectProfile project)
    {
        var own = NormalizeDomain(project.Domain);
        var unique = new List<string>();

        void TryAdd(string raw)
        {
            var dom = NormalizeDomain(raw);
            if (!IsAllowedPublicDomain(dom) || dom.Equals(own, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (!unique.Contains(dom, StringComparer.OrdinalIgnoreCase))
            {
                unique.Add(dom);
            }
        }

        if (project.CompetitorDomains != null)
        {
            foreach (var d in project.CompetitorDomains) TryAdd(d);
        }

        if (!string.IsNullOrWhiteSpace(project.Notes))
        {
            var matches = Regex.Matches(project.Notes, @"\b([a-zA-Z0-9-]+\.(?:com|ir|net|org|co|io))\b", RegexOptions.IgnoreCase);
            foreach (Match m in matches) TryAdd(m.Groups[1].Value);
        }

        return unique;
    }

    private async Task<CompetitorProfile> AnalyzeSingleDomainAsync(Guid projectId, string dom, CancellationToken ct)
    {
        var profile = new CompetitorProfile
        {
            ProjectId = projectId,
            Name = dom,
            Domain = dom,
            ThreatLevel = ThreatLevel.Moderate
        };

        var sw = Stopwatch.StartNew();
        try
        {
            HttpResponseMessage? resp = null;
            bool usedHttps = true;
            try
            {
                resp = await _http.GetAsync($"https://{dom}/", ct);
            }
            catch (HttpRequestException)
            {
                usedHttps = false;
                resp = await _http.GetAsync($"http://{dom}/", ct);
            }
            sw.Stop();

            using (resp)
            {
                profile.ResponseTimeMs = sw.ElapsedMilliseconds;
                profile.HasHttps = usedHttps || resp.RequestMessage?.RequestUri?.Scheme == Uri.UriSchemeHttps;

                if (!resp.IsSuccessStatusCode)
                {
                    profile.IsLiveMeasured = true;
                    profile.TechnicalScore = 35;
                    profile.DomainAuthority = 35;
                    profile.Weaknesses = $"کد وضعیت غیرموفق HTTP {(int)resp.StatusCode} در صفحه اصلی.";
                    profile.Strengths = "دامنه ثبت‌شده توسط کاربر";
                    return profile;
                }

                var html = await resp.Content.ReadAsStringAsync(ct);
                var titleMatch = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                var descMatch = Regex.Match(html, @"<meta[^>]+name=[""']description[""'][^>]+content=[""']([^""']*)[""']", RegexOptions.IgnoreCase);
                bool hasH1 = Regex.IsMatch(html, @"<h1\b[^>]*>.*?</h1>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                bool hasCanonical = Regex.IsMatch(html, @"rel=[""']canonical[""']", RegexOptions.IgnoreCase);
                bool hasSchema = html.Contains("application/ld+json", StringComparison.OrdinalIgnoreCase);

                profile.PageTitle = titleMatch.Success
                    ? Regex.Replace(WebUtility.HtmlDecode(titleMatch.Groups[1].Value), @"\s+", " ").Trim()
                    : string.Empty;
                profile.HasSchema = hasSchema;
                profile.IsLiveMeasured = true;

                int score = 40;
                var strengths = new List<string>();
                var weaknesses = new List<string>();

                if (profile.HasHttps) { score += 12; strengths.Add("استقرار HTTPS"); } else weaknesses.Add("فقدان HTTPS پیش‌فرض");
                if (!string.IsNullOrWhiteSpace(profile.PageTitle)) { score += 12; strengths.Add("تگ Title بهینه"); } else weaknesses.Add("نبود تگ Title");
                if (descMatch.Success) { score += 10; strengths.Add("توضیحات متا فعال"); } else weaknesses.Add("نبود Meta Description");
                if (hasH1) { score += 10; strengths.Add("ساختار هدینگ H1"); } else weaknesses.Add("فقدان هدینگ H1");
                if (hasCanonical) { score += 8; } else weaknesses.Add("نبود تگ Canonical");
                if (hasSchema) { score += 8; strengths.Add("اسکیما JSON-LD"); } else weaknesses.Add("فقدان داده‌های ساختاریافته Schema");

                if (sw.ElapsedMilliseconds > 2500) { score -= 12; weaknesses.Add($"زمان پاسخ کند ({sw.ElapsedMilliseconds}ms)"); }
                else { strengths.Add($"پاسخ سریع ({sw.ElapsedMilliseconds}ms)"); }

                profile.TechnicalScore = Math.Clamp(score, 20, 98);
                profile.DomainAuthority = profile.TechnicalScore.Value;
                profile.Strengths = strengths.Count > 0 ? string.Join("، ", strengths) : "حضور آنلاین";
                profile.Weaknesses = weaknesses.Count > 0 ? string.Join("، ", weaknesses) : "ساختار فنی مناسب";
                profile.ThreatLevel = profile.TechnicalScore >= 80 ? ThreatLevel.High : ThreatLevel.Moderate;
                return profile;
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "Live competitor crawl failed for {Domain}", dom);
            profile.IsLiveMeasured = false;
            profile.TechnicalScore = 50;
            profile.Weaknesses = $"عدم دسترسی خزشگر زنده به دامنه رقیب ({ex.Message}).";
            profile.Strengths = "دامنه ثبت‌شده برای پایش دستی";
            return profile;
        }
    }

    private static bool IsAllowedPublicDomain(string dom)
    {
        if (string.IsNullOrWhiteSpace(dom) || !dom.Contains('.')) return false;
        var hostOnly = dom.Split(':')[0];
        if (IPAddress.TryParse(hostOnly, out _)) return false;
        if (hostOnly.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            hostOnly.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            hostOnly.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            hostOnly.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            hostOnly.EndsWith(".lan", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return Regex.IsMatch(hostOnly, @"^[a-z0-9-]+(\.[a-z0-9-]+)+$", RegexOptions.IgnoreCase);
    }

    private static string NormalizeDomain(string? raw)
    {
        var d = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (d.StartsWith("sc-domain:")) d = d["sc-domain:".Length..];
        d = d.Replace("https://", "").Replace("http://", "").TrimEnd('/');
        if (d.StartsWith("www.")) d = d[4..];
        var slash = d.IndexOf('/');
        return slash >= 0 ? d[..slash] : d;
    }
}
