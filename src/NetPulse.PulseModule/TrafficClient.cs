using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using NetPulse.Core;

namespace NetPulse.PulseModule;

internal sealed class TrafficClient : IAsyncDisposable
{
    private NamedPipeServerStream? _pipe;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _writeGate = new(1);
    private CancellationTokenSource? _stop;
    public event Action<TrafficSnapshot>? Snapshot;
    public bool Running => _stop is not null;

    public async Task StartAsync(TrafficSettings settings, Func<string, Task> launch)
    {
        if (Running) return;
        var stop = _stop = new();
        string name = "NetPulse-" + Guid.NewGuid().ToString("N");
        var pipe = _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Exception? launchError = null;
        _ = Task.Run(async () =>
        {
            try { await launch(name); }
            catch (Exception ex)
            {
                if (!stop.IsCancellationRequested) { launchError = ex; stop.Cancel(); }
            }
        });
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            await pipe.WaitForConnectionAsync(timeout.Token);
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            // Рекомендация 6: клиент объявляет версию протокола IPC первым кадром.
            await _writer.WriteLineAsync(IpcProtocol.Hello(IpcProtocol.SupportedVersion));
            await UpdateAsync(settings);
            _ = ReadLoop(pipe, stop);
        }
        catch (Exception) when (launchError is not null)
        {
            await DisposeAsync();
            throw new IOException("Не удалось запустить помощник: " + launchError.Message, launchError);
        }
        catch { await DisposeAsync(); throw; }
    }

    public async Task UpdateAsync(TrafficSettings settings)
    {
        settings.Validate();
        await _writeGate.WaitAsync();
        try { if (_writer is not null) await _writer.WriteLineAsync(JsonSerializer.Serialize(settings)); }
        finally { _writeGate.Release(); }
    }

    private async Task ReadLoop(Stream pipe, CancellationTokenSource stop)
    {
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            while (await reader.ReadLineAsync(stop.Token) is { } line)
            {
                var snapshot = JsonSerializer.Deserialize<TrafficSnapshot>(line);
                if (snapshot is not null) Snapshot?.Invoke(snapshot);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            if (!stop.IsCancellationRequested) Snapshot?.Invoke(new(DateTimeOffset.UtcNow, [], [], [], 0, ex.Message));
        }
        finally
        {
            if (!stop.IsCancellationRequested)
                Snapshot?.Invoke(new(DateTimeOffset.UtcNow, [], [], [], 0, "Помощник остановлен."));
        }
    }

    public ValueTask DisposeAsync()
    {
        _stop?.Cancel();
        _pipe?.Dispose();
        _writer = null;
        _pipe = null;
        _stop = null;
        return ValueTask.CompletedTask;
    }
}
