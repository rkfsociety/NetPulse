using System.Runtime.InteropServices;
using NetPulse.Core;
using NetPulse.Helper;
using NetPulse.PulseModule;
using PCPulse.Contracts;
using System.Text.Json;
using System.Runtime.Loader;
using System.Reflection;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("Проверка не пройдена: " + name);
    Console.WriteLine("OK " + name);
}

if (args is ["--instance-probe", var probeKey, var hold])
{
    // Только тестовый процесс: уникальные имена, никакого окна и перехвата трафика.
    if (!probeKey.StartsWith("RKFSociety.NetPulse.Test.", StringComparison.Ordinal))
        throw new ArgumentException("Недопустимый ключ тестовой аренды.");
    using var probe = SingleInstanceLease.TryAcquire(probeKey);
    Console.WriteLine(probe is not null ? "primary" : "duplicate");
    if (probe is not null && hold == "hold")
        await Console.In.ReadLineAsync();
    return;
}

if (args is ["--owned-filter-probe", var filterProbe])
{
    // Test-only process: no network, UAC, driver or real filter lease.
    if (filterProbe == "nonzero") { Environment.ExitCode = 7; return; }
    if (filterProbe != "hold") throw new ArgumentException("Некорректный тестовый режим.");
    Console.WriteLine("ready");
    await Console.In.ReadLineAsync();
    return;
}

await SingleInstanceChecks.RunAsync(Check);
await OwnedFilterChecks.RunAsync(Check);
await InstalledUpdateChecks.RunAsync(Check);
await SettingsLogChecks.RunAsync(Check);
TransportChecks.Run(Check);
Check(NetPulseView.UseCompactColumns(420) && !NetPulseView.UseCompactColumns(560) &&
      !NetPulseView.UseCompactColumns(1000) && !NetPulseView.UseCompactColumns(0),
    "Адаптивная раскладка NetPulse для узкого и широкого окна");
Check(TrafficGraph.CounterContinues(10, 20, 10, 20) &&
      TrafficGraph.CounterContinues(10, 20, 11, 21) &&
      !TrafficGraph.CounterContinues(10, 20, 9, 21) &&
      !TrafficGraph.CounterContinues(10, 20, 11, 19) &&
      !TrafficGraph.CounterContinues(-1, 20, 11, 21),
    "Сброс счётчика NetPulse не превращается в нулевой интервал");
Check(TrafficGraph.IsMeasuredInterval(1, false, true, true) &&
      !TrafficGraph.IsMeasuredInterval(0, false, true, true) &&
      !TrafficGraph.IsMeasuredInterval(-1, false, true, true) &&
      !TrafficGraph.IsMeasuredInterval(6, false, true, true) &&
      !TrafficGraph.IsMeasuredInterval(double.NaN, false, true, true) &&
      !TrafficGraph.IsMeasuredInterval(1, true, true, true) &&
      !TrafficGraph.IsMeasuredInterval(1, false, false, true) &&
      !TrafficGraph.IsMeasuredInterval(1, false, true, false),
    "График NetPulse не объединяет скрытые, длительные, сменившие источник или сброшенные интервалы");

Check(TrafficDisplay.Rate(null) == "—" && TrafficDisplay.Rate(double.NaN) == "—" &&
      TrafficDisplay.Rate(-1) == "—" && TrafficDisplay.Rate(0).StartsWith("0 ", StringComparison.Ordinal) &&
      TrafficDisplay.RateScale(1024).Unit == "КиБ/с" &&
      TrafficDisplay.RateScale(1048576).Unit == "МиБ/с" &&
      TrafficDisplay.RateScale(1073741824).Unit == "ГиБ/с",
    "Скорость показывает реальные единицы, неизвестное значение не становится нулём");
Check(TrafficDisplay.MetricColumns(439) == 1 && TrafficDisplay.MetricColumns(440) == 2 &&
      TrafficDisplay.MetricColumns(919) == 2 && TrafficDisplay.MetricColumns(920) == 4,
    "Четыре карточки NetPulse адаптируются по измеренной ширине");
