using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPulse.App;

internal static partial class ReleaseCheck
{
    [GeneratedRegex(@"^v(\d+)\.(\d+)\.(\d+)$")]
    private static partial Regex TagPattern();

    public static async Task<Uri?> CheckAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NetPulse", "0.1.0"));
        using var response = await http.GetAsync("https://api.github.com/repos/rkfsociety/NetPulse/releases/latest");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        string tag = json.RootElement.GetProperty("tag_name").GetString() ?? "";
        var match = TagPattern().Match(tag);
        if (!match.Success || !Version.TryParse(tag[1..], out var latest))
            throw new InvalidDataException("Некорректная версия релиза.");
        var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        return latest > new Version(current.Major, current.Minor, Math.Max(0, current.Build))
            ? new Uri("https://github.com/rkfsociety/NetPulse/releases/tag/" + tag) : null;
    }

    public static void Open(Uri uri) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
    { UseShellExecute = true });
}
