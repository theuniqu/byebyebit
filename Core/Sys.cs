using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace ByeByeBit.Core;

/// <summary>Системные пути, профили пользователей, запуск служебных утилит.</summary>
public static class Sys
{
    public static string WinDir { get; } = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static string ProgramData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static string ProgramFiles { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static string ProgramFilesX86 { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public static string CurrentProfile { get; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string UsersRoot { get; } = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\Users";
    public static string PublicProfile { get; } = Path.Combine(UsersRoot, "Public");
    public static string? CurrentSid { get; } = SafeCurrentSid();

    private static string? SafeCurrentSid()
    {
        try { return WindowsIdentity.GetCurrent().User?.Value; }
        catch { return null; }
    }

    public static bool IsAdmin()
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    /// <summary>Папки всех профилей пользователей (из ProfileList) + текущий профиль.</summary>
    public static List<string> Profiles()
    {
        var list = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            if (key != null)
            {
                foreach (var sid in key.GetSubKeyNames())
                {
                    if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal)) continue;
                    using var sub = key.OpenSubKey(sid);
                    if (sub?.GetValue("ProfileImagePath") is string p)
                    {
                        p = Environment.ExpandEnvironmentVariables(p);
                        if (Directory.Exists(p)) list.Add(FsUtil.NormPath(p));
                    }
                }
            }
        }
        catch
        {
            // нет доступа — хватит текущего профиля
        }
        list.Add(FsUtil.NormPath(CurrentProfile));
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>SID пользователей, чьи кусты реестра загружены в HKEY_USERS.</summary>
    public static List<string> LoadedUserSids()
    {
        try
        {
            return Registry.Users.GetSubKeyNames()
                .Where(n => n.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !n.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    public static string HiveDisplay(RegistryHive hive, string subKey)
    {
        switch (hive)
        {
            case RegistryHive.LocalMachine:
                return @"HKLM\" + subKey;
            case RegistryHive.CurrentUser:
                return @"HKCU\" + subKey;
            case RegistryHive.Users:
                if (CurrentSid != null && subKey.StartsWith(CurrentSid + "\\", StringComparison.OrdinalIgnoreCase))
                    return @"HKCU\" + subKey[(CurrentSid.Length + 1)..];
                return @"HKU\" + subKey;
            default:
                return hive + "\\" + subKey;
        }
    }

    public static string HiveForRegExe(RegistryHive hive) => hive switch
    {
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.CurrentUser => "HKCU",
        RegistryHive.Users => "HKU",
        RegistryHive.ClassesRoot => "HKCR",
        _ => "HKLM",
    };

    /// <summary>Запуск консольной утилиты Windows (sc, schtasks, reg) без окна, с ожиданием.</summary>
    public static (int Code, string Output) Run(string file, string args, int timeoutMs = 60000)
    {
        Encoding oem;
        try { oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch { oem = Encoding.UTF8; }

        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = oem,
            StandardErrorEncoding = oem,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить " + file);
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, "превышено время ожидания");
        }
        p.WaitForExit();
        return (p.ExitCode, (stdout.Result + "\n" + stderr.Result).Trim());
    }
}

public static class FsUtil
{
    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    public static string NormPath(string path)
    {
        try
        {
            var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim());
            p = Path.GetFullPath(p);
            return p.Length > 3 ? p.TrimEnd('\\') : p;
        }
        catch
        {
            return path.Trim();
        }
    }

    public static long DirSize(string dir, CancellationToken ct = default)
    {
        long total = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Recursive))
            {
                if (ct.IsCancellationRequested) break;
                try { total += f.Length; } catch { }
            }
        }
        catch
        {
            // недоступно — считаем, что сколько насчитали
        }
        return total;
    }

    public static long FileSize(string file)
    {
        try { return new FileInfo(file).Length; }
        catch { return 0; }
    }

    public static string[] SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }

    public static string[] SafeFiles(string dir, string pattern = "*")
    {
        try { return Directory.GetFiles(dir, pattern); }
        catch { return Array.Empty<string>(); }
    }

    public static bool IsReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    public static bool HasAnyEntries(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return false; }
    }

    public static IEnumerable<FileSystemInfo> WalkAll(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Recursive); }
        catch { return Array.Empty<FileSystemInfo>(); }
    }

    public static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(NormPath(a), NormPath(b), StringComparison.OrdinalIgnoreCase);
}
