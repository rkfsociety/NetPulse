using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using NetPulse.Core;

namespace NetPulse.Helper;

internal sealed class TrafficEngine : IDisposable
{
    private readonly ConcurrentDictionary<FlowKey, (uint Pid, ulong Endpoint)> _flows = new();
    private volatile Dictionary<FlowKey, uint> _table = new();
    private volatile ConnectionInfo[] _connectionRows = [];
    private readonly ConcurrentDictionary<uint, (string Path, long Down, long Up)> _counts = new();
    private readonly ConcurrentDictionary<uint, string> _paths = new();
    private readonly Channel<Packet> _packets = Channel.CreateBounded<Packet>(8192);
    private readonly SemaphoreSlim _capacity = new(4096);
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Task> _tasks = [];
    private volatile TrafficSettings _settings = TrafficSettings.Default;
    private nint _network, _flow, _socket;
    private long _unknown;
    private string? _error;
    private AdapterInfo[] _adapters = [];
    private long _nextAdapterRead;
    private bool _disposed;
    private volatile uint _foreground;
    private volatile uint _downloadLeader;

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    private sealed record Packet(PacketBuffer Buffer, DivertAddress Address, uint Pid, string Path)
    {
        public byte[] Bytes => Buffer.Bytes;
        public int Length => Buffer.Length;
    }

    public void Start()
    {
        try
        {
            _flow = WinDivert.Open("true", 2, 0, 1 | 4);
            _socket = WinDivert.Open("true", 3, 0, 1 | 4);
            RefreshTable();
            _network = WinDivert.Open("true", 0, 0, 0);
            _tasks.Add(Task.Factory.StartNew(() => Run(() => ReadEvents(_flow, false)), TaskCreationOptions.LongRunning));
            _tasks.Add(Task.Factory.StartNew(() => Run(() => ReadEvents(_socket, true)), TaskCreationOptions.LongRunning));
            _tasks.Add(Task.Factory.StartNew(() => Run(ReadPackets), TaskCreationOptions.LongRunning));
            _tasks.Add(Task.Run(() => RunAsync(Schedule)));
            _tasks.Add(Task.Run(() => RunAsync(RefreshLoop)));
        }
        catch { Dispose(); throw; }
    }

