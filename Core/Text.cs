using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ByeByeBit.Core;

public static class Fmt
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Size(long bytes)
    {
        if (bytes <= 0) return "0 Б";
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double value = bytes;
        int i = 0;
        while (value >= 1024 && i < units.Length - 1)
        {
            value /= 1024;
            i++;
        }
        if (i == 0) return bytes + " Б";
        string format = value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00";
        return value.ToString(format, Ru) + " " + units[i];
    }

    public static string SafeFileName(string text, int maxLength = 60)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var ch in text)
            sb.Append(invalid.Contains(ch) || char.IsWhiteSpace(ch) ? '_' : ch);
        var result = Regex.Replace(sb.ToString(), "_{2,}", "_").Trim('_', '.');
        if (result.Length > maxLength) result = result[..maxLength];
        return result.Length == 0 ? "app" : result;
    }

    public static string Shorten(string text, int max = 90)
    {
        if (text.Length <= max) return text;
        int head = max / 2 - 2;
        return text[..head] + " … " + text[^(max - head - 3)..];
    }
}

/// <summary>Нормализация имён программ, папок и издателей для поиска хвостов.</summary>
public static class Names
{
    private static readonly Regex Brackets = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.Compiled);
    private static readonly Regex Bits = new(@"(?<![a-z0-9])(x64|x86|x86_64|amd64|arm64|win64|win32|64[- ]?bit|32[- ]?bit)(?![a-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TrailingVersion = new(@"[\s_\-]+v?\d+(?:[.\-_]\d+)+[a-z0-9.\-+]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TrailingNumber = new(@"\s+v?\d+\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Marks = new("[®™©]", RegexOptions.Compiled);
    private static readonly Regex VersionOnly = new(@"^v?\d+([._\-]?\d+)*[a-z]?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LegalSuffix = new(
        @"[\s,.]+(inc|llc|ltd|limited|corp|corporation|co|company|gmbh|s\.?a|s\.?r\.?o|s\.?r\.?l|ag|oy|ab|b\.?v|plc|pty|spa|kk|ltda|sas|sp\.?\s?z\s?o\.?o)\.?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StudioSuffix = new(
        @"[\s,.]+(games|game studios|studios?|entertainment|interactive|software|technologies|technology|digital|productions?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Слова, по которым искать хвосты нельзя: слишком общие, совпадут с чужими папками.</summary>
    public static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "microsoft", "windows", "common", "commonfiles", "program", "programs", "programfiles", "programfilesx86",
        "programdata", "update", "updates", "updater", "setup", "install", "installer", "installers", "uninstall",
        "uninstaller", "launcher", "launchers", "game", "games", "system", "system32", "data", "temp", "tmp",
        "cache", "caches", "app", "apps", "application", "applications", "software", "driver", "drivers", "tool",
        "tools", "bin", "lib", "libs", "x64", "x86", "win64", "win32", "package", "packages", "runtime", "runtimes",
        "redist", "redistributable", "redistributables", "users", "user", "default", "public", "local", "roaming",
        "locallow", "documents", "desktop", "downloads", "logs", "log", "crash", "crashes", "crashdumps", "config",
        "configs", "settings", "plugins", "plugin", "resources", "assets", "content", "client", "server", "service",
        "services", "helper", "main", "start", "run", "shared", "new", "test", "demo", "beta", "free", "pro", "lite",
        "portable", "nvidia", "amd", "intel", "google", "apple", "oracle", "mozilla", "unity", "unrealengine",
        "directx", "vulkan", "opengl", "dotnet", "net", "framework", "engine", "binaries", "saved", "saves",
        "profiles", "steamapps", "common", "library", "media", "video", "audio", "music", "images", "files",
        "home", "web", "online", "desktopapp", "studio", "edition", "standard", "professional", "ultimate",
    };

    public static string Norm(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>«Mozilla Firefox (x64 en-US) 120.0.1» → «Mozilla Firefox».</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = Marks.Replace(text, "");
        s = Brackets.Replace(s, " ");
        s = Bits.Replace(s, " ");
        s = TrailingVersion.Replace(s, "");
        s = Regex.Replace(s, @"\s{2,}", " ");
        return s.Trim(' ', '-', '_', '.', ',');
    }

    /// <summary>То же, что Clean, плюс срезает хвостовой номер: «Adobe Photoshop 2024» → «Adobe Photoshop».</summary>
    public static string CleanNoNumber(string? text) => TrailingNumber.Replace(Clean(text), "").Trim();

    public static bool LooksLikeVersion(string text) => VersionOnly.IsMatch(text);

    public static bool IsUsableKey(string normalized) =>
        normalized.Length >= 3 && !Generic.Contains(normalized) && !LooksLikeVersion(normalized);

    public static IEnumerable<string> PublisherKeys(string? publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher)) yield break;
        var raw = Norm(publisher);
        if (IsUsableKey(raw)) yield return raw;

        var p = Marks.Replace(publisher, "").Trim();
        string previous;
        do
        {
            previous = p;
            p = LegalSuffix.Replace(p, "").Trim();
        }
        while (p != previous);

        var n1 = Norm(p);
        if (n1 != raw && IsUsableKey(n1)) yield return n1;

        var n2 = Norm(StudioSuffix.Replace(p, "").Trim());
        if (n2 != n1 && n2 != raw && n2.Length >= 4 && IsUsableKey(n2)) yield return n2;
    }
}

/// <summary>Сопоставление имени папки/ключа с удаляемой программой.</summary>
public sealed class Matcher
{
    public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> PublisherKeys { get; } = new(StringComparer.Ordinal);

    public void AddKey(string? raw)
    {
        var n = Names.Norm(raw);
        if (Names.IsUsableKey(n)) Keys.Add(n);
    }

    /// <summary>Совпадение: точное или по началу имени, если общая часть ≥ 75 % длины (Discord ↔ DiscordApp и т. п.).</summary>
    public bool Match(string name)
    {
        var n = Names.Norm(name);
        if (!Names.IsUsableKey(n)) return false;
        foreach (var key in Keys)
        {
            if (n == key) return true;
            if (key.Length < 5 || n.Length < 5) continue;
            var (shorter, longer) = n.Length < key.Length ? (n, key) : (key, n);
            if (longer.StartsWith(shorter, StringComparison.Ordinal) && (double)shorter.Length / longer.Length >= 0.75)
                return true;
        }
        return false;
    }

    public bool MatchExact(string name)
    {
        var n = Names.Norm(name);
        return Names.IsUsableKey(n) && Keys.Contains(n);
    }

    public bool IsPublisher(string name)
    {
        var n = Names.Norm(name);
        return n.Length >= 3 && PublisherKeys.Contains(n);
    }
}
