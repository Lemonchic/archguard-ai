using System.IO.Compression;
using System.Text;
using ArchGuard.Analyzer;
using ArchGuard.Application;
using ArchGuard.Domain;
using Xunit;

namespace ArchGuard.Tests;

public class AnalyzerTests
{
    [Fact]
    public async Task MissingOrPartialEvidenceDoesNotYieldAPerfectScore()
    {
        var empty = await Scan(new Source("App.sln", "custom format"));
        Assert.True(empty.Model.Partial);
        Assert.Null(empty.Scores.Health);
        var incomplete = await Scan(new Source("App.cs", "public record ItemDto(string Name); class X {"));
        Assert.True(incomplete.Model.Partial);
        Assert.Null(incomplete.Scores.Health);
        var complete = await Scan(new Source("App.cs", "public record ItemDto(string Name);"));
        Assert.Equal(100, complete.Scores.Health);
    }

    [Fact]
    public async Task InternalLibrariesDoNotProduceServiceCyclesOrDatabaseFindings()
    {
        var r = await Scan(
            new("Web/Checkout.Api.csproj", """<Project><ProjectReference Include="../Client/Checkout.Client.csproj"/></Project>"""),
            new("Client/Checkout.Client.csproj", """<Project><ProjectReference Include="../Core/Checkout.Domain.csproj"/></Project>"""),
            new("Core/Checkout.Domain.csproj", "<Project/>"),
            new("Core/Money.cs", "namespace Checkout.Domain; public record Money(decimal Amount);"),
            new("Client/Price.cs", "public class Invoice(Money total) {}"),
            new("Other/Other.Api.csproj", "<Project/>"),
            new("Other/Price.cs", "public class Product(Money price) {}"));
        Assert.Equal(2, r.Model.Services.Length);
        Assert.Empty(r.Components);
        Assert.Empty(r.Findings);
    }

    [Fact]
    public async Task GroupedRoutesKeepThePrefixAndMetadata()
    {
        var r = await Scan(new Source("Store/App.cs", """
            var group = app.MapGroup("/api").RequireAuthorization();
            group.MapGet("/v1", Handler).WithSummary("Inventory");
            """));
        Assert.Equal("GET /api/v1", Assert.Single(r.Model.Facts).Name);
        Assert.Empty(r.Findings);
    }

    [Fact]
    public async Task EachSubscriberGetsAnEdgeButNoSynchronousViolation()
    {
        var r = await Scan(new("Shop/Send.cs", "bus.Publish(new OrderPlaced());"),
            new("Stock/Handle.cs", "class Handler : IConsumer<OrderPlaced> {}"),
            new("Mail/Handle.cs", "class Handler : IConsumer<OrderPlaced> {}"));
        Assert.Equal(2, r.Model.Facts.Count(f => f.Kind == Kind.Event));
        Assert.Empty(r.Findings);
    }

    [Fact]
    public async Task TypeSignaturesDoNotIncludeCommentsOrPrivateRecords()
    {
        var r = await Scan(new Source("App.cs", """
            record DataDto(List</* hidden */ object> Items);
            class Holder { private record SecretDto(object Token); }
            """));
        Assert.Single(r.Findings);
        Assert.DoesNotContain("hidden", System.Text.Json.JsonSerializer.Serialize(r));
        Assert.Equal("List<object>", Assert.Single(r.Model.Facts).Value);
    }

    [Fact]
    public async Task BaselineSuppliesUnchangedServiceNamesToDiffWithoutInventingEdges()
    {
        var files = Input.Read("work.diff", """
            --- a/Shop/App.cs
            +++ b/Shop/App.cs
            @@ -1,0 +1 @@
            +await client.GetAsync("https://billing/pay");
            """u8.ToArray());
        var r = await new Audit().RunAsync(files, Policy.Default, baseline: Extractor.Extract([
            new("Shop/App.cs", ""), new("Billing/B.cs", """client.GetAsync("http://shop");""")]));
        Assert.Equal(Rule.Sync, Assert.Single(r.Findings).Rule);
        Assert.Empty(r.Components);
    }

    [Fact]
    public async Task NamedClientsDoNotTransferBetweenMethodsAndSendAsyncKeepsItsEvent()
    {
        var r = await Scan(new("Cart/App.cs", """
            class Shopping {
                void Products() {
                    var api = factory.CreateClient("Catalog");
                    api.GetAsync("menu");
                }
                void Other(HttpClient api) {
                    api.GetAsync("health");
                    bus.SendAsync(new ShippedEvent());
                }
            }
            """), new("Catalog/App.cs", "class Handler : IConsumer<ShippedEvent> {}"));
        Assert.Equal(4, Assert.Single(r.Findings).Evidence.At.Line);
        Assert.Single(r.Model.Facts, f => f.Kind == Kind.Event && f.Target == "Catalog");
    }

