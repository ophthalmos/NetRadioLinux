using System;
using System.IO;
using System.Threading;

namespace NetRadioLinux;

/// <summary>Nur ein NetRadio je Benutzer (Ersatz für den Mutex der Windows-Fassung): Das laufende Programm hält eine Datei im
/// Konfigurationsordner gesperrt. Die Sperre endet mit dem Programm, auch nach einem Absturz.</summary>
internal static class SingleInstance
{
    private static FileStream? _lock;

    /// <summary>false, wenn NetRadio schon läuft. Lässt sich die Sperre aus anderen Gründen nicht anlegen, startet das Programm.</summary>
    public static bool TryAcquire()
    {
        var path = Path.Combine(Log.ConfigDirectory, "NetRadio.lock");
        try
        {
            Directory.CreateDirectory(Log.ConfigDirectory);
            _lock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 11 or 32) { return false; } // gesperrt: EWOULDBLOCK (Linux), ERROR_SHARING_VIOLATION (Windows)
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Gibt den Aufruf an das laufende NetRadio weiter: Sender spielen (--play), MiniPlayer zeigen (--mini), sonst das
    /// Fenster nach vorn holen. Läuft das andere Programm gerade erst an, ist es noch nicht am D-Bus: einige Male versuchen.</summary>
    public static void NotifyRunning(int? station, bool mini)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (Mpris.CallRunningAsync(station, mini).GetAwaiter().GetResult()) { return; }
            Thread.Sleep(300);
        }
        Console.Error.WriteLine("NetRadio is already running.");
    }
}
