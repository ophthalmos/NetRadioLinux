using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NetRadioLinux;

public partial class MainWindow : Window
{
    private static readonly TimeSpan PauseLimit = TimeSpan.FromSeconds(30); // Server trennen pausierte Verbindungen nach etwa 30 s
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10); // so lange ohne Daten: Verbindung gilt als abgebrochen
    private static readonly int[] ReconnectDelays = [2, 5, 10, 20, 30]; // Sekunden bis zum nächsten Versuch, dann immer 30
    private static readonly int[] AudioRetryDelays = [2, 3, 5, 10, 10]; // Tonausgabe beim Start (Autostart) noch nicht bereit
    private const string ReconnectText = "◴ Trying to reconnect...";
    private const string FindStationsText = "Press <Ctrl+F> to find new radio stations."; // Wortlaut der Windows-Fassung
    private const int PlayerTab = 0, StationsTab = 1, HistoryTab = 2, SettingsTab = 3, HelpTab = 4, InfoTab = 5, SpectrumTab = 6, MiniPlayerTab = 7;

    private readonly Player _player = new();
    private readonly ObservableCollection<StationItem> _rows = [];
    private readonly DispatcherTimer _levelTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _spectrumTimer = new() { Interval = TimeSpan.FromMilliseconds(47) }; // ~21 Bilder/s wie in Windows
    private readonly float[] _fft = new float[1024];
    private readonly DispatcherTimer _dragScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private StationItem? _dragItem;           // Zeile unter dem Mausdruck (Kandidat fürs Verschieben)
    private bool _dragging;                   // Maus über die Schwelle bewegt: Zeile wird verschoben
    private Point _dragStart, _dragPoint;     // bezogen auf DropCanvas (deckt die Senderliste ab)
    private int _dropIndex = -1;              // Zielzeile: Einfügen vor dieser Zeile
    private (StationItem Item, bool Url)? _pendingEdit; // Klick auf die gewählte Zeile: beim Loslassen bearbeiten, wenn nicht gezogen
    private string? _updateUrl;               // gesetzt, sobald eine neuere Version gefunden ist: Knopf öffnet den Download
    private readonly Stopwatch _playTime = new();
    private AppSettings _settings = new();
    private StationItem? _current;            // gewählter Sender (spielt, verbindet, pausiert oder gestoppt)
    private int _playRequest;                 // zählt Abspielwünsche; ältere Antworten werden verworfen
    private string _infoBase = string.Empty;  // Formatzeile ohne Spielzeit
    private int _shownSeconds = -1;
    private DateTime? _pausedSince;
    private DateTime? _stalledSince;          // seit wann der Sender keine Daten mehr liefert
    private bool _connecting;                 // Verbindung wird (wieder) aufgebaut, noch kein Stream
    private string? _initError;
    private Mpris? _mpris;                    // Mediensteuerung des Desktops (nur unter Linux mit Sitzungsbus)
    private bool _closing;
    private bool _stationsChanged;
    private TextBlock? _displayLine;          // Anzeigezeile unter dem Rechtsklick (Copy to Clipboard)
    private StationItem? _editing;
    private (string Name, string Url) _editBackup;
    private readonly ObservableCollection<HistoryEntry> _history = [];
    private int _historySortColumn;           // 0 = Zeit, 1 = Sender, 2 = Titel
    private bool _historyAscending;           // Normalzustand: nach Zeit absteigend (neueste oben)
    private string? _lastTagText;             // zuletzt angezeigter Titel; Wiederholungen derselben Metadaten nicht protokollieren
    private TimeSpan _totalPlayed;            // Spielzeit der Sitzung ohne den laufenden Sender
    private int _previousTab;
    private string? _recordedFile;            // zuletzt beendete Aufnahme; steht anklickbar in der URL-Zeile
    private MiniPlayerWindow? _mini;
    private string _miniSong = "NetRadio";     // Titelzeile des MiniPlayers (wie labelD2 der Windows-Fassung)

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        if (Program.StartMini || _settings.StartMode == 1) { Opacity = 0; } // Start im MiniPlayer: Hauptfenster nicht aufblitzen lassen
        RestorePosition();
        _levelTimer.Tick += LevelTimer_Tick;
        _spectrumTimer.Tick += SpectrumTimer_Tick;
        // Tastenkürzel vor den Steuerelementen auswerten: Die Leertaste soll Play/Pause schalten, nicht den fokussierten Knopf
        // auslösen. Ein Tunnel-Handler lässt sich in XAML nicht eintragen.
        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);
        // Bewegen und Loslassen auch dann sehen, wenn ListBoxItem das Ereignis schon behandelt hat (in XAML nicht einstellbar)
        StationGrid.AddHandler(PointerMovedEvent, StationGrid_PointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        StationGrid.AddHandler(PointerReleasedEvent, StationGrid_PointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        _dragScrollTimer.Tick += DragScrollTimer_Tick;
    }

    // ==== Fenster ====

    private void Window_Opened(object? sender, EventArgs e)
    {
        Opened -= Window_Opened; // Avalonia meldet Opened bei jedem Show(), also auch bei der Rückkehr aus dem MiniPlayer
        foreach (var item in StationStore.Load()) { _rows.Add(item); }
        StationGrid.ItemsSource = _rows;
        RefreshStationButtons();
        SetVolume(_settings.Volume);
        HistoryList.ItemsSource = _history;
        LogHistoryCheck.IsChecked = _settings.LogHistory;
        AutosaveUpDown.Value = _settings.LogHistory ? Math.Clamp(_settings.SaveHistory, 0, 9) : 0;
        UpdateHistoryHeaders();
        UpdateHistoryButtons();

        _player.TagsChanged += Player_TagsChanged;
        _player.ConnectionLost += Player_ConnectionLost;
        _player.RecordingEnded += Player_RecordingEnded;
        _initError = _player.Init(_settings.OutputDevice);
        if (_initError is not null)
        {
            InfoText.Text = _initError;
            SetStatus(_initError);
        }
        else { SetStatus(StartStatus); }
        UpdatePlayButton();
        LoadSettingsTab();
        if (_initError is not null && _player.IsAvailable) { _ = RetryAudioAsync(); }

        // Sender beim Start: --play auf der Kommandozeile hat Vorrang vor „Autoplay“ (wie in der Windows-Fassung)
        var number = Program.StartStation ?? _settings.AutostartStation;
        if (number >= 1 && number <= Math.Min(_rows.Count, StationStore.MaxStations) && _rows[number - 1].IsValid)
        {
            _ = PlayStationAsync(_rows[number - 1]);
        }
        if (Opacity == 0) { Dispatcher.UIThread.Post(ShowMiniPlayer, DispatcherPriority.Background); }
        _ = StartMprisAsync();
        // Update-Prüfung je nach Einstellung (voreingestellt wöchentlich), etwas nach dem Start, damit sie Start und Autoplay
        // nicht verzögert
        if (_settings.UpdateInterval is { } interval && DateTime.UtcNow - _settings.LastUpdateCheck > interval)
        {
            DispatcherTimer.RunOnce(() => _ = CheckForUpdatesAsync(automatic: true), TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>Statuszeile im Player- und Help-Tab: ein Fehler beim Start, sonst der Hinweis auf die Sendersuche.</summary>
    private string StartStatus => _initError ?? (StationStore.LoadFailed ? "The station list could not be read (see NetRadio.log)." : FindStationsText);

    /// <summary>Beim Autostart kann die Tonausgabe noch nicht bereit sein: eine halbe Minute lang erneut versuchen, dann den
    /// inzwischen gewählten Sender (Autoplay) starten.</summary>
    private async Task RetryAudioAsync()
    {
        foreach (var seconds in AudioRetryDelays)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            if (_closing || _initError is null) { return; }
            if (!SetOutputDevice()) { continue; }
            if (_current is { IsValid: true } station) { _ = PlayStationAsync(station); }
            return;
        }
    }

    /// <summary>Tonausgabe auf dem eingestellten Gerät starten. false, wenn das nicht ging; der Fehler steht dann in der Anzeige.</summary>
    private bool SetOutputDevice()
    {
        var before = _initError;
        _initError = _player.ChangeDevice(_settings.OutputDevice);
        if (_initError is not null) { InfoText.Text = _initError; }
        else if (before is not null && InfoText.Text == before) { InfoText.Text = "-"; }
        if (before is not null && StatusText.Text == before || _initError is not null && MainTabs.SelectedIndex == PlayerTab) { SetStatus(StartStatus); }
        UpdatePlayButton();
        return _initError is null;
    }

    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        _closing = true;
        EndEdit(true);
        if (_stationsChanged) { _stationsChanged = !StationStore.Save(_rows); }
        AutosaveHistory();
        if (_mini?.IsVisible == true) { SaveMiniPosition(); } // Ende aus dem MiniPlayer heraus
        else { SavePosition(); }
        _settings.Save();
        _levelTimer.Stop();
        _spectrumTimer.Stop();
        _player.TagsChanged -= Player_TagsChanged;
        _player.ConnectionLost -= Player_ConnectionLost;
        _player.RecordingEnded -= Player_RecordingEnded;
        _mpris?.Dispose();
        _mpris = null;
        _player.Dispose();
        if (_mini is not null)
        {
            _mini.AllowClose = true;
            _mini.Close();
        }
        Log.Write("Ende");
    }

    private void MainTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, MainTabs) || StationGrid is null || HistoryList is null) { return; } // auch Listen melden SelectionChanged
        var tab = MainTabs.SelectedIndex;
        if (_previousTab == StationsTab) { EndEdit(true); }
        if (_previousTab == HistoryTab && tab != HistoryTab) { SortHistoryNormal(); } // wie in der Windows-Fassung
        if (tab != SpectrumTab) { _spectrumTimer.Stop(); }
        _previousTab = tab;
        switch (tab)
        {
            case PlayerTab:
                if (_stationsChanged)
                {
                    _stationsChanged = !StationStore.Save(_rows); // gescheitert: beim Beenden noch einmal versuchen
                    RefreshStationButtons();
                }
                SizeToContent = SizeToContent.WidthAndHeight; // der Player-Tab bestimmt die Fenstergröße
                SetStatus(StartStatus);
                break;
            case StationsTab:
                SizeToContent = SizeToContent.Manual; // die anderen Tabs übernehmen die Größe des Player-Tabs
                UpdateStationsStatus();
                if (StationGrid.SelectedItem is null) { StationGrid.SelectedItem = _current ?? _rows.FirstOrDefault(); }
                Dispatcher.UIThread.Post(FocusSelectedRow, DispatcherPriority.Background);
                break;
            case HistoryTab:
                SizeToContent = SizeToContent.Manual;
                UpdateHistoryButtons();
                UpdateHistoryStatus();
                Dispatcher.UIThread.Post(() => HistoryList.Focus(), DispatcherPriority.Background);
                break;
            case HelpTab:
                SizeToContent = SizeToContent.Manual;
                SetStatus(StartStatus); // wie in der Windows-Fassung
                break;
            case InfoTab:
                SizeToContent = SizeToContent.Manual;
                ShowVersions();
                break;
            case SpectrumTab:
                SizeToContent = SizeToContent.Manual;
                SetStatus(_miniSong); // Titel in der Statuszeile, wie in der Windows-Fassung
                _spectrumTimer.Start();
                break;
            case MiniPlayerTab: // Reiter wie ein Knopf: zum MiniPlayer wechseln (wie in der Windows-Fassung)
                Dispatcher.UIThread.Post(() =>
                {
                    MainTabs.SelectedIndex = PlayerTab;
                    ShowMiniPlayer();
                });
                break;
            case SettingsTab:
                SizeToContent = SizeToContent.Manual;
                FillAutoplayCombo(); // Sendernamen können sich in der Senderliste geändert haben
                FillOutputCombo();
                UpdateSettingsStatus();
                break;
        }
    }

    private void Window_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_dragging && e.Key == Key.Escape)
        {
            EndDrag(); // Verschieben abbrechen, nicht zum MiniPlayer wechseln
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Q && e.KeyModifiers == KeyModifiers.Control)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None && HandleTabKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        if ((e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control || e.Key == Key.F3 && e.KeyModifiers == KeyModifiers.None)
            && MainTabs.SelectedIndex is PlayerTab or StationsTab)
        {
            _ = SearchStationAsync(); // Sendersuche wie in der Windows-Fassung
            e.Handled = true;
            return;
        }
        if (FocusManager?.GetFocusedElement() is TextBox) { return; } // Eingaben in der Senderliste nicht abfangen
        if (e.Key == Key.Escape && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            // Esc wie in der Windows-Fassung: zurück zum Player-Tab, dort zum MiniPlayer; Umschalt+Esc beendet
            if (MainTabs.SelectedIndex != PlayerTab) { MainTabs.SelectedIndex = PlayerTab; }
            else if (e.KeyModifiers == KeyModifiers.Shift) { Close(); }
            else { ShowMiniPlayer(); }
            e.Handled = true;
            return;
        }
        if (MainTabs.SelectedIndex == PlayerTab) { HandlePlayerKey(e); }
        else if (MainTabs.SelectedIndex == SpectrumTab) { HandleSpectrumKey(e); }
        else if (MainTabs.SelectedIndex == StationsTab && StationGrid.IsKeyboardFocusWithin) { HandleStationsKey(e); }
    }

    /// <summary>Funktionstasten der Reiter wie in der Windows-Fassung: F4 Player, F2 Stations (dort: Zeile bearbeiten),
    /// F5 History (dort: wieder nach Zeit sortieren), F8 Settings, F9 Help, F11 Info und F12 Spektrum (dort jeweils: zurück zum Player).</summary>
    private bool HandleTabKey(Key key)
    {
        switch (key)
        {
            case Key.F4 when MainTabs.SelectedIndex != PlayerTab: MainTabs.SelectedIndex = PlayerTab; return true;
            case Key.F2 when MainTabs.SelectedIndex == PlayerTab && _current is not null: ShowInStationList(_current, edit: true); return true; // wie in Windows: Knopftext bearbeiten
            case Key.F2 when MainTabs.SelectedIndex != StationsTab: MainTabs.SelectedIndex = StationsTab; return true;
            case Key.F5:
                if (MainTabs.SelectedIndex != HistoryTab) { MainTabs.SelectedIndex = HistoryTab; }
                else { SortHistoryNormal(); }
                return true;
            case Key.F8 when MainTabs.SelectedIndex != SettingsTab: MainTabs.SelectedIndex = SettingsTab; return true;
            case Key.F1: OpenHelpPdf(); return true; // wie in der Windows-Fassung
            case Key.F9: MainTabs.SelectedIndex = MainTabs.SelectedIndex == HelpTab ? PlayerTab : HelpTab; return true;
            case Key.F11: MainTabs.SelectedIndex = MainTabs.SelectedIndex == InfoTab ? PlayerTab : InfoTab; return true;
            case Key.F12: MainTabs.SelectedIndex = MainTabs.SelectedIndex == SpectrumTab ? PlayerTab : SpectrumTab; return true;
            default: return false;
        }
    }

    // ==== Player-Tab: Bedienung ====

    private void StationButton_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not StationItem station) { return; }
        if (!station.IsValid) { ShowInStationList(station, edit: false); } // leerer Platz: in der Senderliste zeigen
        else if (station != _current || !_player.HasStream) { _ = PlayStationAsync(station); }
    }

    private void EditStationButtonMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is StationItem station) { ShowInStationList(station, edit: true); }
    }

    private void SearchNewStationMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is StationItem station) { _ = SearchStationAsync(station); }
    }

    private void PlayPauseButton_Click(object? sender, RoutedEventArgs e) => PlayPause();

    private void DecreaseButton_Click(object? sender, RoutedEventArgs e) => SetVolume(_settings.Volume - 1);

    private void IncreaseButton_Click(object? sender, RoutedEventArgs e) => SetVolume(_settings.Volume + 1);

    private void ReloadButton_Click(object? sender, RoutedEventArgs e) => Reload();

    private void VolumeBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(VolumeBar).Properties.IsLeftButtonPressed) { return; }
        e.Pointer.Capture(VolumeBar);
        SetVolumeFromPointer(e);
        e.Handled = true;
    }

    private void VolumeBar_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (ReferenceEquals(e.Pointer.Captured, VolumeBar)) { SetVolumeFromPointer(e); }
    }

    private void VolumeBar_PointerReleased(object? sender, PointerReleasedEventArgs e) => e.Pointer.Capture(null);

    private void Volume_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X; // mit Umschalt liefern manche Systeme waagerechtes Scrollen
        var step = (e.KeyModifiers & KeyModifiers.Shift) != 0 ? 10 : 1;
        SetVolume(_settings.Volume + (delta > 0 ? step : -step));
        e.Handled = true;
    }

    private void DisplayText_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _displayLine = sender as TextBlock;
        // Linksklick auf die Aufnahmedatei in der URL-Zeile: im Dateimanager zeigen (wie in der Windows-Fassung)
        if (sender == UrlText && _recordedFile is { } file && UrlText.Classes.Contains("recorded") && e.GetCurrentPoint(UrlText).Properties.IsLeftButtonPressed)
        {
            _ = ShowRecordedFileAsync(file);
        }
    }

    private async void GoogleMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        var title = TitleText.Text?.Trim();
        if (string.IsNullOrEmpty(title) || title == "-") { return; }
        await Launcher.LaunchUriAsync(new Uri("https://www.google.com/search?q=" + Uri.EscapeDataString(title)));
    }

    private async void CopyMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        var text = (_displayLine ?? TitleText).Text;
        if (string.IsNullOrEmpty(text) || text == "-" || Clipboard is null) { return; }
        await Clipboard.SetTextAsync(text);
    }

    private void HandlePlayerKey(KeyEventArgs e)
    {
        if (e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) { return; }
        switch (e.Key)
        {
            case Key.Space: PlayPause(); break;
            case Key.Add or Key.OemPlus: SetVolume(_settings.Volume + 1); break;
            case Key.Subtract or Key.OemMinus: SetVolume(_settings.Volume - 1); break;
            case Key.Back: Reload(); break;
            case Key.Insert: _ = ToggleRecordingAsync(); break;
            case >= Key.D1 and <= Key.D9: PlayNumber(e.Key - Key.D1 + 1); break;
            case >= Key.NumPad1 and <= Key.NumPad9: PlayNumber(e.Key - Key.NumPad1 + 1); break;
            default: return;
        }
        e.Handled = true;
    }

    // ==== Player-Tab: Wiedergabe ====

    /// <summary>Verbindet mit einem Sender. false nur, wenn die Verbindung scheiterte und kein neuerer Wunsch dazwischenkam.
    /// Mit <paramref name="reconnect"/> (nach einem Abbruch) bleibt statt der Fehler „Trying to reconnect...“ stehen.</summary>
    private async Task<bool> PlayStationAsync(StationItem station, bool reconnect = false)
    {
        var request = ++_playRequest;
        EndRecording(); // ein anderer Sender oder Neustart beendet die Aufnahme
        SetCurrent(station);
        _levelTimer.Stop();
        _totalPlayed += _playTime.Elapsed;
        _playTime.Reset();
        _pausedSince = null;
        _stalledSince = null;
        _connecting = false;
        _lastTagText = null;
        ClearLevels();
        Spectrum.Clear();
        StationText.Text = station.LongName;
        TitleText.Text = "-";
        ShowUrlLine(station.Url);
        if (_initError is not null && !SetOutputDevice()) // Tonausgabe war nicht bereit: neuer Versuch
        {
            SetMiniSong(_initError);
            return false;
        }
        _connecting = true;
        InfoText.Text = reconnect ? ReconnectText : "⌛ Connecting...";
        SetMiniSong(InfoText.Text);
        UpdatePlayButton();

        var error = await _player.PlayAsync(station.Url);
        if (request != _playRequest) { return true; } // inzwischen anderer Sender, Neustart oder Stopp
        if (error is not null)
        {
            if (reconnect) { return false; } // die Anzeige bleibt, der nächste Versuch folgt
            _connecting = false;
            InfoText.Text = error;
            SetMiniSong(error);
            UpdatePlayButton();
            return false;
        }
        _connecting = false;
        var tags = _player.Tags;
        _infoBase = tags is null ? string.Empty : FormatChannelInfo(tags);
        _shownSeconds = -1;
        _playTime.Restart();
        UpdateInfoLine();
        ShowTitle();
        _levelTimer.Start();
        UpdatePlayButton();
        return true;
    }

    private void PlayPause()
    {
        if (_player.IsPlaying)
        {
            if (_player.Pause())
            {
                _playTime.Stop();
                _pausedSince = DateTime.UtcNow;
                ClearLevels();
            }
        }
        else if (_player.IsPaused)
        {
            if (_player.Resume())
            {
                _playTime.Start();
                _pausedSince = null;
                if (_recordedFile is not null && _current is not null) { ShowUrlLine(_current.Url); } // Aufnahmedatei wieder durch die Adresse ersetzen
            }
        }
        else { Reload(); }
        UpdatePlayButton();
    }

    /// <summary>Gewählten Sender neu verbinden; ohne Auswahl den ersten belegten Knopf.</summary>
    private void Reload()
    {
        var station = _current ?? _rows.Take(StationStore.MaxStations).FirstOrDefault(r => r.IsValid);
        if (station is { IsValid: true }) { _ = PlayStationAsync(station); }
    }

    private void PlayNumber(int number)
    {
        if (number < 1 || number > Math.Min(_rows.Count, StationStore.MaxStations) || !_rows[number - 1].IsValid) { return; }
        var station = _rows[number - 1];
        if (station != _current || !_player.HasStream) { _ = PlayStationAsync(station); }
    }

    /// <summary>Beendet die Verbindung, der Sender bleibt gewählt (Play verbindet neu).</summary>
    private void StopStream()
    {
        _playRequest++;
        EndRecording();
        _player.Stop();
        _levelTimer.Stop();
        _playTime.Stop();
        _pausedSince = null;
        _stalledSince = null;
        if (_connecting) { InfoText.Text = "-"; } // „Connecting...“ nicht stehen lassen
        _connecting = false;
        ClearLevels();
        Spectrum.Clear();
        TitleText.Text = "-";
        SetMiniSong("NetRadio");
        UpdatePlayButton();
    }

    private void LevelTimer_Tick(object? sender, EventArgs e)
    {
        if (_pausedSince is { } since && DateTime.UtcNow - since > PauseLimit)
        {
            StopStream(); // dem Abbruch durch den Server zuvorkommen
            return;
        }
        // Keine Daten mehr, ohne dass die Verbindung endet (Standby, WLAN-Wechsel): BASS meldet das nicht
        _stalledSince = _player.IsStalled ? _stalledSince ?? DateTime.UtcNow : null;
        if (DateTime.UtcNow - _stalledSince > StallLimit)
        {
            Log.Write("Sender liefert keine Daten mehr");
            HandleConnectionLost();
            return;
        }
        if (_player.IsPlaying)
        {
            var (left, right) = _player.GetLevel();
            Level.SetLevels(left, right);
            if (_mini?.IsVisible == true) { _mini.SetLevels(left, right); }
        }
        if ((int)_playTime.Elapsed.TotalSeconds != _shownSeconds) { UpdateInfoLine(); }
        if (_player.IsRecording)
        {
            var size = "Downloading " + Recording.FormatSize(_player.RecordedBytes);
            if (UrlText.Text != size) { UrlText.Text = size; }
        }
    }

    private void SetCurrent(StationItem? station)
    {
        _current = station;
        foreach (var row in _rows) { row.IsActive = row == station; }
        _mini?.SetCurrent(station is { IsValid: true } ? station : null);
        UpdateMpris();
    }

    /// <summary>Zeigt den Titel und trägt ihn ins Protokoll ein – wie in der Windows-Fassung auch den Titel beim Verbinden.
    /// Wiederholte Metadaten werden übergangen, ebenso der Sendername, den manche Sender vor dem ersten Titel schicken.</summary>
    private void ShowTitle()
    {
        if (_player.Tags is not { } tags) { return; }
        var stationNameOnly = tags.ShowsStationName;
        var text = _player.TagsFound || stationNameOnly ? tags.ToString() : "-";
        TitleText.Text = text;
        SetMiniSong(text == "-" ? _current?.LongName ?? "NetRadio" : text);
        UpdateMpris();
        if (text == _lastTagText) { return; }
        _lastTagText = text;
        if (_player.IsRecording && _settings.AutoStopRecording && _player.TagsFound && !stationNameOnly) { FinishRecording(); }
        if (_player.TagsFound && !stationNameOnly && !string.IsNullOrWhiteSpace(text) && _settings.LogHistory) { AddToHistory(text); }
    }

    private void UpdateInfoLine()
    {
        _shownSeconds = (int)_playTime.Elapsed.TotalSeconds;
        var time = _playTime.Elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        InfoText.Text = _infoBase.Length > 0 ? _infoBase + ", " + time : time;
        if (MainTabs.SelectedIndex == HistoryTab) { UpdateHistoryStatus(); } // Gesamtspielzeit in der Statuszeile
    }

    /// <summary>„MP3, 48 kHz, Stereo, 128 kbit/s“ wie lblD3 der Windows-Fassung (ohne Spielzeit).</summary>
    private static string FormatChannelInfo(NetRadio.cls.StreamTags tags)
    {
        var text = tags.ChannelInfo?.ToString() ?? string.Empty;
        text = HzRegex().Replace(text, m => (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " kHz");
        text = BitRegex().Replace(text, "$1 bit");
        if (tags.Bitrate > 0) { text += (text.Length > 0 ? ", " : string.Empty) + tags.Bitrate + " kbit/s"; }
        return text;
    }

    private void UpdatePlayButton()
    {
        var playing = _player.IsPlaying;
        PlayImage.IsVisible = !playing;
        PauseImage.IsVisible = playing;
        PlayPauseButton.Classes.Set("paused", _player.IsPaused);
        _mini?.SetPlayState(playing, _player.IsPaused);
        UpdateMpris();
        var recording = _player.IsRecording;
        RecordButton.IsEnabled = recording || (_initError is null && _player.HasStream);
        RecordButton.Classes.Set("recording", recording);
        MicImage.IsVisible = !recording;
        RecordStopImage.IsVisible = recording;
    }

    private void SetVolume(int value)
    {
        value = Math.Clamp(value, 0, 100);
        _settings.Volume = value;
        VolumeBar.Value = value;
        VolumeText.Text = value.ToString(CultureInfo.InvariantCulture);
        _player.Volume = value / 100f;
        _mini?.SetVolume(value);
        UpdateMpris();
    }

    private void SetVolumeFromPointer(PointerEventArgs e)
    {
        var width = VolumeBar.Bounds.Width;
        if (width > 0) { SetVolume((int)Math.Round(e.GetPosition(VolumeBar).X / width * 100)); }
    }

    private void RefreshStationButtons()
    {
        StationButtons.ItemsSource = _rows.Take(StationStore.MaxStations).ToList();
        _mini?.SetStations(MiniStations(), _current);
        SetCurrent(_current);
    }

    // ==== Mediensteuerung des Desktops (MPRIS) ====

    private async Task StartMprisAsync()
    {
        var mpris = await Mpris.StartAsync();
        if (mpris is null) { return; }
        if (_closing) // Programm wurde inzwischen beendet
        {
            mpris.Dispose();
            return;
        }
        mpris.PlayRequested += () =>
        {
            if (_player.IsPaused) { PlayPause(); }
            else if (!_player.IsPlaying) { Reload(); }
        };
        mpris.PauseRequested += () => { if (_player.IsPlaying) { PlayPause(); } };
        mpris.PlayPauseRequested += PlayPause;
        mpris.StopRequested += StopStream;
        mpris.NextRequested += () => StepStation(1);
        mpris.PreviousRequested += () => StepStation(-1);
        mpris.VolumeRequested += volume => SetVolume((int)Math.Round(volume * 100));
        mpris.RaiseRequested += () =>
        {
            if (_mini?.IsVisible == true)
            {
                if (_mini.WindowState == WindowState.Minimized) { _mini.WindowState = WindowState.Normal; }
                _mini.Activate();
            }
            else { ShowMainWindow(MainTabs.SelectedIndex); }
        };
        mpris.QuitRequested += Close;
        mpris.StationRequested += PlayNumber; // zweiter Programmstart mit --play bzw. --mini
        mpris.MiniPlayerRequested += () => { if (_mini?.IsVisible != true && OwnedWindows.Count == 0) { MainTabs.SelectedIndex = PlayerTab; ShowMiniPlayer(); } };
        _mpris = mpris;
        UpdateMpris();
    }

    /// <summary>Stand an die Mediensteuerung melden (Wiedergabe, Sender, Titel, Lautstärke, Senderwechsel möglich).</summary>
    private void UpdateMpris()
    {
        if (_mpris is null) { return; }
        var valid = _rows.Take(StationStore.MaxStations).Count(r => r.IsValid);
        var station = _current is { IsValid: true } ? _current : null;
        var status = _player.IsPlaying ? "Playing" : _player.IsPaused ? "Paused" : "Stopped";
        var title = TitleText.Text is { Length: > 0 } text && text != "-" ? text : null;
        _mpris.Update(new Mpris.State(status, station?.LongName, station is null ? null : title, station?.Url, _settings.Volume / 100.0,
            _initError is null && valid > 0, valid > 1, valid > 1));
    }

    /// <summary>Nächster oder vorheriger belegter Senderknopf, am Ende wieder von vorn (Medientasten, wie in der Windows-Fassung).</summary>
    private void StepStation(int direction)
    {
        var stations = _rows.Take(StationStore.MaxStations).Where(r => r.IsValid).ToList();
        if (stations.Count == 0) { return; }
        var index = _current is null ? -1 : stations.IndexOf(_current);
        index = index < 0 ? (direction > 0 ? 0 : stations.Count - 1) : (index + direction + stations.Count) % stations.Count;
        _ = PlayStationAsync(stations[index]);
    }

    // ==== Player-Tab: Aufnahme ====

    private void RecordButton_Click(object? sender, RoutedEventArgs e) => _ = ToggleRecordingAsync();

    /// <summary>Aufnahmeknopf (Einfg): startet die Aufnahme des laufenden Senders oder beendet sie, hält dann die Wiedergabe an
    /// und zeigt die Datei in der URL-Zeile (wie in der Windows-Fassung).</summary>
    private async Task ToggleRecordingAsync()
    {
        if (_player.IsRecording)
        {
            FinishRecording();
            return;
        }
        if (!_player.IsPlaying || _current is null) { return; }
        if (_player.RecordingExtension is not { } extension)
        {
            await ShowMessageAsync("Format not supported", "Recording is only available for MP3 and AAC streams.");
            return;
        }
        string? error;
        try { error = _player.StartRecording(Recording.NewFilePath(_current.ShortName, extension)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
        if (error is not null)
        {
            await ShowMessageAsync("Recording failed", error);
            return;
        }
        _recordedFile = null;
        UrlText.Classes.Set("recorded", false);
        UrlText.Classes.Set("recording", true);
        UrlText.Text = "Downloading " + Recording.FormatSize(0);
        // die Spielzeit zählt ab Aufnahmebeginn (wie in der Windows-Fassung)
        _totalPlayed += _playTime.Elapsed;
        _playTime.Restart();
        UpdateInfoLine();
        UpdatePlayButton();
    }

    /// <summary>Beendet die Aufnahme per Knopf oder beim Titelwechsel: Wiedergabe anhalten, Datei anklickbar zeigen.</summary>
    private void FinishRecording()
    {
        var path = EndRecording();
        if (_player.IsPlaying) { PlayPause(); }
        if (path is not null) { ShowRecordedFile(path); }
    }

    /// <summary>Beendet eine laufende Aufnahme (auch vor Senderwechsel, Stopp und Neustart) und meldet die Datei in der
    /// Statuszeile. Liefert den Pfad oder null, wenn keine Aufnahme lief.</summary>
    private string? EndRecording()
    {
        if (!_player.IsRecording) { return null; }
        var path = _player.StopRecording();
        if (path is not null) { SetStatus("Recording saved: " + Recording.DisplayPath(path)); }
        UrlText.Classes.Set("recording", false);
        if (_current is not null) { UrlText.Text = _current.Url; }
        UpdatePlayButton();
        return path;
    }

    private void ShowRecordedFile(string path)
    {
        _recordedFile = path;
        UrlText.Classes.Set("recording", false);
        UrlText.Classes.Set("recorded", true);
        UrlText.Text = Recording.DisplayPath(path);
    }

    /// <summary>Normale URL-Zeile (keine Aufnahme, keine Aufnahmedatei).</summary>
    private void ShowUrlLine(string url)
    {
        _recordedFile = null;
        UrlText.Classes.Set("recording", _player.IsRecording);
        UrlText.Classes.Set("recorded", false);
        UrlText.Text = url;
    }

    private async Task ShowRecordedFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            SetStatus("File not found: " + path);
            return;
        }
        if (!await Recording.ShowInFileManagerAsync(path))
        {
            await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(Path.GetDirectoryName(path)!));
        }
    }

    // ==== Info ====

    private void ShowVersions()
    {
        if (_updateUrl is null && UpdateButton.IsEnabled) { AppVersionText.Text = CurrentVersionText; } // gefundenes Update und laufende Prüfung stehen lassen
        var bass = Player.BassVersion;
        BassVersionText.Text = bass is null ? string.Empty : $"(v{bass})";
    }

    private static string CurrentVersionText => "Current version: " + UpdateCheck.CurrentVersion.ToString(3);

    /// <summary>Wie in der Windows-Fassung: Der erste Klick prüft, ist eine neuere Version da, öffnet der nächste Klick den
    /// Download. Ein Paket installiert der Benutzer selbst (apt braucht sein Passwort), deshalb nur der Link im Browser.</summary>
    private async void UpdateSettingsButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await UpdateSettingsDialog.ShowAsync(this, _settings.UpdateIndex) is { } index) { _settings.UpdateIndex = index; }
    }

    private async void UpdateButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_updateUrl is not null) { OpenLink(_updateUrl); }
        else { await CheckForUpdatesAsync(automatic: false); }
    }

    /// <summary>Update-Datei lesen und das Ergebnis im Info-Tab zeigen. Automatisch (beim Start, je nach Einstellung): ohne
    /// Meldungen bei Fehlern, und nur eine neuere Version holt das Hauptfenster mit dem Info-Tab nach vorn (wie in Windows).</summary>
    private async Task CheckForUpdatesAsync(bool automatic)
    {
        if (!UpdateButton.IsEnabled || _updateUrl is not null) { return; } // Prüfung läuft schon oder Update bereits gefunden
        UpdateButton.IsEnabled = false;
        AppVersionText.Text = "Checking for updates...";
        UpdateCheck.Info? info;
        try { info = await UpdateCheck.FetchAsync(); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Xml.XmlException or IOException)
        {
            Log.Write("Update-Prüfung: " + ex.Message);
            AppVersionText.Text = CurrentVersionText;
            if (automatic) { return; } // beim nächsten Start erneut versuchen
            await ShowMessageAsync("Check for updates", ex is OperationCanceledException
                ? "www.netradio.info does not respond." : "No update information available.\n" + ex.Message);
            return;
        }
        finally { UpdateButton.IsEnabled = true; }
        if (info is null)
        {
            AppVersionText.Text = CurrentVersionText;
            if (automatic) { return; }
            await ShowMessageAsync("Check for updates", "No update information available.");
            return;
        }
        Log.Write($"Update-Prüfung{(automatic ? " (automatisch)" : "")}: {info.Version.ToString(3)} verfügbar, installiert {UpdateCheck.CurrentVersion.ToString(3)}");
        _settings.LastUpdateCheck = DateTime.UtcNow;
        if (info.Version.CompareTo(UpdateCheck.CurrentVersion) > 0)
        {
            // Der Link der Update-Datei führt zum Debian-Paket; sonst (RPM, AppImage) die Seite mit allen Downloads öffnen
            _updateUrl = (UpdateCheck.IsDebianPackage ? info.DownloadUrl : null) ?? "https://www.netradio.info/app/#linux";
            AppVersionText.Text = "Update available: v" + info.Version.ToString(3);
            UpdateButton.Content = "Download";
            UpdateButton.Classes.Add("accent");
            ToolTip.SetTip(UpdateButton, _updateUrl);
            if (automatic && _editing is null && !_dragging) { ShowMainWindow(InfoTab); } // nicht mitten in eine Bearbeitung springen
        }
        else if (automatic) { AppVersionText.Text = CurrentVersionText; }
        else { AppVersionText.Text = "No update available (v" + UpdateCheck.CurrentVersion.ToString(3) + ")"; }
    }

    private async void OpenLink(string url)
    {
        try { await Launcher.LaunchUriAsync(new Uri(url)); }
        catch (Exception ex) { Log.Write($"Link {url}: {ex.Message}"); }
    }

    private void HelpPdfButton_Click(object? sender, RoutedEventArgs e) => OpenHelpPdf();

    /// <summary>Häufige Fragen (NetRadio.pdf neben dem Programm) im PDF-Betrachter öffnen; fehlt die Datei, die Fassung auf GitHub.</summary>
    private async void OpenHelpPdf()
    {
        var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "NetRadio.pdf"));
        try { if (file.Exists && await Launcher.LaunchFileInfoAsync(file)) { return; } }
        catch (Exception ex) { Log.Write($"{file.Name}: {ex.Message}"); }
        OpenLink("https://github.com/ophthalmos/NetRadioLinux/blob/main/help/NetRadio.pdf");
    }

    private void GplLink_Click(object? sender, RoutedEventArgs e) => OpenLink("https://www.gnu.org/licenses/gpl-3.0.html");

    private void DonateLink_Click(object? sender, RoutedEventArgs e) => OpenLink("https://www.paypal.com/donate/?hosted_button_id=3HRQZCUW37BQ6");

    private void HomepageLink_Click(object? sender, RoutedEventArgs e) => OpenLink("https://www.netradio.info/app/#linux");

    private void GitHubLink_Click(object? sender, RoutedEventArgs e) => OpenLink("https://github.com/ophthalmos/NetRadioLinux");

    private void Un4seenLink_Click(object? sender, RoutedEventArgs e) => OpenLink("https://www.un4seen.com/");

    private void BassLicenseLink_Click(object? sender, RoutedEventArgs e) => OpenLink("https://www.un4seen.com/bass.html#license");

    // ==== Spektrum ====

    private void SpectrumTimer_Tick(object? sender, EventArgs e)
    {
        if (!_player.IsPlaying || !IsVisible)
        {
            Spectrum.ClearBars(); // Pause: Balken aus, Peak-Hold-Striche bleiben stehen (wie in der Windows-Fassung)
            return;
        }
        if (_player.GetFft(_fft, out var sampleRate)) { Spectrum.SetFft(_fft, sampleRate); }
    }

    /// <summary>Klick auf den Pegel zeigt die Spektrumanzeige, solange ein Sender spielt (wie in der Windows-Fassung).</summary>
    private void Level_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_player.IsPlaying && e.GetCurrentPoint(Level).Properties.IsLeftButtonPressed) { MainTabs.SelectedIndex = SpectrumTab; }
    }

    /// <summary>Tasten im Spektrum-Tab: Play/Pause, Lautstärke, Neu verbinden (wie im Player-Tab der Windows-Fassung).</summary>
    private void HandleSpectrumKey(KeyEventArgs e)
    {
        if (e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) { return; }
        switch (e.Key)
        {
            case Key.Space: PlayPause(); break;
            case Key.Add or Key.OemPlus: SetVolume(_settings.Volume + 1); break;
            case Key.Subtract or Key.OemMinus: SetVolume(_settings.Volume - 1); break;
            case Key.Back: Reload(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ==== MiniPlayer ====

    /// <summary>Hauptfenster verbergen und den MiniPlayer zeigen (Reiter „MiniPlayer“, Esc im Player-Tab, Startmodus).</summary>
    private void ShowMiniPlayer()
    {
        EndEdit(true);
        if (_mini is null)
        {
            _mini = new MiniPlayerWindow();
            _mini.ShowMainRequested += () => ShowMainWindow(PlayerTab);
            _mini.ExitRequested += Close;
            _mini.PlayPauseRequested += PlayPause;
            _mini.ReloadRequested += Reload;
            _mini.StationSelected += station => { if (station != _current || !_player.HasStream) { _ = PlayStationAsync(station); } };
            _mini.VolumeRequested += SetVolume;
            _mini.FunctionKeyPressed += key => ShowMainWindow(key switch { Key.F5 => HistoryTab, Key.F12 => SpectrumTab, _ => PlayerTab });
        }
        _mini.SetStations(MiniStations(), _current);
        _mini.SetSong(_miniSong);
        _mini.SetVolume(_settings.Volume);
        _mini.SetPlayState(_player.IsPlaying, _player.IsPaused);
        _mini.SetPinned(_settings.AlwaysOnTop); // wie in der Windows-Fassung: der Pin-Knopf gilt bis zum nächsten Wechsel
        _mini.Position = MiniPosition();
        if (Opacity > 0) { SavePosition(); } // beim Start im MiniPlayer war das Hauptfenster nie zu sehen
        Hide();
        Opacity = 1;
        _mini.Show();
        _mini.Activate();
        Log.Write("MiniPlayer");
    }

    /// <summary>MiniPlayer verbergen und das Hauptfenster mit dem gewünschten Reiter zeigen.</summary>
    private void ShowMainWindow(int tab)
    {
        if (_mini?.IsVisible == true)
        {
            SaveMiniPosition();
            _mini.Hide();
        }
        Opacity = 1;
        Show();
        if (WindowState == WindowState.Minimized) { WindowState = WindowState.Normal; }
        Activate();
        MainTabs.SelectedIndex = tab;
    }

    /// <summary>Gespeicherte Position, wenn sie noch auf einem Bildschirm liegt; sonst die Ecke des Hauptfensters.</summary>
    private PixelPoint MiniPosition()
    {
        if (_settings.MiniPosX is int x && _settings.MiniPosY is int y)
        {
            var saved = new PixelPoint(x, y);
            foreach (var screen in Screens.All)
            {
                if (screen.WorkingArea.Contains(saved + new PixelVector(40, 10))) { return saved; }
            }
        }
        return Position;
    }

    /// <summary>Gespeicherte Position des Hauptfensters übernehmen, wenn sie noch auf einem Bildschirm liegt (sonst mittig).</summary>
    private void RestorePosition()
    {
        if (_settings.FormPosX is not int x || _settings.FormPosY is not int y) { return; }
        var saved = new PixelPoint(x, y);
        foreach (var screen in Screens.All)
        {
            if (screen.WorkingArea.Contains(saved + new PixelVector(40, 10)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = saved;
                return;
            }
        }
    }

    private void SavePosition()
    {
        _settings.FormPosX = Position.X;
        _settings.FormPosY = Position.Y;
    }

    private void SaveMiniPosition()
    {
        if (_mini is null) { return; }
        _settings.MiniPosX = _mini.Position.X;
        _settings.MiniPosY = _mini.Position.Y;
    }

    /// <summary>Die belegten Senderknöpfe für die Auswahlliste des MiniPlayers.</summary>
    private List<StationItem> MiniStations() => _rows.Take(StationStore.MaxStations).Where(r => r.IsValid).ToList();

    private void SetMiniSong(string text)
    {
        _miniSong = text;
        _mini?.SetSong(text);
        if (MainTabs.SelectedIndex == SpectrumTab) { SetStatus(text); }
    }

    private void ClearLevels()
    {
        Level.Clear();
        _mini?.ClearLevels();
    }

    // ==== Ereignisse des Players (BASS-Threads) ====

    private void Player_TagsChanged() => Dispatcher.UIThread.Post(() => { if (_player.HasStream) { ShowTitle(); } });

    /// <summary>Der Player hat die Aufnahme selbst beendet: Download zu Ende oder Datei nicht beschreibbar.</summary>
    private void Player_RecordingEnded(string path, string? error) => Dispatcher.UIThread.Post(async () =>
    {
        if (_player.RecordingPath != path) { return; } // schon anderweitig beendet
        EndRecording();
        ShowRecordedFile(path);
        if (error is not null) { await ShowMessageAsync("Recording stopped", error); }
    });

    private void Player_ConnectionLost() => Dispatcher.UIThread.Post(HandleConnectionLost);

    private void HandleConnectionLost()
    {
        if (!_player.HasStream || _current is null) { return; }
        if (_player.IsPaused)
        {
            StopStream(); // pausiert: nicht neu verbinden
            return;
        }
        StopStream();
        _ = ReconnectAsync(_current);
    }

    /// <summary>Verbindet nach einem Abbruch immer wieder neu, bis es gelingt oder der Benutzer etwas anderes wählt (Play, Stopp
    /// über die Mediensteuerung oder ein anderer Sender).</summary>
    private async Task ReconnectAsync(StationItem station)
    {
        _connecting = true;
        InfoText.Text = ReconnectText;
        SetMiniSong(ReconnectText);
        for (var attempt = 0; ; attempt++)
        {
            var request = _playRequest;
            await Task.Delay(TimeSpan.FromSeconds(ReconnectDelays[Math.Min(attempt, ReconnectDelays.Length - 1)]));
            if (_closing || request != _playRequest || _current != station || !station.IsValid) { return; }
            if (await PlayStationAsync(station, reconnect: true)) { return; }
        }
    }

    /// <summary>Meldung über dem gerade sichtbaren Fenster: Über dem verborgenen Hauptfenster (MiniPlayer) kann kein Dialog öffnen.</summary>
    private Task ShowMessageAsync(string heading, string message) =>
        ConfirmDialog.ShowMessageAsync(_mini?.IsVisible == true ? _mini : this, heading, message);

    // ==== Stations-Tab ====

    private void StationGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        e.Handled = true; // nicht an MainTabs weiterreichen
        var index = StationGrid.SelectedIndex;
        MoveUpButton.IsEnabled = index > 0;
        MoveDownButton.IsEnabled = index >= 0 && index < _rows.Count - 1;
        if (_editing is not null && StationGrid.SelectedItem != _editing) { EndEdit(true); }
    }

    /// <summary>Wie in der DataGridView der Windows-Fassung: Der erste Klick wählt die Zeile, ein Klick auf die bereits gewählte
    /// Zeile bearbeitet die angeklickte Spalte (Name oder URL). Läuft vor der Auswahl durch die ListBox, sieht also die alte Auswahl.
    /// Bearbeitet wird erst beim Loslassen, denn bei gedrückter Maustaste kann die Zeile auch verschoben werden.</summary>
    private void StationRow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Grid { DataContext: StationItem item } row || _editing is not null || e.KeyModifiers != KeyModifiers.None) { return; }
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) { return; }
        var url = e.GetPosition(row).X >= row.ColumnDefinitions[0].ActualWidth + row.ColumnDefinitions[1].ActualWidth;
        _pendingEdit = item == StationGrid.SelectedItem ? (item, url) : null;
        _dragItem = item;
        _dragging = false;
        _dragStart = e.GetPosition(DropCanvas);
    }

    // ==== Stations-Tab: Verschieben per Maus ====

    private void StationGrid_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragItem is null) { return; }
        if (!e.GetCurrentPoint(StationGrid).Properties.IsLeftButtonPressed)
        {
            EndDrag();
            return;
        }
        _dragPoint = e.GetPosition(DropCanvas);
        if (!_dragging)
        {
            var moved = _dragPoint - _dragStart;
            if (Math.Abs(moved.X) < 4 && Math.Abs(moved.Y) < 4) { return; } // wie SystemInformation.DragSize unter Windows
            _dragging = true;
            _pendingEdit = null;
            e.Pointer.Capture(StationGrid);
            StationGrid.Cursor = new Cursor(StandardCursorType.DragMove);
            _dragScrollTimer.Start();
        }
        UpdateDropLine();
    }

    private void StationGrid_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragItem is not { } item) { return; }
        var dragging = _dragging;
        var target = _dropIndex;
        var edit = _pendingEdit;
        EndDrag();
        if (dragging)
        {
            if (target >= 0) { DropRow(item, target); }
        }
        else if (edit is { } pending && e.InitialPressMouseButton == MouseButton.Left)
        {
            Dispatcher.UIThread.Post(() => BeginEdit(pending.Item, pending.Url));
        }
    }

    private void StationGrid_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_dragging) { EndDrag(); }
    }

    /// <summary>Am oberen und unteren Rand der Liste weiterrollen, solange die Maus dort steht.</summary>
    private void DragScrollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_dragging || StationGrid.FindDescendantOfType<ScrollViewer>() is not { } scroller) { return; }
        const double edge = 8;
        if (_dragPoint.Y < edge) { scroller.LineUp(); }
        else if (_dragPoint.Y > DropCanvas.Bounds.Height - edge) { scroller.LineDown(); }
        else { return; }
        Dispatcher.UIThread.Post(UpdateDropLine, DispatcherPriority.Background);
    }

    /// <summary>Zielzeile unter der Maus ermitteln und die Einfügelinie an ihren oberen Rand setzen.</summary>
    private void UpdateDropLine()
    {
        _dropIndex = -1;
        if (_dragging && _dragPoint.Y >= 0 && _dragPoint.Y < DropCanvas.Bounds.Height)
        {
            for (var i = 0; i < _rows.Count; i++)
            {
                if (StationGrid.ContainerFromIndex(i) is not Control { IsVisible: true } row || row.TranslatePoint(default, DropCanvas) is not { } top) { continue; }
                if (_dragPoint.Y < top.Y || _dragPoint.Y >= top.Y + row.Bounds.Height) { continue; }
                _dropIndex = i;
                Canvas.SetLeft(DropLine, top.X);
                Canvas.SetTop(DropLine, top.Y - DropLine.Height / 2 + 1);
                DropLine.Width = row.Bounds.Width;
                break;
            }
        }
        DropLine.IsVisible = _dropIndex >= 0;
    }

    private void EndDrag()
    {
        _dragItem = null;
        _dragging = false;
        _pendingEdit = null;
        _dropIndex = -1;
        _dragScrollTimer.Stop();
        DropLine.IsVisible = false;
        StationGrid.Cursor = null;
    }

    /// <summary>Wie in der Windows-Fassung: vor der Zielzeile einfügen.</summary>
    private void DropRow(StationItem item, int target)
    {
        EndEdit(true);
        var from = _rows.IndexOf(item);
        if (from < 0) { return; }
        if (from < target) { target--; }
        if (from != target) { _rows.Move(from, target); }
        RowsChanged(item);
    }

    private void EditMenuItem_Click(object? sender, RoutedEventArgs e) => BeginEdit(StationGrid.SelectedItem as StationItem);

    private void AddMenuItem_Click(object? sender, RoutedEventArgs e) => InsertRow();

    private async void DeleteMenuItem_Click(object? sender, RoutedEventArgs e) => await DeleteRowAsync();

    private void MoveUpButton_Click(object? sender, RoutedEventArgs e) => MoveSelectedBy(-1);

    private void MoveDownButton_Click(object? sender, RoutedEventArgs e) => MoveSelectedBy(1);

    private void PageUpMenuItem_Click(object? sender, RoutedEventArgs e) => MoveSelectedBy(-8);

    private void PageDownMenuItem_Click(object? sender, RoutedEventArgs e) => MoveSelectedBy(8);

    private void TopMenuItem_Click(object? sender, RoutedEventArgs e) => MoveSelectedTo(0);

    private void EndMenuItem_Click(object? sender, RoutedEventArgs e) => MoveSelectedTo(_rows.Count - 1);

    private void MoveToMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Tag is string tag && int.TryParse(tag, out var number)) { MoveSelectedTo(number - 1); }
    }

    private void EditBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && _editing is { } row && sender is TextBox current)
        {
            // Tab und Umschalt+Tab wechseln zwischen Name und URL der Zeile, statt die Bearbeitung zu verlassen
            var boxes = StationGrid.ContainerFromItem(row)?.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsVisible).ToList();
            if (boxes is { Count: 2 } && boxes[e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0 : 1] is var next && next != current)
            {
                next.Focus();
                next.SelectAll();
            }
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Enter or Key.Escape)) { return; }
        var item = _editing;
        EndEdit(e.Key == Key.Enter);
        if (item is not null) { StationGrid.ContainerFromItem(item)?.Focus(); }
        e.Handled = true;
    }

    /// <summary>Wie frmSplash der Windows-Fassung: Beim Bearbeiten des Sendernamens erklärt ein Hinweis die Schreibweise
    /// mit eckigen Klammern und senkrechtem Strich.</summary>
    private void NameBox_GotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not TextBox { DataContext: var context } box || context != _editing) { return; }
        EditHint.PlacementTarget = box;
        EditHint.IsOpen = true;
    }

    private void UrlBox_GotFocus(object? sender, FocusChangedEventArgs e) => EditHint.IsOpen = false;

    /// <summary>Klick auf den Hinweis beendet die Bearbeitung (wie SplashForm_Activated in Windows).</summary>
    private void EditHint_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        EndEdit(true);
        FocusSelectedRow();
    }

    private void EditBox_LostFocus(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_editing is null) { return; }
        if (FocusManager?.GetFocusedElement() is TextBox { DataContext: var context } && context == _editing) { return; } // Wechsel Name ↔ URL
        EndEdit(true);
    });

    private void HandleStationsKey(KeyEventArgs e)
    {
        var alt = e.KeyModifiers == KeyModifiers.Alt;
        switch (e.Key)
        {
            case Key.F2 when e.KeyModifiers == KeyModifiers.None: BeginEdit(StationGrid.SelectedItem as StationItem); break;
            case Key.Insert when e.KeyModifiers == KeyModifiers.None: InsertRow(); break;
            case Key.Delete when e.KeyModifiers == KeyModifiers.None: _ = DeleteRowAsync(); break;
            case >= Key.D1 and <= Key.D9 when alt: MoveSelectedTo(e.Key - Key.D1); break;
            case >= Key.NumPad1 and <= Key.NumPad9 when alt: MoveSelectedTo(e.Key - Key.NumPad1); break;
            case Key.Home when alt: MoveSelectedTo(0); break;
            case Key.End when alt: MoveSelectedTo(_rows.Count - 1); break;
            case Key.Up when alt: MoveSelectedBy(-1); break;
            case Key.Down when alt: MoveSelectedBy(1); break;
            case Key.PageUp when alt: MoveSelectedBy(-8); break;
            case Key.PageDown when alt: MoveSelectedBy(8); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ShowInStationList(StationItem station, bool edit)
    {
        MainTabs.SelectedIndex = StationsTab;
        StationGrid.SelectedItem = station;
        StationGrid.ScrollIntoView(station);
        if (edit) { BeginEdit(station); }
    }

    private void BeginEdit(StationItem? item, bool url = false)
    {
        if (item is null || item == _editing) { return; }
        EndEdit(true);
        _editing = item;
        _editBackup = (item.Name, item.Url);
        item.IsEditing = true;
        StationGrid.SelectedItem = item;
        StationGrid.ScrollIntoView(item);
        Dispatcher.UIThread.Post(() =>
        {
            if (StationGrid.ContainerFromItem(item)?.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsVisible).ElementAtOrDefault(url ? 1 : 0) is { } box)
            {
                box.Focus();
                box.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    private void EndEdit(bool commit)
    {
        if (_editing is not { } item) { return; }
        _editing = null;
        EditHint.IsOpen = false;
        if (commit)
        {
            item.Name = item.Name.Trim();
            item.Url = item.Url.Trim();
            if (item.Name != _editBackup.Name || item.Url != _editBackup.Url) { _stationsChanged = true; }
        }
        else
        {
            item.Name = _editBackup.Name;
            item.Url = _editBackup.Url;
        }
        item.IsEditing = false;
        UpdateStationsStatus();
    }

    /// <summary>Leere Zeile an der Auswahl einfügen; eine leere Zeile weiter unten entfällt dafür (wie in der Windows-Fassung).</summary>
    private void InsertRow()
    {
        EndEdit(true);
        var at = Math.Max(0, StationGrid.SelectedIndex);
        var item = new StationItem(0, string.Empty, string.Empty);
        _rows.Insert(at, item);
        for (var i = _rows.Count - 1; i > at; i--)
        {
            if (_rows[i].IsEmpty && _rows.Count > StationStore.MaxStations)
            {
                _rows.RemoveAt(i);
                break;
            }
        }
        RowsChanged(item);
        BeginEdit(item);
    }

    private async Task DeleteRowAsync()
    {
        EndEdit(true);
        if (StationGrid.SelectedItem is not StationItem item) { return; }
        if (!item.IsEmpty)
        {
            var name = item.Name.Length > 0 ? StationNames.Long(item.Name) : $"row {item.Number}";
            if (!await ConfirmDialog.AskAsync(this, $"Delete {name}?", "Are you sure you want to delete this entry?")) { return; }
        }
        var index = _rows.IndexOf(item);
        _rows.RemoveAt(index);
        if (_rows.Count < StationStore.MaxStations) { _rows.Add(new StationItem(0, string.Empty, string.Empty)); }
        RowsChanged(_rows[Math.Min(index, _rows.Count - 1)]);
    }

    private void MoveSelectedBy(int offset)
    {
        if (StationGrid.SelectedItem is StationItem item) { MoveSelectedTo(_rows.IndexOf(item) + offset); }
    }

    private void MoveSelectedTo(int target)
    {
        EndEdit(true);
        if (StationGrid.SelectedItem is not StationItem item) { return; }
        var from = _rows.IndexOf(item);
        target = Math.Clamp(target, 0, _rows.Count - 1);
        if (from == target) { return; }
        _rows.Move(from, target);
        RowsChanged(item);
    }

    /// <summary>Nach Einfügen, Löschen oder Verschieben: neu nummerieren, Auswahl halten, Knöpfe beim Wechsel zum Player neu belegen.</summary>
    private void RowsChanged(StationItem select)
    {
        for (var i = 0; i < _rows.Count; i++) { _rows[i].Number = i + 1; }
        _stationsChanged = true;
        StationGrid.SelectedItem = select;
        StationGrid.ScrollIntoView(select);
        UpdateStationsStatus();
        Dispatcher.UIThread.Post(FocusSelectedRow, DispatcherPriority.Background);
    }

    private void FocusSelectedRow()
    {
        if (_editing is null && StationGrid.SelectedItem is { } item) { StationGrid.ContainerFromItem(item)?.Focus(); }
    }

    private void UpdateStationsStatus()
    {
        if (MainTabs.SelectedIndex == 1) { SetStatus($"{_rows.Count(r => !r.IsEmpty)} entries"); }
    }

    // ==== Sendersuche (radio-browser.info) ====

    private void SearchButton_Click(object? sender, RoutedEventArgs e) => _ = SearchStationAsync();

    /// <summary>Text der Statuszeile; der Hinweis auf die Sendersuche erscheint als Link (wie IsLink in der Windows-Fassung).</summary>
    private void SetStatus(string? text)
    {
        StatusText.Text = text;
        StatusText.Classes.Set("link", text == FindStationsText);
        ToolTip.SetTip(StatusText, text == FindStationsText ? "Search radio-browser.info (Ctrl+F)" : null);
    }

    private void StatusText_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (StatusText.Text != FindStationsText || !e.GetCurrentPoint(StatusText).Properties.IsLeftButtonPressed) { return; }
        e.Handled = true;
        _ = SearchStationAsync();
    }

    /// <summary>Sucht einen Sender und trägt ihn in <paramref name="target"/> ein. Ohne Ziel: die gewählte Zeile der
    /// Senderliste, vom Player-Tab aus die erste leere Zeile (wie in der Windows-Fassung).</summary>
    private async Task SearchStationAsync(StationItem? target = null)
    {
        EndEdit(true);
        if (target is null && MainTabs.SelectedIndex != StationsTab) { target = _rows.FirstOrDefault(r => r.IsEmpty); }
        target ??= StationGrid.SelectedItem as StationItem;
        if (target is null)
        {
            await ShowMessageAsync("Target not selected!", "Select a row in the station list first.");
            return;
        }
        ShowInStationList(target, edit: false);
        var currentName = target.Name.Length > 0 ? StationNames.Short(target.Name) : string.Empty;
        if (await SearchDialog.AskAsync(this, target.Number, currentName) is not { } searchText) { return; }
        if (await SearchResultsWindow.ShowAsync(this, searchText) is not { } found) { return; }
        if (target.Url.Length > 0)
        {
            var name = currentName.Length > 0 ? currentName : $"row {target.Number}";
            if (!await ConfirmDialog.AskAsync(this, $"Overwrite {name}?", "This entry already contains a URL. Do you want to replace it?")) { return; }
        }
        target.Name = found.Name;
        target.Url = found.Url;
        _stationsChanged = true;
        ShowInStationList(target, edit: false);
        UpdateStationsStatus();
        Dispatcher.UIThread.Post(FocusSelectedRow, DispatcherPriority.Background);
    }

    // ==== Settings-Tab ====

    /// <summary>Eintrag einer Auswahlliste: gespeicherter Wert und angezeigter Text.</summary>
    private sealed record Choice(string Value, string Text)
    {
        public override string ToString() => Text;
    }

    private bool _loadingSettings; // Steuerelemente werden gefüllt: Änderungen nicht als Eingabe werten

    private void LoadSettingsTab()
    {
        _loadingSettings = true;
        AutostartCheck.IsChecked = Autostart.IsEnabled();
        AlwaysOnTopCheck.IsChecked = _settings.AlwaysOnTop;
        AutoStopRecordingCheck.IsChecked = _settings.AutoStopRecording;
        StartMiniRadio.IsChecked = _settings.StartMode == 1;
        StartMainRadio.IsChecked = _settings.StartMode != 1;
        Topmost = _settings.AlwaysOnTop;
        _loadingSettings = false;
        FillAutoplayCombo();
        FillOutputCombo();
    }

    /// <summary>„– none –“ und die belegten Senderknöpfe mit Nummer und Kurzname.</summary>
    private void FillAutoplayCombo()
    {
        _loadingSettings = true;
        var choices = new List<Choice> { new("0", "– none –") };
        choices.AddRange(_rows.Take(StationStore.MaxStations).Where(r => r.IsValid).Select(r => new Choice(r.Number.ToString(), $"{r.Number}  {r.ShortName}")));
        AutoplayCombo.ItemsSource = choices;
        AutoplayCombo.SelectedItem = choices.FirstOrDefault(c => c.Value == _settings.AutostartStation.ToString()) ?? choices[0];
        _loadingSettings = false;
    }

    private void FillOutputCombo()
    {
        _loadingSettings = true;
        List<Player.OutputDevice> devices;
        try { devices = Player.GetDevices(); }
        catch (DllNotFoundException) { devices = []; } // libbass.so fehlt: Meldung steht schon in der Anzeige
        // Mehrere ALSA-Einträge einer Soundkarte tragen oft denselben Namen: dann die Kennung dazuschreiben
        var choices = devices.Select((d, i) => new Choice(d.Id,
            i == 0 ? d.Name + " (recommended)" : devices.Count(o => o.Name == d.Name) > 1 ? $"{d.Name} ({d.Id})" : d.Name)).ToList();
        OutputCombo.ItemsSource = choices;
        OutputCombo.SelectedItem = choices.FirstOrDefault(c => c.Value.Equals(_settings.OutputDevice, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault();
        OutputCombo.IsEnabled = choices.Count > 0;
        _loadingSettings = false;
    }

    private void AutoplayCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || AutoplayCombo.SelectedItem is not Choice choice) { return; }
        _settings.AutostartStation = int.Parse(choice.Value, CultureInfo.InvariantCulture);
    }

    private void AutostartCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loadingSettings) { return; }
        var enable = AutostartCheck.IsChecked == true;
        if (Autostart.Set(enable) is { } error)
        {
            SetStatus("Autostart: " + error);
            _loadingSettings = true;
            AutostartCheck.IsChecked = Autostart.IsEnabled();
            _loadingSettings = false;
            return;
        }
        SetStatus(enable ? "Autostart entry created in ~/.config/autostart" : "Autostart entry removed");
    }

    private void AlwaysOnTopCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loadingSettings) { return; }
        Topmost = _settings.AlwaysOnTop = AlwaysOnTopCheck.IsChecked == true;
    }

    private void StartModeRadio_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loadingSettings) { return; }
        _settings.StartMode = StartMiniRadio.IsChecked == true ? 1 : 0;
    }

    private void AutoStopRecordingCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loadingSettings) { return; }
        _settings.AutoStopRecording = AutoStopRecordingCheck.IsChecked == true;
    }

    /// <summary>Geräte können inzwischen angesteckt oder entfernt worden sein (wie in der Windows-Fassung).</summary>
    private void OutputCombo_DropDownOpened(object? sender, EventArgs e)
    {
        try
        {
            if (Player.GetDevices().Count != OutputCombo.ItemCount) { FillOutputCombo(); }
        }
        catch (DllNotFoundException) { /* libbass.so fehlt */ }
    }

    /// <summary>Anderes Ausgabegerät: BASS neu starten und einen laufenden Sender dort weiterspielen.</summary>
    private void OutputCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || OutputCombo.SelectedItem is not Choice choice
            || choice.Value.Equals(_settings.OutputDevice, StringComparison.OrdinalIgnoreCase)) { return; }
        _settings.OutputDevice = choice.Value;
        Log.Write("Ausgabegerät gewählt: " + choice.Value);
        var resume = _player.HasStream || _connecting ? _current : null;
        StopStream();
        if (SetOutputDevice() && resume is not null) { _ = PlayStationAsync(resume); }
        UpdateSettingsStatus();
    }

    private void UpdateSettingsStatus()
    {
        if (MainTabs.SelectedIndex != SettingsTab) { return; }
        if (_initError is not null)
        {
            SetStatus(_initError);
            return;
        }
        var device = _player.CurrentDeviceName;
        SetStatus("Current output: " + device + (device == "Default" ? " (adjusted by system settings)" : string.Empty));
    }

    // ==== History-Tab ====

    private void AddToHistory(string song)
    {
        var entry = new HistoryEntry(DateTime.Now, _current?.ShortName ?? string.Empty, song);
        if (_historySortColumn == 0 && !_historyAscending) { _history.Insert(0, entry); }
        else
        {
            _history.Add(entry);
            SortHistory();
        }
        UpdateHistoryButtons();
        if (MainTabs.SelectedIndex == HistoryTab) { UpdateHistoryStatus(); }
    }

    private void LogHistoryCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        _settings.LogHistory = LogHistoryCheck.IsChecked == true;
        if (!_settings.LogHistory && AutosaveUpDown is not null) { AutosaveUpDown.Value = 0; } // ohne Protokoll auch kein Speichern
    }

    /// <summary>Pfeilknöpfe des Autosave-Felds schmal: Fluent gibt ihnen im Template 34 px Mindestbreite, die sich per Stil nicht
    /// überschreiben lässt. Sonst wird „Export to CSV“ abgeschnitten, wenn das Fenster schmaler ist (kurze oder keine Sendernamen).</summary>
    private void AutosaveUpDown_TemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        if (e.NameScope.Find<ButtonSpinner>("PART_Spinner") is not { } spinner) { return; }
        spinner.TemplateApplied += (_, args) =>
        {
            foreach (var name in new[] { "PART_IncreaseButton", "PART_DecreaseButton" })
            {
                if (args.NameScope.Find<RepeatButton>(name) is not { } button) { continue; }
                button.MinWidth = 0;
                button.Width = 20;
                button.Padding = default;
            }
        };
    }

    private void AutosaveUpDown_ValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        _settings.SaveHistory = (int)(e.NewValue ?? 0);
        if (_settings.SaveHistory > 0 && LogHistoryCheck is not null) { LogHistoryCheck.IsChecked = true; }
    }

    private void ClearHistoryButton_Click(object? sender, RoutedEventArgs e)
    {
        _history.Clear();
        UpdateHistoryButtons();
        UpdateHistoryStatus();
    }

    private async void ExportHistoryButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_history.Count == 0) { return; }
        if (!StorageProvider.CanSave)
        {
            await ShowMessageAsync("Export to CSV", "No file dialog is available on this system.");
            return;
        }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export to CSV",
            SuggestedFileName = HistoryFiles.SuggestedFileName,
            DefaultExtension = "csv",
            FileTypeChoices = [CsvFileType],
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        });
        if (file?.TryGetLocalPath() is not { } path) { return; }
        SortHistoryNormal();
        try { HistoryFiles.Write(path, _history); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ShowMessageAsync("Export to CSV", ex.Message);
        }
        UpdateHistoryButtons();
    }

    private async void DeleteHistoryFilesButton_Click(object? sender, RoutedEventArgs e)
    {
        var files = HistoryFiles.List();
        if (files.Length == 0) { return; }
        var heading = files.Length > 1 ? "Do you want to delete these files?" : "Do you want to delete this file?";
        if (!await ConfirmDialog.AskAsync(this, heading, string.Join(Environment.NewLine, files.Select(Path.GetFileName)), "Delete", "Cancel")) { return; }
        try
        {
            foreach (var file in files) { File.Delete(file); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ShowMessageAsync("Delete all files", ex.Message);
        }
        UpdateHistoryButtons();
    }

    private async void LoadHistoryButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!StorageProvider.CanOpen)
        {
            await ShowMessageAsync("Load history", "No file dialog is available on this system.");
            return;
        }
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load history",
            AllowMultiple = false,
            FileTypeFilter = [CsvFileType],
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(Log.ConfigDirectory),
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) { return; }
        try
        {
            var entries = HistoryFiles.Read(path, out var skipped); // erst vollständig lesen: ein Lesefehler lässt die Liste stehen
            _history.Clear();
            foreach (var entry in entries) { _history.Add(entry); }
            if (skipped > 0) { Log.Write($"LoadHistory: {skipped} unlesbare Zeile(n) in {path} übersprungen"); }
            SortHistory();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ShowMessageAsync("Load history", ex.Message);
        }
        UpdateHistoryButtons();
        UpdateHistoryStatus();
    }

    /// <summary>Klick auf einen Spaltenkopf: unsortierte Spalte aufsteigend, sortierte Spalte umkehren.</summary>
    private void HistoryHeader_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not string tag || !int.TryParse(tag, out var column) || _history.Count == 0) { return; }
        _historyAscending = column != _historySortColumn || !_historyAscending;
        _historySortColumn = column;
        SortHistory();
    }

    private void HistoryList_DoubleTapped(object? sender, TappedEventArgs e) => _ = CopyHistoryEntryAsync();

    private void HistoryList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            RemoveSelectedHistoryEntries();
            e.Handled = true;
        }
    }

    private void HistoryMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e) => e.Cancel = HistoryList.SelectedItems?.Count is null or 0;

    private async void HistoryGoogleMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is HistoryEntry { Song.Length: > 0 } entry)
        {
            await Launcher.LaunchUriAsync(new Uri("https://www.google.com/search?q=" + Uri.EscapeDataString(entry.Song.Trim())));
        }
    }

    private void HistoryCopyMenuItem_Click(object? sender, RoutedEventArgs e) => _ = CopyHistoryEntryAsync();

    private void HistoryRemoveMenuItem_Click(object? sender, RoutedEventArgs e) => RemoveSelectedHistoryEntries();

    private async Task CopyHistoryEntryAsync()
    {
        if (HistoryList.SelectedItem is HistoryEntry entry && Clipboard is not null) { await Clipboard.SetTextAsync(entry.ClipboardText); }
    }

    private void RemoveSelectedHistoryEntries()
    {
        var selected = HistoryList.SelectedItems?.OfType<HistoryEntry>().ToList() ?? [];
        if (selected.Count == 0) { return; }
        var first = selected.Min(_history.IndexOf);
        foreach (var entry in selected) { _history.Remove(entry); }
        if (_history.Count > 0)
        {
            HistoryList.SelectedIndex = Math.Clamp(first - 1, 0, _history.Count - 1);
            HistoryList.ContainerFromIndex(HistoryList.SelectedIndex)?.Focus();
        }
        UpdateHistoryButtons();
        UpdateHistoryStatus();
    }

    /// <summary>Normalzustand: nach Zeit absteigend, neueste Einträge oben.</summary>
    private void SortHistoryNormal()
    {
        _historySortColumn = 0;
        _historyAscending = false;
        SortHistory();
    }

    private void SortHistory()
    {
        var selected = HistoryList.SelectedItems?.OfType<HistoryEntry>().ToList() ?? [];
        IEnumerable<HistoryEntry> sorted = _historySortColumn switch
        {
            1 => _history.OrderBy(h => h.Station, StringComparer.CurrentCultureIgnoreCase).ThenBy(h => h.Time),
            2 => _history.OrderBy(h => h.Song, StringComparer.CurrentCultureIgnoreCase).ThenBy(h => h.Time),
            _ => _history.OrderBy(h => h.Time),
        };
        var list = (_historyAscending ? sorted : sorted.Reverse()).ToList();
        if (!list.SequenceEqual(_history))
        {
            _history.Clear();
            foreach (var entry in list) { _history.Add(entry); }
            foreach (var entry in selected) { HistoryList.SelectedItems?.Add(entry); }
        }
        UpdateHistoryHeaders();
    }

    /// <summary>Sortierpfeil wie in der Windows-Fassung: „↓“ aufsteigend, „↑“ absteigend.</summary>
    private void UpdateHistoryHeaders()
    {
        string Arrow(int column) => column != _historySortColumn ? string.Empty : _historyAscending ? " ↓" : " ↑";
        HistoryTimeHeader.Content = "Time" + Arrow(0);
        HistoryStationHeader.Content = "Station" + Arrow(1);
        HistorySongHeader.Content = "Song" + Arrow(2);
    }

    private void UpdateHistoryButtons()
    {
        ClearHistoryButton.IsEnabled = ExportHistoryButton.IsEnabled = _history.Count > 0;
        LoadHistoryButton.IsEnabled = DeleteHistoryFilesButton.IsEnabled = HistoryFiles.List().Length > 0;
    }

    private void UpdateHistoryStatus()
    {
        var count = _history.Count;
        var total = (_totalPlayed + _playTime.Elapsed).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        SetStatus(count > 0 ? $"{count} {(count == 1 ? "entry" : "entries")} ({total})" : string.Empty);
    }

    /// <summary>Beim Beenden: Protokoll speichern und nur die eingestellte Anzahl Dateien behalten.</summary>
    private void AutosaveHistory()
    {
        if (!_settings.LogHistory || _settings.SaveHistory <= 0 || _history.Count == 0) { return; }
        SortHistoryNormal();
        try { HistoryFiles.Autosave(_history, _settings.SaveHistory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("History nicht gespeichert: " + ex.Message); }
    }

    private static readonly FilePickerFileType CsvFileType = new("CSV files") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] };

    [GeneratedRegex(@"(\d+)Hz")]
    private static partial Regex HzRegex();

    [GeneratedRegex(@"(\d+)bit")]
    private static partial Regex BitRegex();
}
