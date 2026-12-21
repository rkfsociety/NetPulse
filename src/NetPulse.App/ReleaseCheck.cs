using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPulse.App;

internal static partial class ReleaseCheck
{
    private static readonly HttpClient Client = CreateClient();
    private const string Repository = "https://github.com/rkfsociety/NetPulse";
    private const string SetupName = "NetPulse-win-x64.zip";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NetPulse", "1.0"));
        return client;
    }

    [GeneratedRegex(@"^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "netpulse-install.ini"));

    public static async Task<Uri?> CheckAsync()
    {
        using var response = await Client.GetAsync("https://api.github.com/repos/rkfsociety/NetPulse/releases/latest");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        string tag = json.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!TagPattern().IsMatch(tag) || !Version.TryParse(tag[1..], out var latest))
            throw new InvalidDataException("Некорректная версия релиза.");
        var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        return latest > new Version(current.Major, current.Minor, Math.Max(0, current.Build))
            ? new Uri(Repository + "/releases/tag/" + tag) : null;
    }

    public static async Task InstallAsync(Uri release, IProgress<(long Bytes, long? Total)>? progress = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        string tag = release.Segments.Last();
        if (release.AbsoluteUri != Repository + "/releases/tag/" + tag || !TagPattern().IsMatch(tag))
            throw new InvalidDataException("Некорректный адрес релиза.");
        if (PulseInstallation.InstalledUpdate.IsInstalled("038D459A-5E74-4935-938F-7C0651C78D45"))
        {
            await PulseInstallation.InstalledUpdate.StartAsync("NetPulse", "038D459A-5E74-4935-938F-7C0651C78D45",
                "NetPulse-Setup-x64.exe", "NetPulse.App.exe", Version.Parse(tag[1..]), progress);
            return;
        }
        string url = Repository + "/releases/download/" + tag + "/" + SetupName;
        using var checksumResponse = await Client.GetAsync(url + ".sha256", HttpCompletionOption.ResponseHeadersRead, ct);
        checksumResponse.EnsureSuccessStatusCode();
        await using var checksumStream = await checksumResponse.Content.ReadAsStreamAsync(ct);
        using var checksumReader = new StreamReader(checksumStream);
        char[] checksumBuffer = new char[1025];
        int checksumLength = await checksumReader.ReadBlockAsync(checksumBuffer.AsMemory(), ct);
        if (checksumLength > 1024) throw new InvalidDataException("Файл контрольной суммы слишком велик.");
        string checksum = new string(checksumBuffer, 0, checksumLength).Trim()
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (!Regex.IsMatch(checksum, @"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Некорректная контрольная сумма.");
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NetPulse", "updates", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, SetupName);
        try
        {
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            const long limit = 512L * 1024 * 1024;
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Пакет слишком велик.");
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                long total = 0;
                int count;
                while ((count = await source.ReadAsync(buffer, ct)) != 0)
                {
                    if ((total += count) > limit) throw new InvalidDataException("Пакет слишком велик.");
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    progress?.Report((total, response.Content.Headers.ContentLength));
                }
            }
            await using (var stream = File.OpenRead(file))
            {
                if (!Convert.ToHexString(await SHA256.HashDataAsync(stream)).Equals(checksum, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма установщика не совпала.");
            }
            var payload = PortableUpdater.Extract(file, Path.Combine(directory, "payload"),
                "NetPulse.App.exe", "helper/NetPulse.Helper.exe");
            PortableUpdater.ValidateVersion(payload, "NetPulse.App.exe", Version.Parse(tag[1..]));
            PortableUpdater.ValidateVersion(payload, "helper/NetPulse.Helper.exe", Version.Parse(tag[1..]));
            PortableUpdater.Apply(payload);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static void Open(Uri uri)
    {
        if (uri.Scheme != "https" || uri.Host != "github.com" ||
            !uri.AbsoluteUri.StartsWith(Repository + "/releases/tag/", StringComparison.Ordinal))
            throw new InvalidDataException("Некорректный адрес релиза.");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
