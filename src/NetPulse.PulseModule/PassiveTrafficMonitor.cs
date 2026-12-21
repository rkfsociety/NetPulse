using System.Net.NetworkInformation;
using NetPulse.Core;

namespace NetPulse.PulseModule;

// Reads interface counters only. No packet capture, injection, elevation or probes.
internal sealed class PassiveTrafficMonitor
{
    private CancellationTokenSource? _stop;
    private Task? _worker;
    public volatile string? SelectedId;
    public bool Running => _stop is not null;
    public event Action<TrafficSnapshot>? Snapshot;

    public void Start()
    {
        if (_stop is not null) return;
        var stop = _stop = new CancellationTokenSource();
        _worker = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                do
                {
                    try { Snapshot?.Invoke(Read(SelectedId)); }
                    catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
                    { Snapshot?.Invoke(new(DateTimeOffset.UtcNow, [], [], [], 0, Diagnostics.Describe("Чтение счётчиков Windows", ex))); }
                } while (await timer.WaitForNextTickAsync(stop.Token));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
    }

    internal static TrafficSnapshot Read(string? selectedId)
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
        ConnectionInfo[] connections;
        try
        {
            connections = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Select(c => new ConnectionInfo(0, "TCP", c.LocalEndPoint.ToString(), c.RemoteEndPoint.ToString())).ToArray();
        }
        catch (NetworkInformationException) { connections = []; }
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
    }
}
