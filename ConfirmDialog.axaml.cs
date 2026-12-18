using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NetRadioLinux;

/// <summary>Ja/Nein-Abfrage und einfache Meldung (Ersatz für den TaskDialog der Windows-Fassung).</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    /// <summary>Zeigt die Abfrage modal; true, wenn der erste Knopf („Yes“ bzw. <paramref name="yesText"/>) gewählt wurde.</summary>
    public static async Task<bool> AskAsync(Window owner, string heading, string message, string yesText = "Yes", string noText = "No")
    {
        var dialog = new ConfirmDialog();
        dialog.HeadingText.Text = heading;
        dialog.MessageText.Text = message;
        dialog.YesButton.Content = yesText;
        dialog.NoButton.Content = noText;
        return await dialog.ShowModalAsync<bool>(owner);
    }

    /// <summary>Meldung mit nur einem Knopf „OK“.</summary>
    public static async Task ShowMessageAsync(Window owner, string heading, string message)
    {
        var dialog = new ConfirmDialog();
        dialog.HeadingText.Text = heading;
        dialog.MessageText.Text = message;
        dialog.YesButton.Content = "OK";
        dialog.NoButton.IsVisible = false;
        await dialog.ShowModalAsync<bool>(owner);
    }

    private void YesButton_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void NoButton_Click(object? sender, RoutedEventArgs e) => Close(false);
}
