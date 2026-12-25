using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using NetPulse.Core;
using NetPulse.Helper;

if (!OperatingSystem.IsWindows() || args.Length != 2 || args[0] != "--pipe" ||
    !System.Text.RegularExpressions.Regex.IsMatch(args[1], "^NetPulse-[a-f0-9]{32}$"))
    return 2;

try
{
    using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous);
    await pipe.ConnectAsync(30000);
    using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
    // Самостоятельный NetPulse и модуль PCPulse могут пассивно мониторить независимо,
    // но WinDivert должен иметь только одного владельца на пользователя.
    using var filterLease = SingleInstanceLease.TryAcquire(SingleInstanceLease.FilterKey);
    if (filterLease is null)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(new TrafficSnapshot(DateTimeOffset.UtcNow, [], [], [], 0,
            "Фильтрация NetPulse уже запущена в другом экземпляре. Остановите её там перед повторным запуском.")));
        return 3;
    }
    using var engine = new TrafficEngine();
    string stage = "Чтение и согласование версии настроек IPC";
    try
    {
        var first = await reader.ReadLineAsync() ?? throw new IOException("Клиент отключён.");
        engine.Configure(IpcProtocol.ReadSettings(first));
        stage = "Запуск WinDivert и сетевых таблиц";
        engine.Start();
        var receive = reader.ReadLineAsync();
        while (true)
        {
            stage = "Сбор сводки мониторинга";
            await writer.WriteLineAsync(JsonSerializer.Serialize(engine.Snapshot()));
            stage = "Обмен IPC";
            var tick = Task.Delay(1000);
            if (await Task.WhenAny(receive, tick) == receive)
            {
                var line = await receive;
                if (line is null) break;
                engine.Configure(IpcProtocol.ReadSettings(line));
                receive = reader.ReadLineAsync();
            }
        }
    }
    catch (Exception ex)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(new TrafficSnapshot(DateTimeOffset.UtcNow, [], [], [], 0, Diagnostics.Describe(stage, ex))));
        return 1;
    }
    return 0;
}
catch (Exception) { return 1; }