var displayWindow = new TrafficWindow();
var displayTime = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
Check(displayWindow.Downloaded is null && displayWindow.PeakDownload is null,
    "Пустое окно не выдаёт нулевой измеренный трафик");
for (int i = 0; i < 61; i++)
    displayWindow.Add(new TrafficPoint(displayTime.AddSeconds(i), i, i * 2, i, i * 2));
Check(displayWindow.Count == 60 && displayWindow.Downloaded == 1830 && displayWindow.Uploaded == 3660 &&
      displayWindow.PeakDownload == 60 && displayWindow.PeakUpload == 120,
    "Объём и пик относятся только к 60 сохранённым интервалам");
Check(TrafficWindow.Position(displayTime, displayTime.AddSeconds(4), displayTime.AddSeconds(1)) == .25 &&
      TrafficWindow.Position(displayTime, displayTime, displayTime) == 1,
    "Координата графика учитывает реальное время, а не порядковый номер");
Check(!displayWindow.Add(new TrafficPoint(displayTime.AddSeconds(67), 0, 0, 0, 0)) &&
      displayWindow.Count == 0 && displayWindow.Downloaded is null,
    "Разрыв по времени очищает серию и отвергает неподтверждённую точку");
Check(displayWindow.Add(new TrafficPoint(displayTime.AddSeconds(68), 0, 0, 0, 0)) &&
      displayWindow.Count == 1 && displayWindow.Downloaded == 0,
    "Новый фактический нулевой замер принимается после разрыва");
displayWindow.Add(new TrafficPoint(displayTime.AddSeconds(69), double.NaN, 0, 0, 0));
Check(displayWindow.Count == 0 && displayWindow.Downloaded is null,
    "Некорректный замер сбрасывает окно без выдуманного нуля");
var displayRows = TrafficDisplay.HistoryRows([
    new UsageEntry(displayTime, "Адаптер: Ethernet", 10, 20),
    new UsageEntry(displayTime.AddHours(1), "Адаптер: Ethernet", 30, 40),
    new UsageEntry(displayTime, "C:\\Apps\\example.exe", 100, 200)]);
Check(displayRows.Length == 2 && displayRows[0].IsAdapter && displayRows[0].Down == 40 &&
      displayRows[0].Up == 60 && !displayRows[1].IsAdapter && displayRows[1].Down == 100,
    "История раздельно группирует фактические записи адаптера и приложения без смешивания");

if (OperatingSystem.IsWindows())
{
    using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var connections = WindowsConnectionTable.Read();
    timer.Stop();
    Check(connections.Any(c => c.Pid == Environment.ProcessId && c.State == "Listen" &&
        ConnectionEndpoint.Parse(c.Local).Port == port), "TCP listener и PID из таблицы Windows");
    Console.WriteLine($"Таблица Windows: {connections.Length} строк, {timer.Elapsed.TotalMilliseconds:F1} мс");
    Check(NetworkAdapters.Read() is not null, "Чтение физических и виртуальных адаптеров Windows");
    _ = NetworkAdapters.FindGateway();
    var passive = PassiveTrafficMonitor.Read(null);
    Check(passive.Error is null && passive.Processes.Length == 0,
        "Пассивные счётчики Windows без перехвата");
    if (passive.Counter is { } counter)
        Check(PassiveTrafficMonitor.Read(counter.Id).Counter?.Id == counter.Id, "Выбор сетевого адаптера");
}
Check(ConnectionEndpoint.Parse("[::1]:443") == new ConnectionEndpoint("::1", 443), "IPv6 endpoint");
Check(ConnectionEndpoint.Parse("127.0.0.1:80") == new ConnectionEndpoint("127.0.0.1", 80), "IPv4 endpoint");
Check(ConnectionDisplay.IsLocal(new("::1", 443), new HashSet<string>()) &&
    !ConnectionDisplay.IsLocal(new("1.1.1.1", 443), new HashSet<string>()) &&
    !ConnectionDisplay.IsLocal(new("-", 0), new HashSet<string>()), "Фильтр локальных соединений");
