using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetRadioLinux;

/// <summary>Einstellungen in ~/.config/NetRadio/NetRadio.settings.json.</summary>
internal sealed class AppSettings
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>Lautstärke 0…100.</summary>
    public int Volume { get; set; } = 80;

    /// <summary>Titelwechsel im History-Tab protokollieren.</summary>
    public bool LogHistory { get; set; } = true;

    /// <summary>Anzahl der beim Beenden gespeicherten Protokolldateien, die aufbewahrt werden (0 = nicht speichern).</summary>
    public int SaveHistory { get; set; }

    /// <summary>Sender, der beim Start spielt (1…25; 0 = keiner). <c>--play Nummer</c> auf der Kommandozeile hat Vorrang.</summary>
    public int AutostartStation { get; set; }

    /// <summary>Fenster immer im Vordergrund.</summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>Aufnahme beim nächsten Titelwechsel beenden (und die Wiedergabe anhalten, wie in der Windows-Fassung).</summary>
    public bool AutoStopRecording { get; set; }

    /// <summary>Start mit dem Hauptfenster (0) oder dem MiniPlayer (1), wie StartMode der Windows-Fassung (ohne Tray-Modus).</summary>
    public int StartMode { get; set; }

    /// <summary>Position des Hauptfensters; null: beim ersten Mal mittig auf dem Bildschirm.</summary>
    public int? FormPosX { get; set; }

    public int? FormPosY { get; set; }

    /// <summary>Position des MiniPlayers; null: beim ersten Mal an der Stelle des Hauptfensters.</summary>
    public int? MiniPosX { get; set; }

    public int? MiniPosY { get; set; }

    /// <summary>Häufigkeit der automatischen Update-Prüfung beim Start: 0 = täglich, 1 = wöchentlich, 2 = monatlich, 3 = nie
    /// (wie UpdateIndex der Windows-Fassung).</summary>
    public int UpdateIndex { get; set; } = 1;

    /// <summary>Zeitpunkt (UTC) der letzten erfolgreichen Update-Prüfung.</summary>
    public DateTime LastUpdateCheck { get; set; }

    /// <summary>Abstand der automatischen Prüfungen; null: nie automatisch prüfen.</summary>
    [JsonIgnore]
    public TimeSpan? UpdateInterval => UpdateIndex switch
    {
        0 => TimeSpan.FromDays(1),
        2 => TimeSpan.FromDays(30),
        3 => null,
        _ => TimeSpan.FromDays(7),
    };

    /// <summary>ALSA-Kennung des Ausgabegeräts (etwa „pulse“ oder „sysdefault:CARD=PCH“); „default“ folgt der Systemeinstellung.</summary>
    public string OutputDevice { get; set; } = Player.DefaultDevice;

    private static string FilePath => Path.Combine(Log.ConfigDirectory, "NetRadio.settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write("Einstellungen nicht lesbar: " + ex.Message);
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.ConfigDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Einstellungen nicht gespeichert: " + ex.Message);
        }
    }
}
