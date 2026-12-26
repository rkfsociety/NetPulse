using System.Globalization;
using PulseFeedback;
using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetPulse.Core;

namespace NetPulse.PulseModule;

public sealed class NetPulseView : UserControl, IAsyncDisposable
{
    private static readonly IBrush Surface = Brush.Parse("#0D131D");
    private static readonly IBrush Card = Brush.Parse("#182231");
    private static readonly IBrush Line = Brush.Parse("#28384A");
    private static readonly IBrush Accent = Brush.Parse("#35B8EA");
    private static readonly IBrush Muted = Brush.Parse("#9BAABD");
    private static readonly IBrush DownloadColor = Brush.Parse("#35B8EA");
    private static readonly IBrush UploadColor = Brush.Parse("#39D4B3");
    private static readonly IBrush Ink = Brush.Parse("#F1F5F9");
    private readonly TrafficClient _client = new();
    private readonly PassiveTrafficMonitor _monitor;
    private readonly DiagnosticLog _log;
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private bool _renderingAdapters;
    private TrafficSettings _persistedSettings;
    private readonly ComboBox _adapterSelection = new() { PlaceholderText = "Адаптер появится после запуска" };
    private string[] _adapterIds = [];
    private readonly CheckBox _allowFiltering = new() { Content = "Понимаю, что фильтрация может нарушить работу VPN и сети" };
    private readonly TrafficHistory _history;
    private readonly Func<string, Task> _launch;
    private readonly Func<TrafficSettings, Task> _save;
    private readonly Action<bool>? _autostart;
    private readonly TextBlock _status = new() { Text = "Мониторинг остановлен", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap, Foreground = Muted };
    private readonly TextBlock _updateStatus = Label("Проверка обновлений ещё не выполнялась.");
    private readonly TextBlock _noHistory = Label("За выбранный период данных нет.");
    private readonly TextBlock _noRules = Label("Правила приложений ещё не добавлены.");
    private readonly TextBlock _downloadRate = new() { Text = "—", FontSize = 28, TextWrapping = TextWrapping.Wrap, Foreground = DownloadColor, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _uploadRate = new() { Text = "—", FontSize = 28, TextWrapping = TextWrapping.Wrap, Foreground = UploadColor, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _empty = new() { Text = "Запустите мониторинг, чтобы увидеть скорость выбранного адаптера.", Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TrafficGraph _graph = new() { Height = 250 };
    private readonly ListBox _processes = new() { MaxHeight = 300 };
    private readonly TextBlock _processLabel = Label("Процессы (при фильтрации)");
    private readonly ConnectionsView _connections = new();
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
    private readonly CheckBox _diagnosticLogging = new() { Content = "Записывать диагностические события" };
    private readonly CheckBox _diagnosticDetails = new() { Content = "Подробные технические события" };
    private readonly Button _start = new() { Content = "Запустить мониторинг" };
    private TrafficSettings _settings;
    private TrafficSnapshot? _previous;
    private bool _graphInterrupted;
    private CancellationTokenSource? _probeStop;
    private readonly Button _probeButton;
    private DateTimeOffset _lastSave;
    private DateTimeOffset _lastSummary;
    private int _pageIndex;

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
        Action<Uri>? openRelease = null, Func<Uri, Task>? installUpdate = null, Action? openLogs = null, DiagnosticLog? diagnosticLog = null)
    {
        Background = Surface;
        Foreground = Brush.Parse("#F1F5F9");
        settings.Validate();
        _settings = _persistedSettings = settings;
        _log = diagnosticLog ?? new DiagnosticLog(DiagnosticSource.Standalone, settings, Path.Combine(dataDirectory, "Logs"));
        _monitor = new PassiveTrafficMonitor(_log) { SelectedId = settings.SelectedAdapterId };
        _diagnosticLogging.IsChecked = settings.DiagnosticLogging;
        _diagnosticDetails.IsChecked = settings.DiagnosticDetails;
        _diagnosticDetails.IsEnabled = settings.DiagnosticLogging;
        _diagnosticLogging.Click += (_, _) =>
        {
            _diagnosticDetails.IsEnabled = _diagnosticLogging.IsChecked == true;
            if (!_diagnosticDetails.IsEnabled) _diagnosticDetails.IsChecked = false;
        };
        _launch = launch;
        _save = save;
        _autostart = autostart;
        _updates.IsChecked = settings.CheckForUpdates;
        _history = new TrafficHistory(Path.Combine(dataDirectory, "history.json"));
        _client.Snapshot += s => Dispatcher.UIThread.Post(() => Receive(s));
        _monitor.Snapshot += s => Dispatcher.UIThread.Post(() => Receive(s));
        _adapterSelection.SelectionChanged += async (_, _) =>
        {
            if (_renderingAdapters) return;
            int index = _adapterSelection.SelectedIndex;
            if (index >= 0 && index < _adapterIds.Length && _monitor.SelectedId != _adapterIds[index])
            {
                string selected = _adapterIds[index];
                _monitor.SelectedId = selected;
                _graph.Clear();
                _graphInterrupted = true;
                await Guard(async () =>
                {
                    await _settingsGate.WaitAsync();
                    try
                    {
                        // Выбор интерфейса не сохраняет незавершённые правки правил или автозапуска.
                        var next = _persistedSettings with { SelectedAdapterId = selected };
                        next.Validate();
                        await _save(next);
                        _persistedSettings = next;
                        _settings = _settings with { SelectedAdapterId = selected };
                    }
                    finally { _settingsGate.Release(); }
                });
            }
        };
        _probeButton = new Button { Content = "Начать проверку", HorizontalAlignment = HorizontalAlignment.Left };
        ActionFeedback.ApplyInteraction(_probeButton);
        _probeButton.Click += async (_, _) => await Guard(ProbeAsync);
        _host.Text = NetworkAdapters.FindGateway() ?? "";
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
        var pages = new List<(string Title, Control Content)>
        {
                ("Обзор", Overview()),
                Tab("Соединения", _connections),
                Tab("История", Stack(Heading("История трафика"), Field("Период", _period), _noHistory, _historyList)),
                Tab("Задержка", Stack(Heading("Проверка задержки"), Field("Узел для ICMP", _host),
                    _probeButton, Panel(_latency))),
                Tab("Правила", Stack(Heading("Общие ограничения"), Field("Режим", _mode),
                    Columns(Field("Входящий предел, КиБ/с", _globalDown), Field("Исходящий предел, КиБ/с", _globalUp)),
                    Heading("Правило приложения"), Field("Исполняемый файл", _path),
                    Columns(Field("Входящий предел, КиБ/с", _down), Field("Исходящий предел, КиБ/с", _up)),
                    Columns(Field("Приоритет", _priority), Stack(_block)), Button("Добавить или заменить правило", AddRuleAsync),
                    _noRules, _rules, Buttons(Button("Удалить выбранное правило", RemoveRuleAsync), Button("Сохранить настройки", SaveAsync, primary: true)),
                    Panel(Stack(Heading("Фильтрация пакетов"),
                        Label("WinDivert может влиять на VPN. Обычный мониторинг работает без фильтрации."),
                        _allowFiltering, Button("Включить фильтрацию пакетов", StartFilteringAsync)))))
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
                _updateStatus.Text = (release is null ? "Новая версия не найдена" : "Доступна новая версия") + $" · Проверено {DateTime.Now:dd.MM.yyyy HH:mm:ss}";
            };
            pages.Add(Tab("О программе", Stack(Heading($"NetPulse {version?.ToString(3)}"), _updateStatus,
                Buttons(Button("Проверить обновления", CheckForUpdatesAsync), install, open),
                openLogs is null ? Label("") : Button("Открыть журналы", () => { openLogs(); return Task.CompletedTask; }))));

        }
        pages.Add(Tab("Настройки", Stack(Heading("Параметры приложения"),
            checkUpdates is null ? Label("") : _updates,
            autostart is null ? Label("") : _auto,
            Heading("Диагностика"), _diagnosticLogging, _diagnosticDetails,
            Label("Журнал хранится 7 дней в подпапке Logs каталога данных приложения или модуля, без содержимого пакетов, адресов, процессов и объёмов трафика."),
            Button("Сохранить настройки", SaveAsync, primary: true))));
        var navigation = new WrapPanel { Orientation = Orientation.Horizontal };
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top };
        var pageScroll = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var viewport = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        var links = new List<Button>();
        var indicators = new List<Border>();
        void SelectPage(int index)
        {
            _pageIndex = index;
            for (int i = 0; i < links.Count; i++)
            {
                links[i].Background = i == index ? Brush.Parse("#182D3C") : Brushes.Transparent;
                links[i].Foreground = i == index ? Accent : Muted;
                indicators[i].Background = i == index ? Accent : Brushes.Transparent;
            }
            viewport.Content = null;
            content.Content = null;
            if (index == 1) viewport.Content = pages[index].Content;
            else
            {
                content.Content = pages[index].Content;
                viewport.Content = pageScroll;
            }
            pageScroll.Offset = default;
            if (index == 2) RenderHistory();
        }
        for (int i = 0; i < pages.Count; i++)
        {
            int index = i;
            var link = new Button { Content = pages[i].Title, Padding = new Thickness(14, 9),
                MinHeight = 38, FontWeight = FontWeight.Medium, CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1), BorderBrush = Line };
            AutomationProperties.SetName(link, pages[i].Title);
            link.Click += (_, _) => SelectPage(index);
            links.Add(link);
            var indicator = new Border { Height = 2, CornerRadius = new CornerRadius(1) };
            indicators.Add(indicator);
            var item = Stack(link, indicator);
            item.Spacing = 0;
            item.Margin = new Thickness(0, 0, 6, 5);
            navigation.Children.Add(item);
        }
        SelectPage(0);
        _period.SelectionChanged += (_, _) => RenderHistory();
        _mode.SelectedIndex = (int)settings.Mode;
        _globalDown.Text = FormatRate(settings.DownloadBytesPerSecond);
        _globalUp.Text = FormatRate(settings.UploadBytesPerSecond);
        _auto.IsChecked = settings.Autostart;
        _adapterSelection.HorizontalAlignment = HorizontalAlignment.Stretch;
        _mode.HorizontalAlignment = HorizontalAlignment.Stretch;
        _priority.HorizontalAlignment = HorizontalAlignment.Stretch;
        _period.HorizontalAlignment = HorizontalAlignment.Stretch;
        _processLabel.IsVisible = false;
        _processes.IsVisible = false;
        _feedback.IsVisible = false;
        _feedback.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) _feedback.IsVisible = !string.IsNullOrWhiteSpace(_feedback.Text);
        };
        RenderRules();
        RenderHistory();
        _start.Background = Accent;
        _start.Foreground = Brush.Parse("#08111B");
        _start.Padding = new Thickness(16, 9);
        _start.CornerRadius = new CornerRadius(8);
        _start.HorizontalAlignment = HorizontalAlignment.Left;
        ActionFeedback.ApplyInteraction(_start);
        _status.Foreground = Muted;
        _status.TextWrapping = TextWrapping.Wrap;
        var heading = Stack(
            new TextBlock { Text = "СЕТЬ", Foreground = Accent, FontSize = 11, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "NetPulse", FontSize = 27, FontWeight = FontWeight.SemiBold, Foreground = Ink },
            Label("Мониторинг сетевого трафика"));
        heading.Spacing = 3;
        var startArea = Stack(_start, _status);
        startArea.Spacing = 6;
        var header = Columns(heading, Panel(startArea));
        var top = Stack(header, navigation, _feedback);
        top.Spacing = 12;
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 12 };
        root.Children.Add(top);
        Grid.SetRow(viewport, 1);
        root.Children.Add(viewport);
        Content = new Border { MaxWidth = 1400, Padding = new Thickness(18), Child = root };
    }

    private Control Overview()
    {
        _adapterSelection.HorizontalAlignment = HorizontalAlignment.Stretch;
        var adapter = Panel(Field("Сетевой адаптер", _adapterSelection));
        var legend = new WrapPanel();
        legend.Children.Add(new TextBlock { Text = "●  Входящий", Foreground = DownloadColor, Margin = new Thickness(0, 0, 18, 0), FontSize = 12 });
        legend.Children.Add(new TextBlock { Text = "●  Исходящий", Foreground = UploadColor, FontSize = 12 });
        var title = Stack(Heading("Скорость сейчас"), Columns(
            RateCard("↓  Приём", _downloadRate, DownloadColor),
            RateCard("↑  Передача", _uploadRate, UploadColor)));
        var chart = Panel(Stack(Heading("Последние 60 измеренных интервалов"), legend, _graph));
        var overview = Stack(adapter, _empty, title, chart, _processLabel, _processes, _adapters);
        overview.Spacing = 12;
        return overview;
    }

    private static Border Panel(Control content) => new()
    {
        Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Child = content
    };

    private static Border RateCard(string label, TextBlock value, IBrush color)
    {
        var caption = Label(label);
        caption.Foreground = color;
        var accent = new Border { Width = 24, Height = 3, Background = color,
            CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        var stack = Stack(accent, caption, value);
        stack.Spacing = 5;
        return Panel(stack);
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 13, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private static StackPanel Stack(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }
    private static (string, Control) Tab(string title, Control content) => (title, Panel(content));
    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = Ink };
    private static StackPanel Field(string label, Control control)
    {
        AutomationProperties.SetName(control, label);
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (control is TextBox or ComboBox) control.MinHeight = 36;
        return Stack(Label(label), control);
    }

    internal static bool UseCompactColumns(double width) => width > 0 && width < 560;

    private static Grid Columns(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"),
            RowDefinitions = new RowDefinitions("Auto") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        bool compact = false;
        grid.SizeChanged += (_, e) =>
        {
            bool next = UseCompactColumns(e.NewSize.Width);
            if (next == compact) return;
            compact = next;
            // Keep the same controls/focus and handlers; only move the right
            // cell below the left when the embedded host is narrow.
            grid.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,12,*");
            grid.RowDefinitions = new RowDefinitions(compact ? "Auto,10,Auto" : "Auto");
            Grid.SetColumn(right, compact ? 0 : 2);
            Grid.SetRow(right, compact ? 2 : 0);
        };
        return grid;
    }
    private static WrapPanel Buttons(params Button[] buttons)
    {
        var panel = new WrapPanel();
        foreach (var button in buttons) { button.Margin = new Thickness(0, 0, 6, 4); panel.Children.Add(button); }
        return panel;
    }
    private Button Button(string text, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left,
            Background = primary ? Accent : Brush.Parse("#121B27"), Foreground = primary ? Surface : Ink,
            BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(14, 8),
            MinHeight = 36, CornerRadius = new CornerRadius(8) };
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
    private void RenderRules()
    {
        _noRules.IsVisible = _settings.Rules.Length == 0;
        _rules.IsVisible = !_noRules.IsVisible;
        _rules.ItemsSource = _settings.Rules.Select(r =>
            $"{r.Path}  |  {(r.Block ? "Блокировка" : "Разрешено")}  |  ↓ {FormatRate(r.DownloadBytesPerSecond)} ↑ {FormatRate(r.UploadBytesPerSecond)} КиБ/с  |  {r.Priority}").ToArray();
    }

    private async Task SaveAsync()
    {
        await _settingsGate.WaitAsync();
        try
        {
            var next = _settings with { Mode = (TrafficMode)Math.Max(0, _mode.SelectedIndex),
                DownloadBytesPerSecond = ParseRate(_globalDown.Text), UploadBytesPerSecond = ParseRate(_globalUp.Text),
                Autostart = _autostart is null ? _persistedSettings.Autostart : _auto.IsChecked == true,
                CheckForUpdates = _updates.IsChecked == true,
                DiagnosticLogging = _diagnosticLogging.IsChecked == true,
                DiagnosticDetails = _diagnosticLogging.IsChecked == true && _diagnosticDetails.IsChecked == true };
            next.Validate();
            if (_client.Running) await _client.UpdateAsync(next);
            await _save(next);
            if (next.Autostart != _persistedSettings.Autostart) _autostart?.Invoke(next.Autostart);
            _settings = _persistedSettings = next;
            _log.Configure(next);
            _log.Write(DiagnosticEvent.SettingsSaved);
            _status.Text = "Настройки сохранены";
        }
        finally { _settingsGate.Release(); }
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
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
        {
            _previous = s;
            _graphInterrupted = true;
            return;
        }
        double elapsed = _previous is null ? 0 : (s.Time - _previous.Time).TotalSeconds;
        bool sameSource = false, monotonic = true;
        _empty.IsVisible = false;
        long down = 0, up = 0;
        if (s.Counter is { } counter)
        {
            var previous = _previous?.Counter;
            if (previous is not null && previous.Id == counter.Id)
            {
                sameSource = true;
                monotonic = TrafficGraph.CounterContinues(previous.DownloadBytes, previous.UploadBytes,
                    counter.DownloadBytes, counter.UploadBytes);
                if (monotonic)
                {
                    down = counter.DownloadBytes - previous.DownloadBytes;
                    up = counter.UploadBytes - previous.UploadBytes;
                }
            }
            var ids = s.Adapters.Select(a => a.Description).ToArray();
            _renderingAdapters = true;
            try
            {
                if (!_adapterIds.SequenceEqual(ids))
                {
                    _adapterIds = ids;
                    _adapterSelection.ItemsSource = s.Adapters.Select(a => a.Name).ToArray();
                }
                // Временный fallback не переписывает сохранённый предпочтительный адаптер.
                int preferredIndex = Array.IndexOf(_adapterIds, _monitor.SelectedId ?? counter.Id);
                _adapterSelection.SelectedIndex = preferredIndex;
                _adapterSelection.PlaceholderText = preferredIndex < 0 ? $"Предпочтительный недоступен · {counter.Name}" : "Выберите адаптер";
            }
            finally { _renderingAdapters = false; }
        }
        if (s.Counter is null)
            sameSource = _client.Running && _previous is not null && _previous.Counter is null;
        var old = _previous?.Processes.ToDictionary(p => p.Pid) ?? [];
        // A reused PID or a decreasing cumulative counter invalidates this
        // interval; do not turn the reset into a zero data point.
        if (s.Counter is null)
            monotonic = s.Processes.All(p => !old.TryGetValue(p.Pid, out var previous) ||
                (string.Equals(p.Path, previous.Path, StringComparison.OrdinalIgnoreCase) &&
                 TrafficGraph.CounterContinues(previous.DownloadBytes, previous.UploadBytes,
                     p.DownloadBytes, p.UploadBytes)));
        bool measured = TrafficGraph.IsMeasuredInterval(elapsed, _graphInterrupted, sameSource, monotonic);
        var lines = new List<string>();
        foreach (var p in s.Processes.OrderByDescending(p => p.DownloadBytes + p.UploadBytes))
        {
            old.TryGetValue(p.Pid, out var previous);
            long d = Math.Max(0, p.DownloadBytes - (previous?.DownloadBytes ?? 0));
            long u = Math.Max(0, p.UploadBytes - (previous?.UploadBytes ?? 0));
            down += d; up += u;
            string rates = measured ? $"↓ {d / elapsed / 1024:F1}  ↑ {u / elapsed / 1024:F1} КиБ/с" : "↓ —  ↑ — КиБ/с";
            lines.Add($"{Path.GetFileName(p.Path)}  [{p.Pid}]  {rates}  |  {(p.DownloadBytes + p.UploadBytes) / 1024:N0} КиБ");
        }
        _downloadRate.Text = measured ? $"{down / elapsed / 1024:F1} КиБ/с" : "—";
        _uploadRate.Text = measured ? $"{up / elapsed / 1024:F1} КиБ/с" : "—";
        if (measured) _graph.Add(down / elapsed, up / elapsed);
        else _graph.Clear();
        _graphInterrupted = false;
        _processes.ItemsSource = lines;
        if (_pageIndex == 1) _connections.Update(s.Connections);
        _processLabel.IsVisible = s.Counter is null;
        _processes.IsVisible = s.Counter is null;
        _adapters.Text = s.Counter is null ? string.Join(Environment.NewLine, s.Adapters.Select(a => $"{a.Name} {(a.Up ? "Подключён" : "Отключён")}")) : "";
        _status.Text = s.Counter is not null ? "Пассивный мониторинг активен. Счётчики выбранного адаптера." :
            _monitor.Running ? "Нет доступных счётчиков сетевых адаптеров." :
            $"Фильтрация активна. Не сопоставлено с процессом: {s.UnattributedBytes / 1024:N0} КиБ";
        _previous = s;
        if (_pageIndex == 2) RenderHistory();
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
        _noHistory.IsVisible = _historyList.ItemCount == 0;
        _historyList.IsVisible = !_noHistory.IsVisible;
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
        _connections.Update([]);
        _start.Content = "Запустить мониторинг";
        _status.Text = "Мониторинг остановлен";
        _empty.IsVisible = true;
        _graph.Clear();
        _downloadRate.Text = _uploadRate.Text = "—";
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
