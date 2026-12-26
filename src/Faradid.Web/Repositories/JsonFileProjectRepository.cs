using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faradid.AI;
using Faradid.Core.Enums;
using Faradid.Core.Interfaces;
using Faradid.Core.Models;
using Faradid.Engine;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace Faradid.Web.Repositories;

public sealed class JsonFileProjectRepository : IProjectRepository
{
    private readonly string _projectsFilePath;
    private readonly string _reportsDirectory;
    private readonly ILogger<JsonFileProjectRepository> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _reportLock = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public JsonFileProjectRepository(IWebHostEnvironment env, ILogger<JsonFileProjectRepository> logger)
    {
        _logger = logger;
        var appData = Path.Combine(env.ContentRootPath, "App_Data");
        if (!Directory.Exists(appData))
        {
            Directory.CreateDirectory(appData);
        }

        _projectsFilePath = Path.Combine(appData, "projects.json");
        _reportsDirectory = Path.Combine(appData, "reports");

        if (!Directory.Exists(_reportsDirectory))
        {
            Directory.CreateDirectory(_reportsDirectory);
        }

        InitializeSeedProjects();
    }

    private void InitializeSeedProjects()
    {
        try
        {
            var seedProjects = GetInitialProjectList();

            if (!File.Exists(_projectsFilePath))
            {
                var json = JsonSerializer.Serialize(seedProjects, JsonOptions);
                File.WriteAllText(_projectsFilePath, json);
                return;
            }

            // If file exists, ensure all initial projects have correct owners
            var existingJson = File.ReadAllText(_projectsFilePath);
            var existingList = JsonSerializer.Deserialize<List<ProjectProfile>>(existingJson, JsonOptions) ?? new List<ProjectProfile>();
            var modified = false;

            foreach (var seed in seedProjects)
            {
                var match = existingList.FirstOrDefault(p => p.Id == seed.Id || p.Domain.Equals(seed.Domain, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    existingList.Add(seed);
                    modified = true;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(match.OwnerUsername))
                    {
                        match.OwnerUsername = seed.OwnerUsername;
                        match.OwnerEmail = seed.OwnerEmail;
                        modified = true;
                    }
                    if (string.IsNullOrWhiteSpace(match.TargetReportPath) || match.TargetReportPath.StartsWith("F:", StringComparison.OrdinalIgnoreCase))
                    {
                        match.TargetReportPath = seed.TargetReportPath;
                        modified = true;
                    }
                    if (match.Domain.Equals("yonarak.ir", StringComparison.OrdinalIgnoreCase) &&
                        match.Industry.Contains("کفسابی", StringComparison.OrdinalIgnoreCase))
                    {
                        match.Name = seed.Name;
                        match.ClientName = seed.ClientName;
                        match.Industry = seed.Industry;
                        match.Notes = seed.Notes;
                        modified = true;
                    }
                    if (match.Domain.Equals("spinora.ir", StringComparison.OrdinalIgnoreCase) &&
                        (match.Industry.Contains("سیسمونی", StringComparison.OrdinalIgnoreCase) ||
                         match.Industry.Contains("کالسکه", StringComparison.OrdinalIgnoreCase) ||
                         match.ClientName.Contains("سیسمونی", StringComparison.OrdinalIgnoreCase) ||
                         match.ClientName.Contains("نوزاد", StringComparison.OrdinalIgnoreCase) ||
                         match.Notes.Contains("مادر و کودک", StringComparison.OrdinalIgnoreCase)))
                    {
                        match.Name = seed.Name;
                        match.ClientName = seed.ClientName;
                        match.Industry = seed.Industry;
                        match.Notes = seed.Notes;
                        modified = true;
                    }
                }
            }

            if (modified)
            {
                File.WriteAllText(_projectsFilePath, JsonSerializer.Serialize(existingList, JsonOptions));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize or update seed projects in {Path}", _projectsFilePath);
        }
    }

    // Fake/preset report seeding intentionally removed to guarantee 100% authentic reports only.

    private static List<ProjectProfile> GetInitialProjectList()
    {
        return new List<ProjectProfile>
        {
            new()
            {
                Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Name = "راهکار الکترونیک سهند",
                Domain = "irres.ir",
                ClientName = "شرکت راهکار الکترونیک سهند",
                Industry = "طراحی نرم‌افزار سازمانی و هوشمندسازی صنعتی",
                LocalSourcePath = @"F:\Projects\Irres.ir",
                TargetReportPath = @"App_Data/exports/irres",
                Notes = "سامانه مرکزی و اتوماسیون تردد پرسنلی و سیستم‌های مدیریت پسماند",
                OwnerUsername = "irres",
                OwnerEmail = "info@irres.ir",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-60),
                UpdatedAtUtc = DateTime.UtcNow
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                Name = "یونارک صنعتی (yonarak.ir)",
                Domain = "yonarak.ir",
                ClientName = "شرکت امین صنعت اورین",
                Industry = "تولید قطعات خودرویی و ماشین‌کاری CNC",
                LocalSourcePath = @"F:\Projects\yonarak.ir",
                TargetReportPath = @"App_Data/exports/yonarak-ir",
                Notes = "پرتال صنعتی شرکت امین صنعت اورین (.ir)",
                OwnerUsername = "yonarak",
                OwnerEmail = "manager@yonarak.ir",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-45),
                UpdatedAtUtc = DateTime.UtcNow
            },
            new()
            {
                Id = Guid.Parse("66666666-6666-6666-6666-666666666666"),
                Name = "یونارک دیسک تراش (yonarak.com)",
                Domain = "yonarak.com",
                ClientName = "شرکت امین صنعت اورین",
                Industry = "اولین تولیدکننده دیسک تراش در ایران",
                LocalSourcePath = @"F:\Projects\yonarak.com",
                TargetReportPath = @"App_Data/exports/yonarak-com",
                Notes = "اولین تولیدکننده دستگاه دیسک تراش روکار و رومیزی در ایران (.com)",
                OwnerUsername = "yonarak",
                OwnerEmail = "manager@yonarak.ir",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-35),
                UpdatedAtUtc = DateTime.UtcNow
            },
            new()
            {
                Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
                Name = "آسا زیست تبریز",
                Domain = "asazist.com",
                ClientName = "شرکت مدیریت پسماند آسا زیست",
                Industry = "بی‌خطرسازی و امحای پسماندهای عفونی و پزشکی",
                LocalSourcePath = @"F:\Projects\Asazist",
                TargetReportPath = @"App_Data/exports/asazist",
                Notes = "قراردادهای بیمارستانی و سلامت محیط زیست",
                OwnerUsername = "asazist",
                OwnerEmail = "info@asazist.com",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-40),
                UpdatedAtUtc = DateTime.UtcNow
            },
            new()
            {
                Id = Guid.Parse("44444444-4444-4444-4444-444444444444"),
                Name = "اسپینورا (Spinora)",
                Domain = "spinora.ir",
                ClientName = "پلتفرم گردونه شانس آنلاین اسپینورا",
                Industry = "ساخت گردونه شانس آنلاین، گیمیفیکیشن و افزایش فروش فروشگاه‌ها",
                LocalSourcePath = @"F:\Projects\Spinora.ir",
                TargetReportPath = @"App_Data/exports/spinora",
                Notes = "پلتفرم ساخت گردونه شانس آنلاین و کمپین‌های بازاریابی تعاملی برای سایت، فروشگاه اینترنتی و اینستاگرام",
                OwnerUsername = "spinora",
                OwnerEmail = "support@spinora.ir",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-30),
                UpdatedAtUtc = DateTime.UtcNow
            },
            new()
            {
                Id = Guid.Parse("55555555-5555-5555-5555-555555555555"),
                Name = "تعمیر تلویزیون تبریز",
                Domain = "tbztvrepair.ir",
                ClientName = "مرکز تخصصی تعمیرات صوتی تصویری تبریز",
                Industry = "تعمیر تخصصی بک‌لایت و پنل تلویزیون",
                LocalSourcePath = @"F:\Projects\TabrizTv",
                TargetReportPath = @"App_Data/exports/tbztvrepair",
                Notes = "سرویس فوری در محل و گارانتی تعویض قطعات اصلی",
                OwnerUsername = "tbztv",
                OwnerEmail = "service@tbztvrepair.ir",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-20),
                UpdatedAtUtc = DateTime.UtcNow
            }
        };
    }

    public async Task<IReadOnlyList<ProjectProfile>> GetAllProjectsAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!File.Exists(_projectsFilePath)) return Array.Empty<ProjectProfile>();
            var json = await File.ReadAllTextAsync(_projectsFilePath, ct);
            var list = JsonSerializer.Deserialize<List<ProjectProfile>>(json, JsonOptions) ?? new List<ProjectProfile>();
            var modified = false;
            foreach (var p in list)
            {
                if (string.IsNullOrWhiteSpace(p.ClientPortalToken))
                {
                    p.ClientPortalToken = Guid.NewGuid().ToString("N");
                    modified = true;
                }
            }
            if (modified)
            {
                await File.WriteAllTextAsync(_projectsFilePath, JsonSerializer.Serialize(list, JsonOptions), ct);
            }
            return list;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read projects from {Path}", _projectsFilePath);
            return Array.Empty<ProjectProfile>();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<ProjectProfile?> GetProjectByIdAsync(Guid id, CancellationToken ct = default)
    {
        var all = await GetAllProjectsAsync(ct);
        return all.FirstOrDefault(p => p.Id == id);
    }

    public async Task SaveProjectAsync(ProjectProfile project, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var list = new List<ProjectProfile>();
            if (File.Exists(_projectsFilePath))
            {
                var currentJson = await File.ReadAllTextAsync(_projectsFilePath, ct);
                list = JsonSerializer.Deserialize<List<ProjectProfile>>(currentJson, JsonOptions) ?? new List<ProjectProfile>();
            }

            var existingIndex = list.FindIndex(p => p.Id == project.Id);
            if (existingIndex >= 0)
            {
                project.UpdatedAtUtc = DateTime.UtcNow;
                list[existingIndex] = project;
            }
            else
            {
                list.Add(project);
            }

            var updatedJson = JsonSerializer.Serialize(list, JsonOptions);
            await File.WriteAllTextAsync(_projectsFilePath, updatedJson, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteProjectAsync(Guid id, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!File.Exists(_projectsFilePath)) return;
            var currentJson = await File.ReadAllTextAsync(_projectsFilePath, ct);
            var list = JsonSerializer.Deserialize<List<ProjectProfile>>(currentJson, JsonOptions) ?? new List<ProjectProfile>();
            list.RemoveAll(p => p.Id == id);
            var updatedJson = JsonSerializer.Serialize(list, JsonOptions);
            await File.WriteAllTextAsync(_projectsFilePath, updatedJson, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveReportAsync(FaradidMasterReport report, CancellationToken ct = default)
    {
        await _reportLock.WaitAsync(ct);
        try
        {
            var file = Path.Combine(_reportsDirectory, $"{report.ReportId}.json");
            var json = JsonSerializer.Serialize(report, JsonOptions);
            await File.WriteAllTextAsync(file, json, ct);
        }
        finally
        {
            _reportLock.Release();
        }
    }

    public async Task<FaradidMasterReport?> GetReportByIdAsync(Guid reportId, CancellationToken ct = default)
    {
        await _reportLock.WaitAsync(ct);
        try
        {
            var file = Path.Combine(_reportsDirectory, $"{reportId}.json");
            if (!File.Exists(file)) return null;

            var json = await File.ReadAllTextAsync(file, ct);
            return JsonSerializer.Deserialize<FaradidMasterReport>(json, JsonOptions);
        }
        finally
        {
            _reportLock.Release();
        }
    }

    public async Task<IReadOnlyList<FaradidMasterReport>> GetReportsByProjectIdAsync(Guid projectId, CancellationToken ct = default)
    {
        await _reportLock.WaitAsync(ct);
        try
        {
            var list = new List<FaradidMasterReport>();
            var files = Directory.GetFiles(_reportsDirectory, "*.json");

            foreach (var f in files)
            {
                try
                {
                    var json = await File.ReadAllTextAsync(f, ct);
                    var r = JsonSerializer.Deserialize<FaradidMasterReport>(json, JsonOptions);
                    if (r != null && r.Project?.Id == projectId)
                    {
                        list.Add(r);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to parse report file {File}", f);
                }
            }

            return list.OrderByDescending(r => r.GeneratedAtUtc).ToList();
        }
        finally
        {
            _reportLock.Release();
        }
    }
}
