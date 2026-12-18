using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ArchGuard.Domain;

namespace ArchGuard.Analyzer;

public static partial class Input
{
    public const int MaxBytes = 20 * 1024 * 1024;
    const int FileLimit = 1024 * 1024;
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly HashSet<string> Ignore = new(StringComparer.OrdinalIgnoreCase)
        { "obj", "bin", ".git", "node_modules", ".vs" };

    static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".cs" or ".csproj" or ".sln" or ".slnx" ||
        Path.GetFileName(path).ToLowerInvariant() is "openapi.json" or "swagger.json";

    static string SafePath(string path)
    {
        path = path.Replace('\\', '/');
        if (path.Length is 0 or > 350 || path.Contains(':') || path.Any(char.IsControl) ||
            path.Split('/').Any(s => s is "" or "." or ".."))
            throw new InvalidDataException("Некоректний шлях у джерелах.");
        return path;
    }

    public static Source[] Read(string name, byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes)
            throw new InvalidDataException("Розмір файлу має бути від 1 байта до 20 МіБ.");
        var path = SafePath(name);
        try
        {
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return Archive(bytes);
            if (bytes.Length > FileLimit) throw new InvalidDataException("Окремий файл перевищує 1 МіБ.");
            var text = Utf8.GetString(bytes).TrimStart('\uFEFF');
            if (Path.GetExtension(path).ToLowerInvariant() is ".diff" or ".patch") return Diff(text);
            if (Supported(path)) return [new(path, text)];
            throw new InvalidDataException("Потрібні ZIP, C#, проєкт .NET, рішення, OpenAPI JSON або Git-диф.");
        }
        catch (DecoderFallbackException e)
        {
            throw new InvalidDataException("Використайте кодування UTF-8.", e);
        }
    }

    static ZipArchive OpenZip(byte[] bytes)
    {
        try { return new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read); }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("Неможливо відкрити ZIP. Перевірте цілісність архіву.", ex);
        }
    }

    static Source[] Archive(byte[] bytes)
    {
        using var zip = OpenZip(bytes);
        if (zip.Entries.Count > 8192) throw new InvalidDataException("У ZIP понад 8192 записи.");
        var files = new List<Source>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxBytes;
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith('/')) continue;
            var path = SafePath(e.FullName);
            if (!Supported(path) || path.Split('/').Any(Ignore.Contains)) continue;
            if (e.Length > FileLimit || e.Length > remaining || files.Count >= 3000)
                throw new InvalidDataException("Ліміт ZIP — 3000 файлів, 1 МіБ на файл і 20 МіБ джерел загалом.");
            if (!paths.Add(path)) throw new InvalidDataException("У ZIP дублюються шляхи.");
            remaining -= (int)e.Length;
            using var stream = e.Open();
            var data = new byte[e.Length];
            stream.ReadExactly(data);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Некоректна довжина запису ZIP.");
            files.Add(new(path, Utf8.GetString(data).TrimStart('\uFEFF')));
        }
        if (files.Count == 0) throw new InvalidDataException("У ZIP немає підтримуваних джерел.");
        // ponytail: прибираємо один каталог обгортки, щоб архіви GitHub з різних гілок можна було зіставити.
        var root = files[0].Path.Split('/')[0] + "/";
        if (files.All(f => f.Path.StartsWith(root, StringComparison.Ordinal)) &&
            files.Any(f => f.Path[root.Length..].Contains('/') || f.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
            return files.Select(f => f with { Path = f.Path[root.Length..] }).ToArray();
        return files.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
    }

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex Hunk();

    static Source[] Diff(string text)
    {
        var result = new List<Source>();
        var buffer = new StringBuilder();
        var added = new HashSet<int>();
        string? path = null;
        int line = 1, left = 0, padding = 0;
        void Flush()
        {
            if (path != null && added.Count > 0) result.Add(new(path, buffer.ToString(), added));
            if (result.Count > 1000) throw new InvalidDataException("Забагато файлів у дифі.");
            buffer.Clear();
            added = [];
            line = 1;
            left = 0;
            path = null;
        }

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            if (raw.StartsWith("diff --git ", StringComparison.Ordinal)) { Flush(); continue; }
            if (left == 0 && raw.StartsWith("+++ ", StringComparison.Ordinal))
            {
                Flush();
                var next = raw[4..].Split('\t')[0];
                if (next.StartsWith("b/", StringComparison.Ordinal)) next = next[2..];
                if (next.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) path = SafePath(next);
                continue;
            }
            if (path == null) continue;
            var m = Hunk().Match(raw);
            if (m.Success)
            {
                if (!int.TryParse(m.Groups[1].Value, out var first) || first > 200000 ||
                    !int.TryParse(m.Groups[2].Success ? m.Groups[2].Value : "1", out left) || left > 200000)
                    throw new InvalidDataException("Неприпустимі межі фрагмента дифу.");
                if (left == 0) continue;
                if (first < line || (padding += first - line) > 500000)
                    throw new InvalidDataException("Перевірте порядок і розмір фрагментів дифу.");
                buffer.Append('\n', first - line);
                line = first;
            }
            else if (left > 0 && raw.Length > 0 && raw[0] is ' ' or '+')
            {
                if (raw[0] == '+') added.Add(line);
                buffer.AppendLine(raw[1..]);
                line++;
                left--;
            }
        }
        Flush();
        if (result.Count == 0) throw new InvalidDataException("У дифі немає доданих рядків C#.");
        return result.ToArray();
    }
}
