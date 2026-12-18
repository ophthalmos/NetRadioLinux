using System;
using System.IO;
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

    private IntPtr _agent;
    private bool _initialized;
    private int _stream;
    private int _request; // zählt Abspielwünsche hoch; ein überholter Stream wird nach dem Öffnen gleich wieder freigegeben
    private float _volume = 0.8f;

    public Player()
    {
        _metaSync = OnMeta;
        _oggSync = OnOggChange;
        _downloadEnded = OnDownloadEnded;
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

    /// <summary>Initialisiert BASS mit dem Standardgerät und lädt die vorhandenen Plugins. Liefert null oder einen Fehlertext.</summary>
    public string? Init()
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
            return "The BASS library (libbass.so) is missing.";
        }

        _agent = Marshal.StringToCoTaskMemUTF8($"NetRadio/{typeof(Player).Assembly.GetName().Version?.ToString(3)} (Linux)");
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_UNICODE, 1);
        Bass.BASS_SetConfigPtr(BASSConfig.BASS_CONFIG_NET_AGENT, _agent);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_BUFFER, 2000);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_PREBUF, 50);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_TIMEOUT, 5000);
        Bass.BASS_SetConfig(BASSConfig.BASS_CONFIG_NET_PLAYLIST, 1);

        if (!Bass.BASS_Init(-1, 44100, BASSInit.BASS_DEVICE_DEFAULT, IntPtr.Zero))
        {
            var error = Bass.BASS_ErrorGetCode();
            Log.Write("BASS_Init: " + error);
            return "No audio output: " + Describe(error);
        }
        _initialized = true;
        Log.Write($"BASS_Init: Gerät {Bass.BASS_GetDevice()} ({Bass.BASS_GetDeviceInfo(Bass.BASS_GetDevice())?.name})");

        foreach (var file in PluginFiles)
        {
            var path = Path.Combine(AppContext.BaseDirectory, file);
            if (!File.Exists(path)) { Log.Write("Plugin fehlt: " + file); continue; }
            var handle = Bass.BASS_PluginLoad(path);
            Log.Write(handle != 0 ? "Plugin geladen: " + file : $"Plugin {file} nicht geladen: {Bass.BASS_ErrorGetCode()}");
        }
        return null;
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
            var h = Bass.BASS_StreamCreateURL(url, 0, BASSFlag.BASS_STREAM_STATUS, null, IntPtr.Zero);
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
            Bass.BASS_Free(); // gibt auch die Plugins frei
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
        Bass.BASS_StreamFree(_stream);
        Log.Write("Gestoppt");
        _stream = 0;
        Tags = null;
        TagsFound = false;
    }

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
