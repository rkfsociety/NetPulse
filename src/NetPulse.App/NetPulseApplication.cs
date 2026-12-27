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
    private bool _viewDisposing;
    private TrayIcon? _tray;
    private readonly OwnedFilterLaunches _filterLaunches = new();
    private readonly bool _installedValidationRequired = Environment.GetCommandLineArgs()
        .Contains("--installed-update-ack", StringComparer.OrdinalIgnoreCase);
    private PulseInstallation.InstalledUpdate.ValidationTicket? _validationTicket;
    private volatile bool _installedValidationReady;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme { Palettes = { [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#35B8EA") } } });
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
                bool viewAdmission = false, helperAdmission = false, handedOff = false;
                var view = _view ?? throw new InvalidOperationException("Интерфейс не готов.");
                try
                {
                    await ReleaseCheck.InstallAsync(release, new Progress<(long Bytes, long? Total)>(p =>
                    {
                        string total = p.Total is > 0 ? $" / {p.Total.Value / 1048576.0:F1} МиБ ({100.0 * p.Bytes / p.Total.Value:F0}%)" : "";
                        view.ReportUpdateProgress($"Скачивание: {p.Bytes / 1048576.0:F1} МиБ{total}");
                    }), async () =>
                    {
                        // A just-launched candidate cannot start a second installed update
                        // while its earlier rollback transaction remains unresolved.
                        await EnsureInstalledValidationReadyAsync();
                        if (!view.TryBeginInstalledUpdate())
                            throw new InvalidOperationException("Перед установкой остановите фильтрацию обычной кнопкой мониторинга и дождитесь завершения помощника.");
                        viewAdmission = true;
                        if (!_filterLaunches.TryBeginUpdate())
                            throw new InvalidOperationException("Установленное обновление уже готовится.");
                        helperAdmission = true;
                        view.ReportUpdateProgress("Проверяю завершение собственного помощника…");
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        try
                        {
                            await view.WaitForFilterLaunchesAsync(timeout.Token);
                            await _filterLaunches.WaitForExitProofAsync(timeout.Token);
                        }
                        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                        {
                            throw new TimeoutException("Завершение собственного помощника не подтверждено. Установка не запущена.");
                        }
                    });
                    handedOff = true;
                    _exit = true;
                    _viewDisposing = true;
                    await view.DisposeAsync();
                    _tray?.Dispose();
                    desktop.Shutdown();
                }
                finally
                {
                    // Once the updater is waiting for this parent, do not allow
                    // a new filter until the existing shutdown has completed.
                    if (!handedOff)
                    {
                        if (helperAdmission) _filterLaunches.EndUpdate();
                        if (viewAdmission) view.EndInstalledUpdate();
                    }
                }
            }, () =>
            {
                Directory.CreateDirectory(Path.Combine(directory, "Logs"));
                Process.Start(new ProcessStartInfo(Path.Combine(directory, "Logs")) { UseShellExecute = true });
            }, requireFilterStart: EnsureInstalledValidationReadyAsync);
            using var iconStream = AssetLoader.Open(new Uri("avares://NetPulse.App/Assets/NetPulse.ico"));
            var icon = new WindowIcon(iconStream);
            var window = new Window { Title = "NetPulse", Icon = icon, Width = 1000, Height = 740, MinWidth = 640, MinHeight = 450, Content = _view };
            desktop.MainWindow = window;
            window.Opened += (_, _) => PortableUpdater.ConfirmStartup(Environment.GetCommandLineArgs());
            var startupView = _view;
            if (_installedValidationRequired)
                window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (_exit || _viewDisposing || startupView is null || !ReferenceEquals(_view, startupView) ||
                            !ReferenceEquals(desktop.MainWindow, window) || !ReferenceEquals(window.Content, startupView) ||
                            !window.IsVisible || window.WindowState == WindowState.Minimized)
                        {
                            viewStartupWarning();
                            return;
                        }
                        _validationTicket = PulseInstallation.InstalledUpdate.ConfirmInstalledStartup(Environment.GetCommandLineArgs());
                        if (_validationTicket is null) viewStartupWarning();
                    }
                    catch (Exception)
                    {
                        viewStartupWarning();
                    }
                }, DispatcherPriority.Background);
            void viewStartupWarning() => _view?.ReportUpdateProgress(
                "Подтверждение установленной версии не завершено. Фильтрация недоступна до проверки обновления.");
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
                _viewDisposing = true;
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

    private async Task EnsureInstalledValidationReadyAsync()
    {
        if (!_installedValidationRequired)
        {
            bool available = false;
            try { available = await Task.Run(PulseInstallation.InstalledUpdate.OrdinaryInstalledAdmissionAvailable); }
            catch (Exception) { }
            if (!available)
                throw new InvalidOperationException("Сохраняется незавершённое установленное обновление. Фильтрация недоступна до проверки восстановления.");
            return;
        }
        if (_installedValidationReady) return;
        bool verified = false;
        if (_validationTicket is { } ticket)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                // Receipt hashes can be large: verification stays off the UI thread.
                verified = await Task.Run(() => PulseInstallation.InstalledUpdate
                    .IsInstalledValidationCommittedAsync(ticket, timeout.Token), timeout.Token);
            }
            catch (Exception)
            {
                // An uncertain candidate must not start a helper while rollback
                // can still terminate this app. Ordinary launches are unaffected.
            }
        }
        if (!verified)
            throw new InvalidOperationException("Проверка установленного обновления ещё не завершена. Фильтрация пока недоступна; повторите после завершения обновления.");
        _installedValidationReady = true;
    }

    private Task LaunchHelper(string pipe)
    {
        if (_installedValidationRequired && !_installedValidationReady)
            throw new InvalidOperationException("Не подтверждено завершение обновления; собственный помощник не запущен.");
        if (!_installedValidationRequired && !PulseInstallation.InstalledUpdate.OrdinaryInstalledAdmissionAvailable())
            throw new InvalidOperationException("Незавершённое установленное обновление: собственный помощник не запущен.");
        var path = Path.Combine(AppContext.BaseDirectory, "helper", "NetPulse.Helper.exe");
        var start = new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--pipe");
        start.ArgumentList.Add(pipe);
        return _filterLaunches.RunAsync(() => Process.Start(start));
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
