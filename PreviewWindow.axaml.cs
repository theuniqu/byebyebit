using Avalonia.Controls;
using Avalonia.Interactivity;
using ByeByeBit.Core;
using ByeByeBit.Models;

namespace ByeByeBit;

public sealed class PreviewGroup
{
    public string Title { get; init; } = "";
    public int Count => Items.Count;
    public List<LeftoverItem> Items { get; init; } = new();
}

/// <summary>Предпросмотр найденных хвостов с галочками, сгруппированный по категориям.</summary>
public partial class PreviewWindow : Window
{
    private readonly List<LeftoverItem> _items = new();
    private readonly bool _dry;
    private bool _bulk;

    public PreviewWindow()
    {
        InitializeComponent();
    }

    public PreviewWindow(string subject, List<LeftoverItem> items, bool dryRun) : this()
    {
        _items = items;
        _dry = dryRun;
        GroupsList.ItemsSource = items
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Display, StringComparer.OrdinalIgnoreCase)
            .GroupBy(i => i.Category)
            .Select(g => new PreviewGroup { Title = g.First().CategoryTitle, Items = g.ToList() })
            .ToList();
        TitleText.Text = $"Нашёл {items.Count} хвостов у {subject}";
        DryBanner.IsVisible = dryRun;
        foreach (var item in items) item.PropertyChanged += (_, _) => UpdateSummary();
        UpdateSummary();
    }

    public async Task<bool> ShowAsync(Window owner) => await ShowDialog<bool?>(owner) == true;

    private void UpdateSummary()
    {
        var chosen = _items.Where(i => i.IsChecked).ToList();
        int keptSaves = _items.Count(i => i.IsProtected && !i.IsChecked);
        SummaryText.Text = $"Отмечено {chosen.Count} из {_items.Count} · ~{Fmt.Size(chosen.Sum(i => i.SizeBytes))} · сохранений под защитой: {keptSaves}";
        DeleteButtonText.Text = _dry ? $"Прогнать тест ({chosen.Count}) →" : $"Снести отмеченное ({chosen.Count}) →";
        DeleteButton.IsEnabled = chosen.Count > 0;
    }

    private async void Item_Changed(object? sender, RoutedEventArgs e)
    {
        if (_bulk || sender is not CheckBox { Tag: LeftoverItem item }) return;
        if (!item.IsProtected || !item.IsChecked || item.ProtectionOverridden) return;

        int choice = await DarkDialog.Ask(this, "Это похоже на сохранения",
            $"«{item.Display}»\n\n{item.Note}.\n\nЕсли удалить — прогресс в игре, профили или настройки пропадут без возврата " +
            "(если у игры нет облачной копии). Точно включить этот пункт в удаление?",
            null, new[] { "Да, удалить и это", "Нет, оставить" }, 1);
        if (choice == 0) item.ProtectionOverridden = true;
        else item.IsChecked = false;
    }

    private void CheckAll_Click(object? sender, RoutedEventArgs e)
    {
        _bulk = true;
        foreach (var item in _items)
            if (!item.IsProtected || item.ProtectionOverridden)
                item.IsChecked = true;
        _bulk = false;
    }

    private void UncheckAll_Click(object? sender, RoutedEventArgs e)
    {
        _bulk = true;
        foreach (var item in _items) item.IsChecked = false;
        _bulk = false;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_items.Any(i => i.IsChecked)) Close(true);
    }
}
