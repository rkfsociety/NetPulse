using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Microsoft.Win32;
using NetPulse.Core;
using NetPulse.PulseModule;

namespace NetPulse.App;

public sealed class NetPulseApplication : Application
{
    private NetPulseView? _view;
    private bool _exit;
    private TrayIcon? _tray;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme { Palettes = { [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#38BDF8") } } });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetPulse");
            var store = new TrafficSettingsStore(directory);
            TrafficSettings settings;
            try { settings = store.Load(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // Не записываем исключение (может содержать пользовательские пути).
                // Исходный файл остаётся нетронутым до явного сохранения.
                settings = TrafficSettings.Default;
            }
            // Реальное состояние автозапуска читается без изменения реестра.
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                settings = settings with { Autostart = key?.GetValue("NetPulse") is string command && !string.IsNullOrWhiteSpace(command) };
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
            _view = new NetPulseView(settings, directory, LaunchHelper, store.SaveAsync, SetAutostart, ReleaseCheck.CheckAsync, ReleaseCheck.Open, async release =>
            {
                await ReleaseCheck.InstallAsync(release, new Progress<(long Bytes, long? Total)>(p =>
                {
                    string total = p.Total is > 0 ? $" / {p.Total.Value / 1048576.0:F1} МиБ ({100.0 * p.Bytes / p.Total.Value:F0}%)" : "";
                    _view?.ReportUpdateProgress($"Скачивание: {p.Bytes / 1048576.0:F1} МиБ{total}");
                }));
                _exit = true;
                if (_view is not null) await _view.DisposeAsync();
                _tray?.Dispose();
                desktop.Shutdown();
            }, () =>
            {
                Directory.CreateDirectory(Path.Combine(directory, "Logs"));
                Process.Start(new ProcessStartInfo(Path.Combine(directory, "Logs")) { UseShellExecute = true });
            });
            using var iconStream = AssetLoader.Open(new Uri("avares://NetPulse.App/Assets/NetPulse.ico"));
            var icon = new WindowIcon(iconStream);
            var window = new Window { Title = "NetPulse", Icon = icon, Width = 1000, Height = 740, MinWidth = 640, MinHeight = 450, Content = _view };
            desktop.MainWindow = window;
            window.Opened += (_, _) => PortableUpdater.ConfirmStartup(Environment.GetCommandLineArgs());
            var updateChecks = new CancellationTokenSource();
            desktop.Exit += (_, _) => { updateChecks.Cancel(); updateChecks.Dispose(); };
            window.Opened += async (_, _) =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), updateChecks.Token);
                    while (!updateChecks.IsCancellationRequested)
                    {
                        if (_view?.AutomaticUpdatesEnabled == true)
                            await Dispatcher.UIThread.InvokeAsync(() => _view.CheckForUpdatesAsync());
                        await Task.Delay(TimeSpan.FromHours(12), updateChecks.Token);
                    }
                }
                catch (OperationCanceledException) when (updateChecks.IsCancellationRequested) { }
            };
            var show = new NativeMenuItem("Открыть NetPulse");
            show.Click += (_, _) => { window.Show(); window.Activate(); };
            var exit = new NativeMenuItem("Выход");
            exit.Click += async (_, _) =>
            {
                _exit = true;
                if (_view is not null) await _view.DisposeAsync();
                _tray?.Dispose();
                desktop.Shutdown();
            };
            _tray = new TrayIcon { Icon = icon, ToolTipText = "NetPulse", Menu = new NativeMenu { Items = { show, exit } } };
            _tray.Clicked += (_, _) => { window.Show(); window.Activate(); };
            TrayIcon.SetIcons(this, new TrayIcons { _tray });
            window.Closing += (_, e) => { if (!_exit) { e.Cancel = true; window.Hide(); } };
            if (desktop.Args?.Contains("--autostart") == true && settings.Autostart)
            {
                window.Opened += async (_, _) =>
                {
                    window.Hide();
                    try { await _view.StartMonitoringAsync(); }
                    catch (Exception) { window.Show(); }
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task LaunchHelper(string pipe)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "helper", "NetPulse.Helper.exe");
        var start = new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--pipe");
        start.ArgumentList.Add(pipe);
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить помощник.");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException($"Помощник завершился с кодом {process.ExitCode}.");
    }

    private static void SetAutostart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled)
        {
            string exe = Environment.ProcessPath ?? throw new IOException("Не найден путь приложения.");
            key.SetValue("NetPulse", $"\"{exe}\" --autostart");
        }
        else key.DeleteValue("NetPulse", false);
    }
}
