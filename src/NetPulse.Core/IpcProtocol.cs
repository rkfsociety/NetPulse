using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPulse.Core;

/// <summary>
/// Совместимая версия кадра настроек. Старые помощники читают прежние поля
/// TrafficSettings и игнорируют добавленное поле; новые читают старый кадр как v1.
/// Несовместимую версию новый помощник отклоняет до запуска драйвера.
/// </summary>
public static class IpcProtocol
{
    public const int SupportedVersion = 1;
    private const string VersionField = "ipcVersion";

    public static string WriteSettings(TrafficSettings settings)
    {
        settings.Validate();
        var frame = JsonSerializer.SerializeToNode(settings)?.AsObject()
            ?? throw new InvalidDataException("Нет настроек.");
        frame[VersionField] = SupportedVersion;
        return frame.ToJsonString();
    }

    public static TrafficSettings ReadSettings(string line)
    {
        using var document = JsonDocument.Parse(line);
        var frame = document.RootElement;
        if (frame.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Некорректный кадр IPC.");
        bool versionSeen = false;
        foreach (var field in frame.EnumerateObject())
        {
            if (!field.NameEquals(VersionField)) continue;
            if (versionSeen || field.Value.ValueKind != JsonValueKind.Number ||
                !field.Value.TryGetInt32(out int version) || version != SupportedVersion)
                throw new InvalidDataException("Несовместимая версия IPC.");
            versionSeen = true;
        }
        // Неполные кадры (включая заголовок без настроек) не запускают фильтрацию.
        if (!frame.TryGetProperty(nameof(TrafficSettings.Mode), out _) ||
            !frame.TryGetProperty(nameof(TrafficSettings.Rules), out _))
            throw new InvalidDataException("Нет обязательных полей настроек IPC.");
        var settings = frame.Deserialize<TrafficSettings>() ?? throw new InvalidDataException("Нет настроек.");
        settings.Validate();
        return settings;
    }
}
