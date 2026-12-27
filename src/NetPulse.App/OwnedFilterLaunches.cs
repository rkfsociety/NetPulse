using System.ComponentModel;
using System.Diagnostics;

namespace NetPulse.App;

/// <summary>Proof of exit of only helpers started by this standalone instance.</summary>
internal sealed class OwnedFilterLaunches
{
    private sealed class Attempt
    {
        public Process? Process;
        public bool Settled;
    }

    private readonly object _gate = new();
    private readonly List<Attempt> _attempts = [];
    private bool _updating;

    internal bool TryBeginUpdate()
    {
        lock (_gate)
        {
            if (_updating) return false;
            _updating = true;
            return true;
        }
    }

    internal void EndUpdate()
    {
        lock (_gate) _updating = false;
    }

    internal async Task RunAsync(Func<Process?> start)
    {
        var attempt = new Attempt();
        lock (_gate)
        {
            if (_updating) throw new InvalidOperationException("Обновление: запуск фильтрации временно недоступен.");
            _attempts.Add(attempt);
        }

        Process? process = null;
        bool proven = false;
        try
        {
            process = start() ?? throw new IOException("Запуск помощника не подтверждён.");
            lock (_gate) attempt.Process = process;
            // Keep the exact Process returned by Start, not a PID search.
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (!process.HasExited) throw new IOException("Завершение помощника не подтверждено.");
            int code = process.ExitCode;
            proven = true;
            if (code != 0) throw new IOException($"Помощник завершился с кодом {code}.");
        }
        catch (Win32Exception ex) when (process is null && ex.NativeErrorCode == 1223)
        {
            // Explicit UAC cancellation before obtaining any process handle.
            proven = true;
            throw;
        }
        finally
        {
            lock (_gate)
            {
                attempt.Settled = true;
                if (proven)
                {
                    _attempts.Remove(attempt);
                    process?.Dispose();
                }
                // No handle or failed wait is uncertain: retain evidence;
                // never kill the helper, enumerate another process or reset a driver.
            }
        }
    }

    internal async Task WaitForExitProofAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!_updating) throw new InvalidOperationException("Нет разрешения на установленное обновление.");
                foreach (var attempt in _attempts.ToArray())
                {
                    if (!attempt.Settled) continue;
                    if (attempt.Process is not { } process)
                        throw new IOException("Запуск собственного помощника не подтверждён. Установка отменена.");
                    try
                    {
                        if (process.HasExited)
                        {
                            _attempts.Remove(attempt);
                            process.Dispose();
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        // The original handle cannot currently prove exit.
                    }
                }
                if (_attempts.Count == 0) return;
            }
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }
}
