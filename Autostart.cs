using System;
using System.IO;
using System.Linq;

namespace NetRadioLinux;

/// <summary>Start bei der Anmeldung über eine Datei in ~/.config/autostart (freedesktop-Standard; gilt für GNOME, KDE,
/// Cinnamon, MATE, Xfce und andere). Vorbild ist der Registry-Eintrag der Windows-Fassung.</summary>
internal static class Autostart
{
    private static string FilePath
    {
        get
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(config)) { config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"); }
            return Path.Combine(config, "autostart", "netradio.desktop");
        }
    }

    /// <summary>Aufruf für den Eintrag: aus dem Debian-Paket schlicht „netradio“, aus dem AppImage dessen Datei, sonst der volle Pfad des Programms.</summary>
    private static string Command
    {
        get
        {
            var path = AppImage.FilePath ?? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "NetRadioLinux");
            if (path.StartsWith("/opt/netradio/", StringComparison.Ordinal) && File.Exists("/usr/bin/netradio")) { return "netradio"; }
            // Exec-Regeln des Standards: in Anführungszeichen, darin " ` $ \ mit Backslash; % verdoppelt
            return "\"" + string.Concat(path.Select(c => c is '"' or '`' or '$' or '\\' ? "\\" + c : c == '%' ? "%%" : c.ToString())) + "\"";
        }
    }

    /// <summary>Ist der Start bei der Anmeldung eingerichtet (und nicht vom Desktop abgeschaltet)?</summary>
    public static bool IsEnabled()
    {
        try
        {
            if (!File.Exists(FilePath)) { return false; }
            var lines = File.ReadAllLines(FilePath).Select(l => l.Trim().Replace(" ", string.Empty)).ToList();
            return !lines.Contains("Hidden=true", StringComparer.OrdinalIgnoreCase)
                && !lines.Contains("X-GNOME-Autostart-enabled=false", StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Richtet den Start bei der Anmeldung ein oder entfernt ihn. Liefert null oder einen Fehlertext.</summary>
    public static string? Set(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath,
                    "[Desktop Entry]\n" +
                    "Type=Application\n" +
                    "Name=NetRadio\n" +
                    "Comment=Internet radio player\n" +
                    $"Exec={Command}\n" +
                    "Icon=netradio\n" +
                    "Terminal=false\n" +
                    "X-GNOME-Autostart-enabled=true\n");
                Log.Write("Autostart eingerichtet: " + FilePath);
            }
            else if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
                Log.Write("Autostart entfernt: " + FilePath);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Autostart: " + ex.Message);
            return ex.Message;
        }
    }
}
