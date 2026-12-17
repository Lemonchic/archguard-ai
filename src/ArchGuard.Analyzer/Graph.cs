using ArchGuard.Domain;

namespace ArchGuard.Analyzer;

public sealed class Graph
{
    readonly Dictionary<string, HashSet<string>> edges;
    public Metric[] Metrics { get; }
    public string[][] Components { get; }

    public Graph(ArchIR model)
    {
        edges = model.Services.ToDictionary(s => s.Name, _ => new HashSet<string>());
        var incoming = model.Services.ToDictionary(s => s.Name, _ => 0);
        foreach (var f in model.Facts.Where(IsDependency))
            if (edges[f.Service].Add(f.Target!)) incoming[f.Target!]++;
        Metrics = model.Services.Select(s =>
        {
            var a = incoming[s.Name];
            var b = edges[s.Name].Count;
            return new Metric(s.Name, s.Files, a, b, a + b == 0 ? null : Math.Round((double)b / (a + b), 3));
        }).ToArray();
        Components = Tarjan();
    }

    public static bool IsDependency(Fact f) => f.IsEdge && f.Kind is Kind.Project or Kind.Http or Kind.Grpc;

    string[][] Tarjan()
    {
        var index = new Dictionary<string, int>();
        var low = new Dictionary<string, int>();
        var stack = new Stack<string>();
        var active = new HashSet<string>();
        var cycles = new List<string[]>();

        // ponytail: не більше 512 вершин на вхід. Для необмеженого графа замінити рекурсію явним стеком.
        void Visit(string v)
        {
            index[v] = low[v] = index.Count;
            stack.Push(v);
            active.Add(v);
            foreach (var w in edges[v])
            {
                if (!index.ContainsKey(w))
                {
                    Visit(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (active.Contains(w)) low[v] = Math.Min(low[v], index[w]);
            }
            if (low[v] != index[v]) return;
            var group = new List<string>();
            string x;
            do
            {
                x = stack.Pop();
                active.Remove(x);
                group.Add(x);
            } while (x != v);
            if (group.Count > 1) cycles.Add(group.Order(StringComparer.Ordinal).ToArray());
        }

        foreach (var v in edges.Keys)
            if (!index.ContainsKey(v)) Visit(v);
        return cycles.ToArray();
    }
}
