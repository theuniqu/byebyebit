using System.Text.Json;
using System.Text.Json.Serialization;

namespace ByeByeBit.Core;

/// <summary>Настройки, которые переживают перезапуск.</summary>
public sealed class AppSettings
{
    /// <summary>Папка данных. BYEBYEBIT_DATA переносит её (для тестов и портативного режима).</summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("BYEBYEBIT_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ByeByeBit");

    private static string FilePath => Path.Combine(DataDir, "settings.json");

    public bool DryRun { get; set; }
    public bool AutoSaveReport { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    public bool ShowComponents { get; set; }
    public string? ReportsDir { get; set; }

    [JsonIgnore]
    public string EffectiveReportsDir =>
        string.IsNullOrWhiteSpace(ReportsDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ByeByeBit Reports")
            : ReportsDir!;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.AppSettings) ?? new AppSettings();
        }
        catch
        {
            // испорченный файл — начинаем с нуля
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
        }
        catch
        {
            // не смогли сохранить — не страшно
        }
    }
}

/// <summary>Генератор кода для JSON — без отражения, совместимо с NativeAOT.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJson : JsonSerializerContext
{
}
