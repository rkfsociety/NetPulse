using System.Net.NetworkInformation;
using System.Diagnostics;
using NetPulse.Core;

namespace NetPulse.PulseModule;

// Reads interface counters only. No packet capture, injection, elevation or probes.
internal sealed class PassiveTrafficMonitor(DiagnosticLog log)
{
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private readonly Dictionary<uint, (string? Name, string? Path, long Expires)> _applications = new();
    public volatile string? SelectedId;
    public bool Running => _stop is not null;
    public event Action<TrafficSnapshot>? Snapshot;

    public void Start()
    {
        if (_stop is not null) return;
        log.Write(DiagnosticEvent.Started);
        var stop = _stop = new CancellationTokenSource();
        _worker = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            bool? available = null;
            try
            {
                do
                {
                    try
                    {
                        var snapshot = Read(SelectedId, _applications);
                        bool hasCounters = snapshot.Counter is not null;
                        if (available != hasCounters)
                        {
                            available = hasCounters;
                            log.Write(hasCounters ? DiagnosticEvent.CountersAvailable : DiagnosticEvent.CountersUnavailable);
                        }
                        Snapshot?.Invoke(snapshot);
                    }
                    catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
                    {
                        log.Write(DiagnosticEvent.ReadFailed);
                        Snapshot?.Invoke(new(DateTimeOffset.UtcNow, [], [], [], 0, Diagnostics.Describe("Чтение счётчиков Windows", ex)));
                    }
                } while (await timer.WaitForNextTickAsync(stop.Token));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
    }

    internal static TrafficSnapshot Read(string? selectedId) => Read(selectedId, new());

    private static TrafficSnapshot Read(string? selectedId, Dictionary<uint, (string? Name, string? Path, long Expires)> applications)
    {
        var counters = new List<AdapterCounter>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try
            {
                if (!adapter.Supports(NetworkInterfaceComponent.IPv4) && !adapter.Supports(NetworkInterfaceComponent.IPv6)) continue;
                var stats = adapter.GetIPStatistics();
                counters.Add(new(adapter.Id, adapter.Name, stats.BytesReceived, stats.BytesSent));
            }
            catch (NetworkInformationException) { /* Интерфейс может не предоставлять IP-счётчики. */ }
        }
        var selected = counters.FirstOrDefault(c => c.Id == selectedId) ?? counters.FirstOrDefault();
        var connections = WindowsConnectionTable.Read();
        long now = Environment.TickCount64;
        foreach (uint pid in connections.Select(c => c.Pid).Distinct())
        {
            if (applications.TryGetValue(pid, out var cached) && cached.Expires > now) continue;
            string? name = null, path = null;
            if (pid != 0 && pid <= int.MaxValue)
            {
                try
                {
                    using var process = Process.GetProcessById((int)pid);
                    name = process.ProcessName;
                    try { path = process.MainModule?.FileName; }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            applications[pid] = (name, path, now + 30_000);
        }
        var live = connections.Select(c => c.Pid).ToHashSet();
        foreach (uint pid in applications.Keys.Where(pid => !live.Contains(pid)).ToArray()) applications.Remove(pid);
        for (int i = 0; i < connections.Length; i++)
        {
            var app = applications[connections[i].Pid];
            connections[i] = connections[i] with { Application = app.Name, Path = app.Path };
        }
        return new(DateTimeOffset.UtcNow, [], connections, counters.Select(c => new AdapterInfo(c.Name, c.Id, 0, true)).ToArray(), 0)
        { Counter = selected };
    }

    public async Task StopAsync()
    {
        var stop = _stop;
        if (stop is null) return;
        _stop = null;
        stop.Cancel();
        if (_worker is not null) await _worker.ConfigureAwait(false);
        _worker = null;
        stop.Dispose();
        log.Write(DiagnosticEvent.Stopped);
    }
}
