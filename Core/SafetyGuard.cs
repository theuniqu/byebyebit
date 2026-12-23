using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ByeByeBit.Core;

public enum GuardVerdict
{
    /// <summary>Можно удалять целиком.</summary>
    Allowed,
    /// <summary>Трогать нельзя ни при каких условиях.</summary>
    Blocked,
    /// <summary>Сам объект можно чистить, но внутри лежит защищённая папка — разбирать поштучно.</summary>
    ContainsProtected,
}

/// <summary>
/// Жёстко зашитая защита системы. Любой путь и любой ключ реестра проходят через неё
/// и при сканировании, и ещё раз прямо перед удалением.
/// </summary>
public static class SafetyGuard
{
    private static readonly object Sync = new();
    private static readonly HashSet<string> ExactProtected = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> StartMenuZones = new();
    private static readonly string WinDir = FsUtil.NormPath(Sys.WinDir);
    private static readonly string WinTemp = FsUtil.NormPath(Path.Combine(Sys.WinDir, "Temp"));
    private static readonly string OwnDir = FsUtil.NormPath(AppContext.BaseDirectory);

    /// <summary>Сегменты пути, при встрече которых путь считается системным.</summary>
    private static readonly HashSet<string> BlockedSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "system32", "syswow64", "sysnative", "winsxs", "drivers", "driverstore", "windowsapps", "modifiablewindowsapps",
        "internet explorer", "reference assemblies", "msbuild", "package cache", "uninstall information",
        "windowspowershell", "$recycle.bin", "system volume information", "windows", "windows defender",
        "windows defender advanced threat protection", "windows nt", "windows mail", "windows media player",
        "windows photo viewer", "windows sidebar", "windows kits", "windows security", "windows portable devices",
        "windows multimedia platform", "windows journal", "windows sdk", "windowsupdate", "dotnet",
        "common files\\microsoft shared",
    };

    private static readonly string[] BlockedSegmentPrefixes = { "microsoft" };

    /// <summary>Вторые уровни SOFTWARE, которые не трогаем никогда.</summary>
    private static readonly HashSet<string> RegistryBlockedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Classes", "Policies", "WOW6432Node", "Windows", "Clients", "RegisteredApplications",
        "Khronos", "ODBC", "Partner", "DefaultUserEnvironment", "Intel", "Realtek", "NVIDIA Corporation",
        "AMD", "ATI Technologies", "Wow6432Node", "Win32Assemblies", "CBSTEST", "Setup",
    };

    private static readonly Regex RegistryAllowedSpecial = new(
        @"^SOFTWARE\\(WOW6432Node\\)?Microsoft\\Windows\\CurrentVersion\\(Uninstall|App Paths)\\[^\\]+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex RegistryRunKey = new(
        @"^SOFTWARE\\(WOW6432Node\\)?Microsoft\\Windows\\CurrentVersion\\Run(Once)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> CriticalServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "wuauserv", "bits", "cryptsvc", "trustedinstaller", "winmgmt", "rpcss", "rpceptmapper", "dcomlaunch", "eventlog",
        "lsm", "samss", "schedule", "plugplay", "power", "profsvc", "themes", "audiosrv", "audioendpointbuilder", "dhcp",
        "dnscache", "nsi", "lanmanworkstation", "lanmanserver", "mpssvc", "bfe", "windefend", "wscsvc", "sense",
        "spooler", "w32time", "termservice", "netlogon", "gpsvc", "seclogon", "appinfo", "usermanager",
        "coremessagingregistrar", "systemeventsbroker", "brokerinfrastructure", "msiserver", "vss", "sppsvc",
        "wsearch", "fontcache", "eventsystem", "sens", "tcpip", "afd", "ndis", "netbt", "disk", "volmgr", "ntfs",
        "acpi", "pci", "storahci", "stornvme", "usbhub3", "usbxhci", "hidusb", "kbdclass", "mouclass", "nvlddmkm",
        "amdkmdag", "amdkmdap", "igfx", "igfxn", "wdfilter", "wdboot", "wdnisdrv", "wdnissvc", "mpsdrv",
        "keyiso", "vaultsvc", "wlansvc", "wcmsvc", "netprofm", "nlasvc", "lmhosts", "iphlpsvc", "staterepository",
        "appxsvc", "clipsvc", "licensemanager", "tokenbroker", "wpnservice", "cdpsvc", "dps", "wdiservicehost",
    };

    private static readonly HashSet<string> CriticalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "memory compression", "secure system", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "lsaiso", "svchost", "fontdrvhost", "dwm", "audiodg", "spoolsv", "msmpeng",
        "securityhealthservice", "sihost", "ctfmon", "taskhostw", "runtimebroker", "searchindexer", "wudfhost",
        "conhost", "dllhost", "trustedinstaller", "tiworker",
    };

    static SafetyGuard()
    {
        void Protect(params string[] parts)
        {
            try
            {
                var p = FsUtil.NormPath(Path.Combine(parts));
                if (p.Length > 0) ExactProtected.Add(p);
            }
            catch
            {
                // некорректный путь — пропуск
            }
        }

        foreach (var root in Launchers.FixedDriveRoots())
        {
            Protect(root);
            foreach (var name in new[] { "Boot", "Recovery", "EFI", "$Recycle.Bin", "System Volume Information", "Config.Msi",
                         "MSOCache", "PerfLogs", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Windows",
                         "Games", "XboxGames", "Riot Games", "Epic Games", "GOG Games", "SteamLibrary" })
                Protect(root, name);
        }

        Protect(Sys.WinDir);
        Protect(Sys.ProgramFiles);
        Protect(Sys.ProgramFilesX86);
        Protect(Sys.ProgramFiles, "Common Files");
        Protect(Sys.ProgramFilesX86, "Common Files");
        Protect(Sys.ProgramData);
        Protect(Sys.UsersRoot);
        Protect(Sys.PublicProfile);
        Protect(Sys.PublicProfile, "Desktop");
        Protect(Sys.PublicProfile, "Documents");
        Protect(Sys.UsersRoot, "Default");
        Protect(Sys.UsersRoot, "Default User");
        Protect(Sys.UsersRoot, "All Users");
        Protect(Sys.ProgramData, "Microsoft");
        Protect(Sys.ProgramData, "Package Cache");
        Protect(Sys.ProgramData, "Packages");
        Protect(Sys.ProgramData, "Microsoft", "Windows", "Start Menu");
        Protect(Sys.ProgramData, "Microsoft", "Windows", "Start Menu", "Programs");
        Protect(Sys.ProgramData, "Microsoft", "Windows", "Start Menu", "Programs", "Startup");

        StartMenuZones.Add(FsUtil.NormPath(Path.Combine(Sys.ProgramData, "Microsoft", "Windows", "Start Menu", "Programs")));

        foreach (var profile in Sys.Profiles())
        {
            Protect(profile);
            foreach (var sub in new[]
                     {
                         "AppData", @"AppData\Local", @"AppData\Roaming", @"AppData\LocalLow", @"AppData\Local\Temp",
                         @"AppData\Local\Programs", @"AppData\Local\Packages", @"AppData\Local\CrashDumps",
                         "Documents", @"Documents\My Games", "Desktop", "Downloads", "Pictures", "Music", "Videos",
                         "Saved Games", "OneDrive", "Favorites", "Links", "Contacts", "Searches", "3D Objects",
                         @"AppData\Roaming\Microsoft\Windows\Start Menu",
                         @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs",
                         @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup",
                     })
                Protect(profile, sub);
            StartMenuZones.Add(FsUtil.NormPath(Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs")));
        }

        foreach (var special in new[]
                 {
                     Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop,
                     Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonDocuments,
                     Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu,
                     Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
                 })
        {
            var p = Environment.GetFolderPath(special);
            if (!string.IsNullOrEmpty(p)) Protect(p);
        }

        // Библиотеки игр: сами контейнеры не удаляем никогда (внутри — другие игры)
        foreach (var lib in Launchers.SteamLibraries)
        {
            Protect(lib, "steamapps");
            Protect(lib, "steamapps", "common");
            Protect(lib, "steamapps", "workshop");
            Protect(lib, "steamapps", "workshop", "content");
            Protect(lib, "steamapps", "shadercache");
            Protect(lib, "steamapps", "compatdata");
            Protect(lib, "steamapps", "downloading");
            Protect(lib, "steamapps", "temp");
        }
        if (Launchers.SteamPath != null) Protect(Launchers.SteamPath, "userdata");
        foreach (var container in Launchers.ContainerDirs()) Protect(container);
        Protect(Launchers.EpicManifestDir);
    }

    /// <summary>Лежит ли path строго внутри root (не равен ему).</summary>
    public static bool IsUnder(string path, string root)
    {
        if (root.Length == 0 || path.Length <= root.Length) return false;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        return root.EndsWith('\\') || path[root.Length] == '\\';
    }

    public static bool IsSystemPath(string path) =>
        string.Equals(FsUtil.NormPath(path), WinDir, StringComparison.OrdinalIgnoreCase) || IsUnder(FsUtil.NormPath(path), WinDir);

    /// <summary>Проверка пути файловой системы.</summary>
    public static GuardVerdict Check(string path, out string reason)
    {
        string full;
        try
        {
            full = FsUtil.NormPath(path);
        }
        catch
        {
            reason = "некорректный путь";
            return GuardVerdict.Blocked;
        }

        if (full.Length <= 3 || !Path.IsPathFullyQualified(full))
        {
            reason = "корень диска";
            return GuardVerdict.Blocked;
        }
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            reason = "сетевой путь — не трогаю";
            return GuardVerdict.Blocked;
        }

        lock (Sync)
        {
            if (ExactProtected.Contains(full))
            {
                reason = "системная, пользовательская или библиотечная корневая папка";
                return GuardVerdict.Blocked;
            }
        }

        if (string.Equals(full, OwnDir, StringComparison.OrdinalIgnoreCase) || IsUnder(full, OwnDir) || IsUnder(OwnDir, full))
        {
            reason = "здесь живёт сам ByeByeBit";
            return GuardVerdict.Blocked;
        }

        if (string.Equals(full, WinDir, StringComparison.OrdinalIgnoreCase) || IsUnder(full, WinDir))
        {
            if (!IsUnder(full, WinTemp))
            {
                reason = "папка Windows";
                return GuardVerdict.Blocked;
            }
        }
        else
        {
            bool inStartMenu = StartMenuZones.Any(z => IsUnder(full, z));
            if (!inStartMenu)
            {
                var tail = full.Length > 3 ? full[3..] : "";
                foreach (var seg in tail.Split('\\', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (BlockedSegments.Contains(seg) || BlockedSegmentPrefixes.Any(p => seg.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    {
                        reason = $"защищённая системная папка «{seg}»";
                        return GuardVerdict.Blocked;
                    }
                }
            }
        }

        lock (Sync)
        {
            if (ExactProtected.Any(p => IsUnder(p, full)))
            {
                reason = "внутри лежит защищённая папка — разбираю по частям";
                return GuardVerdict.ContainsProtected;
            }
        }

        reason = "";
        return GuardVerdict.Allowed;
    }

    /// <summary>Проверка ключа реестра (hive + путь без имени куста).</summary>
    public static GuardVerdict CheckRegistryKey(RegistryHive hive, string subKey, out string reason)
    {
        var rel = subKey.Trim('\\');
        if (hive is RegistryHive.ClassesRoot or RegistryHive.CurrentConfig or RegistryHive.PerformanceData)
        {
            reason = "куст реестра под защитой целиком";
            return GuardVerdict.Blocked;
        }
        if (hive == RegistryHive.Users)
        {
            int i = rel.IndexOf('\\');
            if (i < 0)
            {
                reason = "корень профиля пользователя в реестре";
                return GuardVerdict.Blocked;
            }
            var sid = rel[..i];
            if (sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase) || !sid.StartsWith("S-1-5-21-", StringComparison.Ordinal))
            {
                reason = "служебный куст пользователя";
                return GuardVerdict.Blocked;
            }
            rel = rel[(i + 1)..];
        }

        if (RegistryAllowedSpecial.IsMatch(rel))
        {
            reason = "";
            return GuardVerdict.Allowed;
        }

        var parts = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase))
        {
            reason = "вне ветки SOFTWARE (SYSTEM, HARDWARE, SAM, SECURITY и т. п.)";
            return GuardVerdict.Blocked;
        }
        int start = parts.Length > 1 && parts[1].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        if (parts.Length <= start)
        {
            reason = "корень ветки SOFTWARE";
            return GuardVerdict.Blocked;
        }
        for (int i = start; i < parts.Length; i++)
        {
            var part = parts[i];
            if (RegistryBlockedNames.Contains(part) || part.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                reason = $"защищённая ветка реестра «{part}»";
                return GuardVerdict.Blocked;
            }
        }
        reason = "";
        return GuardVerdict.Allowed;
    }

    public static GuardVerdict CheckRegistryValue(RegistryHive hive, string subKey, string? valueName, out string reason)
    {
        if (string.IsNullOrEmpty(valueName))
        {
            reason = "значение по умолчанию не удаляю";
            return GuardVerdict.Blocked;
        }
        var rel = subKey.Trim('\\');
        if (hive == RegistryHive.Users)
        {
            int i = rel.IndexOf('\\');
            rel = i < 0 ? "" : rel[(i + 1)..];
        }
        if (RegistryRunKey.IsMatch(rel))
        {
            reason = "";
            return GuardVerdict.Allowed;
        }
        return CheckRegistryKey(hive, subKey, out reason);
    }

    public static bool IsCriticalService(string name) => CriticalServices.Contains(name);

    public static bool IsCriticalProcess(string name)
    {
        var n = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return CriticalProcesses.Contains(n);
    }
}
