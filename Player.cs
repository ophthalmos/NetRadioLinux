using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NetRadio.cls;

namespace NetRadioLinux;

/// <summary>Wiedergabe über BASS: Initialisierung, Plugins, Sender öffnen, Pause und Stopp, Lautstärke, Pegel, Titel aus den
/// Metadaten. Alle öffentlichen Methoden auf dem UI-Thread aufrufen; die Ereignisse kommen aus BASS-Threads.</summary>
internal sealed class Player : IDisposable
{
    /// <summary>Plugins, die geladen werden, sofern sie neben dem Programm liegen. AAC braucht unter Linux libbass_aac.so
    /// (unter Windows spielt BASS AAC über Media Foundation, das es hier nicht gibt).</summary>
    private static readonly string[] PluginFiles = ["libbass_aac.so", "libbassflac.so", "libbassopus.so", "libbasshls.so"];

    // Delegates in Feldern halten, solange BASS sie aufrufen kann
    private readonly SYNCPROC _metaSync;
    private readonly SYNCPROC _oggSync;
    private readonly SYNCPROC _downloadEnded;
    private readonly DOWNLOADPROC _download;

    private IntPtr _agent;
    private bool _available;   // libbass.so geladen und passend
    private bool _initialized;
    private int _stream;
    private int _streamRequest; // Abspielwunsch, zu dem _stream gehört (steht bei OnDownload in user)
    private int _request; // zählt Abspielwünsche hoch; ein überholter Stream wird nach dem Öffnen gleich wieder freigegeben
    private float _volume = 0.8f;

    public Player()
    {
        _metaSync = OnMeta;
        _oggSync = OnOggChange;
        _downloadEnded = OnDownloadEnded;
        _download = OnDownload;
    }

    /// <summary>Titel oder Senderangaben haben sich geändert (BASS-Thread).</summary>
    public event Action? TagsChanged;

    /// <summary>Der Sender hat die Verbindung beendet (BASS-Thread).</summary>
    public event Action? ConnectionLost;

    /// <summary>Angaben zum laufenden Stream oder null.</summary>
    public StreamTags? Tags { get; private set; }

    /// <summary>true, wenn beim Öffnen Titel oder Senderangaben gefunden wurden (wie BASS_TAG_GetFromURL).</summary>
    public bool TagsFound { get; private set; }

    /// <summary>Ein Stream ist geöffnet (spielt, puffert oder ist pausiert).</summary>
    public bool HasStream => _stream != 0;

    /// <summary>Der Stream spielt oder füllt gerade seinen Puffer nach.</summary>
    public bool IsPlaying => _stream != 0 && Bass.BASS_ChannelIsActive(_stream) is BASSActive.BASS_ACTIVE_PLAYING or BASSActive.BASS_ACTIVE_STALLED;

    /// <summary>Der Puffer ist leer, der Sender liefert gerade nichts.</summary>
    public bool IsStalled => _stream != 0 && Bass.BASS_ChannelIsActive(_stream) == BASSActive.BASS_ACTIVE_STALLED;

    public bool IsPaused => _stream != 0 && Bass.BASS_ChannelIsActive(_stream) == BASSActive.BASS_ACTIVE_PAUSED;

