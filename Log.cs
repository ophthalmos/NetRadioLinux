using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace NetRadioLinux;

/// <summary>Protokoll der Sitzung in ~/.config/NetRadio/NetRadio.log (die vorige Sitzung bleibt als .log.bak erhalten).</summary>
internal static class Log
{
    private static readonly Lock Sync = new();

    /// <summary>Ordner für Senderliste und Protokoll: $XDG_CONFIG_HOME/NetRadio, meist ~/.config/NetRadio.</summary>
    public static string ConfigDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetRadio");

    public static string FilePath { get; } = Path.Combine(ConfigDirectory, "NetRadio.log");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            if (File.Exists(FilePath)) { File.Copy(FilePath, FilePath + ".bak", true); File.Delete(FilePath); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Write($"Start {typeof(Log).Assembly.GetName().Version} | {RuntimeInformation.OSDescription} | {RuntimeInformation.FrameworkDescription}");
    }

    public static void Write(string text)
    {
        lock (Sync)
        {
            try { File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
