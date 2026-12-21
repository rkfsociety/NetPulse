using System.Globalization;
using PulseFeedback;
using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetPulse.Core;

namespace NetPulse.PulseModule;

public sealed class NetPulseView : UserControl, IAsyncDisposable
{
    private static readonly IBrush Surface = Brush.Parse("#0B1118");
    private static readonly IBrush Card = Brush.Parse("#151F2C");
    private static readonly IBrush Line = Brush.Parse("#253549");
    private static readonly IBrush Accent = Brush.Parse("#38BDF8");
    private static readonly IBrush Muted = Brush.Parse("#94A3B8");
    private readonly TrafficClient _client = new();
    private readonly PassiveTrafficMonitor _monitor = new();
    private readonly ComboBox _adapterSelection = new();
    private string[] _adapterIds = [];
    private readonly CheckBox _allowFiltering = new() { Content = "Понимаю, что фильтрация может нарушить работу VPN и сети" };
    private readonly TrafficHistory _history;
    private readonly Func<string, Task> _launch;
    private readonly Func<TrafficSettings, Task> _save;
    private readonly Action<bool>? _autostart;
    private readonly TextBlock _status = new() { Text = "Мониторинг остановлен", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap, Foreground = Muted };
    private readonly TextBlock _rates = new() { FontSize = 22 };
    private readonly TextBlock _empty = new() { Text = "Запустите мониторинг, чтобы увидеть скорость выбранного адаптера.", Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TrafficGraph _graph = new() { Height = 140 };
    private readonly ListBox _processes = new() { MaxHeight = 300 };
    private readonly TextBlock _processLabel = Label("Процессы (при фильтрации)");
    private readonly ListBox _connections = new() { MaxHeight = 450 };
    private readonly ListBox _historyList = new() { MaxHeight = 450 };
    private readonly ListBox _rules = new() { MaxHeight = 240 };
    private readonly TextBlock _adapters = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _latency = new() { Text = "Проверка не запущена" };
    private readonly ComboBox _mode = new() { ItemsSource = new[] { "Автоматический", "Игровой", "Рабочий", "Загрузка", "Экономный", "Пользовательский" } };
    private readonly ComboBox _priority = new() { ItemsSource = new[] { "Низкий", "Обычный", "Высокий" }, SelectedIndex = 1 };
    private readonly ComboBox _period = new() { ItemsSource = new[] { "Текущий час (UTC)", "Сутки (UTC)", "Неделя (UTC)", "Месяц (UTC)" }, SelectedIndex = 0 };
    private readonly TextBox _globalDown = new() { PlaceholderText = "Без ограничения" };
    private readonly TextBox _globalUp = new() { PlaceholderText = "Без ограничения" };
    private readonly TextBox _path = new() { PlaceholderText = "Полный путь к .exe" };
    private readonly TextBox _down = new() { PlaceholderText = "Без ограничения" };
    private readonly TextBox _up = new() { PlaceholderText = "Без ограничения" };
    private readonly TextBox _host = new() { PlaceholderText = "IP или имя узла для ICMP" };
    private readonly CheckBox _block = new() { Content = "Блокировать доступ" };
    private readonly CheckBox _auto = new() { Content = "Запускать NetPulse при входе в Windows (сохраните настройки)" };
    private readonly CheckBox _updates = new() { Content = "Автоматически проверять обновления", IsChecked = true };
    private readonly Button _start = new() { Content = "Запустить мониторинг" };
    private TrafficSettings _settings;
    private TrafficSnapshot? _previous;
    private CancellationTokenSource? _probeStop;
    private readonly Button _probeButton;
    private DateTimeOffset _lastSave;
    private DateTimeOffset _lastSummary;
    private TabControl? _tabs;

    public event Action<TrafficSnapshot>? SnapshotReceived;
    public event Action? MonitoringStopped;
    public bool AutomaticUpdatesEnabled => _settings.CheckForUpdates;
    private Func<Task>? _checkUpdates;
    private bool _checkingUpdates;
    public void ReportUpdateProgress(string message) => _feedback.Text = message;
    public async Task CheckForUpdatesAsync()
    {
        if (_checkUpdates is null || _checkingUpdates) return;
        _checkingUpdates = true;
        try { await Guard(_checkUpdates); }
        finally { _checkingUpdates = false; }
    }

    public async Task StartMonitoringAsync()
    {
        if (_client.Running || _monitor.Running) return;
        _monitor.Start();
        _start.Content = "Остановить мониторинг";
        _status.Text = "Читаю счётчики Windows без перехвата пакетов…";
        await Task.CompletedTask;
    }

    private async Task StartFilteringAsync()
    {
        if (_allowFiltering.IsChecked != true || _client.Running) return;
        bool wasMonitoring = _monitor.Running;
        await _monitor.StopAsync();
        _previous = null;
        _history.ResetSession();
        _status.Text = "Ожидание подтверждения UAC для фильтрации…";
        try
        {
            await _client.StartAsync(_settings, _launch);
            _start.Content = "Остановить мониторинг";
            _status.Text = "Фильтрация включена";
        }
        catch
        {
            if (wasMonitoring) await StartMonitoringAsync();
            throw;
        }
        finally { _allowFiltering.IsChecked = false; }
    }

    public NetPulseView(TrafficSettings settings, string dataDirectory, Func<string, Task> launch,
        Func<TrafficSettings, Task> save, Action<bool>? autostart = null, Func<Task<Uri?>>? checkUpdates = null,
        Action<Uri>? openRelease = null, Func<Uri, Task>? installUpdate = null, Action? openLogs = null)
    {
        Background = Surface;
        Foreground = Brush.Parse("#F1F5F9");
        _settings = settings;
        _launch = launch;
        _save = save;
        _autostart = autostart;
        _updates.IsChecked = settings.CheckForUpdates;
        _history = new TrafficHistory(Path.Combine(dataDirectory, "history.json"));
        _client.Snapshot += s => Dispatcher.UIThread.Post(() => Receive(s));
        _monitor.Snapshot += s => Dispatcher.UIThread.Post(() => Receive(s));
        _adapterSelection.SelectionChanged += (_, _) =>
        {
            int index = _adapterSelection.SelectedIndex;
            if (index >= 0 && index < _adapterIds.Length) _monitor.SelectedId = _adapterIds[index];
        };
        _probeButton = new Button { Content = "Начать проверку", HorizontalAlignment = HorizontalAlignment.Left };
        ActionFeedback.ApplyInteraction(_probeButton);
        _probeButton.Click += async (_, _) => await Guard(ProbeAsync);
        _host.Text = NetworkAdapters.FindGateway() ?? "";
        ActionFeedback.ApplyInteraction(_start);
        bool switching = false;
        _start.Click += async (_, _) =>
        {
            if (switching) return;
            switching = true;
            _start.IsEnabled = false;
            _status.Text = _client.Running || _monitor.Running ? "Останавливаю мониторинг…" : "Запускаю мониторинг…";
            try { await Guard(async () =>
        {
            if (_client.Running || _monitor.Running) { await StopAsync(); return; }
            await StartMonitoringAsync();
            }); }
            finally { switching = false; _start.IsEnabled = true; }
        };
        var pages = new List<TabItem>
        {
                Tab("Обзор", Stack(_empty, Label("Сетевой адаптер"), _adapterSelection, _rates, _graph, Label("Последние 60 секунд · синий — входящий, зелёный — исходящий"), _processLabel, _processes, _adapters)),
                Tab("Соединения", _connections),
                Tab("История", Stack(_period, _historyList)),
                Tab("Задержка", Stack(Label("Узел для ICMP"), _host, _probeButton, _latency)),
                Tab("Правила", Stack(Label("Режим"), _mode, Label("Общий предел входящего трафика, КиБ/с"), _globalDown,
                    Label("Общий предел исходящего трафика, КиБ/с"), _globalUp, Label("Приложение"), _path,
                    Label("Входящий предел, КиБ/с"), _down, Label("Исходящий предел, КиБ/с"), _up,
                    _priority, _block, Button("Добавить или заменить правило", AddRuleAsync),
                    _rules, Button("Удалить выбранное правило", RemoveRuleAsync), Button("Сохранить настройки", SaveAsync),
                    Label("Фильтрация использует WinDivert и может влиять на VPN. Обычный мониторинг работает без фильтрации."),
                    _allowFiltering, Button("Включить фильтрацию пакетов", StartFilteringAsync)))
        };
        if (checkUpdates is not null && openRelease is not null)
        {
            Uri? release = null;
            var open = Button("Открыть страницу релиза", () => { if (release is not null) openRelease(release); return Task.CompletedTask; });
            open.IsEnabled = false;
            var install = Button("Скачать и установить обновление", async () =>
            {
                if (release is not null && installUpdate is not null) await installUpdate(release);
            });
            install.IsEnabled = false;
            var version = typeof(NetPulseView).Assembly.GetName().Version;
            _checkUpdates = async () =>
            {
                release = await checkUpdates();
                open.IsEnabled = release is not null;
                install.IsEnabled = release is not null && installUpdate is not null;
                _feedback.Text = (release is null ? "Новая версия не найдена" : "Доступна новая версия") + $" · Проверено {DateTime.Now:dd.MM.yyyy HH:mm:ss}";
            };
            pages.Add(Tab("О программе", Stack(Label($"NetPulse {version?.ToString(3)}"),
                Button("Проверить обновления", CheckForUpdatesAsync), install, open,
                openLogs is null ? Label("") : Button("Открыть журналы", () => { openLogs(); return Task.CompletedTask; }))));
            _updates.Click += async (_, _) => await Guard(SaveAsync);
            pages.Add(Tab("Обновления", Stack(_updates)));
        }
        var tabs = _tabs = new TabControl { ItemsSource = pages };
        tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs) && tabs.SelectedIndex == 2) RenderHistory(); };
        _period.SelectionChanged += (_, _) => RenderHistory();
        _mode.SelectedIndex = (int)settings.Mode;
        _globalDown.Text = FormatRate(settings.DownloadBytesPerSecond);
        _globalUp.Text = FormatRate(settings.UploadBytesPerSecond);
        _auto.IsChecked = settings.Autostart;
        RenderRules();
        if (_tabs?.SelectedIndex == 2) RenderHistory();
        _start.Background = Accent;
        _start.Foreground = Brush.Parse("#08111B");
        _start.Padding = new Thickness(16, 9);
        _start.CornerRadius = new CornerRadius(8);
        _start.HorizontalAlignment = HorizontalAlignment.Left;
        _status.Foreground = Muted;
        _status.TextWrapping = TextWrapping.Wrap;
        var root = Stack(new TextBlock { Text = "NetPulse", FontSize = 24, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "Мониторинг сетевого трафика", Foreground = Muted },
            Panel(Stack(_start, _status)), _feedback, tabs);
        if (autostart is not null) root.Children.Add(_auto);
        Content = new ScrollViewer { Content = new Border { MaxWidth = 1150, Child = root }, Padding = new Thickness(20) };
    }

    private static Border Panel(Control content) => new()
    {
        Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12), Padding = new Thickness(16), Child = content
    };

    private static TextBlock Label(string text) => new() { Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private static StackPanel Stack(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }
    private static TabItem Tab(string title, Control content) => new() { Header = title, Content = Panel(content) };
    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brush.Parse("#1B2736"), Foreground = Brush.Parse("#F1F5F9"),
            BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(14, 8), CornerRadius = new CornerRadius(8) };
        string busy = text switch
        {
            "Проверить обновления" => "Проверяю обновления…",
            "Скачать и установить обновление" => "Скачиваю обновление…",
            "Сохранить настройки" => "Сохраняю настройки…",
            "Включить фильтрацию пакетов" => "Запускаю фильтрацию…",
            _ => "Выполняю…"
        };
        ActionFeedback.Bind(button, busy, action, _feedback);
        return button;
    }
    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { _feedback.Text = Diagnostics.Describe("Действие интерфейса", ex); }
    }
    private static string? FormatRate(long? rate) => rate is null ? "" : (rate.Value / 1024).ToString(CultureInfo.InvariantCulture);
    private static long? ParseRate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value < 1 || value > 976562500)
            throw new ArgumentException("Укажите положительный предел в КиБ/с.");
        return checked(value * 1024);
    }

    private async Task AddRuleAsync()
    {
        var rule = new AppRule(Path.GetFullPath(_path.Text ?? ""), _block.IsChecked == true,
            ParseRate(_down.Text), ParseRate(_up.Text), (TrafficPriority)Math.Max(0, _priority.SelectedIndex));
        var rules = _settings.Rules.Where(r => !string.Equals(r.Path, rule.Path, StringComparison.OrdinalIgnoreCase)).Append(rule).ToArray();
        var next = _settings with { Rules = rules };
        next.Validate();
        _settings = next;
        RenderRules();
        await Task.CompletedTask;
    }
    private Task RemoveRuleAsync()
    {
        int i = _rules.SelectedIndex;
        if (i >= 0 && i < _settings.Rules.Length)
            _settings = _settings with { Rules = _settings.Rules.Where((_, index) => index != i).ToArray() };
        RenderRules();
        return Task.CompletedTask;
    }
    private void RenderRules() => _rules.ItemsSource = _settings.Rules.Select(r =>
        $"{r.Path}  |  {(r.Block ? "Блокировка" : "Разрешено")}  |  ↓ {FormatRate(r.DownloadBytesPerSecond)} ↑ {FormatRate(r.UploadBytesPerSecond)} КиБ/с  |  {r.Priority}").ToArray();

    private async Task SaveAsync()
    {
        var next = _settings with { Mode = (TrafficMode)Math.Max(0, _mode.SelectedIndex),
            DownloadBytesPerSecond = ParseRate(_globalDown.Text), UploadBytesPerSecond = ParseRate(_globalUp.Text),
            Autostart = _auto.IsChecked == true, CheckForUpdates = _updates.IsChecked == true };
        next.Validate();
        if (_client.Running) await _client.UpdateAsync(next);
        await _save(next);
        if (next.Autostart != _settings.Autostart) _autostart?.Invoke(next.Autostart);
        _settings = next;
        _status.Text = "Настройки сохранены";
    }

    private void Receive(TrafficSnapshot s)
    {
        if (!_client.Running && !_monitor.Running) return;
        if (s.Error is not null)
        {
            _ = StopAsync();
            _status.Text = s.Error;
            SnapshotReceived?.Invoke(s);
            return;
        }
        _history.Add(s);
        if (DateTimeOffset.UtcNow - _lastSummary >= TimeSpan.FromSeconds(5))
        {
            SnapshotReceived?.Invoke(s);
            _lastSummary = DateTimeOffset.UtcNow;
        }
        if (DateTimeOffset.UtcNow - _lastSave > TimeSpan.FromSeconds(30))
        {
            try { _history.Save(); _lastSave = DateTimeOffset.UtcNow; }
            catch (IOException ex) { _status.Text = $"Ошибка сохранения истории: {ex.Message}"; }
        }
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null) { _previous = s; return; }
        double seconds = _previous is null ? 1 : Math.Max(0.1, (s.Time - _previous.Time).TotalSeconds);
        _empty.IsVisible = false;
        long down = 0, up = 0;
        if (s.Counter is { } counter)
        {
            var previous = _previous?.Counter;
            if (previous?.Id == counter.Id)
            {
                down = Math.Max(0, counter.DownloadBytes - previous.DownloadBytes);
                up = Math.Max(0, counter.UploadBytes - previous.UploadBytes);
            }
            var ids = s.Adapters.Select(a => a.Description).ToArray();
            if (!_adapterIds.SequenceEqual(ids))
            {
                _adapterIds = ids;
                _adapterSelection.ItemsSource = s.Adapters.Select(a => a.Name).ToArray();
            }
            _adapterSelection.SelectedIndex = Array.IndexOf(_adapterIds, counter.Id);
        }
        var old = _previous?.Processes.ToDictionary(p => p.Pid) ?? [];
        var lines = new List<string>();
        foreach (var p in s.Processes.OrderByDescending(p => p.DownloadBytes + p.UploadBytes))
        {
            old.TryGetValue(p.Pid, out var previous);
            long d = Math.Max(0, p.DownloadBytes - (previous?.DownloadBytes ?? 0));
            long u = Math.Max(0, p.UploadBytes - (previous?.UploadBytes ?? 0));
            down += d; up += u;
            lines.Add($"{Path.GetFileName(p.Path)}  [{p.Pid}]  ↓ {d / seconds / 1024:F1}  ↑ {u / seconds / 1024:F1} КиБ/с  |  {(p.DownloadBytes + p.UploadBytes) / 1024:N0} КиБ");
        }
        _rates.Text = $"↓ {down / seconds / 1024:F1}  ↑ {up / seconds / 1024:F1} КиБ/с";
        _graph.Add(down / seconds, up / seconds);
        _processes.ItemsSource = lines;
        _connections.ItemsSource = s.Connections.Select(c => $"{c.Protocol}  {(c.Pid == 0 ? "" : $"[{c.Pid}] ")} {c.Local} → {c.Remote}").ToArray();
        _processLabel.IsVisible = s.Counter is null;
        _processes.IsVisible = s.Counter is null;
        _adapters.Text = s.Counter is null ? string.Join(Environment.NewLine, s.Adapters.Select(a => $"{a.Name} {(a.Up ? "Подключён" : "Отключён")}")) : "";
        _status.Text = s.Counter is not null ? "Пассивный мониторинг активен. Счётчики выбранного адаптера." :
            _monitor.Running ? "Нет доступных счётчиков сетевых адаптеров." :
            $"Фильтрация активна. Не сопоставлено с процессом: {s.UnattributedBytes / 1024:N0} КиБ";
        _previous = s;
        if (_tabs?.SelectedIndex == 2) RenderHistory();
    }

    private void RenderHistory()
    {
        var now = DateTimeOffset.UtcNow;
        var day = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        var start = _period.SelectedIndex switch
        {
            1 => day,
            2 => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
            3 => new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero),
            _ => day.AddHours(now.Hour)
        };
        _historyList.ItemsSource = _history.Since(start).GroupBy(e => e.Path)
            .Select(g => $"{g.Key}  ↓ {g.Sum(e => e.DownloadBytes) / 1048576.0:F2}  ↑ {g.Sum(e => e.UploadBytes) / 1048576.0:F2} МиБ").ToArray();
    }

    private async Task ProbeAsync()
    {
        if (_probeStop is not null) { _probeStop.Cancel(); return; }
        string host = _host.Text?.Trim() ?? "";
        if (host.Length == 0) throw new ArgumentException("Укажите узел для ICMP.");
        var stop = _probeStop = new();
        _probeButton.Content = "Остановить проверку";
        try
        {
            _latency.Text = "Измерение…";
            while (true)
            {
                var result = await LatencyProbe.MeasureAsync(host, stop.Token);
                _latency.Text = $"Средняя задержка: {result.AverageMs?.ToString("F1") ?? "—"} мс, джиттер: {result.JitterMs?.ToString("F1") ?? "—"} мс, потери: {result.LossPercent:F0} %";
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { _probeStop = null; stop.Dispose(); _probeButton.Content = "Начать проверку"; }
    }
    private async Task StopAsync()
    {
        await _client.DisposeAsync();
        await _monitor.StopAsync();
        _probeStop?.Cancel();
        _previous = null;
        _history.ResetSession();
        _start.Content = "Запустить мониторинг";
        _status.Text = "Мониторинг остановлен";
        _empty.IsVisible = true;
        MonitoringStopped?.Invoke();
    }
    public async ValueTask DisposeAsync()
    {
        _probeStop?.Cancel();
        await _client.DisposeAsync();
        await _monitor.StopAsync();
        _history.Save();
    }
}
