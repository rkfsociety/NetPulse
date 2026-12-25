using System.Diagnostics;
using NetPulse.Core;

internal static class SingleInstanceChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = "RKFSociety.NetPulse.Test." + Guid.NewGuid().ToString("N");
        string other = name + ".OtherProduct";
        using (var first = Start(name, "hold"))
        {
            try
            {
                check(await Read(first) == "primary", "Единственный экземпляр: первый процесс владеет арендой");
                check(await Probe(name) == "duplicate", "Второй процесс не получает аренду");
                check(await Probe(other) == "primary", "Другой продукт не блокируется");
                await first.StandardInput.WriteLineAsync("exit");
                await Exited(first);
            }
            finally { StopFixture(first); }
        }
        check(await Probe(name) == "primary", "После обычного выхода аренда свободна");
        using (var crash = Start(name, "hold"))
        {
            try
            {
                check(await Read(crash) == "primary", "Аренда получена перед аварийным выходом");
                // Завершаем только созданный выше тестовый процесс, не пользовательское приложение.
                crash.Kill();
                await crash.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            }
            finally { StopFixture(crash); }
        }
        check(await Probe(name) == "primary", "После аварийного выхода аренда свободна");
        var lease = SingleInstanceLease.TryAcquire(name);
        check(lease is not null && SingleInstanceLease.TryAcquire(name) is null, "Повтор в том же процессе отклонён");
        await Task.Run(() => lease?.Dispose());
        lease?.Dispose();
        using var reacquired = SingleInstanceLease.TryAcquire(name);
        check(reacquired is not null, "Асинхронное освобождение и повторный Dispose безопасны");
    }

    private static Process Start(string key, string hold)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Не определён тестовый процесс.");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(SingleInstanceChecks).Assembly.Location);
        info.ArgumentList.Add("--instance-probe");
        info.ArgumentList.Add(key);
        info.ArgumentList.Add(hold);
        return Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить тестовый процесс.");
    }

    private static async Task<string?> Probe(string key)
    {
        using var process = Start(key, "exit");
        try
        {
            var result = await Read(process);
            await Exited(process);
            return result;
        }
        finally { StopFixture(process); }
    }

    private static Task<string?> Read(Process process) =>
        process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));

    private static async Task Exited(Process process)
    {
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Тестовый процесс завершился с ошибкой: " + await process.StandardError.ReadToEndAsync());
    }

    private static void StopFixture(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit(5000);
        }
    }
}
