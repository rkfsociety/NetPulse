using Avalonia;

namespace NetPulse.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (PortableUpdater.RecoverIfNeeded(args)) return;
        Build().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder Build() => AppBuilder.Configure<NetPulseApplication>()
        .UsePlatformDetect().LogToTrace();
}
