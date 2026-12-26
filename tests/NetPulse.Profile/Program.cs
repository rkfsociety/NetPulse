using System.Diagnostics;
using System.Collections.Specialized;
using System.Reflection;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetPulse.Core;
using NetPulse.PulseModule;
using PCPulse.Contracts;

internal sealed class ProfileApp : Application
{
    public override void Initialize()
    {
        if (Environment.GetEnvironmentVariable("NETPULSE_PROFILE_DASHBOARD") == "1")
            RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Environment.GetEnvironmentVariable("NETPULSE_PROFILE_DASHBOARD") == "1")
                DashboardScenario.Start(desktop);
            else
            {
                var window = new Window { Width = 1100, Height = 700, Content = ProfileScenario.Create(), Title = "NetPulse 500 profile" };
                desktop.MainWindow = window;
                ProfileScenario.Completed = _ => window.Close();
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}

// This module is a test fixture for an isolated PCPulse data directory.
public sealed class ProfileModule : IPulseModule
{
    public PulseModuleDescriptor Descriptor => new NetPulseModule().Descriptor;
    public Task InitializeAsync(IPulseHostContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Control CreateView() => ProfileScenario.Create();
    public Task<PulseStatusSummary?> GetSummaryAsync(CancellationToken cancellationToken = default) => Task.FromResult<PulseStatusSummary?>(null);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal static class ProfileScenario
{
    public static Action<string>? Completed;
    public static Control Create()
    {
        var type = typeof(NetPulseModule).Assembly.GetType("NetPulse.PulseModule.ConnectionsView", true)!;
        var view = (Control)Activator.CreateInstance(type, nonPublic: true)!;
        var update = type.GetMethod("Update")!;
        int tick = 0;
        var process = Process.GetCurrentProcess();
        TimeSpan startCpu = default;
        long startTime = 0, peakMemory = 0;
        int peakRows = 0;
        bool stress = Environment.GetEnvironmentVariable("NETPULSE_PROFILE_STRESS") == "1";
        int ticksPerSecond = stress ? 10 : 1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.0 / ticksPerSecond) };
        timer.Tick += (_, _) =>
        {
            tick++;
            var connections = Enumerable.Range(0, 500).Select(i =>
                new ConnectionInfo((uint)(100 + i / 5), "TCP", $"10.0.0.1:{10000 + i}",
                    $"192.0.2.{i % 250 + 1}:{443 + i % 3}")
                {
                    Application = $"Application {i / 5:D3}",
                    Path = Environment.ProcessPath,
                    State = i == tick / ticksPerSecond % 500 ? "CloseWait" : "Established"
                }).ToArray();
            if (stress && tick % 2 == 0) Array.Reverse(connections);
            update.Invoke(view, [connections]);
            process.Refresh();
            peakMemory = Math.Max(peakMemory, process.WorkingSet64);
            peakRows = Math.Max(peakRows, view.GetVisualDescendants().OfType<ListBoxItem>().Count());
            if (tick == 3 * ticksPerSecond) { startCpu = process.TotalProcessorTime; startTime = Stopwatch.GetTimestamp(); peakMemory = process.WorkingSet64; }
            if (tick < 13 * ticksPerSecond) return;
            double seconds = Stopwatch.GetElapsedTime(startTime).TotalSeconds;
            string result = FormattableString.Invariant($"CPU cores={(process.TotalProcessorTime - startCpu).TotalSeconds / seconds:F3}; peak working set MiB={peakMemory / 1048576.0:F1}; realized ListBoxItems={peakRows}; seconds={seconds:F1}");
            Console.WriteLine(result);
            var output = Environment.GetEnvironmentVariable("NETPULSE_PROFILE_OUTPUT");
            if (!string.IsNullOrEmpty(output)) File.WriteAllText(output, result);
            timer.Stop();
            if (Environment.GetEnvironmentVariable("NETPULSE_PROFILE_VERIFY") == "1")
                Verify(view, type, update, connections, () => Completed?.Invoke(result));
            else Completed?.Invoke(result);
        };
        view.AttachedToVisualTree += (_, _) => timer.Start();
        view.DetachedFromVisualTree += (_, _) => timer.Stop();
        return view;
    }
    private static void Verify(Control view, Type type, MethodInfo update, ConnectionInfo[] connections, Action done)
    {
        T Field<T>(string name) => (T)type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            Console.WriteLine("OK " + name);
        }
        if (OperatingSystem.IsWindows())
        {
            var icons = type.Assembly.GetType("NetPulse.PulseModule.ApplicationIcons", true)!;
            var attach = icons.GetMethod("Attach", BindingFlags.Public | BindingFlags.Static)!;
            var first = new Image();
            var second = new Image();
            attach.Invoke(null, [first, Environment.ProcessPath]);
            attach.Invoke(null, [second, Environment.ProcessPath]);
            Check(first.Source is not null && ReferenceEquals(first.Source, second.Source), "icon cache");
        }
        var list = Field<ListBox>("_list");
        var search = Field<TextBox>("_search");
        var group = Field<CheckBox>("_group");
        var hide = Field<CheckBox>("_hideLocal");
        var render = type.GetMethod("Render", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var changes = 0;
        var notifications = (INotifyCollectionChanged)list.ItemsSource!;
        NotifyCollectionChangedEventHandler handler = (_, _) => changes++;
        notifications.CollectionChanged += handler;
        update.Invoke(view, [connections.Reverse().ToArray()]);
        Check(changes == 0, "reordered snapshot does not rebuild rows");
        notifications.CollectionChanged -= handler;
        search.Text = "Application 001";
        render.Invoke(view, null);
        Check(list.Items.Count == 5, "search");
        group.IsChecked = true;
        render.Invoke(view, null);
        Check(list.Items.Count == 6, "grouping");
        search.Text = "";
        group.IsChecked = false;
        hide.IsChecked = true;
        render.Invoke(view, null);
        Check(list.Items.Count == 500, "local filter");
        var headers = Field<Button[]>("_headers");
        headers[7].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Field<int>("_sort") == 7, "sort");
        list.ScrollIntoView(400);
        Dispatcher.UIThread.Post(() =>
        {
            int realized = list.GetRealizedContainers().Count();
            Check(realized > 0 && realized < 100, "virtualization after scroll");
            done();
        }, DispatcherPriority.Background);
    }

}

