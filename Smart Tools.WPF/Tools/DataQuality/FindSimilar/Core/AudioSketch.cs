using System.IO;
using System.Numerics;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The loudest points of a recording's spectrum: when (in frames) and how high (in 1/10000 octave above
    /// <see cref="LowestHz"/>). They stay where they are when the file is re-encoded, made quieter or has noise added,
    /// and take about 20 KB for a song, so they are kept in the scan cache.
    /// </summary>
    public sealed class AudioSketch
    {
        public const int CurrentVersion = 1;
        public const int SampleRate = 8000;
        public const double FramesPerSecond = (double)SampleRate / AudioSketcher.Hop;
        public const double LowestHz = 100;
        public const double UnitsPerOctave = 10000;

        public int Version { get; init; } = CurrentVersion;
        public double Seconds { get; init; }
        public int[] Times { get; init; } = [];
        public ushort[] Pitches { get; init; } = [];

        public void Write(BinaryWriter w)
        {
            w.Write(Version);
            w.Write(Seconds);
            w.Write(Times.Length);
            for (int i = 0; i < Times.Length; i++)
            {
                w.Write7BitEncodedInt(Times[i] - (i > 0 ? Times[i - 1] : 0));
                w.Write(Pitches[i]);
            }
        }

        public static AudioSketch Read(BinaryReader r)
        {
            int version = r.ReadInt32();
            double seconds = r.ReadDouble();
            int count = r.ReadInt32();
            if (count is < 0 or > 20_000_000) throw new InvalidDataException("Bad length in the fingerprint cache.");
            var times = new int[count];
            var pitches = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                times[i] = r.Read7BitEncodedInt() + (i > 0 ? times[i - 1] : 0);
                pitches[i] = r.ReadUInt16();
            }
            return new AudioSketch { Version = version, Seconds = seconds, Times = times, Pitches = pitches };
        }
    }

    /// <summary>
    /// Makes an <see cref="AudioSketch"/> from 16-bit mono sound at <see cref="AudioSketch.SampleRate"/>, handed over
    /// piece by piece, so a ten-hour recording never has to fit in memory.
    /// </summary>
    public sealed class AudioSketcher
    {
        public const int Hop = 256;
        private const int Window = 1024;
        private const int Around = 6;               // frames before and after a point it must be louder than
        private const double Nearby = 0.06;         // and this share of its frequency up and down
        private const float Floor = 1e-3f;          // quieter than this is silence
        private const int PerSecondAndBand = 4;
        private static readonly double[] Bands = [150, 400, 800, 1600, 3600];
        private const double HzPerBin = (double)AudioSketch.SampleRate / Window;
        private static readonly int FirstBin = (int)(Bands[0] / HzPerBin), LastBin = (int)(Bands[^1] / HzPerBin);

        private static readonly float[] Hann = Enumerable.Range(0, Window).Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Window))).ToArray();
        private static readonly Complex[] Turns = Enumerable.Range(0, Window / 2).Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / Window)).ToArray();

        private readonly record struct Peak(int Time, ushort Pitch, float Loud, int Band);

        private readonly float[] _samples = new float[Window];
        private readonly float[][] _loud = Ring(), _widest = Ring();
        private readonly double[] _re = new double[Window], _im = new double[Window];
        private readonly List<Peak> _peaks = [];
        private int _filled, _frame, _odd = -1;
        private long _total;

        private static float[][] Ring() => Enumerable.Range(0, 2 * Around + 1).Select(_ => new float[LastBin + 2]).ToArray();

        public void Add(ReadOnlySpan<byte> pcm)
        {
            int i = 0;
            if (_odd >= 0 && pcm.Length > 0) { Sample((short)(_odd | pcm[0] << 8)); _odd = -1; i = 1; }
            for (; i + 1 < pcm.Length; i += 2) Sample((short)(pcm[i] | pcm[i + 1] << 8));
            if (i < pcm.Length) _odd = pcm[i];
        }

        private void Sample(short value)
        {
            _samples[_filled++] = value / 32768f;
            _total++;
            if (_filled < Window) return;
            Frame();
            Array.Copy(_samples, Hop, _samples, 0, Window - Hop);
            _filled = Window - Hop;
        }

        /// <summary>Null when there is next to nothing to hear.</summary>
        public AudioSketch? Finish()
        {
            for (int i = 0; i < Around; i++)   // the last frames still need something after them
            {
                Array.Clear(_loud[_frame % _loud.Length]);
                Array.Clear(_widest[_frame % _loud.Length]);
                PeaksOf(_frame++ - Around);
            }
            var kept = Strongest();
            return kept.Count < 20 ? null : new AudioSketch
            {
                Seconds = (double)_total / AudioSketch.SampleRate,
                Times = kept.Select(p => p.Time).ToArray(),
                Pitches = kept.Select(p => p.Pitch).ToArray(),
            };
        }

        private void Frame()
        {
            for (int i = 0; i < Window; i++) { _re[i] = _samples[i] * Hann[i]; _im[i] = 0; }
            Fft(_re, _im);
            float[] loud = _loud[_frame % _loud.Length], widest = _widest[_frame % _loud.Length];
            for (int b = FirstBin - 1; b <= LastBin + 1; b++) loud[b] = (float)Math.Sqrt(_re[b] * _re[b] + _im[b] * _im[b]);
            for (int b = FirstBin; b <= LastBin; b++)
            {
                int reach = Math.Max(2, (int)(b * Nearby));
                float most = 0;
                for (int k = Math.Max(FirstBin - 1, b - reach), to = Math.Min(LastBin + 1, b + reach); k <= to; k++) if (loud[k] > most) most = loud[k];
                widest[b] = most;
            }
            PeaksOf(_frame++ - Around);
        }

        private void PeaksOf(int time)
        {
            if (time < 0) return;
            int ring = _loud.Length;
            float[] here = _loud[time % ring];
            for (int b = FirstBin; b <= LastBin; b++)
            {
                float v = here[b];
                if (v < Floor * Window / 4 || v < _widest[time % ring][b]) continue;
                bool highest = true;
                for (int t = Math.Max(0, time - Around); t <= time + Around && highest; t++)
                    if (t != time && _widest[t % ring][b] > v) highest = false;
                if (!highest) continue;

                // Between the bins, from the two neighbours.
                double l = Math.Log(here[b - 1] + 1e-9), c = Math.Log(v + 1e-9), r = Math.Log(here[b + 1] + 1e-9), bend = l - 2 * c + r;
                double hz = (b + (bend < 0 ? Math.Clamp(0.5 * (l - r) / bend, -0.5, 0.5) : 0)) * HzPerBin;
                int band = 0;
                while (band < Bands.Length - 2 && hz >= Bands[band + 1]) band++;
                _peaks.Add(new Peak(time, (ushort)(Math.Log2(hz / AudioSketch.LowestHz) * AudioSketch.UnitsPerOctave), v, band));
            }
        }

        /// <summary>
        /// The loudest few of each band within half a second either way: judged around the point itself, so it doesn't
        /// matter where the file starts, and per band, so an equaliser doesn't change which ones they are.
        /// </summary>
        private List<Peak> Strongest()
        {
            var kept = new List<Peak>();
            int reach = (int)(AudioSketch.FramesPerSecond / 2);
            for (int i = 0; i < _peaks.Count; i++)
            {
                var p = _peaks[i];
                int louder = 0;
                for (int j = i - 1; j >= 0 && p.Time - _peaks[j].Time <= reach; j--) if (_peaks[j].Band == p.Band && _peaks[j].Loud >= p.Loud) louder++;
                for (int j = i + 1; j < _peaks.Count && _peaks[j].Time - p.Time <= reach; j++) if (_peaks[j].Band == p.Band && _peaks[j].Loud > p.Loud) louder++;
                if (louder < PerSecondAndBand) kept.Add(p);
            }
            return kept;
        }

        private static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int size = 2; size <= n; size <<= 1)
            {
                int half = size / 2, step = n / size;
                for (int start = 0; start < n; start += size)
                    for (int k = 0; k < half; k++)
                    {
                        var turn = Turns[k * step];
                        int a = start + k, b = a + half;
                        double r = re[b] * turn.Real - im[b] * turn.Imaginary, m = re[b] * turn.Imaginary + im[b] * turn.Real;
                        re[b] = re[a] - r; im[b] = im[a] - m;
                        re[a] += r; im[a] += m;
                    }
            }
        }
    }
}
