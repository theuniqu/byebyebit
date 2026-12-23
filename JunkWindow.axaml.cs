using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ByeByeBit.Core;

namespace ByeByeBit;

/// <summary>Очистка системного мусора: анализ по категориям → галочки → очистка.</summary>
public partial class JunkWindow : Window
{
    private readonly List<JunkCategory> _cats = JunkCleaner.Build();
    private readonly bool _dry;
    private readonly CancellationTokenSource _cts = new();
    private bool _busy;

    /// <summary>Сколько освобождено за время работы окна (для строки состояния главного окна).</summary>
    public long FreedTotal { get; private set; }

    public JunkWindow()
    {
        InitializeComponent();
    }

    public JunkWindow(bool dryRun) : this()
    {
        _dry = dryRun;
        CatList.ItemsSource = _cats;
        DryBanner.IsVisible = dryRun;
        var old = JunkCleaner.WindowsOld();
        if (old != null)
        {
            OldBanner.IsVisible = true;
            OldText.Text = "Есть Windows.old — не трогаю: там могут быть ваши старые файлы. " +
                           "Удаляется в «Параметры → Память → Временные файлы».";
        }
        foreach (var c in _cats) c.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(JunkCategory.IsChecked) or nameof(JunkCategory.SizeBytes)) UpdateSummary(); };
        Opened += async (_, _) => await ScanAsync();
        Closing += (_, e) =>
        {
            if (_busy) e.Cancel = true; // посреди очистки окно не закрываем
            else _cts.Cancel();
        };
        UpdateSummary();
    }

    private void SetBusy(bool busy, string? text = null)
    {
        _busy = busy;
        Busy.IsVisible = busy;
        ScanButton.IsEnabled = !busy;
        CleanButton.IsEnabled = !busy;
        CloseButton.IsEnabled = !busy;
        if (text != null) SummaryText.Text = text;
    }

    private async Task ScanAsync()
    {
        SetBusy(true, "Считаю, сколько мусора накопилось...");
        foreach (var c in _cats) c.State = "";
        var ct = _cts.Token;
        await Task.Run(() =>
        {
            foreach (var c in _cats)
            {
                if (ct.IsCancellationRequested) return;
                JunkCleaner.Measure(c, ct);
            }
        });
        SetBusy(false);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_busy) return;
        var chosen = _cats.Where(c => c.IsChecked).ToList();
        long size = chosen.Sum(c => c.SizeBytes ?? 0);
        SummaryText.Text = $"Отмечено {chosen.Count} из {_cats.Count} · можно освободить ~{Fmt.Size(size)}" +
                           (chosen.Any(c => c.Kind == JunkKind.ComponentStore) ? " + WinSxS" : "");
        CleanButtonText.Text = _dry ? "Только посчитать (тест)" : $"Очистить ~{Fmt.Size(size)} →";
        CleanButton.IsEnabled = chosen.Count > 0;
    }

    private async void Scan_Click(object? sender, RoutedEventArgs e) => await ScanAsync();

    private async void Clean_Click(object? sender, RoutedEventArgs e)
    {
        var chosen = _cats.Where(c => c.IsChecked).ToList();
        if (chosen.Count == 0) return;
        if (_dry)
        {
            await DarkDialog.Ask(this, "Тестовый прогон",
                "Включён Dry Run, поэтому ничего не удаляю. Выключи «Тестовый прогон» в главном окне, чтобы очистить по-настоящему.",
                string.Join("\n", chosen.Select(c => $"{c.Title}: {c.SizeText}")), new[] { "Ясно" });
            return;
        }

        var warnings = chosen.Where(c => c.HasWarning).Select(c => "• " + c.Title + ": " + c.Warning).ToList();
        int choice = await DarkDialog.Ask(this, "Очистить выбранное?",
            "Удалённые временные файлы не восстанавливаются." + (warnings.Count > 0 ? "\n\n" + string.Join("\n", warnings) : ""),
            string.Join("\n", chosen.Select(c => $"{c.Title} — {c.SizeText}")),
            new[] { "Очистить", "Отмена" }, 0, danger: true);
        if (choice != 0) return;

        long freeBefore = JunkCleaner.FreeSpace();
        long freed = 0;
        var ct = _cts.Token;
        SetBusy(true);
        foreach (var c in chosen)
        {
            if (ct.IsCancellationRequested) break;
            SummaryText.Text = $"Чищу: {c.Title}" + (c.Kind == JunkKind.ComponentStore ? " (это надолго, 5–15 минут)..." : "...");
            c.State = "чищу...";
            try
            {
                long f = await Task.Run(() => JunkCleaner.Clean(c, ct));
                freed += f;
                c.State = $"освобождено {Fmt.Size(f)} · {c.State}";
            }
            catch (Exception ex)
            {
                c.State = "ошибка: " + ex.Message;
            }
        }
        FreedTotal += freed;
        long gained = Math.Max(0, JunkCleaner.FreeSpace() - freeBefore);
        SetBusy(false);
        foreach (var c in chosen)
            if (c.Kind != JunkKind.ComponentStore) await Task.Run(() => JunkCleaner.Measure(c, ct));
        UpdateSummary();
        SummaryText.Text = $"Готово: удалено {Fmt.Size(freed)}, на диске {JunkCleaner.SystemDrive.TrimEnd('\\')} свободно больше на {Fmt.Size(gained)}.";
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