var sampleConnection = new ConnectionInfo(42, "TCP", "127.0.0.1:80", "1.1.1.1:443")
    { Application = "Browser", State = "Established" };
Check(ConnectionDisplay.Matches(sampleConnection, "browser") && ConnectionDisplay.Matches(sampleConnection, "443") &&
    ConnectionDisplay.Matches(sampleConnection, "established") && !ConnectionDisplay.Matches(sampleConnection, "missing"),
    "Поиск соединений");
var visibleRows = new System.Collections.ObjectModel.ObservableCollection<string> { "a", "b", "a", "c" };
string[] nextRows = ["b", "a", "c", "a", "a", "d"];
ConnectionDisplay.Reconcile(visibleRows, nextRows, visibleRows.Move);
Check(visibleRows.SequenceEqual(nextRows), "Обновление таблицы с повторяющимися строками");
ConnectionDisplay.Reconcile(visibleRows, new[] { "d", "b" }, visibleRows.Move);
Check(visibleRows.SequenceEqual(new[] { "d", "b" }), "Удаление и перестановка строк");
ConnectionTableChecks.Run(Check);
string diagnostic = Diagnostics.Describe("Сбор сводки мониторинга", new System.ComponentModel.Win32Exception(10043));
Check(diagnostic.Contains("10043") && diagnostic.Contains("Сбор сводки"), "Код и этап ошибки");

static NetPulseReleaseInfo? ParseRelease(string tag, object? body, Version current, bool draft = false, bool prerelease = false)
{
    using var payload = JsonDocument.Parse(JsonSerializer.Serialize(new { tag_name = tag, body, draft, prerelease }));
    return NetPulseReleaseInfo.ParseLatest(payload.RootElement, current);
}

var installedVersion = new Version(0, 1, 15, 0);
const string updateNotes = "# NetPulse 0.1.16\n\n## Что нового\n- Описание выпуска.";
var update = ParseRelease("v0.1.16", updateNotes, installedVersion);
Check(update is not null && update.Version == new Version(0, 1, 16) &&
      update.Url.AbsoluteUri == "https://github.com/rkfsociety/NetPulse/releases/tag/v0.1.16" &&
      update.Notes == updateNotes && update.DisplayNotes().Contains("• Описание выпуска."),
    "Версия и описание принадлежат одному выпуску");
Check(ParseRelease("v0.1.15", updateNotes, installedVersion) is null &&
      ParseRelease("v0.1.14", updateNotes, installedVersion) is null,
    "Текущий и старый выпуск не предлагаются как обновление");
Check(ParseRelease("v0.1.16", updateNotes, installedVersion, draft: true) is null &&
      ParseRelease("v0.1.16", updateNotes, installedVersion, prerelease: true) is null,
    "Черновые и предварительные выпуски исключаются");
Check(ParseRelease("v0.1.16", null, installedVersion)?.Notes is null &&
      ParseRelease("v0.1.16", new string('я', 8193), installedVersion)?.Notes is null &&
      ParseRelease("v0.1.16", "неверный\u0001текст", installedVersion)?.Notes is null,
    "Отсутствующее или недопустимое описание не блокирует обновление");
bool badTag = false;
try { _ = ParseRelease("v0.01.16", updateNotes, installedVersion); }
catch (InvalidDataException) { badTag = true; }
Check(badTag, "Недопустимый тег релиза отклонён");

var updateRoot = Directory.CreateTempSubdirectory("netpulse-update-test-").FullName;
try
{
    var archive = Path.Combine(updateRoot, "update.zip");
    using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
    {
        foreach (var name in new[] { "NetPulse.App.exe", "../settings.json" })
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.WriteByte(42);
        }
    }
    bool archiveRejected = false;
    try { NetPulse.App.PortableUpdater.Extract(archive, Path.Combine(updateRoot, "payload"), "NetPulse.App.exe"); }
    catch (InvalidDataException) { archiveRejected = true; }
    Check(archiveRejected && !File.Exists(Path.Combine(updateRoot, "settings.json")), "Архив с выходом за каталог отклонён");
}
finally { Directory.Delete(updateRoot, recursive: true); }

