using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;
using ArchGuard.AI;
using ArchGuard.Application;
using ArchGuard.Domain;
using ArchGuard.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ArchGuard.Api;

public record ProjectName(string Name);
public record UploadForm(IFormFile? File, string? Repository, string? Mode, Guid? BaselineId, string? Roots);

public static class Projects
{
    static object View(Project p) => new
    {
        p.Id, p.Name, p.Created, policy = JsonSerializer.Deserialize<Policy>(p.PolicyJson, Wire.Json)
    };

    static IQueryable<object> Summaries(IQueryable<Scan> scans) => scans.Select(s => new
    {
        s.Id, s.ProjectId, s.BaselineId, s.FileName, s.Sha256, s.Roots, s.Created, s.Finished,
        s.State, s.Mode, s.Progress, s.Health, s.Readiness, s.Debt, s.Issues, s.Error
    });

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/workspace", (AiSettings ai, ClaimsPrincipal user) => new
        {
            name = user.Identity!.Name, role = user.FindFirstValue("role"),
            ai.Provider, ai.Model, policy = Policy.Default
        }).WithSummary("Отримати поточну роль, модель і стандартні правила");
        api.MapGet("/projects", async (ArchDb db, CancellationToken ct) =>
            (await db.Projects.AsNoTracking().OrderByDescending(p => p.Created).ToArrayAsync(ct)).Select(View))
            .WithSummary("Переглянути проєкти команди");
        api.MapPost("/projects", async (ProjectName input, ArchDb db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 80 || input.Name.Any(char.IsControl))
                throw new InvalidDataException("Укажіть назву проєкту до 80 символів.");
            var p = new Project { Name = input.Name.Trim(), PolicyJson = JsonSerializer.Serialize(Policy.Default, Wire.Json) };
            db.Add(p);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/projects/{p.Id}", View(p));
        }).RequireAuthorization("manage").WithSummary("Створити проєкт зі стандартними правилами").Produces(201).ProducesProblem(409);

        api.MapGet("/projects/{id:guid}", async (Guid id, ArchDb db, CancellationToken ct) =>
            await db.Projects.FindAsync([id], ct) is { } p ? Results.Ok(View(p)) : Results.NotFound())
            .WithSummary("Отримати проєкт і його політику").Produces(200).Produces(404);
        api.MapPut("/projects/{id:guid}/policy", async (Guid id, Policy policy, ArchDb db, CancellationToken ct) =>
        {
            policy.Validate();
            var p = await db.Projects.FindAsync([id], ct);
            if (p == null) return Results.NotFound();
            p.PolicyJson = JsonSerializer.Serialize(policy, Wire.Json);
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(p));
        }).RequireAuthorization("manage").WithSummary("Зберегти політику для майбутніх сканувань").Produces(200).ProducesProblem(400);
        api.MapPost("/inspect", async (HttpRequest request, Uploads uploads, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest();
            var upload = await uploads.ReadAsync(await request.ReadFormAsync(ct), ct);
            return Results.Ok(new
            {
                upload.Sha256, count = upload.Files.Length,
                roots = upload.Files.Select(f => f.Path).Where(s => s.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).Order()
            });
        }).Accepts<UploadForm>("multipart/form-data").RequireRateLimiting("uploads")
            .WithSummary("Переглянути контрольну суму й доступні корені .csproj").Produces(200).ProducesProblem(400);

        api.MapPost("/projects/{id:guid}/scans", Enqueue).Accepts<UploadForm>("multipart/form-data").RequireRateLimiting("uploads")
            .WithSummary("Додати знімок у чергу сканувань").Produces(202).ProducesProblem(400).Produces(429);
        api.MapGet("/projects/{id:guid}/scans", async (Guid id, int? limit, int? offset, ArchDb db, CancellationToken ct) =>
            await Summaries(db.Scans.Where(s => s.ProjectId == id).OrderByDescending(s => s.Created)
                .Skip(Math.Max(offset ?? 0, 0)).Take(Math.Clamp(limit ?? 100, 1, 200))).ToListAsync(ct))
            .WithSummary("Отримати історію проєкту від нових знімків до старих");
        api.MapGet("/scans/{id:guid}", async (Guid id, ArchDb db, CancellationToken ct) =>
            await Summaries(db.Scans.Where(s => s.Id == id)).SingleOrDefaultAsync(ct) is { } row
                ? Results.Ok(row) : Results.NotFound()).WithSummary("Перевірити стан сканування").Produces(200).Produces(404);
        api.MapGet("/scans/{id:guid}/report", async (Guid id, bool? download, ArchDb db, HttpResponse response, CancellationToken ct) =>
        {
            var json = await db.Scans.Where(s => s.Id == id).Select(s => s.ReportJson).SingleOrDefaultAsync(ct);
            if (json == null) return Results.NotFound();
            if (download == true) response.Headers.ContentDisposition = $"attachment; filename=archguard-{id}.json";
            return Results.Text(json, "application/json");
        }).WithSummary("Завантажити результат аудиту з моделлю ArchIR").Produces<Report>().Produces(404);
        api.MapGet("/scans/{id:guid}/compare/{before:guid}", async (Guid id, Guid before, ArchDb db, CancellationToken ct) =>
        {
            var pair = await db.Scans.Where(s => (s.Id == before || s.Id == id) && s.State == ScanState.Completed)
                .Select(s => new { s.Id, s.ProjectId, s.ReportJson }).ToArrayAsync(ct);
            if (pair.Length != 2 || pair[0].ProjectId != pair[1].ProjectId) return Results.NotFound();
            Report Get(Guid key) => JsonSerializer.Deserialize<Report>(pair.Single(s => s.Id == key).ReportJson!, Wire.Json)!;
            return Results.Ok(Audit.Compare(Get(before), Get(id)));
        }).WithSummary("Порівняти два завершені сканування одного проєкту").Produces<Delta>().Produces(404);
    }

    static async Task<IResult> Enqueue(Guid id, HttpRequest request, ArchDb db, Uploads uploads,
        Channel<Job> jobs, AiSettings ai, ClaimsPrincipal user, CancellationToken ct)
    {
        var p = await db.Projects.FindAsync([id], ct);
        if (p == null) return Results.NotFound();
        if (!request.HasFormContentType) return Results.BadRequest();
        var form = await request.ReadFormAsync(ct);
        var mode = form["mode"].ToString() switch
        {
            "" or "Static" => Mode.Static, "Hybrid" => Mode.Hybrid, "Ai" => Mode.Ai,
            _ => throw new InvalidDataException("Невідомий режим аналізу.")
        };
        if (mode != Mode.Static && ai.Provider is "Disabled" or "Mock")
            throw new InvalidDataException("У цьому середовищі не підключена модель ШІ.");
        var upload = await uploads.ReadAsync(form, ct);
        var roots = form["roots"].ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        if (roots.Length > 512 || roots.Any(r => !r.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !upload.Files.Any(f => f.Path == r)))
            throw new InvalidDataException("Виберіть наявні корені .csproj.");
        Guid? baseline = null;
        if (!string.IsNullOrEmpty(form["baselineId"]))
        {
            if (!Guid.TryParse(form["baselineId"], out var previous))
                throw new InvalidDataException("Некоректний ідентифікатор базової версії.");
            var old = await db.Scans.Where(s => s.Id == previous && s.ProjectId == id && s.State == ScanState.Completed)
                .Select(s => new { s.Roots }).SingleOrDefaultAsync(ct);
            if (old == null || !old.Roots.SequenceEqual(roots))
                throw new InvalidDataException("Виберіть завершений аналіз цього проєкту з тим самим набором коренів.");
            baseline = previous;
        }
        var scan = new Scan
        {
            ProjectId = id, AccountId = Guid.Parse(user.FindFirstValue("sub")!), Mode = mode, FileName = upload.Name,
            Sha256 = upload.Sha256, PolicyJson = p.PolicyJson, BaselineId = baseline, Roots = roots
        };
        db.Scans.Add(scan);
        await db.SaveChangesAsync(CancellationToken.None);
        if (!jobs.Writer.TryWrite(new(scan.Id, upload.Files)))
        {
            scan.State = ScanState.Failed;
            scan.Error = "Черга заповнена. Спробуйте пізніше.";
            scan.Finished = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            return Results.Problem(statusCode: 429, detail: scan.Error);
        }
        return Results.Accepted($"/api/scans/{scan.Id}", new { scan.Id, scan.ProjectId, scan.State, scan.Progress });
    }
}
