using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace NetRadioLinux;

/// <summary>Eingabe des Suchbegriffs für radio-browser.info (Vorbild: frmSearch der Windows-Fassung).</summary>
public partial class SearchDialog : Window
{
    public SearchDialog()
    {
        InitializeComponent();
    }

    /// <summary>Fragt den Suchbegriff ab; null bei Abbruch oder leerer Eingabe.</summary>
    public static async Task<string?> AskAsync(Window owner, int row, string currentName)
    {
        var dialog = new SearchDialog();
        dialog.RowText.Text = row.ToString();
        dialog.NameText.Text = currentName.Length > 0 ? currentName : "[empty]";
        var text = await dialog.ShowModalAsync<string?>(owner);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private void Window_Opened(object? sender, EventArgs e) => SearchBox.Focus();

    private void SearchButton_Click(object? sender, RoutedEventArgs e) => Close(SearchBox.Text);

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }

    private async void RadioBrowserLink_Click(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri("https://www.radio-browser.info"));
}
