using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NetRadioLinux;

/// <summary>Ja/Nein-Abfrage (Ersatz für den TaskDialog der Windows-Fassung).</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    /// <summary>Zeigt die Abfrage modal; true bei „Yes“.</summary>
    public static async Task<bool> AskAsync(Window owner, string heading, string message)
    {
        var dialog = new ConfirmDialog();
        dialog.HeadingText.Text = heading;
        dialog.MessageText.Text = message;
        return await dialog.ShowDialog<bool>(owner);
    }

    private void YesButton_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void NoButton_Click(object? sender, RoutedEventArgs e) => Close(false);
}