    /// <summary>Lautstärke 0…1.</summary>
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_stream != 0) { Bass.BASS_ChannelSetAttribute(_stream, BASSAttribute.BASS_ATTRIB_VOL, _volume); }
        }
    }

    /// <summary>Kennung des Standardgeräts (ALSA „default“, folgt der Systemeinstellung).</summary>
    public const string DefaultDevice = "default";

    /// <summary>Ein Ausgabegerät: BASS-Nummer, ALSA-Kennung (eindeutig, wird gespeichert) und Anzeigename.</summary>
    public sealed record OutputDevice(int Number, string Id, string Name);

    /// <summary>ALSA-Einträge ohne eigene Ausgabe (Umrechner, Effekte, Aufnahme): BASS listet alle PCM-Definitionen auf.</summary>
    private static readonly string[] HiddenDevices = ["lavrate", "samplerate", "speexrate", "speex", "upmix", "vdownmix", "a52", "null", "oss"];
    private static readonly string[] HiddenPrefixes = ["dsnoop:", "surround", "usbstream:"];

    /// <summary>Die wählbaren Ausgabegeräte; das erste ist das Standardgerät.</summary>
    public static List<OutputDevice> GetDevices()
    {
        var devices = new List<OutputDevice>();
        BASS_DEVICEINFO? info;
        for (var n = 1; (info = Bass.BASS_GetDeviceInfo(n)) is not null; n++) // 0 = „No sound“
        {
            var id = n == 1 ? DefaultDevice : info.driver ?? string.Empty;
            if (!info.IsEnabled || id.Length == 0 || HiddenDevices.Contains(id) || HiddenPrefixes.Any(p => id.StartsWith(p, StringComparison.Ordinal))) { continue; }
            devices.Add(new OutputDevice(n, id, n == 1 ? "Default" : string.IsNullOrWhiteSpace(info.name) ? id : info.name.Trim()));
        }
        return devices;
    }

    private static bool IsDefault(string? id) => string.IsNullOrEmpty(id) || id.Equals(DefaultDevice, StringComparison.OrdinalIgnoreCase);

    /// <summary>BASS-Gerätenummer zu einer gespeicherten Kennung; -1 (Standardgerät), wenn es das Gerät nicht mehr gibt.</summary>
    private static int DeviceNumber(string? id) => IsDefault(id) ? -1 : GetDevices().FirstOrDefault(d => d.Id == id)?.Number ?? -1;

    /// <summary>Wechselt das Ausgabegerät (auch als neuer Versuch, wenn die Tonausgabe bisher nicht bereit war). Ein laufender
    /// Sender wird dabei beendet; der Aufrufer startet ihn neu. Liefert null oder einen Fehlertext.</summary>
    public string? ChangeDevice(string id)
    {
        if (!_available) { return MissingLibrary; }
        Stop();
        if (_initialized) { Bass.BASS_Free(); }
        _initialized = false;
        return InitDevice(id); // die Plugins bleiben über BASS_Free hinweg geladen
    }

    private string? InitDevice(string? id)
    {
        var device = DeviceNumber(id);
        if (!Bass.BASS_Init(device, 44100, BASSInit.BASS_DEVICE_DEFAULT, IntPtr.Zero))
        {
            var error = Bass.BASS_ErrorGetCode();
            Log.Write($"BASS_Init({device}, {id}): {error}");
            if (device == -1) { return "No audio output: " + Describe(error); }
            return InitDevice(null); // gewähltes Gerät nicht verfügbar: Standardgerät
        }
        _initialized = true;
        var info = Bass.BASS_GetDeviceInfo(Bass.BASS_GetDevice());
        Log.Write($"BASS_Init: Gerät {Bass.BASS_GetDevice()} ({info?.name}, {info?.driver})");
        return null;
    }

    /// <summary>Anzeigename des gerade benutzten Ausgabegeräts.</summary>
    public string CurrentDeviceName
    {
        get
        {
            var device = _initialized ? Bass.BASS_GetDevice() : -1;
            return device <= 1 ? "Default" : Bass.BASS_GetDeviceInfo(device)?.name ?? "Default";
        }
    }

    /// <summary>Version der geladenen BASS-Bibliothek (z. B. „2.4.18.3“) oder null, wenn libbass.so fehlt.</summary>
    public static string? BassVersion
    {
        get
        {
            try { return Bass.BASS_GetVersion(4).ToString(); }
            catch (DllNotFoundException) { return null; }
        }
    }

    private const string MissingLibrary = "The BASS library (libbass.so) is missing.";

    /// <summary>false, wenn libbass.so fehlt oder nicht passt; dann hilft kein neuer Versuch.</summary>
    public bool IsAvailable => _available;

    /// <summary>Initialisiert BASS und lädt die vorhandenen Plugins. Liefert null oder einen Fehlertext.</summary>
    public string? Init(string? deviceName = null)
    {
        try
        {
            var version = Bass.BASS_GetVersion(4);
            Log.Write("BASS " + version);
            if (Bass.HiWord(Bass.BASS_GetVersion()) < Bass.BASSVERSION) { return $"Wrong BASS version ({version})."; }
        }
        catch (DllNotFoundException)
        {
            Log.Write("libbass.so fehlt in " + AppContext.BaseDirectory);
            return MissingLibrary;
        }
        _available = true;

        _agent = Marshal.StringToCoTaskMemUTF8($"NetRadio/{typeof(Player).Assembly.GetName().Version?.ToString(3)} (Linux)");
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_UNICODE, 1);
        Bass.BASS_SetConfigPtr(BASSConfig.BASS_CONFIG_NET_AGENT, _agent);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_BUFFER, 2000);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_PREBUF, 50);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_TIMEOUT, 5000);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_PLAYLIST, 1);

        LoadPlugins(); // braucht keine Tonausgabe; so sind sie auch da, wenn diese erst später bereit ist
        return InitDevice(deviceName);
    }

    /// <summary>Lädt die Plugins einmal beim Start; sie bleiben auch über BASS_Free und einen Gerätewechsel hinweg geladen.</summary>
    private static void LoadPlugins()
    {
        foreach (var file in PluginFiles)
        {
            var path = Path.Combine(AppContext.BaseDirectory, file);
            if (!File.Exists(path)) { Log.Write("Plugin fehlt: " + file); continue; }
            var handle = Bass.BASS_PluginLoad(path);
            Log.Write(handle != 0 ? "Plugin geladen: " + file : $"Plugin {file} nicht geladen: {Bass.BASS_ErrorGetCode()}");
        }
    }

    /// <summary>Öffnet und startet einen Sender. Liefert null bei Erfolg (oder wenn inzwischen ein anderer Sender gewählt
    /// bzw. gestoppt wurde), sonst einen Fehlertext.</summary>
    public async Task<string?> PlayAsync(string url)
    {
        var request = ++_request;
        FreeStream();
        if (!_initialized) { return "BASS is not initialized."; }
        if (!IsWebUrl(url)) { return "Invalid address – only http and https are supported."; }

        Log.Write("Öffne " + url);
        // BASS_ErrorGetCode gilt je Thread: im selben Thread abfragen, in dem der Stream geöffnet wurde
        var (handle, createError) = await Task.Run(() =>
        {
            var h = Bass.BASS_StreamCreateURL(url, 0, BASSFlag.BASS_STREAM_STATUS, _download, request);
            return (h, h == 0 ? Bass.BASS_ErrorGetCode() : BASSError.BASS_OK);
        });
        if (request != _request) // während des Öffnens überholt
        {
            if (handle != 0) { Bass.BASS_StreamFree(handle); }
            return null;
        }
        if (handle == 0)
        {
            Log.Write("BASS_StreamCreateURL: " + createError);
            return Describe(createError);
        }

        _stream = handle;
        _streamRequest = request;
        var tags = new StreamTags(url);
        Tags = tags;
        // Syncs vor dem ersten Auslesen setzen, sonst geht ein Titelwechsel dazwischen verloren
        Bass.BASS_ChannelSetSync(handle, BASSSync.BASS_SYNC_META, 0, _metaSync, IntPtr.Zero);
        Bass.BASS_ChannelSetSync(handle, BASSSync.BASS_SYNC_OGG_CHANGE, 0, _oggSync, IntPtr.Zero);
        Bass.BASS_ChannelSetSync(handle, BASSSync.BASS_SYNC_DOWNLOAD | BASSSync.BASS_SYNC_ONETIME, 0, _downloadEnded, IntPtr.Zero);
        TagsFound = tags.ReadFromChannel(handle);
        Bass.BASS_ChannelSetAttribute(handle, BASSAttribute.BASS_ATTRIB_VOL, _volume);

        if (!Bass.BASS_ChannelPlay(handle, false))
        {
            var error = Bass.BASS_ErrorGetCode();
            Log.Write("BASS_ChannelPlay: " + error);
            FreeStream();
            return Describe(error);
        }
        Log.Write($"Spielt: {tags.ChannelInfo} | {tags.Bitrate} kbit/s | Sender „{tags.StationName}“ | Titel „{tags}“");
        return null;
    }

    public bool Pause() => _stream != 0 && Bass.BASS_ChannelPause(_stream);

    public bool Resume() => _stream != 0 && Bass.BASS_ChannelPlay(_stream, false);

    /// <summary>Pegel je Kanal 0…1.</summary>
    public (double Left, double Right) GetLevel()
    {
        if (_stream == 0) { return (0, 0); }
        var level = Bass.BASS_ChannelGetLevel(_stream);
        return level == -1 ? (0, 0) : (Bass.LoWord(level) / 32768.0, Bass.HiWord(level) / 32768.0);
    }

    /// <summary>FFT-Werte für die Spektrumanzeige (1024 Werte, BASS_DATA_FFT2048) und die Abtastrate; false ohne Stream.</summary>
    public bool GetFft(float[] fft, out int sampleRate)
    {
        sampleRate = 0;
        if (_stream == 0 || Bass.BASS_ChannelGetData(_stream, fft, (int)BASSData.BASS_DATA_FFT2048) < 0) { return false; }
        sampleRate = Bass.BASS_ChannelGetInfo(_stream)?.freq ?? 44100;
        return true;
    }

    /// <summary>Stoppt die Wiedergabe; ein gerade geöffneter Stream wird verworfen.</summary>
    public void Stop()
    {
        _request++;
        FreeStream();
    }

    public void Dispose()
    {
        Stop();
        if (_initialized)
        {
            Bass.BASS_Free();
            _initialized = false;
        }
        if (_agent != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(_agent);
            _agent = IntPtr.Zero;
        }
    }

    private void FreeStream()
    {
        if (_stream == 0) { return; }
        StopRecording(); // die Aufnahme gehört zum Stream
        Bass.BASS_StreamFree(_stream);
        Log.Write("Gestoppt");
        _stream = 0;
        Tags = null;
        TagsFound = false;
    }

    #region Aufnahme

    // Der Datenstrom wird unverändert gespeichert, wie er vom Sender kommt (DOWNLOADPROC im Download-Thread von BASS).
    private readonly object _recordLock = new();
    private FileStream? _recordFile;
    private int _recordRequest; // nur Daten dieses Streams aufnehmen; ein überholter kann noch einige Sekunden lang liefern
    private byte[] _recordBuffer = [];
    private long _recordedBytes;

    /// <summary>Die Aufnahme ist beendet, weil der Sender die Verbindung beendet hat oder nicht geschrieben werden konnte
    /// (BASS-Thread). Liefert den Pfad der Datei und null bzw. einen Fehlertext.</summary>
    public event Action<string, string?>? RecordingEnded;

    /// <summary>Pfad der laufenden Aufnahme oder null.</summary>
    public string? RecordingPath { get; private set; }

    public bool IsRecording => RecordingPath is not null;

    /// <summary>Bisher geschriebene Bytes der laufenden Aufnahme.</summary>
    public long RecordedBytes => Interlocked.Read(ref _recordedBytes);

    /// <summary>Dateiendung für die Aufnahme oder null, wenn das Format nicht unverändert gespeichert werden kann. Ogg (Vorbis,
    /// Opus, FLAC) braucht die Kopfdaten vom Anfang des Datenstroms, die mitten in der Sendung fehlen (wie in der Windows-Fassung).</summary>
    public string? RecordingExtension => _stream == 0 ? null : Bass.BASS_ChannelGetInfo(_stream)?.ctype switch
    {
        BASSChannelType.BASS_CTYPE_STREAM_MP3 => ".mp3",
        BASSChannelType.BASS_CTYPE_STREAM_AAC => ".aac", // auch HLS-Sender mit AAC-Segmenten
        _ => null,
    };

    /// <summary>Beginnt die Aufnahme in <paramref name="path"/>. Liefert null oder einen Fehlertext.</summary>
    public string? StartRecording(string path)
    {
        if (_stream == 0) { return "No station is playing."; }
        StopRecording();
        try
        {
            var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            lock (_recordLock)
            {
                Interlocked.Exchange(ref _recordedBytes, 0);
                _recordFile = file;
                _recordRequest = _streamRequest;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Aufnahme nicht möglich: " + ex.Message);
            return ex.Message;
        }
        RecordingPath = path;
        Log.Write("Aufnahme: " + path);
        return null;
    }

    /// <summary>Beendet die Aufnahme und liefert den Pfad der Datei (null, wenn keine lief).</summary>
    public string? StopRecording()
    {
        var path = RecordingPath;
        RecordingPath = null;
        lock (_recordLock)
        {
            if (_recordFile is null) { return path; }
            try { _recordFile.Dispose(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Log.Write("Aufnahme schließen: " + ex.Message); }
            _recordFile = null;
        }
        if (path is not null) { Log.Write($"Aufnahme beendet: {RecordedBytes} Bytes"); }
        return path;
    }

    private void OnDownload(IntPtr buffer, int length, IntPtr user)
    {
        if (length == 0 && buffer != IntPtr.Zero) { return; } // HTTP-Kopfzeilen
        string? path, error = null;
        lock (_recordLock)
        {
            if (_recordFile is null || user != _recordRequest) { return; }
            path = _recordFile.Name;
            if (buffer != IntPtr.Zero)
            {
                try
                {
                    if (_recordBuffer.Length < length) { _recordBuffer = new byte[length + 1024]; }
                    Marshal.Copy(buffer, _recordBuffer, 0, length);
                    _recordFile.Write(_recordBuffer, 0, length);
                    Interlocked.Add(ref _recordedBytes, length);
                    return;
                }
                // ArgumentException: Datei zu groß für das Dateisystem (4 GB auf FAT32)
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { error = ex.Message; }
            }
            // Download beendet (buffer == 0) oder Schreibfehler: Datei schließen, der UI-Thread räumt den Rest auf
            try { _recordFile.Dispose(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* schon gemeldet oder unerheblich */ }
            _recordFile = null;
        }
        Log.Write(error is null ? "Aufnahme beendet: Download zu Ende" : "Aufnahme abgebrochen: " + error);
        RecordingEnded?.Invoke(path, error);
    }

    #endregion

    #region BASS-Callbacks (BASS-Threads)

    private void OnMeta(int handle, int channel, int data, IntPtr user)
    {
        var tags = Tags;
        if (channel != Volatile.Read(ref _stream) || tags is null) { return; }
        if (tags.UpdateFromMeta(Bass.BASS_ChannelGetTags(channel, BASSTag.BASS_TAG_META)))
        {
            TagsFound = true;
            Log.Write("Titel: " + tags);
            TagsChanged?.Invoke();
        }
    }

    private void OnOggChange(int handle, int channel, int data, IntPtr user)
    {
        var tags = Tags;
        if (channel != Volatile.Read(ref _stream) || tags is null) { return; }
        if (tags.ReadFromChannel(channel))
        {
            TagsFound = true;
            Log.Write("Titel: " + tags);
            TagsChanged?.Invoke();
        }
    }

    private void OnDownloadEnded(int handle, int channel, int data, IntPtr user)
    {
        if (channel != Volatile.Read(ref _stream)) { return; }
        Log.Write("Verbindung vom Sender beendet");
        ConnectionLost?.Invoke();
    }

    #endregion

    private static bool IsWebUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>Fehlertexte wie in der Windows-Fassung (<c>Utilities.GetErrorDescription</c>), dort nicht enthaltene knapp ergänzt.</summary>
    private static string Describe(BASSError error) => error switch
    {
        BASSError.BASS_ERROR_INIT => "BASS_Init has not been successfully called.",
        BASSError.BASS_ERROR_PROTOCOL => "The protocol in url is not supported",
        BASSError.BASS_ERROR_SSL => "SSL/HTTPS support is not available.",
        BASSError.BASS_ERROR_DENIED => "A valid username/ password is required.",
        BASSError.BASS_ERROR_FILEOPEN => "The file could not be opened.",
        BASSError.BASS_ERROR_FILEFORM => "The file's format is not recognised/supported.",
        BASSError.BASS_ERROR_UNSTREAMABLE => "The file cannot be streamed.",
        BASSError.BASS_ERROR_NOTAUDIO => "The file does not contain audio.",
        BASSError.BASS_ERROR_CODEC => "The file uses a codec that is not available/supported.",
        BASSError.BASS_ERROR_FORMAT => "The specified format is not supported by the device.",
        BASSError.BASS_ERROR_TIMEOUT => "The server did not respond to the request.",
        BASSError.BASS_ERROR_NONET => "No internet connection could be opened.",
        BASSError.BASS_ERROR_ILLPARAM => "Illegal Parameter. Url is not a valid URL.",
        BASSError.BASS_ERROR_DRIVER => "There is no available device driver... the device may already be in use.",
        BASSError.BASS_ERROR_DEVICE => "Illegal device number",
        BASSError.BASS_ERROR_UNKNOWN => "Unknown Error!",
        _ => "BASS error " + error.ToString().Replace("BASS_ERROR_", string.Empty),
    };
}
