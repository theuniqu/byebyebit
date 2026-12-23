using ByeByeBit.Models;
using Microsoft.Win32;

namespace ByeByeBit.Core;

public sealed class ItemOutcome
{
    public required LeftoverItem Item { get; init; }
    public long Freed { get; set; }
    public List<string> FailedPaths { get; } = new();
    public string? Error { get; set; }
    public bool Blocked { get; set; }
    public bool ScheduledOnReboot { get; set; }
    public bool SkippedByUser { get; set; }
    public string? Note { get; set; }
    public List<LockingProcess> Lockers { get; set; } = new();

    public bool Success => !Blocked && Error == null && FailedPaths.Count == 0;

    public void Fail(string path, Exception ex)
    {
        if (!FailedPaths.Contains(path, StringComparer.OrdinalIgnoreCase)) FailedPaths.Add(path);
        Error = ex.Message;
    }
}

/// <summary>
/// Реальное удаление выбранных пунктов. Перед каждым пунктом — повторная проверка SafetyGuard.
/// Пункты без галочки (в т. ч. сохранения внутри удаляемых папок) гарантированно пропускаются.
/// </summary>
public sealed class CleanupEngine
{
    private readonly HashSet<string> _skip = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _skipAncestors = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _backupDir;
    private int _backupCounter;

