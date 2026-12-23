using System.Net;
using System.Text.RegularExpressions;
using ByeByeBit.Models;
using Microsoft.Win32;

namespace ByeByeBit.Core;

public sealed class ScanResult
{
    public List<LeftoverItem> Items { get; } = new();
    public List<(string Path, string Reason)> Blocked { get; } = new();
}

/// <summary>Глубокий поиск остатков: папки, кэш, ярлыки, реестр, службы, задачи. Ничего не удаляет.</summary>
public sealed class LeftoverScanner
{
    private static readonly Regex CommandTag = new("<Command>(.*?)</Command>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ArgumentsTag = new("<Arguments>(.*?)</Arguments>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ShortcutNoise = new(@"^(uninstall|удалить|удаление|видалити|readme|help|справка|website|сайт|manual)\s+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly CleanupContext _ctx;
    private readonly Dictionary<string, LeftoverItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly ScanResult _result = new();
    private readonly HashSet<string> _blockedSeen = new(StringComparer.OrdinalIgnoreCase);
    private CancellationToken _ct;
    private IProgress<string>? _progress;

    public LeftoverScanner(CleanupContext ctx)
    {
        _ctx = ctx;
    }

    private Matcher M => _ctx.Matcher;

    public ScanResult Scan(IProgress<string>? progress, CancellationToken ct)
    {
        _progress = progress;
        _ct = ct;

        Stage("Проверяю папку установки...");
        if (_ctx.InstallDir != null && Directory.Exists(_ctx.InstallDir))
            AddFolderSmart(_ctx.InstallDir, LeftoverCategory.Files, "папка установки");

        foreach (var profile in Sys.Profiles())
        {
            var who = Path.GetFileName(profile);
            var local = Path.Combine(profile, "AppData", "Local");
            var roaming = Path.Combine(profile, "AppData", "Roaming");
            var localLow = Path.Combine(profile, "AppData", "LocalLow");

            Stage($"Роюсь в AppData пользователя {who}: Local, Roaming, LocalLow...");
            ScanRoot(roaming, LeftoverCategory.Files);
            ScanRoot(local, LeftoverCategory.Files);
            ScanRoot(localLow, LeftoverCategory.Files);
            ScanRoot(Path.Combine(local, "Programs"), LeftoverCategory.Files);

            if (_ctx.App.PackageFamilyName != null)
                AddIfDir(Path.Combine(local, "Packages", _ctx.App.PackageFamilyName), LeftoverCategory.Files,
                    "данные приложения Microsoft Store");

            Stage($"Выметаю временные файлы, логи и аварийные дампы ({who})...");
            ScanRoot(Path.Combine(local, "Temp"), LeftoverCategory.Cache);
            ScanCrashDumps(Path.Combine(local, "CrashDumps"));
            ScanUnityCache(Path.Combine(localLow, "Unity"));
            ScanUnityCache(Path.Combine(local, "Unity", "cache"));

            Stage($"Проверяю Документы и сохранения ({who}) — их только помечаю...");
            var docs = new List<string> { Path.Combine(profile, "Documents") };
            if (FsUtil.SamePath(profile, Sys.CurrentProfile))
                docs.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            foreach (var doc in docs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ScanRoot(doc, LeftoverCategory.ProtectedSaves, protectedZone: true, skipNames: new[] { "My Games" });
                ScanRoot(Path.Combine(doc, "My Games"), LeftoverCategory.ProtectedSaves, protectedZone: true);
            }
            ScanRoot(Path.Combine(profile, "Saved Games"), LeftoverCategory.ProtectedSaves, protectedZone: true);

            Stage($"Ищу ярлыки на Рабочем столе и в «Пуске» ({who})...");
            ScanShortcuts(Path.Combine(profile, "Desktop"), recursive: false);
            if (FsUtil.SamePath(profile, Sys.CurrentProfile))
                ScanShortcuts(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), recursive: false);
            ScanShortcuts(Path.Combine(roaming, "Microsoft", "Windows", "Start Menu", "Programs"), recursive: true);

            if (_ctx.IsGame) AddSharedGpuCaches(local, localLow);
        }

        Stage("Проверяю ProgramData (лаунчеры, сервисные файлы, античиты)...");
        ScanRoot(Sys.ProgramData, LeftoverCategory.Files);
        ScanShortcuts(Path.Combine(Sys.PublicProfile, "Desktop"), recursive: false);
        ScanShortcuts(Path.Combine(Sys.ProgramData, "Microsoft", "Windows", "Start Menu", "Programs"), recursive: true);
        if (_ctx.IsGame)
            AddSharedCache(Path.Combine(Sys.ProgramData, "NVIDIA Corporation", "NV_Cache"), "NV_Cache — общий кэш драйвера NVIDIA");

        Stage("Проверяю Program Files и Common Files...");
        ScanRoot(Sys.ProgramFiles, LeftoverCategory.Files);
        ScanRoot(Sys.ProgramFilesX86, LeftoverCategory.Files);
        ScanRoot(Path.Combine(Sys.ProgramFiles, "Common Files"), LeftoverCategory.Files);
        ScanRoot(Path.Combine(Sys.ProgramFilesX86, "Common Files"), LeftoverCategory.Files);
        ScanRoot(Path.Combine(Sys.WinDir, "Temp"), LeftoverCategory.Cache);

        Stage("Проверяю библиотеки лаунчеров (Steam, Epic)...");
        ScanSteam();
        ScanEpic();

        Stage("Проверяю реестр: HKCU\\Software, HKLM\\SOFTWARE, записи Uninstall...");
        ScanRegistry();

        Stage("Нюхаю службы и задачи планировщика...");
        ScanServices();
        ScanTasks();

        Stage("Сортирую находки...");
        BuildResult();
        return _result;
    }

    private void Stage(string text)
    {
        _ct.ThrowIfCancellationRequested();
        _progress?.Report(text);
    }

    // ───────────────────────── файлы и папки ─────────────────────────

    private void Block(string path, string reason)
    {
        if (_blockedSeen.Add(path)) _result.Blocked.Add((path, reason));
    }

    private void AddItem(LeftoverItem item)
    {
        _items.TryAdd(item.Key, item);
    }

    private static LeftoverCategory Classify(string path, LeftoverCategory fallback)
    {
        if (fallback != LeftoverCategory.Files) return fallback;
        var leaf = Path.GetFileName(path).ToLowerInvariant();
        if (path.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase) ||
            leaf.Contains("cache") || leaf.Contains("crash") || leaf.Contains("dump") ||
            leaf is "logs" or "log" or "temp" or "tmp" || leaf.EndsWith("logs"))
            return LeftoverCategory.Cache;
        return fallback;
    }

