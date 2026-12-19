using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;

namespace NetRadioLinux;

internal static class Program
{
    /// <summary>Sender, der gleich nach dem Start spielen soll (Aufruf mit <c>--play Nummer</c>), sonst null.</summary>
    public static int? StartStation { get; private set; }

    /// <summary>Start im MiniPlayer (Aufruf mit <c>-m</c> oder <c>--mini</c>, wie <c>/m</c> der Windows-Fassung).</summary>
    public static bool StartMini { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // Bass.cs (gemeinsam mit der Windows-Fassung) importiert "bass.dll"; unter Linux heißt die Bibliothek libbass.so
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly, ResolveNativeLibrary);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("UNHANDLED: " + e.ExceptionObject);
        StartStation = ParseStartStation(args);
        StartMini = Array.Exists(args, a => a is "-m" or "--mini");
        if (!SingleInstance.TryAcquire()) // vor Log.Start, sonst verschöbe der zweite Start das Protokoll des laufenden Programms
        {
            SingleInstance.NotifyRunning(StartStation, StartMini);
            return;
        }
        Log.Start();
        // Beim Abmelden oder Herunterfahren beendet Linux Programme mit SIGTERM. Statt sofort zu enden, das Hauptfenster
        // schließen, damit Senderliste, Einstellungen und Titelprotokoll wie beim normalen Beenden gespeichert werden.
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, CloseMainWindow);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Wird auch vom Avalonia-Designer genutzt.</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" }) // überall gleich breit, unabhängig von der Distribution
        .With(new X11PlatformOptions { WmClass = "netradio" }) // ordnet das Fenster dem Desktop-Eintrag netradio.desktop zu (Symbol im Dock)
        .LogToTrace();

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals("bass.dll", StringComparison.OrdinalIgnoreCase)) { return IntPtr.Zero; } // Standardsuche
        var file = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "bass.dll" : "libbass.so");
        return NativeLibrary.TryLoad(file, out var handle) ? handle : IntPtr.Zero;
    }

    private static void CloseMainWindow(PosixSignalContext context)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }) { return; }
        context.Cancel = true;
        Dispatcher.UIThread.Post(window.Close);
    }

    private static int? ParseStartStation(string[] args)
    {
        var i = Array.IndexOf(args, "--play");
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var number) ? number : null;
    }
}
