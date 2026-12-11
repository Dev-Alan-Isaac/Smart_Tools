namespace Smart_Tools.WPF.Models
{
    /// <summary>What one picture looks like: light, clipping, sharpness, colors and how much changed since the last one.</summary>
    public sealed record WebcamFrameMetrics(
        double Brightness,      // 0-100
        double DarkPercent,     // share of pixels that are nearly black
        double BrightPercent,   // share of pixels that are nearly white
        double Sharpness,       // variance of the Laplacian over the middle of the picture
        double Red, double Green, double Blue,   // 0-255 averages
        double Motion,          // 0-100, how much changed since the last sample; -1 for the first one
        int[] Histogram);

    /// <summary>How evenly the pictures arrived.</summary>
    public sealed record WebcamTiming(double AverageFps, double JitterMs, int Dropped, int Intervals);

    public enum WebcamTone
    {
        None,
        Good,
        Warn,
        Bad,
    }
}

namespace Smart_Tools.WPF.Controllers
{
    using Smart_Tools.WPF.Models;

    /// <summary>
    /// The pure checks of the Webcam test (no process, no WPF): they read plain BGR pictures and arrival times and say
    /// what looks right and what does not. Tested on their own.
    /// </summary>
    public static class WebcamChecks
    {
        public const int HistogramBins = 32;

        /// <summary>A pixel this dark (0-255) counts as "nearly black", this bright as "nearly white".</summary>
        private const int DarkLevel = 12, BrightLevel = 243;

        /// <summary>Reads one BGR24 picture. <paramref name="previous"/> is the sample of the picture before (null the first time); <paramref name="sample"/> comes back for the next call.</summary>
        public static WebcamFrameMetrics Analyze(byte[] bgr, int width, int height, byte[]? previous, out byte[] sample)
        {
            int step = Math.Max(1, width / 160);
            int sw = Math.Max(1, width / step), sh = Math.Max(1, height / step);
            sample = new byte[sw * sh];
            var histogram = new int[HistogramBins];
            double sumGray = 0, sumR = 0, sumG = 0, sumB = 0;
            int dark = 0, bright = 0, count = 0;

            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    int i = ((y * step) * width + x * step) * 3;
                    if (i + 2 >= bgr.Length) continue;
                    byte b = bgr[i], g = bgr[i + 1], r = bgr[i + 2];
                    int gray = (int)(0.114 * b + 0.587 * g + 0.299 * r);
                    sample[y * sw + x] = (byte)gray;
                    histogram[Math.Min(HistogramBins - 1, gray * HistogramBins / 256)]++;
                    sumGray += gray;
                    sumR += r;
                    sumG += g;
                    sumB += b;
                    if (gray <= DarkLevel) dark++;
                    if (gray >= BrightLevel) bright++;
                    count++;
                }
            }
            if (count == 0) return new WebcamFrameMetrics(0, 0, 0, 0, 0, 0, 0, -1, histogram);

            double motion = -1;
            if (previous != null && previous.Length == sample.Length)
            {
                long diff = 0;
                for (int i = 0; i < sample.Length; i++) diff += Math.Abs(sample[i] - previous[i]);
                motion = diff / (double)sample.Length / 255 * 100;
            }