    private void AddProtectedFolder(string dir, string note)
    {
        var v = SafetyGuard.Check(dir, out var reason);
        if (v == GuardVerdict.Blocked)
        {
            Block(dir, reason);
            return;
        }
        AddItem(new LeftoverItem
        {
            Kind = LeftoverKind.Folder,
            Category = LeftoverCategory.ProtectedSaves,
            Path = FsUtil.NormPath(dir),
            Display = FsUtil.NormPath(dir),
            SizeBytes = FsUtil.DirSize(dir, _ct),
            Note = note,
            IsProtected = true,
            IsChecked = false,
        });
    }

    private void AddProtectedFile(string file, string note)
    {
        if (SafetyGuard.Check(file, out var reason) == GuardVerdict.Blocked)
        {
            Block(file, reason);
            return;
        }
        AddItem(new LeftoverItem
        {
            Kind = LeftoverKind.File,
            Category = LeftoverCategory.ProtectedSaves,
            Path = FsUtil.NormPath(file),
            Display = FsUtil.NormPath(file),
            SizeBytes = FsUtil.FileSize(file),
            Note = note,
            IsProtected = true,
            IsChecked = false,
        });
    }

    private void AddFile(string file, LeftoverCategory category, string note, LeftoverKind kind = LeftoverKind.File)
    {
        if (!File.Exists(file)) return;
        if (SafetyGuard.Check(file, out var reason) == GuardVerdict.Blocked)
        {
            Block(file, reason);
            return;
        }
        if (SaveDetector.IsSaveFile(Path.GetFileName(file)))
        {
            AddProtectedFile(file, "файл похож на сохранение игры");
            return;
        }
        AddItem(new LeftoverItem
        {
            Kind = kind,
            Category = category,
            Path = FsUtil.NormPath(file),
            Display = FsUtil.NormPath(file),
            SizeBytes = FsUtil.FileSize(file),
            Note = note,
            IsChecked = true,
        });
    }

