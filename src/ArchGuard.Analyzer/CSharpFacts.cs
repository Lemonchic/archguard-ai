using System.Text.RegularExpressions;
using ArchGuard.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Location = ArchGuard.Domain.Location;

namespace ArchGuard.Analyzer;

public sealed partial class Extractor
{
    readonly HashSet<string> contexts = new(StringComparer.Ordinal);
    readonly HashSet<string> entities = new(StringComparer.Ordinal);
    readonly HashSet<string> domainTypes = new(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> subscribers = new(StringComparer.Ordinal);

    static string Signature(TypeSyntax type) => string.Concat(type.DescendantTokens().Select(t => t.Text));

    static bool IsContext(TypeDeclarationSyntax t) =>
        t.Identifier.Text.EndsWith("DbContext", StringComparison.Ordinal) ||
        t.BaseList?.Types.Any(b => Simple(b.Type) is "DbContext" or "IdentityDbContext") == true;

    static string Simple(TypeSyntax t) => t switch
    {
        QualifiedNameSyntax q => q.Right.Identifier.ValueText,
        SimpleNameSyntax n => n.Identifier.ValueText,
        NullableTypeSyntax n => Simple(n.ElementType),
        ArrayTypeSyntax a => Simple(a.ElementType),
        _ => t.GetFirstToken().ValueText
    };

    static string? Literal(ExpressionSyntax? e) =>
        e is LiteralExpressionSyntax l && l.IsKind(SyntaxKind.StringLiteralExpression) ? l.Token.ValueText : null;

    static string? FirstArg(AttributeSyntax? attr) =>
        Literal(attr?.ArgumentList?.Arguments.FirstOrDefault()?.Expression);

    static string Tag(AttributeSyntax a) => Simple(a.Name).Replace("Attribute", "", StringComparison.Ordinal);

    static bool Controller(TypeDeclarationSyntax t) =>
        t.Identifier.Text.EndsWith("Controller", StringComparison.Ordinal) ||
        t.BaseList?.Types.Any(b => Simple(b.Type) is "ControllerBase" or "Controller") == true;

    static bool Dto(TypeDeclarationSyntax t) => new[] { "Dto", "Request", "Response", "Event", "Command", "Contract" }
        .Any(s => t.Identifier.Text.EndsWith(s, StringComparison.OrdinalIgnoreCase)) ||
        t.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Any(n =>
            n.Name.ToString().Split('.').Any(p => p is "Contracts" or "Dtos"));

    void RegisterTypes(CompilationUnitSyntax root, string service)
    {
        foreach (var t in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            var name = t.Identifier.ValueText;
            if (IsContext(t))
            {
                contexts.Add(name);
                Register(name, service);
                foreach (var p in t.Members.OfType<PropertyDeclarationSyntax>())
                {
                    if (p.Type.DescendantNodesAndSelf().OfType<GenericNameSyntax>().FirstOrDefault(n => n.Identifier.Text == "DbSet")
                        ?.TypeArgumentList.Arguments.FirstOrDefault() is not { } entity) continue;
                    entities.Add(Simple(entity));
                    Register(Simple(entity), service);
                    Register(p.Identifier.ValueText, service);
                }
            }
            if (t.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Any(n =>
                    n.Name.ToString().Split('.').Any(p => p is "Domain" or "Entities")) && !Dto(t))
                domainTypes.Add(name);
            foreach (var a in t.AttributeLists.SelectMany(l => l.Attributes).Where(a => Tag(a) == "Table"))
            {
                if (FirstArg(a) is not { } table) continue;
                Register(table, service);
                Register(name, service);
                entities.Add(name);
            }
            if (t.BaseList == null) continue;
            foreach (var g in t.BaseList.DescendantNodes().OfType<GenericNameSyntax>())
            {
                if (g.Identifier.Text is not ("IConsumer" or "IEventHandler" or "IIntegrationEventHandler") ||
                    g.TypeArgumentList.Arguments.FirstOrDefault() is not { } arg) continue;
                var key = Simple(arg);
                if (!subscribers.TryGetValue(key, out var targets)) subscribers[key] = targets = [];
                targets.Add(service);
            }
        }
    }

    void ExtractCode(Source source, string service, CompilationUnitSyntax root)
    {
        var lines = root.SyntaxTree.GetText().Lines;
        void Emit(SyntaxNode node, Kind kind, string name, string? target = null, string? value = null,
            bool documented = false, string? snippet = null)
        {
            var line = lines.GetLineFromPosition(node.SpanStart).LineNumber + 1;
            if (source.Added != null && !source.Added.Contains(line)) return;
            snippet ??= name;
            if (snippet.Length > 240) snippet = snippet[..239] + "…";
            Add(new(service, kind, name, new Location(source.Path, line, snippet), target, value, documented));
        }

        void Dependency(TypeSyntax type, bool controller)
        {
            foreach (var n in type.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                var name = n.Identifier.ValueText;
                var store = name.EndsWith("DbContext", StringComparison.Ordinal) || contexts.Contains(name);
                var entity = entities.Contains(name) || domainTypes.Contains(name) || Signature(type).Contains(".Domain.", StringComparison.Ordinal);
                if (!store && !entity) continue;
                if (n.Parent is QualifiedNameSyntax q && q.Left == n) continue;
                var owner = Resolve(name);
                if (store || entities.Contains(name))
                    Emit(n, store ? Kind.DbContext : Kind.Entity, name, owner, snippet: Signature(type));
                if (controller) Emit(n, Kind.Controller, name, owner, store ? "DbContext" : "Domain", snippet: Signature(type));
            }
        }

        foreach (var t in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            var name = t.Identifier.ValueText;
            var controller = Controller(t);
            var dto = Dto(t) && !t.Modifiers.Any(SyntaxKind.PrivateKeyword);
            var route = FirstArg(t.AttributeLists.SelectMany(l => l.Attributes).FirstOrDefault(a => Tag(a) == "Route")) ?? "";
            if (t.ParameterList != null)
                foreach (var p in t.ParameterList.Parameters)
                {
                    if (p.Type == null) continue;
                    Dependency(p.Type, controller);
                    if (dto && t is RecordDeclarationSyntax)
                        Emit(p, Kind.Dto, $"{name}.{p.Identifier.Text}", value: Signature(p.Type), snippet: $"{Signature(p.Type)} {p.Identifier.Text}");
                }
            foreach (var m in t.Members)
            {
                switch (m)
                {
                    case FieldDeclarationSyntax field:
                        Dependency(field.Declaration.Type, controller);
                        break;
                    case PropertyDeclarationSyntax prop:
                        Dependency(prop.Type, controller);
                        if (dto && (prop.Modifiers.Any(SyntaxKind.PublicKeyword) || t is InterfaceDeclarationSyntax))
                            Emit(prop, Kind.Dto, $"{name}.{prop.Identifier.Text}", value: Signature(prop.Type),
                                snippet: $"public {Signature(prop.Type)} {prop.Identifier.Text}");
                        break;
                    case BaseMethodDeclarationSyntax method:
                        foreach (var p in method.ParameterList.Parameters)
                            if (p.Type != null) Dependency(p.Type, controller);
                        if (method is not MethodDeclarationSyntax action) break;
                        Dependency(action.ReturnType, controller);
                        if (t is InterfaceDeclarationSyntax && !t.Modifiers.Any(SyntaxKind.PrivateKeyword) && !action.Modifiers.Any(SyntaxKind.PrivateKeyword))
                            Emit(action, Kind.Interface, $"{name}.{action.Identifier.Text}",
                                value: $"({string.Join(", ", action.ParameterList.Parameters.Select(p => p.Type == null ? "" : Signature(p.Type)))}) → {Signature(action.ReturnType)}");
                        if (!controller) break;
                        var attrs = action.AttributeLists.SelectMany(l => l.Attributes).ToArray();
                        foreach (var verb in attrs.Where(a => Tag(a) is "HttpGet" or "HttpPost" or "HttpPatch" or "HttpDelete" or "HttpPut" or "HttpHead"))
                        {
                            var template = FirstArg(verb) ?? "";
                            var full = template.StartsWith('/') ? template : $"{route}/{template}";
                            var path = full.Replace("[controller]", name.Replace("Controller", ""), StringComparison.OrdinalIgnoreCase)
                                .Replace("[action]", action.Identifier.ValueText, StringComparison.OrdinalIgnoreCase);
                            var id = $"{Tag(verb)[4..].ToUpperInvariant()} /{path.Trim('/')}";
                            Emit(verb, Kind.Endpoint, id, value: Signature(action.ReturnType),
                                documented: attrs.Any(a => Tag(a) is "ProducesResponseType" or "SwaggerOperation" or "EndpointSummary"),
                                snippet: $"[{Tag(verb)}] {Signature(action.ReturnType)} {action.Identifier.Text}(…)");
                        }
                        break;
                }
            }
        }

        var clients = new Dictionary<(SyntaxNode, string), string>();
        var groups = new Dictionary<(SyntaxNode, string), string>();
        var locals = new Dictionary<(SyntaxNode, string), (int Offset, string Value)>();
        static SyntaxNode Scope(SyntaxNode n) => n.Ancestors().First(a => a is BlockSyntax or CompilationUnitSyntax);
        foreach (var v in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (v.Parent?.Parent is LocalDeclarationStatementSyntax && Literal(v.Initializer?.Value) is { } value)
                locals[(Scope(v), v.Identifier.ValueText)] = (v.SpanStart, value);
            var chain = v.Initializer?.Value as InvocationExpressionSyntax;
            while (chain?.Expression is MemberAccessExpressionSyntax link)
            {
                if (link.Name.Identifier.Text == "MapGroup" && Literal(chain.ArgumentList.Arguments.FirstOrDefault()?.Expression) is { } path)
                {
                    var parent = groups.GetValueOrDefault((Scope(v), link.Expression.GetLastToken().ValueText)) ?? "";
                    groups[(Scope(v), v.Identifier.ValueText)] = (parent + "/" + path.Trim('/')).TrimEnd('/');
                    break;
                }
                chain = link.Expression as InvocationExpressionSyntax;
            }
            if (v.Initializer?.Value is ObjectCreationExpressionSyntax obj)
            {
                Dependency(obj.Type, v.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } t && Controller(t));
                if (Simple(obj.Type).EndsWith("Client", StringComparison.Ordinal))
                {
                    var addr = obj.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>()
                        .FirstOrDefault(a => a.Left.ToString() == "BaseAddress")?.Right
                        .DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>().FirstOrDefault();
                    if (Host(Literal(addr)) is { } host) clients[(Scope(v), v.Identifier.ValueText)] = host;
                }
            }
            if (v.Initializer?.Value is InvocationExpressionSyntax factory &&
                factory.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "CreateClient" } &&
                Literal(factory.ArgumentList.Arguments.FirstOrDefault()?.Expression) is { } key && Resolve(key) is { } target)
                clients[(Scope(v), v.Identifier.ValueText)] = target;
        }

