using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NetRadioLinux;

/// <summary>Häufigkeit der automatischen Update-Prüfung (Vorbild: BtnUpdateSettings_Click der Windows-Fassung).
/// Index wie dort: 0 = täglich, 1 = wöchentlich, 2 = monatlich, 3 = nie.</summary>
public partial class UpdateSettingsDialog : Window
{
    public UpdateSettingsDialog()
    {
        InitializeComponent();
    }

    /// <summary>Zeigt den Dialog modal; die gewählte Häufigkeit oder null bei „Cancel“.</summary>
    public static async Task<int?> ShowAsync(Window owner, int index)
    {
        var dialog = new UpdateSettingsDialog();
        var radios = dialog.Radios;
        radios[index is >= 0 and <= 3 ? index : 1].IsChecked = true;
        return await dialog.ShowModalAsync<int?>(owner);
    }

    private RadioButton[] Radios => [DailyRadio, WeeklyRadio, MonthlyRadio, NeverRadio];

    private void OkButton_Click(object? sender, RoutedEventArgs e)
    {
        var radios = Radios;
        for (var i = 0; i < radios.Length; i++)
        {
            if (radios[i].IsChecked == true)
            {
                Close(i);
                return;
            }
        }
        Close(null);
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(null);
}
