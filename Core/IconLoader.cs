using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ByeByeBit.Models;

namespace ByeByeBit.Core;

/// <summary>
/// Настоящая иконка программы: DisplayIcon из реестра → иконка игры Steam → главный exe.
/// Всё декодируется в маленький битмап (48 px), чтобы не держать в памяти большие картинки.
/// </summary>
public static class IconLoader
{
    private const int IconSize = 48;

    private static readonly Regex NoiseExe = new(
        @"^(unins\d*|uninst.*|uninstall.*|setup.*|install.*|update.*|updater|crash.*|.*crashhandler.*|helper|elevate.*|" +
        @"vc_?redist.*|dxsetup|ue4prereqsetup.*|easyanticheat.*|be(service|launcher).*|notification_helper|7z.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    public static Task LoadAsync(IReadOnlyList<InstalledApp> apps, CancellationToken ct) =>
        Task.Run(() =>
        {
            foreach (var app in apps)
            {
                if (ct.IsCancellationRequested) return;
                Bitmap? icon = null;
                try { icon = Resolve(app); } catch { }
                if (icon != null) Dispatcher.UIThread.Post(() => app.Icon = icon);
            }
        }, ct);

    private static Bitmap? Resolve(InstalledApp app)
    {
        if (!string.IsNullOrWhiteSpace(app.DisplayIcon))
        {
            var (file, index) = ParseIconLocation(app.DisplayIcon);
            var img = FromFile(file, index);
            if (img != null) return img;
        }
        if (app.SteamAppId != null && Launchers.SteamPath != null)
        {
            var img = FromSteamCache(app.SteamAppId);
            if (img != null) return img;
        }
        if (app.InstallLocation.Length > 3 && Directory.Exists(app.InstallLocation) && !app.IsStoreApp)
        {
            var exe = PickMainExe(app);
            if (exe != null) return FromFile(exe, 0);
        }
        return null;
    }

    private static (string File, int Index) ParseIconLocation(string raw)
    {
        var s = Environment.ExpandEnvironmentVariables(raw.Trim());
        int index = 0;
        var m = Regex.Match(s, @",\s*(-?\d+)\s*$");
        if (m.Success)
        {
            index = int.Parse(m.Groups[1].Value);
            s = s[..m.Index];
        }
        return (s.Trim().Trim('"').Trim(), index);
    }

    private static Bitmap? FromFile(string file, int index)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return null;
        var key = file + "|" + index;
        lock (Sync)
            if (Cache.TryGetValue(key, out var cached)) return cached;

        var ext = Path.GetExtension(file).ToLowerInvariant();
        Bitmap? result = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" ? FromImage(file) : FromIconResource(file, index);

        lock (Sync) Cache[key] = result;
        return result;
    }

    private static Bitmap? FromImage(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return Bitmap.DecodeToWidth(stream, 64, BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap? FromSteamCache(string appId)
    {
        var cache = Path.Combine(Launchers.SteamPath!, "appcache", "librarycache");
        var old = Path.Combine(cache, appId + "_icon.jpg");
        if (File.Exists(old)) return FromImage(old);
        var dir = Path.Combine(cache, appId);
        if (!Directory.Exists(dir)) return null;
        var icon = FsUtil.SafeFiles(dir, "*.jpg")
            .Where(f => Regex.IsMatch(Path.GetFileNameWithoutExtension(f), "^[0-9a-f]{40}$"))
            .OrderBy(FsUtil.FileSize)
            .FirstOrDefault();
        return icon != null ? FromImage(icon) : null;
    }

    private static string? PickMainExe(InstalledApp app)
    {
        var dir = app.InstallLocation;
        var candidates = FsUtil.SafeFiles(dir, "*.exe").ToList();
        foreach (var sub in FsUtil.SafeDirs(dir).Take(30))
            candidates.AddRange(FsUtil.SafeFiles(sub, "*.exe"));
        candidates = candidates.Where(f => !NoiseExe.IsMatch(Path.GetFileNameWithoutExtension(f))).ToList();
        if (candidates.Count == 0) return null;
        var name = Names.Norm(Names.Clean(app.Name));
        var byName = candidates.FirstOrDefault(f =>
        {
            var n = Names.Norm(Path.GetFileNameWithoutExtension(f));
            return n.Length >= 3 && (name.StartsWith(n) || n.StartsWith(name));
        });
        return byName ?? candidates.OrderByDescending(FsUtil.FileSize).First();
    }

    // ─────────────── HICON → битмап (WinAPI, совместимо с NativeAOT) ───────────────

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string szFileName, int nIconIndex, int cxIcon, int cyIcon,
        IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr h, int c, out BITMAP pv);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    private static Bitmap? FromIconResource(string file, int index)
    {
        var handles = new IntPtr[1];
        try
        {
            if (index >= 0)
            {
                var ids = new uint[1];
                if (PrivateExtractIcons(file, index, IconSize, IconSize, handles, ids, 1, 0) == 0 || handles[0] == IntPtr.Zero)
                    ExtractIconEx(file, index, handles, null, 1);
            }
            else
            {
                ExtractIconEx(file, index, handles, null, 1);
            }
            return handles[0] == IntPtr.Zero ? null : HIconToBitmap(handles[0]);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (handles[0] != IntPtr.Zero) DestroyIcon(handles[0]);
        }
    }

    private static Bitmap? HIconToBitmap(IntPtr hIcon)
    {
        if (!GetIconInfo(hIcon, out var info)) return null;
        try
        {
            if (info.hbmColor == IntPtr.Zero) return null;
            GetObject(info.hbmColor, Marshal.SizeOf<BITMAP>(), out var bmp);
            int w = bmp.bmWidth, h = bmp.bmHeight;
            if (w <= 0 || h <= 0) return null;

            var header = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // сверху вниз
                biPlanes = 1,
                biBitCount = 32,
            };
            var pixels = new byte[w * h * 4];
            var dc = GetDC(IntPtr.Zero);
            try
            {
                if (GetDIBits(dc, info.hbmColor, 0, (uint)h, pixels, ref header, 0) == 0) return null;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, dc);
            }

            // старые иконки без альфы: всё прозрачно — делаем непрозрачными
            bool anyAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha)
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

            var bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            using (var fb = bitmap.Lock())
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(pixels, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
            }
            return bitmap;
        }
        finally
        {
            if (info.hbmColor != IntPtr.Zero) DeleteObject(info.hbmColor);
            if (info.hbmMask != IntPtr.Zero) DeleteObject(info.hbmMask);
        }
    }
}