    [Fact]
    public async Task RootSelectionKeepsEdgesButDoesNotScanUnselectedTargets()
    {
        var r = await new Audit().RunAsync([
            new("Cart/Cart.Api.csproj", "<Project/>"),
            new("Cart/Start.cs", """client.GetAsync("http://catalog:5050/menu");"""),
            new("Catalog/Catalog.Api.csproj", "<Project/>"),
            new("Catalog/Types.cs", "record ProductDto(object Data);")
        ], Policy.Default, roots: ["Cart/Cart.Api.csproj"]);
        Assert.Equal(Rule.Sync, Assert.Single(r.Findings).Rule);
        Assert.Equal(0, r.Metrics.Single(m => m.Name == "Catalog").Files);
    }

    [Fact]
    public async Task ServiceNamesDifferingOnlyInCaseUseOneGraphNode()
    {
        var r = await Scan(new("Store/Types.cs", "record ItemDto(string Label);"),
            new("store/Worker.cs", """api.GetAsync("http://catalog");"""),
            new("Catalog/Worker.cs", """api.GetAsync("http://store");"""));
        Assert.Equal(2, r.Metrics.Length);
        Assert.Single(r.Components);
    }

    [Fact]
    public async Task UsesLocalUrlOnlyWhenItIsNotReassigned()
    {
        var r = await Scan(new("Orders/A.cs", """
            var url = "http://stock/available";
            await client.GetAsync(url);
            var other = "http://stock/private";
            other = GetAddress();
            await client.GetAsync(other);
            """), new("Stock/App.cs", ""));
        Assert.Equal(2, Assert.Single(r.Findings).Evidence.At.Line);
    }

    static Task<Report> Scan(params Source[] sources) => new Audit().RunAsync(sources, Policy.Default);

    [Fact]
    public async Task DetectsTwoComponentsWithoutMergingTheBridgeOrEvents()
    {
        var report = await Scan(
            new("A/App.cs", """class A { void Send() { client.GetAsync("http://b/"); client.GetAsync("http://b/again"); } }"""),
            new("B/App.cs", """class B { void Run() { client.GetAsync("http://a/"); client.PostAsync("https://c/"); } }"""),
            new("C/App.cs", """class C { void Run() { var c = GrpcChannel.ForAddress("http://d:42"); } }"""),
            new("D/App.cs", """class D { void Run() { client.GetAsync("http://c"); bus.Publish(new ShippedEvent()); } }"""),
            new("E/App.cs", """class E : IConsumer<ShippedEvent> { void Run() { client.GetAsync("https://a.com"); client.GetAsync("http://d"); } }"""));
        Assert.Equal(2, report.Components.Length);
        Assert.Contains(report.Components, g => g.SequenceEqual(["A", "B"]));
        Assert.Contains(report.Components, g => g.SequenceEqual(["C", "D"]));
        Assert.Equal(2, report.Findings.Count(i => i.Rule == Rule.Cycle));
        Assert.Contains(report.Model.Facts, f => f is { Kind: Kind.Event, Target: "E" });
        Assert.Equal(1, report.Metrics.Single(m => m.Name == "A").Outgoing);
        Assert.Equal(0.333, report.Metrics.Single(m => m.Name == "C").Instability);
        Assert.DoesNotContain(report.Model.Facts, f => f is { Service: "E", Target: "A" });
    }

    [Fact]
    public async Task FindsCrossServiceDataAccessAndKeepsValuesOutOfEvidence()
    {
        var r = await Scan(
            new("Orders/A.cs", """
            class OrdersController(BillingDbContext data) : ControllerBase {
                void Execute() { data.ExecuteSqlRaw("SELECT * FROM Invoices WHERE Secret='private-value'"); }
            }
            """),
            new("Billing/B.cs", "class BillingDbContext : DbContext { public DbSet<Invoice> Invoices { get; set; } }"));
        Assert.Single(r.Findings, f => f.Rule == Rule.Layers);
        Assert.Equal(2, r.Findings.Count(f => f.Rule == Rule.Database));
        Assert.Equal(2, r.Findings.Single(f => f.Evidence.Kind == Kind.Sql).Evidence.At.Line);
        Assert.DoesNotContain("private-value", System.Text.Json.JsonSerializer.Serialize(r));
        Assert.Null(r.Scores.Readiness);
    }

    [Fact]
    public async Task ContractsAndReadinessUseActualLines()
    {
        Source[] before = [new("Orders.cs", """
            app.MapGet("/v1", Handler).Produces<ItemDto>();
            public record ItemDto(int Id, string Title);
            """)];
        Source[] after = [new("Orders.cs", """
            app.MapGet("/v1", Handler);
            public record ItemDto(string Id, List<dynamic> Data);
            """)];
        var r = await new Audit().RunAsync(after, Policy.Default, baseline: Extractor.Extract(before));
        Assert.Contains(r.Findings, i => i.Previous && i.Evidence.Name == "ItemDto.Title");
        Assert.Contains(r.Findings, i => i.Rule == Rule.Contract && i.Evidence.Name == "ItemDto.Id" && !i.Previous);
        Assert.Equal(33, r.Scores.Readiness);
        Assert.Equal(2, r.Scores.Weak);
        Assert.Equal(1, r.Findings.Single(i => i.Evidence.Kind == Kind.Endpoint).Evidence.At.Line);
    }

