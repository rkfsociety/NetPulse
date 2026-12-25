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
    using var engine = new TrafficEngine();
    string stage = "Согласование версии IPC";
    try
    {
        // Рекомендация 6: рукопожатие версий IPC до приёма настроек.
        var hello = await reader.ReadLineAsync() ?? throw new IOException("Клиент отключён.");
        int version = IpcProtocol.ReadVersion(hello);
        if (version > IpcProtocol.SupportedVersion)
            throw new InvalidOperationException($"Помощник поддерживает IPC до v{IpcProtocol.SupportedVersion}, получен запрос v{version}.");
        stage = "Чтение настроек IPC";
        var first = await reader.ReadLineAsync() ?? throw new IOException("Клиент отключён.");
        engine.Configure(JsonSerializer.Deserialize<TrafficSettings>(first) ?? throw new InvalidDataException("Нет настроек."));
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
                engine.Configure(JsonSerializer.Deserialize<TrafficSettings>(line) ?? throw new InvalidDataException("Нет настроек."));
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
