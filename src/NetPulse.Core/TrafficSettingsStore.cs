using System.Text.Json;

namespace NetPulse.Core;

/// <summary>Единая проверка и атомарное хранение пользовательских настроек standalone.</summary>
public sealed class TrafficSettingsStore(string directory)
{
    private readonly string _file = Path.Combine(directory, "settings.json");

    public TrafficSettings Load()
    {
        if (!File.Exists(_file)) return TrafficSettings.Default;
        var settings = JsonSerializer.Deserialize<TrafficSettings>(File.ReadAllText(_file))
            ?? throw new JsonException("Отсутствуют настройки.");
        settings.Validate();
        return settings;
    }

    public async Task SaveAsync(TrafficSettings settings)
    {
        settings.Validate();
        Directory.CreateDirectory(directory);
        string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(settings));
            File.Move(temporary, _file, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
