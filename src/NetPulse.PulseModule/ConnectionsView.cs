using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Controls.Primitives;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using NetPulse.Core;

namespace NetPulse.PulseModule;

internal sealed class ConnectionsView : UserControl
{
    private static readonly IBrush Muted = Brush.Parse("#B3B8C2");
    private static readonly IBrush Ink = Brush.Parse("#F2F3F5");
    private static readonly IBrush Accent = Brush.Parse("#83B8FF");
    private static readonly IBrush Line = Brush.Parse("#3B3E44");
    private static readonly int[] Widths = [188, 62, 70, 150, 58, 150, 58, 108];
    private static readonly string[] Titles = ["Приложение", "PID", "Протокол", "Локальный адрес", "Порт", "Удалённый адрес", "Порт", "Состояние"];
    private readonly TextBox _search = new() { PlaceholderText = "Поиск по приложению, PID, адресу или порту" };
    private readonly CheckBox _group = new() { Content = "Группировать по приложениям" };
    private readonly CheckBox _hideLocal = new() { Content = "Скрыть локальные соединения" };
    private readonly TextBlock _count = new() { Foreground = Muted };
    private readonly ListBox _list = new() { Padding = new Thickness(0), BorderThickness = new Thickness(0) };
    private readonly TextBlock _empty = new() { Foreground = Muted };
    private readonly Button[] _headers = new Button[Titles.Length];
    private readonly RowCollection _rows = new();
    private ConnectionInfo[] _snapshot = [];
    private int _sort;
    private bool _descending;
    private sealed record Row(ConnectionInfo? Connection, string? Group = null);
    private sealed class RowCollection : ObservableCollection<Row>
    {
        public void ReplaceAll(IReadOnlyList<Row> rows)
        {
            Items.Clear();
            foreach (var row in rows) Items.Add(row);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    public ConnectionsView()
    {
        var header = Columns();
        for (int i = 0; i < Titles.Length; i++)
        {
            int column = i;
            var button = _headers[i] = new Button
            {
                Content = Titles[i], Background = Brushes.Transparent, Foreground = Muted,
                Padding = new Thickness(3, 6), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            button.Click += (_, _) =>
            {
                _descending = _sort == column && !_descending;
                _sort = column;
                Render();
            };
            Add(header, button, i);
        }
        _list.ItemTemplate = new FuncDataTemplate<Row>((row, _) => row is null ? new Border() : BuildRow(row));
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 1)),
                new Setter(TemplatedControl.MinHeightProperty, 28d) }
        });
        _list.ItemsSource = _rows;
        var table = new Grid { MinWidth = Widths.Sum() + 16, RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        table.Children.Add(header);
        var divider = new Border { Height = 1, Background = Line };
        Grid.SetRow(divider, 1);
        table.Children.Add(divider);
        Grid.SetRow(_list, 2);
        table.Children.Add(_list);
        var options = new WrapPanel();
        _group.Margin = new Thickness(0, 0, 16, 0);
        options.Children.Add(_group);
        options.Children.Add(_hideLocal);
        var content = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*"), RowSpacing = 8 };
        void AddRow(Control control, int row) { Grid.SetRow(control, row); content.Children.Add(control); }
        AddRow(new TextBlock { Text = "Сетевые соединения", FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = Ink }, 0);
        AddRow(_search, 1);
        AddRow(options, 2);
        AddRow(_count, 3);
        AddRow(_empty, 4);
        AddRow(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = table }, 5);
        Content = content;
        _search.TextChanged += (_, _) => Render();
        _group.IsCheckedChanged += (_, _) => Render();
        _hideLocal.IsCheckedChanged += (_, _) => Render();
        Render();
    }

    public void Update(ConnectionInfo[] snapshot)
    {
        if (_snapshot.SequenceEqual(snapshot)) return;
        // Windows may return the same sockets in a different order. Avoid
        // allocating sets for the common case of a changed socket in place.
        if (snapshot.Length == _snapshot.Length && snapshot.Length > 0 &&
            snapshot[0] != _snapshot[0] && snapshot[^1] != _snapshot[^1])
        {
            var next = snapshot.ToHashSet();
            if (next.Count == snapshot.Length && next.SetEquals(_snapshot)) return;
        }
        _snapshot = snapshot;
        Render();
    }

    private static Grid Columns() => new() { ColumnDefinitions = new ColumnDefinitions(string.Join(",", Widths.Select(w => w.ToString(System.Globalization.CultureInfo.InvariantCulture)))) };
    private static void Add(Grid grid, Control control, int column)
    {
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }
    private static TextBlock Cell(string value) => new()
    {
        Text = value, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(3, 0)
    };
    private static string ApplicationName(ConnectionInfo c) => c.Application ?? (c.Pid == 0 ? "Система" : $"PID {c.Pid}");
    private static string StateLabel(string state) => state switch
    {
        "Established" => "Установлено", "Listen" => "Слушает", "Bound" => "Привязано",
        "TimeWait" => "Time wait", "CloseWait" => "Close wait", "Closed" => "Закрыто",
        "SynSent" => "Syn sent", "SynReceived" => "Syn received", _ => string.IsNullOrEmpty(state) ? "—" : state
    };

    private static Control BuildRow(Row row)
    {
        if (row.Connection is not { } c)
            return new TextBlock { Text = row.Group, Foreground = Accent, FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 8, 4, 4) };
        var local = ConnectionEndpoint.Parse(c.Local);
        var remote = ConnectionEndpoint.Parse(c.Remote);
        var grid = Columns();
        var app = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var icon = new Image { Width = 16, Height = 16 };
        var fallback = new TextBlock { Text = "▣", Foreground = Muted, Width = 16 };
        var iconSlot = new Grid { Width = 16, Height = 16 };
        iconSlot.Children.Add(fallback);
        iconSlot.Children.Add(icon);
        icon.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty) fallback.IsVisible = icon.Source is null; };
        ApplicationIcons.Attach(icon, c.Path);
        app.Children.Add(iconSlot);
        var name = Cell(ApplicationName(c));
        name.Margin = new Thickness(0);
        app.Children.Add(name);
        ToolTip.SetTip(app, c.Path ?? ApplicationName(c));
        Add(grid, app, 0);
        Add(grid, Cell(c.Pid.ToString()), 1);
        Add(grid, Cell(c.Protocol), 2);
        Add(grid, Cell(local.Address), 3);
        Add(grid, Cell(local.Port == 0 ? "—" : local.Port.ToString()), 4);
        Add(grid, Cell(remote.Port == 0 ? "—" : remote.Address), 5);
        Add(grid, Cell(remote.Port == 0 ? "—" : remote.Port.ToString()), 6);
        var state = Cell(StateLabel(c.State));
        state.Foreground = c.State == "Established" ? Brush.Parse("#2DD4BF") : Muted;
        Add(grid, state, 7);
        return new Border { MinHeight = 30, Child = grid, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    private void Render()
    {
        var local = _hideLocal.IsChecked == true
            ? _snapshot.Select(c => ConnectionEndpoint.Parse(c.Local).Address).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = _snapshot.Where(c => ConnectionDisplay.Matches(c, _search.Text ?? "") &&
            (_hideLocal.IsChecked != true || !ConnectionDisplay.IsLocal(ConnectionEndpoint.Parse(c.Remote), local)));
        IOrderedEnumerable<ConnectionInfo> Order(IEnumerable<ConnectionInfo> source)
        {
            var cmp = StringComparer.OrdinalIgnoreCase;
            return _sort switch
            {
                1 => _descending ? source.OrderByDescending(c => c.Pid) : source.OrderBy(c => c.Pid),
                2 => _descending ? source.OrderByDescending(c => c.Protocol, cmp) : source.OrderBy(c => c.Protocol, cmp),
                3 => _descending ? source.OrderByDescending(c => ConnectionEndpoint.Parse(c.Local).Address, cmp) : source.OrderBy(c => ConnectionEndpoint.Parse(c.Local).Address, cmp),
                4 => _descending ? source.OrderByDescending(c => ConnectionEndpoint.Parse(c.Local).Port) : source.OrderBy(c => ConnectionEndpoint.Parse(c.Local).Port),
                5 => _descending ? source.OrderByDescending(c => ConnectionEndpoint.Parse(c.Remote).Address, cmp) : source.OrderBy(c => ConnectionEndpoint.Parse(c.Remote).Address, cmp),
                6 => _descending ? source.OrderByDescending(c => ConnectionEndpoint.Parse(c.Remote).Port) : source.OrderBy(c => ConnectionEndpoint.Parse(c.Remote).Port),
                7 => _descending ? source.OrderByDescending(c => c.State, cmp) : source.OrderBy(c => c.State, cmp),
                _ => _descending ? source.OrderByDescending(ApplicationName, cmp) : source.OrderBy(ApplicationName, cmp)
            };
        }
        var sorted = Order(rows).ThenBy(c => c.Pid).ThenBy(c => c.Local, StringComparer.Ordinal).ThenBy(c => c.Remote, StringComparer.Ordinal).ToArray();
        var display = new List<Row>();
        if (_group.IsChecked == true)
        {
            foreach (var group in sorted.GroupBy(ApplicationName, StringComparer.OrdinalIgnoreCase))
            {
                display.Add(new(null, $"{group.Key}  ·  {group.Count()}"));
                display.AddRange(group.Select(c => new Row(c)));
            }
        }
        else display.AddRange(sorted.Select(c => new Row(c)));
        // Preserve realized rows and scroll position when the next snapshot changes.
        int differences = Math.Abs(_rows.Count - display.Count);
        for (int i = 0; i < Math.Min(_rows.Count, display.Count) && differences <= 16; i++)
            if (_rows[i] != display[i]) differences++;
        if (differences > 16)
        {
            var offset = _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            var position = offset?.Offset;
            _rows.ReplaceAll(display);
            if (offset is not null && position is { } saved)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => offset.Offset = saved, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else if (_rows.Count == display.Count)
        {
            // Replacing a changed row avoids remove/insert notifications and
            // keeps the other realized containers in place.
            for (int i = 0; i < display.Count; i++)
                if (_rows[i] != display[i]) _rows[i] = display[i];
        }
        else ConnectionDisplay.Reconcile(_rows, display, _rows.Move);
        _list.IsVisible = sorted.Length > 0;
        _empty.IsVisible = sorted.Length == 0;
        _empty.Text = _snapshot.Length == 0 ? "Нет доступных соединений." : "По выбранным условиям ничего не найдено.";
        _count.Text = $"Показано {sorted.Length} из {_snapshot.Length}";
        for (int i = 0; i < Titles.Length; i++)
        {
            _headers[i].Content = Titles[i] + (i == _sort ? (_descending ? " ↓" : " ↑") : "");
            _headers[i].Foreground = i == _sort ? Accent : Muted;
        }
    }
}
