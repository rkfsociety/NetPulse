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
string diagnostic = Diagnostics.Describe("Сбор сводки мониторинга", new System.ComponentModel.Win32Exception(10043));
Check(diagnostic.Contains("10043") && diagnostic.Contains("Сбор сводки"), "Код и этап ошибки");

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
