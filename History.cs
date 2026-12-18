using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace NetRadioLinux;

/// <summary>Ein Eintrag im Titelprotokoll (History-Tab).</summary>
public sealed record HistoryEntry(DateTime Time, string Station, string Song)
{
    public string TimeText => Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Text für „Copy to Clipboard“ wie in der Windows-Fassung: „Zeit | Sender | Titel“.</summary>
    public string ClipboardText => $"{TimeText} | {Station} | {Song}".TrimEnd('|', ' ');
}

/// <summary>Titelprotokolle als CSV-Dateien im Format der Windows-Fassung: Semikolon als Trennzeichen, alle Felder in
/// Anführungszeichen, Zeit als „yyyy-MM-dd HH:mm:ss:fff“, UTF-8 mit BOM. Automatisch gespeicherte Dateien heißen
/// NetRadio_yyyyMMdd-HHmmss.csv und liegen im Konfigurationsordner.</summary>
internal static class HistoryFiles
{
    private const string ReadDateFormat = "yyyy-MM-dd HH:mm:ss:fff";
    private const string FilePattern = "NetRadio_*.csv";

    public static string SuggestedFileName => $"NetRadio_{DateTime.Now:yyyyMMdd-HHmmss}.csv";

    /// <summary>Die automatisch gespeicherten Protokolldateien.</summary>
    public static string[] List() => Directory.Exists(Log.ConfigDirectory) ? Directory.GetFiles(Log.ConfigDirectory, FilePattern) : [];

    /// <summary>Schreibt die Einträge (Reihenfolge wie übergeben) mit Spaltenüberschriften.</summary>
    public static void Write(string path, IEnumerable<HistoryEntry> entries)
    {
        using var writer = new StreamWriter(path, false, Encoding.UTF8);
        writer.WriteLine(string.Join(";", new[] { "Time", "Station", "Song" }.Select(CsvField)));
        foreach (var entry in entries)
        {
            writer.WriteLine(string.Join(";", CsvField(entry.Time.ToString(ReadDateFormat, CultureInfo.InvariantCulture)), CsvField(entry.Station), CsvField(entry.Song)));
        }
    }

    /// <summary>Liest eine Protokolldatei; unlesbare Zeilen werden übersprungen und gezählt.</summary>
    public static List<HistoryEntry> Read(string path, out int skipped)
    {
        skipped = 0;
        var entries = new List<HistoryEntry>();
        foreach (var line in File.ReadLines(path).Skip(1)) // erste Zeile: Überschriften
        {
            if (string.IsNullOrWhiteSpace(line)) { continue; }
            var values = SplitCsvLine(line);
            if (!DateTime.TryParseExact(values[0], ReadDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                skipped++;
                continue;
            }
            entries.Add(new HistoryEntry(time, values.Count > 1 ? values[1] : string.Empty, values.Count > 2 ? values[2] : string.Empty));
        }
        return entries;
    }

    /// <summary>Speichert das Protokoll als neue Datei und behält nur die <paramref name="keep"/> neuesten Dateien.</summary>
    public static void Autosave(IEnumerable<HistoryEntry> entries, int keep)
    {
        Directory.CreateDirectory(Log.ConfigDirectory);
        Write(Path.Combine(Log.ConfigDirectory, SuggestedFileName), entries);
        foreach (var file in List().Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTime).Skip(keep)) { file.Delete(); }
    }

    /// <summary>Feld in Anführungszeichen; Zeilenumbrüche werden zu Leerzeichen, " wird verdoppelt.</summary>
    private static string CsvField(string? value) => "\"" + (value ?? string.Empty).ReplaceLineEndings(" ").Replace("\"", "\"\"") + "\"";

    /// <summary>Zerlegt eine CSV-Zeile wie <c>Utilities.SplitCsvLine</c> der Windows-Fassung – nachsichtig für ältere Dateien,
    /// in denen Anführungszeichen im Text nicht verdoppelt wurden.</summary>
    private static List<string> SplitCsvLine(string line, char separator = ';')
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var i = 0;
        while (i <= line.Length)
        {
            if (i < line.Length && line[i] == '"')
            {
                i++;
                while (i < line.Length)
                {
                    if (line[i] == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i += 2; continue; }
                        if (i + 1 == line.Length || line[i + 1] == separator) { i++; break; }
                        field.Append('"');
                        i++;
                        continue;
                    }
                    field.Append(line[i++]);
                }
                while (i < line.Length && line[i] != separator) { field.Append(line[i++]); }
            }
            else
            {
                while (i < line.Length && line[i] != separator) { field.Append(line[i++]); }
            }
            fields.Add(field.ToString());
            field.Clear();
            i++;
        }
        return fields;
    }
}
