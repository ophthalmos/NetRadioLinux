using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NetRadioLinux;

/// <summary>Spektrumanzeige mit 20 logarithmisch verteilten Bändern (50 Hz bis 20 kHz), dB-Skala und Peak-Hold-Strichen.
/// Nachbau von <c>cls\SpectrumDisplay.cs</c> der Windows-Fassung (WinForms) mit denselben Messwerten, Farben und Konstanten.</summary>
public sealed class SpectrumDisplay : Control
{
    private const int Bands = 20;
    private const float MinDb = -60f;             // untere Grenze der Skala
    private const float AttackFactor = 0.55f;     // Glättung aufwärts (1 = ungebremst) – höher = reaktiver
    private const float ReleaseFactor = 0.18f;    // Glättung abwärts – niedriger = ruhigeres Abfallen
    private const float PeakFallDbPerTick = 0.4f; // Peak-Striche fallen langsam (bei 47 ms Timerintervall ~8,5 dB/s)
    private const int PeakHoldTicks = 15;         // Haltezeit der Peaks in Timer-Ticks (bei 47 ms = ~700 ms)
    private const float GainDb = 7.2f;            // verschiebt die Anzeige (nicht die Messung), damit 0 dB erreichbar ist
    private const double LabelSize = 9;           // Schriftgröße der Beschriftungen (Windows: Segoe UI 6,5 pt)

