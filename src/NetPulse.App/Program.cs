using Avalonia;

namespace NetPulse.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return;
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
            return;
        }
        if (PortableUpdater.RecoverIfNeeded(args)) return;
        Build().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder Build() => AppBuilder.Configure<NetPulseApplication>()
        .UsePlatformDetect().LogToTrace();
}
