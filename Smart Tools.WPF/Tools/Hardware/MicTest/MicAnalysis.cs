namespace Smart_Tools.WPF.Controllers
{
    /// <summary>What the background-noise measurement makes of the room.</summary>
    public enum MicNoiseRating
    {
        VeryQuiet,
        Quiet,
        Noisy,
        VeryNoisy,
    }

    /// <summary>
    /// Microphone test, frequency side: the spectrum of a stretch of samples, the nine octave ranges,
    /// mains hum and the noise rating. Pure maths, no NAudio and no WPF.
    /// All levels are decibels relative to full scale (a full-scale sine reads 0).
    /// </summary>
    public static class MicAnalysis
    {
        public const int FftSize = 4096;
        public const int BandCount = 9;
        public const double FloorDb = -120;

        /// <summary>The lower edge of the first range (C1). Each range is one octave above the one before.</summary>
        private const double FirstLowHz = 32.7;

        public static (double Low, double High) BandHz(int band)
        {
            double low = FirstLowHz * Math.Pow(2, band);
            return (low, low * 2);
        }

        public static double BandCentreHz(int band) => BandHz(band).Low * Math.Sqrt(2);

        /// <summary>
        /// The level of every frequency in <paramref name="samples"/> (its last <see cref="FftSize"/> values, -1..1),
        /// Hann windowed. Bin i is i * sampleRate / FftSize Hz.
        /// </summary>
        public static double[] SpectrumDb(ReadOnlySpan<float> samples)
        {
            var re = new double[FftSize];
            var im = new double[FftSize];
            int take = Math.Min(samples.Length, FftSize);
            int from = samples.Length - take;
            for (int i = 0; i < take; i++)
            {
                double hann = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (take - 1.0 + double.Epsilon));
                re[i] = samples[from + i] * hann;
            }
            Fft(re, im);

            var db = new double[FftSize / 2];
            for (int i = 0; i < db.Length; i++)
            {
                // x4 / N: half the energy is in the mirrored bins, and the Hann window halves it again.
                double amplitude = Math.Sqrt(re[i] * re[i] + im[i] * im[i]) * 4 / FftSize;
                db[i] = amplitude <= 1e-6 ? FloorDb : 20 * Math.Log10(amplitude);
            }
            return db;
        }

        /// <summary>
        /// The average spectrum (in energy) of a whole recording, in half-overlapping windows. Windows quieter than
        /// <paramref name="gateDb"/> are left out (the pauses between words). Null when none is loud enough.
        /// </summary>
        public static double[]? AverageSpectrumDb(ReadOnlySpan<float> samples, double gateDb = FloorDb)
        {
            var power = new double[FftSize / 2];
            int frames = 0;
            for (int at = 0; at + FftSize <= samples.Length; at += FftSize / 2)
            {
                var frame = samples.Slice(at, FftSize);
                if (RmsDb(frame) < gateDb) continue;
                var db = SpectrumDb(frame);
                for (int i = 0; i < power.Length; i++) power[i] += Math.Pow(10, db[i] / 10);
                frames++;
            }
            if (frames == 0) return null;
            for (int i = 0; i < power.Length; i++) power[i] = Math.Max(FloorDb, 10 * Math.Log10(power[i] / frames + 1e-30));
            return power;
        }

        /// <summary>The energy of each of the nine ranges: all its frequencies added together.</summary>
        public static double[] BandsDb(double[] spectrumDb, int sampleRate)
        {
            double binHz = sampleRate / (double)FftSize;
            var bands = new double[BandCount];
            for (int b = 0; b < BandCount; b++)
            {
                var (low, high) = BandHz(b);
                double power = 0;
                for (int i = Math.Max(1, (int)Math.Ceiling(low / binHz)); i < spectrumDb.Length && i * binHz < high; i++)
                    power += Math.Pow(10, spectrumDb[i] / 10);
                // 1.5: what the Hann window spreads a single tone over.
                bands[b] = power <= 0 ? FloorDb : Math.Max(FloorDb, 10 * Math.Log10(power / 1.5));
            }
            return bands;
        }

        /// <summary>
        /// 50 or 60 when a steady mains tone stands well above its neighbours, else 0.
        /// <paramref name="spectrumDb"/> should be an average over a few seconds of silence.
        /// </summary>
        public static int HumHz(double[] spectrumDb, int sampleRate)
        {
            double binHz = sampleRate / (double)FftSize;
            // The loudest bin between two frequencies, and where between the bins the tone really is
            // (a parabola through it and its neighbours): 50 and 60 Hz are only one bin apart.
            (double Level, double Hz) Peak(double low, double high)
            {
                int best = Math.Max(1, (int)Math.Floor(low / binHz));
                for (int i = best + 1; i <= (int)Math.Ceiling(high / binHz) && i < spectrumDb.Length - 1; i++)
                    if (spectrumDb[i] > spectrumDb[best]) best = i;
                double left = spectrumDb[best - 1], mid = spectrumDb[best], right = spectrumDb[best + 1];
                double curve = left - 2 * mid + right;
                double shift = curve < 0 ? Math.Clamp((left - right) / (2 * curve), -0.5, 0.5) : 0;
                return (mid, (best + shift) * binHz);
            }

            // The level around the mains frequencies, without them: the middle value of 20 to 400 Hz.
            var around = new List<double>();
            for (int i = (int)Math.Ceiling(20 / binHz); i * binHz <= 400 && i < spectrumDb.Length; i++) around.Add(spectrumDb[i]);
            if (around.Count == 0) return 0;
            around.Sort();
            double usual = around[around.Count / 2];

            // The mains tone itself, or twice it (what rectified power supplies hum at).
            var (level, hz) = Peak(46, 64);
            var (harmonicLevel, harmonicHz) = Peak(94, 126);
            bool useHarmonic = harmonicLevel > level;
            if (useHarmonic) (level, hz) = (harmonicLevel, harmonicHz / 2);
            if (level < -80 || level - usual < 18) return 0;
            if (Math.Abs(hz - 50) <= 3) return 50;
            return Math.Abs(hz - 60) <= 3 ? 60 : 0;
        }

        public static MicNoiseRating RateNoise(double rmsDb) =>
            rmsDb < -60 ? MicNoiseRating.VeryQuiet
            : rmsDb < -48 ? MicNoiseRating.Quiet
            : rmsDb < -36 ? MicNoiseRating.Noisy
            : MicNoiseRating.VeryNoisy;

        /// <summary>The average (RMS) level of the samples.</summary>
        public static double RmsDb(ReadOnlySpan<float> samples)
        {
            if (samples.Length == 0) return FloorDb;
            double sum = 0;
            foreach (float s in samples) sum += s * (double)s;
            double rms = Math.Sqrt(sum / samples.Length);
            return rms <= 1e-6 ? FloorDb : 20 * Math.Log10(rms);
        }

        /// <summary>In-place radix-2 FFT; the length must be a power of two.</summary>
        private static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j |= bit;
                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double angle = -2 * Math.PI / len;
                double wr = Math.Cos(angle), wi = Math.Sin(angle);
                for (int start = 0; start < n; start += len)
                {
                    double cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = start + k, b = a + len / 2;
                        double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - tr;
                        im[b] = im[a] - ti;
                        re[a] += tr;
                        im[a] += ti;
                        (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                    }
                }
            }
        }
    }
}
