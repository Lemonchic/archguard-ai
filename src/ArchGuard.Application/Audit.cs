using ArchGuard.Analyzer;
using ArchGuard.Domain;

namespace ArchGuard.Application;

public record Review(AiRun Run, Finding[] Findings);

public interface ILLMService
{
    Task<Review> ReviewAsync(ArchIR model, Policy policy, ArchIR? baseline, Finding[]? confirmed, CancellationToken ct);
}

public interface IReviewCache
{
    Task<string?> ReadAsync(string key, CancellationToken ct);
    Task WriteAsync(string key, string json, CancellationToken ct);
}

public sealed class Audit(ILLMService? ai = null)
{
    public async Task<Report> RunAsync(Source[] files, Policy policy, Mode mode = Mode.Static,
        ArchIR? baseline = null, string[]? roots = null, Func<int, Task>? progress = null, CancellationToken ct = default)
    {
        policy.Validate();
        progress ??= _ => Task.CompletedTask;
        await progress(10);
        var model = Extractor.Extract(files, roots, ct, baseline);
        if (baseline != null && (baseline.Partial || model.Partial))
        {
            model = model with { Warnings = [.. model.Warnings, "Порівняння контрактів потребує двох повних знімків."] };
            baseline = null;
        }
        await progress(35);
        var graph = new Graph(model);
        await progress(55);
        var issues = mode == Mode.Ai ? [] : Rules.Evaluate(model, graph, policy, baseline);
        await progress(72);
        Review? review = null;
        if (mode != Mode.Static)
        {
            if (ai == null) throw new InvalidOperationException("Шлюз ШІ не налаштовано.");
            review = await ai.ReviewAsync(model, policy, baseline, mode == Mode.Hybrid ? issues : null, ct);
            if (mode == Mode.Ai)
            {
                if (review.Run.Error != null) throw new InvalidOperationException(review.Run.Error);
                issues = review.Findings;
            }
            else
            {
                var tips = review.Findings.ToLookup(i => (i.Rule, i.Evidence, i.Previous));
                issues = issues.Select(i => i with { AiTip = tips[(i.Rule, i.Evidence, i.Previous)].FirstOrDefault()?.AiTip })
                    .Concat(review.Findings.Where(i => i.Rule == Rule.Boundary)).ToArray();
            }
        }
        ct.ThrowIfCancellationRequested();
        await progress(92);
        issues = issues.OrderBy(f => f.Severity).ThenBy(f => f.Evidence.Service, StringComparer.Ordinal).ToArray();
        return new(model, policy, mode, graph.Metrics, graph.Components, issues, Rules.Score(model, issues), review?.Run);
    }

    public static Delta Compare(Report before, Report after)
    {
        static object Key(Finding i) => new
        {
            i.Rule, i.Evidence.Kind, i.Evidence.Service, i.Evidence.Name, i.Evidence.Target,
            i.Evidence.Value, i.Evidence.At.File, i.Previous
        };
        // One queue per fingerprint keeps repeated occurrences distinct after unrelated line edits.
        var old = before.Findings.GroupBy(Key).ToDictionary(g => g.Key, g => new Queue<Finding>(g));
        var added = after.Findings.Where(f => !old.TryGetValue(Key(f), out var q) || !q.TryDequeue(out _)).ToArray();
        return new(added, old.Values.SelectMany(q => q).ToArray(), after.Findings.Length - added.Length);
    }
}
