using System.Text.Json;

namespace NetPulse.Core;

/// <summary>
/// Версионирование сообщений между модулем и помощником (рекомендация 6).
/// Клиент отправляет приветственный кадр с номером версии; помощник сверяет его
/// со своей поддержкой до приёма настроек. Позволяет менять формат IPC кадров
/// без изменения контракта PCPulse 1.0 и без произвольного выполнения команд.
/// </summary>
public static class IpcProtocol
{
    /// <summary>Максимальная версия протокола, понятная текущей паре модуль/помощник.</summary>
    public const int SupportedVersion = 1;

    public static string Hello(int version) => JsonSerializer.Serialize(new { v = version });

    public static int ReadVersion(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("v", out var value) &&
                value.TryGetInt32(out int version) && version >= 1)
                return version;
        }
        catch (JsonException) { }
        throw new InvalidDataException("Отсутствует согласование версии IPC.");
    }
}