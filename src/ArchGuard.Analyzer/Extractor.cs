using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ArchGuard.Domain;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ArchGuard.Analyzer;

public sealed partial class Extractor
{
    readonly Dictionary<string, Service> services = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> projectOwners = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string?> owners = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Fact> facts = [];
    readonly List<string> warnings = [];
    bool partial;

    string AddService(string name, bool source = false)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(char.IsControl))
            throw new InvalidDataException("Некоректний ідентифікатор сервісу.");
        if (!services.TryGetValue(name, out var item)) item = new(name, 0);
        services[name] = source ? item with { Files = item.Files + 1 } : item;
        if (services.Count > 512) throw new InvalidDataException("Виявлено понад 512 сервісів. Звузьте область аналізу.");
        return item.Name;
    }

    static string ProjectName(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));

    static string ServiceName(string name)
    {
        var parts = name.Split('.');
        while (parts.Length > 1 && parts[^1].ToLowerInvariant() is
               "api" or "web" or "domain" or "infrastructure" or "application" or "persistence" or "contracts" or "data")
            parts = parts[..^1];
        return string.Join('.', parts);
    }

    static string Stem(string name)
    {
        var s = string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        foreach (var suffix in new[] { "dbcontext", "service", "client", "grpc", "api", "db" })
            if (s.Length > suffix.Length && s.EndsWith(suffix, StringComparison.Ordinal)) s = s[..^suffix.Length];
        return s;
    }

    void Register(string key, string owner)
    {
        if (key.Length == 0) return;
        if (!owners.TryGetValue(key, out var previous)) owners[key] = owner;
        else if (previous != owner) owners[key] = null;
    }

    string? Resolve(string key)
    {
        if (owners.TryGetValue(key, out var name)) return name;
        return owners.GetValueOrDefault(Stem(key));
    }

    void Add(Fact fact)
    {
        if (facts.Count >= 15000) throw new InvalidDataException("Понад 15 000 фактів. Виберіть менше проєктів.");
        if (fact.Name.Length > 300 || fact.Value?.Length > 300)
            throw new InvalidDataException("Занадто довга сигнатура у джерелах.");
        facts.Add(fact);
    }

    static XDocument Xml(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.SetLineInfo);
    }

    static string[] Solution(Source file)
    {
        if (file.Path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            return Xml(file.Text).Descendants().Where(x => x.Name.LocalName == "Project")
                .Select(x => (string?)x.Attribute("Path") ?? "").ToArray();
        return Regex.Matches(file.Text, @"(?im)^\s*Project\s*\([^\r\n]*?\)\s*=\s*""[^""]*""\s*,\s*""([^""]+\.csproj)""",
            RegexOptions.NonBacktracking).Select(m => m.Groups[1].Value).ToArray();
    }

    void References(Source file, string owner)
    {
        try
        {
            foreach (var e in Xml(file.Text).Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
            {
                if (e.Attribute("Include")?.Value is not { Length: > 0 } path || path.Contains("$(")) continue;
                var project = ProjectName(path);
                var target = projectOwners.GetValueOrDefault(project) ?? ServiceName(project);
                if (string.IsNullOrWhiteSpace(target) || target.Length > 100 || target.Any(char.IsControl)) continue;
                target = AddService(target);
                Add(new(owner, Kind.Project, project,
                    new(file.Path, ((IXmlLineInfo)e).LineNumber, $"ProjectReference → {project}"), target));
            }
        }
        catch (XmlException)
        {
            partial = true;
            warnings.Add($"{file.Path} — некоректний XML. Залежності проєкту пропущено.");
        }
    }

    public static ArchIR Extract(Source[] files, string[]? roots = null, CancellationToken ct = default, ArchIR? baseline = null)
        => new Extractor().Parse(files, roots ?? [], ct, baseline);

    ArchIR Parse(Source[] files, string[] roots, CancellationToken ct, ArchIR? baseline)
    {
        if (files.Length == 0) throw new InvalidDataException("Джерела відсутні.");
        var csproj = files.Where(f => f.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (csproj.Length > 512) throw new InvalidDataException("Понад 512 проєктів в одному знімку.");
        // ponytail: найдовший спільний префікс вебпроєкту та бібліотеки. Для нестандартних назв потрібна явна карта меж.
        var hosts = csproj.Where(p => p.Text.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(ProjectName(p.Path)).ToLowerInvariant() is ".api" or ".web")
            .Select(p => ServiceName(ProjectName(p.Path))).OrderByDescending(n => n.Length).ToArray();
        foreach (var p in csproj)
        {
            var name = ProjectName(p.Path);
            var owner = hosts.FirstOrDefault(h => name.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(h + ".", StringComparison.OrdinalIgnoreCase)) ?? ServiceName(name);
            projectOwners.TryAdd(name, owner);
        }
        var projects = csproj.Select(f => (File: f, Prefix: f.Path[..(f.Path.LastIndexOf('/') + 1)], Name: projectOwners[ProjectName(f.Path)]))
            .OrderByDescending(p => p.Prefix.Length).ThenBy(p => p.File.Path, StringComparer.Ordinal).ToArray();
        if (roots.Any(r => !projects.Any(p => p.File.Path == r)))
            throw new InvalidDataException("Вибраний файл .csproj відсутній в архіві.");
        partial = files.Any(f => f.Added != null);
        if (partial && baseline != null)
            foreach (var s in baseline.Services) AddService(s.Name);
        if (partial) warnings.Add("Аналіз дифу охоплює додані рядки. Граф і оцінки неповні, видалення контрактів не перевіряються.");
        foreach (var f in files.Where(f => Path.GetExtension(f.Path).ToLowerInvariant() is ".sln" or ".slnx"))
        {
            string[] refs;
            try { refs = Solution(f); }
            catch (XmlException) { refs = []; }
            if (refs.Length == 0)
                warnings.Add($"{f.Path} — не розпізнано списку проєктів. Перевірено файли за каталогами.");
            foreach (var path in refs)
            {
                var name = projectOwners.GetValueOrDefault(ProjectName(path)) ?? ServiceName(ProjectName(path));
                if (projects.Length == 0 && name.Length is > 0 and <= 100 && !name.Any(char.IsControl))
                    AddService(name);
                else if (!projects.Any(p => p.Name == name))
                {
                    partial = true;
                    warnings.Add($"{f.Path} — бракує проєкту {name}.");
                }
            }
        }

        foreach (var p in projects.Where(p => roots.Length == 0 || roots.Contains(p.File.Path)))
        {
            References(p.File, AddService(p.Name));
        }
        var units = new List<(Source File, string Service, CompilationUnitSyntax Root)>();
        foreach (var f in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(f.Path).ToLowerInvariant();
            if (extension is not (".cs" or ".json")) continue;
            var project = projects.FirstOrDefault(p => f.Path.StartsWith(p.Prefix, StringComparison.OrdinalIgnoreCase));
            if (roots.Length != 0 && (project.File == null || !roots.Contains(project.File.Path))) continue;
            var name = project.Name ?? GuessName(f.Path);
            name = AddService(name, source: true);
            if (extension == ".json") { OpenApi(f, name); continue; }
            var tree = CSharpSyntaxTree.ParseText(f.Text, path: f.Path, cancellationToken: ct);
            if (tree.GetDiagnostics(ct).FirstOrDefault(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error) is { } err)
            {
                partial = true;
                warnings.Add($"{f.Path}:{err.Location.GetLineSpan().StartLinePosition.Line + 1} — {err.Id}. Синтаксичне дерево часткове.");
            }
            var root = tree.GetCompilationUnitRoot(ct);
            units.Add((f, name, root));
            RegisterTypes(root, name);
        }
        // При виборі коренів зовнішній сервіс може залишатися адресатом без аналізу його файлів.
        foreach (var service in services.Keys.Concat(projectOwners.Values).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Register(service, service);
            Register(Stem(service), service);
            Register(Stem(service.Split('.')[^1]), service);
        }
        foreach (var (file, service, root) in units)
        {
            ct.ThrowIfCancellationRequested();
            ExtractCode(file, service, root);
        }
        foreach (var f in facts.Where(f => f.IsEdge && !services.ContainsKey(f.Target!))) AddService(f.Target!);
        if (services.Values.All(s => s.Files == 0))
        {
            partial = true;
            warnings.Add("Відсутній вихідний код. Для повної перевірки завантажте ZIP із файлами .cs та .csproj.");
        }
        if (projects.Length == 0 && units.Count > 0) warnings.Add("Межі сервісів визначено за каталогами, оскільки немає .csproj.");
        return new(services.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray(),
            facts.Distinct().OrderBy(f => f.At.File, StringComparer.Ordinal).ThenBy(f => f.At.Line).ToArray(),
            warnings.Distinct().Take(50).ToArray(), partial);
    }

    static string GuessName(string path)
    {
        var parts = path.Split('/').SkipLast(1);
        return ServiceName(parts.FirstOrDefault(s => s.ToLowerInvariant() is not
            ("src" or "services" or "controllers" or "models" or "contracts" or "data" or "dto" or "api")) ?? "Application");
    }

    void OpenApi(Source file, string service)
    {
        try
        {
            using var json = JsonDocument.Parse(file.Text);
            var paths = json.RootElement.GetProperty("paths");
            var offset = file.Text.IndexOf(paths.GetRawText(), StringComparison.Ordinal);
            var line = file.Text.AsSpan(0, offset).Count('\n') + 1;
            foreach (var path in paths.EnumerateObject())
            foreach (var op in path.Value.EnumerateObject().Where(o => o.Name is "get" or "put" or "delete" or "post" or "patch" or "head" or "options"))
            {
                var name = op.Name.ToUpperInvariant() + " " + path.Name;
                var documented = op.Value.TryGetProperty("responses", out var res) && res.ValueKind == JsonValueKind.Object &&
                    res.EnumerateObject().Any() && new[] { "summary", "description" }.Any(k =>
                        op.Value.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()));
                var property = op.ToString();
                var start = file.Text.IndexOf(property, offset, StringComparison.Ordinal);
                if (start < 0) throw new JsonException();
                line += file.Text.AsSpan(offset, start - offset).Count('\n');
                Add(new(service, Kind.Endpoint, name, new(file.Path, line, name), Documented: documented));
                offset = start + property.Length;
                line += property.AsSpan().Count('\n');
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            partial = true;
            warnings.Add($"{file.Path} — не вдалося розібрати секцію paths документа OpenAPI.");
        }
    }
}
