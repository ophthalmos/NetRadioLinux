using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NetRadioLinux;

/// <summary>Senkrechte Pegelanzeige mit zwei Balken (links, rechts) wie in der Windows-Fassung: Verlauf von Koralle nach
/// Markierungsblau, abgerundete Enden. Die Balken stehen in einem eigenen grauen Feld: Es zeigt die volle Skala, damit ein
/// hoher Pegel nicht wie eine Übersteuerung wirkt, die bei Wiedergabe gar nicht vorkommen kann.</summary>
public sealed class LevelMeter : Control
{
    private IBrush? _barBrush;
    private double _brushHeight;

    private static readonly IBrush FieldBrush = new SolidColorBrush(Color.FromRgb(235, 235, 235));
    private static readonly Pen FieldFrame = new(new SolidColorBrush(Color.FromRgb(190, 190, 190)), 1);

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
        context.DrawRectangle(FieldBrush, FieldFrame, new Rect(Bounds.Size).Deflate(0.5), 2, 2);
        // Der Verlauf gilt für die ganze Höhe der Anzeige, nicht für den einzelnen Balken (wie in der Windows-Fassung): Koralle
        // erreicht nur ein Balken am oberen Ende der Skala, üblicher Pegel bleibt blau.
        if (_barBrush is null || _brushHeight != height)
        {
            _brushHeight = height;
            _barBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, -7, RelativeUnit.Absolute),
                EndPoint = new RelativePoint(0, height - 3, RelativeUnit.Absolute),
                GradientStops = { new GradientStop(Colors.Coral, 0), new GradientStop(Color.FromRgb(0x00, 0x78, 0xD7), 1) },
            };
        }
        var pen = new Pen(_barBrush, barWidth, lineCap: PenLineCap.Round);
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

/// <summary>Waagerechte Pegelanzeige des MiniPlayers: zwei gestrichelte Linien (links oben, rechts unten) mit Verlauf von
/// Markierungsblau nach Koralle, grauer Rahmen – wie <c>MiniPlayer.DrawLevelMeter</c> der Windows-Fassung.</summary>
public sealed class MiniLevelMeter : Control
{
    private static readonly IBrush BackBrush = new SolidColorBrush(Color.FromRgb(235, 235, 235));
    private static readonly Pen Frame = new(new SolidColorBrush(Color.FromRgb(190, 190, 190)), 1);
    private Pen? _linePen;
    private double _penWidth;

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
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(BackBrush, bounds);
        context.DrawRectangle(Frame, bounds.Deflate(0.5));
        var width = bounds.Width - 4;
        var middle = bounds.Height / 2;
        // Verlauf über die ganze Breite der Anzeige, nicht über die einzelne Linie (wie in der Windows-Fassung)
        if (_linePen is null || _penWidth != width)
        {
            _penWidth = width;
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(2, 0, RelativeUnit.Absolute),
                EndPoint = new RelativePoint(2 + width, 0, RelativeUnit.Absolute),
                GradientStops = { new GradientStop(Color.FromRgb(0x00, 0x78, 0xD7), 0), new GradientStop(Colors.Coral, 1) },
            };
            _linePen = new Pen(brush, 2, new DashStyle([1, 1], 0), PenLineCap.Flat);
        }
        var linePen = _linePen;
        if (_left * width >= 1) { context.DrawLine(linePen, new Point(2, middle - 1.5), new Point(2 + _left * width, middle - 1.5)); }
        if (_right * width >= 1) { context.DrawLine(linePen, new Point(2, middle + 1.5), new Point(2 + _right * width, middle + 1.5)); }
    }
}
