using System.Text.Json;

namespace NetPulse.Core;

public sealed class TrafficHistory
{
    private readonly string _file;
    private readonly Dictionary<(DateTimeOffset Hour, string Path), UsageEntry> _entries = new();
    private readonly Dictionary<(uint Pid, string Path), (long Down, long Up)> _last = new();
    private DateTimeOffset _lastPrunedHour;

    public TrafficHistory(string file)
    {
        _file = file;
        if (!File.Exists(file)) return;
        foreach (var entry in JsonSerializer.Deserialize<UsageEntry[]>(File.ReadAllText(file)) ?? [])
            _entries[(entry.Hour, entry.Path)] = entry;
    }

    public void Add(TrafficSnapshot snapshot)
    {
        var utc = snapshot.Time.ToUniversalTime();
        var hour = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
        if (snapshot.Counter is { } counter)
        {
            string path = "Адаптер: " + counter.Name;
            var identity = (0u, counter.Id);
            if (_last.TryGetValue(identity, out var previous))
            {
                var key = (hour, path);
                _entries.TryGetValue(key, out var entry);
                _entries[key] = new(hour, path, (entry?.DownloadBytes ?? 0) + Math.Max(0, counter.DownloadBytes - previous.Down),
                    (entry?.UploadBytes ?? 0) + Math.Max(0, counter.UploadBytes - previous.Up));
            }
            _last.Clear();
            _last[identity] = (counter.DownloadBytes, counter.UploadBytes);
            Prune(utc);
            return;
        }
        var next = new Dictionary<(uint, string), (long, long)>();
        foreach (var p in snapshot.Processes)
        {
            _last.TryGetValue((p.Pid, p.Path), out var old);
            long down = Math.Max(0, p.DownloadBytes - old.Down), up = Math.Max(0, p.UploadBytes - old.Up);
            var key = (hour, p.Path);
            _entries.TryGetValue(key, out var entry);
            _entries[key] = new(hour, p.Path, (entry?.DownloadBytes ?? 0) + down, (entry?.UploadBytes ?? 0) + up);
            next[(p.Pid, p.Path)] = (p.DownloadBytes, p.UploadBytes);
        }
        _last.Clear();
        foreach (var pair in next) _last[pair.Key] = pair.Value;
        Prune(utc);
    }

    private void Prune(DateTimeOffset utc)
    {
        if (_lastPrunedHour.Year == utc.Year && _lastPrunedHour.Month == utc.Month &&
            _lastPrunedHour.Day == utc.Day && _lastPrunedHour.Hour == utc.Hour) return;
        foreach (var key in _entries.Keys.Where(k => k.Hour < utc.AddMonths(-13)).ToArray()) _entries.Remove(key);
        _lastPrunedHour = utc;
    }

    public UsageEntry[] Since(DateTimeOffset start) => _entries.Values.Where(e => e.Hour >= start).ToArray();
    public void ResetSession() => _last.Clear();

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_entries.Values));
        File.Move(temp, _file, true);
    }
}
