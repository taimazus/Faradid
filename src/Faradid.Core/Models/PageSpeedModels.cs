using System;

namespace Faradid.Core.Models;

public sealed class PageSpeedMetrics
{
    public string Strategy { get; set; } = "mobile";
    public int PerformanceScore { get; set; }
    public double LcpSeconds { get; set; }
    public double Cls { get; set; }
    public double FcpSeconds { get; set; }
    public double TtfbMs { get; set; }
    public bool IsLiveData { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class PageSpeedSummary
{
    public string Domain { get; set; } = string.Empty;
    public DateTime MeasuredAtUtc { get; set; } = DateTime.UtcNow;
    public PageSpeedMetrics? Mobile { get; set; }
    public PageSpeedMetrics? Desktop { get; set; }
}