    /// <summary>
    /// Добавляет папку целиком, если в ней нет сохранений. Если есть — разбирает её на части:
    /// сохранения в защищённые, всё остальное — отдельными пунктами.
    /// </summary>
    private void AddFolderSmart(string dir, LeftoverCategory category, string note, List<string>? markers = null, int depth = 0)
    {
        _ct.ThrowIfCancellationRequested();
        dir = FsUtil.NormPath(dir);
        if (depth == 0 && _items.ContainsKey("F|" + dir.ToLowerInvariant())) return;
        var verdict = SafetyGuard.Check(dir, out var reason);
        if (verdict == GuardVerdict.Blocked)
        {
            Block(dir, reason);
            return;
        }

        if (FsUtil.IsReparse(dir))
        {
            if (verdict == GuardVerdict.Allowed)
                AddItem(new LeftoverItem
                {
                    Kind = LeftoverKind.Folder,
                    Category = Classify(dir, category),
                    Path = dir,
                    Display = dir,
                    Note = "ссылка (junction/symlink): удалю только саму ссылку, не то, куда она ведёт",
                    IsChecked = true,
                });
            return;
        }

        var name = Path.GetFileName(dir);
        if (SaveDetector.IsSaveDirName(name) && SaveDetector.HasFiles(dir) &&
            !(SaveDetector.IsSoftSaveDirName(name) && SaveDetector.HasHardSaveChild(dir)))
        {
            AddProtectedFolder(dir, "похоже на сохранения или профиль игрока");
            return;
        }

        markers ??= SaveDetector.FindMarkers(dir, _ct);
        bool hasSavesInside = markers.Any(m => SafetyGuard.IsUnder(m, dir));

        if (verdict == GuardVerdict.Allowed && !hasSavesInside)
        {
            AddItem(new LeftoverItem
            {
                Kind = LeftoverKind.Folder,
                Category = Classify(dir, category),
                Path = dir,
                Display = dir,
                SizeBytes = FsUtil.DirSize(dir, _ct),
                Note = note,
                IsChecked = true,
            });
            return;
        }

        if (depth > 10)
        {
            Block(dir, "слишком глубокая вложенность рядом с сохранениями — пропускаю целиком");
            return;
        }

        var loose = new List<string>();
        foreach (var file in FsUtil.SafeFiles(dir))
        {
            if (SaveDetector.IsSaveFile(Path.GetFileName(file))) AddProtectedFile(file, "файл похож на сохранение игры");
            else loose.Add(FsUtil.NormPath(file));
        }
        if (loose.Count > 0)
        {
            AddItem(new LeftoverItem
            {
                Kind = LeftoverKind.FileGroup,
                Category = Classify(dir, category),
                Path = dir,
                Display = $"{dir}\\*  ({loose.Count} файл.)",
                Files = loose,
                SizeBytes = loose.Sum(FsUtil.FileSize),
                Note = verdict == GuardVerdict.ContainsProtected
                    ? note + " · файлы в папке (сама папка защищена)"
                    : note + " · файлы рядом с сохранениями",
                IsChecked = true,
            });
        }
        foreach (var sub in FsUtil.SafeDirs(dir))
            AddFolderSmart(sub, category, note, markers, depth + 1);
    }

