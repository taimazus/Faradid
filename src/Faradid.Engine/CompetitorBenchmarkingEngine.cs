using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Faradid.Core.Enums;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;

namespace Faradid.Engine;

public sealed class CompetitorBenchmarkingEngine : ICompetitorBenchmarkingEngine
{
    public CompetitorBenchmarkReport Benchmark(ProjectProfile project, GscPeriodSummary currentGsc, IEnumerable<CompetitorProfile> competitors)
    {
        var compList = competitors.ToList();

        // Parse user-provided competitor domains from project.CompetitorDomains & project.Notes
        if (compList.Count == 0)
        {
            compList = ExtractCompetitorsFromProject(project);
        }

        // Never invent fake competitor domains when none are configured.
        if (compList.Count == 0)
        {
            compList = GenerateDefaultCompetitors(project);
        }

        var report = new CompetitorBenchmarkReport
        {
            Competitors = compList,
            ComparisonAxes = BuildAxes(project, compList, currentGsc)
        };

        double ourTotal = 0;
        double maxCompetitorTotal = 0;
        double totalWeight = report.ComparisonAxes.Sum(a => a.Weight);

        foreach (var axis in report.ComparisonAxes)
        {
            ourTotal += axis.OurScore * axis.Weight;
            double topCompAxis = axis.CompetitorScores.Count > 0 ? axis.CompetitorScores.Values.Max() : axis.OurScore;
            maxCompetitorTotal += topCompAxis * axis.Weight;
        }

        report.OurCompositeScore = totalWeight > 0 ? Math.Round(ourTotal / totalWeight, 1) : 75;
        report.LeaderCompositeScore = totalWeight > 0 ? Math.Round(maxCompetitorTotal / totalWeight, 1) : 85;

        if (compList.Count == 0)
        {
            report.MarketPositionSummary = $"برای دامنه {project.Domain} ({project.Industry}) هنوز رقیب مستقیمی ثبت نشده است. امتیاز ترکیبی داخلی بر اساس داده‌های واقعی پروژه {report.OurCompositeScore} از ۱۰۰ محاسبه شد؛ برای مقایسه واقعی با رقبا، دامنه‌های رقیب را در بخش مشخصات پروژه ثبت کنید.";
        }
        else if (report.OurCompositeScore >= report.LeaderCompositeScore)
        {
            report.MarketPositionSummary = $"دامنه {project.Domain} ({project.Industry}) در محورهای فنی و جستجوی ارگانیک با امتیاز ترکیبی {report.OurCompositeScore} از رقبای بررسی‌شده پیشتاز است. تمرکز بر تثبیت رتبه‌های اول در عبارات تجاری و ارتقای نرخ کلیک توصیه می‌شود.";
        }
        else
        {
            var gap = Math.Round(report.LeaderCompositeScore - report.OurCompositeScore, 1);
            report.MarketPositionSummary = $"دامنه {project.Domain} ({project.Industry}) با امتیاز ترکیبی {report.OurCompositeScore} در فاصله {gap} امتیازی نسبت به لیدر بازار قرار دارد. اصلی‌ترین شکاف‌ها در ابعاد «سهم صدای جستجو» و «عمق پوشش معنایی محتوا» شناسایی شدند.";
        }

        var topQuery = currentGsc.TopQueries.FirstOrDefault()?.Key ?? project.Industry;
        report.OffensiveCounterPlaybook = new List<string>
        {
            $"تسخیر کلیدواژه‌های دم‌دراز و تراکنشی مرتبط با «{topQuery}» در صفحات فرود اختصاصی",
            $"پیاده‌سازی استراتژی خوشه‌سازی محتوایی (Topic Clusters) برای حوزه «{project.Industry}» جهت تقویت مرجعیت موضوعی",
            "بهینه‌سازی سرعت بارگذاری موبایل و فشرده‌سازی تصاویر به WebP برای برتری در شاخص‌های Core Web Vitals",
            "تقویت پروفایل لینک‌سازی و رپورتاژهای تخصصی صنعت برای جبران شکاف اعتبار دامنه"
        };

        return report;
    }

    private static List<CompetitorProfile> ExtractCompetitorsFromProject(ProjectProfile project)
    {
        var list = new List<CompetitorProfile>();
        var ownDomain = (project.Domain ?? string.Empty).Trim().ToLowerInvariant();

        void AddDomain(string rawDom)
        {
            var dom = (rawDom ?? string.Empty).Trim().ToLowerInvariant()
                .Replace("https://", "").Replace("http://", "").TrimEnd('/').TrimStart("www.".ToCharArray());
            if (dom.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) dom = dom[4..];
            var slash = dom.IndexOf('/');
            if (slash >= 0) dom = dom[..slash];
            if (string.IsNullOrWhiteSpace(dom) || !dom.Contains('.')) return;
            if (dom.Equals(ownDomain, StringComparison.OrdinalIgnoreCase)) return;
            if (list.Any(c => c.Domain.Equals(dom, StringComparison.OrdinalIgnoreCase))) return;

            list.Add(new CompetitorProfile
            {
                ProjectId = project.Id,
                Name = $"رقیب ثبت‌شده ({dom})",
                Domain = dom,
                ThreatLevel = ThreatLevel.Moderate
            });
        }

        if (project.CompetitorDomains != null)
        {
            foreach (var d in project.CompetitorDomains) AddDomain(d);
        }

        if (!string.IsNullOrWhiteSpace(project.Notes))
        {
            var matches = Regex.Matches(project.Notes, @"\b([a-zA-Z0-9-]+\.(?:com|ir|net|org|co|io))\b", RegexOptions.IgnoreCase);
            foreach (Match m in matches) AddDomain(m.Groups[1].Value);
        }

        return list;
    }

