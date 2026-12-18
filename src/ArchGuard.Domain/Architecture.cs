using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArchGuard.Domain;

public enum Kind { Project, Http, Grpc, Event, DbContext, Sql, Entity, Controller, Dto, Endpoint, Interface }
public enum Rule { Layers, Sync, Cycle, Database, Readiness, Contract, Boundary }
public enum Severity { Critical, Warning, Info }
public enum Mode { Static, Ai, Hybrid }

public record Source(string Path, string Text, HashSet<int>? Added = null);
public record Location(string File, int Line, string Snippet);
public record Fact(string Service, Kind Kind, string Name, Location At,
    string? Target = null, string? Value = null, bool Documented = false)
{
    [JsonIgnore]
    public bool IsEdge => Target is not null && Target != Service &&
        Kind is Kind.Project or Kind.Http or Kind.Grpc or Kind.Event or Kind.DbContext or Kind.Entity or Kind.Sql;
    [JsonIgnore]
    public bool IsContract => Kind is Kind.Endpoint or Kind.Dto;
}

public record Service(string Name, int Files);
public record ArchIR(Service[] Services, Fact[] Facts, string[] Warnings, bool Partial);
public record Link(string From, string To);
public record Policy(Dictionary<Rule, Severity> Rules, Link[] SyncPairs)
{
    public static Policy Default => new(new()
    {
        [Rule.Layers] = Severity.Warning, [Rule.Sync] = Severity.Warning,
        [Rule.Database] = Severity.Critical, [Rule.Cycle] = Severity.Critical,
        [Rule.Contract] = Severity.Critical, [Rule.Readiness] = Severity.Info,
        [Rule.Boundary] = Severity.Warning
    }, []);

    public bool InSyncScope(Fact fact) => SyncPairs.Length == 0 ||
        SyncPairs.Any(p => string.Equals(p.From, fact.Service, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(p.To, fact.Target, StringComparison.OrdinalIgnoreCase));

    public void Validate()
    {
        if (Rules is null || Rules.Count == 0 || !Rules.All(r => Enum.IsDefined(r.Key) && Enum.IsDefined(r.Value)) ||
            SyncPairs is null || SyncPairs.Length > 100 ||
            SyncPairs.Any(p => p is null || !Valid(p.From) || !Valid(p.To) ||
                string.Equals(p.From, p.To, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Перевірте список правил, рівні важливості та пари різних сервісів.");

        static bool Valid(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 100 &&
            s == s.Trim() && !s.Any(char.IsControl);
    }
}

public record Finding(Rule Rule, Severity Severity, Fact Evidence, string Message, string Tip,
    bool Previous = false, string? AiTip = null);
public record Metric(string Name, int Files, int Incoming, int Outgoing, double? Instability);
public record Scores(int? Health, int? Readiness, int Debt, int Checked, int Weak);
public record AiRun(string Provider, string Model, int InputTokens, int OutputTokens,
    int Rejected, int Omitted, bool Cached, string? Error = null);
public record Report(ArchIR Model, Policy Policy, Mode Mode, Metric[] Metrics, string[][] Components, Finding[] Findings,
    Scores Scores, AiRun? Ai);
public record Delta(Finding[] Added, Finding[] Removed, int Unchanged);
public static class Wire
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
}
