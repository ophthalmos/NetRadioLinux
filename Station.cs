using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetRadioLinux;

/// <summary>Ein Eintrag der Senderdatei, im Format der Windows-Fassung (Number, Name, Url).</summary>
public sealed record Station(int Number, string? Name, string? Url);

/// <summary>Eine Zeile der Senderliste. Die ersten 25 Zeilen liegen auf den Senderknöpfen, weitere Zeilen sind „geparkt“.
/// Der Name darf die Kurz-/Langform der Windows-Fassung enthalten: „{DLF live|Deutschlandfunk live}“, „SWR 3[ - Popwelle]“.</summary>
public sealed class StationItem(int number, string name, string url) : INotifyPropertyChanged
{
    private int _number = number;
    private string _name = name;
    private string _url = url;
    private bool _isActive;
    private bool _isEditing;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Number
    {
        get => _number;
        set { if (Set(ref _number, value)) { Notify(nameof(NumberText)); Notify(nameof(IsParked)); Notify(nameof(ToolTipText)); } }
    }

    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value ?? string.Empty)) { NotifyNames(); } }
    }

    public string Url
    {
        get => _url;
        set { if (Set(ref _url, value ?? string.Empty)) { Notify(nameof(IsValid)); Notify(nameof(IsEmpty)); NotifyNames(); } }
    }

    /// <summary>Knopf des gerade gewählten Senders.</summary>
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    /// <summary>Zeile wird in der Senderliste gerade bearbeitet.</summary>
    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value); }

    public bool IsValid => !string.IsNullOrWhiteSpace(Url);
    public bool IsEmpty => string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(Url);
    public bool IsParked => Number > StationStore.MaxStations;
    public string NumberText => Number + ".";

    /// <summary>Langname für Anzeige und Tooltip; ohne Namen der Servername aus der URL.</summary>
    public string LongName => StationNames.Long(Name) is { Length: > 0 } name ? name : HostName(Url);

    /// <summary>Beschriftung des Senderknopfs; „-“ für einen leeren Platz.</summary>
    public string ShortName => !IsValid ? "-" : StationNames.Short(Name) is { Length: > 0 } name ? name : HostName(Url);

    public string? ToolTipText => IsValid ? $"{LongName} ({Number})" : null;

    public Station ToStation() => new(Number, Name, Url);

    public void Clear()
    {
        Name = string.Empty;
        Url = string.Empty;
    }

    private void NotifyNames()
    {
        Notify(nameof(LongName));
        Notify(nameof(ShortName));
        Notify(nameof(ToolTipText));
        Notify(nameof(IsEmpty));
    }

    private static string HostName(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) { return false; }
        field = value;
        Notify(property!);
        return true;
    }

    private void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

/// <summary>Kurz- und Langform von Sendernamen, wie <c>Utilities.StationShort</c>/<c>StationLong</c> der Windows-Fassung.</summary>
internal static partial class StationNames
{
    /// <summary>Langform: „{DLF live|Deutschlandfunk live}“ → „Deutschlandfunk live“, „SWR 3[ - Popwelle]“ → „SWR 3 - Popwelle“.</summary>
    public static string Long(string? caption)
    {
        if (string.IsNullOrEmpty(caption)) { return string.Empty; }
        caption = LongCaptionRegex().Replace(caption, "$1");
        caption = caption.Replace("[", string.Empty).Replace("]", string.Empty).Replace("{", string.Empty).Replace("}", string.Empty);
        return MultipleSpacesRegex().Replace(caption, " ").Trim();
    }

    /// <summary>Kurzform für die Knöpfe: aus „{a|b}“ wird a, „[…]“ entfällt, nach dem zweiten Leerzeichen wird abgeschnitten.</summary>
    public static string Short(string? s)
    {
        if (string.IsNullOrEmpty(s)) { return string.Empty; }
        s = ShortCaptionPart1Regex().Replace(s, "$1");
        s = RemoveBracketsRegex().Replace(s, string.Empty);
        s = MultipleSpacesRegex().Replace(s, " ");
        var m = TruncateAfterSecondSpaceRegex().Match(s);
        if (m.Success) { s = m.Groups[1].Value; }
        return s.Trim();
    }

    [GeneratedRegex(@"[\[{].*\||[\[{](.*)[]}]")]
    private static partial Regex LongCaptionRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultipleSpacesRegex();

    [GeneratedRegex(@"[\[{]([^\]|}]*)\|.*[]}]")]
    private static partial Regex ShortCaptionPart1Regex();

    [GeneratedRegex(@"[\[{][^\]|}]*[]}]")]
    private static partial Regex RemoveBracketsRegex();

    [GeneratedRegex(@"(.+? .+?) ")]
    private static partial Regex TruncateAfterSecondSpaceRegex();
}

/// <summary>Senderliste in ~/.config/NetRadio/NetRadio.stations.json – dasselbe Format wie in der Windows-Fassung,
/// eine Liste von dort lässt sich also einfach hineinkopieren. Mindestens 25 Zeilen (eine je Knopf), mehr sind erlaubt.</summary>
internal static class StationStore
{
    public const int MaxStations = 25;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Umlaute lesbar speichern
    };

    public static string FilePath => Path.Combine(Log.ConfigDirectory, "NetRadio.stations.json");

    public static List<StationItem> Load()
    {
        List<Station> stations;
        try
        {
            if (File.Exists(FilePath))
            {
                stations = JsonSerializer.Deserialize<List<Station>>(File.ReadAllText(FilePath), Options) ?? [];
            }
            else
            {
                stations = Defaults();
                Save(stations.Select(s => new StationItem(s.Number, s.Name ?? string.Empty, s.Url ?? string.Empty)));
                Log.Write("Senderliste angelegt: " + FilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write("Senderliste nicht lesbar: " + ex.Message);
            stations = Defaults();
        }
        var items = stations.OrderBy(s => s.Number).Select((s, i) => new StationItem(i + 1, s.Name?.Trim() ?? string.Empty, s.Url?.Trim() ?? string.Empty)).ToList();
        while (items.Count < MaxStations) { items.Add(new StationItem(items.Count + 1, string.Empty, string.Empty)); }
        return items;
    }

    /// <summary>Speichert alle Zeilen; leere Zeilen am Ende entfallen.</summary>
    public static void Save(IEnumerable<StationItem> items)
    {
        var list = items.Select(i => i.ToStation()).ToList();
        while (list.Count > 0 && string.IsNullOrWhiteSpace(list[^1].Name) && string.IsNullOrWhiteSpace(list[^1].Url)) { list.RemoveAt(list.Count - 1); }
        try
        {
            Directory.CreateDirectory(Log.ConfigDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Senderliste nicht gespeichert: " + ex.Message);
        }
    }

    /// <summary>Startliste: ein MP3- und zwei AAC-Sender (Radio Swiss Jazz sendet AAC+).</summary>
    private static List<Station> Defaults() =>
    [
        new(1, "NDR 2 (Schleswig-Holstein)", "https://icecast.ndr.de/ndr/ndr2/schleswigholstein/mp3/128/stream.mp3"),
        new(2, "{DLF live|Deutschlandfunk live}", "https://st01.sslstream.dlf.de/dlf/01/low/aac/stream.aac?aggregator=web"),
        new(3, "[Radio ]SwissJazz", "https://stream.srg-ssr.ch/m/rsj/aacp_96"),
    ];
}
