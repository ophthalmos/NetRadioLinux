using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NetRadioLinux;

/// <summary>Ein Sender, gespeichert wie in der Windows-Fassung (Number, Name, Url). Der Name darf deren Kurz-/Langform
/// enthalten: „{DLF live|Deutschlandfunk live}“ oder „SWR 3[ - Popwelle]“; angezeigt wird hier die Langform.</summary>
public sealed partial record Station(int Number, string Name, string Url)
{
    [JsonIgnore]
    public bool IsValid => !string.IsNullOrWhiteSpace(Url);

    /// <summary>Langname wie <c>Utilities.StationLong</c> der Windows-Fassung.</summary>
    [JsonIgnore]
    public string DisplayName
    {
        get
        {
            if (string.IsNullOrEmpty(Name)) { return Url ?? string.Empty; }
            var caption = LongCaptionRegex().Replace(Name, "$1");
            caption = caption.Replace("[", string.Empty).Replace("]", string.Empty).Replace("{", string.Empty).Replace("}", string.Empty);
            return MultipleSpacesRegex().Replace(caption, " ").Trim();
        }
    }

    [GeneratedRegex(@"[\[{].*\||[\[{](.*)[]}]")]
    private static partial Regex LongCaptionRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultipleSpacesRegex();
}

/// <summary>Senderliste in ~/.config/NetRadio/NetRadio.stations.json – dasselbe Format wie in der Windows-Fassung,
/// eine Liste von dort lässt sich also einfach hineinkopieren.</summary>
internal static class StationStore
{
    public const int MaxStations = 25;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Umlaute lesbar speichern
    };

    public static string FilePath { get; } = Path.Combine(Log.ConfigDirectory, "NetRadio.stations.json");

    public static List<Station> Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                var defaults = Defaults();
                Save(defaults);
                Log.Write("Senderliste angelegt: " + FilePath);
                return defaults;
            }
            var list = JsonSerializer.Deserialize<List<Station>>(File.ReadAllText(FilePath), Options) ?? [];
            return [.. list.Where(s => s.IsValid).OrderBy(s => s.Number).Take(MaxStations)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write("Senderliste nicht lesbar: " + ex.Message);
            return Defaults();
        }
    }

    public static void Save(List<Station> stations)
    {
        Directory.CreateDirectory(Log.ConfigDirectory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(stations, Options));
    }

    /// <summary>Startliste: ein MP3- und zwei AAC-Sender (Radio Swiss Jazz sendet AAC+).</summary>
    private static List<Station> Defaults() =>
    [
        new(1, "NDR 2 (Schleswig-Holstein)", "https://icecast.ndr.de/ndr/ndr2/schleswigholstein/mp3/128/stream.mp3"),
        new(2, "{DLF live|Deutschlandfunk live}", "https://st01.sslstream.dlf.de/dlf/01/low/aac/stream.aac?aggregator=web"),
        new(3, "[Radio ]SwissJazz", "https://stream.srg-ssr.ch/m/rsj/aacp_96"),
    ];
}
