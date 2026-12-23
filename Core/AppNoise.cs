using System.Text.RegularExpressions;
using ByeByeBit.Models;

namespace ByeByeBit.Core;

/// <summary>
/// Отсеивает из списка то, что не нужно видеть обычному человеку: среды выполнения, распространяемые пакеты,
/// SDK, драйверы и их части, служебные компоненты и пустые «папки без реестра».
/// </summary>
public static class AppNoise
{
    private static readonly Regex Noise = new(
        @"redistributable|\bruntime\b|runtimes\b|\bsdk\b|targeting pack|apphost|host fx|hostfx|\.net (host|runtime|toolset|templates)|" +
        @"\bmanifest\b|\bworkload\b|hotfix|security update|\bkb\d{6,}\b|update for |language pack|языковой пакет|" +
        @"\bdrivers?\b|драйвер|\bhal\b|aura sdk|prerequisites|webview2|visual c\+\+|vc_?redist|universal crt|" +
        @"windows software development kit|visual studio installer|update health tools|edge update|maintenance service|" +
        @"\bhelper\b|telemetry|\bcontainer\b|crash ?reporter|nvidia (backend|messagebus|install|platform controllers|" +
        @"virtual audio|frameview|hd audio|physx|watchdog|nvdlisr|shadowplay)|" +
        @"python \d[\d.]* (executables|test suite|documentation|add to path|pip bootstrap|standard library|tcl/tk|" +
        @"development libraries|core interpreter|utility scripts|launcher)|" +
        @"bonjour|steamworks common|epic online services|launcher prerequisites|gameinput|" +
        @"windows driver package|intel\(r\) (management|serial io|chipset)|amd (chipset|ryzen master driver)|" +
        @"^vs_|compatibility fix database|\bupdater\b|\bservice$|\bcompanion$|support notice|lighting effect add-on|" +
        @"^shelper$|^python launcher$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsNoise(InstalledApp app)
    {
        if (app.IsSystemComponent) return true;
        if (Noise.IsMatch(app.Name)) return true;
        // папка без записи в реестре, где нет ни одной программы, — это не приложение
        if (app.IsOrphan && !HasExe(app.InstallLocation)) return true;
        return false;
    }

    private static bool HasExe(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        if (FsUtil.SafeFiles(dir, "*.exe").Length > 0) return true;
        foreach (var sub in FsUtil.SafeDirs(dir).Take(40))
            if (FsUtil.SafeFiles(sub, "*.exe").Length > 0) return true;
        return false;
    }
}
