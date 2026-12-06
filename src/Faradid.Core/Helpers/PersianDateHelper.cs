using System;
using System.Globalization;
using System.Text;

namespace Faradid.Core.Helpers;

public static class PersianDateHelper
{
    private static readonly PersianCalendar Calendar = new();
    private static readonly TimeSpan IranOffset = TimeSpan.FromMinutes(210); // UTC+03:30

    private static readonly string[] MonthNames =
    {
        "فروردین", "اردیبهشت", "خرداد",
        "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر",
        "دی", "بهمن", "اسفند"
    };

    public static DateTime ToIranTime(DateTime dateTime)
    {
        var utc = dateTime.Kind == DateTimeKind.Utc
            ? dateTime
            : (dateTime.Kind == DateTimeKind.Local ? dateTime.ToUniversalTime() : DateTime.SpecifyKind(dateTime, DateTimeKind.Utc));
        return utc.Add(IranOffset);
    }

    public static string ToPersianDigits(string? input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch >= '0' && ch <= '9')
            {
                sb.Append((char)('۰' + (ch - '0')));
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    public static string GetMonthName(int persianMonth)
    {
        if (persianMonth < 1 || persianMonth > 12) return string.Empty;
        return MonthNames[persianMonth - 1];
    }

    public static (int Year, int Month, int Day) GetPersianYmd(DateTime utcOrUnspecified)
    {
        var ir = ToIranTime(utcOrUnspecified);
        return (Calendar.GetYear(ir), Calendar.GetMonth(ir), Calendar.GetDayOfMonth(ir));
    }

    public static string ToPersianDateString(DateTime utcOrUnspecified)
    {
        if (utcOrUnspecified == DateTime.MinValue) return "نامشخص";
        var (y, m, d) = GetPersianYmd(utcOrUnspecified);
        return ToPersianDigits($"{d} {GetMonthName(m)} {y}");
    }

    public static string ToPersianNumericDate(DateTime utcOrUnspecified)
    {
        if (utcOrUnspecified == DateTime.MinValue) return "نامشخص";
        var (y, m, d) = GetPersianYmd(utcOrUnspecified);
        return ToPersianDigits($"{y:0000}/{m:00}/{d:00}");
    }

    public static string ToPersianShortDate(DateTime utcOrUnspecified)
    {
        if (utcOrUnspecified == DateTime.MinValue) return "نامشخص";
        var (y, m, d) = GetPersianYmd(utcOrUnspecified);
        return ToPersianDigits($"{d} {GetMonthName(m)}");
    }

    public static string ToPersianYearMonthCode(DateTime utcOrUnspecified)
    {
        var (y, m, _) = GetPersianYmd(utcOrUnspecified);
        return $"{y:0000}/{m:00}";
    }

    public static string ToPersianMonthYear(DateTime utcOrUnspecified)
    {
        var (y, m, _) = GetPersianYmd(utcOrUnspecified);
        return ToPersianDigits($"{GetMonthName(m)} {y}");
    }

    public static string GetPersianYear(DateTime utcOrUnspecified)
    {
        var (y, _, _) = GetPersianYmd(utcOrUnspecified);
        return ToPersianDigits(y.ToString(CultureInfo.InvariantCulture));
    }

    public static string GetSeasonName(DateTime utcOrUnspecified)
    {
        var (_, m, _) = GetPersianYmd(utcOrUnspecified);
        return m switch
        {
            <= 3 => "بهار",
            <= 6 => "تابستان",
            <= 9 => "پاییز",
            _ => "زمستان"
        };
    }

    public static (int Year, int Month, string MonthName, string MonthYear) AddPersianMonths(DateTime utcOrUnspecified, int monthsToAdd)
    {
        var ir = ToIranTime(utcOrUnspecified);
        var shifted = Calendar.AddMonths(ir, monthsToAdd);
        var y = Calendar.GetYear(shifted);
        var m = Calendar.GetMonth(shifted);
        var name = GetMonthName(m);
        return (y, m, name, ToPersianDigits($"{name} {y}"));
    }

    public static string GetProjectAgeSummary(DateTime createdAtUtc, DateTime? referenceUtc = null)
    {
        var refTime = referenceUtc ?? DateTime.UtcNow;
        var days = Math.Max(0, (int)Math.Floor((refTime - createdAtUtc).TotalDays));
        if (days == 0)
        {
            return "ثبت‌شده امروز (تازه‌تاسیس)";
        }
        if (days < 30)
        {
            return $"{ToPersianDigits(days.ToString(CultureInfo.InvariantCulture))} روز از ثبت (کمتر از ۱ ماه)";
        }
        var months = days / 30;
        return $"{ToPersianDigits(months.ToString(CultureInfo.InvariantCulture))} ماه سابقه در سامانه";
    }
}
