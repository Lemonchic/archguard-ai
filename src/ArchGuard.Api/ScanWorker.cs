using System.Text.Json;
using System.Threading.Channels;
using ArchGuard.Application;
using ArchGuard.Domain;
using ArchGuard.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ArchGuard.Api;

[Authorize]
public sealed class ProgressHub : Hub;

public record Job(Guid Id, Source[] Files);

public sealed class ScanWorker(Channel<Job> jobs, IServiceScopeFactory scopes, IHubContext<ProgressHub> hub,
    ILogger<ScanWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in jobs.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessAsync(job, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Scan {ScanId} failed ({ExceptionType})", job.Id, ex.GetType().Name);
                try
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ArchDb>();
                    var scan = await db.Scans.SingleAsync(s => s.Id == job.Id, stoppingToken);
                    if (scan.State == ScanState.Completed) continue;
                    scan.State = ScanState.Failed;
                    scan.Finished = DateTimeOffset.UtcNow;
                    scan.Error = ex is InvalidDataException ? ex.Message : "Аудит перервано. Перевірте джерела та доступність моделі.";
                    await SaveAsync(db, scan, stoppingToken);
                }
                catch (Exception failure)
                {
                    logger.LogError("Failed to record status for {ScanId} ({Type})", job.Id, failure.GetType().Name);
                }
            }
        }
    }

    async Task ProcessAsync(Job job, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchDb>();
        var audit = scope.ServiceProvider.GetRequiredService<Audit>();
        var scan = await db.Scans.SingleAsync(s => s.Id == job.Id, ct);
        var policy = JsonSerializer.Deserialize<Policy>(scan.PolicyJson, Wire.Json)!;
        ArchIR? baseline = null;
        if (scan.BaselineId != null)
        {
            var json = await db.Scans.Where(s => s.Id == scan.BaselineId && s.ProjectId == scan.ProjectId)
                .Select(s => s.ReportJson).SingleAsync(ct);
            baseline = JsonSerializer.Deserialize<Report>(json!, Wire.Json)!.Model;
        }
        scan.State = ScanState.Running;
        var report = await audit.RunAsync(job.Files, policy, scan.Mode, baseline, scan.Roots, async percent =>
        {
            scan.Progress = percent;
            await SaveAsync(db, scan, ct);
        }, ct);
        scan.ReportJson = JsonSerializer.Serialize(report, Wire.Json);
        scan.State = ScanState.Completed;
        scan.Health = report.Scores.Health;
        scan.Readiness = report.Scores.Readiness;
        scan.Issues = report.Findings.Length;
        scan.Debt = report.Scores.Debt;
        scan.Finished = DateTimeOffset.UtcNow;
        scan.Progress = 100;
        await SaveAsync(db, scan, ct);
    }

    async Task SaveAsync(ArchDb db, Scan scan, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        try
        {
            await hub.Clients.All.SendAsync("Progress", new { scan.Id, scan.ProjectId, scan.Progress, state = scan.State.ToString() }, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Progress unavailable for {ScanId} ({Type})", scan.Id, ex.GetType().Name);
        }
    }
}
