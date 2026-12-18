using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;

namespace NetRadioLinux;

/// <summary>Modale Dialoge, die vor ihrem Besitzerfenster bleiben.</summary>
internal static class ModalDialog
{
    /// <summary>Wie <see cref="Window.ShowDialog{TResult}(Window)"/>, holt den Dialog aber wieder nach vorn, sobald das
    /// Besitzerfenster aktiviert wird – für Fensterverwalter, die den Besitzer modaler Fenster nicht beachten.
    /// Verschachtelte Dialoge (Ergebnisliste → Details) reichen das Nach-vorn-Holen weiter.
    /// Unter WSLg hilft das nicht: Dort liegt der Dialog Linux-seitig vorn, Windows zeichnet ihn aber erst neu, wenn die
    /// Maus über die Titelleiste fährt oder das Hauptfenster verschoben wird. Auch „Topmost“ ändert daran nichts.</summary>
    public static async Task<T> ShowModalAsync<T>(this Window dialog, Window owner)
    {
        var open = true;
        void OwnerActivated(object? sender, EventArgs e) =>
            Dispatcher.UIThread.Post(() => { if (open) { dialog.Activate(); } }, DispatcherPriority.Input);
        dialog.Closed += (_, _) => open = false;
        owner.Activated += OwnerActivated;
        try { return await dialog.ShowDialog<T>(owner); }
        finally
        {
            open = false;
            owner.Activated -= OwnerActivated;
        }
    }
}
