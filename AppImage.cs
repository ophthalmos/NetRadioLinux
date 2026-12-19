using System;
using System.IO;

namespace NetRadioLinux;

/// <summary>Start aus einem AppImage: Das Programm läuft dann in einem Ordner, der nur bis zum Beenden eingehängt ist.</summary>
internal static class AppImage
{
    /// <summary>Pfad der AppImage-Datei oder null. Die Umgebungsvariablen setzt der Startteil des AppImages; geerbte Werte eines
    /// anderen AppImages (etwa eines Terminals) zählen nicht, deshalb der Vergleich mit dem Programmordner.</summary>
    public static string? FilePath { get; } =
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } file && Environment.GetEnvironmentVariable("APPDIR") is { Length: > 0 } dir
        && AppContext.BaseDirectory.StartsWith(dir.TrimEnd('/') + "/", StringComparison.Ordinal) && File.Exists(file) ? file : null;

    /// <summary>Eingehängter Stammordner des AppImages (darunter usr/…) oder null.</summary>
    public static string? Root { get; } = FilePath is null ? null : Environment.GetEnvironmentVariable("APPDIR")!.TrimEnd('/');
}