// Проверка визуальной проекции на синтетических снимках. Ни один вызов
// не запускает мониторинг, ICMP, UAC, фильтрацию или реальный updater.
internal static class DashboardScenario
{
    internal static void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        string directory = Path.Combine(Path.GetTempPath(), "NetPulse-dashboard-" + Guid.NewGuid().ToString("N"));
        int launchCalls = 0, saveCalls = 0, updateChecks = 0, openCalls = 0, installCalls = 0;
        var fixtureRelease = new NetPulseReleaseInfo(new Version(0, 1, 17),
            new Uri("https://github.com/rkfsociety/NetPulse/releases/tag/v0.1.17"),
            "# NetPulse 0.1.17\n## Что нового\n- Синтетическое описание выпуска.");
        var view = new NetPulseView(TrafficSettings.Default, directory,
            _ => { launchCalls++; throw new InvalidOperationException("Synthetic dashboard must not launch helper"); },
            _ => { saveCalls++; throw new InvalidOperationException("Synthetic dashboard must not save settings"); },
            checkUpdates: () => ++updateChecks == 1 ? Task.FromResult<NetPulseReleaseInfo?>(fixtureRelease) :
                Task.FromException<NetPulseReleaseInfo?>(new IOException("Synthetic check failure")),
            openRelease: _ => { openCalls++; throw new InvalidOperationException("Synthetic dashboard must not open link"); },
            installUpdate: _ => { installCalls++; throw new InvalidOperationException("Synthetic dashboard must not install update"); });
        var window = new Window
        {
            Width = 1280, Height = 900, Content = view,
            Title = "NetPulse · синтетический стенд", Background = Avalonia.Media.Brush.Parse("#0D131D")
        };
        desktop.MainWindow = window;
        var type = typeof(NetPulseView);
        T Field<T>(string name) => (T)type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        var render = type.GetMethod("RenderDashboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Check(bool success, string name)
        {
            if (!success) throw new InvalidOperationException(name);
            Console.WriteLine("OK " + name);
        }
        async Task SettleLayoutAsync()
        {
            // Размер окна сам по себе не подтверждает, что обновлённые
            // TextBlock/SelectionBox и их шаблоны уже прошли measure/arrange.
            await Task.Delay(150);
            view.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => view.UpdateLayout(), DispatcherPriority.Background);
            Check(view.IsMeasureValid && view.IsArrangeValid, "native layout settled");
        }
        void Screenshot(string filename)
        {
            string? output = Environment.GetEnvironmentVariable("NETPULSE_DASHBOARD_OUTPUT");
            if (string.IsNullOrWhiteSpace(output)) return;
            Directory.CreateDirectory(output);
            int width = (int)Math.Ceiling(view.Bounds.Width), height = (int)Math.Ceiling(view.Bounds.Height);
            Check(width > 0 && height > 0, "native layout measured");
            using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            bitmap.Render(view);
            using var file = File.Create(Path.Combine(output, filename));
            bitmap.Save(file, new PngBitmapEncoderOptions());
            Check(file.Length > 0, "rendered synthetic PNG");
        }
        window.Opened += async (_, _) =>
        {
            int exit = 0;
            try
            {
                await Task.Delay(300);
                Field<TextBlock>("_status").Text = "СИНТЕТИЧЕСКИЙ СНИМОК · мониторинг не запускался";
                Check(Field<TextBlock>("_downloadRate").Text == "—", "initial no data");
                var start = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
                var adapters = new[] { new AdapterInfo("Ethernet (стенд)", "fixture-ethernet", 0, true),
                    new AdapterInfo("Wi-Fi (стенд)", "fixture-wifi", 0, true) };
                long cumulativeDown = 0, cumulativeUp = 0;
                TrafficSnapshot Snapshot(int index) => new(start.AddSeconds(index), [], [], adapters, 0)
                    { Counter = new AdapterCounter("fixture-ethernet", "Ethernet (стенд)", cumulativeDown, cumulativeUp) };
                render.Invoke(view, [Snapshot(0), false, 0L, 0L, 0d, false]);
                Check(Field<TextBlock>("_windowTraffic").Text == "—", "initial interval not invented");
                for (int i = 1; i <= 60; i++)
                {
                    long down = (long)(1048576 * (2 + Math.Sin(i / 5.0)));
                    long up = (long)(262144 * (2 + Math.Cos(i / 8.0)));
                    cumulativeDown += down;
                    cumulativeUp += up;
                    render.Invoke(view, [Snapshot(i), true, down, up, 1d, false]);
                }
                Check(Field<TextBlock>("_sampleCount").Text?.StartsWith("60 ", StringComparison.Ordinal) == true, "actual sample count");
                Check(Field<TextBlock>("_sourceValue").Text == "Ethernet (стенд)", "actual source label");
                Check(Field<TextBlock>("_connectionCount").Text == "Соединения: —", "passive view does not assert connection count");
                Check(Field<StackPanel>("_adapterRows").Children.Count == 2 &&
                    Field<ComboBox>("_adapterSelection").SelectedIndex == 0, "adapter rows and selected source");
                Check(Field<TextBlock>("_downloadRate").Text != "—" && Field<TextBlock>("_windowTraffic").Text != "—", "measured rates and volume");
                for (int attempt = 0; attempt < 20 && view.Bounds.Width < 920; attempt++) await Task.Delay(50);
                Check(view.Bounds.Width >= 920, "wide viewport");
                await SettleLayoutAsync();
                var combo = Field<ComboBox>("_adapterSelection");
                Check(combo.SelectedItem is string selected && selected == "Ethernet (стенд)" &&
                    combo.SelectionBoxItem is string displayed && displayed == selected, "actual selection box item");
                Check(combo.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.Text == "Ethernet (стенд)" && label.IsEffectivelyVisible && label.Bounds.Width > 0 && label.Bounds.Height > 0),
                    "selected adapter text has visible layout");
                var totals = Field<TextBlock>("_sourceTotals");
                Check(totals.Bounds.Height > totals.FontSize * 2 && totals.IsMeasureValid && totals.IsArrangeValid,
                    "cumulative source text measured on multiple lines");
                Screenshot("netpulse-dashboard-wide-synthetic.png");
                window.Width = 680;
                window.Height = 800;
                for (int attempt = 0; attempt < 20 && view.Bounds.Width >= 920; attempt++) await Task.Delay(50);
                Check(view.Bounds.Width > 0 && view.Bounds.Width < 920, "compact viewport");
                await SettleLayoutAsync();
                Check(combo.SelectionBoxItem is string compactDisplayed && compactDisplayed == "Ethernet (стенд)",
                    "selected adapter retained after layout resize");
                Screenshot("netpulse-dashboard-compact-synthetic.png");
                // Даже ошибочно переданный признак измерения не должен рисовать
                // скорость, если реальная временная координата выпала из окна.
                render.Invoke(view, [Snapshot(67), true, 100L, 50L, 1d, false]);
                Check(Field<TextBlock>("_sampleCount").Text?.StartsWith("0 ", StringComparison.Ordinal) == true &&
                    Field<TextBlock>("_windowTraffic").Text == "—" && Field<TextBlock>("_downloadRate").Text == "—",
                    "rejected timestamp clears rates and graph instead of fabricating zero");
                var filteringSnapshot = new TrafficSnapshot(start.AddSeconds(68), [],
                    [new ConnectionInfo(1, "TCP", "192.0.2.1:1234", "192.0.2.2:443")], adapters, 0);
                render.Invoke(view, [filteringSnapshot, false, 0L, 0L, 0d, true]);
                Check(Field<TextBlock>("_connectionCount").Text == "Записей соединений: 1", "filtering view counts observed records");
                // Проверяем реальную страницу обновлений без HTTP, открытия ссылок или установки.
                var about = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content is string title && title == "О программе");
                about.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await view.CheckForUpdatesAsync();
                await SettleLayoutAsync();
                Check(view.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.Text == fixtureRelease.DisplayNotes() && label.IsEffectivelyVisible && label.Bounds.Width > 0),
                    "latest release notes are visible on actual update page");
                Button InstallButton() => view.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Content is string title && title == "Скачать и установить обновление");
                Check(InstallButton().IsEnabled && Field<TextBlock>("_updateStatus").Text?.Contains("0.1.17") == true,
                    "matching release version and action");
                await view.CheckForUpdatesAsync();
                await SettleLayoutAsync();
                Check(!InstallButton().IsEnabled && !view.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.Text == fixtureRelease.DisplayNotes() && label.IsEffectivelyVisible),
                    "failed refresh clears stale release notes and actions");
                Check(updateChecks == 2 && openCalls == 0 && installCalls == 0 &&
                    launchCalls == 0 && saveCalls == 0, "synthetic checks have no network or installation side effects");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                exit = 1;
            }
            finally
            {
                try { await view.DisposeAsync(); }
                catch (Exception ex) { Console.Error.WriteLine(ex); exit = 1; }
                try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
                catch (Exception ex) { Console.Error.WriteLine(ex); exit = 1; }
                desktop.Shutdown(exit);
            }
        };
    }
}

internal static class Program
{
    [STAThread]
    public static int Main() => AppBuilder.Configure<ProfileApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
}
