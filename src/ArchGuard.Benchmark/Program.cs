using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using ArchGuard.AI;
using ArchGuard.Analyzer;
using ArchGuard.Application;
using ArchGuard.Domain;
using Microsoft.Extensions.DependencyInjection;

var path = args.FirstOrDefault() ?? "benchmark/ground-truth.json";
var bytes = await File.ReadAllBytesAsync(path);
var cases = JsonSerializer.Deserialize<Scenario[]>(bytes, Wire.Json) ?? [];
if (cases.Length == 0 || cases.DistinctBy(c => c.Id).Count() != cases.Length ||
    cases.Any(c => c.Files.Count == 0 || c.Expected.Distinct().Count() != c.Expected.Length))
    throw new InvalidDataException("Потрібні унікальні сценарії, файли та позначки.");

var settings = AiSettings.FromEnvironment();
if (settings.Provider == "Mock") throw new InvalidOperationException("Mock не є експериментальною моделлю.");
var services = new ServiceCollection();
ModelClient.Register(services, settings);
await using var provider = services.BuildServiceProvider();
var audit = new Audit(provider.GetRequiredService<ILLMService>());
var modes = settings.Provider == "Disabled" ? new[] { Mode.Static } : Enum.GetValues<Mode>();
var policy = Policy.Default;
var rows = new List<Observation>();

static Source[] Files(Dictionary<string, string> input) => input.Select(k => new Source(k.Key, k.Value)).ToArray();
await audit.RunAsync([new("Warm.cs", "record WarmDto(string Name);")], policy);
foreach (var item in cases)
{
    var files = Files(item.Files);
    var previous = item.Before == null ? null : Extractor.Extract(Files(item.Before));
    foreach (var mode in modes)
    {
        var watch = Stopwatch.StartNew();
        var report = await audit.RunAsync(files, policy, mode, previous);
        watch.Stop();
        if (report.Ai?.Error is { } error) throw new InvalidOperationException(error);
        if (report.Model.Partial || report.Ai?.Omitted > 0) throw new InvalidDataException($"Неповний сценарій {item.Id}.");
        var actual = report.Findings.Select(f => f.Rule).Distinct().Order().ToArray();
        rows.Add(new(item.Id, mode, item.Expected, actual, Math.Round(watch.Elapsed.TotalMilliseconds, 3),
            report.Ai?.InputTokens ?? 0, report.Ai?.OutputTokens ?? 0, report.Ai?.Rejected ?? 0));
        Console.Error.WriteLine($"{item.Id} {mode} {watch.Elapsed.TotalMilliseconds:F1} ms [{string.Join(", ", actual)}]");
    }
}
var result = new
{
    datasetSha256 = Convert.ToHexString(SHA256.HashData(bytes)), settings.Provider, settings.Model,
    runtime = Environment.Version.ToString(), cases = cases.Length,
    scores = rows.GroupBy(r => r.Mode).Select(g => new
    {
        mode = g.Key,
        micro = Metrics.Compute(g, Enum.GetValues<Rule>()),
        byRule = Enum.GetValues<Rule>().ToDictionary(r => r, r => Metrics.Compute(g, [r])),
        meanMs = Math.Round(g.Average(r => r.Ms), 3),
        p95Ms = g.Select(r => r.Ms).Order().ElementAt((int)Math.Ceiling(g.Count() * 0.95) - 1),
        inputTokens = g.Sum(r => r.InputTokens), outputTokens = g.Sum(r => r.OutputTokens),
        rejected = g.Sum(r => r.Rejected)
    }),
    observations = rows
};
Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(Wire.Json) { WriteIndented = true }));

record Scenario(string Id, Dictionary<string, string> Files, Rule[] Expected, Dictionary<string, string>? Before = null);
public record Observation(string Id, Mode Mode, Rule[] Expected, Rule[] Actual, double Ms, int InputTokens, int OutputTokens, int Rejected);

public record Metrics(int TP, int FP, int TN, int FN, double? Precision, double? Recall, double? F1, double? FPR)
{
    public static Metrics Compute(IEnumerable<Observation> rows, Rule[] labels)
    {
        int tp = 0, fp = 0, tn = 0, fn = 0;
        foreach (var row in rows)
        foreach (var label in labels)
        {
            if (row.Expected.Contains(label))
            {
                if (row.Actual.Contains(label)) tp++; else fn++;
            }
            else if (row.Actual.Contains(label)) fp++; else tn++;
        }
        static double? Ratio(int n, int d) => d == 0 ? null : Math.Round((double)n / d, 4);
        return new(tp, fp, tn, fn, Ratio(tp, tp + fp), Ratio(tp, tp + fn),
            Ratio(2 * tp, 2 * tp + fp + fn), Ratio(fp, fp + tn));
    }
}