    public void Configure(TrafficSettings settings) { settings.Validate(); _settings = settings; }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { _error = Diagnostics.Describe("Обработка событий WinDivert", ex); _stop.Cancel(); }
    }
    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { _error = Diagnostics.Describe("Планировщик или обновление таблиц", ex); _stop.Cancel(); }
    }

    private unsafe void ReadEvents(nint handle, bool socket)
    {
        while (!_stop.IsCancellationRequested)
        {
            DivertAddress address;
            if (!WinDivert.WinDivertRecv(handle, null, 0, null, &address)) { Failed("Чтение событий соединений"); break; }
            try
            {
                if (address.Protocol is not (6 or 17)) continue;
                var key = address.GetKey();
                if ((!socket && address.Event == 1) || (socket && address.Event is 4 or 6))
                    _flows[key] = (address.Pid, address.Endpoint);
                else if ((!socket && address.Event == 2) || (socket && address.Event == 7))
                {
                    if (_flows.TryGetValue(key, out var current) && current.Endpoint == address.Endpoint)
                        _flows.TryRemove(key, out _);
                }
            }
            catch (Exception ex) { _error = ex.Message; }
        }
    }

    private unsafe void ReadPackets()
    {
        var buffer = new byte[65575];
        fixed (byte* ptr = buffer)
        {
            while (!_stop.IsCancellationRequested)
            {
                DivertAddress address;
                uint length;
                if (!WinDivert.WinDivertRecv(_network, ptr, (uint)buffer.Length, &length, &address))
                { Failed("Чтение пакетов"); break; }
                uint pid = 0;
                if (PacketParser.TryParse(buffer.AsSpan(0, (int)length), address.Outbound, out var key))
                {
                    if (_flows.TryGetValue(key, out var flow)) pid = flow.Pid;
                    else if (!_table.TryGetValue(key, out pid) && key.Protocol == 17)
                    {
                        if (!_table.TryGetValue(key with { RemoteAddress = "0.0.0.0", RemotePort = 0 }, out pid))
                            _table.TryGetValue(key with { RemoteAddress = "::", RemotePort = 0 }, out pid);
                        if (pid == 0)
                            _table.TryGetValue(key with { LocalAddress = key.LocalAddress.Contains(':') ? "::" : "0.0.0.0",
                                RemoteAddress = key.LocalAddress.Contains(':') ? "::" : "0.0.0.0", RemotePort = 0 }, out pid);
                    }
                }
                if (pid == 0) Interlocked.Add(ref _unknown, length);
                string path = pid == 0 ? "" : _paths.GetOrAdd(pid, ResolvePath);
                long down = address.Outbound ? 0 : length, up = address.Outbound ? length : 0;
                if (pid != 0)
                    _counts.AddOrUpdate(pid, (path, down, up), (_, old) => old.Path == path
                        ? (path, old.Down + down, old.Up + up) : (path, down, up));
                // После успешно завершённой записи владение буфером переходит планировщику.
                var packet = new Packet(new PacketBuffer(buffer.AsSpan(0, (int)length)), address, pid, path);
                bool acquired = false;
                try
                {
                    _capacity.Wait(_stop.Token);
                    acquired = true;
                    _packets.Writer.WriteAsync(packet, _stop.Token).AsTask().GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    if (acquired) _capacity.Release();
                    Send(packet);
                    break;
                }
                catch
                {
                    if (acquired) _capacity.Release();
                    Return(packet);
                    throw;
                }
            }
        }
    }

    private static string ResolvePath(uint pid)
    {
        try { using var process = Process.GetProcessById((int)pid); return process.MainModule?.FileName ?? $"PID {pid}"; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return $"PID {pid}"; }
    }

    private void Failed(string operation)
    {
        if (!_stop.IsCancellationRequested)
        {
            int code = Marshal.GetLastWin32Error();
            _error = Diagnostics.Describe(operation, new System.ComponentModel.Win32Exception(code));
            _stop.Cancel();
        }
    }

    private async Task RefreshLoop()
    {
        var previous = new Dictionary<uint, long>();
        var activity = new Dictionary<uint, (long Bytes, long Time)>();
        try
        {
            while (true)
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint foreground);
                _foreground = foreground;
                var counts = _counts.ToArray();
                long tick = Environment.TickCount64;
                foreach (var p in counts)
                {
                    long bytes = p.Value.Down + p.Value.Up;
                    if (!activity.TryGetValue(p.Key, out var last) || last.Bytes != bytes)
                        activity[p.Key] = (bytes, tick);
                    else if (tick - last.Time > 60_000)
                    {
                        _counts.TryRemove(p);
                        activity.Remove(p.Key);
                    }
                }
                _downloadLeader = counts.Select(p => (p.Key, Delta: Math.Max(0, p.Value.Down - previous.GetValueOrDefault(p.Key))))
                    .Where(p => p.Delta > 0).OrderByDescending(p => p.Delta).Select(p => p.Key).FirstOrDefault();
                previous = counts.ToDictionary(p => p.Key, p => p.Value.Down);
                await Task.Delay(TimeSpan.FromSeconds(1), _stop.Token);
                RefreshTable();
                _paths.Clear();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void RefreshTable()
    {
        var connections = WindowsConnectionTable.Read();
        _connectionRows = connections;
        var rows = ConnectionTable.Convert(connections);
        var next = new Dictionary<FlowKey, uint>();
        foreach (var row in rows) next[row.Key] = row.Pid;
        _table = next;
    }

    private async Task Schedule()
    {
        var queues = new Dictionary<(uint Pid, bool Out), Queue<Packet>>();
        var appBuckets = new Dictionary<(string, bool), RateBucket>();
        var globalDown = new RateBucket();
        var globalUp = new RateBucket();
        var credits = new Dictionary<(uint, bool), int>();
        int cursor = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                if (queues.Count == 0 && !await _packets.Reader.WaitToReadAsync(_stop.Token)) break;
                while (_packets.Reader.TryRead(out var packet))
                {
                    var key = (packet.Pid, packet.Address.Outbound);
                    if (!queues.TryGetValue(key, out var q)) queues[key] = q = new();
                    q.Enqueue(packet);
                }
                var settings = _settings;
                double now = _clock.Elapsed.TotalSeconds;
                int sent = 0;
                var keys = queues.Keys.ToArray();
                // Очереди получают квант пропорционально приоритету и начинают обход по очереди.
                for (int n = 0; n < keys.Length; n++)
                {
                    var key = keys[(cursor + n) % keys.Length];
                    var queue = queues[key];
                    var first = queue.Peek();
                    int weight = TrafficPolicy.Priority(settings, first.Path, key.Pid != 0 && key.Pid == _foreground,
                        key.Pid != 0 && key.Pid == _downloadLeader)
                        switch { TrafficPriority.High => 4, TrafficPriority.Low => 1, _ => 2 };
                    credits.TryGetValue(key, out int credit);
                    credit = Math.Min(131072, credit + 1514 * weight);
                    while (queue.Count > 0)
                    {
                        var packet = queue.Peek();
                        var decision = TrafficPolicy.Decide(settings, packet.Path, key.Out, key.Pid != 0 && key.Pid == _foreground,
                            key.Pid != 0 && key.Pid == _downloadLeader);
                        if (decision.Block) { Return(queue.Dequeue()); _capacity.Release(); continue; }
                        long? globalRate = key.Out ? settings.UploadBytesPerSecond : settings.DownloadBytesPerSecond;
                        var appKey = (packet.Path.ToUpperInvariant(), key.Out);
                        if (!appBuckets.TryGetValue(appKey, out var bucket)) appBuckets[appKey] = bucket = new();
                        var global = key.Out ? globalUp : globalDown;
                        int size = packet.Length;
                        if (credit < size) break;
                        bool appReady = decision.Rate is null || bucket.CanConsume(decision.Rate.Value, size, now);
                        bool globalReady = globalRate is null || global.CanConsume(globalRate.Value, size, now);
                        if (!appReady || !globalReady) break;
                        if (decision.Rate is not null) bucket.Consume(size);
                        if (globalRate is not null) global.Consume(size);
                        Send(queue.Dequeue());
                        _capacity.Release();
                        credit -= size;
                        sent++;
                    }
                    if (queue.Count == 0) { queues.Remove(key); credits.Remove(key); }
                    else credits[key] = credit;
                }
                if (keys.Length > 0) cursor = (cursor + 1) % keys.Length;
                if (sent == 0) await Task.Delay(1, _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            foreach (var queue in queues.Values) while (queue.TryDequeue(out var packet)) FlushPacket(packet);
            while (_packets.Reader.TryRead(out var packet)) FlushPacket(packet);
        }
    }

    private static void Return(Packet packet) => packet.Buffer.Dispose();

    private void FlushPacket(Packet packet)
    {
        try { Send(packet); }
        catch (Exception ex) { _error ??= Diagnostics.Describe("Завершение очереди пакетов", ex); }
        finally { _capacity.Release(); }
    }

    private unsafe void Send(Packet packet)
    {
        try
        {
            var address = packet.Address;
            fixed (byte* ptr = packet.Bytes)
            {
                WinDivert.WinDivertHelperCalcChecksums(ptr, (uint)packet.Length, &address, 0);
                if (!WinDivert.WinDivertSend(_network, ptr, (uint)packet.Length, null, &address)) Failed("Отправка пакета");
            }
        }
        finally { Return(packet); }
    }

    public TrafficSnapshot Snapshot()
    {
        var connections = _connectionRows.Select(c =>
        {
            string path = _paths.GetOrAdd(c.Pid, ResolvePath);
            return c with { Path = Path.IsPathFullyQualified(path) ? path : null,
                Application = Path.IsPathFullyQualified(path) ? Path.GetFileNameWithoutExtension(path) : path };
        }).ToArray();
        if (Environment.TickCount64 >= _nextAdapterRead)
        {
            _adapters = NetworkAdapters.Read();
            _nextAdapterRead = Environment.TickCount64 + 30_000;
        }
        return new(DateTimeOffset.UtcNow, _counts.Select(p => new ProcessTraffic(p.Key, p.Value.Path, p.Value.Down, p.Value.Up)).ToArray(),
            connections, _adapters, Interlocked.Read(ref _unknown), _error);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        if (_flow != 0) WinDivert.WinDivertShutdown(_flow, 1);
        if (_socket != 0) WinDivert.WinDivertShutdown(_socket, 1);
        if (_network != 0) WinDivert.WinDivertShutdown(_network, 1);
        bool workersStopped;
        try { workersStopped = Task.WaitAll(_tasks.ToArray(), TimeSpan.FromSeconds(5)); }
        catch (AggregateException ex) { _error = ex.Message; workersStopped = _tasks.All(task => task.IsCompleted); }
        if (workersStopped)
        {
            // Отмена могла прийти сразу после последнего чтения планировщика.
            while (_packets.Reader.TryRead(out var packet)) FlushPacket(packet);
        }
        else _error ??= "Рабочие задачи не завершились за отведённое время.";
        if (_flow != 0) WinDivert.WinDivertClose(_flow);
        if (_socket != 0) WinDivert.WinDivertClose(_socket);
        if (_network != 0) WinDivert.WinDivertClose(_network);
        // Рекомендация 9: детерминированный сброс после отказа драйвера — повторный запуск
        // не наследует частичные сопоставления, счётчики и списки адаптеров.
        if (workersStopped)
        {
            _flows.Clear();
            _table = new();
            _connectionRows = [];
            _counts.Clear();
            _paths.Clear();
            _adapters = [];
            _nextAdapterRead = 0;
            Interlocked.Exchange(ref _unknown, 0);
        }
    }
}
