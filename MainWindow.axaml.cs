using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;

namespace NetRadioLinux;

public partial class MainWindow : Window
{
    private readonly Player _player = new();
    private List<Station> _stations = [];
    private Station? _current; // gewählter Sender, auch während des Verbindens; null = gestoppt
    private bool _audioReady;

    public MainWindow()
    {
        InitializeComponent();
    }

    // ==== Fenster ====

    private void Window_Opened(object? sender, EventArgs e)
    {
        _stations = StationStore.Load();
        StationList.ItemsSource = _stations;
        if (_stations.Count > 0) { StationList.SelectedIndex = 0; }

        _player.TagsChanged += Player_TagsChanged;
        _player.ConnectionLost += Player_ConnectionLost;
        _player.Volume = (float)(VolumeSlider.Value / 100);
        var error = _player.Init();
        _audioReady = error is null;
        if (!_audioReady) { TitleText.Text = error; }
        UpdateButton();

        if (_audioReady && Program.StartStation is int number && _stations.Find(s => s.Number == number) is { } start)
        {
            StationList.SelectedItem = start;
            _ = PlayAsync(start);
        }
    }

    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        _player.TagsChanged -= Player_TagsChanged;
        _player.ConnectionLost -= Player_ConnectionLost;
        _player.Dispose();
        Log.Write("Ende");
    }

    // ==== Bedienung ====

    private void StationList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (StationList.SelectedItem is Station station) { _ = PlayAsync(station); }
    }

    private void StationList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && StationList.SelectedItem is Station station)
        {
            _ = PlayAsync(station);
            e.Handled = true;
        }
    }

    private void PlayStopButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_current is not null) { Stop(); }
        else if (StationList.SelectedItem is Station station) { _ = PlayAsync(station); }
    }

    private void VolumeSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        _player.Volume = (float)(e.NewValue / 100);
        if (VolumeText is not null) { VolumeText.Text = $"{e.NewValue:0} %"; }
    }

    // ==== Wiedergabe ====

    private async Task PlayAsync(Station station)
    {
        if (!_audioReady) { return; }
        _current = station;
        StationText.Text = station.DisplayName;
        TitleText.Text = "Verbinde …";
        InfoText.Text = string.Empty;
        UpdateButton();

        var error = await _player.PlayAsync(station.Url);
        if (_current != station) { return; } // inzwischen anderer Sender oder gestoppt
        if (error is not null)
        {
            _current = null;
            TitleText.Text = error;
            UpdateButton();
            return;
        }
        ShowTags();
    }

    private void Stop()
    {
        _current = null;
        _player.Stop();
        TitleText.Text = "Gestoppt";
        InfoText.Text = string.Empty;
        UpdateButton();
    }

    private void ShowTags()
    {
        var tags = _player.Tags;
        if (tags is null) { return; }
        TitleText.Text = tags.ToString();
        var info = tags.ChannelInfo?.ToString() ?? string.Empty;
        if (tags.Bitrate > 0) { info += $" · {tags.Bitrate} kbit/s"; }
        if (tags.StationName.Length > 0) { info += " · " + tags.StationName; }
        InfoText.Text = info;
    }

    private void UpdateButton()
    {
        PlayStopButton.Content = _current is null ? "Abspielen" : "Stopp";
        PlayStopButton.IsEnabled = _audioReady;
    }

    // ==== Ereignisse des Players (BASS-Threads) ====

    private void Player_TagsChanged() => Dispatcher.UIThread.Post(() => { if (_current is not null) { ShowTags(); } });

    private void Player_ConnectionLost() => Dispatcher.UIThread.Post(() =>
    {
        if (_current is null) { return; }
        Stop();
        TitleText.Text = "Der Sender hat die Verbindung beendet.";
    });
}