    /// <summary>Совпадения в корневой папке: уровень 1 — по имени, уровень 2 — «Издатель\Продукт» или точное имя.</summary>
    private void ScanRoot(string root, LeftoverCategory category, bool protectedZone = false, string[]? skipNames = null)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in FsUtil.SafeDirs(root))
        {
            _ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            if (skipNames != null && skipNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;

            if (M.Match(name))
            {
                AddCandidate(dir, category, protectedZone, "совпадает с именем программы");
                continue;
            }

            bool isPublisher = M.IsPublisher(name);
            var children = FsUtil.SafeDirs(dir);
            if (children.Length == 0 || children.Length > 600) continue;
            var matched = children.Where(c => MatchChild(Path.GetFileName(c), isPublisher)).ToList();
            if (matched.Count == 0) continue;

            bool onlyThisProduct = isPublisher && matched.Count == children.Length && FsUtil.SafeFiles(dir).Length == 0;
            if (onlyThisProduct)
                AddCandidate(dir, category, protectedZone, "папка издателя — внутри только этот продукт");
            else
                foreach (var m in matched)
                    AddCandidate(m, category, protectedZone, isPublisher ? "папка в каталоге издателя" : "вложенная папка с именем программы");
        }
    }

    private bool MatchChild(string name, bool parentIsPublisher)
    {
        if (parentIsPublisher ? M.Match(name) : M.MatchExact(name)) return true;
        int underscore = name.LastIndexOf('_');
        return underscore > 0 && underscore < name.Length - 1 && M.MatchExact(name[(underscore + 1)..]);
    }

    private void AddCandidate(string dir, LeftoverCategory category, bool protectedZone, string note)
    {
        if (protectedZone)
            AddProtectedFolder(dir, "в Документах / Saved Games — пользовательские файлы и сохранения");
        else
            AddFolderSmart(dir, category, note);
    }

    private void ScanCrashDumps(string dir)
    {
        if (!Directory.Exists(dir) || _ctx.ExeNames.Count == 0) return;
        var dumps = new List<string>();
        foreach (var file in FsUtil.SafeFiles(dir, "*.dmp"))
        {
            var name = Path.GetFileName(file);
            int exe = name.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0 && _ctx.ExeNames.Contains(name[..exe])) dumps.Add(FsUtil.NormPath(file));
        }
        if (dumps.Count == 0) return;
        AddItem(new LeftoverItem
        {
            Kind = LeftoverKind.FileGroup,
            Category = LeftoverCategory.Cache,
            Path = FsUtil.NormPath(dir),
            Display = $"{FsUtil.NormPath(dir)}\\*.dmp  ({dumps.Count} аварийных дампов)",
            Files = dumps,
            SizeBytes = dumps.Sum(FsUtil.FileSize),
            Note = "аварийные дампы (crash dumps) процессов программы",
            IsChecked = true,
        });
    }

    private void ScanUnityCache(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var sub in FsUtil.SafeDirs(dir))
        {
            var name = Path.GetFileName(sub);
            if (M.Match(name) || MatchChild(name, false))
                AddFolderSmart(sub, LeftoverCategory.Cache, "кэш Unity");
        }
    }

    private void AddSharedGpuCaches(string local, string localLow)
    {
        AddSharedCache(Path.Combine(local, "NVIDIA", "DXCache"), "DXCache — общий кэш шейдеров DirectX (NVIDIA)");
        AddSharedCache(Path.Combine(local, "NVIDIA", "GLCache"), "GLCache — общий кэш шейдеров OpenGL/Vulkan (NVIDIA)");
        AddSharedCache(Path.Combine(local, "D3DSCache"), "D3DSCache — общий кэш шейдеров Direct3D");
        AddSharedCache(Path.Combine(local, "AMD", "DxCache"), "кэш шейдеров AMD (DirectX)");
        AddSharedCache(Path.Combine(local, "AMD", "DxcCache"), "кэш шейдеров AMD (DXC)");
        AddSharedCache(Path.Combine(local, "AMD", "GLCache"), "кэш шейдеров AMD (OpenGL)");
        AddSharedCache(Path.Combine(local, "AMD", "VkCache"), "кэш шейдеров AMD (Vulkan)");
        AddSharedCache(Path.Combine(localLow, "Intel", "ShaderCache"), "кэш шейдеров Intel");
        AddSharedCache(Path.Combine(local, "Intel", "ShaderCache"), "кэш шейдеров Intel");
        AddSharedCache(Path.Combine(local, "UnrealEngine", "Common", "DerivedDataCache"), "DerivedDataCache — общий кэш Unreal Engine");
    }

    private void AddSharedCache(string dir, string note)
    {
        if (!Directory.Exists(dir)) return;
        if (SafetyGuard.Check(dir, out var reason) == GuardVerdict.Blocked)
        {
            Block(dir, reason);
            return;
        }
        long size = FsUtil.DirSize(dir, _ct);
        if (size <= 0) return;
        AddItem(new LeftoverItem
        {
            Kind = LeftoverKind.FolderContents,
            Category = LeftoverCategory.SharedGpuCache,
            Path = FsUtil.NormPath(dir),
            Display = FsUtil.NormPath(dir) + "\\*  (только содержимое)",
            SizeBytes = size,
            Note = note + " · общий для всех игр, пересоздастся сам; по умолчанию не отмечен",
            IsChecked = false,
        });
    }

    // ───────────────────────── ярлыки ─────────────────────────

    private void ScanShortcuts(string dir, bool recursive, int depth = 0)
    {
        if (!Directory.Exists(dir) || depth > 6) return;
        foreach (var file in FsUtil.SafeFiles(dir))
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) continue;
            CheckShortcut(file);
        }
        if (!recursive) return;
        foreach (var sub in FsUtil.SafeDirs(dir))
        {
            if (M.Match(Path.GetFileName(sub)))
            {
                var v = SafetyGuard.Check(sub, out var reason);
                if (v == GuardVerdict.Blocked) Block(sub, reason);
                else
                    AddItem(new LeftoverItem
                    {
                        Kind = LeftoverKind.Folder,
                        Category = LeftoverCategory.Shortcuts,
                        Path = FsUtil.NormPath(sub),
                        Display = FsUtil.NormPath(sub),
                        SizeBytes = FsUtil.DirSize(sub, _ct),
                        Note = "папка программы в меню «Пуск»",
                        IsChecked = true,
                    });
            }
            else
            {
                ScanShortcuts(sub, true, depth + 1);
            }
        }
    }

    private void CheckShortcut(string file)
    {
        var (target, args) = ShellLink.Read(file);
        var title = ShortcutNoise.Replace(Path.GetFileNameWithoutExtension(file), "");
        bool hit = M.Match(title);
        string why = "название ярлыка совпадает с программой";

        if (!hit && target.Length > 0 && _ctx.InstallDir != null &&
            (SafetyGuard.IsUnder(FsUtil.NormPath(target), _ctx.InstallDir) || FsUtil.SamePath(target, _ctx.InstallDir)))
        {
            hit = true;
            why = "ведёт в папку программы";
        }

        if (!hit && target.Length > 0 && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            _ctx.ExeNames.Contains(Path.GetFileNameWithoutExtension(target)) && !File.Exists(target))
        {
            hit = true;
            why = "битый ярлык на exe программы";
        }

        if (!hit && _ctx.SteamAppId != null &&
            (target + " " + args).Contains("rungameid/" + _ctx.SteamAppId, StringComparison.OrdinalIgnoreCase))
        {
            hit = true;
            why = "ярлык запуска игры через Steam";
        }

        if (hit) AddFile(file, LeftoverCategory.Shortcuts, why + (target.Length > 0 ? " → " + target : ""), LeftoverKind.Shortcut);
    }

    // ───────────────────────── лаунчеры ─────────────────────────

    private void ScanSteam()
    {
        var id = _ctx.SteamAppId;
        if (id == null) return;
        foreach (var lib in Launchers.SteamLibraries)
        {
            var sa = Path.Combine(lib, "steamapps");
            AddIfDir(Path.Combine(sa, "shadercache", id), LeftoverCategory.Cache, "кэш шейдеров Steam для этой игры");
            AddIfDir(Path.Combine(sa, "compatdata", id), LeftoverCategory.Files, "данные совместимости Steam (Proton)");
            AddIfDir(Path.Combine(sa, "workshop", "content", id), LeftoverCategory.Files, "моды и предметы из Мастерской Steam");
            AddIfDir(Path.Combine(sa, "downloading", id), LeftoverCategory.Cache, "недокачанные файлы Steam");
            AddIfDir(Path.Combine(sa, "temp", id), LeftoverCategory.Cache, "временные файлы Steam");
            AddFile(Path.Combine(sa, "workshop", "appworkshop_" + id + ".acf"), LeftoverCategory.Files, "манифест Мастерской Steam");
            AddFile(Path.Combine(sa, "appmanifest_" + id + ".acf"), LeftoverCategory.Files, "манифест игры в Steam");
        }
        if (Launchers.SteamPath != null)
        {
            foreach (var user in FsUtil.SafeDirs(Path.Combine(Launchers.SteamPath, "userdata")))
            {
                var dir = Path.Combine(user, id);
                if (Directory.Exists(dir)) AddProtectedFolder(dir, "облачные сохранения и настройки Steam этой игры");
            }
        }
    }

    private void AddIfDir(string dir, LeftoverCategory category, string note)
    {
        if (Directory.Exists(dir)) AddFolderSmart(dir, category, note);
    }

    private void ScanEpic()
    {
        if (_ctx.EpicManifest != null)
            AddFile(_ctx.EpicManifest, LeftoverCategory.Files, "манифест игры в Epic Games Launcher");
    }

    // ───────────────────────── реестр ─────────────────────────

    private static string[] SubKeyNames(RegistryKey key)
    {
        try { return key.GetSubKeyNames(); }
        catch { return Array.Empty<string>(); }
    }

    private static string RegStr(RegistryKey key, string name)
    {
        try { return key.GetValue(name)?.ToString()?.Trim() ?? ""; }
        catch { return ""; }
    }

    private static bool RegKeyExists(RegistryHive hive, string subKey)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(subKey);
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    private void AddRegKey(RegistryHive hive, string subKey, string note)
    {
        var display = Sys.HiveDisplay(hive, subKey);
        if (SafetyGuard.CheckRegistryKey(hive, subKey, out var reason) == GuardVerdict.Blocked)
        {
            Block(display, reason);
            return;
        }
        AddItem(new LeftoverItem
        {
            Kind = LeftoverKind.RegistryKey,
            Category = LeftoverCategory.Registry,
            Hive = hive,
            SubKey = subKey,
            Display = display,
            Note = note,
            IsChecked = true,
        });
    }

    private void AddRegValue(RegistryHive hive, string subKey, string valueName, string note)
    {
        var display = Sys.HiveDisplay(hive, subKey) + "  →  «" + valueName + "»";
        if (SafetyGuard.CheckRegistryValue(hive, subKey, valueName, out var reason) == GuardVerdict.Blocked)
        {
            Block(display, reason);
            return;
        }
        AddItem(new LeftoverItem
        {
            Kind = LeftoverKind.RegistryValue,
            Category = LeftoverCategory.Registry,
            Hive = hive,
            SubKey = subKey,
            ValueName = valueName,
            Display = display,
            Note = note,
            IsChecked = true,
        });
    }

    private List<(RegistryHive Hive, string Prefix)> UserHives()
    {
        var list = Sys.LoadedUserSids().Select(sid => (RegistryHive.Users, sid + "\\")).ToList();
        if (list.Count == 0) list.Add((RegistryHive.CurrentUser, ""));
        return list;
    }

    private void ScanRegistry()
    {
        var bases = new List<(RegistryHive Hive, string Path)>
        {
            (RegistryHive.LocalMachine, "SOFTWARE"),
            (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node"),
        };
        foreach (var (hive, prefix) in UserHives())
        {
            bases.Add((hive, prefix + "Software"));
            bases.Add((hive, prefix + @"Software\WOW6432Node"));
        }
        foreach (var (hive, path) in bases) ScanRegistryBase(hive, path);

        ScanUninstallEntries();
        ScanAppPaths();
        ScanRunValues();
    }

    private void ScanRegistryBase(RegistryHive hive, string basePath)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(basePath);
            if (key == null) return;
            foreach (var name in SubKeyNames(key))
            {
                _ct.ThrowIfCancellationRequested();
                if (name.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Classes", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Policies", StringComparison.OrdinalIgnoreCase))
                    continue;

                var sub = basePath + "\\" + name;
                if (M.Match(name))
                {
                    AddRegKey(hive, sub, "ключ с именем программы");
                    continue;
                }

                bool isPublisher = M.IsPublisher(name);
                using var parent = key.OpenSubKey(name);
                if (parent == null) continue;
                var children = SubKeyNames(parent);
                if (children.Length == 0 || children.Length > 2000) continue;
                var matched = children.Where(c => isPublisher ? M.Match(c) : M.MatchExact(c)).ToList();
                if (matched.Count == 0) continue;

                int values;
                try { values = parent.ValueCount; } catch { values = 1; }
                if (isPublisher && matched.Count == children.Length && values == 0)
                    AddRegKey(hive, sub, "ключ издателя — внутри только этот продукт");
                else
                    foreach (var c in matched)
                        AddRegKey(hive, sub + "\\" + c, isPublisher ? "ключ в ветке издателя" : "вложенный ключ с именем программы");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // ветка недоступна
        }
    }

    private void ScanUninstallEntries()
    {
        var app = _ctx.App;
        if (app.RegHive is { } ownHive && app.RegSubKey.Length > 0 && RegKeyExists(ownHive, app.RegSubKey))
            AddRegKey(ownHive, app.RegSubKey, "запись в «Установке и удалении программ»");

        var bases = new List<(RegistryHive Hive, string Path)>
        {
            (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (hive, prefix) in UserHives())
            bases.Add((hive, prefix + @"Software\Microsoft\Windows\CurrentVersion\Uninstall"));

        foreach (var (hive, path) in bases)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = root.OpenSubKey(path);
                if (key == null) continue;
                foreach (var name in SubKeyNames(key))
                {
                    var subPath = path + "\\" + name;
                    if (hive == app.RegHive && subPath.Equals(app.RegSubKey, StringComparison.OrdinalIgnoreCase)) continue;
                    using var sub = key.OpenSubKey(name);
                    if (sub == null) continue;
                    var displayName = RegStr(sub, "DisplayName");
                    var location = AppScanner.CleanLocation(RegStr(sub, "InstallLocation"));
                    bool sameLocation = _ctx.InstallDir != null && location.Length > 3 && FsUtil.SamePath(location, _ctx.InstallDir);
                    bool sameName = displayName.Length > 0 && M.MatchExact(Names.Clean(displayName));
                    if (!sameLocation && !sameName) continue;

                    var uninstallExe = AppScanner.ExtractExePath(RegStr(sub, "UninstallString"));
                    bool locationGone = location.Length == 0 || !Directory.Exists(location);
                    bool uninstallerGone = uninstallExe == null || !File.Exists(uninstallExe);
                    if (locationGone && uninstallerGone)
                        AddRegKey(hive, subPath, $"осиротевшая запись «{displayName}» в списке программ");
                }
            }
            catch
            {
                // недоступно
            }
        }
    }

    private void ScanAppPaths()
    {
        foreach (var path in new[]
                 {
                     @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
                     @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths",
                 })
        {
            try
            {
                using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(path);
                if (key == null) continue;
                foreach (var name in SubKeyNames(key))
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub == null) continue;
                    var target = AppScanner.ExtractExePath(RegStr(sub, "")) ?? "";
                    bool underInstall = _ctx.InstallDir != null && target.Length > 0 && SafetyGuard.IsUnder(FsUtil.NormPath(target), _ctx.InstallDir);
                    bool exeName = _ctx.ExeNames.Contains(Path.GetFileNameWithoutExtension(name)) && (target.Length == 0 || !File.Exists(target));
                    if (underInstall || exeName) AddRegKey(RegistryHive.LocalMachine, path + "\\" + name, "путь запуска (App Paths)");
                }
            }
            catch
            {
                // недоступно
            }
        }
    }

    private void ScanRunValues()
    {
        var keys = new List<(RegistryHive Hive, string Path)>
        {
            (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
            (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
            (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
            (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce"),
        };
        foreach (var (hive, prefix) in UserHives())
        {
            keys.Add((hive, prefix + @"Software\Microsoft\Windows\CurrentVersion\Run"));
            keys.Add((hive, prefix + @"Software\Microsoft\Windows\CurrentVersion\RunOnce"));
        }

        foreach (var (hive, path) in keys)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = root.OpenSubKey(path);
                if (key == null) continue;
                foreach (var valueName in key.GetValueNames())
                {
                    if (string.IsNullOrEmpty(valueName)) continue;
                    var data = Environment.ExpandEnvironmentVariables(key.GetValue(valueName)?.ToString() ?? "");
                    bool hit = (_ctx.InstallDir != null && data.Contains(_ctx.InstallDir + "\\", StringComparison.OrdinalIgnoreCase)) ||
                               _ctx.ExeNames.Any(e => data.Contains("\\" + e + ".exe", StringComparison.OrdinalIgnoreCase)) ||
                               M.MatchExact(valueName);
                    if (hit) AddRegValue(hive, path, valueName, "автозапуск: " + Fmt.Shorten(data, 120));
                }
            }
            catch
            {
                // недоступно
            }
        }
    }

    // ───────────────────────── службы и задачи ─────────────────────────

    private static string? ServiceExe(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        var s = Environment.ExpandEnvironmentVariables(imagePath.Trim());
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(Sys.WinDir, s[12..]);
        if (s.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(Sys.WinDir, s);
        string path;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            path = end > 0 ? s[1..end] : s.Trim('"');
        }
        else
        {
            int dot = -1;
            foreach (var ext in new[] { ".exe", ".sys", ".dll" })
            {
                int i = s.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
                if (i > 0 && (dot < 0 || i < dot)) dot = i;
            }
            path = dot > 0 ? s[..(dot + 4)] : s.Split(' ')[0];
        }
        return Path.IsPathFullyQualified(path) ? FsUtil.NormPath(path) : null;
    }

    private void ScanServices()
    {
        try
        {
            using var services = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services == null) return;
            foreach (var name in SubKeyNames(services))
            {
                _ct.ThrowIfCancellationRequested();
                using var svc = services.OpenSubKey(name);
                if (svc == null) continue;
                var exe = ServiceExe(RegStr(svc, "ImagePath"));
                var display = RegStr(svc, "DisplayName");
                bool underInstall = exe != null && _ctx.InstallDir != null && SafetyGuard.IsUnder(exe, _ctx.InstallDir);
                bool nameMatch = M.MatchExact(name) || (display.Length > 0 && !display.StartsWith('@') && M.MatchExact(Names.Clean(display)));
                bool exeMissing = exe != null && _ctx.ExeNames.Contains(Path.GetFileNameWithoutExtension(exe)) && !File.Exists(exe);
                if (!underInstall && !nameMatch && !exeMissing) continue;

                var label = $"Служба {name}" + (display.Length > 0 && !display.StartsWith('@') ? $" («{display}»)" : "");
                if (SafetyGuard.IsCriticalService(name))
                {
                    Block(label, "критичная служба Windows");
                    continue;
                }
                if (exe != null && SafetyGuard.IsSystemPath(exe))
                {
                    Block(label, "файл службы/драйвера лежит в папке Windows — удаляйте штатным деинсталлятором");
                    continue;
                }
                int start = svc.GetValue("Start") is int st ? st : 3;
                if (start is 0 or 1)
                {
                    Block(label, "драйвер ранней загрузки — удаляйте только штатным деинсталлятором");
                    continue;
                }

                AddItem(new LeftoverItem
                {
                    Kind = LeftoverKind.Service,
                    Category = LeftoverCategory.ServicesTasks,
                    ServiceName = name,
                    Display = label,
                    Note = "файл: " + (exe ?? "не указан") + (underInstall ? " · внутри папки программы" : ""),
                    IsChecked = true,
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // нет доступа
        }
    }

    private void ScanTasks()
    {
        var tasksDir = Path.Combine(Sys.WinDir, "System32", "Tasks");
        if (!Directory.Exists(tasksDir)) return;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(tasksDir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
        }
        catch
        {
            return;
        }

        foreach (var file in files)
        {
            _ct.ThrowIfCancellationRequested();
            var rel = file[tasksDir.Length..];
            if (!rel.StartsWith('\\')) rel = "\\" + rel;
            if (rel.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;

            string xml;
            try { xml = File.ReadAllText(file); }
            catch { continue; }

            bool hit = M.Match(Path.GetFileName(file));
            string why = "имя задачи совпадает с программой";
            if (!hit)
            {
                foreach (Match m in CommandTag.Matches(xml))
                {
                    var cmd = Environment.ExpandEnvironmentVariables(WebUtility.HtmlDecode(m.Groups[1].Value).Trim().Trim('"'));
                    bool under = _ctx.InstallDir != null && cmd.StartsWith(_ctx.InstallDir + "\\", StringComparison.OrdinalIgnoreCase);
                    bool exe = _ctx.ExeNames.Contains(Path.GetFileNameWithoutExtension(cmd));
                    if (under || exe)
                    {
                        hit = true;
                        why = "запускает " + cmd;
                        break;
                    }
                }
            }
            if (!hit && _ctx.SteamAppId != null)
            {
                foreach (Match m in ArgumentsTag.Matches(xml))
                    if (m.Groups[1].Value.Contains("rungameid/" + _ctx.SteamAppId, StringComparison.OrdinalIgnoreCase))
                    {
                        hit = true;
                        why = "запускает игру через Steam";
                    }
            }
            if (!hit) continue;

            AddItem(new LeftoverItem
            {
                Kind = LeftoverKind.ScheduledTask,
                Category = LeftoverCategory.ServicesTasks,
                TaskPath = rel,
                Display = "Задача планировщика " + rel,
                Note = why,
                IsChecked = true,
            });
        }
    }

    // ───────────────────────── итог ─────────────────────────

    private void BuildResult()
    {
        var list = _items.Values.ToList();
        var folders = list
            .Where(i => i.Kind == LeftoverKind.Folder && !i.IsProtected)
            .Select(i => i.Path)
            .ToList();

        // вложенные пункты внутри уже выбранной папки не нужны (кроме защищённых — они станут исключениями)
        list.RemoveAll(i =>
            i.IsFileSystem && !i.IsProtected &&
            folders.Any(f => !f.Equals(i.Path, StringComparison.OrdinalIgnoreCase) && SafetyGuard.IsUnder(i.Path, f)));

        _result.Items.AddRange(list
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Display, StringComparer.OrdinalIgnoreCase));
    }
}
