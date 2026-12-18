using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NetRadioLinux;

/// <summary>Eine Zeile der Ergebnisliste; der Name lässt sich vor dem Übernehmen ändern.</summary>
public sealed class SearchResultItem(RadioStation station) : INotifyPropertyChanged
{
    private string _name = station.DisplayName;
    private bool _isEditing;

    public event PropertyChangedEventHandler? PropertyChanged;

    public RadioStation Station { get; } = station;
    public string Url => Station.Url;

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        set => Set(ref _isEditing, value);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) { return; }
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>Suchergebnisse von radio-browser.info (Vorbild: frmBrowser der Windows-Fassung). Ergebnis: gewählter Sender
/// als (Name, Url) oder null.</summary>
public partial class SearchResultsWindow : Window
{
    private readonly ObservableCollection<SearchResultItem> _items = [];
    private readonly CancellationTokenSource _cancel = new();
    private string _searchText = string.Empty;
    private SearchResultItem? _editing;
    private string _editBackup = string.Empty;

    public SearchResultsWindow()
    {
        InitializeComponent();
        ResultList.ItemsSource = _items;
        UpdateButtons();
        // Tasten vor der Liste auswerten: Enter soll übernehmen, nicht nur die Zeile wählen
        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Sucht nach <paramref name="searchText"/> und lässt einen Sender wählen.</summary>
    public static async Task<(string Name, string Url)?> ShowAsync(Window owner, string searchText)
    {
        var window = new SearchResultsWindow { _searchText = searchText };
        return await window.ShowModalAsync<(string, string)?>(owner);
    }

    private async void Window_Opened(object? sender, EventArgs e)
    {
        try
        {
            var stations = await RadioBrowser.SearchAsync(_searchText, ShowServer, _cancel.Token);
            if (stations.Count == 0)
            {
                await ConfirmDialog.ShowMessageAsync(this, "No results found!", $"No stations matching '{_searchText}' were found.");
                Close(null);
                return;
            }
            foreach (var station in stations) { _items.Add(new SearchResultItem(station)); }
            ResultList.SelectedIndex = 0;
            StatusText.Text = $"{_items.Count} {(_items.Count == 1 ? "item" : "items")} found. Press <Alt+Enter> or <F4> for details.";
            Dispatcher.UIThread.Post(FocusSelected, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { /* Fenster während der Suche geschlossen */ }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or System.Text.Json.JsonException or System.IO.IOException)
        {
            await ConfirmDialog.ShowMessageAsync(this, "The search failed.", ex.Message);
            Close(null);
        }
    }

    private void ShowServer(string server) => Dispatcher.UIThread.Post(() => StatusText.Text = "Connecting to: " + server);

    private void Window_Closing(object? sender, WindowClosingEventArgs e) => _cancel.Cancel();

    private void Window_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_editing is not null) { return; } // Eingaben im Namensfeld behandelt EditBox_KeyDown
        switch (e.Key)
        {
            case Key.Escape: Close(null); break;
            case Key.F2 when e.KeyModifiers == KeyModifiers.None: BeginEdit(); break;
            case Key.F4 when e.KeyModifiers == KeyModifiers.None: _ = ShowPropertiesAsync(); break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.Alt: _ = ShowPropertiesAsync(); break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && ResultList.IsKeyboardFocusWithin: Accept(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ResultList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_editing is not null && ResultList.SelectedItem != _editing) { EndEdit(true); }
        UpdateButtons();
    }

    private void ResultList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_editing is null) { Accept(); }
    }

    private void EditButton_Click(object? sender, RoutedEventArgs e) => BeginEdit();

    private void PropertiesButton_Click(object? sender, RoutedEventArgs e) => _ = ShowPropertiesAsync();

    private void AcceptButton_Click(object? sender, RoutedEventArgs e) => Accept();

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(null);

    private void EditBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            EndEdit(e.Key == Key.Enter);
            FocusSelected();
            e.Handled = true;
        }
    }

    private void EditBox_LostFocus(object? sender, RoutedEventArgs e) => EndEdit(true);

    private async void Accept()
    {
        EndEdit(true);
        if (ResultList.SelectedItem is not SearchResultItem item) { return; }
        var url = item.Url.Trim();
        if (!WebUrl.IsWebUrl(url)) // fremde Daten: nur http/https übernehmen, keine Dateien oder anderen Protokolle
        {
            await ConfirmDialog.ShowMessageAsync(this, "Invalid link!", $"'{url}' is not a valid URL.");
            return;
        }
        Close((item.Name.Trim(), url));
    }

    private void BeginEdit()
    {
        if (ResultList.SelectedItem is not SearchResultItem item || item == _editing) { return; }
        EndEdit(true);
        _editing = item;
        _editBackup = item.Name;
        item.IsEditing = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (ResultList.ContainerFromItem(item)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } box)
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
        item.Name = commit && item.Name.Trim().Length > 0 ? item.Name.Trim() : _editBackup;
        item.IsEditing = false;
    }

    /// <summary>Angaben zum gewählten Sender; „Previous“/„Next“ blättern in der Liste.</summary>
    private async Task ShowPropertiesAsync()
    {
        EndEdit(true);
        while (ResultList.SelectedItem is SearchResultItem item)
        {
            var index = _items.IndexOf(item);
            var step = await StationInfoDialog.ShowAsync(this, item.Station, index + 1, _items.Count);
            if (step == 0) { break; }
            ResultList.SelectedIndex = Math.Clamp(index + step, 0, _items.Count - 1);
            ResultList.ScrollIntoView(ResultList.SelectedIndex);
        }
        FocusSelected();
    }

    private void FocusSelected()
    {
        if (ResultList.SelectedItem is { } item) { ResultList.ContainerFromItem(item)?.Focus(); }
    }

    private void UpdateButtons()
    {
        var hasSelection = ResultList.SelectedItem is not null;
        EditButton.IsEnabled = PropertiesButton.IsEnabled = AcceptButton.IsEnabled = hasSelection;
        EditMenuItem.IsEnabled = PropertiesMenuItem.IsEnabled = AcceptMenuItem.IsEnabled = hasSelection;
    }
}
