using System.Text.Json.Serialization;
using System.Threading.Channels;
using ArchGuard.AI;
using ArchGuard.Api;
using ArchGuard.Application;
using ArchGuard.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;
services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MemoryBufferThreshold = ArchGuard.Analyzer.Input.MaxBytes);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 21 * 1024 * 1024);
services.AddDbContext<ArchDb>(options => options.UseNpgsql(
    builder.Configuration.GetConnectionString("ArchGuard") ?? throw new InvalidOperationException("Set ConnectionStrings__ArchGuard.")));
services.AddScoped<IReviewCache>(sp => sp.GetRequiredService<ArchDb>());
services.AddScoped<Audit>();
ModelClient.Register(services, AiSettings.FromEnvironment());
Accounts.Register(builder);
services.AddHttpClient<Uploads>(c =>
{
    c.Timeout = TimeSpan.FromSeconds(45);
    c.MaxResponseContentBufferSize = ArchGuard.Analyzer.Input.MaxBytes;
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ArchGuard/1.0");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
services.AddSingleton(Channel.CreateBounded<Job>(new BoundedChannelOptions(4) { SingleReader = true }));
services.AddHostedService<ScanWorker>();
services.AddSignalR();
services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
});
services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddFixedWindowLimiter("login", x => { x.Window = TimeSpan.FromMinutes(1); x.PermitLimit = 20; });
    o.AddConcurrencyLimiter("uploads", x => { x.PermitLimit = 2; x.QueueLimit = 0; });
});
services.AddOpenApi(o => o.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "ArchGuard AI";
    document.Components ??= new();
    document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
    {
        ["Bearer"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" }
    };
    document.Security = [new() { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] }];
    return Task.CompletedTask;
}));

var app = builder.Build();
if (Directory.Exists(app.Environment.WebRootPath))
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    try { await next(); }
    catch (InvalidDataException ex) when (!context.Response.HasStarted)
    {
        await Results.Problem(statusCode: 400, detail: ex.Message).ExecuteAsync(context);
    }
    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
    {
        await Results.Problem(statusCode: 409, detail: "Ця назва вже використовується.").ExecuteAsync(context);
    }
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapOpenApi();
app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "ArchGuard AI v1"));
app.MapGet("/health", async (ArchDb db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ok" }) : Results.StatusCode(503))
    .WithSummary("Перевірити підключення до PostgreSQL").Produces(200).Produces(503);
app.MapHub<ProgressHub>("/hub/progress", o => o.CloseOnAuthenticationExpiration = true);
Accounts.Map(app);
Projects.Map(app);
Demo.Map(app);
await Accounts.Initialize(app);
await app.RunAsync();