    public CleanupEngine(IEnumerable<LeftoverItem> allItems)
    {
        foreach (var item in allItems.Where(i => !i.IsChecked && i.IsFileSystem))
        {
            var paths = item.Kind == LeftoverKind.FileGroup ? item.Files : new List<string> { item.Path };
            foreach (var raw in paths)
            {
                var p = FsUtil.NormPath(raw);
                _skip.Add(p);
                var parent = Path.GetDirectoryName(p);
                while (!string.IsNullOrEmpty(parent) && _skipAncestors.Add(parent))
                    parent = Path.GetDirectoryName(parent);
            }
        }
        _backupDir = Path.Combine(AppSettings.DataDir, "RegistryBackups", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
    }

    public string BackupDir => _backupDir;

    public bool CheckGuard(LeftoverItem item, out string reason)
    {
        reason = "";
        switch (item.Kind)
        {
            case LeftoverKind.RegistryKey:
                return SafetyGuard.CheckRegistryKey(item.Hive, item.SubKey, out reason) == GuardVerdict.Allowed;
            case LeftoverKind.RegistryValue:
                return SafetyGuard.CheckRegistryValue(item.Hive, item.SubKey, item.ValueName, out reason) == GuardVerdict.Allowed;
            case LeftoverKind.Service:
                if (SafetyGuard.IsCriticalService(item.ServiceName))
                {
                    reason = "критичная служба Windows";
                    return false;
                }
                return true;
            case LeftoverKind.ScheduledTask:
                if (item.TaskPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "системная задача Windows";
                    return false;
                }
                return true;
            case LeftoverKind.FileGroup:
                if (SafetyGuard.Check(item.Path, out reason) == GuardVerdict.Blocked) return false;
                foreach (var f in item.Files)
                    if (SafetyGuard.Check(f, out reason) == GuardVerdict.Blocked) return false;
                return true;
            default:
                return SafetyGuard.Check(item.Path, out reason) == GuardVerdict.Allowed;
        }
    }

    public ItemOutcome Execute(LeftoverItem item, IProgress<string>? progress)
    {
        var outcome = new ItemOutcome { Item = item };
        if (!CheckGuard(item, out var reason))
        {
            outcome.Blocked = true;
            outcome.Error = reason;
            return outcome;
        }

        progress?.Report("Сношу: " + Fmt.Shorten(item.Display, 100));
        try
        {
            switch (item.Kind)
            {
                case LeftoverKind.Folder:
                    DeleteTree(FsUtil.NormPath(item.Path), outcome);
                    break;
                case LeftoverKind.FolderContents:
                    var dir = FsUtil.NormPath(item.Path);
                    foreach (var f in FsUtil.SafeFiles(dir)) DeleteFile(f, outcome);
                    foreach (var d in FsUtil.SafeDirs(dir)) DeleteTree(d, outcome);
                    break;
                case LeftoverKind.File:
                case LeftoverKind.Shortcut:
                    DeleteFile(item.Path, outcome);
                    break;
                case LeftoverKind.FileGroup:
                    foreach (var f in item.Files)
                        if (!_skip.Contains(FsUtil.NormPath(f))) DeleteFile(f, outcome);
                    break;
                case LeftoverKind.RegistryKey:
                    DeleteRegistryKey(item, outcome);
                    break;
                case LeftoverKind.RegistryValue:
                    DeleteRegistryValue(item, outcome);
                    break;
                case LeftoverKind.Service:
                    DeleteService(item, outcome);
                    break;
                case LeftoverKind.ScheduledTask:
                    DeleteTask(item, outcome);
                    break;
            }
        }
        catch (Exception ex)
        {
            outcome.Error = ex.Message;
        }
        return outcome;
    }

    // ───────────── файлы ─────────────

    private void DeleteFile(string file, ItemOutcome outcome)
    {
        var path = FsUtil.NormPath(file);
        if (_skip.Contains(path)) return;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return;
            long length = fi.Length;
            if ((fi.Attributes & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden)) != 0)
                fi.Attributes = FileAttributes.Normal;
            fi.Delete();
            outcome.Freed += length;
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            outcome.Fail(path, ex);
        }
    }

    private void DeleteTree(string dir, ItemOutcome outcome)
    {
        if (_skip.Contains(dir)) return;

        if (FsUtil.IsReparse(dir))
        {
            try { Directory.Delete(dir, false); }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { outcome.Fail(dir, ex); }
            return;
        }

        string[] files, dirs;
        try
        {
            files = Directory.GetFiles(dir);
            dirs = Directory.GetDirectories(dir);
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            outcome.Fail(dir, ex);
            return;
        }

        foreach (var f in files) DeleteFile(f, outcome);
        foreach (var d in dirs) DeleteTree(FsUtil.NormPath(d), outcome);

        if (_skipAncestors.Contains(dir)) return; // внутри остаются защищённые/снятые пункты — папку не трогаем

        try
        {
            var di = new DirectoryInfo(dir);
            if (!di.Exists) return;
            if ((di.Attributes & FileAttributes.ReadOnly) != 0) di.Attributes &= ~FileAttributes.ReadOnly;
            di.Delete(false);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            outcome.Fail(dir, ex);
        }
    }

    /// <summary>Не удалось сейчас — пометить на удаление при следующей загрузке Windows.</summary>
    public void ScheduleOnReboot(ItemOutcome outcome)
    {
        var targets = new List<string>();
        var item = outcome.Item;
        if (item.Kind == LeftoverKind.Folder && Directory.Exists(item.Path))
        {
            var root = FsUtil.NormPath(item.Path);
            var entries = FsUtil.WalkAll(root).Select(e => FsUtil.NormPath(e.FullName)).Where(p => !_skip.Contains(p)).ToList();
            targets.AddRange(entries.Where(File.Exists));
            targets.AddRange(entries.Where(Directory.Exists).Where(d => !_skipAncestors.Contains(d)).OrderByDescending(d => d.Length));
            if (!_skipAncestors.Contains(root)) targets.Add(root);
        }
        else
        {
            targets.AddRange(outcome.FailedPaths.Where(File.Exists));
            targets.AddRange(outcome.FailedPaths.Where(Directory.Exists).OrderByDescending(d => d.Length));
        }

        int ok = 0;
        foreach (var t in targets.Distinct(StringComparer.OrdinalIgnoreCase))
            if (Native.MoveFileEx(t, null, Native.MOVEFILE_DELAY_UNTIL_REBOOT)) ok++;

        outcome.ScheduledOnReboot = ok > 0;
        outcome.Note = $"запланировано удаление при перезагрузке: {ok} из {targets.Count}";
    }

    // ───────────── реестр ─────────────

    private string Backup(RegistryHive hive, string subKey)
    {
        try
        {
            Directory.CreateDirectory(_backupDir);
            int n = Interlocked.Increment(ref _backupCounter);
            var leaf = subKey.Contains('\\') ? subKey[(subKey.LastIndexOf('\\') + 1)..] : subKey;
            var file = Path.Combine(_backupDir, $"{n:000}_{Fmt.SafeFileName(leaf, 50)}.reg");
            var (code, output) = Sys.Run("reg.exe", $"export \"{Sys.HiveForRegExe(hive)}\\{subKey}\" \"{file}\" /y /reg:64", 30000);
            return code == 0 ? "резервная копия: " + file : "резервную копию сделать не удалось: " + output;
        }
        catch (Exception ex)
        {
            return "резервную копию сделать не удалось: " + ex.Message;
        }
    }

    private void DeleteRegistryKey(LeftoverItem item, ItemOutcome outcome)
    {
        using var root = RegistryKey.OpenBaseKey(item.Hive, RegistryView.Registry64);
        using (var probe = root.OpenSubKey(item.SubKey))
        {
            if (probe == null)
            {
                outcome.Note = "ключа уже нет (убрал деинсталлятор)";
                return;
            }
        }

        outcome.Note = Backup(item.Hive, item.SubKey);
        if (item.SubKey.LastIndexOf('\\') <= 0) throw new InvalidOperationException("ключ верхнего уровня не удаляю");

        // RegDeleteTree открывает только сам удаляемый ключ. .NET DeleteSubKeyTree требует
        // записи в родителя (HKLM\SOFTWARE), а её на части систем нет даже у администратора.
        var hive = PredefinedHandle(item.Hive);
        int rc = RegDeleteTreeW(hive, item.SubKey);
        if (rc != 0 && rc != ErrorFileNotFound)
            throw new System.ComponentModel.Win32Exception(rc);
        rc = RegDeleteKeyExW(hive, item.SubKey, KeyWow6464Key, 0);
        if (rc != 0 && rc != ErrorFileNotFound)
            throw new System.ComponentModel.Win32Exception(rc);
    }

    private const int ErrorFileNotFound = 2;
    private const int KeyWow6464Key = 0x0100;

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegDeleteTreeW(IntPtr hKey, string lpSubKey);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegDeleteKeyExW(IntPtr hKey, string lpSubKey, int samDesired, int reserved);

    private static IntPtr PredefinedHandle(RegistryHive hive) => hive switch
    {
        RegistryHive.LocalMachine => new IntPtr(unchecked((int)0x80000002)),
        RegistryHive.CurrentUser => new IntPtr(unchecked((int)0x80000001)),
        RegistryHive.Users => new IntPtr(unchecked((int)0x80000003)),
        _ => throw new InvalidOperationException("этот куст реестра не удаляю"),
    };

    private void DeleteRegistryValue(LeftoverItem item, ItemOutcome outcome)
    {
        using var root = RegistryKey.OpenBaseKey(item.Hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(item.SubKey, writable: true);
        if (key == null || item.ValueName == null || key.GetValue(item.ValueName) == null)
        {
            outcome.Note = "значения уже нет";
            return;
        }
        outcome.Note = Backup(item.Hive, item.SubKey);
        key.DeleteValue(item.ValueName, throwOnMissingValue: false);
    }

    // ───────────── службы и задачи ─────────────

    private void DeleteService(LeftoverItem item, ItemOutcome outcome)
    {
        var backup = Backup(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\" + item.ServiceName);
        Sys.Run("sc.exe", $"stop \"{item.ServiceName}\"", 30000);
        Thread.Sleep(1500);
        var (code, output) = Sys.Run("sc.exe", $"delete \"{item.ServiceName}\"", 30000);
        switch (code)
        {
            case 0:
                outcome.Note = backup;
                break;
            case 1060:
                outcome.Note = "службы уже нет";
                break;
            case 1072:
                outcome.Note = "служба помечена на удаление — исчезнет после перезагрузки; " + backup;
                break;
            default:
                outcome.Error = $"sc delete вернул код {code}: {output}";
                break;
        }
    }

    private static void DeleteTask(LeftoverItem item, ItemOutcome outcome)
    {
        var (code, output) = Sys.Run("schtasks.exe", $"/Delete /TN \"{item.TaskPath}\" /F", 30000);
        if (code != 0)
        {
            var file = Path.Combine(Sys.WinDir, "System32", "Tasks") + item.TaskPath;
            if (File.Exists(file)) outcome.Error = $"schtasks вернул код {code}: {output}";
            else outcome.Note = "задачи уже нет";
        }
    }
}
