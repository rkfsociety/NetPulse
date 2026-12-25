using System.Buffers;
using System.Text.Json;
using NetPulse.Core;

internal static class TransportChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var settings = TrafficSettings.Default with { Mode = TrafficMode.Economy, DownloadBytesPerSecond = 8192 };
        string frame = IpcProtocol.WriteSettings(settings);
        var oldReader = JsonSerializer.Deserialize<TrafficSettings>(frame);
        check(oldReader is not null && oldReader.Mode == settings.Mode && oldReader.DownloadBytesPerSecond == 8192 && oldReader.Rules.Length == 0,
            "IPC: старый помощник читает версионированный кадр");
        var legacy = IpcProtocol.ReadSettings(JsonSerializer.Serialize(settings));
        check(legacy.Mode == settings.Mode && legacy.DownloadBytesPerSecond == 8192,
            "IPC: новый помощник принимает старые настройки");
        var current = IpcProtocol.ReadSettings(frame);
        check(current.Mode == settings.Mode && current.DownloadBytesPerSecond == 8192,
            "IPC: текущий кадр читается без потери настроек");
        foreach (var bad in new[]
        {
            frame.Replace("\"ipcVersion\":1", "\"ipcVersion\":2"),
            frame.Replace("\"ipcVersion\":1", "\"ipcVersion\":\"1\""),
            frame.Replace("\"ipcVersion\":1", "\"ipcVersion\":1,\"ipcVersion\":1"),
            "{\"ipcVersion\":1}"
        })
        {
            bool rejected = false;
            try { IpcProtocol.ReadSettings(bad); }
            catch (InvalidDataException) { rejected = true; }
            check(rejected, "IPC: отклонён несовместимый или неполный кадр");
        }
        var pool = new TrackingPool();
        var packet = new PacketBuffer(new byte[] { 1, 2, 3 }, pool);
        check(packet.Length == 3 && packet.Bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 1, 2, 3 }),
            "Пул пакетов: точная длина и данные");
        packet.Dispose();
        packet.Dispose();
        check(pool.ReturnCount == 1 && pool.Bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 0, 0, 0 }),
            "Пул пакетов: однократное освобождение и очистка данных");
    }

    private sealed class TrackingPool : ArrayPool<byte>
    {
        public byte[] Bytes { get; } = new byte[16];
        public int ReturnCount { get; private set; }
        public override byte[] Rent(int minimumLength) => Bytes;
        public override void Return(byte[] array, bool clearArray = false) => ReturnCount++;
    }
}
