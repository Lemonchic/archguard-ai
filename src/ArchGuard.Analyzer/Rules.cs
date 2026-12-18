using System.Text.RegularExpressions;
using ArchGuard.Domain;

namespace ArchGuard.Analyzer;

public static partial class Rules
{
    [GeneratedRegex(@"(?<![\w.])(?:object|dynamic|System\.Object|Object)\b")]
    private static partial Regex LooseType();

    public static bool Weak(Fact f) => f.Kind switch
    {
        Kind.Dto => LooseType().IsMatch(f.Value ?? ""),
        Kind.Endpoint => !f.Documented,
        _ => false
    };

    public static Scores Score(ArchIR model, Finding[] findings)
    {
        var surface = model.Facts.Where(f => f.IsContract).ToArray();
        var weak = surface.Count(Weak);
        var debt = findings.Sum(f => f.Severity switch { Severity.Critical => 10, Severity.Warning => 4, _ => 1 });
        var services = Math.Max(1, model.Services.Count(s => s.Files > 0));
        return new(model.Partial || model.Facts.Length == 0 ? null : (int)Math.Round(100.0 / (1 + debt / (10.0 * services))),
            surface.Length == 0 ? null : (int)Math.Round(100.0 * (surface.Length - weak) / surface.Length),
            debt, surface.Length, weak);
    }

    public static Finding[] Evaluate(ArchIR model, Graph graph, Policy policy, ArchIR? baseline = null)
    {
        var findings = new List<Finding>();
        void Flag(Rule rule, Fact f, string message, string tip, bool previous = false)
        {
            if (policy.Rules.TryGetValue(rule, out var level))
                findings.Add(new(rule, level, f, message, tip, previous));
        }

        foreach (var f in model.Facts)
        {
            switch (f.Kind)
            {
                case Kind.Controller:
                    Flag(Rule.Layers, f, $"Контролер напряму залежить від {f.Name}",
                        "Перенесіть роботу з даними в прикладний сервіс. Для обміну з контролером визначте DTO.");
                    break;
                case Kind.Http or Kind.Grpc when f.IsEdge && policy.InSyncScope(f):
                    Flag(Rule.Sync, f, $"Прямий виклик {f.Service} → {f.Target} через {(f.Kind == Kind.Http ? "HTTP" : "gRPC")}",
                        "Якщо відповідь не потрібна негайно, опублікуйте подію. Для обов’язкової синхронної взаємодії уточніть політику пари.");
                    break;
                case Kind.DbContext or Kind.Sql or Kind.Entity when f.IsEdge:
                    Flag(Rule.Database, f, $"Сервіс {f.Service} використовує {f.Name} з контексту {f.Target}",
                        $"Отримуйте ці дані з контракту {f.Target} або підтримуйте локальну проєкцію за подіями.");
                    break;
                case Kind.Dto when Weak(f):
                    Flag(Rule.Readiness, f, $"Нечіткий тип {f.Value} у {f.Name}",
                        "Визначте окремий тип даних із конкретними полями, обов’язковістю та правилами перевірки.");
                    break;
                case Kind.Endpoint when Weak(f):
                    Flag(Rule.Readiness, f, $"Бракує метаданих для {f.Name}",
                        "Опишіть операцію та її відповіді в OpenAPI. У C# додайте ProducesResponseType або Produces.");
                    break;
            }
        }
        foreach (var group in graph.Components)
        {
            var members = group.ToHashSet();
            var first = model.Facts.First(f => Graph.IsDependency(f) && members.Contains(f.Service) && members.Contains(f.Target!));
            Flag(Rule.Cycle, first, $"Циклічна залежність у групі {string.Join(", ", group)}",
                $"Перевірте зв’язок {first.Service} → {first.Target}. Винесіть спільний контракт або передайте результат через подію та перевірте граф знову.");
        }
        if (baseline != null && !baseline.Partial && !model.Partial && policy.Rules.ContainsKey(Rule.Contract))
        {
            var current = model.Facts.Where(f => f.IsContract).ToLookup(f => (f.Service, f.Kind, f.Name));
            foreach (var old in baseline.Facts.Where(f => f.IsContract))
            {
                var matches = current[(old.Service, old.Kind, old.Name)];
                if (!matches.Any())
                    Flag(Rule.Contract, old, $"У новій версії відсутній контракт {old.Name}",
                        "Перевірте видалення або перейменування. Збережіть попередній контракт до міграції клієнтів.", true);
                else if (old.Value != null && !matches.Any(n => n.Value == old.Value) && matches.First().Value is { } type)
                    Flag(Rule.Contract, matches.First(), $"Змінився тип {old.Name} з {old.Value} на {type}",
                        "Введіть версію контракту або додайте сумісний адаптер і перевірте клієнтів.");
            }
        }
        return findings.ToArray();
    }
}
