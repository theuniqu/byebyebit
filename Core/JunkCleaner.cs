using System.ComponentModel;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ByeByeBit.Core;

/// <summary>Что за категория мусора и как её убирать.</summary>
public enum JunkKind
{
    Files,
    WindowsUpdate,
    DeliveryOptimization,
    RecycleBin,
    ComponentStore,
}

/// <summary>Категория системного мусора: только кэши, временные файлы, отчёты и журналы.
/// Документы, программы, игры и их настройки сюда не попадают.</summary>
public sealed class JunkCategory : INotifyPropertyChanged
{
    private bool _isChecked;
    private long? _sizeBytes;
    private int _files;
    private string _state = "";

    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Details { get; init; } = "";
    public string Warning { get; init; } = "";
    public bool HasWarning => Warning.Length > 0;
    public JunkKind Kind { get; init; }
    public List<string> Roots { get; init; } = new();
    public List<string> Files { get; init; } = new();
    public double MinAgeHours { get; init; }
    public string[]? Patterns { get; init; }
    public bool SkipFreshMei { get; init; }

    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked != value) { _isChecked = value; OnChanged(); } }
    }

    public long? SizeBytes
    {
        get => _sizeBytes;
        set { _sizeBytes = value; OnChanged(); OnChanged(nameof(SizeText)); }
    }

    public int FileCount
    {
        get => _files;
        set { _files = value; OnChanged(); OnChanged(nameof(SizeText)); }
    }

    /// <summary>Строка состояния под названием: «удалено 1,2 ГБ», «занято 3 файла» и т.п.</summary>
    public string State
    {
        get => _state;
        set { _state = value; OnChanged(); OnChanged(nameof(HasState)); }
    }

    public bool HasState => _state.Length > 0;

    public string SizeText => Kind == JunkKind.ComponentStore
        ? (_sizeBytes is > 0 ? Fmt.Size(_sizeBytes.Value) : "при очистке")
        : _sizeBytes == null ? "—" : Fmt.Size(_sizeBytes.Value);

    public event PropertyChangedEventHandler? PropertyChanged;

    // замер и очистка идут в фоне — уведомления для привязок отправляем в поток интерфейса
    private void OnChanged([CallerMemberName] string? n = null)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)));
    }
}

public static class JunkCleaner
{
    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // не заходим по ссылкам и junction — уйти за пределы папки кэша невозможно
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string SystemDrive => Path.GetPathRoot(Sys.WinDir) ?? "C:\\";

