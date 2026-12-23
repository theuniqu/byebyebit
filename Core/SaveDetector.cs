using System.Text.RegularExpressions;

namespace ByeByeBit.Core;

/// <summary>Распознаёт сохранения игр и пользовательские профили — их по умолчанию не удаляем.</summary>
public static class SaveDetector
{
    private static readonly HashSet<string> SaveDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "saves", "save", "savegames", "savegame", "saved games", "savedgames", "savedata", "save data", "saved",
        "profiles", "profile", "players", "player", "userdata", "user data", "gamesaves", "game saves", "savefiles",
        "save files", "autosaves", "my games", "playerdata", "player data", "slots",
    };

    /// <summary>«Мягкие» имена: в Unreal-играх Saved содержит и логи, и SaveGames — разбираем внутрь.</summary>
    private static readonly HashSet<string> SoftSaveDirNames = new(StringComparer.OrdinalIgnoreCase) { "saved" };

    private static readonly HashSet<string> SaveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sav", ".save", ".savegame", ".sl2", ".ess", ".fos", ".lsv", ".lsf", ".rvdata2", ".rpgsave",
    };

    /// <summary>Расширения «файлов данных», для которых работает правило по имени (autosave, quicksave). Картинки и звуки — нет.</summary>
    private static readonly HashSet<string> DataExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".dat", ".bin", ".json", ".sav", ".save", ".data", ".db", ".slot",
    };

    private static readonly Regex DatHint = new(@"save|slot|profile|progress|player|autosave|quicksave|checkpoint|game\d",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsSaveDirName(string name) => SaveDirNames.Contains(name.Trim());

    public static bool IsSoftSaveDirName(string name) => SoftSaveDirNames.Contains(name.Trim());

    public static bool IsSaveFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (SaveExtensions.Contains(ext)) return true;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (ext.Equals(".dat", StringComparison.OrdinalIgnoreCase) && DatHint.IsMatch(stem)) return true;
        if (!DataExtensions.Contains(ext)) return false;
        return stem.Contains("autosave", StringComparison.OrdinalIgnoreCase) || stem.Contains("quicksave", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Есть ли в папке хоть один файл (пустую «Saves» защищать незачем).</summary>
    public static bool HasFiles(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).Any();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Есть ли внутри папки подпапка с «жёстким» именем сохранений (SaveGames внутри Saved).</summary>
    public static bool HasHardSaveChild(string dir) =>
        FsUtil.SafeDirs(dir).Any(d =>
        {
            var n = Path.GetFileName(d);
            return IsSaveDirName(n) && !IsSoftSaveDirName(n);
        });

    /// <summary>Все признаки сохранений внутри папки (пути папок/файлов). Обход ограничен, чтобы не зависнуть на гигантских играх.</summary>
    public static List<string> FindMarkers(string dir, CancellationToken ct, int limit = 400_000)
    {
        var markers = new List<string>();
        int seen = 0;
        foreach (var entry in FsUtil.WalkAll(dir))
        {
            if (ct.IsCancellationRequested || ++seen > limit) break;
            if (entry is DirectoryInfo d)
            {
                if (IsSaveDirName(d.Name) && HasFiles(d.FullName)) markers.Add(FsUtil.NormPath(d.FullName));
            }
            else if (IsSaveFile(entry.Name))
            {
                markers.Add(FsUtil.NormPath(entry.FullName));
            }
        }
        return markers;
    }
}
