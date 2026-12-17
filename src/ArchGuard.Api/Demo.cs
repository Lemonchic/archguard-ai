using System.IO.Compression;
using System.Text;
using ArchGuard.Application;
using ArchGuard.Domain;

namespace ArchGuard.Api;

public static class Demo
{
    const int Count = 7;

    public static void Map(WebApplication app)
    {
        var revisions = new Lazy<Task<object[]>>(Build);
        app.MapGet("/api/demo", () => revisions.Value).WithSummary("Отримати сім демонстраційних знімків");
        app.MapPost("/api/demo/{version:int}/scan", async (int version, Policy policy, CancellationToken ct) =>
        {
            if (version is < 1 or > Count) return Results.NotFound();
            var baseline = version == 1 ? null : Analyzer.Extractor.Extract(Sources(version - 1), ct: ct);
            return Results.Ok(await new Audit().RunAsync(Sources(version), policy, baseline: baseline, ct: ct));
        }).RequireRateLimiting("uploads").WithSummary("Застосувати правила до демоверсії без збереження").Produces<Report>();
        app.MapGet("/api/demo/{version:int}.zip", (int version) =>
        {
            if (version is < 1 or > Count) return Results.NotFound();
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                foreach (var file in Sources(version))
                {
                    var entry = zip.CreateEntry(file.Path);
                    entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                    writer.Write(file.Text);
                }
            return Results.File(bytes.ToArray(), "application/zip", $"Mercury-v{version}.zip");
        }).WithSummary("Завантажити вихідні файли прикладу").Produces(200, contentType: "application/zip").Produces(404);
    }

    static async Task<object[]> Build()
    {
        var audit = new Audit();
        var policy = Policy.Default with
        {
            SyncPairs = [new("Orders", "Payments"), new("Payments", "Orders"), new("Orders", "Inventory"), new("Inventory", "Catalog")]
        };
        var revisions = new List<object>();
        Report? prior = null;
        for (var v = 1; v <= Count; v++)
        {
            var report = await audit.RunAsync(Sources(v), policy, baseline: prior?.Model);
            revisions.Add(new { version = v, report, delta = prior == null ? null : Audit.Compare(prior, report) });
            prior = report;
        }
        return revisions.ToArray();
    }

    // Синтетичні знімки для синтаксичного аудиту. Зовнішні бібліотеки та вузли мережі для демонстрації не потрібні.
    static Source[] Sources(int v)
    {
        var files = new List<Source>();
        void Add(string service, string name, string text)
        {
            files.Add(new($"{service}/{service}.Api.csproj", """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """));
            files.Add(new($"{service}/{name}.cs", text));
        }
        Add("Gateway", "Routes", """
            public class Gateway(HttpClient client)
            {
                public Task<HttpResponseMessage> Login() => client.GetAsync("http://identity/session");
                public Task<HttpResponseMessage> Menu() => client.GetAsync("http://catalog/menu");
                public Task<HttpResponseMessage> Checkout() => client.GetAsync("http://orders/current");
            }
            """);
        Add("Identity", "Session", $$"""
            public record SessionDto(Guid Id, string DisplayName);
            public class SessionController({{(v < 3 ? "IdentityDbContext db" : "ISessionService sessions")}}) : ControllerBase
            {
                [HttpGet("session"), ProducesResponseType(200)]
                public SessionDto Load() => Current();
            }
            """);
        Add("Catalog", "Products", $$"""
            public record ProductDto(string Sku, decimal Price, {{(v < 4 ? "object" : "string")}} Category);
            public class CatalogDbContext : DbContext
            {
                public DbSet<Product> Products { get; set; }
            }
            public class ProductSearch(HttpClient client)
            {
                public Task<HttpResponseMessage> Stock() => client.GetAsync("http://inventory/count");
            }
            """);
        Add("Inventory", "Warehouse", $$"""
            public record StockDto(string Sku, int Quantity);
            public class Warehouse(HttpClient client)
            {
                {{(v is 1 or 2 or 4 ? """public Task Recheck() => client.GetAsync("http://catalog/items");""" : "")}}
            }
            """);
        Add("Orders", "OrdersController", $$"""
            public record OrderDto(Guid Id, decimal Amount, object Attributes);

            [Route("api/orders")]
            public class OrdersController(CatalogDbContext catalog, HttpClient client, IBus bus) : ControllerBase
            {
                [HttpPost]
                public async Task<OrderDto> Place(OrderDto request)
                {
                    await client.PostAsync("http://payments/capture", null);
                    {{(v < 6 ? """await client.GetAsync("http://inventory/reserve");""" : "")}}
                    await bus.Publish(new OrderPlacedEvent(request.Id));
                    return request;
                }
            }
            """);
        Add("Payments", "PaymentHandler", $$"""
            public record PaymentDto(Guid OrderId, {{(v == 3 ? "long" : "decimal")}} Amount);
            public class PaymentHandler(HttpClient client)
            {
                public Task<HttpResponseMessage> Check() => client.GetAsync("http://orders/current");
            }
            """);
        Add("Notifications", "OrderPlacedHandler", $$"""
            public record NotificationDto(Guid RecipientId, {{(v is 1 or 5 or 6 ? "dynamic" : "string")}} Body);
            public class OrderPlacedHandler : IConsumer<OrderPlacedEvent> {}
            """);
        return files.ToArray();
    }
}
