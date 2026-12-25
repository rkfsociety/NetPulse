namespace NetPulse.Core;

public enum TrafficMode { Automatic, Gaming, Work, Download, Economy, Custom }
public enum TrafficPriority { Low, Normal, High }

public sealed record AppRule(string Path, bool Block = false, long? DownloadBytesPerSecond = null,
    long? UploadBytesPerSecond = null, TrafficPriority Priority = TrafficPriority.Normal);

public sealed record TrafficSettings(TrafficMode Mode, long? DownloadBytesPerSecond,
    long? UploadBytesPerSecond, AppRule[] Rules, bool Autostart = false, bool CheckForUpdates = true)
{
    // Идентификатор интерфейса — предпочтение пользователя, а не временный fallback.
    public string? SelectedAdapterId { get; init; }
    public bool DiagnosticLogging { get; init; }
    public bool DiagnosticDetails { get; init; }

    public static TrafficSettings Default => new(TrafficMode.Automatic, null, null, []);

    public void Validate()
    {
        static bool ValidRate(long? rate) => rate is null or >= 1024 and <= 1_000_000_000_000;
        if (!Enum.IsDefined(Mode) || !ValidRate(DownloadBytesPerSecond) || !ValidRate(UploadBytesPerSecond)
            || Rules is null || Rules.Length > 256
            || SelectedAdapterId is { } id && (string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(char.IsControl))
            || DiagnosticDetails && !DiagnosticLogging)
            throw new ArgumentException("Некорректные общие настройки.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in Rules)
        {
            if (rule is null || !Path.IsPathFullyQualified(rule.Path) ||
                !rule.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                !paths.Add(Path.GetFullPath(rule.Path)) || !Enum.IsDefined(rule.Priority) ||
                !ValidRate(rule.DownloadBytesPerSecond) || !ValidRate(rule.UploadBytesPerSecond))
                throw new ArgumentException("Некорректное правило приложения.");
        }
    }
}

public sealed record ProcessTraffic(uint Pid, string Path, long DownloadBytes, long UploadBytes);
public sealed record ConnectionInfo(uint Pid, string Protocol, string Local, string Remote)
{
    public string State { get; init; } = "";
    public string? Application { get; init; }
    public string? Path { get; init; }
}
public sealed record AdapterInfo(string Name, string Description, int Index, bool Up)
{
    public string? Diagnostic { get; init; }
}
public sealed record TrafficSnapshot(DateTimeOffset Time, ProcessTraffic[] Processes,
    ConnectionInfo[] Connections, AdapterInfo[] Adapters, long UnattributedBytes, string? Error = null)
{
    public AdapterCounter? Counter { get; init; }
}
public sealed record AdapterCounter(string Id, string Name, long DownloadBytes, long UploadBytes);
public sealed record UsageEntry(DateTimeOffset Hour, string Path, long DownloadBytes, long UploadBytes);