    private static List<CompetitorComparisonAxis> BuildAxes(ProjectProfile project, List<CompetitorProfile> competitors, GscPeriodSummary gsc)
    {
        var axes = new List<CompetitorComparisonAxis>();
        var ctrPct = gsc.AverageCtr * 100.0;
        var posScore = gsc.AveragePosition > 0 ? Math.Clamp(100.0 - (gsc.AveragePosition - 1.0) * 3.0, 35.0, 96.0) : 55.0;
        var shareScore = Math.Clamp(Math.Round(Math.Log10(Math.Max(10, gsc.TotalImpressions)) * 18.0, 1), 40.0, 95.0);
        var mobileShare = gsc.DeviceBreakdown.FirstOrDefault(d => d.Key.Equals("MOBILE", StringComparison.OrdinalIgnoreCase))?.SharePercentage ?? 70.0;

        // 1. Search Share of Voice (computed from real GSC impressions & position)
        var axis1 = new CompetitorComparisonAxis
        {
            AxisName = "سهم صدای جستجو (Search Share of Voice)",
            Description = "میزان دیده شدن در کوئری‌های اصلی صنعت و حجم ایمپرشن در مقایسه با رقبا",
            Weight = 1.2,
            OurScore = Math.Round((shareScore * 0.6) + (posScore * 0.4), 1)
        };
        foreach (var c in competitors)
        {
            var baseScore = c.IsLiveMeasured && c.TechnicalScore.HasValue ? c.TechnicalScore.Value * 0.92 : (c.DomainAuthority > 0 ? c.DomainAuthority * 0.95 : 55.0);
            axis1.CompetitorScores[c.Name] = Math.Clamp(Math.Round(baseScore, 1), 30.0, 95.0);
        }
        axis1.GapAnalysis = $"در دوره اخیر {gsc.TotalImpressions:N0} ایمپرشن و {gsc.TotalClicks:N0} کلیک با میانگین رتبه {gsc.AveragePosition.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} ثبت شده است.";
        axis1.TacticalCounterAction = $"ایجاد صفحات راهنمای خرید و مقایسه فنی در حوزه «{project.Industry}» برای جذب ترافیک غیربرندی.";
        axes.Add(axis1);

        // 2. Backlink Profile & Authority
        var axis2 = new CompetitorComparisonAxis
        {
            AxisName = "اعتبار دامنه و کیفیت بک‌لینک (Domain Authority)",
            Description = "تعداد دامنه‌های ارجاع‌دهنده معتبر و سیگنال‌های برند در صنعت",
            Weight = 1.0,
            OurScore = Math.Clamp(Math.Round(posScore * 0.72, 1), 40.0, 90.0)
        };
        foreach (var c in competitors)
        {
            axis2.CompetitorScores[c.Name] = c.IsLiveMeasured && c.TechnicalScore.HasValue
                ? Math.Round(c.TechnicalScore.Value * 0.85, 1)
                : (c.DomainAuthority > 0 ? c.DomainAuthority : 55.0);
        }
        axis2.GapAnalysis = "برخی پلتفرم‌ها و رقبای قدیمی‌تر به واسطه عمر دامنه و بک‌لینک‌های گسترده دارای اتوریتی بالاتر هستند.";
        axis2.TacticalCounterAction = "دریافت بک‌لینک‌های تخصصی از رسانه‌های صنعتی، اتحادیه‌ها و وب‌سایت‌های مرجع مرتبط.";
        axes.Add(axis2);

        // 3. Technical Architecture & Mobile Readiness
        var axis3 = new CompetitorComparisonAxis
        {
            AxisName = "معماری فنی و بهینه‌سازی موبایل (Core Web Vitals)",
            Description = "سرعت بارگذاری، سازگاری با موبایل و استانداردهای ساختار اسکیما",
            Weight = 1.1,
            OurScore = Math.Clamp(Math.Round(65.0 + (mobileShare * 0.25), 1), 60.0, 92.0)
        };
        foreach (var c in competitors)
        {
            if (c.IsLiveMeasured)
            {
                var speedBonus = c.ResponseTimeMs is > 0 and < 1200 ? 12.0 : (c.ResponseTimeMs is > 2500 ? -12.0 : 0.0);
                var measuredAxis3 = (c.TechnicalScore ?? 55.0) + speedBonus + (c.HasHttps ? 5.0 : -10.0);
                axis3.CompetitorScores[c.Name] = Math.Clamp(Math.Round(measuredAxis3, 1), 25.0, 98.0);
            }
            else
            {
                axis3.CompetitorScores[c.Name] = c.TechnicalScore ?? 55.0;
            }
        }
        axis3.GapAnalysis = $"سهم ترافیک موبایل {mobileShare.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}٪ است؛ پایداری و سرعت نسخه موبایل مزیت کلیدی تبدیل مشتری است.";
        axis3.TacticalCounterAction = "بهینه‌سازی تصاویر، فعال‌سازی کش سمت سرور و استفاده از فرمت‌های سبک رندر.";
        axes.Add(axis3);

        // 4. Semantic Keyword Coverage
        var queryDepthScore = Math.Clamp(50.0 + currentGscQueryCountScore(gsc), 45.0, 94.0);
        var axis4 = new CompetitorComparisonAxis
        {
            AxisName = "عمق پوشش معنایی محتوا (Semantic Content)",
            Description = "تنوع کوئری‌های رتبه‌دار و پاسخ جامع به نیازهای فنی خریداران",
            Weight = 1.0,
            OurScore = queryDepthScore
        };
        foreach (var c in competitors)
        {
            axis4.CompetitorScores[c.Name] = c.IsLiveMeasured
                ? Math.Clamp(Math.Round((c.TechnicalScore ?? 50.0) + (string.IsNullOrWhiteSpace(c.PageTitle) ? -10.0 : 8.0), 1), 30.0, 96.0)
                : (c.TechnicalScore ?? 55.0);
        }
        axis4.GapAnalysis = $"تعداد {gsc.TopQueries.Count} کوئری برتر فعال شناسایی شده؛ پوشش عبارات مقایسه‌ای و فنی جای رشد قابل توجهی دارد.";
        axis4.TacticalCounterAction = "تدوین مقالات فنی عمیق و صفحات مشخصات کامل محصولات/خدمات برای تسخیر عبارات دم‌دراز.";
        axes.Add(axis4);

        // 5. Market Reach & Geography
        var iranShare = gsc.CountryBreakdown.FirstOrDefault(c => c.Key.Equals("IRN", StringComparison.OrdinalIgnoreCase))?.SharePercentage ?? 50.0;
        var axis5 = new CompetitorComparisonAxis
        {
            AxisName = "نفوذ بازار هدف و سئوی منطقه‌ای",
            Description = "حضور در جستجوهای مستقیم ایران و ثبت معتبر کسب‌وکار در نقشه گوگل",
            Weight = 0.9,
            OurScore = Math.Clamp(Math.Round(55.0 + (posScore * 0.35), 1), 45.0, 92.0)
        };
        foreach (var c in competitors)
        {
            axis5.CompetitorScores[c.Name] = c.IsLiveMeasured
                ? Math.Clamp(Math.Round((c.Domain.EndsWith(".ir") ? 72.0 : 60.0) + (c.HasSchema ? 10.0 : 0.0), 1), 35.0, 95.0)
                : (c.TechnicalScore ?? 55.0);
        }
        axis5.GapAnalysis = $"سهم جستجوی مستقیم داخلی (IRN) معادل {iranShare.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}٪ ثبت شده است.";
        axis5.TacticalCounterAction = "تقویت سیگنال‌های جغرافیایی، تکمیل پروفایل Google Maps و دریافت نظرات مشتریان واقعی.";
        axes.Add(axis5);

        // 6. Intent & SERP Features (CTR-driven)
        var ctrScore = Math.Clamp(Math.Round(45.0 + ctrPct * 5.0, 1), 40.0, 95.0);
        var axis6 = new CompetitorComparisonAxis
        {
            AxisName = "جذابیت نتایج و نرخ کلیک (SERP & CTR)",
            Description = "بهره‌گیری از اسکیماهای Product / FAQ و بهینه‌سازی تگ عنوان برای جذب کلیک",
            Weight = 0.8,
            OurScore = ctrScore
        };
        foreach (var c in competitors)
        {
            axis6.CompetitorScores[c.Name] = c.IsLiveMeasured
                ? Math.Clamp(Math.Round((c.TechnicalScore ?? 50.0) * 0.8 + (c.HasSchema ? 16.0 : 0.0), 1), 30.0, 96.0)
                : (c.TechnicalScore ?? 55.0);
        }
        axis6.GapAnalysis = $"نرخ کلیک میانگین فعلی {ctrPct.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}٪ است.";
        axis6.TacticalCounterAction = "تزریق اسکیماهای Product و FAQPage در صفحات اصلی و بازنویسی عنوان‌های جذاب با ذکر مزیت رقابتی.";
        axes.Add(axis6);

        return axes;
    }

    private static double currentGscQueryCountScore(GscPeriodSummary gsc) => Math.Min(42.0, gsc.TopQueries.Count * 1.4);

    private static List<CompetitorProfile> GenerateDefaultCompetitors(ProjectProfile project)
        => new List<CompetitorProfile>();
}
