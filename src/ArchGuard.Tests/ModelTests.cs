using System.Net;
using System.Net.Http.Json;
using ArchGuard.AI;
using ArchGuard.Application;
using ArchGuard.Domain;
using Xunit;

namespace ArchGuard.Tests;

public class ModelTests
{
    static readonly AiSettings Local = new("Local", "test", "http://localhost/v1/chat/completions", null);
    static readonly Source[] Code = [new("Shipping/private/name.cs", """
        public record ParcelDto(decimal EmployeeSalary, object Detail);
        class Payment { void Process() { string secret = "secret-123"; } }
        """), new("Payroll/Payroll.cs", "class Payroll {}")];

    [Fact]
    public async Task ValidatesReferencesRemovesBodiesAndNeverCachesRejectedSuggestions()
    {
        var handler = new Stub("""
            {"advice":{"A1":"Визначте окремий тип для деталей.","A9":"Вигадана порада."},"findings":[
              {"rule":"Boundary","ref":"F1:1#1","owner":"Payroll","tip":"Передайте розрахунок зарплати кадровій службі."},
              {"rule":"Boundary","ref":"F1:99#1","owner":"Payroll","tip":"Невідомий рядок."},
              {"rule":"Sync","ref":"F1:1#1","owner":"","tip":"Непридатний тип свідчення."},
              {"rule":"Boundary","ref":"F1:1#1","owner":"Payroll","tip":"Дублікат."},
              {"rule":"Boundary","ref":"F1:1#2","owner":"Unknown","tip":"Невідомий сервіс."}
            ]}
            """);
        using var http = new HttpClient(handler);
        var cache = new Cache();
        var report = await new Audit(new ModelClient(http, Local, cache)).RunAsync(Code, Policy.Default, Mode.Hybrid);
        Assert.Equal(5, report.Ai!.Rejected);
        var suggestion = Assert.Single(report.Findings, f => f.Rule == Rule.Boundary);
        Assert.Equal(Code[0].Path, suggestion.Evidence.At.File);
        Assert.Equal("Визначте окремий тип для деталей.", Assert.Single(report.Findings, f => f.Rule == Rule.Readiness).AiTip);
        Assert.DoesNotContain("secret-123", handler.Request);
        Assert.DoesNotContain("private/name.cs", handler.Request);
        Assert.DoesNotContain("Process", handler.Request);
        Assert.Contains("EmployeeSalary", handler.Request);
        Assert.Empty(cache.Storage);
    }

    [Fact]
    public async Task CacheRevalidatesAgainstTheCurrentFileAndNewModelMisses()
    {
        var handler = new Stub("""{"advice":{"A1":"Уточніть поле."},"findings":[{"rule":"Boundary","ref":"F1:1#1","owner":"Payroll","tip":"Перевірте склад DTO."}]}""");
        using var http = new HttpClient(handler);
        var cache = new Cache();
        var audit = new Audit(new ModelClient(http, Local, cache));
        await audit.RunAsync(Code, Policy.Default, Mode.Hybrid);
        var moved = await audit.RunAsync([Code[0] with { Path = "Shipping/renamed.cs" }, Code[1]], Policy.Default, Mode.Hybrid);
        Assert.True(moved.Ai!.Cached);
        Assert.Equal(0, moved.Ai.InputTokens);
        Assert.Equal("Shipping/renamed.cs", moved.Findings.First(f => f.Rule == Rule.Boundary).Evidence.At.File);
        var other = new Audit(new ModelClient(http, Local with { Model = "other" }, cache));
        Assert.False((await other.RunAsync(Code, Policy.Default, Mode.Ai)).Ai!.Cached);
        Assert.Equal(2, handler.Requests);
    }

    [Theory]
    [InlineData("bad response")]
    [InlineData("""{"findings":[],"ignored":"blocked"}""")]
    public async Task BadModelOutputDoesNotEraseStaticResults(string output)
    {
        using var http = new HttpClient(new Stub(output));
        var audit = new Audit(new ModelClient(http, Local));
        var hybrid = await audit.RunAsync(Code, Policy.Default, Mode.Hybrid);
        Assert.NotNull(hybrid.Ai!.Error);
        Assert.Single(hybrid.Findings);
        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.RunAsync(Code, Policy.Default, Mode.Ai));
    }

    [Fact]
    public async Task ForeignServiceCannotBeInferredFromAnIdentifierAlone()
    {
        var handler = new Stub("""{"findings":[]}""");
        using var http = new HttpClient(handler);
        var r = await new Audit(new ModelClient(http, Local)).RunAsync([
            new("Shipping/Parcel.cs", "public record ParcelDto(Guid OrderId);"),
            new("Orders/Service.cs", "class Service {}")], Policy.Default, Mode.Hybrid);
        Assert.Empty(r.Findings);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task SingleServiceHybridUsesAdviceOnlyAndDiscardsAnUntranslatedTip()
    {
        using var http = new HttpClient(new Stub("""{"advice":{"A1":"Use explicit types."}}"""));
        var r = await new Audit(new ModelClient(http, Local)).RunAsync([Code[0]], Policy.Default, Mode.Hybrid);
        Assert.Equal(1, r.Ai!.Rejected);
        Assert.Null(Assert.Single(r.Findings).AiTip);
    }

    [Fact]
    public void ConfusionMatrixIncludesTrueNegativesAndDoesNotDivideByZero()
    {
        var row = new Observation("x", Mode.Ai, [Rule.Cycle, Rule.Sync], [Rule.Cycle, Rule.Layers], 0, 0, 0, 0);
        Assert.Equal(new Metrics(1, 1, 1, 1, .5, .5, .5, .5),
            Metrics.Compute([row], [Rule.Cycle, Rule.Sync, Rule.Layers, Rule.Database]));
        Assert.Null(Metrics.Compute([row], [Rule.Database]).Recall);
    }

    sealed class Cache : IReviewCache
    {
        public readonly Dictionary<string, string> Storage = [];
        public Task<string?> ReadAsync(string key, CancellationToken ct) => Task.FromResult(Storage.GetValueOrDefault(key));
        public Task WriteAsync(string key, string json, CancellationToken ct) { Storage[key] = json; return Task.CompletedTask; }
    }

    sealed class Stub(string answer) : HttpMessageHandler
    {
        public string Request = "";
        public int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            Request = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = answer } } } })
            };
        }
    }
}
