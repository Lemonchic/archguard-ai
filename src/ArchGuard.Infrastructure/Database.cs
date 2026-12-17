using ArchGuard.Application;
using ArchGuard.Domain;
using Microsoft.EntityFrameworkCore;

namespace ArchGuard.Infrastructure;

public sealed class Account
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Role { get; set; }
    public string PasswordHash { get; set; } = "";
}

public sealed class Project
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public required string PolicyJson { get; set; }
}

public enum ScanState { Queued, Running, Completed, Failed }

public sealed class Scan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid AccountId { get; set; }
    public Guid? BaselineId { get; set; }
    public required string FileName { get; set; }
    public required string Sha256 { get; set; }
    public required string PolicyJson { get; set; }
    public string[] Roots { get; set; } = [];
    public Mode Mode { get; set; }
    public ScanState State { get; set; }
    public int Progress { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Finished { get; set; }
    public string? Error { get; set; }
    public int? Health { get; set; }
    public int? Readiness { get; set; }
    public int? Debt { get; set; }
    public int? Issues { get; set; }
    public string? ReportJson { get; set; }
}

public sealed class CachedResponse
{
    public required string Id { get; set; }
    public required string Json { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ArchDb(DbContextOptions<ArchDb> options) : DbContext(options), IReviewCache
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Scan> Scans => Set<Scan>();
    public DbSet<CachedResponse> Responses => Set<CachedResponse>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Account>().HasIndex(a => a.Name).IsUnique();
        b.Entity<Project>().HasIndex(p => p.Name).IsUnique();
        b.Entity<Project>().Property(p => p.PolicyJson).HasColumnType("jsonb");
        var scans = b.Entity<Scan>();
        scans.HasOne<Project>().WithMany().HasForeignKey(s => s.ProjectId);
        scans.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Restrict);
        scans.HasOne<Scan>().WithMany().HasForeignKey(s => s.BaselineId).OnDelete(DeleteBehavior.SetNull);
        scans.HasIndex(s => new { s.ProjectId, s.Created });
        scans.Property(s => s.Mode).HasConversion<string>();
        scans.Property(s => s.State).HasConversion<string>();
        scans.Property(s => s.PolicyJson).HasColumnType("jsonb");
        scans.Property(s => s.ReportJson).HasColumnType("jsonb");
        b.Entity<CachedResponse>().Property(r => r.Json).HasColumnType("jsonb");
    }

    public Task<string?> ReadAsync(string key, CancellationToken ct) =>
        Responses.Where(x => x.Id == key).Select(x => x.Json).SingleOrDefaultAsync(ct);

    public Task WriteAsync(string key, string json, CancellationToken ct) =>
        Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Responses" ("Id", "Json", "Created") VALUES ({key}, CAST({json} AS jsonb), {DateTimeOffset.UtcNow})
            ON CONFLICT ("Id") DO NOTHING
            """, ct);
}
