using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPulse.Core;

// Описание относится к тому же ответу GitHub, из которого получена версия.
// Это обычный текст, не Markdown/HTML с исполняемыми ссылками.
public sealed record NetPulseReleaseInfo(Version Version, Uri Url, string? Notes)
{
    private const string Repository = "https://github.com/rkfsociety/NetPulse";

    public static NetPulseReleaseInfo? ParseLatest(JsonElement release, Version current)
    {
        if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True ||
            release.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
            return null;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z",
                RegexOptions.CultureInvariant) || !System.Version.TryParse(tag[1..], out var latest))
            throw new InvalidDataException("Некорректная версия релиза.");
        if (latest <= new Version(current.Major, current.Minor, Math.Max(0, current.Build))) return null;

        string? notes = release.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String
            ? body.GetString() : null;
        // Старые релизы могли не иметь описания. Обновление по-прежнему
        // доступно, но не выдаём отсутствующие/слишком большие данные за описание.
        if (string.IsNullOrWhiteSpace(notes) || Encoding.UTF8.GetByteCount(notes) > 16384 ||
            notes.Replace("\r\n", "\n").Any(c => c != '\n' &&
                (char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)))
            notes = null;
        return new NetPulseReleaseInfo(latest, new Uri(Repository + "/releases/tag/" + tag), notes);
    }

    public string DisplayNotes()
    {
        if (Notes is null) return "Описание этого выпуска недоступно.";
        return string.Join("\n", Notes.Replace("\r\n", "\n").Split('\n').Select(line =>
            line.StartsWith("## ", StringComparison.Ordinal) ? line[3..] :
            line.StartsWith("# ", StringComparison.Ordinal) ? line[2..] :
            line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line));
    }
}