var ipv4 = new byte[24];
ipv4[0] = 0x45; ipv4[9] = 6;
new byte[] { 10, 0, 0, 1, 1, 1, 1, 1, 0x12, 0x34, 0, 80 }.CopyTo(ipv4, 12);
Check(PacketParser.TryParse(ipv4, true, out var key) &&
    key == new FlowKey("10.0.0.1", 0x1234, "1.1.1.1", 80, 6), "IPv4 исходящий");
Check(PacketParser.TryParse(ipv4, false, out var reverse) &&
    reverse == new FlowKey("1.1.1.1", 80, "10.0.0.1", 0x1234, 6), "IPv4 входящий");
ipv4[7] = 1;
Check(!PacketParser.TryParse(ipv4, true, out _), "Фрагмент без заголовка");
var ipv6 = new byte[52];
ipv6[0] = 0x60; ipv6[6] = 0;
ipv6[23] = 1; ipv6[39] = 2; ipv6[40] = 17;
ipv6[48] = 0x13; ipv6[49] = 0x88; ipv6[50] = 0; ipv6[51] = 53;
Check(PacketParser.TryParse(ipv6, true, out key) && key == new FlowKey("::1", 5000, "::2", 53, 17), "IPv6 с расширением");
Check(!PacketParser.TryParse([0x45], true, out _), "Короткий пакет");

var settings = TrafficSettings.Default with
{
    Mode = TrafficMode.Gaming,
    Rules = [new(@"C:\Apps\game.exe", false, 4096, 2048, TrafficPriority.High),
             new(@"C:\Apps\blocked.exe", true)]
};
settings.Validate();
Check(TrafficPolicy.Decide(settings, @"c:\apps\GAME.exe", true).Rate == 2048, "Предел приложения");
Check(TrafficPolicy.Decide(settings, @"C:\Apps\blocked.exe", false).Block, "Блокировка");
Check(TrafficPolicy.Priority(settings, "other", true) == TrafficPriority.High &&
    TrafficPolicy.Priority(settings, "other", false) == TrafficPriority.Low, "Активное приложение");
Check(TrafficPolicy.Decide(settings, "other", false).Rate == 128 * 1024, "Игровой режим");
bool rejected = false;
try { (settings with { Rules = [new("relative.exe")] }).Validate(); } catch (ArgumentException) { rejected = true; }
Check(rejected, "Проверка путей");
var bucket = new RateBucket();
Check(bucket.CanConsume(10240, 1024, 0), "Начальный квант");
bucket.Consume(1024);
Check(!bucket.CanConsume(10240, 1024, 0), "Ограничение скорости");
Check(bucket.CanConsume(10240, 1024, 0.1), "Пополнение квантов");

// Рекомендация 12: планировщик квот на фиксированных профилях нагрузки.
Check(TrafficPolicy.Priority(TrafficSettings.Default, @"c:\apps\bg.exe", true) == TrafficPriority.High,
    "Передний план получает высокий приоритет в Automatic");
var economy = TrafficSettings.Default with { Mode = TrafficMode.Economy };
economy.Validate();
Check(TrafficPolicy.Decide(economy, @"c:\apps\any.exe", true, foreground: true).Rate == 256 * 1024 &&
      TrafficPolicy.Decide(economy, @"c:\apps\any.exe", false).Rate == 64 * 1024,
    "Режим экономии ограничивает активное и фоновое приложения");
var download = TrafficSettings.Default with { Mode = TrafficMode.Download };
download.Validate();
Check(TrafficPolicy.Priority(download, "", false, downloadLeader: true) == TrafficPriority.High &&
      TrafficPolicy.Priority(download, "", false) == TrafficPriority.Low,
    "Лидер загрузки в режиме Download");
