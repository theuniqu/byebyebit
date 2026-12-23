using ByeByeBit.Models;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace ByeByeBit.Core;

/// <summary>Приложения Microsoft Store (MSIX/AppX) текущего пользователя: список и удаление через менеджер пакетов Windows.</summary>
public static class StoreApps
{
    public static List<InstalledApp> List()
    {
        var result = new List<InstalledApp>();
        PackageManager manager;
        try { manager = new PackageManager(); }
        catch { return result; }

        IEnumerable<Package> packages;
        try { packages = manager.FindPackagesForUser(string.Empty); }
        catch { return result; }

        foreach (var p in packages)
        {
            try
            {
                if (p.IsFramework || p.IsResourcePackage) continue;
                if (p.SignatureKind == PackageSignatureKind.System) continue;   // встроенные части Windows
                if (p.GetAppListEntries().Count == 0) continue;                // кодеки, рантаймы, расширения без окна

                var name = p.DisplayName;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                    name = p.Id.Name;

                string location = "";
                try { location = p.InstalledPath ?? ""; } catch { }

                var v = p.Id.Version;
                DateTime? date = null;
                try { date = p.InstalledDate.LocalDateTime; } catch { }

                result.Add(new InstalledApp
                {
                    Name = name,
                    Publisher = SafePublisher(p),
                    Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    InstallDate = date,
                    InstallLocation = location,
                    DisplayIcon = ResolveLogo(p) ?? "",
                    Source = "Microsoft Store · " + p.Id.FamilyName,
                    PackageFullName = p.Id.FullName,
                    PackageFamilyName = p.Id.FamilyName,
                });
            }
            catch
            {
                // битый пакет не должен ломать список
            }
        }
        return result;
    }

    private static string SafePublisher(Package p)
    {
        try { return p.PublisherDisplayName ?? ""; }
        catch { return ""; }
    }

    /// <summary>Логотип пакета: в манифесте путь без суффикса масштаба (StoreLogo.png), а на диске StoreLogo.scale-200.png.</summary>
    private static string? ResolveLogo(Package p)
    {
        try
        {
            var path = p.Logo?.LocalPath;
            if (string.IsNullOrEmpty(path)) return null;
            if (File.Exists(path)) return path;
            var dir = Path.GetDirectoryName(path);
            if (dir == null || !Directory.Exists(dir)) return null;
            var stem = Path.GetFileNameWithoutExtension(path);
            return Directory.GetFiles(dir, stem + "*" + Path.GetExtension(path))
                .Where(f => !f.Contains("contrast", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(FsUtil.FileSize)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Удаляет пакет у текущего пользователя. Возвращает текст ошибки или null.</summary>
    public static async Task<string?> RemoveAsync(string packageFullName)
    {
        try
        {
            var manager = new PackageManager();
            var result = await manager.RemovePackageAsync(packageFullName);
            return result.IsRegistered ? (result.ErrorText ?? "пакет остался зарегистрирован") : null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
