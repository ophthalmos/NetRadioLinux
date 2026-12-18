using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace NetRadioLinux;

/// <summary>Ablageort, Dateiname und Größenanzeige der Aufnahmen; Datei im Dateimanager zeigen.</summary>
internal static class Recording
{
    /// <summary>Der Download-Ordner des Benutzers (XDG_DOWNLOAD_DIR aus user-dirs.dirs, sonst ~/Downloads), wie in der
    /// Windows-Fassung der Ordner „Downloads“.</summary>
    public static string DownloadDirectory
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(home, ".config");
            try
            {
                foreach (var line in File.ReadLines(Path.Combine(config, "user-dirs.dirs")))
                {
                    // Format: XDG_DOWNLOAD_DIR="$HOME/Downloads"
                    if (!line.StartsWith("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal)) { continue; }
                    var value = line["XDG_DOWNLOAD_DIR=".Length..].Trim().Trim('"').Replace("$HOME", home, StringComparison.Ordinal);
                    if (Path.IsPathRooted(value) && value.TrimEnd('/') != home.TrimEnd('/')) { return value; }
                }
            }
            catch (IOException) { /* keine user-dirs.dirs: Standardordner */ }
            catch (UnauthorizedAccessException) { /* ebenso */ }
            return Path.Combine(home, "Downloads");
        }
    }

    /// <summary>Neuer Dateipfad „NetRadio_Sender_JJJJMMTT-HHMMSS.mp3“ im Download-Ordner (wie in der Windows-Fassung).</summary>
    public static string NewFilePath(string station, string extension)
    {
        var directory = DownloadDirectory;
        Directory.CreateDirectory(directory);
        var part = FileNamePart(station);
        var name = $"NetRadio_{part}{(part.Length > 0 ? "_" : string.Empty)}{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}{extension}";
        return Path.Combine(directory, name);
    }

    /// <summary>Sendername als Teil eines Dateinamens. Auch die unter Windows verbotenen Zeichen werden ersetzt, damit sich
    /// die Datei auf einen USB-Stick oder eine Windows-Freigabe kopieren lässt.</summary>
    private static string FileNamePart(string? text, int maxLength = 60)
    {
        if (string.IsNullOrWhiteSpace(text) || text == "-") { return string.Empty; }
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text) { builder.Append(char.IsControl(ch) || "/\\:*?\"<>|".Contains(ch) ? '_' : ch); }
        var result = builder.ToString().Trim().Trim('.').Trim();
        return result.Length > maxLength ? result[..maxLength].TrimEnd(' ', '.') : result;
    }

    /// <summary>Pfad zur Anzeige: der Home-Ordner als „~“.</summary>
    public static string DisplayPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/');
        return OperatingSystem.IsLinux() && home.Length > 1 && path.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    /// <summary>„1.23 MB“ wie <c>Utilities.GetFileSize</c> der Windows-Fassung.</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.##", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.##", CultureInfo.InvariantCulture) + " MB",
        >= 1L << 10 => (bytes / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " KB",
        > 0 => bytes + " Bytes",
        _ => "0 Bytes",
    };

    /// <summary>Zeigt die Datei markiert im Dateimanager (Schnittstelle org.freedesktop.FileManager1, die Nemo, Nautilus,
    /// Dolphin, Caja und Thunar anbieten). Liefert false, wenn das nicht ging; dann öffnet der Aufrufer den Ordner.</summary>
    public static async Task<bool> ShowInFileManagerAsync(string path)
    {
        if (!OperatingSystem.IsLinux()) { return false; }
        try
        {
            var start = new ProcessStartInfo("dbus-send") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[]
            {
                "--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
                "org.freedesktop.FileManager1.ShowItems", "array:string:" + new Uri(path).AbsoluteUri.Replace(",", "%2C", StringComparison.Ordinal), "string:", // dbus-send trennt Felder am Komma
            })
            {
                start.ArgumentList.Add(arg);
            }
            using var process = Process.Start(start);
            if (process is null) { return false; }
            var exited = process.WaitForExitAsync();
            if (await Task.WhenAny(exited, Task.Delay(5000)) != exited)
            {
                process.Kill();
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write("dbus-send: " + ex.Message);
            return false;
        }
    }
}
