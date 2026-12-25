using System.Globalization;
using System.Text;

namespace NetPulse.Core;

public enum DiagnosticSource { Standalone, Module }
public enum DiagnosticEvent { Started, Stopped, ReadFailed, CountersAvailable, CountersUnavailable, SettingsSaved, ModuleInitialized, ModuleDisposed }

/// <summary>
/// Опциональные диагностические события без пользовательских данных. События
/// выбираются из закрытого списка: произвольный текст, исключения и снимки не принимаются.
/// </summary>
public sealed class DiagnosticLog
{
    private const int MaxFileBytes = 256 * 1024;
    private const int RetentionDays = 7;
    private static readonly object Gate = new();
    private readonly string _directory;
    private readonly string _prefix;
    private bool _enabled, _details;
    private DateOnly? _lastCleanup;

    public DiagnosticLog(DiagnosticSource source, TrafficSettings settings, string? directory = null)
    {
        _prefix = source == DiagnosticSource.Module ? "health-module-" : "health-standalone-";
        _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetPulse", "Logs");
        Configure(settings);
        lock (Gate)
        {
            try { Cleanup(DateOnly.FromDateTime(DateTime.UtcNow)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Configure(TrafficSettings settings)
    {
        lock (Gate)
        {
            _enabled = settings.DiagnosticLogging;
            _details = _enabled && settings.DiagnosticDetails;
        }
    }

    public void Write(DiagnosticEvent value)
    {
        if (!Enum.IsDefined(value)) return;
        lock (Gate)
        {
            bool detail = value is DiagnosticEvent.CountersAvailable or DiagnosticEvent.CountersUnavailable or DiagnosticEvent.SettingsSaved;
            if (!_enabled || (detail && !_details)) return;
            try
            {
                DateTime now = DateTime.UtcNow;
                DateOnly date = DateOnly.FromDateTime(now);
                Directory.CreateDirectory(_directory);
                Cleanup(date);
                string file = Path.Combine(_directory, _prefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
                string level = value == DiagnosticEvent.ReadFailed ? "WARN" : detail ? "DEBUG" : "INFO";
                byte[] entry = Encoding.UTF8.GetBytes($"{now:O} {level} {value}\n");
                using var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                if (stream.Length + entry.Length > MaxFileBytes) return;
                stream.Seek(0, SeekOrigin.End);
                stream.Write(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Отказ диагностического журнала не прерывает мониторинг.
            }
        }
    }

    private void Cleanup(DateOnly date)
    {
        if (_lastCleanup == date || !Directory.Exists(_directory)) return;
        foreach (string file in Directory.EnumerateFiles(_directory, _prefix + "*.log"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (DateOnly.TryParseExact(name[_prefix.Length..], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var stamp) &&
                (stamp <= date.AddDays(-RetentionDays) || stamp > date))
                File.Delete(file);
        }
        _lastCleanup = date;
    }
}
