using Avalonia;

namespace ByeByeBit;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        // окно закрыто — гарантированно завершаем процесс, чтобы ничего не осталось висеть в фоне
        Environment.Exit(0);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        // BYEBYEBIT_RENDER=gpu — отрисовка через видеокарту (ANGLE), по умолчанию — программная
        var gpu = string.Equals(Environment.GetEnvironmentVariable("BYEBYEBIT_RENDER"), "gpu", StringComparison.OrdinalIgnoreCase);
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                RenderingMode = gpu
                    ? new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software }
                    : new[] { Win32RenderingMode.Software },
            })
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 16 * 1024 * 1024 })
            .LogToTrace();
    }
}
