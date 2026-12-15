using Smart_Tools.WPF.Controllers;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FlowDirection = System.Windows.FlowDirection;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>The shared frequency axis of the microphone graphs: <see cref="Points"/> steps, evenly spaced in octaves.</summary>
    public static class MicFrequencyAxis
    {
        public const int Points = 220;
        public const double LowHz = 30;
        public const double HighHz = 18000;

        public static double HzAt(double fraction) => LowHz * Math.Pow(HighHz / LowHz, fraction);

        public static double FractionOf(double hz) => Math.Log(hz / LowHz) / Math.Log(HighHz / LowHz);

        /// <summary>The loudest bin around each step of the axis.</summary>
        public static void Sample(double[] spectrumDb, int sampleRate, double[] into)
        {
            double binHz = sampleRate / (double)MicAnalysis.FftSize;
            for (int p = 0; p < into.Length; p++)
            {
                int from = Math.Clamp((int)Math.Round(HzAt((p - 0.5) / (into.Length - 1)) / binHz), 1, spectrumDb.Length - 1);
                int to = Math.Clamp((int)Math.Round(HzAt((p + 0.5) / (into.Length - 1)) / binHz), from, spectrumDb.Length - 1);
                double best = spectrumDb[from];
                for (int i = from + 1; i <= to; i++) best = Math.Max(best, spectrumDb[i]);
                into[p] = best;
            }
        }
    }

    /// <summary>
    /// One or two lines over frequency: the live spectrum, or the equalizer's curve. Colours come from the theme.
    /// </summary>
    public sealed class FrequencyPlot : FrameworkElement
    {
        private double[]? _main;
        private double[]? _second;

        public double Minimum { get; set; } = -100;
        public double Maximum { get; set; }
        public double GridStep { get; set; } = 20;

        /// <summary>Fills under the main line (the spectrum); the equalizer curve is a plain line.</summary>
        public bool FillMain { get; set; } = true;

        public static readonly DependencyProperty LineBrushProperty = Brushed(nameof(LineBrush));
        public static readonly DependencyProperty SecondBrushProperty = Brushed(nameof(SecondBrush));
        public static readonly DependencyProperty GridBrushProperty = Brushed(nameof(GridBrush));
        public static readonly DependencyProperty TextBrushProperty = Brushed(nameof(TextBrush));
        public static readonly DependencyProperty BackBrushProperty = Brushed(nameof(BackBrush));

        private static DependencyProperty Brushed(string name) =>
            DependencyProperty.Register(name, typeof(Brush), typeof(FrequencyPlot), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush? LineBrush { get => (Brush?)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
        public Brush? SecondBrush { get => (Brush?)GetValue(SecondBrushProperty); set => SetValue(SecondBrushProperty, value); }
        public Brush? GridBrush { get => (Brush?)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
        public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
        public Brush? BackBrush { get => (Brush?)GetValue(BackBrushProperty); set => SetValue(BackBrushProperty, value); }

        public FrequencyPlot()
        {
            SetResourceReference(LineBrushProperty, "AccentColor");
            SetResourceReference(SecondBrushProperty, "ChartLine2");
            SetResourceReference(GridBrushProperty, "CardBorder");
            SetResourceReference(TextBrushProperty, "TextSecondary");
            SetResourceReference(BackBrushProperty, "RowBg");
        }

        public void Show(double[]? main, double[]? second = null)
        {
            _main = main;
            _second = second;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 10 || h < 10) return;
            dc.DrawRoundedRectangle(BackBrush, null, new Rect(0, 0, w, h), 12, 12);

            var grid = new Pen(GridBrush, 1);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var face = new Typeface("Segoe UI");
            FormattedText Label(string text) =>
                new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10, TextBrush, dpi);

            foreach (double hz in new double[] { 50, 100, 200, 500, 1000, 2000, 5000, 10000 })
            {
                double x = MicFrequencyAxis.FractionOf(hz) * w;
                dc.DrawLine(grid, new Point(x, 0), new Point(x, h - 14));
                var label = Label(hz < 1000 ? hz.ToString("0", CultureInfo.CurrentCulture) : (hz / 1000).ToString("0", CultureInfo.CurrentCulture) + "k");
                dc.DrawText(label, new Point(x - label.Width / 2, h - 14));
            }
            for (double v = Math.Ceiling(Minimum / GridStep) * GridStep; v < Maximum; v += GridStep)
            {
                double y = Y(v, h);
                dc.DrawLine(grid, new Point(0, y), new Point(w, y));
                dc.DrawText(Label(v.ToString("+0;-0;0", CultureInfo.CurrentCulture) + " dB"), new Point(4, y - 13));
            }

            Draw(dc, _main, LineBrush, w, h, FillMain);
            Draw(dc, _second, SecondBrush, w, h, false);
        }

        private double Y(double v, double h) => (1 - (Math.Clamp(v, Minimum, Maximum) - Minimum) / (Maximum - Minimum)) * (h - 16) + 1;

        private void Draw(DrawingContext dc, double[]? values, Brush? brush, double w, double h, bool fill)
        {
            if (values == null || values.Length < 2 || brush == null) return;
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(new Point(0, Y(values[0], h)), false, false);
                for (int i = 1; i < values.Length; i++) g.LineTo(new Point(i * w / (values.Length - 1), Y(values[i], h)), true, false);
            }
            line.Freeze();
            if (fill)
            {
                var area = new StreamGeometry();
                using (var g = area.Open())
                {
                    g.BeginFigure(new Point(0, h - 15), true, true);
                    for (int i = 0; i < values.Length; i++) g.LineTo(new Point(i * w / (values.Length - 1), Y(values[i], h)), true, false);
                    g.LineTo(new Point(w, h - 15), true, false);
                }
                area.Freeze();
                dc.PushOpacity(0.18);
                dc.DrawGeometry(brush, null, area);
                dc.Pop();
            }
            dc.DrawGeometry(null, new Pen(brush, 2), line);
        }
    }

    /// <summary>
    /// The scrolling spectrogram: time to the right, low frequencies at the bottom, brighter = louder.
    /// The colours are the Spectrogram Generator's "Magma", the same in every theme.
    /// </summary>
    public sealed class LiveSpectrogram : System.Windows.Controls.Image
    {
        private const int Columns = 420;
        private const int Rows = 120;

        private readonly WriteableBitmap _bitmap = new(Columns, Rows, 96, 96, PixelFormats.Bgr32, null);
        private readonly int[] _pixels = new int[Columns * Rows];
        private int[] _palette = BuildPalette(Smart_Tools.WPF.Models.SpectrogramColorScheme.Magma);

        /// <summary>The colours of the picture. Magma (the default) is the microphone test's; the Spectrogram tool passes the scheme the user chose.</summary>
        public Smart_Tools.WPF.Models.SpectrogramColorScheme Scheme
        {
            set { _palette = BuildPalette(value); Clear(); }
        }

        public LiveSpectrogram()
        {
            Stretch = System.Windows.Media.Stretch.Fill;
            Source = _bitmap;
            Clear();
        }

        public void Clear()
        {
            Array.Fill(_pixels, _palette[0]);
            Write();
        }

        /// <summary>Adds one column on the right from a spectrum sampled on <see cref="MicFrequencyAxis"/>.</summary>
        public void Add(double[] values)
        {
            for (int row = 0; row < Rows; row++)
            {
                int at = row * Columns;
                Array.Copy(_pixels, at + 1, _pixels, at, Columns - 1);
                int point = (int)((1 - row / (Rows - 1.0)) * (values.Length - 1));
                double level = Math.Clamp((values[point] + 95) / 75, 0, 1);   // -95 dB black, -20 dB brightest
                _pixels[at + Columns - 1] = _palette[(int)(level * (_palette.Length - 1))];
            }
            Write();
        }

        private void Write() => _bitmap.WritePixels(new Int32Rect(0, 0, Columns, Rows), _pixels, Columns * 4, 0);

        private static int[] BuildPalette(Smart_Tools.WPF.Models.SpectrogramColorScheme scheme)
        {
            var stops = SpectrogramManager.PaletteStops(scheme)
                .Select(s => (Color)ColorConverter.ConvertFromString(s)).ToArray();
            var palette = new int[256];
            for (int i = 0; i < palette.Length; i++)
            {
                double at = i / 255.0 * (stops.Length - 1);
                int from = Math.Min((int)at, stops.Length - 2);
                double t = at - from;
                Color a = stops[from], b = stops[from + 1];
                palette[i] = (int)(a.R + (b.R - a.R) * t) << 16 | (int)(a.G + (b.G - a.G) * t) << 8 | (int)(a.B + (b.B - a.B) * t);
            }
            return palette;
        }
    }
}
