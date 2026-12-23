using System.Text.Json;
using System.Text.Json.Serialization;
using ByeByeBit.Models;

namespace ByeByeBit.Core;

/// <summary>
/// Помнит, какие приложения ByeByeBit уже видел. Приложение, появившееся с прошлого захода,
/// подсвечивается весь этот заход («НОВОЕ»), а при следующем заходе становится обычным.
/// </summary>
public static class KnownApps
{
    private static readonly string FilePath = Path.Combine(AppSettings.DataDir, "known_apps.json");
    private static readonly object Sync = new();
    private static KnownState _state = new();
    private static bool _loaded;
    private static bool _firstEverRun;

    /// <summary>Номер текущего захода (растёт на 1 при каждом запуске программы).</summary>
    public static int Launch => _state.Launch;

    /// <summary>Вызывается один раз при запуске: считает заход.</summary>
    public static void Initialize()
    {
        lock (Sync)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(FilePath))
                    _state = JsonSerializer.Deserialize(File.ReadAllText(FilePath), KnownJson.Default.KnownState) ?? new KnownState();
                else
                    _firstEverRun = true;
            }
            catch
            {
                _state = new KnownState();
                _firstEverRun = true;
            }
            _state.Launch++;
            Save();
        }
    }

    private static string KeyOf(InstalledApp app)
    {
        var id = app.PackageFamilyName
                 ?? (app.RegSubKey.Length > 0 ? app.RegSubKey : app.InstallLocation);
        return (Names.Norm(app.Name) + "|" + id).ToLowerInvariant();
    }

    /// <summary>
    /// Помечает новые приложения (IsNew) и запоминает всех. Возвращает число новых.
    /// На самом первом запуске ничего не подсвечивает, иначе «новыми» были бы все.
    /// </summary>
    public static int Apply(IReadOnlyList<InstalledApp> apps)
    {
        lock (Sync)
        {
            Initialize();
            int fresh = 0;
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var app in apps)
            {
                if (app.IsSystemComponent) continue; // скрытые компоненты в «новое» не попадают
                var key = KeyOf(app);
                present.Add(key);
                if (!_state.Seen.TryGetValue(key, out int firstSeen))
                {
                    // 0 — «видели давно» (первый запуск), иначе — номер захода, когда впервые заметили
                    firstSeen = _firstEverRun ? 0 : _state.Launch;
                    _state.Seen[key] = firstSeen;
                }
                app.IsNew = firstSeen == _state.Launch;
                if (app.IsNew) fresh++;
            }

            // забываем удалённые, чтобы переустановленное приложение снова считалось новым
            if (present.Count > 20)
                foreach (var gone in _state.Seen.Keys.Where(k => !present.Contains(k)).ToList())
                    _state.Seen.Remove(gone);

            Save();
            return fresh;
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_state, KnownJson.Default.KnownState));
        }
        catch
        {
            // не сохранилось — в худшем случае подсветка не запомнится
        }
    }
}

public sealed class KnownState
{
    public int Launch { get; set; }
    public Dictionary<string, int> Seen { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(KnownState))]
internal partial class KnownJson : JsonSerializerContext
{
}
