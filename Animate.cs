using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace ByeByeBit;

/// <summary>
/// Лёгкие одноразовые анимации на таймере кадров: ничего не крутится постоянно,
/// окно перерисовывается только пока анимация идёт.
/// </summary>
public static class Animate
{
    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    private static void Run(int ms, Action<double> step, Action? done = null)
    {
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            double t = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / ms);
            step(EaseOutCubic(t));
            if (t >= 1)
            {
                timer.Stop();
                done?.Invoke();
            }
        };
        step(0);
        timer.Start();
    }

    /// <summary>Сдвиг по вертикали (выезд панели).</summary>
    public static void Slide(TranslateTransform transform, double from, double to, int ms, Action? done = null) =>
        Run(ms, k => transform.Y = from + (to - from) * k, done);

    /// <summary>Появление: прозрачность 0 → 1 и подъём на несколько пикселей.</summary>
    public static void Appear(Control control, int ms = 320, double rise = 10, int delayMs = 0)
    {
        var shift = control.RenderTransform as TranslateTransform ?? new TranslateTransform();
        control.RenderTransform = shift;
        control.Opacity = 0;
        shift.Y = rise;
        void Go() => Run(ms, k =>
        {
            control.Opacity = k;
            shift.Y = rise * (1 - k);
        });
        if (delayMs <= 0) Go();
        else DispatcherTimer.RunOnce(Go, TimeSpan.FromMilliseconds(delayMs));
    }

    /// <summary>Число «набегает» от старого значения к новому.</summary>
    public static void CountUp(TextBlock block, double from, double to, Func<double, string> format, int ms = 650) =>
        Run(ms, k => block.Text = format(from + (to - from) * k));

    /// <summary>Плавное изменение угла дуги.</summary>
    public static void Sweep(Avalonia.Controls.Shapes.Arc arc, double to, int ms = 520)
    {
        double from = arc.SweepAngle;
        Run(ms, k => arc.SweepAngle = from + (to - from) * k);
    }

    /// <summary>Плавное изменение ширины (полосы).</summary>
    public static void Width(Control control, double to, int ms = 480)
    {
        double from = double.IsNaN(control.Width) ? 0 : control.Width;
        Run(ms, k => control.Width = from + (to - from) * k);
    }
}
