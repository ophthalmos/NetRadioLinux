using System;
using System.IO;
using System.Text;

namespace NetRadioLinux;

/// <summary>Dateien so speichern, dass ein Abbruch mitten im Schreiben (Absturz, Stromausfall, voller Datenträger) die bisherige
/// Fassung nicht zerstört – wie <c>JsonConfig.Save</c> der Windows-Fassung.</summary>
internal static class SafeFile
{
    /// <summary>Schreibt erst eine Zwischendatei „.tmp“ und ersetzt dann die Datei in einem Schritt. Wirft wie File.WriteAllText.</summary>
    public static void WriteAllText(string path, string text)
    {
        if (File.Exists(path) && File.ResolveLinkTarget(path, true) is { } target) { path = target.FullName; } // Verknüpfung erhalten, nur ihr Ziel ersetzen
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            stream.Write(new UTF8Encoding(false).GetBytes(text));
            stream.Flush(true); // auf den Datenträger, bevor die alte Fassung ersetzt wird
        }
        File.Move(temp, path, true);
    }
}
