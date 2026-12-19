using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace NetRadioLinux;

/// <summary>MPRIS-Schnittstelle (D-Bus, Sitzungsbus): Sender, Titel und Wiedergabe erscheinen in den Mediensteuerungen des
/// Desktops (Lautstärke-Applet von Cinnamon, GNOME-Shell, KDE-Medien-Widget, Sperrbildschirm), und die Medientasten der Tastatur
/// steuern NetRadio. Ersatz für den globalen Hotkey der Windows-Fassung, den es unter Wayland nicht geben kann.
/// Spezifikation: https://specifications.freedesktop.org/mpris-spec/latest/</summary>
internal sealed class Mpris : IPathMethodHandler, IDisposable
{
    private const string ObjectPathText = "/org/mpris/MediaPlayer2";
    private const string RootInterface = "org.mpris.MediaPlayer2";
    private const string PlayerInterface = "org.mpris.MediaPlayer2.Player";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    private const string AppInterface = "info.netradio.NetRadio"; // eigene Befehle eines zweiten Programmstarts
    private const string BusName = "org.mpris.MediaPlayer2.netradio";
    private const string NoTrack = "/org/mpris/MediaPlayer2/TrackList/NoTrack";
    private static readonly string IconPath = AppImage.Root + "/usr/share/icons/hicolor/256x256/apps/netradio.png"; // Root ist außerhalb eines AppImages null

    /// <summary>Was die Mediensteuerung zeigt. Status: „Playing“, „Paused“ oder „Stopped“; Title ist der Songtitel aus den
    /// Stream-Metadaten (null, solange keiner da ist).</summary>
    public sealed record State(string Status, string? Station, string? Title, string? Url, double Volume, bool CanPlay, bool CanGoNext,
        bool CanGoPrevious);

    private static readonly ReadOnlyMemory<byte> RootXml = Encoding.UTF8.GetBytes("""
        <interface name="org.mpris.MediaPlayer2">
          <method name="Raise"/>
          <method name="Quit"/>
          <property name="CanQuit" type="b" access="read"/>
          <property name="CanRaise" type="b" access="read"/>
          <property name="HasTrackList" type="b" access="read"/>
          <property name="Identity" type="s" access="read"/>
          <property name="DesktopEntry" type="s" access="read"/>
          <property name="SupportedUriSchemes" type="as" access="read"/>
          <property name="SupportedMimeTypes" type="as" access="read"/>
        </interface>
        """);

    private static readonly ReadOnlyMemory<byte> PlayerXml = Encoding.UTF8.GetBytes("""
        <interface name="org.mpris.MediaPlayer2.Player">
          <method name="Next"/>
          <method name="Previous"/>
          <method name="Pause"/>
          <method name="PlayPause"/>
          <method name="Stop"/>
          <method name="Play"/>
          <method name="Seek"><arg name="Offset" type="x" direction="in"/></method>
          <method name="SetPosition"><arg name="TrackId" type="o" direction="in"/><arg name="Position" type="x" direction="in"/></method>
          <method name="OpenUri"><arg name="Uri" type="s" direction="in"/></method>
          <signal name="Seeked"><arg name="Position" type="x"/></signal>
          <property name="PlaybackStatus" type="s" access="read"/>
          <property name="Rate" type="d" access="readwrite"/>
          <property name="Metadata" type="a{sv}" access="read"/>
          <property name="Volume" type="d" access="readwrite"/>
          <property name="Position" type="x" access="read"/>
          <property name="MinimumRate" type="d" access="read"/>
          <property name="MaximumRate" type="d" access="read"/>
          <property name="CanGoNext" type="b" access="read"/>
          <property name="CanGoPrevious" type="b" access="read"/>
          <property name="CanPlay" type="b" access="read"/>
          <property name="CanPause" type="b" access="read"/>
          <property name="CanSeek" type="b" access="read"/>
          <property name="CanControl" type="b" access="read"/>
        </interface>
        """);

    private readonly DBusConnection _connection;
    private volatile State _state = new("Stopped", null, null, null, 0, false, false, false);
    private int _track; // fortlaufend je Titel, damit jede Anzeige eine eigene mpris:trackid hat

    private Mpris(DBusConnection connection) => _connection = connection;

    // Befehle aus der Mediensteuerung; sie kommen auf dem Thread der Oberfläche an.
    public event Action? PlayRequested;
    public event Action? PauseRequested;
    public event Action? PlayPauseRequested;
    public event Action? StopRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action? RaiseRequested;
    public event Action? QuitRequested;
    public event Action<double>? VolumeRequested;
    public event Action<int>? StationRequested;
    public event Action? MiniPlayerRequested;

    public string Path => ObjectPathText;

    public bool HandlesChildPaths => false;