            return new WebcamFrameMetrics(
                sumGray / count / 255 * 100, dark * 100.0 / count, bright * 100.0 / count,
                Sharpness(bgr, width, height),
                sumR / count, sumG / count, sumB / count, motion, histogram);
        }

        /// <summary>
        /// Focus: how much fine detail the middle of the picture has, as the variance of the Laplacian over a native-size 160 × 120
        /// window (so it does not depend on the camera's resolution). A blurry picture, or a bare wall, scores low.
        /// </summary>
        public static double Sharpness(byte[] bgr, int width, int height)
        {
            int cw = Math.Min(160, width), ch = Math.Min(120, height);
            if (cw < 3 || ch < 3) return 0;
            int x0 = (width - cw) / 2, y0 = (height - ch) / 2;
            var gray = new double[cw * ch];
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    int i = ((y0 + y) * width + x0 + x) * 3;
                    if (i + 2 >= bgr.Length) return 0;
                    gray[y * cw + x] = 0.114 * bgr[i] + 0.587 * bgr[i + 1] + 0.299 * bgr[i + 2];
                }

            double sum = 0, sumSq = 0;
            int n = 0;
            for (int y = 1; y < ch - 1; y++)
                for (int x = 1; x < cw - 1; x++)
                {
                    int p = y * cw + x;
                    double lap = 4 * gray[p] - gray[p - 1] - gray[p + 1] - gray[p - cw] - gray[p + cw];
                    sum += lap;
                    sumSq += lap * lap;
                    n++;
                }
            double mean = sum / n;
            return sumSq / n - mean * mean;
        }

        /// <summary>
        /// Frame timing from the moments pictures arrived (seconds). A gap of more than 1.6 times the usual one means pictures were lost
        /// (a long gap counts for every picture it swallowed). Null with too few pictures.
        /// </summary>
        public static WebcamTiming? AnalyzeTiming(IReadOnlyList<double> arrivals)
        {
            if (arrivals.Count < 12) return null;
            var gaps = new List<double>();
            for (int i = 1; i < arrivals.Count; i++)
            {
                double d = arrivals[i] - arrivals[i - 1];
                if (d > 0) gaps.Add(d);
            }
            if (gaps.Count < 10) return null;

            var sorted = gaps.OrderBy(g => g).ToList();
            double median = sorted[sorted.Count / 2];
            int dropped = 0;
            foreach (double g in gaps)
                if (g > median * 1.6) dropped += Math.Max(1, (int)Math.Round(g / median) - 1);

            double mean = gaps.Average();
            double jitter = Math.Sqrt(gaps.Average(g => (g - mean) * (g - mean))) * 1000;
            double span = arrivals[^1] - arrivals[0];
            return new WebcamTiming(span > 0 ? (arrivals.Count - 1) / span : 0, jitter, dropped, gaps.Count);
        }

        // ---------------- Verdicts ----------------

        /// <summary>The camera runs at (nearly) the rate it was asked for.</summary>
        public static WebcamTone JudgeRate(double fps, int asked) =>
            fps <= 0 ? WebcamTone.None : fps >= asked * 0.9 ? WebcamTone.Good : fps >= asked * 0.6 ? WebcamTone.Warn : WebcamTone.Bad;

        /// <summary>Few lost pictures: under 2 % good, under 8 % worth a look.</summary>
        public static WebcamTone JudgeSteadiness(WebcamTiming? timing)
        {
            if (timing == null) return WebcamTone.None;
            double share = timing.Dropped / (double)(timing.Intervals + timing.Dropped);
            return share < 0.02 ? WebcamTone.Good : share < 0.08 ? WebcamTone.Warn : WebcamTone.Bad;
        }

        /// <summary>"Dark", "Bright", "Harsh" (much of the picture burnt out or crushed to black) or "Good".</summary>
        public static (string Key, WebcamTone Tone) JudgeExposure(WebcamFrameMetrics m)
        {
            if (m.Brightness < 12) return ("Dark", WebcamTone.Bad);
            if (m.Brightness > 85) return ("Bright", WebcamTone.Bad);
            if (m.BrightPercent > 20 || m.DarkPercent > 35) return ("Harsh", WebcamTone.Warn);
            return ("Good", WebcamTone.Good);
        }

        /// <summary>Focus: 60 and up is sharp, 20 to 60 soft, under 20 blurry (or nothing with detail in the middle).</summary>
        public static WebcamTone JudgeSharpness(double sharpness) =>
            sharpness >= 60 ? WebcamTone.Good : sharpness >= 20 ? WebcamTone.Warn : WebcamTone.Bad;

        /// <summary>
        /// Colors: points at a white or grey thing, the three channels should be about equal. "Balanced", or the channel that leads
        /// ("Red", "Green", "Blue"). None in a nearly black picture.
        /// </summary>
        public static (string Key, WebcamTone Tone) JudgeColor(double r, double g, double b)
        {
            double avg = (r + g + b) / 3;
            if (avg < 12) return ("", WebcamTone.None);
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            if ((max - min) / avg < 0.20) return ("Balanced", WebcamTone.Good);
            string lead = max == r ? "Red" : max == g ? "Green" : "Blue";
            return (lead, WebcamTone.Warn);
        }
    }

    /// <summary>How long the picture has not changed at all (a frozen picture still has sensor noise when it is alive).</summary>
    public sealed class FreezeWatch
    {
        public const double SameBelow = 0.01;

        private double _since = double.NaN;

        /// <summary>Seconds the picture has stayed the same; 0 while it changes.</summary>
        public double Update(double time, double motion)
        {
            if (motion < 0) return 0;
            if (motion >= SameBelow) { _since = double.NaN; return 0; }
            if (double.IsNaN(_since)) _since = time;
            return time - _since;
        }

        public void Reset() => _since = double.NaN;
    }
}
