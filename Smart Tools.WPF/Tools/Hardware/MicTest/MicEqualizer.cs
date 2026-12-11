using System.Globalization;
using System.Text;

namespace Smart_Tools.WPF.Controllers
{
    public enum MicEqPreset
    {
        Off,
        MoreTreble,
        Warmer,
        ClearVoice,
        LessRumble,
        Own,
    }

    /// <summary>What "even out" aims for.</summary>
    public enum MicEqTarget
    {
        /// <summary>The usual long-term shape of a speaking voice.</summary>
        Voice,

        /// <summary>The same energy in every octave: what pink noise from a good speaker should read.</summary>
        PinkNoise,
    }

    /// <summary>
    /// A nine-band equalizer on the same octave ranges as <see cref="MicAnalysis"/>: peaking filters (the
    /// RBJ "Audio EQ Cookbook" formulas), the ready-made curves, evening out a measurement and the text for
    /// Equalizer APO. Pure maths.
    /// </summary>
    public sealed class MicEqualizer
    {
        public const double MaxGainDb = 12;
        public const double Q = 1.41;   // about one octave wide

        private struct Biquad
        {
            public double B0, B1, B2, A1, A2, X1, X2, Y1, Y2;

            public double Run(double x)
            {
                double y = B0 * x + B1 * X1 + B2 * X2 - A1 * Y1 - A2 * Y2;
                X2 = X1; X1 = x; Y2 = Y1; Y1 = y;
                return y;
            }
        }

        private readonly Biquad[] _filters;
        private readonly double _preamp;

        /// <summary>A filter chain for these gains. It keeps its own history, so use one per stream.</summary>
        public MicEqualizer(IReadOnlyList<double> gainsDb, int sampleRate)
        {
            var filters = new List<Biquad>();
            for (int b = 0; b < MicAnalysis.BandCount && b < gainsDb.Count; b++)
            {
                if (Math.Abs(gainsDb[b]) < 0.05 || MicAnalysis.BandCentreHz(b) >= sampleRate * 0.45) continue;
                filters.Add(Peaking(MicAnalysis.BandCentreHz(b), gainsDb[b], sampleRate));
            }
            _filters = filters.ToArray();
            _preamp = Math.Pow(10, PreampDb(gainsDb) / 20);
        }

        public bool IsFlat => _filters.Length == 0;

        public float Run(float sample)
        {
            if (_filters.Length == 0) return sample;
            double v = sample * _preamp;
            for (int i = 0; i < _filters.Length; i++) v = _filters[i].Run(v);
            return (float)Math.Clamp(v, -1, 1);
        }

        /// <summary>The volume is turned down by the largest boost, so boosting never clips.</summary>
        public static double PreampDb(IReadOnlyList<double> gainsDb) => -Math.Max(0, gainsDb.Count == 0 ? 0 : gainsDb.Max());

        /// <summary>How many dB the whole curve changes a tone of <paramref name="hz"/> (without the preamp).</summary>
        public static double ResponseDb(IReadOnlyList<double> gainsDb, double hz, int sampleRate)
        {
            double w = 2 * Math.PI * hz / sampleRate;
            double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
            double total = 0;
            for (int b = 0; b < MicAnalysis.BandCount && b < gainsDb.Count; b++)
            {
                if (Math.Abs(gainsDb[b]) < 0.05 || MicAnalysis.BandCentreHz(b) >= sampleRate * 0.45) continue;
                var f = Peaking(MicAnalysis.BandCentreHz(b), gainsDb[b], sampleRate);
                double nr = f.B0 + f.B1 * c1 + f.B2 * c2, ni = -f.B1 * s1 - f.B2 * s2;
                double dr = 1 + f.A1 * c1 + f.A2 * c2, di = -f.A1 * s1 - f.A2 * s2;
                total += 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
            }
            return total;
        }

        private static Biquad Peaking(double hz, double gainDb, int sampleRate)
        {
            double a = Math.Pow(10, gainDb / 40);
            double w = 2 * Math.PI * hz / sampleRate;
            double alpha = Math.Sin(w) / (2 * Q);
            double a0 = 1 + alpha / a;
            return new Biquad
            {
                B0 = (1 + alpha * a) / a0,
                B1 = -2 * Math.Cos(w) / a0,
                B2 = (1 - alpha * a) / a0,
                A1 = -2 * Math.Cos(w) / a0,
                A2 = (1 - alpha / a) / a0,
            };
        }

        /// <summary>The ready-made curves, low to high. <see cref="MicEqPreset.Own"/> and Off are all zeros here.</summary>
        public static double[] Preset(MicEqPreset preset) => preset switch
        {
            MicEqPreset.MoreTreble => new double[] { 0, 0, 0, 0, 0, 1, 3, 5, 6 },
            MicEqPreset.Warmer => new double[] { 0, 2, 4, 2, 0, 0, -1, -2, -3 },
            MicEqPreset.ClearVoice => new double[] { -12, -9, -2, -2, 0, 2, 4, 2, 0 },
            MicEqPreset.LessRumble => new double[] { -12, -10, -3, 0, 0, 0, 0, 0, 0 },
            _ => new double[MicAnalysis.BandCount],
        };

        // Long-term average speech, per octave, relative to the 250-500 Hz range (rounded).
        private static readonly double[] VoiceShape = { -30, -16, -4, 0, -3, -9, -13, -17, -24 };

        /// <summary>
        /// The gains that bring <paramref name="measuredDb"/> (average level per range) toward the target shape.
        /// Ranges with nothing in them (below <paramref name="silenceDb"/>) are left alone: there is nothing to judge.
        /// </summary>
        public static double[] EvenOut(IReadOnlyList<double> measuredDb, MicEqTarget target, double silenceDb = -85)
        {
            var gains = new double[MicAnalysis.BandCount];
            var heard = new List<int>();
            for (int b = 0; b < gains.Length && b < measuredDb.Count; b++)
            {
                // The lowest and highest ranges of a voice are mostly room and hiss: never boost those.
                bool outsideVoice = target == MicEqTarget.Voice && (b == 0 || b == MicAnalysis.BandCount - 1);
                if (measuredDb[b] > silenceDb && !outsideVoice) heard.Add(b);
            }
            if (heard.Count == 0) return gains;

            double Shape(int b) => target == MicEqTarget.Voice ? VoiceShape[b] : 0;
            double offset = heard.Average(b => measuredDb[b] - Shape(b));
            foreach (int b in heard)
                gains[b] = Math.Round(Math.Clamp(offset + Shape(b) - measuredDb[b], -MaxGainDb, MaxGainDb) * 2) / 2;
            return gains;
        }

        /// <summary>The curve as a config for Equalizer APO, which can apply it to the microphone for every program.</summary>
        public static string ToEqualizerApo(IReadOnlyList<double> gainsDb)
        {
            var text = new StringBuilder();
            text.AppendLine(string.Format(CultureInfo.InvariantCulture, "Preamp: {0:0.0} dB", PreampDb(gainsDb)));
            int n = 0;
            for (int b = 0; b < MicAnalysis.BandCount && b < gainsDb.Count; b++)
            {
                if (Math.Abs(gainsDb[b]) < 0.05) continue;
                text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Filter {0}: ON PK Fc {1:0} Hz Gain {2:0.0} dB Q {3:0.00}", ++n, MicAnalysis.BandCentreHz(b), gainsDb[b], Q));
            }
            return text.ToString();
        }
    }
}
