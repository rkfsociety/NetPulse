using System.Diagnostics;
using System.Collections.Specialized;
using System.Reflection;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetPulse.Core;
using NetPulse.PulseModule;
using PCPulse.Contracts;

internal sealed class ProfileApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new Window { Width = 1100, Height = 700, Content = ProfileScenario.Create(), Title = "NetPulse 500 profile" };
            desktop.MainWindow = window;
            ProfileScenario.Completed = _ => window.Close();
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

internal static class Program
{
    [STAThread]
    public static void Main() => AppBuilder.Configure<ProfileApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
}
