using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Faradid.Core.Enums;
using Faradid.Core.Helpers;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;

namespace Faradid.Engine;

public sealed class HtmlReportExporter : IReportExporter
{
    public async Task<string> ExportHtmlAsync(FaradidMasterReport report, string destinationPath, CancellationToken ct = default)
    {
        var html = GenerateHtmlContent(report);
        string targetFile;

        try
        {
            if (Directory.Exists(destinationPath))
            {
                var fileName = $"Faradid-Report-{report.Project.Domain.Replace(".", "-")}-{DateTime.UtcNow:yyyyMMdd-HHmm}.html";
                targetFile = Path.Combine(destinationPath, fileName);
            }
            else
            {
                if (Path.HasExtension(destinationPath))
                {
                    targetFile = destinationPath;
                }
                else
                {
                    var fileName = $"Faradid-Report-{report.Project.Domain.Replace(".", "-")}-{DateTime.UtcNow:yyyyMMdd-HHmm}.html";
                    targetFile = Path.Combine(destinationPath, fileName);
                }

                var dir = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }

            await File.WriteAllTextAsync(targetFile, html, Encoding.UTF8, ct);
            return targetFile;
        }
        catch (Exception)
        {
            var fallbackDir = Path.Combine(AppContext.BaseDirectory, "App_Data", "exports", report.Project.Domain);
            if (!Directory.Exists(fallbackDir))
            {
                Directory.CreateDirectory(fallbackDir);
            }
            var safeFile = Path.Combine(fallbackDir, $"Faradid-Report-{report.Project.Domain.Replace(".", "-")}-{DateTime.UtcNow:yyyyMMdd-HHmm}.html");
            await File.WriteAllTextAsync(safeFile, html, Encoding.UTF8, ct);
            return safeFile;
        }
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
    private static string F1(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
    private static string F2(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    public static string GenerateHtmlContent(FaradidMasterReport report)
    {
        var p = report.Project;
        var gsc = report.CurrentPeriod;
        var comp = report.Comparative;
        var audit = report.CodeAudit;
        var crawl = report.CrawlResult;
        var localRanks = report.LocalRanks;
        var competitors = report.Competitors;
        var ai = report.AiSynthesis;

        var genAt = report.GeneratedAtUtc == DateTime.MinValue ? DateTime.UtcNow : report.GeneratedAtUtc;
        var issueDate = PersianDateHelper.ToPersianDateString(genAt);
        var persianYear = PersianDateHelper.GetPersianYear(genAt);
        var seasonName = PersianDateHelper.GetSeasonName(genAt);
        var domainRef = p.Domain.Split('.')[0].ToUpperInvariant();
        var refNo = $"SES-TR-{PersianDateHelper.ToPersianYearMonthCode(genAt)}-{(Math.Abs(p.Id.GetHashCode()) % 90 + 10)}";

        bool hasGsc = gsc.IsLiveData || gsc.TotalImpressions > 0 || gsc.TotalClicks > 0;
        var periodRange = ReportPresentationHelper.FormatPeriodRange(gsc);
        var projectAge = PersianDateHelper.GetProjectAgeSummary(p.CreatedAtUtc, genAt);
        var trendBuckets = ReportPresentationHelper.BuildTrafficTrendBuckets(gsc);
        var deviceSummary = ReportPresentationHelper.BuildDeviceSummary(gsc);

        int healthScore = crawl?.OverallHealthScore ?? audit?.TechnicalHealthScore ?? 0;
        int crawledCount = crawl?.TotalPagesCrawled ?? 0;
        int brokenCount = crawl?.BrokenLinksCount ?? 0;
        string avgTtfb = crawl != null && crawl.AverageResponseTimeMs > 0 ? $"{crawl.AverageResponseTimeMs:0}ms" : "—";
        int top10Count = gsc.TopQueries.Count(q => q.Position > 0 && q.Position <= 10);

        var irnMetric = gsc.CountryBreakdown.FirstOrDefault(c => c.Key.Equals("IRN", StringComparison.OrdinalIgnoreCase));
        var deuMetric = gsc.CountryBreakdown.FirstOrDefault(c => c.Key.Equals("DEU", StringComparison.OrdinalIgnoreCase));

        var m1 = PersianDateHelper.AddPersianMonths(genAt, 0);
        var m2 = PersianDateHelper.AddPersianMonths(genAt, 1);
        var m3 = PersianDateHelper.AddPersianMonths(genAt, 2);

        string gscBadge = gsc.IsLiveData
            ? $"داده واقعی سرچ کنسول گوگل ({E(gsc.ResolvedPropertyUrl ?? p.Domain)})"
            : "در انتظار اتصال سرچ کنسول (پایش خزش واقعی سایت)";

        string impDeltaLabel = hasGsc && comp.ImpressionsDelta.PreviousValue > 0
            ? $"{(comp.ImpressionsDelta.PercentageDelta >= 0 ? "+" : "")}{F1(comp.ImpressionsDelta.PercentageDelta)}٪ نسبت به دوره قبل"
            : (hasGsc ? $"بازه: {periodRange}" : "بدون آمار ساختگی — در انتظار GSC");

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"fa\" dir=\"rtl\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\">");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">");
        sb.AppendLine($"  <title>کارنامه راهبردی سئو و سند رسمی ۱۴ صفحه‌ای {E(p.Name)} ({E(p.Domain)})</title>");
        sb.AppendLine("  <link rel=\"stylesheet\" href=\"https://cdn.jsdelivr.net/gh/rastikerdar/vazirmatn@v33.003/Vazirmatn-font-face.css\">");
        sb.AppendLine("  <style>");
        sb.AppendLine(@"
            * { box-sizing: border-box; font-family: 'Vazirmatn', -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; }
            body { background: #080e1a; color: #0f172a; margin: 0; padding: 20px 0; direction: rtl; text-align: right; }
            .a4-dossier-wrapper { max-width: 100%; margin: 0 auto; }
            .a4-sheet {
                width: 210mm;
                min-height: 297mm;
                background: #ffffff;
                color: #0f172a;
                margin: 25px auto;
                padding: 15mm 18mm 12mm 18mm;
                box-shadow: 0 15px 45px rgba(0, 0, 0, 0.5);
                border-radius: 4px;
                position: relative;
                box-sizing: border-box;
                display: flex;
                flex-direction: column;
                justify-content: space-between;
                font-size: 13px;
                line-height: 1.75;
            }
            .a4-top-meta {
                background: #0f2b5c;
                color: #ffffff;
                padding: 7px 14px;
                border-radius: 6px;
                font-size: 11px;
                display: flex;
                justify-content: space-between;
                align-items: center;
                margin-bottom: 14px;
            }
            .a4-header-ribbon {
                background: linear-gradient(90deg, #0f172a 0%, #1e3a8a 100%);
                color: #ffffff;
                padding: 8px 14px;
                border-radius: 6px;
                font-size: 11.5px;
                display: flex;
                justify-content: space-between;
                align-items: center;
                margin-bottom: 16px;
                border-bottom: 2px solid #38bdf8;
            }
            .a4-footer {
                border-top: 1px solid #e2e8f0;
                padding-top: 8px;
                margin-top: auto;
                font-size: 10px;
                color: #64748b;
                display: flex;
                justify-content: space-between;
                align-items: center;
            }
            .a4-card-grid {
                display: grid;
                grid-template-columns: repeat(4, 1fr);
                gap: 10px;
                margin-bottom: 14px;
            }
            .a4-kpi-card {
                background: #ffffff;
                border: 1px solid #e2e8f0;
                border-radius: 8px;
                padding: 10px 8px;
                text-align: center;
                box-shadow: 0 2px 6px rgba(0,0,0,0.03);
                position: relative;
                overflow: hidden;
            }
            .a4-kpi-card::before { content: ''; position: absolute; top: 0; left: 0; right: 0; height: 4px; }
            .a4-kpi-cyan::before { background: #0284c7; }
            .a4-kpi-green::before { background: #16a34a; }
            .a4-kpi-purple::before { background: #8b5cf6; }
            .a4-kpi-orange::before { background: #f59e0b; }
            .a4-kpi-value { font-size: 22px; font-weight: 900; color: #0f172a; line-height: 1.2; margin-bottom: 2px; }
            .a4-kpi-label { font-size: 10.5px; font-weight: 700; color: #475569; margin-bottom: 2px; }
            .a4-kpi-sub { font-size: 9.5px; color: #0284c7; font-weight: 600; }
            .a4-section-head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 10px; }
            .a4-section-title { font-size: 14.5px; font-weight: 800; color: #0f172a; margin: 0; }
            .a4-pill { background: #f0fdf4; color: #16a34a; border: 1px solid #bbf7d0; font-size: 10.5px; font-weight: 700; padding: 2px 8px; border-radius: 12px; }
            .a4-pill-blue { background: #e0f2fe; color: #0284c7; border-color: #bae6fd; }
            .a4-pill-orange { background: #fffbeb; color: #d97706; border-color: #fde68a; }
            .a4-table { width: 100%; border-collapse: collapse; font-size: 11px; margin-bottom: 12px; }
            .a4-table th { background: #0f172a; color: #ffffff; font-weight: 700; padding: 6px 8px; text-align: right; border: 1px solid #0f172a; }
            .a4-table td { padding: 6px 8px; border: 1px solid #e2e8f0; color: #1e293b; background: #ffffff; }
            .a4-table tr:nth-child(even) td { background: #f8fafc; }
            .a4-callout { background: #f0fdf4; border: 1px solid #86efac; border-radius: 6px; padding: 8px 12px; font-size: 11px; color: #166534; line-height: 1.75; margin-top: 8px; }
            .a4-callout-blue { background: #eff6ff; border-color: #93c5fd; color: #1e40af; }
            .a4-callout-amber { background: #fffbeb; border-color: #fcd34d; color: #92400e; }
            .a4-stamp {
                width: 145px; height: 145px; border: 3px double #dc2626; border-radius: 50%; color: #dc2626;
                display: flex; flex-direction: column; justify-content: center; align-items: center; text-align: center;
                padding: 8px; margin: 0 auto; transform: rotate(-7deg); position: relative; user-select: none;
                box-shadow: inset 0 0 0 2px rgba(220, 38, 38, 0.15);
            }
            .a4-stamp::before { content: ''; position: absolute; width: 125px; height: 125px; border: 1px dashed rgba(220, 38, 38, 0.5); border-radius: 50%; }
            .a4-stamp-title { font-size: 9px; font-weight: 900; }
            .a4-stamp-sub { font-size: 10px; font-weight: 800; margin: 2px 0; padding: 2px 4px; border-top: 1px solid rgba(220, 38, 38, 0.4); border-bottom: 1px solid rgba(220, 38, 38, 0.4); }
            .a4-stamp-date { font-size: 8.5px; font-weight: 700; }
            .print-btn-bar { max-width: 210mm; margin: 15px auto; text-align: left; }
            .btn-print { background: #dc2626; color: white; border: none; padding: 10px 24px; border-radius: 6px; font-weight: bold; cursor: pointer; font-size: 13px; }
            @media print {
                body, html { background: #ffffff !important; margin: 0 !important; padding: 0 !important; -webkit-print-color-adjust: exact !important; print-color-adjust: exact !important; }
                .print-btn-bar { display: none !important; }
                .a4-sheet { margin: 0 !important; width: 210mm !important; height: 297mm !important; max-height: 297mm !important; box-shadow: none !important; border-radius: 0 !important; padding: 14mm 16mm 12mm 16mm !important; page-break-after: always !important; break-after: page !important; overflow: hidden !important; }
            }
        ");
        sb.AppendLine("  </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");

        sb.AppendLine("  <div class=\"print-btn-bar\">");
        sb.AppendLine("    <button onclick=\"window.print()\" class=\"btn-print\">🖨️ چاپ سند رسمی ۱۴ صفحه‌ای / ذخیره به PDF</button>");
        sb.AppendLine("  </div>");

        sb.AppendLine("  <div class=\"a4-dossier-wrapper\">");

        // ================= PAGE 1 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine("        <div class=\"a4-top-meta\">");
        sb.AppendLine($"          <div>شماره عطف: <strong>{E(refNo)}</strong></div>");
        sb.AppendLine($"          <div>تاریخ صدور: <strong>{E(issueDate)}</strong></div>");
        sb.AppendLine($"          <div>منبع داده: <strong>{gscBadge}</strong></div>");
        sb.AppendLine("          <div>طبقه‌بندی: <strong>رسمی • محرمانه تجاری</strong></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div style=\"display: flex; justify-content: space-between; align-items: center; padding-bottom: 12px; margin-bottom: 12px; border-bottom: 1px solid #e2e8f0;\">");
        sb.AppendLine("          <div>");
        sb.AppendLine("            <div style=\"font-size: 15px; font-weight: bold; color: #0f172a;\">شرکت راهکار الکترونیک سهند <span style=\"font-size: 11px; color: #64748b; font-weight: normal;\">(مسئولیت محدود • ثبت ۳۲۹۹۵)</span></div>");
        sb.AppendLine("            <div style=\"font-size: 10px; color: #64748b;\">واحد مهندسی نرم‌افزار، زیرساخت فناوری اطلاعات و سئوی تخصصی سازمانی (IRRES)</div>");
        sb.AppendLine("          </div>");
        sb.AppendLine("          <div style=\"text-align: left; padding: 6px 12px; background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 6px;\">");
        sb.AppendLine("            <div style=\"font-size: 10px; font-weight: bold; color: #0284c7;\">مرکز خدمات و پرتال رسمی:</div>");
        sb.AppendLine($"            <div style=\"font-size: 13px; font-weight: bold; color: #0f172a;\">{E(p.ClientName)}</div>");
        sb.AppendLine("          </div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div style=\"text-align: center; margin: 14px 0;\">");
        sb.AppendLine($"          <span class=\"a4-pill a4-pill-blue\" style=\"display: inline-block; margin-bottom: 8px;\">گزارش مستند رسمی سال {persianYear} • {gscBadge}</span>");
        sb.AppendLine($"          <h1 style=\"font-size: 20px; font-weight: 900; color: #0f172a; margin: 6px 0 10px 0; line-height: 1.5;\">گزارش جامع عملکرد فنی، بهینه‌سازی سئو (SEO)<br>و تحلیل شفاف وضعیت وب‌سایت {E(p.Name)}</h1>");
        sb.AppendLine($"          <p style=\"font-size: 11.5px; color: #475569; line-height: 1.85; max-width: 92%; margin: 0 auto; text-align: justify;\">{E(ai.ExecutiveSummary).Replace("\n", "<br>")}</p>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; padding: 10px; background: #f0fdf4; border: 1px solid #bbf7d0; border-radius: 6px; font-size: 11px; margin-bottom: 14px;\">");
        sb.AppendLine($"          <div><strong style=\"color: #166534;\">دامنه تحت پوشش:</strong><br><span style=\"font-family: monospace; color: #0284c7; font-weight: bold;\">https://{E(p.Domain)}</span></div>");
        sb.AppendLine($"          <div><strong style=\"color: #166534;\">سابقه ثبت پروژه:</strong><br>{E(projectAge)}</div>");
        sb.AppendLine($"          <div><strong style=\"color: #166534;\">بازه گزارش سرچ کنسول:</strong><br>{E(periodRange)}</div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div class=\"a4-card-grid\">");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-cyan\"><div class=\"a4-kpi-value\">{(hasGsc ? gsc.TotalImpressions.ToString("N0") : "—")}</div><div class=\"a4-kpi-label\">نمایش واقعی در گوگل</div><div class=\"a4-kpi-sub\">{E(impDeltaLabel)}</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-green\"><div class=\"a4-kpi-value\">{(hasGsc ? gsc.TotalClicks.ToString("N0") : "—")}</div><div class=\"a4-kpi-label\">کلیک طبیعی ارگانیک</div><div class=\"a4-kpi-sub\">{(hasGsc ? $"CTR میانگین {gsc.AverageCtr * 100:0.00}٪" : "نیازمند اتصال GSC / CSV")}</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-purple\"><div class=\"a4-kpi-value\">{(hasGsc && gsc.AveragePosition > 0 ? gsc.AveragePosition.ToString("0.0") : "—")}</div><div class=\"a4-kpi-label\">میانگین رتبه در گوگل</div><div class=\"a4-kpi-sub\">{(hasGsc ? $"{top10Count} کوئری در صفحه اول" : "پس از اتصال سرچ کنسول")}</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-orange\"><div class=\"a4-kpi-value\">{(healthScore > 0 ? $"{healthScore}/100" : "—")}</div><div class=\"a4-kpi-label\">سلامت فنی و خزش</div><div class=\"a4-kpi-sub\">{crawledCount} صفحه پایش‌شده • {brokenCount} خطا</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        sb.AppendLine("          <tbody>");
        sb.AppendLine("            <tr><td style=\"width: 20%; background: #f8fafc; font-weight: bold;\">مدیر عامل شرکت سهند:</td><td style=\"width: 30%;\">مهندس احد اسمعیل‌زاده</td><td style=\"width: 20%; background: #f8fafc; font-weight: bold;\">مدیر فنی و پروژه‌ها:</td><td style=\"width: 30%;\">مهندس احد قاسمی</td></tr>");
        sb.AppendLine("            <tr><td style=\"background: #f8fafc; font-weight: bold;\">کارشناس ارشد سئو و داده:</td><td style=\"color: #0284c7; font-weight: bold;\">سرکار خانم مهندس سلوا نصرتی</td><td style=\"background: #f8fafc; font-weight: bold;\">تلفن دفتر مرکزی:</td><td style=\"font-family: monospace; font-weight: bold;\">۰۴۱-۳۳۳۶۰۸۵۲</td></tr>");
        sb.AppendLine("            <tr><td style=\"background: #f8fafc; font-weight: bold;\">همراه مدیریت و پروژه‌ها:</td><td style=\"font-family: monospace; color: #0284c7; font-weight: bold;\">۰۹۳۶۷۷۶۴۱۴۶</td><td style=\"background: #f8fafc; font-weight: bold;\">پرتال رسمی و پشتیبانی:</td><td style=\"font-family: monospace;\">https://irres.ir</td></tr>");
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine("      </div>");
        sb.AppendLine("      <div class=\"a4-footer\">");
        sb.AppendLine("        <div><strong>نشانی دفتر مرکزی:</strong> تبریز، بلوار آزادی (از سمت آبرسان)، نرسیده به چهارراه مارالان، کنارگذر، جنب کبابی راشدی، طبقه اول</div>");
        sb.AppendLine($"        <div>کد سند: <strong>IRRES-{E(domainRef)}-{PersianDateHelper.ToPersianYearMonthCode(genAt)}</strong></div>");
        sb.AppendLine("      </div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 2 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۱: تحلیل روند ترافیک واقعی ({E(periodRange)}) و توزیع دستگاه‌ها</div></div>");
        sb.AppendLine($"        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">روند نمایش (Impressions) و کلیک ارگانیک در بازه ثبت‌شده</h3><span class=\"a4-pill a4-pill-blue\">{(gsc.IsLiveData ? "داده‌های رسمی Google API" : "در انتظار داده‌های GSC")}</span></div>");
        if (trendBuckets.Count > 0)
        {
            sb.AppendLine("        <div style=\"background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 6px; padding: 14px; margin-bottom: 12px;\">");
            sb.AppendLine($"          <div style=\"display: flex; justify-content: space-between; margin-bottom: 8px; font-size: 11px;\"><span style=\"background: #3b82f6; color: white; padding: 2px 8px; border-radius: 4px;\">بازه: {E(periodRange)}</span><span style=\"background: #0f172a; color: white; padding: 2px 8px; border-radius: 4px;\">جمع نمایش: {gsc.TotalImpressions:N0} | کلیک: {gsc.TotalClicks:N0}</span></div>");
            sb.AppendLine("          <div style=\"display: flex; justify-content: space-between; align-items: flex-end; text-align: center; height: 155px; border-bottom: 2px solid #cbd5e1; padding-bottom: 4px;\">");
            foreach (var b in trendBuckets)
            {
                var barColor = b.IsDip ? "#ef4444" : (b.IsHighlight ? "#10b981" : "#3b82f6");
                var textColor = b.IsDip ? "#ef4444" : (b.IsHighlight ? "#16a34a" : "#0284c7");
                sb.AppendLine($"            <div style=\"flex:1; min-width:0;\"><div style=\"font-size:10.5px;font-weight:bold;color:{textColor};\">{b.Impressions:N0}</div><div style=\"height:{b.BarHeightPx}px;background:{barColor};margin:4px 6px;border-radius:3px 3px 0 0;\"></div><div style=\"font-size:9.5px;font-weight:bold;color:#0f172a;\">{E(b.Label)}</div><div style=\"font-size:8.5px;color:#64748b;\">{E(b.SubLabel)}</div></div>");
            }
            sb.AppendLine("          </div>");
            sb.AppendLine("        </div>");
        }
        else
        {
            sb.AppendLine($"        <div class=\"a4-callout a4-callout-amber\" style=\"margin-bottom:12px;\"><strong>داده‌های روند سرچ کنسول هنوز دریافت نشده است:</strong> برای دامنه <strong>{E(p.Domain)}</strong> هنوز دسترسی سرویس‌اکانت در Google Search Console فعال نشده یا فایل CSV بارگذاری نگردیده است. پس از اتصال، نمودار دقیق بازه فعال سایت نمایش داده خواهد شد و هیچ تاریخچه جعلی درج نمی‌شود.</div>");
        }
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: 1fr 1.5fr; gap: 12px; margin-bottom: 12px;\">");
        if (deviceSummary.HasData)
        {
            sb.AppendLine($"          <div style=\"background: #ffffff; border: 1px solid #e2e8f0; border-radius: 6px; padding: 12px;\"><div style=\"font-weight: bold; font-size: 12px; margin-bottom: 6px;\">توزیع ترافیک بر حسب دستگاه:</div><ul style=\"list-style: none; padding: 0; margin: 0; font-size: 11px; line-height: 2;\"><li>📱 <strong>موبایل:</strong> <span style=\"color:#0284c7; font-weight:bold;\">{F1(deviceSummary.MobilePercent)}٪</span> ({deviceSummary.MobileImpressions:N0} نمایش • {deviceSummary.MobileClicks:N0} کلیک)</li><li>💻 <strong>دسکتاپ:</strong> {F1(deviceSummary.DesktopPercent)}٪ ({deviceSummary.DesktopImpressions:N0} نمایش)</li><li>📟 <strong>تبلت:</strong> {F1(deviceSummary.TabletPercent)}٪ ({deviceSummary.TabletImpressions:N0} نمایش)</li></ul></div>");
        }
        else
        {
            sb.AppendLine("          <div style=\"background: #ffffff; border: 1px solid #e2e8f0; border-radius: 6px; padding: 12px;\"><div style=\"font-weight: bold; font-size: 12px; margin-bottom: 6px;\">توزیع ترافیک بر حسب دستگاه:</div><p style=\"font-size: 11px; color: #64748b; margin: 0;\">تفکیک دستگاه (موبایل/دسکتاپ) پس از اتصال به Google Search Console یا آپلود CSV ثبت می‌شود.</p></div>");
        }
        sb.AppendLine($"          <div style=\"background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 6px; padding: 12px;\"><div style=\"font-weight: bold; font-size: 12px; margin-bottom: 6px;\">تحلیل رفتار جستجوگران در صنف {E(p.Industry)}:</div><p style=\"font-size: 11px; color: #475569; line-height: 1.8; margin: 0;\">{(deviceSummary.HasData ? $"در دوره بررسی‌شده سهم کاربران موبایل {F1(deviceSummary.MobilePercent)}٪ بوده است. بهینه‌سازی سرعت موبایل و مسیر تبدیل مستقیم، اولویت کلیدی افزایش فروش در {E(p.Name)} است." : $"پایش رفتار جستجوگران برای وب‌سایت {E(p.Domain)} با تمرکز بر سرعت موبایل و تجربه کاربری در حال انجام است.")}</p></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine($"        <div class=\"a4-callout\"><strong>وضعیت مقایسه دوره‌ای ({E(periodRange)}):</strong> {(hasGsc ? $"مجموع {gsc.TotalImpressions:N0} نمایش و {gsc.TotalClicks:N0} کلیک ارگانیک با میانگین نرخ کلیک {F2(gsc.AverageCtr * 100)}٪ ثبت شده است." : "این پروژه در وضعیت اولیه پایش است؛ با اتصال سرچ کنسول، مقایسه دوره‌ای به صورت خودکار تکمیل می‌شود.")}</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۲ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 3 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۲: ماتریس رتبه‌بندی کلمات کلیدی و کوئری‌های سرچ کنسول</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">نردبان رتبه‌بندی کلمات کلیدی و صفحات شناسایی‌شده</h3><span class=\"a4-pill a4-pill-blue\">داده‌های واقعی پروژه</span></div>");
        sb.AppendLine("        <div style=\"background: #ffffff; border: 1px solid #e2e8f0; border-radius: 6px; padding: 12px; margin-bottom: 12px; font-size: 11px;\">");
        if (gsc.TopQueries.Count > 0)
        {
            foreach (var q in gsc.TopQueries.Take(6))
            {
                var badgeColor = q.Position <= 3 ? "#16a34a" : (q.Position <= 10 ? "#0284c7" : "#f59e0b");
                var posStatus = q.Position <= 3 ? "صفحه ۱ (رتبه برتر)" : (q.Position <= 10 ? "صفحه ۱ گوگل" : "صفحه ۲ به بعد");
                sb.AppendLine($"          <div style=\"display:flex; justify-content:space-between; margin-bottom:6px; border-bottom:1px solid #f1f5f9; padding-bottom:4px;\"><div><span dir=\"ltr\" style=\"unicode-bidi:isolate;background:{badgeColor};color:white;padding:1px 6px;border-radius:4px;font-size:9.5px;margin-left:6px;\">{F1(q.Position)}</span> <strong>{E(q.Key)}</strong></div><span style=\"color:{badgeColor};font-weight:bold;\">{posStatus} ({q.Impressions:N0} نمایش)</span></div>");
            }
        }
        else if (localRanks != null && localRanks.Keywords.Count > 0)
        {
            foreach (var kw in localRanks.Keywords.Take(6))
            {
                var rankLabel = kw.CurrentRank > 0 ? F1(kw.CurrentRank) : "در انتظار GSC";
                sb.AppendLine($"          <div style=\"display:flex; justify-content:space-between; margin-bottom:6px; border-bottom:1px solid #f1f5f9; padding-bottom:4px;\"><div><span dir=\"ltr\" style=\"unicode-bidi:isolate;background:#64748b;color:white;padding:1px 6px;border-radius:4px;font-size:9.5px;margin-left:6px;\">{rankLabel}</span> <strong>{E(kw.Keyword)}</strong></div><span style=\"color:#64748b;\">{E(kw.Difficulty)}</span></div>");
            }
        }
        else
        {
            sb.AppendLine("          <div style=\"color:#64748b; text-align:center; padding:8px;\">هنوز کوئری رتبه‌داری از سرچ کنسول برای این دامنه دریافت نشده است.</div>");
        }
        sb.AppendLine("        </div>");
        sb.AppendLine($"        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">جدول عملکرد کلمات کلیدی اصلی در سال {persianYear}</h3><span class=\"a4-pill\">نرخ کلیک و رتبه</span></div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        sb.AppendLine("          <thead><tr><th style=\"width:5%;\">#</th><th style=\"width:45%;\">عبارت جستجو شده در گوگل (Query)</th><th style=\"width:12%;text-align:center;\">نمایش</th><th style=\"width:10%;text-align:center;\">کلیک</th><th style=\"width:10%;text-align:center;\">CTR</th><th style=\"width:10%;text-align:center;\">رتبه</th><th style=\"width:18%;\">وضعیت جایگاه</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        if (gsc.TopQueries.Count > 0)
        {
            var qCount = 1;
            foreach (var q in gsc.TopQueries.Take(8))
            {
                sb.AppendLine($"            <tr><td>{qCount}</td><td style=\"font-weight:bold;\">{E(q.Key)}</td><td style=\"text-align:center;font-family:monospace;\">{q.Impressions:N0}</td><td style=\"text-align:center;font-family:monospace;color:#0284c7;font-weight:bold;\">{q.Clicks:N0}</td><td style=\"text-align:center;font-family:monospace;\">{q.Ctr * 100:0.0}٪</td><td style=\"text-align:center;font-family:monospace;font-weight:bold;\">{q.Position:0.0}</td><td><span style=\"background:{(q.Position <= 3 ? "#16a34a" : (q.Position <= 10 ? "#0284c7" : "#64748b"))};color:white;padding:1px 6px;border-radius:4px;font-size:9px;\">{(q.Position <= 3 ? "صفحه ۱ (برتر)" : (q.Position <= 10 ? "صفحه ۱" : "صفحه ۲+"))}</span></td></tr>");
                qCount++;
            }
        }
        else
        {
            sb.AppendLine("            <tr><td colspan=\"7\" style=\"text-align:center;color:#64748b;padding:14px;\">داده کوئری از Google Search Console دریافت نشده است (در انتظار اعطای دسترسی به ربات یا بارگذاری CSV).</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine($"        <div class=\"a4-callout a4-callout-blue\"><strong>جمع‌بندی وضعیت کوئری‌ها:</strong> {(gsc.TopQueries.Count > 0 ? $"تعداد {gsc.TopQueries.Count} کوئری واقعی ثبت شده و {top10Count} عبارت در صفحه اول گوگل قرار دارند." : "پس از اتصال سرچ کنسول گوگل یا آپلود خروجی Queries.csv، جدول کامل کلمات کلیدی و رتبه‌های واقعی در این بخش نمایش داده می‌شود.")}</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۳ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 4 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۳: ممیزی صفحات فرود و نتایج خزش زنده</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">عملکرد صفحات برتر و صفحات خزش‌شده وب‌سایت</h3><span class=\"a4-pill a4-pill-orange\">پایش لندینگ‌های واقعی</span></div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        if (gsc.TopPages.Count > 0)
        {
            sb.AppendLine("          <thead><tr><th style=\"width:5%;\">#</th><th style=\"width:45%;\">آدرس صفحه (Page URL)</th><th style=\"width:14%;text-align:center;\">نمایش در گوگل</th><th style=\"width:12%;text-align:center;\">کلیک ارگانیک</th><th style=\"width:12%;text-align:center;\">نرخ کلیک</th><th style=\"width:12%;text-align:center;\">میانگین رتبه</th></tr></thead>");
            sb.AppendLine("          <tbody>");
            var pgCount = 1;
            foreach (var pg in gsc.TopPages.Take(6))
            {
                sb.AppendLine($"            <tr><td>{pgCount}</td><td><div style=\"font-weight:bold;word-break:break-all;\">{E(pg.Key)}</div></td><td style=\"text-align:center;font-family:monospace;\">{pg.Impressions:N0}</td><td style=\"text-align:center;font-family:monospace;color:#0284c7;font-weight:bold;\">{pg.Clicks:N0}</td><td style=\"text-align:center;font-family:monospace;\">{pg.Ctr * 100:0.0}٪</td><td style=\"text-align:center;font-family:monospace;font-weight:bold;\">{pg.Position:0.0}</td></tr>");
                pgCount++;
            }
        }
        else if (crawl != null && crawl.Findings.Count > 0)
        {
            sb.AppendLine("          <thead><tr><th style=\"width:5%;\">#</th><th style=\"width:35%;\">عنوان صفحه (Title)</th><th style=\"width:35%;\">آدرس URL</th><th style=\"width:12%;text-align:center;\">وضعیت HTTP</th><th style=\"width:13%;text-align:center;\">زمان پاسخ</th></tr></thead>");
            sb.AppendLine("          <tbody>");
            var fCount = 1;
            foreach (var f in crawl.Findings.Take(6))
            {
                var stColor = f.StatusCode == 200 ? "#16a34a" : "#dc2626";
                sb.AppendLine($"            <tr><td>{fCount}</td><td style=\"font-weight:bold;\">{E(string.IsNullOrWhiteSpace(f.Title) ? "بدون عنوان" : f.Title)}</td><td style=\"font-family:monospace;font-size:9.5px;word-break:break-all;\">{E(f.Url)}</td><td style=\"text-align:center;font-weight:bold;color:{stColor};\">{f.StatusCode}</td><td style=\"text-align:center;font-family:monospace;\">{f.ResponseTimeMs}ms</td></tr>");
                fCount++;
            }
        }
        else
        {
            sb.AppendLine("          <thead><tr><th>اطلاعات صفحات</th></tr></thead><tbody><tr><td style=\"text-align:center;color:#64748b;padding:14px;\">هنوز داده صفحه از سرچ کنسول یا خزشگر ثبت نشده است.</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: 1fr 1fr; gap: 10px; margin-bottom: 12px;\">");
        sb.AppendLine($"          <div style=\"background: #ffffff; border: 1px solid #e2e8f0; border-radius: 6px; padding: 12px;\"><div style=\"font-weight:bold; color:#0284c7; font-size:12px; margin-bottom:4px;\">خلاصه خزش فنی صفحات:</div><p style=\"font-size:11px; color:#475569; line-height:1.75; margin:0;\">{(crawl != null ? $"تعداد {crawl.TotalPagesCrawled} صفحه با میانگین زمان پاسخ {crawl.AverageResponseTimeMs:0.0} میلی‌ثانیه بررسی شد. تعداد لینک شکسته: {crawl.BrokenLinksCount} و صفحات بدون متادیسکریپشن: {crawl.MissingMetaDescCount}." : "برای مشاهده جزئیات خطاهای آن‌پیج، خزش زنده سایت را از پنل پروژه اجرا نمایید.")}</p></div>");
        sb.AppendLine($"          <div style=\"background: #ffffff; border: 1px solid #e2e8f0; border-radius: 6px; padding: 12px;\"><div style=\"font-weight:bold; color:#16a34a; font-size:12px; margin-bottom:4px;\">توصیه‌های اولویت‌دار خزشگر:</div><p style=\"font-size:11px; color:#475569; line-height:1.75; margin:0;\">{(crawl != null && crawl.ActionItems.Count > 0 ? E(string.Join(" • ", crawl.ActionItems.Take(2))) : "بهینه‌سازی عنوان صفحات، تکمیل متادیسکریپشن و تگ Alt تصاویر.")}</p></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine($"        <div class=\"a4-callout a4-callout-blue\"><strong>زمان آخرین پایش زنده:</strong> {(crawl != null ? PersianDateHelper.ToPersianDateString(crawl.CrawledAtUtc) : issueDate)} برای دامنه {E(p.Domain)}.</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۴ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 5 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۴: شناسنامه، لیست تفصیلی و موقعیت رقبای بازار</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">ماتریس تفصیلی موقعیت سایت در مقایسه با رقبای بازار</h3><span class=\"a4-pill a4-pill-blue\">تحلیل رقابتی</span></div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        sb.AppendLine("          <thead><tr><th style=\"width:18%;\">نام مرکز / برند</th><th style=\"width:15%;\">دامنه</th><th style=\"width:13%;text-align:center;\">ترافیک / کلیک</th><th style=\"width:11%;text-align:center;\">رتبه میانگین</th><th style=\"width:23%;\">نقاط قوت محوری</th><th style=\"width:20%;\">نقاط قابل بهبود</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        sb.AppendLine($"            <tr style=\"background:#f0fdf4;\"><td style=\"font-weight:bold;color:#16a34a;\">{E(p.Name)} (سایت ما)</td><td style=\"font-family:monospace;font-weight:bold;\">{E(p.Domain)}</td><td style=\"text-align:center;font-family:monospace;font-weight:bold;color:#16a34a;\">{(hasGsc ? $"{gsc.TotalClicks:N0} کلیک" : "در انتظار GSC")}</td><td dir=\"ltr\" style=\"text-align:center;font-family:monospace;font-weight:bold;color:#16a34a;unicode-bidi:isolate;\">{(hasGsc && gsc.AveragePosition > 0 ? F1(gsc.AveragePosition) : "—")}</td><td style=\"font-size:10px;\">امتیاز سلامت فنی {healthScore}/100، پایش زنده ساختار صفحه</td><td style=\"font-size:10px;\">{(crawl != null && crawl.ActionItems.Count > 0 ? E(crawl.ActionItems[0]) : "تکمیل اتصال سرچ کنسول و توسعه محتوا")}</td></tr>");
        foreach (var c in competitors.Competitors.Take(4))
        {
            sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">{E(c.Name)}</td><td style=\"font-family:monospace;color:#64748b;\">{E(c.Domain)}</td><td style=\"text-align:center;font-family:monospace;\">{c.EstimatedMonthlyVisits:N0}+ (برآوردی)</td><td dir=\"ltr\" style=\"text-align:center;font-family:monospace;unicode-bidi:isolate;\">{F1(c.AveragePosition)}</td><td style=\"font-size:10px;\">{E(c.Strengths)}</td><td style=\"font-size:10px;color:#dc2626;\">{E(c.Weaknesses)}</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">جمع‌بندی جایگاه رقابتی و امتیاز ترکیبی</h3><span class=\"a4-pill a4-pill-orange\">Market Position</span></div>");
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: 1fr 1fr; gap: 10px; margin-bottom: 10px;\">");
        sb.AppendLine($"          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:10px; font-size:11px;\"><strong style=\"color:#0284c7;\">امتیاز ترکیبی سایت ما vs لیدر بازار:</strong><div style=\"color:#475569; line-height:1.7; margin-top:4px;\">امتیاز ترکیبی {E(p.Name)}: <strong>{competitors.OurCompositeScore}</strong> از ۱۰۰ | امتیاز لیدر بازار: <strong>{competitors.LeaderCompositeScore}</strong> از ۱۰۰.</div></div>");
        sb.AppendLine($"          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:10px; font-size:11px;\"><strong style=\"color:#16a34a;\">خلاصه وضعیت بازار ({E(p.Industry)}):</strong><div style=\"color:#475569; line-height:1.7; margin-top:4px;\">{E(competitors.MarketPositionSummary)}</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine($"        <div class=\"a4-callout\"><strong>یادداشت رقابتی پروژه:</strong> {E(string.IsNullOrWhiteSpace(p.Notes) ? $"دامنه {p.Domain} در مرحله تثبیت جایگاه در حوزه {p.Industry} است." : p.Notes)}</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۵ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 6 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۵: کالبدشکافی ۶ محوره شکاف رقبا</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">ماتریس ۶ محوره مقایسه عملکرد فنی و محتوایی</h3><span class=\"a4-pill a4-pill-blue\">تحلیل مهندسی شکاف</span></div>");
        sb.AppendLine("        <table class=\"a4-table\" style=\"font-size:10px;\">");
        sb.AppendLine($"          <thead><tr><th style=\"width:24%;\">محور ارزیابی</th><th style=\"width:12%;text-align:center;\">امتیاز {E(p.Name)}</th><th style=\"width:32%;\">تحلیل شکاف فعلی</th><th style=\"width:32%;\">اقدام متقابل پیشنهادی</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        foreach (var ax in competitors.ComparisonAxes)
        {
            sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">{E(ax.AxisName)}</td><td dir=\"ltr\" style=\"text-align:center;font-weight:bold;color:#0284c7;unicode-bidi:isolate;\">{F1(ax.OurScore)}</td><td>{E(ax.GapAnalysis)}</td><td>{E(ax.TacticalCounterAction)}</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">برنامه ضدحمله و اولویت‌های پیشی‌گرفتن از رقبا</h3><span class=\"a4-pill a4-pill-orange\">Action Plan</span></div>");
        sb.AppendLine("        <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:12px; font-size:11px;\">");
        sb.AppendLine("          <ul style=\"margin:0; padding-right:18px; color:#334155; line-height:1.85;\">");
        foreach (var play in competitors.OffensiveCounterPlaybook)
        {
            sb.AppendLine($"            <li>{E(play)}</li>");
        }
        sb.AppendLine("          </ul>");
        sb.AppendLine("        </div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۶ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 7 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۶: ممیزی خزش زنده، سرعت سرور و سلامت صفحات</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">نتایج خزشگر آنلاین وب‌سایت (Live Site Crawler)</h3><span class=\"a4-pill a4-pill-blue\">داده‌های زنده سرور</span></div>");
        sb.AppendLine("        <div class=\"a4-card-grid\">");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-green\"><div class=\"a4-kpi-value\">{(healthScore > 0 ? $"{healthScore}/100" : "—")}</div><div class=\"a4-kpi-label\">نمره سلامت آن‌پیج</div><div class=\"a4-kpi-sub\">پایش زنده DOM و متا</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-cyan\"><div class=\"a4-kpi-value\" style=\"font-family:monospace;\">{avgTtfb}</div><div class=\"a4-kpi-label\">میانگین زمان پاسخ</div><div class=\"a4-kpi-sub\">پایش HTTP مستقیم</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-purple\"><div class=\"a4-kpi-value\">{brokenCount} عدد</div><div class=\"a4-kpi-label\">خطاهای ۴xx / ۵xx</div><div class=\"a4-kpi-sub\">از {crawledCount} صفحه خزش‌شده</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-orange\"><div class=\"a4-kpi-value\">{(crawl?.MissingAltCount ?? 0)} / {(crawl?.MissingMetaDescCount ?? 0)}</div><div class=\"a4-kpi-label\">نقص Alt / متادیسکریپشن</div><div class=\"a4-kpi-sub\">جمع خطاهای آن‌پیج</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine($"        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">جزئیات صفحات پایش‌شده وب‌سایت</h3><span class=\"a4-pill\">تاریخ پایش: {(crawl != null ? PersianDateHelper.ToPersianDateString(crawl.CrawledAtUtc) : issueDate)}</span></div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        sb.AppendLine("          <thead><tr><th style=\"width:30%;\">آدرس صفحه</th><th style=\"width:28%;\">عنوان (Title)</th><th style=\"width:12%;text-align:center;\">کد وضعیت</th><th style=\"width:30%;\">یافته‌های فنی خزشگر</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        if (crawl != null && crawl.Findings.Count > 0)
        {
            foreach (var f in crawl.Findings.Take(6))
            {
                var stColor = f.StatusCode == 200 ? "#16a34a" : "#dc2626";
                var issuesText = f.Issues.Count > 0 ? string.Join("، ", f.Issues.Take(2)) : "بدون ایراد ساختاری";
                sb.AppendLine($"            <tr><td style=\"font-family:monospace;font-size:9.5px;word-break:break-all;\">{E(f.Url)}</td><td style=\"font-weight:bold;\">{E(f.Title ?? "—")}</td><td style=\"text-align:center;color:{stColor};font-weight:bold;\">{f.StatusCode}</td><td style=\"font-size:10px;\">{E(issuesText)}</td></tr>");
            }
        }
        else
        {
            sb.AppendLine("            <tr><td colspan=\"4\" style=\"text-align:center;color:#64748b;padding:12px;\">هنوز خزش زنده برای این دامنه انجام نشده است.</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine($"        <div class=\"a4-callout\"><strong>مسیر فایل‌های پایه زیرساختی:</strong> نقشه سایت <code style=\"font-family:monospace;color:#0284c7;\">https://{E(p.Domain)}/sitemap.xml</code> و <code style=\"font-family:monospace;color:#0284c7;\">https://{E(p.Domain)}/robots.txt</code>.</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۷ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 8 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۷: تحلیل قیف دیده‌شدن، کلیک و نرخ تبدیل (CRO)</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">قیف تبدیل ترافیک جستجو بر پایه داده‌های واقعی سرچ کنسول</h3><span class=\"a4-pill a4-pill-blue\">بهینه‌سازی نرخ تبدیل</span></div>");
        sb.AppendLine("        <div style=\"background: #ffffff; border: 1px solid #e2e8f0; border-radius: 6px; padding: 12px; margin-bottom: 12px;\">");
        sb.AppendLine($"          <div style=\"font-size:11px; font-weight:bold; color:#64748b; margin-bottom:8px;\">مراحل قیف جستجو در سایت {E(p.Name)}:</div>");
        sb.AppendLine("          <div style=\"display: grid; grid-template-columns: repeat(4, 1fr); gap: 8px; text-align: center;\">");
        sb.AppendLine($"            <div style=\"background:#f8fafc; border:1px solid #cbd5e1; border-radius:6px; padding:8px;\"><div style=\"font-size:18px; font-weight:900; color:#0284c7;\">{(hasGsc ? gsc.TotalImpressions.ToString("N0") : "—")}</div><div style=\"font-size:10px; color:#64748b;\">۱. نمایش در گوگل</div></div>");
        sb.AppendLine($"            <div style=\"background:#f0fdf4; border:1px solid #86efac; border-radius:6px; padding:8px;\"><div style=\"font-size:18px; font-weight:900; color:#16a34a;\">{(hasGsc ? gsc.TotalClicks.ToString("N0") : "—")}</div><div style=\"font-size:10px; color:#64748b;\">۲. کلیک و ورود به سایت</div></div>");
        sb.AppendLine($"            <div style=\"background:#f5f3ff; border:1px solid #c4b5fd; border-radius:6px; padding:8px;\"><div style=\"font-size:18px; font-weight:900; color:#7c3aed;\">{(hasGsc ? $"{F2(gsc.AverageCtr * 100)}٪" : "—")}</div><div style=\"font-size:10px; color:#64748b;\">۳. نرخ کلیک (CTR)</div></div>");
        sb.AppendLine("            <div style=\"background:#fff1f2; border:1px solid #fda4af; border-radius:6px; padding:8px;\"><div style=\"font-size:16px; font-weight:900; color:#dc2626;\">نیازمند GA4</div><div style=\"font-size:10px; color:#64748b;\">۴. ردیابی تماس/سفارش</div></div>");
        sb.AppendLine("          </div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">اقدامات مهندسی افزایش تبدیل بازدیدکننده به مشتری</h3><span class=\"a4-pill a4-pill-orange\">اقدامات کاربردی</span></div>");
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: 1fr 1fr; gap: 10px; margin-bottom: 12px;\">");
        sb.AppendLine("          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:12px; font-size:11px;\"><div style=\"font-weight:bold; color:#0284c7; font-size:12px; margin-bottom:4px;\">۱. دکمه‌های فراخوان تماس و مشاوره در موبایل</div><p style=\"color:#475569; line-height:1.75; margin:0;\">قرارگیری دکمه‌های سریع تماس و ثبت درخواست در بخش بالایی صفحات موبایل، دسترسی کاربر به مشاوره را تسهیل می‌کند.</p></div>");
        sb.AppendLine("          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:12px; font-size:11px;\"><div style=\"font-weight:bold; color:#16a34a; font-size:12px; margin-bottom:4px;\">۲. ردیابی رویدادها در Google Analytics 4</div><p style=\"color:#475569; line-height:1.75; margin:0;\">برای ثبت آمار دقیق کلیک روی شماره تماس، فرم سفارش و پیام‌رسان‌ها، اتصال رویدادهای GA4 / Tag Manager پیشنهاد می‌شود (در این گزارش آمار تماس حدسی درج نمی‌شود).</p></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div class=\"a4-callout a4-callout-amber\"><strong>شفافیت آماری:</strong> فرادید صرفاً داده‌های قابل اندازه‌گیری از Google Search Console و خزشگر سایت را گزارش می‌کند و از درج نرخ تماس یا فروش تخمینی خودداری می‌نماید.</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۸ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 9 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۸: تفکیک جغرافیایی و تحلیل ناهنجاری‌های شبکه (VPN)</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">تحلیل ناهنجاری‌ها و رویدادهای ترافیکی شناسایی‌شده</h3><span class=\"a4-pill a4-pill-blue\">پایش خودکار نوسانات</span></div>");
        if (comp.Anomalies.Count > 0)
        {
            sb.AppendLine($"        <div style=\"background:#fff1f2; border:1px solid #fecdd3; border-radius:6px; padding:12px; font-size:11px; color:#9f1239; line-height:1.8; margin-bottom:12px;\"><strong>خلاصه ناهنجاری‌های دوره:</strong> {E(comp.AnomalyExecutiveSummary)}</div>");
        }
        else
        {
            sb.AppendLine("        <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:12px; font-size:11px; color:#475569; line-height:1.8; margin-bottom:12px;\">در بازه بررسی‌شده، ناهنجاری آماری قابل توجهی ثبت نشده (یا داده‌های روزانه سرچ کنسول هنوز دریافت نگردیده است).</div>");
        }
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">توزیع کشورها: ترافیک مستقیم ایران (IRN) در برابر آی‌پی‌های فیلترشکن (DEU)</h3><span class=\"a4-pill\">تفکیک جغرافیایی GSC</span></div>");
        if (gsc.CountryBreakdown.Count > 0)
        {
            sb.AppendLine("        <table class=\"a4-table\"><thead><tr><th>کشور</th><th style=\"text-align:center;\">کلیک</th><th style=\"text-align:center;\">نمایش</th><th style=\"text-align:center;\">سهم</th><th style=\"text-align:center;\">میانگین رتبه</th></tr></thead><tbody>");
            foreach (var c in gsc.CountryBreakdown.Take(5))
            {
                sb.AppendLine($"          <tr><td style=\"font-weight:bold;\">{E(c.Label)}</td><td style=\"text-align:center;font-family:monospace;\">{c.Clicks:N0}</td><td style=\"text-align:center;font-family:monospace;\">{c.Impressions:N0}</td><td dir=\"ltr\" style=\"text-align:center;font-family:monospace;unicode-bidi:isolate;\">{F1(c.SharePercentage)}٪</td><td dir=\"ltr\" style=\"text-align:center;font-family:monospace;unicode-bidi:isolate;\">{F1(c.Position)}</td></tr>");
            }
            sb.AppendLine("        </tbody></table>");
        }
        else
        {
            sb.AppendLine("        <div class=\"a4-callout a4-callout-amber\">تفکیک جغرافیایی (IRN در برابر DEU) پس از اتصال به Google Search Console یا آپلود فایل CSV کشورها نمایش داده می‌شود.</div>");
        }
        sb.AppendLine("        <div style=\"display:grid; grid-template-columns:1fr 1fr; gap:10px; margin-top:10px;\">");
        sb.AppendLine($"          <div style=\"background:#f0fdf4; border:1px solid #bbf7d0; border-radius:6px; padding:10px; font-size:11px;\"><strong style=\"color:#16a34a;\">ترافیک ایران (IRN):</strong><div style=\"color:#475569; line-height:1.7; margin-top:4px;\">{(irnMetric != null ? $"سهم {F1(comp.IranDirectSharePercent)}٪ ({irnMetric.Clicks:N0} کلیک، میانگین رتبه {F1(irnMetric.Position)})." : "هنوز داده تفکیک ایران ثبت نشده است.")}</div></div>");
        sb.AppendLine($"          <div style=\"background:#fffbeb; border:1px solid #fde68a; border-radius:6px; padding:10px; font-size:11px;\"><strong style=\"color:#d97706;\">ترافیک فیلترشکن آلمان (DEU):</strong><div style=\"color:#475569; line-height:1.7; margin-top:4px;\">{(deuMetric != null ? $"سهم {F1(comp.GermanyVpnSharePercent)}٪ ({deuMetric.Clicks:N0} کلیک، میانگین رتبه {F1(deuMetric.Position)})." : "هنوز داده تفکیک آلمان ثبت نشده است.")}</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۹ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 10 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۹: ممیزی فنی سورس‌کد، زیرساخت و سلامت آن‌پیج</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">شاخص‌های ممیزی کدهای محلی و خزش وب‌سرور</h3><span class=\"a4-pill a4-pill-blue\">ارزیابی فنی واقعی</span></div>");
        sb.AppendLine("        <div class=\"a4-card-grid\">");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-green\"><div class=\"a4-kpi-value\">{(healthScore > 0 ? $"{healthScore}/100" : "—")}</div><div class=\"a4-kpi-label\">امتیاز سلامت فنی</div><div class=\"a4-kpi-sub\">بر اساس ممیزی واقعی</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-cyan\"><div class=\"a4-kpi-value\" style=\"font-family:monospace;\">{avgTtfb}</div><div class=\"a4-kpi-label\">سرعت پاسخ سرور</div><div class=\"a4-kpi-sub\">میانگین خزش صفحات</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-purple\"><div class=\"a4-kpi-value\">{(audit != null ? $"{audit.PassedChecksCount}/{audit.TotalRulesEvaluated}" : "—")}</div><div class=\"a4-kpi-label\">چک‌های کد محلی</div><div class=\"a4-kpi-sub\">{(audit != null ? "مسیر سورس بررسی شد" : "مسیر سورس محلی ثبت نشده")}</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-orange\"><div class=\"a4-kpi-value\">{(crawl != null ? $"{crawl.Findings.Count(f => f.HasCanonical)}/{crawl.TotalPagesCrawled}" : "—")}</div><div class=\"a4-kpi-label\">صفحات دارای Canonical</div><div class=\"a4-kpi-sub\">از کل صفحات خزش‌شده</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">جزئیات چک‌لیست ممیزی فنی کدهای پروژه</h3><span class=\"a4-pill\">گزارش Source Auditor</span></div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        sb.AppendLine("          <thead><tr><th style=\"width:22%;\">دسته</th><th style=\"width:33%;\">عنوان بررسی</th><th style=\"width:15%;text-align:center;\">وضعیت</th><th style=\"width:30%;\">توضیح و توصیه</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        if (audit != null && audit.Items.Count > 0)
        {
            foreach (var item in audit.Items.Take(6))
            {
                sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">{E(item.Category)}</td><td>{E(item.RuleName)}</td><td style=\"text-align:center;font-weight:bold;color:{(item.Passed ? "#16a34a" : "#d97706")};\">{(item.Passed ? "تأیید (PASS)" : "نیازمند اصلاح")}</td><td style=\"font-size:10px;\">{E(item.Description)}</td></tr>");
            }
        }
        else
        {
            sb.AppendLine("            <tr><td colspan=\"4\" style=\"text-align:center;color:#64748b;padding:12px;\">مسیر سورس‌کد محلی برای این پروژه تعریف نشده است؛ ممیزی فنی بر اساس خزش آنلاین صفحات انجام شده است.</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine($"        <div class=\"a4-callout\"><strong>نتیجه ممیزی فنی:</strong> کلیه شاخص‌های این صفحه مستقیماً از خزشگر آنلاین و بازرس کدهای محلی برای دامنه {E(p.Domain)} استخراج شده‌اند.</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۱۰ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 11 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۱۰: ردیاب رتبه‌های محلی و حضور در نقشه گوگل</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">وضعیت دیده‌شدن محلی و کلیدواژه‌های پایش‌شده</h3><span class=\"a4-pill a4-pill-blue\">Local SERP</span></div>");
        sb.AppendLine("        <div class=\"a4-card-grid\">");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-green\"><div class=\"a4-kpi-value\">{(localRanks != null && localRanks.IsSyncedFromGsc ? $"{localRanks.OverallLocalVisibilityScore}٪" : "—")}</div><div class=\"a4-kpi-label\">نمره دیده‌شدن محلی</div><div class=\"a4-kpi-sub\">{(localRanks?.IsSyncedFromGsc == true ? "همگام با GSC" : "در انتظار GSC")}</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-cyan\"><div class=\"a4-kpi-value\">{(localRanks?.KeywordsInTop3 ?? 0)}</div><div class=\"a4-kpi-label\">کلمات در ۳ رتبه اول</div><div class=\"a4-kpi-sub\">Top 3 Google</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-purple\"><div class=\"a4-kpi-value\">{(localRanks?.KeywordsInTop10 ?? 0)}</div><div class=\"a4-kpi-label\">کلمات در صفحه اول</div><div class=\"a4-kpi-sub\">Top 10 SERP</div></div>");
        sb.AppendLine($"          <div class=\"a4-kpi-card a4-kpi-orange\"><div class=\"a4-kpi-value\">{(localRanks?.MapsPackCount ?? 0)}</div><div class=\"a4-kpi-label\">حضور در نقشه گوگل</div><div class=\"a4-kpi-sub\">Google Maps Pack</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine($"        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">فهرست کلیدواژه‌های محلی و عناوین رصدشده</h3><span class=\"a4-pill a4-pill-orange\">منبع: {E(localRanks?.DataSource ?? "پایش سامانه")}</span></div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        sb.AppendLine("          <thead><tr><th style=\"width:38%;\">عبارت / عنوان صفحه</th><th style=\"width:15%;text-align:center;\">شهر هدف</th><th style=\"width:15%;text-align:center;\">رتبه فعلی</th><th style=\"width:32%;\">لینک هدف</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        if (localRanks != null && localRanks.Keywords.Count > 0)
        {
            foreach (var kw in localRanks.Keywords.Take(6))
            {
                var rk = kw.CurrentRank > 0 ? F1(kw.CurrentRank) : "در انتظار GSC";
                sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">{E(kw.Keyword)}</td><td style=\"text-align:center;\">{E(kw.TargetCity)}</td><td dir=\"ltr\" style=\"text-align:center;font-family:monospace;font-weight:bold;unicode-bidi:isolate;\">{rk}</td><td dir=\"ltr\" style=\"font-family:monospace;font-size:9.5px;word-break:break-all;text-align:left;unicode-bidi:isolate;\">{E(kw.BestPerformingUrl)}</td></tr>");
            }
        }
        else
        {
            sb.AppendLine("            <tr><td colspan=\"4\" style=\"text-align:center;color:#64748b;padding:12px;\">کلیدواژه‌ای برای پایش محلی ثبت نشده است.</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine($"        <div class=\"a4-callout\"><strong>منبع داده‌های ردیاب محلی:</strong> {E(localRanks?.DataSource ?? "در انتظار پایش")}</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۱۱ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 12 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۱۱: نقشه راه عملیاتی ۹۰ روزه ({E(seasonName)} {persianYear})</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">نقشه راه ۳ مرحله‌ای توسعه سئو و ترافیک ارگانیک</h3><span class=\"a4-pill a4-pill-orange\">برنامه ۹۰ روزه</span></div>");
        sb.AppendLine("        <div style=\"margin-bottom:12px; font-size:11px;\">");
        sb.AppendLine($"          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:10px; margin-bottom:6px;\"><div style=\"display:flex; justify-content:space-between; margin-bottom:2px;\"><strong style=\"color:#0284c7;\">فاز ۱ ({E(m1.MonthYear)}): اتصال کامل سرچ کنسول، رفع خطاهای خزش و تثبیت اسکیما</strong><span style=\"background:#dc2626;color:white;padding:1px 6px;border-radius:4px;font-size:9.5px;\">اقدام فوری</span></div><div style=\"color:#475569; line-height:1.7;\">اتصال دسترسی ربات به Google Search Console، رفع {brokenCount} پیوند شکسته و تکمیل متا و Alt تصاویر شناسایی‌شده برای دامنه {E(p.Domain)}.</div></div>");
        sb.AppendLine($"          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:10px; margin-bottom:6px;\"><div style=\"display:flex; justify-content:space-between; margin-bottom:2px;\"><strong style=\"color:#0284c7;\">فاز ۲ ({E(m2.MonthYear)}): تولید ۴ مقاله تخصصی E-E-A-T و لینک‌سازی داخلی</strong><span style=\"background:#0284c7;color:white;padding:1px 6px;border-radius:4px;font-size:9.5px;\">توسعه محتوا</span></div><div style=\"color:#475569; line-height:1.7;\">اجرای تقویم سردبیری هوش مصنوعی متناسب با حوزه «{E(p.Industry)}» و تقویت لندینگ‌های تجاری.</div></div>");
        sb.AppendLine($"          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:10px;\"><div style=\"display:flex; justify-content:space-between; margin-bottom:2px;\"><strong style=\"color:#0284c7;\">فاز ۳ ({E(m3.MonthYear)}): پایش نرخ کلیک (CTR)، بهینه‌سازی رقابتی و سئوی محلی</strong><span style=\"background:#16a34a;color:white;padding:1px 6px;border-radius:4px;font-size:9.5px;\">رشد و تثبیت</span></div><div style=\"color:#475569; line-height:1.7;\">بازبینی عنوان صفحات با ایمپرشن بالا و ارتقای رتبه‌های صفحه دوم به ۳ جایگاه اول نتایج جستجو.</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">شاخص‌های کلیدی وضعیت فعلی در شروع برنامه ۹۰ روزه</h3><span class=\"a4-pill\">خط مبنا (Baseline)</span></div>");
        sb.AppendLine("        <table class=\"a4-table\">");
        sb.AppendLine($"          <thead><tr><th style=\"width:40%;\">شاخص عملکردی</th><th style=\"width:30%;text-align:center;\">وضعیت فعلی ({E(issueDate)})</th><th style=\"width:30%;text-align:center;\">مسیر اقدام</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">ایمپرشن ماهانه سرچ کنسول</td><td style=\"text-align:center;font-family:monospace;\">{(hasGsc ? gsc.TotalImpressions.ToString("N0") : "در انتظار GSC")}</td><td style=\"text-align:center;\">رشد تدریجی با ایندکس صفحات هدف</td></tr>");
        sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">کلیک ارگانیک ماهانه</td><td style=\"text-align:center;font-family:monospace;\">{(hasGsc ? gsc.TotalClicks.ToString("N0") : "در انتظار GSC")}</td><td style=\"text-align:center;\">بهینه‌سازی Title و اسکیما</td></tr>");
        sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">سلامت فنی آن‌پیج (خزشگر)</td><td style=\"text-align:center;font-family:monospace;\">{(healthScore > 0 ? $"{healthScore}/100" : "—")}</td><td style=\"text-align:center;\">تثبیت بالای ۹۰/۱۰۰</td></tr>");
        sb.AppendLine($"            <tr><td style=\"font-weight:bold;\">کلمات صفحه اول گوگل</td><td style=\"text-align:center;font-family:monospace;\">{(hasGsc ? $"{top10Count} کوئری" : "در انتظار GSC")}</td><td style=\"text-align:center;\">توسعه خوشه‌های محتوایی</td></tr>");
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۱۲ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 13 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۱۲: تقویم اجرایی و برنامه محتوایی {E(m1.MonthYear)}</div></div>");
        sb.AppendLine($"        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">برنامه محتوایی و عملیاتی سئو برای {E(m1.MonthYear)}</h3><span class=\"a4-pill a4-pill-orange\">۴ مقاله پیشنهادی</span></div>");
        sb.AppendLine("        <table class=\"a4-table\" style=\"font-size:10px;\">");
        sb.AppendLine("          <thead><tr><th style=\"width:15%;\">زمان‌بندی</th><th style=\"width:40%;\">عنوان مقاله و استدلال راهبردی</th><th style=\"width:25%;\">کلیدواژه هدف</th><th style=\"width:10%;text-align:center;\">قصد کاربر</th><th style=\"width:10%;text-align:center;\">حجم هدف</th></tr></thead>");
        sb.AppendLine("          <tbody>");
        if (ai.EditorialCalendar.Count > 0)
        {
            var wks = new[] { $"هفته اول {m1.MonthName}", $"هفته دوم {m1.MonthName}", $"هفته سوم {m1.MonthName}", $"هفته چهارم {m1.MonthName}" };
            var wIdx = 0;
            foreach (var art in ai.EditorialCalendar.Take(4))
            {
                sb.AppendLine($"            <tr><td style=\"font-weight:bold;color:#0284c7;\">{E(wks[wIdx % wks.Length])}</td><td><div style=\"font-weight:bold;\">{E(art.Title)}</div><div style=\"font-size:9px;color:#64748b;\">{E(art.StrategicReasoning)}</div></td><td>{E(art.TargetKeyword)}</td><td style=\"text-align:center;\"><span style=\"background:#dc2626;color:white;padding:1px 4px;border-radius:3px;font-size:8.5px;\">{E(art.UserSearchIntent)}</span></td><td style=\"text-align:center;font-family:monospace;font-weight:bold;color:#0284c7;\">{art.TargetWordCount:N0} کلمه</td></tr>");
                wIdx++;
            }
        }
        else
        {
            sb.AppendLine($"            <tr><td colspan=\"5\" style=\"text-align:center;color:#64748b;padding:12px;\">تقویم محتوایی برای {E(p.Name)} در حال تدوین است.</td></tr>");
        }
        sb.AppendLine("          </tbody>");
        sb.AppendLine("        </table>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">دستورالعمل‌های استاندارد تولید محتوا و سئو (E-E-A-T)</h3><span class=\"a4-pill a4-pill-blue\">استانداردهای گوگل</span></div>");
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: 1fr 1fr; gap: 10px;\">");
        sb.AppendLine($"          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:12px; font-size:11px;\"><div style=\"font-weight:bold; color:#0284c7; font-size:12px; margin-bottom:4px;\">الزامات نگارشی در حوزه {E(p.Industry)}</div><ul style=\"list-style:none; padding:0; margin:0; color:#475569; line-height:1.8;\"><li>• ساختار جامع، پاسخ مستقیم به سوالات کاربران و تصاویر اختصاصی.</li><li>• رعایت استانداردهای E-E-A-T و لینک‌سازی داخلی به صفحات هدف.</li><li>• درج اسکیماهای HowTo و FAQPage جهت ارتقای نرخ کلیک در سرپ.</li></ul></div>");
        sb.AppendLine("          <div style=\"background:#f8fafc; border:1px solid #e2e8f0; border-radius:6px; padding:12px; font-size:11px;\"><div style=\"font-weight:bold; color:#16a34a; font-size:12px; margin-bottom:4px;\">فراخوان به اقدام (Call To Action) هدفمند</div><ul style=\"list-style:none; padding:0; margin:0; color:#475569; line-height:1.8;\"><li>• درج اطلاعات تماس و مسیر ثبت سفارش شفاف در ابتدا و انتهای محتوا.</li><li>• بررسی مداوم بازخورد کوئری‌ها در Google Search Console پس از انتشار.</li></ul></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۱۳ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        // ================= PAGE 14 =================
        sb.AppendLine("    <div class=\"a4-sheet\">");
        sb.AppendLine("      <div>");
        sb.AppendLine($"        <div class=\"a4-header-ribbon\"><div>شرکت راهکار الکترونیک سهند – گزارش جامع عملکرد و ممیزی وب‌سایت {E(p.Name)}</div><div>فصل ۱۳: تأییدیه نهایی، امضای هیئت‌مدیره و مهر رسمی شرکت</div></div>");
        sb.AppendLine("        <div class=\"a4-section-head\"><h3 class=\"a4-section-title\">تأییدیه رسمی و امضای هیئت‌مدیره و کارشناسان پروژه</h3><span class=\"a4-pill a4-pill-blue\">سند قانونی و حقوقی</span></div>");
        sb.AppendLine($"        <div style=\"background:#eff6ff; border:1px solid #bfdbfe; border-radius:6px; padding:12px; font-size:11.5px; color:#1e3a8a; line-height:1.95; text-align:justify; margin-bottom:16px;\">بدین‌وسیله گواهی می‌شود کلیه داده‌های ارائه‌شده در این سند برای دامنه <strong>{E(p.Domain)}</strong> در تاریخ <strong>{E(issueDate)}</strong> بر اساس خزش زنده وب‌سایت و {(gsc.IsLiveData ? "داده‌های رسمی <strong>Google Search Console API</strong>" : "وضعیت فعلی پایش (در انتظار اتصال سرچ کنسول بدون درج آمار ساختگی)")} توسط واحد تحقیق و توسعه شرکت راهکار الکترونیک سهند استخراج و راستی‌آزمایی شده است.</div>");
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; text-align: center; margin-bottom: 16px;\">");
        sb.AppendLine("          <div style=\"background:#ffffff; border:1px solid #cbd5e1; border-radius:6px; padding:12px;\"><div style=\"font-size:10px; color:#64748b; margin-bottom:4px;\">مدیر عامل شرکت سهند</div><div style=\"font-size:13px; font-weight:bold; color:#0f172a;\">مهندس احد اسمعیل‌زاده</div><div style=\"margin-top:16px; padding-top:6px; border-top:1px solid #e2e8f0; font-size:10px; color:#64748b;\">امضا و ابلاغ سازمانی</div></div>");
        sb.AppendLine("          <div style=\"background:#ffffff; border:1px solid #cbd5e1; border-radius:6px; padding:12px;\"><div style=\"font-size:10px; color:#64748b; margin-bottom:4px;\">مدیر فنی و پروژه‌ها</div><div style=\"font-size:13px; font-weight:bold; color:#0f172a;\">مهندس احد قاسمی</div><div style=\"margin-top:16px; padding-top:6px; border-top:1px solid #e2e8f0; font-size:10px; color:#64748b;\">تأیید ممیزی و معماری</div></div>");
        sb.AppendLine("          <div style=\"background:#ffffff; border:1px solid #cbd5e1; border-radius:6px; padding:12px;\"><div style=\"font-size:10px; color:#64748b; margin-bottom:4px;\">کارشناس ارشد سئو و داده</div><div style=\"font-size:13px; font-weight:bold; color:#0f172a;\">مهندس سلوا نصرتی</div><div style=\"margin-top:16px; padding-top:6px; border-top:1px solid #e2e8f0; font-size:10px; color:#64748b;\">تدوین و تحلیل آماری پروژه</div></div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div style=\"display: grid; grid-template-columns: 1fr 1.5fr; gap: 12px; align-items: center;\">");
        sb.AppendLine("          <div style=\"background:#fdf2f2; border:1px solid #fecaca; border-radius:6px; padding:12px; text-align:center;\">");
        sb.AppendLine("            <div style=\"font-size:10px; font-weight:bold; color:#dc2626; margin-bottom:8px;\">مهر رسمی برجسته شرکت راهکار الکترونیک سهند</div>");
        sb.AppendLine("            <div class=\"a4-stamp\">");
        sb.AppendLine("              <div class=\"a4-stamp-title\">شرکت راهکار الکترونیک سهند</div>");
        sb.AppendLine("              <div style=\"font-size:8px;\">(ثبت ۳۲۹۹۵ • مسئولیت محدود)</div>");
        sb.AppendLine("              <div class=\"a4-stamp-sub\">واحد سئو و مهندسی</div>");
        sb.AppendLine($"              <div class=\"a4-stamp-date\">تأیید شد • {persianYear}</div>");
        sb.AppendLine("              <div style=\"font-size:7.5px; margin-top:2px;\">شناسه ملی: ۱۰۲۰۰۴۰۸۴۶۰ • تبریز</div>");
        sb.AppendLine("            </div>");
        sb.AppendLine("          </div>");
        sb.AppendLine("          <div style=\"background:#ffffff; border:1px solid #e2e8f0; border-radius:6px; padding:12px; font-size:11px; line-height:2;\">");
        sb.AppendLine("            <div style=\"font-weight:bold; font-size:12px; border-bottom:1px solid #e2e8f0; padding-bottom:4px; margin-bottom:6px;\">شناسنامه و مشخصات رسمی صادرکننده:</div>");
        sb.AppendLine("            <div><strong>صادرکننده:</strong> شرکت راهکار الکترونیک سهند</div>");
        sb.AppendLine($"            <div><strong>موضوع سند:</strong> کارنامه سئو و ممیزی وب‌سایت {E(p.Name)}</div>");
        sb.AppendLine($"            <div><strong>شماره عطف:</strong> <span style=\"font-family:monospace; color:#0284c7; font-weight:bold;\">{E(refNo)}</span></div>");
        sb.AppendLine($"            <div><strong>تاریخ صدور:</strong> {E(issueDate)}</div>");
        sb.AppendLine("            <div><strong>تلفن دفتر:</strong> ۰۴۱-۳۳۳۶۰۸۵۲ | <strong>همراه:</strong> ۰۹۳۶۷۷۶۴۱۴۶</div>");
        sb.AppendLine("            <div><strong>پرتال پشتیبانی:</strong> https://irres.ir | <strong>ایمیل:</strong> info@irres.ir</div>");
        sb.AppendLine("          </div>");
        sb.AppendLine("        </div>");
        sb.AppendLine("        <div style=\"text-align:center; margin-top:12px; padding-top:6px; font-size:9.5px; color:#64748b; border-top:1px dashed #cbd5e1;\">این سند شامل اطلاعات محرمانه تجاری و آمارهای واقعی پروژه بوده و انتشار آن بدون مجوز طرفین مجاز نمی‌باشد.</div>");
        sb.AppendLine("      </div>");
        sb.AppendLine($"      <div class=\"a4-footer\"><div>شرکت راهکار الکترونیک سهند (ثبت ۳۲۹۹۵) | پرتال: {E(p.Domain)} | تلفن: ۰۴۱-۳۳۳۶۰۸۵۲</div><div>صفحه ۱۴ از ۱۴</div></div>");
        sb.AppendLine("    </div>");

        sb.AppendLine("  </div>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }
}
