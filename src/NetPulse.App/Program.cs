using Avalonia;
using NetPulse.Core;

namespace NetPulse.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        bool installedAck = args.Contains("--installed-update-ack", StringComparer.OrdinalIgnoreCase);
        if (installedAck && (args.Contains("--update-ack", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--startup-smoke-test", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--autostart", StringComparer.OrdinalIgnoreCase))) return 1;
        SingleInstanceLease? lease;
        try { lease = SingleInstanceLease.TryAcquire(SingleInstanceLease.AppKey); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or WaitHandleCannotBeOpenedException)
        {
            // Если имя недоступно, не запускаем второй экземпляр без защиты.
            return 1;
        }
        using var instance = lease;
        if (instance is null)
            return installedAck || args.Contains("--update-ack", StringComparer.OrdinalIgnoreCase) ||
                   args.Contains("--startup-smoke-test", StringComparer.OrdinalIgnoreCase) ? 1 : 0;
        if (args.Contains("--seed-installed-cache", StringComparer.OrdinalIgnoreCase))
        {
            if (args.Length != 2 || !string.Equals(args[0], "--seed-installed-cache", StringComparison.OrdinalIgnoreCase))
                return 1;
            // Inno supplies its exact source, not a trusted hash. The helper
            // independently verifies the official release before any cache write.
            PulseInstallation.InstalledUpdate.SeedCurrent(args[1]);
            return 0;
        }
        if (args.Contains("--startup-smoke-test", StringComparer.OrdinalIgnoreCase))
        {
            Build().SetupWithoutStarting();
            string directory = Directory.CreateTempSubdirectory("netpulse-smoke-").FullName;
            try
            {
                var view = new NetPulse.PulseModule.NetPulseView(NetPulse.Core.TrafficSettings.Default, directory,
                    _ => Task.CompletedTask, _ => Task.CompletedTask);
                view.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally { Directory.Delete(directory, recursive: true); }
            return 0;
        }
        if (PortableUpdater.RecoverIfNeeded(args)) return 0;
        return Build().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder Build() => AppBuilder.Configure<NetPulseApplication>()
        .UsePlatformDetect().LogToTrace();
}
