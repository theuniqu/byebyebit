using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ByeByeBit.Models;
using Microsoft.Win32;

namespace ByeByeBit.Core;

/// <summary>Собирает список установленных программ, игр и лаунчеров.</summary>
public static class AppScanner
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallPathWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly Regex SteamAppKey = new(@"^Steam App (\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> SkipFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Common Files", "WindowsApps", "ModifiableWindowsApps", "Uninstall Information", "Internet Explorer",
        "Windows Defender", "Windows Mail", "Windows Media Player", "Windows NT", "Windows Photo Viewer",
        "Windows Sidebar", "WindowsPowerShell", "Windows Kits", "Windows Security", "Windows Portable Devices",
        "Windows Defender Advanced Threat Protection", "Windows Multimedia Platform", "Reference Assemblies",
        "MSBuild", "dotnet", "IIS", "IIS Express", "Microsoft", "Microsoft.NET", "NVIDIA Corporation", "NVIDIA",
        "AMD", "ATI Technologies", "Intel", "Realtek", "Package Cache", "Packages", "desktop.ini", "Temp",
        "Epic Games", "Riot Games", "EA Games", "Origin Games", "GOG Galaxy", "Ubisoft", "Steam", "Games", "XboxGames",
        // античиты и фирменные службы ноутбуков: без них не запустятся игры / подсветка — в список не выводим
        "EasyAntiCheat", "EasyAntiCheat_EOS", "BattlEye", "Riot Vanguard", "FACEIT AC", "LightingService",
        "ASUS", "ASUSTeK Computer Inc", "ArmouryDevice", "Dolby", "Waves", "MediaTek", "Realtek Semiconductor",
        "PackageManagement",
    };

    /// <summary>Папки-контейнеры программ на других дисках: «D:\Programms», «E:\Soft», «D:\Apps», «D:\Portable»…</summary>
    private static readonly Regex ContainerName = new(@"prog|soft|app|tool|util|portable|прог|софт",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> SkipRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "Windows", "Windows.old", "Recovery", "PerfLogs",
        "ProgramData", "Users", "Documents and Settings", "$WinREAgent", "OneDriveTemp",
    };

    /// <summary>Собственный деинсталлятор в корне папки: unins000.exe (Inno Setup), uninstall.exe, uninst.exe…</summary>
    private static readonly Regex UninstallerExe = new(@"^(unins\d*|uninst(all)?(er)?)\.exe$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Вспомогательные exe — не годятся на роль «главного» (иконка, версия).</summary>
    private static readonly Regex HelperExe = new(
        @"unins|update|crash|helper|setup|install|redist|elevat|report|notif|^vc_|^(ffmpeg|ffprobe|ffplay|rubberband|7za?|curl|wget|python|pythonw|java|javaw|node|git|adb|unrar)\.exe$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static Task<List<InstalledApp>> ScanAsync(IProgress<string> progress, CancellationToken ct, bool includeComponents = false) =>
        Task.Run(() => Scan(progress, ct, includeComponents), ct);

    private static List<InstalledApp> Scan(IProgress<string> progress, CancellationToken ct, bool includeComponents)
    {
        var apps = new List<InstalledApp>();

        progress.Report("Перебираю реестр: кто тут вообще установлен...");
        ReadUninstall(RegistryHive.LocalMachine, UninstallPath, "HKLM", apps, includeComponents);
        ReadUninstall(RegistryHive.LocalMachine, UninstallPathWow, "HKLM (32-бит)", apps, includeComponents);
        ReadUninstall(RegistryHive.CurrentUser, UninstallPath, "HKCU", apps, includeComponents);
        foreach (var sid in Sys.LoadedUserSids())
        {
            if (sid.Equals(Sys.CurrentSid, StringComparison.OrdinalIgnoreCase)) continue;
            ReadUninstall(RegistryHive.Users, sid + "\\" + UninstallPath, "HKU (другой пользователь)", apps, includeComponents);
        }

        progress.Report("Собираю приложения из Microsoft Store...");
        foreach (var store in StoreApps.List())
            if (!apps.Any(a => a.Name.Equals(store.Name, StringComparison.OrdinalIgnoreCase)))
                apps.Add(store);
        ct.ThrowIfCancellationRequested();

        apps = apps
            .GroupBy(a => Names.Norm(a.Name) + "|" + Names.Norm(a.Version))
            .Select(g => g.First())
            .ToList();

        progress.Report("Заглядываю в библиотеки Steam и Epic Games...");
        AddSteam(apps);
        AddEpic(apps);
        ct.ThrowIfCancellationRequested();

        progress.Report("Прочёсываю Program Files, AppData и игровые папки...");
        AddFolders(apps, ct);

        foreach (var app in apps)
            app.Kind = Launchers.LooksLikeGame(app) ? AppKind.Game : AppKind.Program;

        return apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string Str(RegistryKey key, string name)
    {
        try { return key.GetValue(name)?.ToString()?.Trim() ?? ""; }
        catch { return ""; }
    }

    private static int? Int(RegistryKey key, string name)
    {
        try
        {
            return key.GetValue(name) switch
            {
                int i => i,
                long l => (int)l,
                string s when int.TryParse(s, out var v) => v,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    public static string CleanLocation(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var p = raw.Trim().Trim('"').Trim();
        if (p.Length == 0) return "";
        p = FsUtil.NormPath(p);
        try
        {
            if (File.Exists(p)) p = Path.GetDirectoryName(p) ?? p;
        }
        catch
        {
            // ignore
        }
        return p;
    }

    /// <summary>Путь exe из DisplayIcon / UninstallString: «"C:\X\a.exe",0» → C:\X\a.exe.</summary>
    public static string? ExtractExePath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = Environment.ExpandEnvironmentVariables(raw.Trim());
        string path;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            path = end > 0 ? s[1..end] : s.Trim('"');
        }
        else
        {
            int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            path = exe > 0 ? s[..(exe + 4)] : s.Split(',')[0];
        }
        path = path.Trim();
        if (path.Length < 4 || !Path.IsPathFullyQualified(path)) return null;
        return path;
    }

    private static void ReadUninstall(RegistryHive hive, string basePath, string label, List<InstalledApp> apps, bool includeComponents)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(basePath);
            if (key == null) return;
            foreach (var name in key.GetSubKeyNames())
            {
                try
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub == null) continue;
                    var displayName = Str(sub, "DisplayName");
                    if (displayName.Length == 0) continue;
                    bool component = Int(sub, "SystemComponent") == 1;
                    if (component && !includeComponents) continue;
                    if (Str(sub, "ParentKeyName").Length > 0) continue;
                    var releaseType = Str(sub, "ReleaseType");
                    if (releaseType is "Update" or "Hotfix" or "Security Update" or "Service Pack") continue;

                    var estimated = Int(sub, "EstimatedSize") ?? 0;
                    DateTime? date = null;
                    var rawDate = Str(sub, "InstallDate");
                    if (DateTime.TryParseExact(rawDate, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        date = d;

                    var location = CleanLocation(Str(sub, "InstallLocation"));
                    var steamMatch = SteamAppKey.Match(name);
                    var subKey = basePath + "\\" + name;

                    // реестр хранит только день; время берём у папки установки, если она создана в тот же день
                    if (location.Length > 3 && Directory.Exists(location))
                    {
                        try
                        {
                            var created = Directory.GetCreationTime(location);
                            if (date == null || created.Date == date.Value.Date) date = created;
                        }
                        catch { }
                    }

                    apps.Add(new InstalledApp
                    {
                        Name = displayName,
                        Publisher = Str(sub, "Publisher"),
                        Version = Str(sub, "DisplayVersion"),
                        InstallDate = date,
                        InstallLocation = location,
                        UninstallString = Str(sub, "UninstallString"),
                        QuietUninstallString = Str(sub, "QuietUninstallString"),
                        DisplayIcon = Str(sub, "DisplayIcon"),
                        RegHive = hive,
                        RegSubKey = subKey,
                        RegistryDisplay = Sys.HiveDisplay(hive, subKey),
                        Source = "Реестр · " + label + (component ? " · скрытый компонент" : ""),
                        IsSystemComponent = component,
                        SteamAppId = steamMatch.Success ? steamMatch.Groups[1].Value : null,
                        SizeBytes = estimated > 0 ? estimated * 1024L : 0,
                        SizeFromRegistry = estimated > 0,
                    });
                }
                catch
                {
                    // одна битая запись не должна ломать весь список
                }
            }
        }
        catch
        {
            // ветка недоступна
        }
    }

    private static void AddSteam(List<InstalledApp> apps)
    {
        foreach (var m in Launchers.SteamManifests())
        {
            var existing = apps.FirstOrDefault(a => a.SteamAppId == m.AppId);
            if (existing != null)
            {
                if (existing.SizeBytes == 0 && m.SizeOnDisk > 0) existing.SizeBytes = m.SizeOnDisk;
                continue;
            }
            apps.Add(new InstalledApp
            {
                Name = m.Name.Length > 0 ? m.Name : "Steam App " + m.AppId,
                Publisher = "Steam",
                InstallDate = m.Updated,
                InstallLocation = FsUtil.NormPath(m.InstallDir),
                UninstallString = "steam://uninstall/" + m.AppId,
                Source = "Steam · " + Path.GetFileName(m.AcfPath),
                SteamAppId = m.AppId,
                SizeBytes = m.SizeOnDisk,
                SizeFromRegistry = m.SizeOnDisk > 0,
            });
        }
    }

    private static void AddEpic(List<InstalledApp> apps)
    {
        foreach (var file in FsUtil.SafeFiles(Launchers.EpicManifestDir, "*.item"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                string Get(string prop) =>
                    root.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var name = Get("DisplayName");
                var location = CleanLocation(Get("InstallLocation"));
                if (name.Length == 0 || location.Length == 0) continue;

                var existing = apps.FirstOrDefault(a => FsUtil.SamePath(a.InstallLocation, location));
                if (existing != null)
                {
                    existing.EpicManifest = file;
                    continue;
                }

                long size = 0;
                if (root.TryGetProperty("InstallSize", out var s) && s.ValueKind == JsonValueKind.Number) s.TryGetInt64(out size);
                DateTime? date = null;
                try { if (Directory.Exists(location)) date = Directory.GetCreationTime(location); } catch { }

                apps.Add(new InstalledApp
                {
                    Name = name,
                    Publisher = "Epic Games Store",
                    Version = Get("AppVersionString"),
                    InstallDate = date,
                    InstallLocation = location,
                    Source = "Epic Games · манифест " + Path.GetFileName(file),
                    EpicManifest = file,
                    SizeBytes = size,
                    SizeFromRegistry = size > 0,
                });
            }
            catch
            {
                // битый манифест
            }
        }
    }

    /// <summary>Папки, которых нет в реестре: портативные программы, игры без записи, остатки старых установок.</summary>
    private static void AddFolders(List<InstalledApp> apps, CancellationToken ct)
    {
        var known = new List<string>();
        foreach (var a in apps)
        {
            if (a.InstallLocation.Length > 3) known.Add(FsUtil.NormPath(a.InstallLocation));
            foreach (var raw in new[] { a.DisplayIcon, a.UninstallString })
            {
                var exe = ExtractExePath(raw);
                var dir = exe != null ? Path.GetDirectoryName(exe) : null;
                if (dir != null && dir.Length > 3) known.Add(FsUtil.NormPath(dir));
            }
        }

        bool IsKnown(string dir) => known.Any(k =>
            k.Equals(dir, StringComparison.OrdinalIgnoreCase) || SafetyGuard.IsUnder(k, dir) || SafetyGuard.IsUnder(dir, k));

        // MSI и часть инсталляторов не пишут путь (Node.js, Chrome, Python) — сверяем ещё по названию и издателю
        var regNames = apps.Where(a => !a.IsStoreApp)
            .SelectMany(a => new[] { Names.Norm(a.Name), Names.Norm(a.Publisher) })
            .Where(n => n.Length > 0)
            .Distinct()
            .ToList();
        bool NameRegistered(string? name)
        {
            var n = Names.Norm(name);
            if (n.Length < 4 || Names.Generic.Contains(n)) return false;
            return regNames.Any(r => r.Contains(n, StringComparison.Ordinal));
        }

        var candidates = new List<(string Dir, string Source, bool NeedExe)>();
        void Collect(string root, string source, bool needExe = false)
        {
            foreach (var d in FsUtil.SafeDirs(root))
            {
                if (SkipFolderNames.Contains(Path.GetFileName(d))) continue;
                candidates.Add((FsUtil.NormPath(d), source, needExe));
            }
        }

        Collect(Sys.ProgramFiles, "Папка · Program Files");
        if (!Sys.ProgramFilesX86.Equals(Sys.ProgramFiles, StringComparison.OrdinalIgnoreCase))
            Collect(Sys.ProgramFilesX86, "Папка · Program Files (x86)");
        foreach (var profile in Sys.Profiles())
            Collect(Path.Combine(profile, "AppData", "Local", "Programs"), "Папка · AppData\\Local\\Programs");
        foreach (var container in Launchers.ContainerDirs())
            Collect(container, "Папка · игровая библиотека " + container);

        // Другие диски: после переустановки Windows программы там остаются, а записи в реестре — нет
        var systemRoot = Path.GetPathRoot(Sys.WinDir) ?? "C:\\";
        foreach (var root in Launchers.FixedDriveRoots())
        {
            if (root.Equals(systemRoot, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var pf in new[] { "Program Files", "Program Files (x86)" })
                Collect(Path.Combine(root, pf), "Папка · " + Path.Combine(root, pf), needExe: true);
            foreach (var d in FsUtil.SafeDirs(root))
            {
                var name = Path.GetFileName(d);
                if (SkipRootNames.Contains(name) || name.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase)) continue;
                if (!ContainerName.IsMatch(name) || FsUtil.IsReparse(d)) continue;
                Collect(d, "Папка · " + FsUtil.NormPath(d), needExe: true);
            }
        }

        foreach (var (dir, source, needExe) in candidates.DistinctBy(c => c.Dir, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (IsKnown(dir)) continue;
            if (SafetyGuard.Check(dir, out _) == GuardVerdict.Blocked) continue;
            if (FsUtil.IsReparse(dir) || !FsUtil.HasAnyEntries(dir)) continue;

            var exes = FindExes(dir);
            if (needExe && exes.Count == 0) continue;
            var main = PickMainExe(dir, exes);
            var uninstaller = exes.FirstOrDefault(x => x.Depth == 0 && UninstallerExe.IsMatch(Path.GetFileName(x.Path))).Path;

            string product = "", version = "", company = "";
            if (main != null)
            {
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(main);
                    product = (vi.ProductName ?? "").Trim();
                    version = (vi.ProductVersion ?? "").Trim();
                    company = (vi.CompanyName ?? "").Trim();
                }
                catch
                {
                    // нет ресурсов версии
                }
            }
            var folderName = Path.GetFileName(dir);
            if (NameRegistered(folderName) || NameRegistered(product)) continue;

            DateTime? date = null;
            try { date = Directory.GetCreationTime(dir); } catch { }

            bool goodProduct = product.Length >= 3 && !Names.Generic.Contains(Names.Norm(product)) && !Names.LooksLikeVersion(product);
            apps.Add(new InstalledApp
            {
                Name = goodProduct ? product : folderName,
                Publisher = company,
                Version = version,
                InstallDate = date,
                InstallLocation = dir,
                DisplayIcon = main ?? "",
                UninstallString = uninstaller != null ? "\"" + uninstaller + "\"" : "",
                Source = source + " (без записи в реестре)",
                IsOrphan = true,
            });
            known.Add(dir);
        }
    }

    private static List<(string Path, long Size, int Depth)> FindExes(string folder, int maxDepth = 2, int limit = 300)
    {
        var found = new List<(string, long, int)>();
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((folder, 0));
        while (stack.Count > 0 && found.Count < limit)
        {
            var (d, depth) = stack.Pop();
            foreach (var f in FsUtil.SafeFiles(d, "*.exe"))
                found.Add((f, FsUtil.FileSize(f), depth));
            if (depth < maxDepth)
                foreach (var sub in FsUtil.SafeDirs(d))
                    if (!FsUtil.IsReparse(sub)) stack.Push((sub, depth + 1));
        }
        return found;
    }

    /// <summary>Главный exe: совпадает с именем папки или её аббревиатурой (Ultimate Vocal Remover → UVR.exe),
    /// иначе самый крупный не служебный exe ближе к корню.</summary>
    private static string? PickMainExe(string folder, List<(string Path, long Size, int Depth)> exes)
    {
        if (exes.Count == 0) return null;
        var baseName = Path.GetFileName(folder);
        var fname = Names.Norm(baseName);
        var words = Regex.Matches(baseName, @"[\p{L}\d]+").Select(m => m.Value).ToList();
        var acronym = words.Count >= 2 ? string.Concat(words.Select(w => char.ToLowerInvariant(w[0]))) : "";
        var cands = exes.Where(x => !UninstallerExe.IsMatch(Path.GetFileName(x.Path))).ToList();
        if (cands.Count == 0) return null;

        var match = cands
            .Select(x => (x, stem: Names.Norm(Path.GetFileNameWithoutExtension(x.Path))))
            .Where(t => t.stem.Length > 0 && fname.Length > 0 &&
                        (t.stem == fname || t.stem == acronym || (t.stem.Length >= 4 && fname.Contains(t.stem)) ||
                         (fname.Length >= 4 && t.stem.Contains(fname))))
            .OrderBy(t => t.x.Depth).ThenBy(t => t.stem.Length != fname.Length).ThenByDescending(t => t.x.Size)
            .Select(t => t.x.Path)
            .FirstOrDefault();
        if (match != null) return match;

        var good = cands.Where(x => !HelperExe.IsMatch(Path.GetFileName(x.Path))).ToList();
        if (good.Count == 0) good = cands;
        return good.OrderBy(x => x.Depth).ThenByDescending(x => x.Size).First().Path;
    }
}
