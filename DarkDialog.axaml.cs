using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace ByeByeBit;

/// <summary>Тёмный модальный диалог с произвольными кнопками. Возвращает индекс нажатой кнопки или −1.</summary>
public partial class DarkDialog : Window
{
    private int _result = -1;

    public DarkDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    public static async Task<int> Ask(Window? owner, string title, string message, string? details, string[] buttons,
        int accentIndex = 0, bool danger = false)
    {
        var dialog = new DarkDialog();
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        if (!string.IsNullOrWhiteSpace(details))
        {
            dialog.DetailsText.Text = details;
            dialog.DetailsBorder.IsVisible = true;
        }

        for (int i = 0; i < buttons.Length; i++)
        {
            var button = new Button
            {
                Content = buttons[i],
                Margin = new Thickness(8, 4, 0, 0),
                MinWidth = 110,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };
            if (i == accentIndex)
            {
                button.Classes.Add("white");
                if (danger) button.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#B3261E"));
                button.IsDefault = true;
            }
            int index = i;
            button.Click += (_, _) =>
            {
                dialog._result = index;
                dialog.Close();
            };
            dialog.ButtonsPanel.Children.Add(button);
        }

        if (owner != null && owner.IsVisible)
            await dialog.ShowDialog(owner);
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var tcs = new TaskCompletionSource();
            dialog.Closed += (_, _) => tcs.TrySetResult();
            dialog.Show();
            await tcs.Task;
        }
        return dialog._result;
    }
}
