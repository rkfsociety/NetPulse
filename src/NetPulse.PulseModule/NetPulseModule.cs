using Avalonia.Controls;
using PCPulse.Contracts;
using NetPulse.Core;

namespace NetPulse.PulseModule;

public sealed class NetPulseModule : IPulseModule
{
    private IPulseHostContext? _context;
    private NetPulseView? _view;
    private TrafficSettings _settings = TrafficSettings.Default;
    private TrafficSnapshot? _snapshot;

    public PulseModuleDescriptor Descriptor { get; } = new("netpulse", "NetPulse",
        "Мониторинг и управление сетевым трафиком", typeof(NetPulseModule).Assembly.GetName().Version ?? new Version(0, 1, 0), "1.0", PulsePlatform.Windows, true);

    public async Task InitializeAsync(IPulseHostContext context, CancellationToken cancellationToken = default)
    {
        _context = context;
        _settings = await context.Settings.LoadAsync<TrafficSettings>("traffic", cancellationToken) ?? TrafficSettings.Default;
        _settings.Validate();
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
            settings => context.Settings.SaveAsync("traffic", settings));
        _view.SnapshotReceived += snapshot => { _snapshot = snapshot; context.RequestSummaryRefresh(); };
        return _view;
    }

    public Task<PulseStatusSummary?> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var s = _snapshot;
        return Task.FromResult<PulseStatusSummary?>(s is null
            ? new("Мониторинг не запущен")
            : new($"Сеть: ↓ {s.Processes.Sum(p => p.DownloadBytes) / 1024} КиБ  ↑ {s.Processes.Sum(p => p.UploadBytes) / 1024} КиБ",
                s.Error, s.Error is null ? PulseStatusSeverity.Normal : PulseStatusSeverity.Warning));
    }

    public async ValueTask DisposeAsync() { if (_view is not null) await _view.DisposeAsync(); }
}
