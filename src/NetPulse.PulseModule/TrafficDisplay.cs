using System.Globalization;
using NetPulse.Core;

namespace NetPulse.PulseModule;

// Только представление уже полученных замеров. Не читает сеть и не
// вмешивается в накопление истории или фильтрацию пакетов.
internal static class TrafficDisplay
{
    internal static string Rate(double? bytesPerSecond)
    {
        if (bytesPerSecond is not double value || !double.IsFinite(value) || value < 0) return "—";
        var (scale, unit) = RateScale(value);
        return $"{(value / scale).ToString("0.#", CultureInfo.CurrentCulture)} {unit}";
    }

    internal static (double Scale, string Unit) RateScale(double peak) => peak switch
    {
        >= 1024d * 1024 * 1024 => (1024d * 1024 * 1024, "ГиБ/с"),
        >= 1024d * 1024 => (1024d * 1024, "МиБ/с"),
        >= 1024d => (1024d, "КиБ/с"),
        _ => (1, "Б/с")
    };

    internal static string Bytes(decimal? bytes)
    {
        if (bytes is not decimal value || value < 0) return "—";
        decimal scale = 1;
        string unit = "Б";
        if (value >= 1024m) { scale = 1024m; unit = "КиБ"; }
        if (value >= 1048576m) { scale = 1048576m; unit = "МиБ"; }
        if (value >= 1073741824m) { scale = 1073741824m; unit = "ГиБ"; }
        if (value >= 1099511627776m) { scale = 1099511627776m; unit = "ТиБ"; }
        return $"{(value / scale).ToString("0.##", CultureInfo.CurrentCulture)} {unit}";
    }

    internal static int MetricColumns(double width) => width >= 920 ? 4 : width >= 440 ? 2 : 1;

    internal sealed record HistoryRow(string Path, bool IsAdapter, decimal Down, decimal Up)
    {
        internal string DisplayName => IsAdapter ? Path["Адаптер: ".Length..] : System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
    }

    internal static HistoryRow[] HistoryRows(IEnumerable<UsageEntry> entries) =>
        entries.GroupBy(e => e.Path)
            .Select(g => new HistoryRow(g.Key, g.Key.StartsWith("Адаптер: ", StringComparison.Ordinal),
                g.Sum(e => (decimal)e.DownloadBytes), g.Sum(e => (decimal)e.UploadBytes)))
            .OrderByDescending(r => r.IsAdapter)
            .ThenByDescending(r => r.Down + r.Up)
            .ThenBy(r => r.Path, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
}

internal readonly record struct TrafficPoint(DateTimeOffset Time, double DownRate, double UpRate,
    long DownBytes, long UpBytes);

// Окно только измеренных интервалов. Не является накопителем сеансовой
// истории и сбрасывается при разрыве вместо подстановки нулей.
internal sealed class TrafficWindow
{
    private readonly Queue<TrafficPoint> _points = new();
    internal const int Capacity = 60;
    internal int Count => _points.Count;
    internal TrafficPoint[] Points => _points.ToArray();
    internal decimal? Downloaded => Count == 0 ? null : _points.Sum(p => (decimal)p.DownBytes);
    internal decimal? Uploaded => Count == 0 ? null : _points.Sum(p => (decimal)p.UpBytes);
    internal double? PeakDownload => Count == 0 ? null : _points.Max(p => p.DownRate);
    internal double? PeakUpload => Count == 0 ? null : _points.Max(p => p.UpRate);

    internal bool Add(TrafficPoint point)
    {
        if (!double.IsFinite(point.DownRate) || !double.IsFinite(point.UpRate) ||
            point.DownRate < 0 || point.UpRate < 0 || point.DownBytes < 0 || point.UpBytes < 0)
        {
            Clear();
            return false;
        }
        if (_points.Count > 0 && !TrafficGraph.IsMeasuredInterval(
                (point.Time - _points.Last().Time).TotalSeconds, false, true, true))
        {
            Clear();
            return false;
        }
        _points.Enqueue(point);
        while (_points.Count > Capacity) _points.Dequeue();
        return true;
    }

    internal void Clear() => _points.Clear();

    internal static double Position(DateTimeOffset first, DateTimeOffset last, DateTimeOffset value)
    {
        var span = (last - first).TotalSeconds;
        return span > 0 ? Math.Clamp((value - first).TotalSeconds / span, 0, 1) : 1;
    }
}