var bgPath = @"C:\Apps\bg.exe";
var lowPriorityRule = new AppRule(bgPath, Priority: TrafficPriority.Low);
var workSettings = TrafficSettings.Default with { Mode = TrafficMode.Work, Rules = [lowPriorityRule] };
workSettings.Validate();
Check(TrafficPolicy.Decide(workSettings, bgPath, false).Rate == 512 * 1024,
    "Рабочий режим ограничивает низкоприоритетные приложения");
Check(TrafficPolicy.Decide(workSettings, @"C:\Apps\other.exe", true, foreground: true).Rate is null,
    "Активное приложение в рабочем режиме не ограничено");
var reprioritized = new RateBucket();
reprioritized.CanConsume(10240, 1024, 0);
reprioritized.Consume(1024);
Check(!reprioritized.CanConsume(10240, 1024, 0) && reprioritized.CanConsume(20480, 2048, 0.1),
    "Смена предела скорости пересоздаёт квант");

// Рекомендация 7: детерминированное сопоставление потоков и PID без загрузки драйвера.
var mappingRows = new[]
{
    new ConnectionInfo(42, "TCP", "127.0.0.1:4000", "1.1.1.1:443") { State = "Established" },
    new ConnectionInfo(43, "UDP", "[::1]:5353", "-") { State = "" },
    new ConnectionInfo(44, "UDP", "0.0.0.0:123", "-") { State = "" },
    new ConnectionInfo(45, "TCP", "0.0.0.0:135", "-") { State = "Listen" },
};
var mapped = NetPulse.Helper.ConnectionTable.Convert(mappingRows).ToArray();
Check(mapped.Length == 3 &&
      mapped[0].Key == new FlowKey("127.0.0.1", 4000, "1.1.1.1", 443, 6) && mapped[0].Pid == 42 &&
      mapped[1].Key == new FlowKey("::1", 5353, "::", 0, 17) && mapped[1].Pid == 43 &&
      mapped[2].Key == new FlowKey("0.0.0.0", 123, "0.0.0.0", 0, 17) && mapped[2].Pid == 44,
    "Сопоставление потоков и PID по таблице Windows");

string temp = Path.Combine(Path.GetTempPath(), "NetPulse-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    var file = Path.Combine(temp, "history.json");
    var history = new TrafficHistory(file);
    var now = DateTimeOffset.UtcNow;
    TrafficSnapshot Sample(long down, long up) => new(now, [new(1, "app", down, up)], [], [], 0);
    history.Add(Sample(100, 50)); history.Add(Sample(150, 70)); history.Save();
    var entries = new TrafficHistory(file).Since(now.AddHours(-2));
    Check(entries.Sum(e => e.DownloadBytes) == 150 && entries.Sum(e => e.UploadBytes) == 70, "История");
    history.ResetSession(); history.Add(Sample(10, 5));
    Check(history.Since(now.AddHours(-2)).Sum(e => e.DownloadBytes) == 160, "Новая сессия");
    history.ResetSession();
    TrafficSnapshot Adapter(string id, long bytes) => new(now, [], [], [], 0) { Counter = new(id, id, bytes, bytes) };
    history.Add(Adapter("vpn", 100)); history.Add(Adapter("vpn", 140));
    history.Add(Adapter("wifi", 500)); history.Add(Adapter("wifi", 520));
    var adapters = history.Since(now.AddHours(-2)).Where(e => e.Path.StartsWith("Адаптер:")).ToArray();
    Check(adapters.Sum(e => e.DownloadBytes) == 60, "Смена адаптера без скачка истории");

    // Рекомендация 12: границы часовых корзин UTC и окно хранения в истории.
    history.ResetSession();
    static TrafficSnapshot At(DateTimeOffset time, long down, long up) => new(time, [new(2, "hour-boundary", down, up)], [], [], 0);
    var oldest = new DateTimeOffset(2023, 4, 1, 12, 0, 0, TimeSpan.Zero);
    history.Add(At(oldest, 7, 7));
    // Счётчики кумулятивны: история берёт дельты относительно предыдущего снимка.
    history.Add(At(new DateTimeOffset(2024, 6, 1, 10, 59, 59, TimeSpan.Zero), 107, 7));
    history.Add(At(new DateTimeOffset(2024, 6, 1, 11, 0, 1, TimeSpan.Zero), 157, 17));
    var june = history.Since(new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero))
        .Where(e => e.Path == "hour-boundary").OrderBy(e => e.Hour).ToArray();
    Check(june.Length == 2 &&
          june[0].Hour == new DateTimeOffset(2024, 6, 1, 10, 0, 0, TimeSpan.Zero) && june[0].DownloadBytes == 100 &&
          june[1].Hour == new DateTimeOffset(2024, 6, 1, 11, 0, 0, TimeSpan.Zero) && june[1].UploadBytes == 10,
        "Границы часовых корзин UTC");
    Check(!history.Since(oldest.AddMonths(-1)).Any(e => e.Path == "hour-boundary" && e.Hour < new DateTimeOffset(2023, 5, 1, 0, 0, 0, TimeSpan.Zero)),
        "Устаревшие часы вычищаются при добавлении свежих");
}
finally { Directory.Delete(temp, true); }

