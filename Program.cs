using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;

namespace NetRadioLinux;

internal static class Program
{
    /// <summary>Sender, der gleich nach dem Start spielen soll (Aufruf mit <c>--play Nummer</c>), sonst null.</summary>
    public static int? StartStation { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // Bass.cs (gemeinsam mit der Windows-Fassung) importiert "bass.dll"; unter Linux heißt die Bibliothek libbass.so
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly, ResolveNativeLibrary);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("UNHANDLED: " + e.ExceptionObject);
        StartStation = ParseStartStation(args);
        Log.Start();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Wird auch vom Avalonia-Designer genutzt.</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" }) // überall gleich breit, unabhängig von der Distribution
        .LogToTrace();

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals("bass.dll", StringComparison.OrdinalIgnoreCase)) { return IntPtr.Zero; } // Standardsuche
        var file = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "bass.dll" : "libbass.so");
        return NativeLibrary.TryLoad(file, out var handle) ? handle : IntPtr.Zero;
    }

    private static int? ParseStartStation(string[] args)
    {
        var i = Array.IndexOf(args, "--play");
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var number) ? number : null;
    }
}