    public static List<JunkCategory> Build()
    {
        var w = Sys.WinDir;
        var userTemp = Path.Combine(Local, "Temp");
        if (!Directory.Exists(userTemp)) userTemp = Path.GetTempPath();
        return new List<JunkCategory>
        {
            new()
            {
                Id = "user_temp", Title = "Временные файлы пользователя", IsChecked = true,
                Details = userTemp + " — только файлы старше суток; открытые программами пропускаются.",
                Roots = { userTemp }, MinAgeHours = 24, SkipFreshMei = true,
            },
            new()
            {
                Id = "win_temp", Title = "Временные файлы Windows", IsChecked = true,
                Details = Path.Combine(w, "Temp") + " — файлы старше суток.",
                Roots = { Path.Combine(w, "Temp") }, MinAgeHours = 24, SkipFreshMei = true,
            },
            new()
            {
                Id = "wu", Title = "Кэш загрузок Windows Update", IsChecked = true, Kind = JunkKind.WindowsUpdate,
                Details = "SoftwareDistribution\\Download — пакеты уже установленных обновлений. Служба обновлений " +
                          "на время очистки останавливается и потом запускается снова.",
                Roots = { Path.Combine(w, "SoftwareDistribution", "Download") },
            },
            new()
            {
                Id = "do", Title = "Кэш оптимизации доставки", IsChecked = true, Kind = JunkKind.DeliveryOptimization,
                Details = "Копии обновлений и приложений Store, которые Windows раздаёт другим компьютерам.",
                Roots = { Path.Combine(w, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache") },
            },
            new()
            {
                Id = "wer", Title = "Отчёты об ошибках Windows", IsChecked = true,
                Details = "Архив и очередь отчётов WER (системные и пользователя).",
                Roots =
                {
                    Path.Combine(Sys.ProgramData, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(Sys.ProgramData, "Microsoft", "Windows", "WER", "ReportQueue"),
                    Path.Combine(Sys.ProgramData, "Microsoft", "Windows", "WER", "Temp"),
                    Path.Combine(Local, "Microsoft", "Windows", "WER"),
                },
            },
            new()
            {
                Id = "dumps", Title = "Дампы памяти после сбоев", IsChecked = true,
                Details = "Minidump, MEMORY.DMP и CrashDumps программ — нужны только для разбора падений.",
                Roots = { Path.Combine(w, "Minidump"), Path.Combine(Local, "CrashDumps") },
                Files = { Path.Combine(w, "MEMORY.DMP") },
            },
            new()
            {
                Id = "logs", Title = "Старые журналы Windows", IsChecked = true,
                Details = "Windows\\Logs — *.log, *.etl, *.cab старше 14 дней. Журнал событий не затрагивается.",
                Roots = { Path.Combine(w, "Logs") }, MinAgeHours = 24 * 14, Patterns = new[] { "*.log", "*.etl", "*.cab", "*.old" },
            },
            new()
            {
                Id = "thumbs", Title = "Кэш эскизов проводника", IsChecked = true,
                Details = "thumbcache_*.db — эскизы пересоздадутся при открытии папок. Занятые файлы пропускаются.",
                Roots = { Path.Combine(Local, "Microsoft", "Windows", "Explorer") }, Patterns = new[] { "thumbcache_*.db" },
            },
            new()
            {
                Id = "shaders", Title = "Кэш шейдеров DirectX / NVIDIA / AMD",
                Details = "D3DSCache, NVIDIA DXCache и GLCache, AMD DxCache.",
                Warning = "После очистки первые запуски игр будут подтормаживать, пока кэш не соберётся заново.",
                Roots =
                {
                    Path.Combine(Local, "D3DSCache"), Path.Combine(Local, "NVIDIA", "DXCache"),
                    Path.Combine(Local, "NVIDIA", "GLCache"), Path.Combine(Local, "AMD", "DxCache"),
                    Path.Combine(Local, "AMD", "DxcCache"),
                },
            },
            new()
            {
                Id = "recycle", Title = "Корзина", Kind = JunkKind.RecycleBin,
                Details = "Удалённые вами файлы на всех дисках.",
                Warning = "Восстановить их после очистки будет нельзя.",
            },
            new()
            {
                Id = "winsxs", Title = "Хранилище компонентов (WinSxS)", Kind = JunkKind.ComponentStore,
                Details = "DISM /StartComponentCleanup — старые версии системных компонентов после обновлений. " +
                          "Без /ResetBase: установленные обновления по-прежнему можно удалить.",
                Warning = "Занимает 5–15 минут.",
            },
        };
    }

    // ───────────────────────── обход файлов ─────────────────────────

    private static IEnumerable<FileInfo> Items(JunkCategory c)
    {
        var now = DateTime.UtcNow;
        foreach (var root in c.Roots)
        {
            if (!Directory.Exists(root) || FsUtil.IsReparse(root)) continue;
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(root).EnumerateFiles("*", Walk); }
            catch { continue; }
            foreach (var f in files)
            {
                bool take;
                try
                {
                    if (c.SkipFreshMei && InFreshMei(root, f)) continue;
                    if (c.Patterns != null && !c.Patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, f.Name))) continue;
                    if (c.MinAgeHours > 0)
                    {
                        var newest = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc;
                        if ((now - newest).TotalHours < c.MinAgeHours) continue;
                    }
                    take = true;
                }
                catch
                {
                    take = false;
                }
                if (take) yield return f;
            }
        }
        foreach (var file in c.Files)
        {
            FileInfo? fi = null;
            try
            {
                var info = new FileInfo(file);
                if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0) fi = info;
            }
            catch
            {
                // нет доступа
            }
            if (fi != null) yield return fi;
        }
    }

    /// <summary>Распакованные PyInstaller-программы (_MEIxxxx) моложе недели могут быть запущены — не трогаем.</summary>
    private static bool InFreshMei(string root, FileInfo f)
    {
        var rel = Path.GetRelativePath(root, f.FullName);
        var top = rel.Split(Path.DirectorySeparatorChar)[0];
        if (!top.StartsWith("_MEI", StringComparison.OrdinalIgnoreCase) || top == rel) return false;
        try { return (DateTime.Now - Directory.GetLastWriteTime(Path.Combine(root, top))).TotalDays < 7; }
        catch { return true; }
    }

    public static void Measure(JunkCategory c, CancellationToken ct)
    {
        switch (c.Kind)
        {
            case JunkKind.RecycleBin:
                var (size, count) = RecycleInfo();
                c.SizeBytes = size;
                c.FileCount = (int)Math.Min(int.MaxValue, count);
                return;
            case JunkKind.ComponentStore:
                c.SizeBytes = null;
                return;
        }
        long total = 0;
        int n = 0;
        foreach (var f in Items(c))
        {
            if (ct.IsCancellationRequested) break;
            try { total += f.Length; n++; } catch { }
        }
        c.SizeBytes = total;
        c.FileCount = n;
    }

    // ───────────────────────── очистка ─────────────────────────

    /// <summary>Чистит категорию. Возвращает освобождённые байты; состояние пишет в c.State.</summary>
    public static long Clean(JunkCategory c, CancellationToken ct)
    {
        switch (c.Kind)
        {
            case JunkKind.RecycleBin:
            {
                var (size, count) = RecycleInfo();
                if (count > 0) SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                c.State = $"корзина очищена: {count} объектов";
                return size;
            }
            case JunkKind.ComponentStore:
            {
                long before = FreeSpace();
                var (code, output) = Sys.Run("Dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", 3_600_000);
                long freed = Math.Max(0, FreeSpace() - before);
                c.State = code == 0 ? "хранилище компонентов очищено" : $"DISM вернул код {code}: {Fmt.Shorten(output, 120)}";
                return freed;
            }
            case JunkKind.DeliveryOptimization:
            {
                Measure(c, ct);
                long before = c.SizeBytes ?? 0;
                var (code, _) = Sys.Run("powershell.exe", "-NoProfile -NonInteractive -Command Delete-DeliveryOptimizationCache -Force", 300_000);
                if (code != 0) return DeleteFiles(c, ct);
                Measure(c, ct);
                c.State = "кэш очищен средствами Windows";
                return Math.Max(0, before - (c.SizeBytes ?? 0));
            }
            case JunkKind.WindowsUpdate:
            {
                var running = new[] { "wuauserv", "bits" }.Where(IsRunning).ToList();
                foreach (var s in running) Sys.Run("net.exe", "stop " + s + " /y", 120_000);
                try { return DeleteFiles(c, ct); }
                finally
                {
                    foreach (var s in running) Sys.Run("net.exe", "start " + s, 120_000);
                }
            }
            default:
                return DeleteFiles(c, ct);
        }
    }

    private static long DeleteFiles(JunkCategory c, CancellationToken ct)
    {
        long freed = 0;
        int removed = 0, locked = 0;
        foreach (var f in Items(c).ToList())
        {
            if (ct.IsCancellationRequested) break;
            long len = 0;
            try { len = f.Length; } catch { }
            try
            {
                if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                f.Delete();
                freed += len;
                removed++;
            }
            catch
            {
                locked++;
            }
        }
        foreach (var root in c.Roots) RemoveEmptyDirs(root);
        c.State = $"удалено файлов: {removed}" + (locked > 0 ? $", занятых пропущено: {locked}" : "");
        return freed;
    }

    /// <summary>Удаляет только пустые подпапки (сам корень остаётся).</summary>
    private static void RemoveEmptyDirs(string root)
    {
        if (!Directory.Exists(root) || FsUtil.IsReparse(root)) return;
        IEnumerable<string> dirs;
        try
        {
            dirs = new DirectoryInfo(root).EnumerateDirectories("*", Walk)
                .Select(d => d.FullName)
                .OrderByDescending(d => d.Length)
                .ToList();
        }
        catch
        {
            return;
        }
        foreach (var d in dirs)
        {
            try
            {
                if (!FsUtil.IsReparse(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            }
            catch
            {
                // занято или нет прав
            }
        }
    }

    private static readonly Regex RunningState = new(@":\s*4\s", RegexOptions.Compiled);

    private static bool IsRunning(string service)
    {
        var (code, output) = Sys.Run("sc.exe", "query " + service, 15_000);
        return code == 0 && RunningState.IsMatch(output);
    }

    public static long FreeSpace()
    {
        try { return new DriveInfo(SystemDrive).AvailableFreeSpace; }
        catch { return 0; }
    }

    public static string? WindowsOld()
    {
        var p = Path.Combine(SystemDrive, "Windows.old");
        return Directory.Exists(p) ? p : null;
    }

    // ───────────────────────── корзина ─────────────────────────

    private const int SHERB_NOCONFIRMATION = 0x1;
    private const int SHERB_NOPROGRESSUI = 0x2;
    private const int SHERB_NOSOUND = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, int dwFlags);

    private static (long Size, long Count) RecycleInfo()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBinW(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }
}
