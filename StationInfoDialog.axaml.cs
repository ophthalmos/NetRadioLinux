using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace NetRadioLinux;

/// <summary>Angaben zu einem Suchergebnis (Vorbild: frmStationInfo der Windows-Fassung). Ergebnis: -1 = vorheriger Sender,
/// +1 = nächster Sender, 0 = schließen.</summary>
public partial class StationInfoDialog : Window
{
    private readonly CancellationTokenSource _cancel = new();
    private string _homepage = string.Empty;

    public StationInfoDialog()
    {
        InitializeComponent();
        Closed += (_, _) => _cancel.Cancel(); // laufenden Favicon-Abruf abbrechen
    }

    public static async Task<int> ShowAsync(Window owner, RadioStation station, int index, int total)
    {
        var dialog = new StationInfoDialog();
        dialog.Fill(station, index, total);
        return await dialog.ShowModalAsync<int>(owner);
    }

    private void Fill(RadioStation station, int index, int total)
    {
        Title = $"{index}/{total}";
        NameText.Text = station.DisplayName.Length > 0 ? station.DisplayName : "N.N.";
        _homepage = WebUrl.WithWebScheme(station.Homepage.Trim());
        HomepageText.Text = station.Homepage.Trim();
        HomepageLink.IsVisible = WebUrl.IsWebUrl(_homepage); // fremde Daten: nur http/https öffnen
        UrlBox.Text = station.Url;
        CountryText.Text = station.CountryCode;
        LanguageText.Text = station.Language;
        VotesText.Text = station.Votes.ToString();
        CodecText.Text = station.Codec.Length > 0 ? station.Codec : "unknown";
        BitrateText.Text = station.Bitrate > 0 ? station.Bitrate.ToString() : "unknown";
        PreviousButton.IsEnabled = index > 1;
        NextButton.IsEnabled = index < total;
        _ = LoadFaviconAsync(station.Favicon);
    }

    private async Task LoadFaviconAsync(string url)
    {
        var data = await RadioBrowser.LoadFaviconAsync(url, _cancel.Token);
        if (data is null || _cancel.IsCancellationRequested) { return; }
        try
        {
            using var stream = new MemoryStream(data);
            FaviconImage.Source = new Bitmap(stream);
            NoFaviconText.IsVisible = false;
        }
        catch (Exception) { /* kein lesbares Bild (z. B. SVG oder ICO mit fremdem Format): Platzhalter bleibt */ }
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.PageUp or Key.F3 when PreviousButton.IsEnabled: Close(-1); break;
            case Key.PageDown or Key.F4 when NextButton.IsEnabled: Close(1); break;
            case Key.Enter: Close(0); break;
            default: return;
        }
        e.Handled = true;
    }

    private async void HomepageLink_Click(object? sender, RoutedEventArgs e)
    {
        if (WebUrl.IsWebUrl(_homepage)) { await Launcher.LaunchUriAsync(new Uri(_homepage)); }
    }

    private void PreviousButton_Click(object? sender, RoutedEventArgs e) => Close(-1);

    private void NextButton_Click(object? sender, RoutedEventArgs e) => Close(1);

    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close(0);
}
