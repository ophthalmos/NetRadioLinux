using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NetRadioLinux;

/// <summary>Senkrechte Pegelanzeige mit zwei Balken (links, rechts) wie in der Windows-Fassung: Verlauf von Koralle nach
/// Markierungsblau, abgerundete Enden.</summary>
public sealed class LevelMeter : Control
{
    private static readonly IBrush BarBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Colors.Coral, 0), new GradientStop(Color.FromRgb(0x00, 0x78, 0xD7), 1) },
    };

    private double _left;
    private double _right;

    /// <summary>Pegel je Kanal 0…1.</summary>
    public void SetLevels(double left, double right)
    {
        left = Math.Clamp(left, 0, 1);
        right = Math.Clamp(right, 0, 1);
        if (Math.Abs(left - _left) < 0.005 && Math.Abs(right - _right) < 0.005) { return; }
        _left = left;
        _right = right;
        InvalidateVisual();
    }

    public void Clear() => SetLevels(0, 0);

    public override void Render(DrawingContext context)
    {
        const double barWidth = 5;
        var height = Bounds.Height;
        var pen = new Pen(BarBrush, barWidth, lineCap: PenLineCap.Round);
        DrawBar(context, pen, Bounds.Width / 2 - 3.5, height, _left);
        DrawBar(context, pen, Bounds.Width / 2 + 3.5, height, _right);
    }

    private static void DrawBar(DrawingContext context, Pen pen, double x, double height, double level)
    {
        var length = (height - 6) * level;
        if (length < 1) { return; }
        context.DrawLine(pen, new Point(x, height - 3), new Point(x, height - 3 - length));
    }
}

/// <summary>Meldet keine eigene Breite an, nimmt aber die zugeteilte Breite voll ein. So bestimmen die Senderknöpfe die
/// Fensterbreite, und lange Titel werden in der Anzeige gekürzt, statt das Fenster zu verbreitern.</summary>
public sealed class WidthNeutralDecorator : Decorator
{
    public WidthNeutralDecorator()
    {
        ClipToBounds = true; // nichts über den Pegel hinaus zeichnen
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, base.MeasureOverride(availableSize).Height);

    /// <summary>Das Fenster passt sich dem Inhalt an und misst deshalb ohne Breitenbegrenzung: Die Zeilen kennen ihre
    /// Breite erst hier. Neu messen, damit lange Texte (etwa eine Adresse ohne Leerzeichen) mit „…“ gekürzt werden.</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Measure(new Size(finalSize.Width, double.PositiveInfinity));
        return base.ArrangeOverride(finalSize);
    }
}
