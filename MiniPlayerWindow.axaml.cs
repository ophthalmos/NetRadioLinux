using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NetRadioLinux;

/// <summary>Kleines Fenster ohne Rahmen statt des Hauptfensters (wie frmMiniPlayer der Windows-Fassung). Es bedient nur;
/// Wiedergabe, Lautstärke und Senderwahl erledigt das Hauptfenster über die Ereignisse.</summary>
public partial class MiniPlayerWindow : Window
{
    private static readonly Bitmap RestoreActive = Load("18_restore1.png");
    private static readonly Bitmap RestoreHover = Load("18_restore2.png");
    private static readonly Bitmap RestoreInactive = Load("18_restore3.png");
    private static readonly Bitmap CloseImage = Load("18_close.png");

    private readonly DispatcherTimer _volumeTipTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _updating;     // Senderliste wird vom Hauptfenster gesetzt: keine Auswahl melden
    private bool _pointerOnRestore;
    private bool _shiftDown;

    /// <summary>true erlaubt das Schließen (Programmende); sonst führt Schließen zurück zum Hauptfenster.</summary>
    public bool AllowClose { get; set; }

    public event Action? ShowMainRequested;
    public event Action? ExitRequested;
    public event Action? PlayPauseRequested;
    public event Action? ReloadRequested;
    public event Action<StationItem>? StationSelected;
    public event Action<int>? VolumeRequested;       // neue Lautstärke 0…100
    public event Action<Key>? FunctionKeyPressed;    // F4, F5 und F12 zeigen das Hauptfenster mit dem Reiter

