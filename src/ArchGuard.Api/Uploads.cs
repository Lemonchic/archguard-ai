using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ArchGuard.Analyzer;
using ArchGuard.Domain;

namespace ArchGuard.Api;

public record Upload(string Name, string Sha256, Source[] Files);

public sealed partial class Uploads(HttpClient http)
{
    [GeneratedRegex(@"\Ahttps://github\.com/([a-zA-Z0-9][a-zA-Z0-9-]{0,38})/([a-zA-Z0-9_.-]{1,100})/?\z")]
    private static partial Regex PublicRepo();

    public async Task<Upload> ReadAsync(IFormCollection form, CancellationToken ct)
    {
        var url = form["repository"].ToString().Trim();
        if (form.Files.Count + (url.Length > 0 ? 1 : 0) != 1)
            throw new InvalidDataException("Виберіть один файл або адресу публічного репозиторію GitHub.");
        string name;
        byte[] bytes;
        if (url.Length > 0)
        {
            var match = PublicRepo().Match(url);
            var project = match.Groups[2].Value;
            if (project.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) project = project[..^4];
            if (!match.Success || project is "" or "." or "..")
                throw new InvalidDataException("Потрібне посилання у форматі https://github.com/owner/repo.");
            var repo = $"{match.Groups[1].Value}/{project}";
            name = repo + ".zip";
            try
            {
                bytes = await http.GetByteArrayAsync($"https://codeload.github.com/{repo}/zip/HEAD", ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new InvalidDataException("Не вдалося отримати публічний ZIP GitHub. Перевірте адресу й ліміт 20 МіБ.");
            }
        }
        else
        {
            var file = form.Files[0];
            name = Path.GetFileName(file.FileName.Replace('\\', '/'));
            if (file.Length is 0 or > Input.MaxBytes) throw new InvalidDataException("Ліміт завантаження — 20 МіБ.");
            bytes = new byte[file.Length];
            using var stream = file.OpenReadStream();
            await stream.ReadExactlyAsync(bytes, ct);
        }
        try
        {
            return new(name, Convert.ToHexString(SHA256.HashData(bytes)), Input.Read(name, bytes));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            throw new InvalidDataException("Файл пошкоджений або має непідтримуваний формат.");
        }
    }
}
