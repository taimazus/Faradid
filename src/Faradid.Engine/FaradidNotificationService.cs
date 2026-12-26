using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faradid.Engine;

public sealed class FaradidNotificationService : INotificationService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<FaradidNotificationService> _logger;

    public FaradidNotificationService(
        HttpClient http,
        IConfiguration config,
        ILogger<FaradidNotificationService> logger)
    {
        _http = http;
        _config = config;
        _logger = logger;
    }

    public async Task NotifyCriticalAlarmsAsync(
        ProjectProfile project,
        IReadOnlyList<SeoAlertLog> newAlarms,
        CancellationToken ct = default)
    {
        if (newAlarms == null || newAlarms.Count == 0) return;

        var relevant = newAlarms
            .Where(a => a.Severity >= SeoAlertSeverity.Warning)
            .Take(5)
            .ToList();

        if (relevant.Count == 0) return;

        var sb = new StringBuilder();
        sb.AppendLine($"🔔 هشدار سئو فرادید برای «{project.Name}» ({project.Domain}):");
        foreach (var alarm in relevant)
        {
            sb.AppendLine($"• [{alarm.Severity}] {alarm.Title}: {alarm.Message}");
            if (!string.IsNullOrWhiteSpace(alarm.RecommendedAction))
            {
                sb.AppendLine($"  ↳ اقدام: {alarm.RecommendedAction}");
            }
        }

        await DispatchToAllEnabledChannelsAsync(
            $"هشدار سئو فرادید - {project.Domain}",
            sb.ToString(),
            project.OwnerEmail,
            ct);
    }

    public async Task NotifyScheduledReportAsync(FaradidMasterReport report, CancellationToken ct = default)
    {
        var gsc = report.CurrentPeriod;
        var summaryText = $@"📊 کارنامه دوره‌ای سئو فرادید برای «{report.Project.Name}» ({report.Project.Domain}) آماده شد:
• کلیک ارگانیک: {gsc.TotalClicks:N0}
• ایمپرشن: {gsc.TotalImpressions:N0}
• نرخ کلیک (CTR): {(gsc.AverageCtr * 100).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}%
• میانگین رتبه: {gsc.AveragePosition.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}
• وضعیت اتصال سرچ کنسول: {(gsc.IsLiveData ? "متصل (داده واقعی)" : "در انتظار اتصال")}";

        await DispatchToAllEnabledChannelsAsync(
            $"کارنامه سئو {report.Project.Domain}",
            summaryText,
            report.Project.OwnerEmail,
            ct);
    }

    private bool IsEnabled(string key) => bool.TryParse(_config[key], out var b) && b;

    private async Task DispatchToAllEnabledChannelsAsync(
        string subject,
        string message,
        string? projectOwnerEmail,
        CancellationToken ct)
    {
        // 1. Telegram
        if (IsEnabled("Notifications:Telegram:Enabled"))
        {
            var token = _config["Notifications:Telegram:BotToken"];
            var chatId = _config["Notifications:Telegram:ChatId"];
            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(chatId))
            {
                await SendBotMessageAsync(
                    "Telegram",
                    $"https://api.telegram.org/bot{token.Trim()}/sendMessage",
                    chatId.Trim(),
                    message,
                    ct);
            }
        }

        // 2. Bale
        if (IsEnabled("Notifications:Bale:Enabled"))
        {
            var token = _config["Notifications:Bale:BotToken"];
            var chatId = _config["Notifications:Bale:ChatId"];
            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(chatId))
            {
                await SendBotMessageAsync(
                    "Bale",
                    $"https://tapi.bale.ai/bot{token.Trim()}/sendMessage",
                    chatId.Trim(),
                    message,
                    ct);
            }
        }

        // 3. SMTP Email
        if (IsEnabled("Notifications:Email:Enabled"))
        {
            await SendEmailAsync(subject, message, projectOwnerEmail, ct);
        }
    }

    private async Task SendBotMessageAsync(string channelName, string url, string chatId, string text, CancellationToken ct)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { chat_id = chatId, text });
            using var resp = await _http.PostAsync(url, new StringContent(payload, Encoding.UTF8, "application/json"), ct);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("{Channel} notification returned HTTP {Status}: {Body}", channelName, resp.StatusCode, body);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed dispatching {Channel} notification.", channelName);
        }
    }

    private async Task SendEmailAsync(string subject, string bodyText, string? projectOwnerEmail, CancellationToken ct)
    {
        var host = _config["Notifications:Email:SmtpHost"];
        var fromAddress = _config["Notifications:Email:FromAddress"];
        var configuredRecipients = _config["Notifications:Email:ToAddresses"];

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(fromAddress))
        {
            _logger.LogWarning("Email notifications enabled but SmtpHost or FromAddress is missing.");
            return;
        }

        var recipients = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredRecipients))
        {
            recipients.AddRange(configuredRecipients.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(projectOwnerEmail) && !recipients.Contains(projectOwnerEmail, StringComparer.OrdinalIgnoreCase))
        {
            recipients.Add(projectOwnerEmail.Trim());
        }
        if (recipients.Count == 0) return;

        try
        {
            var port = int.TryParse(_config["Notifications:Email:SmtpPort"], out var parsedPort) ? parsedPort : 587;
            var enableSsl = !bool.TryParse(_config["Notifications:Email:EnableSsl"], out var parsedSsl) || parsedSsl;
            var user = _config["Notifications:Email:Username"];
            var pass = _config["Notifications:Email:Password"];

            using var smtp = new SmtpClient(host.Trim(), port)
            {
                EnableSsl = enableSsl,
                Timeout = 15000
            };

            if (!string.IsNullOrWhiteSpace(user))
            {
                smtp.Credentials = new NetworkCredential(user.Trim(), pass ?? string.Empty);
            }

            using var mail = new MailMessage
            {
                From = new MailAddress(fromAddress.Trim(), "سامانه دیده‌بانی سئو فرادید"),
                Subject = subject,
                Body = bodyText,
                IsBodyHtml = false,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            foreach (var r in recipients)
            {
                mail.To.Add(r);
            }

            await smtp.SendMailAsync(mail, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed sending SMTP notification email to {Host}", host);
        }
    }
}
