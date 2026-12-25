using Avalonia.Controls;
using PCPulse.Contracts;
using NetPulse.Core;

namespace NetPulse.PulseModule;

public sealed class NetPulseModule : IPulseModule
{
    private IPulseHostContext? _context;
    private NetPulseView? _view;
    private TrafficSettings _settings = TrafficSettings.Default;
    private DiagnosticLog? _log;
    private TrafficSnapshot? _snapshot;
    private string? _rates;

    public PulseModuleDescriptor Descriptor { get; } = new("netpulse", "NetPulse",
        "Мониторинг и управление сетевым трафиком", typeof(NetPulseModule).Assembly.GetName().Version ?? new Version(0, 1, 0), "1.0", PulsePlatform.Windows, true);

    public async Task InitializeAsync(IPulseHostContext context, CancellationToken cancellationToken = default)
    {
        _context = context;
        _settings = await context.Settings.LoadAsync<TrafficSettings>("traffic", cancellationToken) ?? TrafficSettings.Default;
        _settings.Validate();
        _log = new DiagnosticLog(DiagnosticSource.Module, _settings, Path.Combine(context.ModuleDataDirectory, "Logs"));
        _log.Write(DiagnosticEvent.ModuleInitialized);
    }

    public Control CreateView()
    {
        var context = _context ?? throw new InvalidOperationException("Модуль не инициализирован.");
        _view = new NetPulseView(_settings, context.ModuleDataDirectory,
            async name =>
            {
                int code = await context.Elevation.RunElevatedHelperAsync(["--pipe", name]);
                if (code != 0) throw new IOException($"Помощник завершился с кодом {code}.");
            },
            async settings =>
            {
                settings.Validate();
                await context.Settings.SaveAsync("traffic", settings);
                _settings = settings;
            }, diagnosticLog: _log);
        _view.SnapshotReceived += snapshot =>
        {
            if (snapshot.Error is null)
            {
                double seconds = _snapshot is null || _snapshot.Error is not null ? 1 : Math.Max(0.1, (snapshot.Time - _snapshot.Time).TotalSeconds);
                long down, up;
                if (snapshot.Counter is { } counter)
                {
                    var previous = _snapshot?.Counter;
                    down = previous?.Id == counter.Id ? counter.DownloadBytes - previous.DownloadBytes : 0;
                    up = previous?.Id == counter.Id ? counter.UploadBytes - previous.UploadBytes : 0;
                }
                else
                {
                    down = snapshot.Processes.Sum(p => p.DownloadBytes) - (_snapshot?.Processes.Sum(p => p.DownloadBytes) ?? 0);
                    up = snapshot.Processes.Sum(p => p.UploadBytes) - (_snapshot?.Processes.Sum(p => p.UploadBytes) ?? 0);
                }
                _rates = $"↓ {Math.Max(0, down) / seconds / 1024:F1} КиБ/с  ↑ {Math.Max(0, up) / seconds / 1024:F1} КиБ/с";
            }
            _snapshot = snapshot;
            context.RequestSummaryRefresh();
        };
        _view.MonitoringStopped += () => { _snapshot = null; _rates = null; context.RequestSummaryRefresh(); };
        return _view;
    }

    public Task<PulseStatusSummary?> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var s = _snapshot;
        return Task.FromResult<PulseStatusSummary?>(s is null
            ? new("Мониторинг не запущен")
            : new(s.Error is null ? $"Сеть: {_rates ?? "ожидание данных"}" : "Ошибка мониторинга",
                s.Error, s.Error is null ? PulseStatusSeverity.Normal : PulseStatusSeverity.Warning));
    }

    public async ValueTask DisposeAsync()
    {
        if (_view is not null) await _view.DisposeAsync();
        _log?.Write(DiagnosticEvent.ModuleDisposed);
    }
}