    public MiniPlayerWindow()
    {
        InitializeComponent();
        _volumeTipTimer.Tick += (_, _) =>
        {
            _volumeTipTimer.Stop();
            ToolTip.SetIsOpen(VolumeBar, false);
            ToolTip.SetTip(VolumeBar, "Volume (+/–)");
        };
        // Tasten vor den Steuerelementen auswerten, wie im Hauptfenster (Leertaste schaltet Play/Pause)
        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, Window_PreviewKeyUp, RoutingStrategies.Tunnel);
    }

    private static Bitmap Load(string name) => new(AssetLoader.Open(new Uri("avares://NetRadioLinux/Assets/" + name)));

    // ==== Anzeige (vom Hauptfenster gesetzt) ====

    public void SetSong(string text)
    {
        SongText.Text = text;
        ToolTip.SetTip(SongText, text); // langer Titel: ganz im Tooltip
    }

    public void SetPlayState(bool playing, bool paused)
    {
        PlayImage.IsVisible = !playing;
        PauseImage.IsVisible = playing;
        PlayPauseButton.Classes.Set("paused", paused);
    }

    public void SetStations(IReadOnlyList<StationItem> stations, StationItem? current)
    {
        _updating = true;
        StationCombo.ItemsSource = stations;
        StationCombo.SelectedItem = current is not null && stations.Contains(current) ? current : null;
        _updating = false;
    }

    public void SetCurrent(StationItem? current)
    {
        _updating = true;
        StationCombo.SelectedItem = current;
        _updating = false;
    }

    public void SetVolume(int value) => VolumeBar.Value = value;

    public void SetLevels(double left, double right) => Level.SetLevels(left, right);

    public void ClearLevels() => Level.Clear();

    public void SetPinned(bool pinned)
    {
        Topmost = pinned;
        PinButton.Classes.Set("pinned", pinned);
        PinOutImage.IsVisible = !pinned;
        PinPushImage.IsVisible = pinned;
    }

    // ==== Fenster ====

    private void Window_Activated(object? sender, EventArgs e)
    {
        TitleBar.Classes.Set("active", true);
        UpdateRestoreButton();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        TitleBar.Classes.Set("active", false);
        _shiftDown = false;
        UpdateRestoreButton();
    }

    /// <summary>Schließen (Alt+F4 oder über die Fensterleiste) führt zurück zum Hauptfenster, wie in der Windows-Fassung.</summary>
    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (AllowClose) { return; }
        e.Cancel = true;
        ShowMainRequested?.Invoke();
    }

    /// <summary>Verschieben durch Ziehen an einer freien Stelle (das Fenster hat keine Titelleiste).</summary>
    private void Drag_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && (source is Button || source.FindAncestorOfType<Button>() is not null || source.FindAncestorOfType<ComboBox>() is not null)) { return; }
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1) { BeginMoveDrag(e); }
    }

    private void TitleBar_DoubleTapped(object? sender, TappedEventArgs e) => ShowMainRequested?.Invoke();

    private void Window_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (StationCombo.IsDropDownOpen) { return; }
        ChangeVolume(e.Delta.Y > 0 ? 2 : -2);
        e.Handled = true;
    }

    // ==== Knöpfe und Menü ====

    private void RestoreButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_shiftDown) { ExitRequested?.Invoke(); } // Umschalt+Klick beendet das Programm
        else { ShowMainRequested?.Invoke(); }
    }

    private void RestoreButton_PointerEntered(object? sender, PointerEventArgs e)
    {
        _pointerOnRestore = true;
        _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        UpdateRestoreButton();
    }

    private void RestoreButton_PointerExited(object? sender, PointerEventArgs e)
    {
        _pointerOnRestore = false;
        UpdateRestoreButton();
    }

    /// <summary>Symbol wie in der Windows-Fassung: hervorgehoben unter der Maus, blass im inaktiven Fenster, mit gedrückter
    /// Umschalttaste ein Kreuz (Programm beenden).</summary>
    private void UpdateRestoreButton()
    {
        RestoreImage.Source = _shiftDown ? CloseImage : _pointerOnRestore ? RestoreHover : IsActive ? RestoreActive : RestoreInactive;
        ToolTip.SetTip(RestoreButton, _shiftDown ? "Quit Application" : "Main Window (Esc)");
    }

    private void PlayPauseButton_Click(object? sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke();

    private void ReloadButton_Click(object? sender, RoutedEventArgs e) => ReloadRequested?.Invoke();

    private void PinButton_Click(object? sender, RoutedEventArgs e) => SetPinned(!Topmost);

    private void StationCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updating || StationCombo.SelectedItem is not StationItem station) { return; }
        StationSelected?.Invoke(station);
        if (!StationCombo.IsDropDownOpen) { PlayPauseButton.Focus(); }
    }

    private async void GoogleMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        var title = SongText.Text?.Trim();
        if (string.IsNullOrEmpty(title) || title == "NetRadio") { return; }
        await Launcher.LaunchUriAsync(new Uri("https://www.google.com/search?q=" + Uri.EscapeDataString(title)));
    }

    private async void CopyMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(SongText.Text) && Clipboard is not null) { await Clipboard.SetTextAsync(SongText.Text); }
    }

    private void CloseMenuItem_Click(object? sender, RoutedEventArgs e) => ShowMainRequested?.Invoke();

    private void ExitMenuItem_Click(object? sender, RoutedEventArgs e) => ExitRequested?.Invoke();

    // ==== Lautstärke ====

    private void VolumeBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Pointer.Capture(VolumeBar);
        SetVolumeFromPointer(e);
        e.Handled = true; // nicht verschieben
    }

    private void VolumeBar_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (e.GetCurrentPoint(VolumeBar).Properties.IsLeftButtonPressed) { SetVolumeFromPointer(e); }
    }

    private void VolumeBar_PointerReleased(object? sender, PointerReleasedEventArgs e) => e.Pointer.Capture(null);

    private void SetVolumeFromPointer(PointerEventArgs e)
    {
        var width = VolumeBar.Bounds.Width;
        if (width <= 0) { return; }
        VolumeRequested?.Invoke(Math.Clamp((int)Math.Round(e.GetPosition(VolumeBar).X / width * 100), 0, 100));
        ShowVolumeTip();
    }

    private void ChangeVolume(int delta)
    {
        VolumeRequested?.Invoke(Math.Clamp((int)VolumeBar.Value + delta, 0, 100));
        ShowVolumeTip();
    }

    /// <summary>„Volume 80%“ kurz am Lautstärkebalken zeigen (wie der Tooltip der Windows-Fassung).</summary>
    private void ShowVolumeTip()
    {
        ToolTip.SetTip(VolumeBar, $"Volume {(int)VolumeBar.Value}%");
        ToolTip.SetIsOpen(VolumeBar, true);
        _volumeTipTimer.Stop();
        _volumeTipTimer.Start();
    }

    // ==== Tasten wie in der Windows-Fassung ====

    private void Window_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift && !_shiftDown)
        {
            _shiftDown = true;
            UpdateRestoreButton();
        }
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var comboFocused = StationCombo.IsKeyboardFocusWithin;
        switch (e.Key)
        {
            case Key.Escape when !StationCombo.IsDropDownOpen:
                if (shift) { ExitRequested?.Invoke(); }
                else { ShowMainRequested?.Invoke(); }
                break;
            case Key.Q when e.KeyModifiers == KeyModifiers.Control:
                ExitRequested?.Invoke();
                break;
            case Key.F2:
            case Key.Enter when shift:
            case Key.Down when e.KeyModifiers == KeyModifiers.Alt:
                StationCombo.Focus();
                StationCombo.IsDropDownOpen = !StationCombo.IsDropDownOpen || e.Key == Key.Down;
                break;
            case Key.F4 or Key.F5 or Key.F12 when e.KeyModifiers == KeyModifiers.None:
                FunctionKeyPressed?.Invoke(e.Key);
                break;
            case Key.Space when !comboFocused:
                PlayPauseRequested?.Invoke();
                break;
            case Key.Add or Key.OemPlus when !comboFocused:
                ChangeVolume(1);
                break;
            case Key.Subtract or Key.OemMinus when !comboFocused:
                ChangeVolume(-1);
                break;
            case Key.Home when !comboFocused:
                SetPinned(!Topmost);
                break;
            case Key.Back when !comboFocused:
                ReloadRequested?.Invoke();
                break;
            case >= Key.D1 and <= Key.D9 when !comboFocused && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                SelectIndex(e.Key - Key.D1);
                break;
            case >= Key.NumPad1 and <= Key.NumPad9 when !comboFocused:
                SelectIndex(e.Key - Key.NumPad1);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Window_PreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift && _shiftDown)
        {
            _shiftDown = false;
            UpdateRestoreButton();
        }
    }

    /// <summary>1–9 wählt den n-ten Eintrag der Senderliste (wie in der Windows-Fassung, nicht die Knopfnummer).</summary>
    private void SelectIndex(int index)
    {
        if (index < StationCombo.ItemCount) { StationCombo.SelectedIndex = index; }
    }
}
