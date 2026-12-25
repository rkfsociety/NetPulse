using NetPulse.Core;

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
            diagnostic = new DiagnosticLog(DiagnosticSource.Standalone, next with { DiagnosticDetails = false }, logs);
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
        }
        finally { Directory.Delete(directory, true); }
    }
}
