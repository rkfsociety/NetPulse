using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using NetPulse.App;
using NetPulse.Core;
using NetPulse.PulseModule;

internal static class OwnedFilterChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        var gate = new OwnedFilterLaunches();
        string fixtureKey = "RKFSociety.NetPulse.Test." + Guid.NewGuid().ToString("N");
        using var independent = SingleInstanceLease.TryAcquire(fixtureKey);
        check(independent is not null, "Независимая тестовая аренда фильтра");
        using (var child = Start("hold"))
        {
            Task launch = gate.RunAsync(() => child);
            try
            {
                check(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)) == "ready",
                    "Собственный тестовый помощник запущен");
                check(gate.TryBeginUpdate() && !gate.TryBeginUpdate(), "Одна подготовка установленного обновления");
                using var timeout = new CancellationTokenSource(150);
                bool pending = false;
                try { await gate.WaitForExitProofAsync(timeout.Token); }
                catch (OperationCanceledException) { pending = true; }
                check(pending && !child.HasExited, "Неподтверждённый выход блокирует только установку без завершения процесса");
                bool invoked = false, denied = false;
                try { await gate.RunAsync(() => { invoked = true; return null; }); }
                catch (InvalidOperationException) { denied = true; }
                check(denied && !invoked, "Новый запуск помощника во время подготовки отклонён до Process.Start");
                await child.StandardInput.WriteLineAsync("exit");
                await launch.WaitAsync(TimeSpan.FromSeconds(15));
                using var proofTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await gate.WaitForExitProofAsync(proofTimeout.Token);
                gate.EndUpdate();
            }
            finally
            {
                if (!launch.IsCompleted)
                {
                    await child.StandardInput.WriteLineAsync("exit");
                    await launch.WaitAsync(TimeSpan.FromSeconds(15));
                }
            }
        }
        check(SingleInstanceLease.TryAcquire(fixtureKey) is null,
            "Подготовка не забирает и не освобождает независимую аренду");

        bool cancelled = false;
        try { await gate.RunAsync(() => throw new Win32Exception(1223)); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { cancelled = true; }
        check(cancelled && gate.TryBeginUpdate(), "Отмена UAC не создаёт неопределённый помощник");
        using (var proofTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            await gate.WaitForExitProofAsync(proofTimeout.Token);
        gate.EndUpdate();

        bool nonzero = false;
        try { await gate.RunAsync(() => Start("nonzero")).WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (IOException) { nonzero = true; }
        check(nonzero && gate.TryBeginUpdate(), "Выход с ошибкой остаётся доказанным выходом, а не зависшим помощником");
        using (var proofTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            await gate.WaitForExitProofAsync(proofTimeout.Token);
        gate.EndUpdate();

        try { await gate.RunAsync(() => throw new IOException("Synthetic unknown launch")); }
        catch (IOException) { }
        check(gate.TryBeginUpdate(), "Начата проверка неопределённого запуска");
        bool unknown = false;
        using (var proofTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            try { await gate.WaitForExitProofAsync(proofTimeout.Token); }
            catch (IOException) { unknown = true; }
        }
        gate.EndUpdate();
        check(unknown, "Нет подтверждённого дескриптора — установка не разрешена");

        await using var client = new TrafficClient();
        var eof = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopIssued = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await client.StartAsync(TrafficSettings.Default, async name =>
            {
                // In-process fixture only: no helper EXE, UAC, driver or network.
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(5000);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                string? settings = await reader.ReadLineAsync();
                string? end;
                try { end = await reader.ReadLineAsync(); }
                catch (IOException) when (stopIssued.Task.IsCompletedSuccessfully) { end = null; }
                eof.TrySetResult(settings is not null && end is null);
                await release.Task;
            }).WaitAsync(TimeSpan.FromSeconds(15));
            stopIssued.TrySetResult(true);
            await client.DisposeAsync();
            check(await eof.Task.WaitAsync(TimeSpan.FromSeconds(15)), "Остановка закрывает только собственный канал");
            using (var timeout = new CancellationTokenSource(150))
            {
                bool pending = false;
                try { await client.WaitForLaunchesAsync(timeout.Token); }
                catch (OperationCanceledException) { pending = true; }
                check(pending, "После EOF ожидается фактическое завершение собственного запуска");
            }
        }
        finally { release.TrySetResult(true); }
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            await client.WaitForLaunchesAsync(timeout.Token);
        check(!client.Running, "После завершения предыдущего запуска фильтрация остаётся выключенной");
    }

    private static Process Start(string mode)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException();
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(OwnedFilterChecks).Assembly.Location);
        info.ArgumentList.Add("--owned-filter-probe");
        info.ArgumentList.Add(mode);
        return Process.Start(info) ?? throw new InvalidOperationException("Не запущен синтетический процесс.");
    }
}
