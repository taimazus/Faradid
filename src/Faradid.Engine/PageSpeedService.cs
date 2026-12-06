using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faradid.Engine;

public sealed class PageSpeedService : IPageSpeedService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<PageSpeedService> _logger;
    private readonly string _cacheDir;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public PageSpeedService(HttpClient http, IConfiguration config, ILogger<PageSpeedService> logger)
    {
        _http = http;
        _config = config;
        _logger = logger;
        _cacheDir = Path.Combine(AppContext.BaseDirectory, "App_Data", "pagespeed");
        if (!Directory.Exists(_cacheDir))
        {
            Directory.CreateDirectory(_cacheDir);
        }
    }

    public async Task<PageSpeedSummary?> AnalyzeDomainAsync(string domain, CancellationToken ct = default)
    {
        var clean = NormalizeDomain(domain);
        if (string.IsNullOrWhiteSpace(clean)) return null;

        var mobile = await FetchStrategyAsync(clean, "mobile", ct);
        var desktop = await FetchStrategyAsync(clean, "desktop", ct);

        var summary = new PageSpeedSummary
        {
            Domain = clean,
            MeasuredAtUtc = DateTime.UtcNow,
            Mobile = mobile,
            Desktop = desktop
        };

        if (mobile.IsLiveData || desktop.IsLiveData)
        {
            try
            {
                var path = GetCachePath(clean);
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(summary, JsonOptions), ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed writing PageSpeed cache for {Domain}", clean);
            }
        }

        return summary;
    }

    public async Task<PageSpeedSummary?> GetCachedAsync(string domain, CancellationToken ct = default)
    {
        var clean = NormalizeDomain(domain);
        if (string.IsNullOrWhiteSpace(clean)) return null;

        var path = GetCachePath(clean);
        if (!File.Exists(path)) return null;

        try
        {
            var json = await File.ReadAllTextAsync(path, ct);
            return JsonSerializer.Deserialize<PageSpeedSummary>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed reading PageSpeed cache for {Domain}", clean);
            return null;
        }
    }

    private async Task<PageSpeedMetrics> FetchStrategyAsync(string domain, string strategy, CancellationToken ct)
    {
        try
        {
            var targetUrl = Uri.EscapeDataString($"https://{domain}/");
            var apiKey = _config["GoogleSearchConsole:PageSpeedApiKey"] ?? _config["Google:PageSpeedApiKey"];
            var requestUrl = $"https://www.googleapis.com/pagespeedonline/v5/runPagespeed?url={targetUrl}&strategy={strategy}&category=performance";
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                requestUrl += $"&key={Uri.EscapeDataString(apiKey.Trim())}";
            }

            using var resp = await _http.GetAsync(requestUrl, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("PageSpeed API ({Strategy}) for {Domain} returned HTTP {Status}", strategy, domain, resp.StatusCode);
                return new PageSpeedMetrics
                {
                    Strategy = strategy,
                    IsLiveData = false,
                    ErrorMessage = $"خطای PageSpeed API (HTTP {(int)resp.StatusCode})"
                };
            }

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("lighthouseResult", out var lr))
            {
                return new PageSpeedMetrics
                {
                    Strategy = strategy,
                    IsLiveData = false,
                    ErrorMessage = "ساختار پاسخ Lighthouse در خروجی یافت نشد."
                };
            }

            int score = 0;
            if (lr.TryGetProperty("categories", out var cats) &&
                cats.TryGetProperty("performance", out var perf) &&
                perf.TryGetProperty("score", out var sVal) &&
                sVal.TryGetDouble(out var dScore))
            {
                score = (int)Math.Round(dScore * 100.0);
            }

            double lcpSec = 0, cls = 0, fcpSec = 0, ttfbMs = 0;
            if (lr.TryGetProperty("audits", out var audits))
            {
                lcpSec = Math.Round(ReadNumericAudit(audits, "largest-contentful-paint") / 1000.0, 2);
                cls = Math.Round(ReadNumericAudit(audits, "cumulative-layout-shift"), 3);
                fcpSec = Math.Round(ReadNumericAudit(audits, "first-contentful-paint") / 1000.0, 2);
                ttfbMs = Math.Round(ReadNumericAudit(audits, "server-response-time"), 1);
            }

            return new PageSpeedMetrics
            {
                Strategy = strategy,
                PerformanceScore = Math.Clamp(score, 0, 100),
                LcpSeconds = lcpSec,
                Cls = cls,
                FcpSeconds = fcpSec,
                TtfbMs = ttfbMs,
                IsLiveData = true
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PageSpeed API ({Strategy}) failed for {Domain}", strategy, domain);
            return new PageSpeedMetrics
            {
                Strategy = strategy,
                IsLiveData = false,
                ErrorMessage = $"خطای ارتباط با PageSpeed Insights: {ex.Message}"
            };
        }
    }

    private static double ReadNumericAudit(JsonElement audits, string key)
    {
        if (audits.TryGetProperty(key, out var item) &&
            item.TryGetProperty("numericValue", out var val) &&
            val.TryGetDouble(out var d))
        {
            return d;
        }
        return 0;
    }

    private string GetCachePath(string domain)
    {
        var safe = domain;
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            safe = safe.Replace(ch, '_');
        }
        return Path.Combine(_cacheDir, $"{safe}.json");
    }

    private static string NormalizeDomain(string raw)
    {
        var clean = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (clean.StartsWith("sc-domain:")) clean = clean["sc-domain:".Length..];
        clean = clean.Replace("https://", "").Replace("http://", "").TrimEnd('/');
        if (clean.StartsWith("www.")) clean = clean[4..];
        var slash = clean.IndexOf('/');
        return slash >= 0 ? clean[..slash] : clean;
    }
}
