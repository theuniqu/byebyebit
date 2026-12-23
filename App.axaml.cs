using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace ByeByeBit;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // кодовые страницы OEM (866) для вывода sc.exe / reg.exe / schtasks.exe
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        TaskScheduler.UnobservedTaskException += (_, e) => e.SetObserved();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // закрыл главное окно — программа завершается целиком, даже если открыто служебное окно
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Tray_Clicked(object? sender, EventArgs e) => ShowMainWindow();

    private void TrayOpen_Click(object? sender, EventArgs e) => ShowMainWindow();

    private void TrayExit_Click(object? sender, EventArgs e) => ExitCompletely();

    private void ShowMainWindow()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>Полный выход: закрываются окна, значок в трее и все фоновые задачи.</summary>
    public static void ExitCompletely()
    {
        try
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
        }
        catch
        {
            // всё равно выходим ниже
        }
        Environment.Exit(0);
    }
}