        foreach (var write in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            if (write.Left is IdentifierNameSyntax id)
                foreach (var scope in write.Ancestors().Where(a => a is BlockSyntax or CompilationUnitSyntax))
                {
                    locals.Remove((scope, id.Identifier.ValueText));
                    clients.Remove((scope, id.Identifier.ValueText));
                }

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax access) continue;
            var op = access.Name.Identifier.ValueText;
            var arg = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
            var resource = Literal(arg);
            if (arg is IdentifierNameSyntax local && locals.TryGetValue((Scope(call), local.Identifier.ValueText), out var binding)
                && binding.Offset < call.SpanStart) resource = binding.Value;
            if (op is "MapGet" or "MapPost" or "MapPut" or "MapDelete" or "MapPatch" or "MapHead" && resource != null)
            {
                var documented = call.Ancestors().TakeWhile(n => n is MemberAccessExpressionSyntax or InvocationExpressionSyntax)
                    .OfType<MemberAccessExpressionSyntax>().Any(a => a.Name.Identifier.Text is "WithOpenApi" or "Produces" or "WithSummary");
                var prefix = groups.GetValueOrDefault((Scope(call), access.Expression.GetLastToken().ValueText)) ?? "";
                Emit(call, Kind.Endpoint, $"{op[3..].ToUpperInvariant()} {prefix}/{resource.TrimStart('/')}", documented: documented,
                    snippet: $"{op}(\"{resource}\", …)");
            }
            else if (op is "GetAsync" or "GetStringAsync" or "GetStreamAsync" or "GetByteArrayAsync" or "GetFromJsonAsync"
                     or "PostAsync" or "PostAsJsonAsync" or "PutAsync" or "PutAsJsonAsync" or "DeleteAsync" or "PatchAsync" or "SendAsync")
            {
                var address = resource ?? (arg as InterpolatedStringExpressionSyntax)?.Contents
                    .OfType<InterpolatedStringTextSyntax>().FirstOrDefault()?.TextToken.ValueText;
                if (arg is ObjectCreationExpressionSyntax created)
                    address = created.ArgumentList?.Arguments.Select(a => Literal(a.Expression)).FirstOrDefault(s => s != null);
                var host = Host(address);
                if (host == null && address != null && (address.StartsWith('/') || !Uri.TryCreate(address, UriKind.Absolute, out _)))
                    clients.TryGetValue((Scope(call), access.Expression.GetLastToken().ValueText), out host);
                if (host != null)
                    Emit(call, Kind.Http, op, host, snippet: $"{access.Expression.GetLastToken().ValueText}.{op}(…) → {host}");
            }
            else if (op == "ForAddress" && access.Expression.GetLastToken().ValueText == "GrpcChannel" && Host(resource) is { } grpc)
                Emit(call, Kind.Grpc, "GrpcChannel", grpc, snippet: $"GrpcChannel.ForAddress(…) → {grpc}");
            else if (op is "FromSqlRaw" or "ExecuteSqlRaw" or "ExecuteSqlRawAsync" or "SqlQueryRaw" or "QueryAsync" or "ExecuteAsync"
                     or "Query" or "Execute" or "FromSql" or "ExecuteSql" or "FromSqlInterpolated")
            {
                var sql = resource ?? (arg as InterpolatedStringExpressionSyntax)?.Contents.OfType<InterpolatedStringTextSyntax>()
                    .FirstOrDefault()?.TextToken.ValueText;
                if (sql == null) continue;
                foreach (Match m in Table().Matches(sql))
                {
                    var table = m.Groups[2].Value;
                    var owner = Resolve(m.Groups[1].Value) ?? Resolve(table);
                    if (owner != null) Emit(call, Kind.Sql, table, owner, snippet: $"{op}(\"… {m.Value} …\")");
                }
            }
            if (op is "Publish" or "PublishAsync" or "Send" or "SendAsync")
            {
                var topic = arg is ObjectCreationExpressionSyntax evt ? Simple(evt.Type) :
                    access.Name is GenericNameSyntax g && g.TypeArgumentList.Arguments.FirstOrDefault() is { } a ? Simple(a) : null;
                if (topic != null && subscribers.TryGetValue(topic, out var listeners))
                    foreach (var listener in listeners)
                        Emit(call, Kind.Event, topic, listener, snippet: $"{op}(new {topic}(…))");
            }
        }
    }

    string? Host(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        var host = u.Host.Split('.');
        return host.Length == 1 || host.Length >= 3 && host[2] == "svc" || host[^1] is "internal" or "local"
            ? Resolve(host[0]) : null;
    }

    [GeneratedRegex(@"(?i)\b(?:FROM|JOIN|INTO|UPDATE)\s+(?:[\[""]?([\w]+)[\]""]?\.)?[\[""]?([\w]+)", RegexOptions.NonBacktracking)]
    private static partial Regex Table();
}