    private static readonly IBrush Back = new SolidColorBrush(Colors.AliceBlue);
    private static readonly IBrush BarBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Colors.CornflowerBlue, 0), new GradientStop(Colors.DarkBlue, 1) },
    };
    private static readonly IBrush ScaleBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Colors.GhostWhite, 0), new GradientStop(Colors.Gainsboro, 1) },
    };
    private static readonly IPen PeakPen = new Pen(new SolidColorBrush(Colors.DimGray), 2);
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Colors.Gainsboro), 1);
    private static readonly IBrush DbLabelBrush = Brushes.Black;
    private static readonly IBrush FreqLabelBrush = new SolidColorBrush(Colors.MidnightBlue);

    private readonly float[] _bandDb = new float[Bands];
    private readonly float[] _peakDb = new float[Bands];
    private readonly int[] _peakHold = new int[Bands];
    private readonly float[] _bandUpperFreq = new float[Bands]; // obere Grenzfrequenz je Band
    private readonly string[] _bandLabel = new string[Bands];   // Beschriftung (50, 69, …, 20K)

    public SpectrumDisplay()
    {
        ClipToBounds = true;
        for (var i = 0; i < Bands; i++)
        {
            _bandDb[i] = _peakDb[i] = MinDb;
            _bandUpperFreq[i] = 50f * MathF.Pow(20000f / 50f, (i + 1) / (float)Bands); // logarithmische Bandgrenzen
            _bandLabel[i] = FormatFrequency(50f * MathF.Pow(20000f / 50f, i / (float)(Bands - 1)));
        }
    }

    private static string FormatFrequency(float hz) => hz < 1000f ? MathF.Round(hz).ToString(CultureInfo.InvariantCulture)
        : hz < 9950f ? (hz / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + "K"
        : MathF.Round(hz / 1000f).ToString(CultureInfo.InvariantCulture) + "K";

    /// <summary>Neue FFT-Werte (BASS_DATA_FFT2048: 1024 Werte) übernehmen und glätten.</summary>
    public void SetFft(float[] fft, int sampleRate)
    {
        if (fft.Length < 1024 || sampleRate <= 0) { return; }
        var binWidth = sampleRate / 2f / 1024f; // Hz pro FFT-Bin
        var b0 = Math.Max(1, (int)(50f / binWidth)); // Bänder beginnen bei 50 Hz (Bin 0 = Gleichanteil)
        for (var i = 0; i < Bands; i++)
        {
            var b1 = Math.Clamp((int)(_bandUpperFreq[i] / binWidth), b0 + 1, 1023);

            // Bandenergie (Leistungssumme) statt Spitzenwert: unterdrückt grobe Einzelausschläge, und breite (hohe) Bänder
            // fallen nicht systematisch ab wie beim Mittelwert
            var sum = 0f;
            for (; b0 < b1; b0++) { sum += fft[b0] * fft[b0]; }
            var db = sum > 0f ? Math.Clamp(10f * MathF.Log10(sum) + GainDb, MinDb, 0f) : MinDb;

            // zeitliche Glättung: schneller Anstieg, gebremstes Abfallen
            _bandDb[i] += (db - _bandDb[i]) * (db > _bandDb[i] ? AttackFactor : ReleaseFactor);

            if (_bandDb[i] >= _peakDb[i]) { _peakDb[i] = _bandDb[i]; _peakHold[i] = PeakHoldTicks; } // neuer Peak: halten
            else if (_peakHold[i] > 0) { _peakHold[i]--; }                                           // Haltezeit läuft
            else { _peakDb[i] = Math.Max(MinDb, _peakDb[i] - PeakFallDbPerTick); }                   // langsam fallen
        }
        InvalidateVisual();
    }

    /// <summary>Nur die Balken ausblenden (Pause); die Peak-Hold-Striche bleiben stehen.</summary>
    public void ClearBars()
    {
        for (var i = 0; i < Bands; i++) { _bandDb[i] = MinDb; }
        InvalidateVisual();
    }

    /// <summary>Balken und Peaks zurücksetzen (Stopp, Senderwechsel).</summary>
    public void Clear()
    {
        for (var i = 0; i < Bands; i++)
        {
            _bandDb[i] = _peakDb[i] = MinDb;
            _peakHold[i] = 0;
        }
        InvalidateVisual();
    }

    private static FormattedText Label(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), LabelSize, brush);

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        var widest = Label("60dB", DbLabelBrush);
        var scaleWidth = Math.Ceiling(widest.Width) + 4;        // rechts: dB-Beschriftung
        var freqHeight = Math.Ceiling(widest.Height) + 2;       // unten: Frequenzbeschriftung
        var plotW = width - scaleWidth;
        var plotH = height - freqHeight;
        if (plotW < Bands * 2 || plotH < 30) { return; }

        context.FillRectangle(Back, new Rect(0, 0, width, height));
        context.FillRectangle(ScaleBrush, new Rect(plotW, 0, width - plotW, height));       // rechte Skalenspalte
        context.FillRectangle(ScaleBrush, new Rect(0, plotH, plotW, height - plotH));       // unterer Beschriftungsstreifen

        for (var db = 0; db >= (int)MinDb; db -= 10)
        {
            var y = Math.Floor(db / MinDb * (plotH - 1)) + 0.5;
            if (db != 0) { context.DrawLine(GridPen, new Point(0, y), new Point(plotW - 2, y)); }
            var label = Label($"{-db}dB", DbLabelBrush);
            context.DrawText(label, new Point(width - label.Width - 1, Math.Clamp(y - label.Height / 2, 0, height - label.Height)));
        }

        var pitch = plotW / Bands;
        var barWidth = Math.Max(2, pitch - 2);
        for (var i = 0; i < Bands; i++)
        {
            var x = i * pitch + 1;
            var barH = (1 - _bandDb[i] / MinDb) * (plotH - 1);
            if (barH >= 1)
            {
                using (context.PushClip(new Rect(x, plotH - barH, barWidth, barH)))
                {
                    context.FillRectangle(BarBrush, new Rect(x, 0, barWidth, plotH)); // Verlauf über die ganze Höhe wie in Windows
                }
            }

            var peakH = (1 - _peakDb[i] / MinDb) * (plotH - 1);
            if (peakH >= 1) { context.DrawLine(PeakPen, new Point(x, plotH - peakH), new Point(x + barWidth, plotH - peakH)); }

            var freq = Label(_bandLabel[i], FreqLabelBrush);
            context.DrawText(freq, new Point(x + barWidth / 2 - freq.Width / 2, plotH + 1)); // Frequenz unter dem Balken
        }
    }
}
