using NetPulse.Core;
using NetPulse.PulseModule;
using PCPulse.Contracts;

internal static class SettingsLogChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "NetPulse-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "settings.json");
            var store = new TrafficSettingsStore(directory);
            // Формат предыдущих версий: без дополнительных полей.
            await File.WriteAllTextAsync(file, """{"Mode":2,"DownloadBytesPerSecond":4096,"UploadBytesPerSecond":null,"Rules":[{"Path":"C:\\Apps\\Demo.exe","Block":true,"Priority":2}],"Autostart":true,"CheckForUpdates":false}""");
            var old = store.Load();
            check(old.Mode == TrafficMode.Work && old.DownloadBytesPerSecond == 4096 && old.Autostart &&
                !old.CheckForUpdates && old.Rules is [{ Block: true, Priority: TrafficPriority.High }] && old.SelectedAdapterId is null && !old.DiagnosticLogging && !old.DiagnosticDetails,
                "Настройки предыдущих версий сохранены");
            var next = old with { SelectedAdapterId = "{adapter-test}", DiagnosticLogging = true, DiagnosticDetails = true };
            await store.SaveAsync(next);
            var roundtrip = store.Load();
            check(roundtrip.SelectedAdapterId == next.SelectedAdapterId && roundtrip.DiagnosticDetails &&
                roundtrip.Autostart && roundtrip.Rules.SequenceEqual(old.Rules) && roundtrip.DownloadBytesPerSecond == old.DownloadBytesPerSecond,
                "Настройки адаптера, диагностики и прежних ограничений");
            bool rejected = false;
            try { await store.SaveAsync(next with { SelectedAdapterId = "bad\nvalue" }); }
            catch (ArgumentException) { rejected = true; }
            check(rejected && store.Load().SelectedAdapterId == next.SelectedAdapterId,
                "Некорректное значение не перезаписывает настройки");

            string logs = Path.Combine(directory, "Logs");
            var diagnostic = new DiagnosticLog(DiagnosticSource.Standalone, TrafficSettings.Default, logs);
            diagnostic.Write(DiagnosticEvent.Started);
            check(!Directory.Exists(logs), "Журнал по умолчанию выключен");
            Directory.CreateDirectory(logs);
            var expired = Path.Combine(logs, "health-standalone-2000-01-01.log");
            var unrelated = Path.Combine(logs, "updater.log");
            await File.WriteAllTextAsync(expired, "old");
            await File.WriteAllTextAsync(unrelated, "updater");
            diagnostic = new DiagnosticLog(DiagnosticSource.Standalone, TrafficSettings.Default, logs);
            diagnostic.Write(DiagnosticEvent.Started);
            check(File.Exists(expired) && File.Exists(unrelated), "Выключенный журнал не очищает старые файлы");
            diagnostic = new DiagnosticLog(DiagnosticSource.Standalone, next with { DiagnosticDetails = false }, logs);
            check(File.Exists(expired), "Включение журнала не чистит файлы до первой записи");
            diagnostic.Write(DiagnosticEvent.Started);
            diagnostic.Write(DiagnosticEvent.CountersAvailable);
            diagnostic.Write(DiagnosticEvent.ReadFailed);
            string current = Directory.GetFiles(logs, "health-standalone-*.log").Single();
            string content = await File.ReadAllTextAsync(current);
            check(!File.Exists(expired) && File.Exists(unrelated) && content.Contains("INFO Started") &&
                content.Contains("WARN ReadFailed") && !content.Contains("CountersAvailable"), "Уровни журнала и срок хранения");
            diagnostic.Configure(next);
            diagnostic.Write(DiagnosticEvent.CountersAvailable);
            check((await File.ReadAllTextAsync(current)).Contains("DEBUG CountersAvailable"), "Подробный журнал только по флагу");
            await File.WriteAllBytesAsync(current, new byte[256 * 1024]);
            diagnostic.Write(DiagnosticEvent.Started);
            check(new FileInfo(current).Length == 256 * 1024, "Размер диагностического файла ограничен");

            // Несколько экземпляров пишут в одни и те же суточные файлы — предел
            // должен сохраняться и при одновременных записях, без большой нагрузки на диск.
            await File.WriteAllBytesAsync(current, new byte[256 * 1024 - 4096]);
            var otherDiagnostic = new DiagnosticLog(DiagnosticSource.Standalone, next, logs);
            Parallel.For(0, 128, i => (i % 2 == 0 ? diagnostic : otherDiagnostic).Write(DiagnosticEvent.Started));
            long length = new FileInfo(current).Length;
            check(length > 256 * 1024 - 4096 && length <= 256 * 1024,
                "Одновременные записи не превышают предел файла");

            await CheckModuleIsolationAsync(directory, next, check);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task CheckModuleIsolationAsync(string directory, TrafficSettings enabled, Action<bool, string> check)
    {
        // Отдельный временный каталог имитирует чужой профиль. Даже старое
        // имя health-module не должно быть причиной очистки вне данных хоста.
        string foreignLogs = Path.Combine(directory, "foreign-module", "Logs");
        string moduleDirectory = Path.Combine(directory, "module");
        string moduleLogs = Path.Combine(moduleDirectory, "Logs");
        Directory.CreateDirectory(foreignLogs);
        Directory.CreateDirectory(moduleDirectory);
        string sentinel = Path.Combine(foreignLogs, "health-module-2000-01-01.log");
        await File.WriteAllTextAsync(sentinel, "foreign sentinel");

        await using (var disabled = new NetPulseModule())
        {
            await disabled.InitializeAsync(new TestHost(moduleDirectory, TrafficSettings.Default));
        }
        check(!Directory.Exists(moduleLogs), "Выключенный модуль не создаёт каталог диагностики");

        Directory.CreateDirectory(moduleLogs);
        string ownExpired = Path.Combine(moduleLogs, "health-module-2000-01-01.log");
        await File.WriteAllTextAsync(ownExpired, "module sentinel");
        await using (var disabled = new NetPulseModule())
        {
            await disabled.InitializeAsync(new TestHost(moduleDirectory, TrafficSettings.Default));
        }
        check(File.Exists(ownExpired) && File.ReadAllText(ownExpired) == "module sentinel" &&
            Directory.GetFiles(moduleLogs).Length == 1, "Выключенный модуль не изменяет существующий журнал");

        await using (var module = new NetPulseModule())
        {
            await module.InitializeAsync(new TestHost(moduleDirectory, enabled));
        }
        var files = Directory.GetFiles(moduleLogs, "health-module-*.log");
        check(files.Length == 1 && !File.Exists(ownExpired) &&
            (await File.ReadAllTextAsync(files[0])).Contains("INFO ModuleInitialized") &&
            (await File.ReadAllTextAsync(files[0])).Contains("INFO ModuleDisposed"),
            "Модуль пишет и очищает журнал только в своём каталоге данных");
        check(File.Exists(sentinel) && File.ReadAllText(sentinel) == "foreign sentinel",
            "Диагностика модуля не меняет чужой каталог");
    }

    private sealed class TestHost(string directory, TrafficSettings settings) : IPulseHostContext
    {
        public string ModuleId => "netpulse";
        public string ModuleDataDirectory => directory;
        public string ModuleInstallDirectory => directory;
        public Version HostVersion => new(1, 0, 0);
        public string ContractVersion => PulseContractVersion.Current;
        public IPulseSettingsStore Settings { get; } = new TestSettings(settings);
        public IPulseDialogService Dialogs => throw new InvalidOperationException("Диагностика не использует диалоги.");
        public IPulseElevationService Elevation => throw new InvalidOperationException("Диагностика не повышает права.");
        public IPulseLogger Logger => throw new InvalidOperationException("Диагностика не обращается к глобальному журналу хоста.");
        public void RequestSummaryRefresh() { }
    }

    private sealed class TestSettings(TrafficSettings settings) : IPulseSettingsStore
    {
        public Task<T?> LoadAsync<T>(string key, CancellationToken cancellationToken = default) where T : class =>
            Task.FromResult(key == "traffic" ? settings as T : null);
        public Task SaveAsync<T>(string key, T value, CancellationToken cancellationToken = default) where T : class =>
            throw new InvalidOperationException("Инициализация не меняет настройки.");
        public Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Инициализация не удаляет настройки.");
    }
}