Check(Marshal.SizeOf<DivertAddress>() == 80, "Размер структуры WinDivert");
CheckNativeAddress();
var module = new NetPulseModule();
Check(typeof(IPulseModule).IsAssignableFrom(typeof(NetPulseModule)) && module.Descriptor.Id == "netpulse" &&
    module.Descriptor.SupportedPlatforms == PulsePlatform.Windows, "Контракт PCPulse");
using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "module.json"))))
{
    var root = manifest.RootElement;
    Check(root.GetProperty("entryType").GetString() == typeof(NetPulseModule).FullName &&
        root.GetProperty("helperExecutable").GetProperty("windows").GetString() == "helper/NetPulse.Helper.exe",
        "Манифест PCPulse");
}
if (args is ["--module", var modulePath])
{
    var loader = new ModuleTestContext(Path.GetFullPath(modulePath));
    var assembly = loader.LoadFromAssemblyPath(Path.GetFullPath(modulePath));
    var type = assembly.GetType("NetPulse.PulseModule.NetPulseModule", throwOnError: true)!;
    Check(Activator.CreateInstance(type) is IPulseModule, "Изолированная загрузка модуля");
    loader.Unload();
}

static unsafe void CheckNativeAddress()
{
    var address = new DivertAddress { LocalPort = 1234, RemotePort = 443, Protocol = 6 };
    if (!Parse("::ffff:10.0.0.1", address.Local) || !Parse("::ffff:1.1.1.1", address.Remote))
        throw new Exception("WinDivert не распознал адрес.");
    Check(address.GetKey() == new FlowKey("10.0.0.1", 1234, "1.1.1.1", 443, 6), "Нативный формат адреса");
}

static unsafe bool Parse(string text, uint* address) => NativeParse(text, address);

[DllImport("WinDivert.dll", EntryPoint = "WinDivertHelperParseIPv6Address", CharSet = CharSet.Ansi)]
[return: MarshalAs(UnmanagedType.Bool)]
static extern unsafe bool NativeParse(string text, uint* address);

sealed class ModuleTestContext(string path) : AssemblyLoadContext(isCollectible: true)
{
    private readonly AssemblyDependencyResolver _resolver = new(path);
    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name is "PCPulse.Contracts" or "Avalonia" || name.Name?.StartsWith("Avalonia.", StringComparison.Ordinal) == true)
            return Default.LoadFromAssemblyName(name);
        string? resolved = _resolver.ResolveAssemblyToPath(name);
        return resolved is null ? null : LoadFromAssemblyPath(resolved);
    }
}
