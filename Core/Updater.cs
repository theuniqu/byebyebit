using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ByeByeBit.Core;

public sealed class UpdateInfo
{
    public Version Version { get; init; } = new(0, 0);
    public string Tag { get; init; } = "";
    public string Notes { get; init; } = "";
    public string DownloadUrl { get; init; } = "";
    public long Size { get; init; }
    public string? Sha256 { get; init; }
    public string PageUrl { get; init; } = "";
}

/// <summary>
/// Обновления через GitHub Releases: последний релиз → установщик ByeByeBit_Setup_*.exe →
/// тихая установка поверх и перезапуск.
/// </summary>
public static class Updater
{
    public const string Repo = "theuniqu/byebyebit";
    public static string ReleasesPage => $"https://github.com/{Repo}/releases";

    private static readonly HttpClient Http = CreateClient();

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionText => CurrentVersion.ToString(3);

    private const string UninstallKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B1E4C2A-8F3D-4E57-9B0A-2C7D5E1F9A34}_is1";

    /// <summary>Запущена ли установленная копия (а не портативный exe или тестовая сборка). Автообновление — только для неё.</summary>
    public static bool IsInstalledCopy
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.RegistryKey
                    .OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                    .OpenSubKey(UninstallKey);
                var location = key?.GetValue("InstallLocation") as string;
                return !string.IsNullOrWhiteSpace(location) &&
                       FsUtil.SamePath(location, AppContext.BaseDirectory);
            }
            catch
            {
                return false;
            }
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ByeByeBit-Updater", CurrentVersionText));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>Новая версия, если она есть. null — обновлений нет или GitHub недоступен.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;

            var tag = root.GetProperty("tag_name").GetString() ?? "";
            var m = Regex.Match(tag, @"(\d+)\.(\d+)(?:\.(\d+))?");
            if (!m.Success) return null;
            var version = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
            if (version <= CurrentVersion) return null;

            string? url = null;
            long size = 0;
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (!Regex.IsMatch(name, @"^ByeByeBit_Setup_.*\.exe$", RegexOptions.IgnoreCase)) continue;
                url = asset.GetProperty("browser_download_url").GetString();
                size = asset.GetProperty("size").GetInt64();
                break;
            }
            if (url == null || !IsTrustedUrl(url)) return null;

            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var sha = Regex.Match(notes, @"SHA256:\s*([0-9a-fA-F]{64})");
            notes = Regex.Replace(notes, @"(?im)^\s*SHA256:.*$", "").Trim();

            return new UpdateInfo
            {
                Version = version,
                Tag = tag,
                Notes = notes,
                DownloadUrl = url,
                Size = size,
                Sha256 = sha.Success ? sha.Groups[1].Value.ToLowerInvariant() : null,
                PageUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage,
            };
        }
        catch
        {
            return null; // нет интернета, лимит API и т. п. — молча пропускаем
        }
    }

    private static bool IsTrustedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        u.AbsolutePath.StartsWith($"/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Скачивает установщик, сверяет SHA256 и запускает тихую установку поверх. После вызова приложение нужно закрыть.</summary>
    public static async Task DownloadAndRunAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ByeByeBit_Update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"ByeByeBit_Setup_{info.Version.ToString(3)}.exe");

        using (var response = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? info.Size;
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(file);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        if (info.Sha256 != null)
        {
            await using var stream = File.OpenRead(file);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
            if (hash != info.Sha256)
            {
                File.Delete(file);
                throw new InvalidOperationException("Контрольная сумма обновления не совпала — файл не запущен.");
            }
        }

        Process.Start(new ProcessStartInfo(file, "/SILENT /SUPPRESSMSGBOXES /NORESTART")
        {
            UseShellExecute = true,
        });
    }
}
