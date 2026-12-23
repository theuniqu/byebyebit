using System.Text.RegularExpressions;
using ByeByeBit.Models;
using Microsoft.Win32;

namespace ByeByeBit.Core;

/// <summary>Знания об игровых лаунчерах: где лежат библиотеки, как отличить игру от программы.</summary>
public static class Launchers
{
    private static readonly Lazy<string?> SteamPathLazy = new(FindSteamPath);
    private static readonly Lazy<List<string>> SteamLibsLazy = new(FindSteamLibraries);

    public static string? SteamPath => SteamPathLazy.Value;
    public static List<string> SteamLibraries => SteamLibsLazy.Value;

    public static string EpicManifestDir { get; } =
        Path.Combine(Sys.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests");

    private static readonly string[] LauncherNameParts =
    {
        "steam", "epic games launcher", "battle.net", "riot client", "riot vanguard", "gog galaxy", "ubisoft connect",
        "uplay", "ea app", "rockstar games launcher", "xbox", "playnite", "itch", "minecraft", "league of legends",
        "valorant", "wargaming.net game center", "lesta game center", "game center", "games launcher", "heroic",
        "amazon games", "battlestate games launcher", "vk play", "genshin impact", "hoyoplay",
    };

    private static readonly HashSet<string> LauncherExactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Origin", "EA", "Ubisoft Connect", "GOG GALAXY", "Battle.net",
    };

    private static readonly string[] GamePublishers =
    {
        "valve", "epic games", "riot games", "blizzard", "activision", "electronic arts", "ubisoft", "cd projekt",
        "bethesda", "rockstar games", "2k games", "bandai namco", "square enix", "sega", "capcom", "paradox interactive",
        "focus entertainment", "focus home", "devolver", "krafton", "mojang", "wargaming", "lesta", "gaijin", "nexon",
        "hoyoverse", "mihoyo", "cognosphere", "innersloth", "re-logic", "facepunch", "bungie", "respawn", "playstation",
        "konami", "warner bros. games", "team17", "coffee stain", "deep silver", "thq nordic", "11 bit", "gearbox",
        "remedy", "garena", "tencent games", "netease games", "smilegate", "grinding gear", "digital extremes",
        "hi-rez", "battlestate games", "gog.com", "gog sp", "amazon games", "level-5", "frontier developments",
        "creative assembly", "larian", "fromsoftware", "kojima", "techland", "4a games", "gsc game world",
    };

    private static readonly string[] GamePathMarkers =
    {
        @"\steamapps\", @"\epic games\", @"\riot games\", @"\gog games\", @"\gog galaxy\games\",
        @"\ubisoft game launcher\games\", @"\ea games\", @"\origin games\", @"\xboxgames\", @"\games\",
        @"\battle.net", @"\blizzard", @"\rockstar games\", @"\steam\", @"\wargaming", @"\lesta",
    };