    /// <summary>Verbindet mit dem Sitzungsbus und meldet NetRadio als Medienplayer an; null, wenn es keinen Sitzungsbus gibt
    /// (Windows, Konsole ohne Desktop) oder die Anmeldung scheitert.</summary>
    public static async Task<Mpris?> StartAsync()
    {
        if (!OperatingSystem.IsLinux() || DBusAddress.Session is not { Length: > 0 } address) { return null; }
        DBusConnection? connection = null;
        try
        {
            connection = new DBusConnection(address);
            await connection.ConnectAsync();
            var mpris = new Mpris(connection);
            connection.AddMethodHandler(mpris);
            // Läuft NetRadio schon (zweite Instanz), bekommt diese einen eigenen Namen, wie es die Spezifikation vorsieht
            var name = BusName;
            if (!await connection.TryRequestNameAsync(name, RequestNameOptions.None))
            {
                name = BusName + ".instance" + Environment.ProcessId;
                await connection.RequestNameAsync(name, RequestNameOptions.None);
            }
            Log.Write("MPRIS: " + name);
            return mpris;
        }
        catch (Exception ex)
        {
            Log.Write("MPRIS nicht verfügbar: " + ex.Message);
            connection?.Dispose();
            return null;
        }
    }

    /// <summary>Befehl an ein schon laufendes NetRadio schicken (zweiter Programmstart): Sender spielen, MiniPlayer zeigen oder
    /// das Fenster nach vorn holen. false, wenn es (noch) nicht erreichbar ist.</summary>
    public static async Task<bool> CallRunningAsync(int? station, bool mini)
    {
        if (!OperatingSystem.IsLinux() || DBusAddress.Session is not { Length: > 0 } address) { return false; }
        try
        {
            using var connection = new DBusConnection(address);
            await connection.ConnectAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (station is { } number) { await CallAsync(AppInterface, "PlayStation", number).ConfigureAwait(false); }
            if (mini) { await CallAsync(AppInterface, "ShowMiniPlayer", null).ConfigureAwait(false); }
            else if (station is null) { await CallAsync(RootInterface, "Raise", null).ConfigureAwait(false); }
            return true;

            Task CallAsync(string iface, string member, int? argument)
            {
                using var writer = connection.GetMessageWriter();
                writer.WriteMethodCallHeader(BusName, ObjectPathText, iface, member, argument is null ? null : "i", MessageFlags.NoAutoStart);
                if (argument is { } value) { writer.WriteInt32(value); }
                return connection.CallMethodAsync(writer.CreateMessage()).WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
        catch (Exception) { return false; }
    }

    public void Dispose() => _connection.Dispose();

    /// <summary>Neuen Stand übernehmen und geänderte Eigenschaften melden (PropertiesChanged).</summary>
    public void Update(State state)
    {
        var old = _state;
        if (state == old) { return; }
        if (state.Station != old.Station || state.Title != old.Title) { _track++; }
        _state = state;
        var changed = new Dictionary<string, VariantValue>();
        if (state.Status != old.Status) { changed["PlaybackStatus"] = state.Status; }
        if (state.Station != old.Station || state.Title != old.Title || state.Url != old.Url) { changed["Metadata"] = Metadata(state); }
        if (state.Volume != old.Volume) { changed["Volume"] = state.Volume; }
        if (state.CanPlay != old.CanPlay)
        {
            changed["CanPlay"] = state.CanPlay;
            changed["CanPause"] = state.CanPlay;
        }
        if (state.CanGoNext != old.CanGoNext) { changed["CanGoNext"] = state.CanGoNext; }
        if (state.CanGoPrevious != old.CanGoPrevious) { changed["CanGoPrevious"] = state.CanGoPrevious; }
        if (changed.Count == 0) { return; }
        try
        {
            using var writer = _connection.GetMessageWriter();
            writer.WriteSignalHeader(null!, ObjectPathText, PropertiesInterface, "PropertiesChanged", "sa{sv}as");
            writer.WriteString(PlayerInterface);
            writer.WriteDictionary(changed);
            writer.WriteArray(Array.Empty<string>());
            _connection.TrySendMessage(writer.CreateMessage());
        }
        catch (Exception ex) when (ex is DBusConnectionException or ObjectDisposedException) { }
    }

    private VariantValue Metadata(State state)
    {
        var metadata = new Dict<string, VariantValue>();
        if (state.Station is null)
        {
            metadata.Add("mpris:trackid", VariantValue.ObjectPath(new ObjectPath(NoTrack)));
            return metadata;
        }
        metadata.Add("mpris:trackid", VariantValue.ObjectPath(new ObjectPath("/org/netradio/track/" + _track)));
        // Mit Songtitel: Titel und darunter der Sender (wie andere Radioplayer); sonst nur der Sendername als Titel
        metadata.Add("xesam:title", state.Title ?? state.Station);
        if (state.Title is not null) { metadata.Add("xesam:artist", VariantValue.Array(new[] { state.Station })); }
        if (state.Url is not null) { metadata.Add("xesam:url", state.Url); }
        if (File.Exists(IconPath)) { metadata.Add("mpris:artUrl", new Uri(IconPath).AbsoluteUri); }
        return metadata;
    }

    private Dictionary<string, VariantValue>? Properties(string iface)
    {
        var state = _state;
        return iface switch
        {
            RootInterface => new()
            {
                ["CanQuit"] = true,
                ["CanRaise"] = true,
                ["HasTrackList"] = false,
                ["Identity"] = "NetRadio",
                ["DesktopEntry"] = "netradio",
                ["SupportedUriSchemes"] = VariantValue.Array(Array.Empty<string>()),
                ["SupportedMimeTypes"] = VariantValue.Array(Array.Empty<string>()),
            },
            PlayerInterface => new()
            {
                ["PlaybackStatus"] = state.Status,
                ["Rate"] = 1.0,
                ["Metadata"] = Metadata(state),
                ["Volume"] = state.Volume,
                ["Position"] = 0L, // Livestream: keine Position, kein Spulen
                ["MinimumRate"] = 1.0,
                ["MaximumRate"] = 1.0,
                ["CanGoNext"] = state.CanGoNext,
                ["CanGoPrevious"] = state.CanGoPrevious,
                ["CanPlay"] = state.CanPlay,
                ["CanPause"] = state.CanPlay,
                ["CanSeek"] = false,
                ["CanControl"] = true,
            },
            _ => null,
        };
    }

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml([IntrospectionXml.DBusProperties, IntrospectionXml.DBusIntrospectable, IntrospectionXml.DBusPeer,
                RootXml, PlayerXml], Array.Empty<string>());
            return default;
        }
        switch (request.InterfaceAsString, request.MemberAsString)
        {
            case (PropertiesInterface, "Get"):
                {
                    var reader = request.GetBodyReader();
                    var iface = reader.ReadString();
                    var name = reader.ReadString();
                    if (Properties(iface) is { } props && props.TryGetValue(name, out var value))
                    {
                        using var writer = context.CreateReplyWriter("v");
                        writer.WriteVariant(value);
                        context.Reply(writer.CreateMessage());
                    }
                    else { context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", $"Unknown property {iface}.{name}"); }
                    return default;
                }
            case (PropertiesInterface, "GetAll"):
                {
                    var iface = request.GetBodyReader().ReadString();
                    using var writer = context.CreateReplyWriter("a{sv}");
                    writer.WriteDictionary(Properties(iface) ?? []);
                    context.Reply(writer.CreateMessage());
                    return default;
                }
            case (PropertiesInterface, "Set"):
                {
                    var reader = request.GetBodyReader();
                    var iface = reader.ReadString();
                    var name = reader.ReadString();
                    var value = reader.ReadVariantValue();
                    if (iface == PlayerInterface && name == "Volume" && value.Type == VariantValueType.Double)
                    {
                        var volume = Math.Clamp(value.GetDouble(), 0, 1);
                        Post(() => VolumeRequested?.Invoke(volume));
                    }
                    else if (!(iface == PlayerInterface && name == "Rate")) // Rate bleibt 1, Setzen ohne Wirkung
                    {
                        context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", $"Property {iface}.{name} is read-only");
                        return default;
                    }
                    ReplyEmpty(context);
                    return default;
                }
            case (RootInterface, "Raise"): return Command(context, RaiseRequested);
            case (RootInterface, "Quit"): return Command(context, QuitRequested);
            case (AppInterface, "PlayStation"):
                var number = request.GetBodyReader().ReadInt32();
                return Command(context, () => StationRequested?.Invoke(number));
            case (AppInterface, "ShowMiniPlayer"): return Command(context, MiniPlayerRequested);
            case (PlayerInterface, "Play"): return Command(context, PlayRequested);
            case (PlayerInterface, "Pause"): return Command(context, PauseRequested);
            case (PlayerInterface, "PlayPause"): return Command(context, PlayPauseRequested);
            case (PlayerInterface, "Stop"): return Command(context, StopRequested);
            case (PlayerInterface, "Next"): return Command(context, NextRequested);
            case (PlayerInterface, "Previous"): return Command(context, PreviousRequested);
            case (PlayerInterface, "Seek" or "SetPosition"): return Command(context, null); // CanSeek ist false: ohne Wirkung
            case (PlayerInterface, "OpenUri"):
                context.ReplyError("org.freedesktop.DBus.Error.NotSupported", "NetRadio plays only stations from its list.");
                return default;
            default:
                context.ReplyUnknownMethodError();
                return default;
        }
    }

    private static ValueTask Command(MethodContext context, Action? action)
    {
        if (action is not null) { Post(action); }
        ReplyEmpty(context);
        return default;
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) { return; }
        using var writer = context.CreateReplyWriter(null);
        context.Reply(writer.CreateMessage());
    }

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);
}
