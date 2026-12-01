using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Perceptual colour maths: sRGB &lt;-&gt; CIE Lab (D65) &lt;-&gt; LCh, and the LCh gradient that gradient sites such as mycolor.space
    /// (ColorSpace) make: lightness and chroma change evenly and the hue takes the shorter way round, so the middle colours stay bright
    /// instead of going muddy (RGB) or jumping hue strangely (HSL). Colours outside sRGB are clipped per channel. Pure: no WPF.
    /// </summary>
    public static class ColorLch
    {
        private const double Xn = 0.95047, Yn = 1.0, Zn = 1.08883;   // D65 white

        /// <summary>Lightness 0..100, chroma 0..~130, hue in degrees 0..360.</summary>
        public readonly record struct Lch(double L, double C, double H);

        public static Lch FromRgb(RgbColor rgb)
        {
            double r = ToLinear(rgb.R / 255.0), g = ToLinear(rgb.G / 255.0), b = ToLinear(rgb.B / 255.0);
            double x = 0.4124564 * r + 0.3575761 * g + 0.1804375 * b;
            double y = 0.2126729 * r + 0.7151522 * g + 0.0721750 * b;
            double z = 0.0193339 * r + 0.1191920 * g + 0.9503041 * b;
            double fx = F(x / Xn), fy = F(y / Yn), fz = F(z / Zn);
            double l = 116 * fy - 16, a = 500 * (fx - fy), bb = 200 * (fy - fz);
            double c = Math.Sqrt(a * a + bb * bb);
            double h = Math.Atan2(bb, a) * 180 / Math.PI;
            if (h < 0) h += 360;
            return new Lch(l, c, h);
        }

        public static RgbColor ToRgb(Lch lch)
        {
            double hr = lch.H * Math.PI / 180;
            double a = lch.C * Math.Cos(hr), bb = lch.C * Math.Sin(hr);
            double fy = (lch.L + 16) / 116, fx = fy + a / 500, fz = fy - bb / 200;
            double x = FInverse(fx) * Xn, y = FInverse(fy) * Yn, z = FInverse(fz) * Zn;
            double r = 3.2404542 * x - 1.5371385 * y - 0.4985314 * z;
            double g = -0.9692660 * x + 1.8760108 * y + 0.0415560 * z;
            double b = 0.0556434 * x - 0.2040259 * y + 1.0572252 * z;
            return new RgbColor(ToByte(r), ToByte(g), ToByte(b));
        }

        /// <summary>
        /// <paramref name="steps"/> colours (min 2) from <paramref name="from"/> to <paramref name="to"/> through LCh; the ends are exact.
        /// A grey end (no real hue) takes the other end's hue, so a gradient from grey or white does not swing through other colours.
        /// </summary>
        public static List<RgbColor> Gradient(RgbColor from, RgbColor to, int steps)
        {
            steps = Math.Max(2, steps);
            var a = FromRgb(from);
            var b = FromRgb(to);
            const double Grey = 2;   // chroma below this has no meaningful hue
            if (a.C < Grey && b.C >= Grey) a = a with { H = b.H };
            if (b.C < Grey && a.C >= Grey) b = b with { H = a.H };

            double dh = b.H - a.H;
            if (dh > 180) dh -= 360;
            else if (dh < -180) dh += 360;

            var result = new List<RgbColor>(steps);
            for (int i = 0; i < steps; i++)
            {
                if (i == 0) { result.Add(from); continue; }
                if (i == steps - 1) { result.Add(to); continue; }
                double t = i / (double)(steps - 1);
                double h = a.H + dh * t;
                if (h < 0) h += 360;
                result.Add(ToRgb(new Lch(a.L + (b.L - a.L) * t, a.C + (b.C - a.C) * t, h % 360)));
            }
            return result;
        }

        private static double ToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

        private static byte ToByte(double linear)
        {
            double c = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(Math.Max(0, linear), 1 / 2.4) - 0.055;
            return (byte)Math.Round(Math.Clamp(c, 0, 1) * 255);
        }

        private static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;

        private static double FInverse(double t) => t * t * t > 0.008856 ? t * t * t : (t - 16.0 / 116) / 7.787;
    }
}