    public static IEnumerable<string> FixedDriveRoots()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch { yield break; }
        foreach (var d in drives)
        {
            bool ok;
            try { ok = d.DriveType == DriveType.Fixed && d.IsReady; }
            catch { ok = false; }
            if (ok) yield return d.RootDirectory.FullName;
        }
    }

    /// <summary>Папки-контейнеры игр: их самих удалять нельзя, но внутри лежат отдельные игры.</summary>
    public static List<string> ContainerDirs()
    {
        var result = new List<string>();
        foreach (var root in FixedDriveRoots())
        {
            string[] candidates =
            {
                Path.Combine(root, "XboxGames"),
                Path.Combine(root, "Games"),
                Path.Combine(root, "Epic Games"),
                Path.Combine(root, "Riot Games"),
                Path.Combine(root, "GOG Games"),
                Path.Combine(root, "SteamLibrary", "steamapps", "common"),
                Path.Combine(root, "Program Files", "Epic Games"),
                Path.Combine(root, "Program Files (x86)", "Epic Games"),
                Path.Combine(root, "Program Files", "Riot Games"),
                Path.Combine(root, "Program Files", "EA Games"),
                Path.Combine(root, "Program Files (x86)", "Origin Games"),
                Path.Combine(root, "Program Files (x86)", "GOG Galaxy", "Games"),
                Path.Combine(root, "Program Files (x86)", "Ubisoft", "Ubisoft Game Launcher", "games"),
            };
            result.AddRange(candidates.Where(Directory.Exists));
        }
        foreach (var lib in SteamLibraries)
        {
            var common = Path.Combine(lib, "steamapps", "common");
            if (Directory.Exists(common)) result.Add(common);
        }
        return result.Select(FsUtil.NormPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool LooksLikeGame(InstalledApp app)
    {
        if (app.SteamAppId != null || app.EpicManifest != null) return true;
        var location = app.InstallLocation.ToLowerInvariant() + "\\";
        foreach (var marker in GamePathMarkers)
            if (location.Contains(marker)) return true;

        var name = app.Name.ToLowerInvariant();
        if (LauncherExactNames.Contains(app.Name.Trim())) return true;
        foreach (var part in LauncherNameParts)
            if (name.Contains(part)) return true;

        var publisher = app.Publisher.ToLowerInvariant();
        foreach (var p in GamePublishers)
            if (publisher.Contains(p)) return true;

        try
        {
            if (app.InstallLocation.Length > 3 && Directory.Exists(app.InstallLocation) &&
                (File.Exists(Path.Combine(app.InstallLocation, "UnityPlayer.dll")) ||
                 Directory.Exists(Path.Combine(app.InstallLocation, "Engine", "Binaries")) ||
                 Directory.Exists(Path.Combine(app.InstallLocation, "EasyAntiCheat")) ||
                 Directory.Exists(Path.Combine(app.InstallLocation, "BattlEye"))))
                return true;
        }
        catch
        {
            // не критично
        }
        return false;
    }

    private static string? FindSteamPath()
    {
        var places = new (RegistryHive Hive, string Key, string Value)[]
        {
            (RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
        };
        foreach (var (hive, key, value) in places)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var k = root.OpenSubKey(key);
                if (k?.GetValue(value) is string s && s.Length > 0)
                {
                    var p = FsUtil.NormPath(s.Replace('/', '\\'));
                    if (Directory.Exists(p)) return p;
                }
            }
            catch
            {
                // следующий вариант
            }
        }
        return null;
    }

    private static List<string> FindSteamLibraries()
    {
        var libs = new List<string>();
        var steam = SteamPath;
        if (steam == null) return libs;
        libs.Add(steam);
        try
        {
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                var text = File.ReadAllText(vdf);
                foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    var p = FsUtil.NormPath(m.Groups[1].Value.Replace(@"\\", @"\"));
                    if (Directory.Exists(p)) libs.Add(p);
                }
            }
        }
        catch
        {
            // библиотеки не прочитались — хватит основной
        }
        return libs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public sealed record SteamManifest(string AppId, string Name, string InstallDir, long SizeOnDisk, DateTime? Updated, string Library, string AcfPath);

    public static IEnumerable<SteamManifest> SteamManifests()
    {
        foreach (var lib in SteamLibraries)
        {
            var steamapps = Path.Combine(lib, "steamapps");
            foreach (var acf in FsUtil.SafeFiles(steamapps, "appmanifest_*.acf"))
            {
                SteamManifest? manifest = null;
                try
                {
                    var text = File.ReadAllText(acf);
                    string Get(string key)
                    {
                        var m = Regex.Match(text, "\"" + key + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
                        return m.Success ? m.Groups[1].Value : "";
                    }
                    var id = Get("appid");
                    var installDir = Get("installdir");
                    if (id.Length > 0 && installDir.Length > 0)
                    {
                        long.TryParse(Get("SizeOnDisk"), out var size);
                        DateTime? updated = long.TryParse(Get("LastUpdated"), out var unix) && unix > 0
                            ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime
                            : null;
                        manifest = new SteamManifest(id, Get("name"), Path.Combine(steamapps, "common", installDir), size, updated, lib, acf);
                    }
                }
                catch
                {
                    // битый манифест — пропускаем
                }
                if (manifest != null) yield return manifest;
            }
        }
    }
}
