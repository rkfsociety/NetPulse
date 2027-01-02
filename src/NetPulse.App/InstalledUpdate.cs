using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PulseInstallation;

public static class InstalledUpdate
{
    public static bool IsInstalled(string appId)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{appId}}}_is1");
        var command = (key?.GetValue("UninstallString") as string)?.Trim().Trim('"');
        var directory = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.IsNullOrEmpty(command) && Path.IsPathFullyQualified(command) &&
            string.Equals(Path.GetDirectoryName(command), directory, StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(command)) throw new IOException("Деинсталлятор Inno Setup отсутствует.");
            return true;
        }
        if (File.Exists(Path.Combine(directory, "pcpulse-install.ini")) || File.Exists(Path.Combine(directory, "netpulse-install.ini")) ||
            Directory.EnumerateFiles(directory, "unins*.dat").Any())
            throw new IOException("Регистрация Inno Setup не соответствует каталогу приложения.");
        return false;
    }

    private const string InstalledProduct = "NetPulse";
    private const string InstalledAppId = "038D459A-5E74-4935-938F-7C0651C78D45";
    private const string InstalledSetup = "NetPulse-Setup-x64.exe";
    private const string InstalledExecutable = "NetPulse.App.exe";

    // Подтверждение относится к одному токену в фиксированном локальном каталоге,
    // к реальной зарегистрированной версии и PID открытого интерфейса.
    // Это не подпись издателя и не граница безопасности от того же пользователя.
    internal sealed record ValidationTicket(string Root, string Nonce, string Version, string PreviousVersion, int ProcessId);

    internal static ValidationTicket? ConfirmInstalledStartup(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return null;
        int index = Array.IndexOf(args, "--installed-update-ack");
        if (index < 0 || index + 1 >= args.Length || args.Count(arg => string.Equals(arg, "--installed-update-ack", StringComparison.OrdinalIgnoreCase)) != 1)
            return null;
        string nonce = args[index + 1];
        if (!IsNonce(nonce) || !IsInstalled(InstalledAppId) || Environment.ProcessPath is not { } executable ||
            !string.Equals(Path.GetFileName(executable), InstalledExecutable, StringComparison.OrdinalIgnoreCase))
            return null;

        var actual = FileVersionInfo.GetVersionInfo(executable);
        string version = new Version(actual.FileMajorPart, actual.FileMinorPart, actual.FileBuildPart).ToString(3);
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{InstalledAppId}}}_is1");
        if (!string.Equals(key?.GetValue("DisplayVersion") as string, version, StringComparison.Ordinal) || !InstalledHelperVersionMatches(version))
            return null;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            InstalledProduct, "Updates", "rollback-v1");
        return WriteInstalledStartupAcknowledgement(root, nonce, version, Environment.ProcessId, out var previous) && previous is not null
            ? new ValidationTicket(root, nonce, version, previous, Environment.ProcessId) : null;
    }

    private static bool IsNonce(string nonce) => nonce.Length == 32 &&
        nonce.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
        Guid.TryParseExact(nonce, "N", out _);

    private static bool IsCanonicalVersion(string version) => Version.TryParse(version, out var value) &&
        value.Build >= 0 && value.Revision < 0 && value.ToString(3) == version;

    private static void AssertSafeDirectory(string path)
    {
        DirectoryInfo? current = new DirectoryInfo(Path.GetFullPath(path));
        while (current is not null)
        {
            var attributes = File.GetAttributes(current.FullName);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Ссылка или неподходящий каталог обновлений.");
            current = current.Parent;
        }
    }

    private static JsonDocument ReadBoundedTransaction(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Некорректный файл транзакции.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > 8192) throw new InvalidDataException("Некорректный размер транзакции.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return JsonDocument.Parse(bytes);
    }

    // Внутренний шов синтетической проверки: production root вычисляется только
    // выше, команда пользователя никогда не передаёт произвольный путь.
    internal static bool WriteInstalledStartupAcknowledgement(string root, string nonce, string version, int processId) =>
        WriteInstalledStartupAcknowledgement(root, nonce, version, processId, out _);

    private static bool WriteInstalledStartupAcknowledgement(string root, string nonce, string version, int processId, out string? previousVersion)
    {
        previousVersion = null;
        if (!IsNonce(nonce) || !IsCanonicalVersion(version) || processId <= 0) return false;
        string stage = Path.Combine(root, ".stage-" + nonce);
        AssertSafeDirectory(stage);
        using var request = ReadBoundedTransaction(Path.Combine(stage, "transaction.json"));
        var value = request.RootElement;
        if (!ExactFields(value, "schema", "product", "appId", "setupName", "version", "previousVersion", "nonce", "phase") || !value.TryGetProperty("schema", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int schemaNumber) || schemaNumber != 1)
            return false;
        string? ReadString(string name) =>
            value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (ReadString("product") != InstalledProduct || ReadString("appId") != InstalledAppId ||
            ReadString("setupName") != InstalledSetup || ReadString("version") != version ||
            ReadString("nonce") != nonce || ReadString("phase") != "validating" ||
            ReadString("previousVersion") is not { } previous || !IsCanonicalVersion(previous) ||
            Version.Parse(previous) >= Version.Parse(version))
            return false;

        string path = Path.Combine(stage, "healthy.json");
        // Только CreateNew + атомарный Move: не заменять ранее записанное
        // подтверждение и не следовать ссылке с предсказуемым именем.
        if (File.Exists(path) || Directory.Exists(path)) return false;
        string temp = Path.Combine(stage, ".ack-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1, product = InstalledProduct, appId = InstalledAppId,
                version, nonce, pid = processId
            });
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            AssertSafeDirectory(stage);
            File.Move(temp, path, overwrite: false);
            previousVersion = previous;
            return true;
        }
        finally
        {
            if (File.Exists(temp) && (File.GetAttributes(temp) & FileAttributes.ReparsePoint) == 0)
                File.Delete(temp);
        }
    }

    private static bool ExactFields(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var names = value.EnumerateObject().Select(property => property.Name).ToArray();
        return names.Length == fields.Length && names.Distinct(StringComparer.Ordinal).Count() == fields.Length &&
            fields.All(field => names.Contains(field, StringComparer.Ordinal));
    }

    private static string? StringField(JsonElement value, string name) =>
        value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool IntegerField(JsonElement value, string name, long expected) =>
        value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
        field.TryGetInt64(out long number) && number == expected;

    private static bool InstalledVersionMatches(string version)
    {
        if (!OperatingSystem.IsWindows() || !IsInstalled(InstalledAppId) || Environment.ProcessPath is not { } executable ||
            !string.Equals(Path.GetFileName(executable), InstalledExecutable, StringComparison.OrdinalIgnoreCase)) return false;
        var file = FileVersionInfo.GetVersionInfo(executable);
        if (new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart).ToString(3) != version) return false;
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{InstalledAppId}}}_is1");
        return string.Equals(key?.GetValue("DisplayVersion") as string, version, StringComparison.Ordinal) && InstalledHelperVersionMatches(version);
    }

    private static bool InstalledHelperVersionMatches(string version)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "helper");
        AssertSafeDirectory(directory);
        string helper = Path.Combine(directory, "NetPulse.Helper.exe");
        if ((File.GetAttributes(helper) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
        var file = FileVersionInfo.GetVersionInfo(helper);
        return new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart).ToString(3) == version;
    }

    private static string UpdatesRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        InstalledProduct, "Updates");
    private const string AdmissionName = "installed-admission-v1.json";

    private static void CreateSafeDirectory(string path)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(path));
        if (directory.Parent is { } parent) CreateSafeDirectory(parent.FullName);
        if (!Directory.Exists(directory.FullName)) Directory.CreateDirectory(directory.FullName);
        AssertSafeDirectory(directory.FullName);
    }

    private static bool ExistsRegularOrDirectory(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    // The marker is outside rollback-v1, so it cannot be confused with a pair.
    // It is created before the updater starts or the parent can exit.
    internal static void WriteAdmissionMarker(string root, string target, string previous, string version,
        string nonce, int parentPid, long parentStartTicks)
    {
        if (!IsNonce(nonce) || !IsCanonicalVersion(previous) || !IsCanonicalVersion(version) ||
            Version.Parse(previous) >= Version.Parse(version) || parentPid <= 0 || parentStartTicks <= 0 ||
            !Path.IsPathFullyQualified(target)) throw new InvalidDataException("Некорректная запись передачи обновления.");
        CreateSafeDirectory(root);
        string path = Path.Combine(root, AdmissionName);
        if (ExistsRegularOrDirectory(path)) throw new IOException("Существует незавершённая передача установленного обновления.");
        string temporary = Path.Combine(root, ".admission-" + nonce + ".tmp");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, product = InstalledProduct, appId = InstalledAppId, setupName = InstalledSetup,
            executable = InstalledExecutable, version, previousVersion = previous,
            targetDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)), nonce, parentPid, parentStartTicks
        });
        if (bytes.Length > 8192) throw new InvalidDataException("Запись передачи слишком велика.");
        bool ownedTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownedTemporary = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            AssertSafeDirectory(root);
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (ownedTemporary && File.Exists(temporary) && (File.GetAttributes(temporary) & FileAttributes.ReparsePoint) == 0)
                File.Delete(temporary);
        }
    }

    internal static bool HasAdmissionEvidence(string root)
    {
        if (!ExistsRegularOrDirectory(root)) return false;
        AssertSafeDirectory(root);
        if (ExistsRegularOrDirectory(Path.Combine(root, AdmissionName))) return true;
        // A crash before publishing a marker can leave its incomplete own
        // temporary file. Do not silently interpret it as a stable launch.
        if (Directory.EnumerateFileSystemEntries(root, ".admission-*.tmp", SearchOption.TopDirectoryOnly).Any()) return true;
        string cache = Path.Combine(root, "rollback-v1");
        if (!ExistsRegularOrDirectory(cache)) return false;
        AssertSafeDirectory(cache);
        return Directory.EnumerateFileSystemEntries(cache, ".stage-*", SearchOption.TopDirectoryOnly).Any();
    }

    // Marker target is checked independently of registry: Inno may remove the
    // uninstall key temporarily while files already exist at the installation path.
    internal static bool OrdinaryAdmissionAvailable(string root, string directory,
        string? registeredDirectory, bool hasInstalledFiles, bool updaterPresent)
    {
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        bool installedEvidence = hasInstalledFiles || (registeredDirectory is not null &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registeredDirectory)), directory,
                StringComparison.OrdinalIgnoreCase));
        try
        {
            if (ExistsRegularOrDirectory(root))
            {
                AssertSafeDirectory(root);
                string marker = Path.Combine(root, AdmissionName);
                if (ExistsRegularOrDirectory(marker))
                {
                    using var document = ReadBoundedTransaction(marker);
                    var record = document.RootElement;
                    var target = StringField(record, "targetDirectory");
                    var previous = StringField(record, "previousVersion");
                    var version = StringField(record, "version");
                    var nonce = StringField(record, "nonce");
                    // Only authoritative product/transaction fields describe a
                    // target. Malformed records are unresolved for installed copies.
                    if (!ExactFields(record, "schema", "product", "appId", "setupName", "executable",
                            "version", "previousVersion", "targetDirectory", "nonce", "parentPid", "parentStartTicks") ||
                        !IntegerField(record, "schema", 1) || StringField(record, "product") != InstalledProduct ||
                        StringField(record, "appId") != InstalledAppId || StringField(record, "setupName") != InstalledSetup ||
                        StringField(record, "executable") != InstalledExecutable || target is null ||
                        !Path.IsPathFullyQualified(target) || previous is null || version is null || nonce is null ||
                        !IsCanonicalVersion(previous) || !IsCanonicalVersion(version) || !IsNonce(nonce) ||
                        Version.Parse(previous) >= Version.Parse(version) ||
                        !record.GetProperty("parentPid").TryGetInt32(out int pid) || pid <= 0 ||
                        !record.GetProperty("parentStartTicks").TryGetInt64(out long ticks) || ticks <= 0)
                        return !installedEvidence;
                    if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)), directory,
                            StringComparison.OrdinalIgnoreCase))
                        return false;
                    // A registered installed copy still must not start a filter
                    // while the same product has another unresolved installation.
                    if (installedEvidence) return false;
                }
            }
            return !installedEvidence || (!HasAdmissionEvidence(root) && !updaterPresent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or System.Security.SecurityException)
        {
            return !installedEvidence;
        }
    }

    // Ordinary stable and unrelated portable launches do not require rollback
    // bytes. A malformed record blocks only a directory with installed evidence.
    internal static bool OrdinaryInstalledAdmissionAvailable()
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } executable ||
            !string.Equals(Path.GetFileName(executable), InstalledExecutable, StringComparison.OrdinalIgnoreCase)) return true;

        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        bool installedFiles = File.Exists(Path.Combine(directory, "netpulse-install.ini")) ||
            Directory.EnumerateFiles(directory, "unins*.dat", SearchOption.TopDirectoryOnly).Any() ||
            string.Equals(directory, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", InstalledProduct), StringComparison.OrdinalIgnoreCase);
        string? registeredDirectory = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{InstalledAppId}}}_is1");
            var command = (key?.GetValue("UninstallString") as string)?.Trim().Trim('"');
            if (!string.IsNullOrEmpty(command) && Path.IsPathFullyQualified(command))
                registeredDirectory = Path.GetDirectoryName(command);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The marker target still identifies this directory during registry changes.
        }
        // Transitional old updater uses the existing per-session mutex without
        // a marker. Observe existence only; never take ownership.
        bool updating = Mutex.TryOpenExisting(@"Local\PulseFam-Inno-NetPulse", out var updater);
        updater?.Dispose();
        return OrdinaryAdmissionAvailable(UpdatesRoot, directory, registeredDirectory, installedFiles, updating);
    }

    // Only the candidate started with --installed-update-ack calls this.
    // Once the updater durably commits, an ordinary filter launch is safe;
    // no assumption about a live PID or a deleted stage is sufficient alone.
    internal static async Task<bool> IsInstalledValidationCommittedAsync(ValidationTicket ticket, CancellationToken cancellationToken)
    {
        if (ticket.ProcessId != Environment.ProcessId || !InstalledVersionMatches(ticket.Version)) return false;
        if (!await VerifyCommittedFilterStateAsync(ticket.Root, ticket.Nonce, ticket.Version,
                ticket.PreviousVersion, ticket.ProcessId, cancellationToken).ConfigureAwait(false)) return false;
        return InstalledVersionMatches(ticket.Version);
    }

    internal static async Task<bool> VerifyCommittedFilterStateAsync(string root, string nonce,
        string version, string previous, int processId, CancellationToken cancellationToken)
    {
        if (!IsNonce(nonce) || !IsCanonicalVersion(version) || !IsCanonicalVersion(previous) ||
            Version.Parse(previous) >= Version.Parse(version) || processId <= 0) return false;
        cancellationToken.ThrowIfCancellationRequested();
        AssertSafeDirectory(root);
        string stage = Path.Combine(root, ".stage-" + nonce);
        bool hasStage;
        try { _ = File.GetAttributes(stage); hasStage = true; }
        catch (FileNotFoundException) { hasStage = false; }
        catch (DirectoryNotFoundException) { hasStage = false; }
        if (hasStage)
        {
            AssertSafeDirectory(stage);
            using var request = ReadBoundedTransaction(Path.Combine(stage, "transaction.json"));
            var value = request.RootElement;
            if (!ExactFields(value, "schema", "product", "appId", "setupName", "version", "previousVersion", "nonce", "phase") ||
                !IntegerField(value, "schema", 1) || StringField(value, "product") != InstalledProduct ||
                StringField(value, "appId") != InstalledAppId || StringField(value, "setupName") != InstalledSetup ||
                StringField(value, "version") != version || StringField(value, "previousVersion") != previous ||
                StringField(value, "nonce") != nonce || StringField(value, "phase") != "committed") return false;
            using var acknowledgement = ReadBoundedTransaction(Path.Combine(stage, "healthy.json"));
            var ack = acknowledgement.RootElement;
            if (!ExactFields(ack, "schema", "product", "appId", "version", "nonce", "pid") ||
                !IntegerField(ack, "schema", 1) || !IntegerField(ack, "pid", processId) ||
                StringField(ack, "product") != InstalledProduct || StringField(ack, "appId") != InstalledAppId ||
                StringField(ack, "version") != version || StringField(ack, "nonce") != nonce) return false;
        }
        // A removed stage is expected only after the healthy committed
        // transaction was finalized. Require both exact retained pairs even
        // then; the candidate holds the prior version from its own valid ACK.
        return await VerifyRetainedPairAsync(root, version, cancellationToken).ConfigureAwait(false) &&
            await VerifyRetainedPairAsync(root, previous, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> VerifyRetainedPairAsync(string root, string version, CancellationToken cancellationToken)
    {
        string directory = Path.Combine(root, version);
        AssertSafeDirectory(directory);
        var entries = Directory.EnumerateFileSystemEntries(directory).Select(entry => Path.GetFileName(entry) ?? "").ToArray();
        if (entries.Length != 2 || !entries.Contains("receipt.json", StringComparer.Ordinal) ||
            !entries.Contains(InstalledSetup, StringComparer.Ordinal)) return false;
        using var document = ReadBoundedTransaction(Path.Combine(directory, "receipt.json"));
        var receipt = document.RootElement;
        if (!ExactFields(receipt, "schema", "product", "appId", "setupName", "version", "byteSize",
                "sha256", "sourceTag", "assetName", "digestSource") || !IntegerField(receipt, "schema", 1) ||
            StringField(receipt, "product") != InstalledProduct || StringField(receipt, "appId") != InstalledAppId ||
            StringField(receipt, "setupName") != InstalledSetup || StringField(receipt, "assetName") != InstalledSetup ||
            StringField(receipt, "version") != version || StringField(receipt, "sourceTag") != "v" + version ||
            StringField(receipt, "digestSource") is not ("github-api" or "sha256-sidecar") ||
            !receipt.TryGetProperty("byteSize", out var sizeField) || sizeField.ValueKind != JsonValueKind.Number ||
            !sizeField.TryGetInt64(out long size) || size is < 1 or > 536870912L ||
            StringField(receipt, "sha256") is not { Length: 64 } hash ||
            !hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        string path = Path.Combine(directory, InstalledSetup);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        if (stream.Length != size) return false;
        string actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        return string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task DownloadSetupAsync(string product, string setup, Version version, string destination,
        IProgress<(long Bytes, long? Total)>? progress)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PulseFam-Updater/1.0");
        string tag = "v" + version.ToString(3);
        string root = $"https://github.com/rkfsociety/{product}/releases/download/{tag}/";
        using var release = JsonDocument.Parse(await client.GetStringAsync(
            $"https://api.github.com/repos/rkfsociety/{product}/releases/tags/{tag}").ConfigureAwait(false));
        if (release.RootElement.GetProperty("tag_name").GetString() != tag ||
            release.RootElement.GetProperty("draft").GetBoolean() || release.RootElement.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("Некорректный тег установщика.");
        var asset = release.RootElement.GetProperty("assets").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == setup);
        if (asset.GetProperty("browser_download_url").GetString() != root + setup)
            throw new InvalidDataException("Некорректный адрес установщика.");
        string? digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        string expected;
        if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            expected = digest[7..];
        else
        {
            bool hasSidecar = release.RootElement.GetProperty("assets").EnumerateArray()
                .Any(a => a.GetProperty("name").GetString() == setup + ".sha256");
            string sums = await client.GetStringAsync(root + (hasSidecar ? setup + ".sha256" : "SHA256SUMS.txt")).ConfigureAwait(false);
            expected = sums.Split('\n').Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Where(parts => parts.Length > 0 && (hasSidecar && parts.Length == 1 ||
                    parts.Length == 2 && parts[1].TrimStart('*') == setup))
                .Select(parts => parts[0]).Single();
        }
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("Некорректная контрольная сумма.");
        using var response = await client.GetAsync(root + setup, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        const long limit = 512L * 1024 * 1024;
        long? total = response.Content.Headers.ContentLength;
        long expectedSize = asset.GetProperty("size").GetInt64();
        if (expectedSize is < 1 or > limit || (total.HasValue && total != expectedSize))
            throw new InvalidDataException("Некорректный размер пакета.");
        await using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
        {
            byte[] buffer = new byte[81920];
            long bytes = 0, last = 0;
            int count;
            while ((count = await input.ReadAsync(buffer).ConfigureAwait(false)) != 0)
            {
                if ((bytes += count) > expectedSize) throw new InvalidDataException("Пакет слишком велик.");
                await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
                long now = Environment.TickCount64;
                if (now - last >= 200) { progress?.Report((bytes, total)); last = now; }
            }
            if (bytes != expectedSize) throw new InvalidDataException("Пакет скачан не полностью.");
            progress?.Report((bytes, total));
        }
        await using var file = File.OpenRead(destination);
        string actual = Convert.ToHexString(await SHA256.HashDataAsync(file).ConfigureAwait(false));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма SHA-256 не совпала.");
    }

    internal static void SeedCurrent(string source)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(source)) return;
        string? work = null;
        string? script = null;
        try
        {
            if (!IsInstalled(InstalledAppId) || !OrdinaryInstalledAdmissionAvailable() ||
                Environment.ProcessPath is not { } executable ||
                !string.Equals(Path.GetFileName(executable), InstalledExecutable, StringComparison.OrdinalIgnoreCase))
                return;
            var actual = FileVersionInfo.GetVersionInfo(executable);
            string version = new Version(actual.FileMajorPart, actual.FileMinorPart, actual.FileBuildPart).ToString(3);
            if (!InstalledVersionMatches(version)) return;
            work = Directory.CreateTempSubdirectory("NetPulse-seed-").FullName;
            script = Path.Combine(work, "installed-update.ps1");
            using var stream = typeof(InstalledUpdate).Assembly.GetManifestResourceStream("Pulse.InstalledUpdate.ps1")
                ?? throw new IOException("Помощник обновления отсутствует.");
            using var reader = new StreamReader(stream);
            File.WriteAllText(script, reader.ReadToEnd(), new UTF8Encoding(true));
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false, CreateNoWindow = true
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                "-SeedCurrent", "-Product", InstalledProduct, "-AppId", InstalledAppId, "-SetupName", InstalledSetup,
                "-Executable", InstalledExecutable, "-Version", version, "-TargetDirectory", AppContext.BaseDirectory,
                "-SetupPath", source })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            // Keep the single-instance lease until this private helper exits:
            // the helper checks existing admission evidence and never installs,
            // launches or stops the app. Network calls have their own timeouts.
            process?.WaitForExit();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException or JsonException or ArgumentException)
        {
            // A missing/unverified current installer must not fail the install.
            // The subsequent update still requires a verified rollback pair.
        }
        finally
        {
            try
            {
                if (script is not null && File.Exists(script)) File.Delete(script);
                if (work is not null && Directory.Exists(work)) Directory.Delete(work);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task StartAsync(string product, string appId, string setup, string executable, Version version,
        IProgress<(long Bytes, long? Total)>? progress = null, string? preparedPath = null)
    {
        if (product != InstalledProduct || appId != InstalledAppId || setup != InstalledSetup || executable != InstalledExecutable)
            throw new InvalidDataException("Параметры установленного NetPulse не совпадают.");
        if (!OperatingSystem.IsWindows() || !IsInstalled(appId))
            throw new InvalidOperationException("Установка Inno Setup не найдена.");
        var work = Path.Combine(Path.GetTempPath(), product + "-updater-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        bool admissionCreated = false;
        try
        {
            var payload = Path.Combine(work, setup);
            if (preparedPath is null)
                await DownloadSetupAsync(product, setup, version, payload, progress).ConfigureAwait(false);
            else
                await Task.Run(() => File.Copy(preparedPath, payload)).ConfigureAwait(false);
            var script = Path.Combine(work, "installed-update.ps1");
            using var stream = typeof(InstalledUpdate).Assembly.GetManifestResourceStream("Pulse.InstalledUpdate.ps1")
                ?? throw new IOException("Помощник обновления отсутствует.");
            using var reader = new StreamReader(stream);
            File.WriteAllText(script, reader.ReadToEnd(), new UTF8Encoding(true));
            // The currently running installed version and helper must be exact.
            using var registration = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{InstalledAppId}}}_is1");
            var previous = registration?.GetValue("DisplayVersion") as string;
            if (previous is null || !IsCanonicalVersion(previous) || !InstalledVersionMatches(previous) ||
                Version.Parse(previous) >= version)
                throw new InvalidDataException("Текущая установка не соответствует ожидаемой версии.");
            string nonce = Guid.NewGuid().ToString("N");
            using (var parent = Process.GetCurrentProcess())
                WriteAdmissionMarker(UpdatesRoot, AppContext.BaseDirectory, previous, version.ToString(3),
                    nonce, parent.Id, parent.StartTime.ToUniversalTime().Ticks);
            admissionCreated = true;
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false, CreateNoWindow = true
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                "-Product", product, "-AppId", appId, "-SetupName", setup, "-Executable", executable,
                "-Version", version.ToString(3), "-ParentId", Environment.ProcessId.ToString(), "-AdmissionNonce", nonce,
                "-TargetDirectory", AppContext.BaseDirectory, "-SetupPath", payload })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить обновление.");
            await Task.Delay(500).ConfigureAwait(false);
            if (process.HasExited) throw new IOException("Помощник обновления завершился преждевременно.");
        }
        catch
        {
            // Once the durable marker is published the helper launch outcome
            // can be uncertain. Only its verified recovery may retire the marker.
            if (!admissionCreated && Directory.Exists(work)) Directory.Delete(work, true);
            throw;
        }
    }
}
