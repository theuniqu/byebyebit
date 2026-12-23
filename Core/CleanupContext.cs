using System.Text.RegularExpressions;
using ByeByeBit.Models;

namespace ByeByeBit.Core;

/// <summary>
/// «Приметы» удаляемого объекта, собранные ДО запуска деинсталлятора:
/// ключевые слова, издатель, папка установки, имена exe, Steam AppID.
/// </summary>
public sealed class CleanupContext
{
    private static readonly Regex NoiseExe = new(
        @"^(unins\d*|uninst.*|uninstall.*|setup.*|install.*|update.*|updater|crashpad_handler|crashreporter.*|crashhandler.*|" +
        @"unitycrashhandler(32|64)?|ue4prereqsetup.*|ueprereqsetup.*|vc_?redist.*|vcredist.*|dxsetup|dxwebsetup|dotnetfx.*|" +
        @"notification_helper|elevate.*|helper|launcher|start|run|game|client|service|7z.*|easyanticheat.*|be(service|launcher).*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public InstalledApp App { get; private init; } = null!;
    public Matcher Matcher { get; } = new();
    public string? InstallDir { get; private set; }
    public HashSet<string> ExeNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? SteamAppId { get; private set; }
    public string? EpicManifest { get; private set; }
    public bool IsGame { get; private set; }

    public static CleanupContext Build(InstalledApp app)
    {
        var ctx = new CleanupContext
        {
            App = app,
            SteamAppId = app.SteamAppId,
            EpicManifest = app.EpicManifest,
            IsGame = app.Kind == AppKind.Game,
        };

        ctx.Matcher.AddKey(app.Name);
        ctx.Matcher.AddKey(Names.Clean(app.Name));
        ctx.Matcher.AddKey(Names.CleanNoNumber(app.Name));
        foreach (var key in Names.PublisherKeys(app.Publisher)) ctx.Matcher.PublisherKeys.Add(key);

        ctx.InstallDir = ResolveInstallDir(app, ctx.Matcher);
        if (ctx.InstallDir != null)
        {
            var leaf = Path.GetFileName(ctx.InstallDir);
            var leafNorm = Names.Norm(leaf);
            if (!Names.IsUsableKey(leafNorm))
                leaf = Path.GetFileName(Path.GetDirectoryName(ctx.InstallDir) ?? "") ?? "";
            ctx.Matcher.AddKey(leaf);
            ctx.Matcher.AddKey(Names.Clean(leaf));

            if (Directory.Exists(ctx.InstallDir))
            {
                int budget = 400;
                CollectExes(ctx.InstallDir, 0, ctx.ExeNames, ref budget);
            }
        }

        var iconExe = AppScanner.ExtractExePath(app.DisplayIcon);
        if (iconExe != null && iconExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var n = Path.GetFileNameWithoutExtension(iconExe);
            if (!NoiseExe.IsMatch(n) && Names.IsUsableKey(Names.Norm(n))) ctx.ExeNames.Add(n.ToLowerInvariant());
        }

        if (ctx.SteamAppId == null && ctx.InstallDir != null)
        {
            foreach (var m in Launchers.SteamManifests())
            {
                if (FsUtil.SamePath(m.InstallDir, ctx.InstallDir))
                {
                    ctx.SteamAppId = m.AppId;
                    ctx.IsGame = true;
                    break;
                }
            }
        }

        if (ctx.EpicManifest == null && ctx.InstallDir != null)
        {
            foreach (var file in FsUtil.SafeFiles(Launchers.EpicManifestDir, "*.item"))
            {
                try
                {
                    var text = File.ReadAllText(file);
                    var m = Regex.Match(text, "\"InstallLocation\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                    if (m.Success && FsUtil.SamePath(Regex.Unescape(m.Groups[1].Value), ctx.InstallDir))
                    {
                        ctx.EpicManifest = file;
                        ctx.IsGame = true;
                        break;
                    }
                }
                catch
                {
                    // пропуск
                }
            }
        }

        return ctx;
    }

    private static string? ResolveInstallDir(InstalledApp app, Matcher matcher)
    {
        bool Usable(string? dir) =>
            !string.IsNullOrWhiteSpace(dir) && dir.Length > 3 &&
            SafetyGuard.Check(dir, out _) != GuardVerdict.Blocked;

        var location = AppScanner.CleanLocation(app.InstallLocation);
        if (Usable(location)) return location;

        foreach (var raw in new[] { app.DisplayIcon, app.UninstallString })
        {
            var exe = AppScanner.ExtractExePath(raw);
            var dir = exe != null ? Path.GetDirectoryName(exe) : null;
            if (dir == null || !Usable(dir)) continue;
            var leaf = Path.GetFileName(dir);
            if (matcher.Match(leaf)) return FsUtil.NormPath(dir);
            var parent = Path.GetDirectoryName(dir);
            if (parent != null && matcher.Match(Path.GetFileName(parent)) && Usable(parent) &&
                Regex.IsMatch(leaf, @"^(bin|bin64|bin32|x64|x86|win64|win32|app|application|current)$", RegexOptions.IgnoreCase))
                return FsUtil.NormPath(parent);
        }
        return null;
    }

    private static void CollectExes(string dir, int depth, HashSet<string> set, ref int budget)
    {
        if (depth > 3 || budget <= 0) return;
        foreach (var file in FsUtil.SafeFiles(dir, "*.exe"))
        {
            if (--budget <= 0) return;
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length >= 3 && !NoiseExe.IsMatch(name) && Names.IsUsableKey(Names.Norm(name)))
                set.Add(name.ToLowerInvariant());
        }
        foreach (var sub in FsUtil.SafeDirs(dir))
        {
            if (FsUtil.IsReparse(sub)) continue;
            CollectExes(sub, depth + 1, set, ref budget);
        }
    }
}