    [Fact]
    public async Task DiffPreservesNewLineNumbersAndDoesNotInventDeletedContracts()
    {
        var files = Input.Read("work.diff", """
            --- a/Shop/Dto.cs
            +++ b/Shop/Dto.cs
            @@ -30,1 +30,2 @@
             public record KeptDto(object Old);
            +public record NewDto(dynamic Value);
            """u8.ToArray());
        var r = await new Audit().RunAsync(files, Policy.Default, baseline:
            Extractor.Extract([new("Shop/Dto.cs", "record BeforeDto(string Name);")]));
        Assert.True(r.Model.Partial);
        Assert.Equal(31, Assert.Single(r.Findings).Evidence.At.Line);
    }

    [Fact]
    public async Task RespectsRootSelectionAndDiagnosesMalformedSolution()
    {
        Source[] files = [new("App.sln", "custom format"),
            new("A/A.Api.csproj", """<Project><ItemGroup><ProjectReference Include="../B/B.csproj"/></ItemGroup></Project>"""),
            new("A/Test.cs", "record SampleDto(object Value);"), new("B/B.csproj", "<Project/>"),
            new("B/Test.cs", "record AnotherDto(dynamic Value);")];
        var r = await new Audit().RunAsync(files, Policy.Default, roots: ["A/A.Api.csproj"]);
        Assert.Single(r.Model.Warnings);
        Assert.Equal("A", Assert.Single(r.Findings).Evidence.Service);
        Assert.Contains(r.Model.Facts, f => f is { Kind: Kind.Project, Target: "B" });
        Assert.Throws<InvalidDataException>(() => Extractor.Extract(files, ["Unknown.csproj"]));
    }

    [Fact]
    public async Task ComparisonIgnoresLineDriftAndCountsDuplicates()
    {
        const string call = "await http.GetAsync(\"http://stock\");";
        var first = await Scan(new("Orders/A.cs", call + "\n" + call), new("Stock/App.cs", "// inventory"));
        var next = await Scan(new("Orders/A.cs", "\n\n" + call), new("Stock/App.cs", "// inventory"));
        var delta = Audit.Compare(first, next);
        Assert.Equal(1, delta.Unchanged);
        Assert.Empty(delta.Added);
        Assert.Single(delta.Removed);
    }

    [Fact]
    public async Task ScopeAndSeverityAreDataNotSourceCode()
    {
        var policy = new Policy(new() { [Rule.Sync] = Severity.Critical }, [new("Shop", "Billing")]);
        var r = await new Audit().RunAsync([
            new("Shop/App.cs", """c.GetAsync("http://billing"); c.GetAsync("http://stock");"""),
            new("Billing/App.cs", ""), new("Stock/App.cs", "")], policy);
        var issue = Assert.Single(r.Findings);
        Assert.Equal("Billing", issue.Evidence.Target);
        Assert.Equal(Severity.Critical, issue.Severity);
    }

    [Fact]
    public async Task IdenticalOpenApiOperationsKeepTheirOwnLines()
    {
        var r = await Scan(new Source("swagger.json", """
            {"metadata": {}, "paths": {
                "/a": {"get" : {}},
                "/b": {"get" : {}},
                "/c": {"post" :
                    {"responses":{}}}
            }}
            """));
        Assert.Equal(new[] { 2, 3, 4 }, r.Findings.Select(f => f.Evidence.At.Line));
    }

    [Fact]
    public async Task RecognizesMissingOpenApiMetadata()
    {
        var r = await Scan(new Source("openapi.json", """
            {"paths": {
                "/x": {"get": {"summary":"read","responses":{"200":{}}}},
                "/y": {"post": {"responses":{}}}
            }}
            """));
        Assert.Equal(50, r.Scores.Readiness);
        Assert.Equal(3, Assert.Single(r.Findings).Evidence.At.Line);
    }

    [Fact]
    public void BrokenZipGetsAnActionableMessage()
    {
        var error = Assert.Throws<InvalidDataException>(() => Input.Read("broken.zip", "not a zip"u8.ToArray()));
        Assert.Contains("Перевірте цілісність", error.Message);
    }

    [Theory]
    [InlineData("../bad.cs", 5)]
    [InlineData("/root.cs", 5)]
    [InlineData("C:\\bad.cs", 2)]
    [InlineData("src/Big.cs", 1048577)]
    public void RefusesUntrustedArchives(string path, int length)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(path).Open(), Encoding.UTF8))
            writer.Write(new string(' ', length));
        Assert.Throws<InvalidDataException>(() => Input.Read("upload.zip", buffer.ToArray()));
    }
}
