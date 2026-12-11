using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// How late the sound arrives, from taps made in time with a click once a second. Tapping along with a steady beat, a person lands
    /// on the beat instead of reacting to it, so what is left over is the delay of the output.
    /// </summary>
    public static class TapDelay
    {
        public const int Warmup = 4, Counted = 8;

        /// <summary>How far a tap was from its click, in seconds (-0.3 to 0.7: late is far likelier than early).</summary>
        public static double Offset(double playedSeconds)
        {
            double into = playedSeconds - Math.Floor(playedSeconds);
            return into >= 0.7 ? into - 1 : into;
        }

        /// <summary>The middle of the last taps and how far apart they were, in ms; null until there are enough.</summary>
        public static (double Ms, double Spread)? Result(IReadOnlyList<double> offsets)
        {
            if (offsets.Count < Warmup + Counted) return null;
            var last = offsets.Skip(offsets.Count - Counted).ToList();
            double middle = Median(last);
            return (middle * 1000, Median(last.Select(v => Math.Abs(v - middle)).ToList()) * 1000);
        }

        private static double Median(IReadOnlyList<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
        }
    }

    /// <summary>
    /// The test signals for the Audio Output Tester: pure maths, no audio API, so it compiles and is
    /// tested in a plain console project. The audio thread calls <see cref="Fill"/>; the UI thread calls
    /// <see cref="Configure"/> and reads the meters and the "what is playing now" properties.
    /// The output always starts and stops through a short fade, so switching a test never pops.
    /// </summary>
    public sealed class AudioSignalGenerator
    {
        public const double ChannelStepSeconds = 2.6;
        public const double BeepSeconds = 0.12;
        public const double AlternateSeconds = 3.0;
        public const double ClickPeriodSeconds = 1.0;
        public const double SweepLow = 20, SweepHigh = 20000;
        public const double PhaseToneHz = 300;
        public const double BlipSeconds = 0.03;
        private const double FadeSeconds = 0.03;

        private readonly int _rate;
        private readonly int _channels;
        private readonly Random _random = new(12345);
        private readonly float[] _peaks;
        private readonly float[] _localPeaks;
        private readonly PinkState[] _pink;

        private AudioTestConfig _config = AudioTestConfig.Default;
        private volatile bool _playing;
        private double _gain;
        private double _phase;
        private double _sweepTime;
        private long _frame;          // frames since the current test began
        private volatile int _activeChannel = -1;
        private volatile int _phaseState;   // 0 = in phase, 1 = out of phase
        private AudioTestKind _lastKind = AudioTestKind.Channels;
        private double _pan;
        private double _sweepHz;
        private long _total;         // frames ever written: the same count the sound card's position runs on
        private volatile AudioSide _side = AudioSide.Both;
        private volatile int _band = AudioTestConfig.FullRange;

        public AudioSignalGenerator(int sampleRate, int channels)
        {
            _rate = sampleRate;
            _channels = Math.Max(1, channels);
            _peaks = new float[_channels];
            _localPeaks = new float[_channels];
            _pink = new PinkState[_channels];
        }

        public int Channels => _channels;

        public int SampleRate => _rate;

        /// <summary>Where the sweep is right now, in Hz; 0 between two sweeps.</summary>
        public double SweepHz => Volatile.Read(ref _sweepHz);

        /// <summary>The channel being identified right now (Channels test), or -1.</summary>
        public int ActiveChannel => _activeChannel;

        /// <summary>0 = in phase, 1 = out of phase / the second click type (Phase test).</summary>
        public int PhaseState => _phaseState;

        /// <summary>Where the flying sound is right now: -1 = left, 1 = right.</summary>
        public double Pan => Volatile.Read(ref _pan);

        /// <summary>The side(s) the music is on right now (Music test).</summary>
        public AudioSide Side => _side;

        /// <summary>The range the tune is in right now, or <see cref="AudioTestConfig.FullRange"/>.</summary>
        public int Band => _band;

        public bool IsPlaying
        {
            get => _playing;
            set => _playing = value;
        }

        /// <summary>The newest settings; safe to call from any thread.</summary>
        public void Configure(AudioTestConfig config) => Volatile.Write(ref _config, config);

        /// <summary>The loudest sample on a channel since the last time this was asked; resets it.</summary>
        public float TakePeak(int channel)
        {
            if (channel < 0 || channel >= _channels) return 0;
            return Interlocked.Exchange(ref _peaks[channel], 0f);
        }

        // =================================================================
        //  The audio thread
        // =================================================================

        /// <summary>Fills <paramref name="buffer"/> with interleaved frames.</summary>
        public void Fill(Span<float> buffer)
        {
            var cfg = Volatile.Read(ref _config);
            if (cfg.Kind != _lastKind)
            {
                _lastKind = cfg.Kind;
                _frame = 0;
                _sweepTime = 0;
                _phase = 0;
            }

            double amp = LevelToAmplitude(cfg.LevelDb);
            double fadeStep = 1.0 / (FadeSeconds * _rate);
            int frames = buffer.Length / _channels;
            var localPeaks = _localPeaks;
            Array.Clear(localPeaks);

            for (int f = 0; f < frames; f++)
            {
                double target = _playing ? 1 : 0;
                _gain += Math.Clamp(target - _gain, -fadeStep, fadeStep);

                double time = _frame / (double)_rate;
                int o = f * _channels;
                for (int ch = 0; ch < _channels; ch++) buffer[o + ch] = 0;

                if (_gain > 0 || _playing)
                {
                    switch (cfg.Kind)
                    {
                        case AudioTestKind.Tone:
                            WriteTone(buffer, o, cfg, amp);
                            break;
                        case AudioTestKind.Sweep:
                            WriteSweep(buffer, o, cfg, amp);
                            break;
                        case AudioTestKind.Noise:
                            WriteNoise(buffer, o, cfg, amp);
                            break;
                        case AudioTestKind.Phase:
                            WritePhase(buffer, o, cfg, amp, time);
                            break;
                        case AudioTestKind.Music:
                            WriteMusic(buffer, o, cfg, amp, time);
                            break;
                        case AudioTestKind.Delay:
                            WriteDelay(buffer, o, cfg, amp, time);
                            break;
                        case AudioTestKind.Fly:
                            WriteFly(buffer, o, cfg, amp, time);
                            break;
                        default:
                            WriteChannels(buffer, o, cfg, amp, time);
                            break;
                    }
                }

                for (int ch = 0; ch < _channels; ch++)
                {
                    float v = (float)Math.Clamp(buffer[o + ch] * _gain, -1.0, 1.0);
                    buffer[o + ch] = v;
                    float a = Math.Abs(v);
                    if (a > localPeaks[ch]) localPeaks[ch] = a;
                }
                _frame++;
                _total++;
            }

            for (int ch = 0; ch < _channels; ch++)
                if (localPeaks[ch] > Volatile.Read(ref _peaks[ch])) Volatile.Write(ref _peaks[ch], localPeaks[ch]);

            if (!_playing && _gain <= 0)
            {
                _activeChannel = -1;
                _frame = 0;
            }
        }

        // =================================================================
        //  Signals
        // =================================================================

        private static bool On(AudioTestConfig cfg, int ch) => ch < 32 && (cfg.ChannelMask & (1u << ch)) != 0;

        private void WriteTone(Span<float> b, int o, AudioTestConfig cfg, double amp)
        {
            double s = Oscillator(cfg.Waveform, _phase) * amp;
            _phase += 2 * Math.PI * cfg.Frequency / _rate;
            if (_phase > 2 * Math.PI) _phase -= 2 * Math.PI;
            for (int ch = 0; ch < _channels; ch++) if (On(cfg, ch)) b[o + ch] = (float)s;
        }

        private void WriteSweep(Span<float> b, int o, AudioTestConfig cfg, double amp)
        {
            double length = Math.Max(2, cfg.SweepSeconds);
            double pause = 0.6;
            double t = _sweepTime;
            double s = 0;
            if (t < length)
            {
                double from = Math.Clamp(cfg.SweepFrom, SweepLow, SweepHigh), to = Math.Clamp(cfg.SweepTo, SweepLow, SweepHigh);
                double freq = from * Math.Pow(to / from, t / length);
                _phase += 2 * Math.PI * freq / _rate;
                if (_phase > 2 * Math.PI) _phase -= 2 * Math.PI;
                s = Oscillator(cfg.Waveform, _phase) * amp;
                Volatile.Write(ref _sweepHz, freq);
            }
            else Volatile.Write(ref _sweepHz, 0);
            _sweepTime += 1.0 / _rate;
            if (_sweepTime > length + pause) _sweepTime = 0;
            for (int ch = 0; ch < _channels; ch++) if (On(cfg, ch)) b[o + ch] = (float)s;
        }

        private void WriteNoise(Span<float> b, int o, AudioTestConfig cfg, double amp)
        {
            for (int ch = 0; ch < _channels; ch++)
            {
                if (!On(cfg, ch)) continue;
                double white = _random.NextDouble() * 2 - 1;
                double v = cfg.Noise == AudioNoiseColor.White ? white * WhiteScale : _pink[ch].Next(white) * PinkScale;
                b[o + ch] = (float)(v * amp);
            }
        }

        private void WriteChannels(Span<float> b, int o, AudioTestConfig cfg, double amp, double time)
        {
            // The channels that are switched on, in order. Each gets a step; channel N beeps N times.
            Span<int> order = stackalloc int[_channels];
            int n = 0;
            for (int ch = 0; ch < _channels; ch++) if (On(cfg, ch)) order[n++] = ch;
            if (n == 0) { _activeChannel = -1; return; }

            int step = (int)(time / ChannelStepSeconds) % n;
            double within = time - Math.Floor(time / ChannelStepSeconds) * ChannelStepSeconds;
            int ch0 = order[step];
            int beeps = ch0 + 1;
            _activeChannel = ch0;

            double slot = BeepSeconds * 2;
            int k = (int)(within / slot);
            double inSlot = within - k * slot;
            if (k >= beeps || inSlot >= BeepSeconds) return;

            double env = Math.Sin(Math.PI * inSlot / BeepSeconds);   // smooth in and out
            double phase = 2 * Math.PI * 1000 * (within);
            b[o + ch0] = (float)(Math.Sin(phase) * env * amp);
        }

        private void WritePhase(Span<float> b, int o, AudioTestConfig cfg, double amp, double time)
        {
            int state = cfg.Phase switch
            {
                AudioPhaseMode.InPhase => 0,
                AudioPhaseMode.OutOfPhase => 1,
                _ => (int)(time / AlternateSeconds) % 2,
            };

            if (cfg.Phase == AudioPhaseMode.Click)
            {
                // One click a second, alternating the two wirings; each click is a 1 ms half-sine pulse.
                long period = (long)(ClickPeriodSeconds * _rate);
                long index = _frame / period;
                long into = _frame % period;
                int clickState = (int)(index % 2);
                _phaseState = clickState;
                int pulse = Math.Max(1, _rate / 1000);
                if (into < pulse)
                {
                    double p = Math.Sin(Math.PI * into / pulse) * amp;
                    for (int ch = 0; ch < _channels; ch++)
                        if (On(cfg, ch)) b[o + ch] = (float)(clickState == 1 && ch % 2 == 1 ? -p : p);
                }
                return;
            }

            _phaseState = state;
            double s = Math.Sin(_phase) * amp;
            _phase += 2 * Math.PI * PhaseToneHz / _rate;
            if (_phase > 2 * Math.PI) _phase -= 2 * Math.PI;
            for (int ch = 0; ch < _channels; ch++)
                if (On(cfg, ch)) b[o + ch] = (float)(state == 1 && ch % 2 == 1 ? -s : s);
        }

        // =================================================================
        //  Left against right: these three use the first two channels only
        // =================================================================

        private void Stereo(Span<float> b, int o, AudioTestConfig cfg, double left, double right)
        {
            if (On(cfg, 0)) b[o] = (float)left;
            if (_channels > 1 && On(cfg, 1)) b[o + 1] = (float)right;
        }

        /// <summary>The chosen song at this moment (it repeats), or false when there is none for this sound card's rate.</summary>
        private bool SongFrame(AudioTestConfig cfg, out double left, out double right)
        {
            var song = cfg.Song;
            if (song == null || song.Frames == 0 || song.Rate != _rate) { left = right = 0; return false; }
            long i = _frame % song.Frames * 2;
            left = song.Samples[i] / 32768.0;
            right = song.Samples[i + 1] / 32768.0;
            return true;
        }

        private void WriteMusic(Span<float> b, int o, AudioTestConfig cfg, double amp, double time)
        {
            if (cfg.Song != null)
            {
                var own = cfg.MusicSide == AudioSide.Alternate
                    ? ((int)(time / AlternateSeconds) % 2 == 0 ? AudioSide.Left : AudioSide.Right)
                    : cfg.MusicSide;
                _side = own;
                _band = AudioTestConfig.FullRange;
                if (!SongFrame(cfg, out double l, out double r)) return;
                double mono = (l + r) / 2;
                // Both = the song as it is (stereo); one side = the whole song on that side
                Stereo(b, o, cfg, (own == AudioSide.Both ? l : own == AudioSide.Left ? mono : 0) * amp, (own == AudioSide.Both ? r : own == AudioSide.Right ? mono : 0) * amp);
                return;
            }
            var side = cfg.MusicSide == AudioSide.Alternate
                ? ((int)(time / AlternateSeconds) % 2 == 0 ? AudioSide.Left : AudioSide.Right)
                : cfg.MusicSide;
            _side = side;
            int band = cfg.MusicBand == AudioTestConfig.EachRange ? (int)(time / RangeSeconds) % BandCount : cfg.MusicBand;
            _band = band;
            // walking through the ranges, each one starts the tune again
            double v = Music(cfg.Waveform, cfg.MusicBand == AudioTestConfig.EachRange ? time % RangeSeconds : time, band) * amp;
            Stereo(b, o, cfg, side == AudioSide.Right ? 0 : v, side == AudioSide.Left ? 0 : v);
        }

        private void WriteDelay(Span<float> b, int o, AudioTestConfig cfg, double amp, double time)
        {
            if (cfg.DelayTap)
            {
                // one click a second, counted from the start of the stream so a tap can be set against it
                double click = Blip(_total % _rate / (double)_rate) * amp;
                Stereo(b, o, cfg, click, click);
                return;
            }
            double delay = Math.Clamp(cfg.DelayMs, 0, 500) / 1000.0;
            double t = time % (delay + 1.0);
            double early = Blip(t) * amp, late = Blip(t - delay) * amp;
            Stereo(b, o, cfg, cfg.DelayLeftLate ? late : early, cfg.DelayLeftLate ? early : late);
        }

        private static double Blip(double t) =>
            t < 0 || t >= BlipSeconds ? 0 : Math.Sin(2 * Math.PI * 1000 * t) * Math.Sin(Math.PI * t / BlipSeconds);

        private void WriteFly(Span<float> b, int o, AudioTestConfig cfg, double amp, double time)
        {
            double pan = cfg.FlyAuto ? Math.Sin(2 * Math.PI * time / Math.Max(1, cfg.FlySeconds)) : Math.Clamp(cfg.Balance, -1, 1);
            Volatile.Write(ref _pan, pan);
            double v = cfg.FlySound == AudioFlySound.Noise
                ? _pink[0].Next(_random.NextDouble() * 2 - 1) * PinkScale
                : cfg.Song != null ? (SongFrame(cfg, out double sl, out double sr) ? (sl + sr) / 2 : 0)
                : Music(cfg.Waveform, time, AudioTestConfig.FullRange);
            v *= amp;
            double angle = (pan + 1) * Math.PI / 4;   // equal power: as loud in the middle as at one end
            Stereo(b, o, cfg, v * Math.Cos(angle), v * Math.Sin(angle));
        }

        // =================================================================
        //  The tune: "Ode to Joy" (Beethoven, public domain), played by the app itself, so there is no recording to licence
        // =================================================================

        private const double BeatSeconds = 0.42;

        // semitones from middle C, beats
        private static readonly (int Note, double Beats)[] Melody =
        {
            (4, 1), (4, 1), (5, 1), (7, 1), (7, 1), (5, 1), (4, 1), (2, 1), (0, 1), (0, 1), (2, 1), (4, 1), (4, 1.5), (2, 0.5), (2, 2),
            (4, 1), (4, 1), (5, 1), (7, 1), (7, 1), (5, 1), (4, 1), (2, 1), (0, 1), (0, 1), (2, 1), (4, 1), (2, 1.5), (0, 0.5), (0, 2),
        };

        /// <summary>The ranges: the same tune an octave apart each, from deep bass to the top.</summary>
        public const int BandCount = 9;

        private const int FirstBandSemitones = -36;
        private const double MiddleC = 261.63;
        public const double RangeSeconds = 16 * BeatSeconds;   // one line of the tune

        /// <summary>The lowest and highest note of a range, in Hz.</summary>
        public static (double Low, double High) BandHz(int band)
        {
            double low = MiddleC * Math.Pow(2, (FirstBandSemitones + 12 * band) / 12.0);
            return (low, low * Math.Pow(2, 7 / 12.0));
        }

        private static double Music(AudioWaveform shape, double time, int band)
        {
            double beat = time / BeatSeconds % 32;
            double start = 0;
            foreach (var (note, beats) in Melody)
            {
                if (beat < start + beats)
                {
                    double into = (beat - start) * BeatSeconds, length = beats * BeatSeconds;
                    if (band >= 0) return Voice(shape, note, band, into, length) * 0.8;
                    double sum = 0;
                    for (int i = 0; i < BandCount; i++) sum += Voice(shape, note, i, into, length);
                    return sum * 0.13;   // all nine together
                }
                start += beats;
            }
            return 0;
        }

        /// <summary>One range's note. Above the middle ranges it is always a sine: the sharp shapes would fold back into false tones there.</summary>
        private static double Voice(AudioWaveform shape, int note, int band, double into, double length)
        {
            int semitone = note + FirstBandSemitones + 12 * band;
            return Note(semitone > 24 ? AudioWaveform.Sine : shape, semitone, into, length);
        }

        // One table of note frequencies: the full-range tune sums nine voices per sample, and a Math.Pow each made the audio thread spike.
        private const int HzTableLow = -60, HzTableHigh = 120;
        private static readonly double[] HzTable = Enumerable.Range(HzTableLow, HzTableHigh - HzTableLow + 1).Select(n => MiddleC * Math.Pow(2, n / 12.0)).ToArray();

        private static double SemitoneHz(int semitone) =>
            semitone >= HzTableLow && semitone <= HzTableHigh ? HzTable[semitone - HzTableLow] : MiddleC * Math.Pow(2, semitone / 12.0);

        private static double Note(AudioWaveform shape, int semitone, double into, double length)
        {
            double envelope = Math.Clamp(Math.Min(into / 0.01, (length - into) / 0.06), 0, 1);
            double cycles = SemitoneHz(semitone) * into;
            return Oscillator(shape, 2 * Math.PI * (cycles - Math.Floor(cycles))) * envelope;
        }

        // =================================================================
        //  Helpers
        // =================================================================

        public static double LevelToAmplitude(double db) => Math.Pow(10, Math.Clamp(db, -80, -3) / 20.0);

        private static double Oscillator(AudioWaveform shape, double phase)
        {
            double x = phase / (2 * Math.PI);          // 0..1
            return shape switch
            {
                AudioWaveform.Square => x < 0.5 ? 0.7 : -0.7,           // lower peak: a square is much louder than a sine
                AudioWaveform.Triangle => (x < 0.5 ? 4 * x - 1 : 3 - 4 * x),
                AudioWaveform.Saw => (2 * x - 1) * 0.8,
                _ => Math.Sin(phase),
            };
        }

        /// <summary>Scales so that the noise has about the loudness of a sine at the same level.</summary>
        public const double WhiteScale = 1.2247;
        public const double PinkScale = 3.67;

        /// <summary>Paul Kellet's refined pink-noise filter; one per channel so the channels are independent.</summary>
        private struct PinkState
        {
            private double _b0, _b1, _b2, _b3, _b4, _b5, _b6;

            public double Next(double white)
            {
                _b0 = 0.99886 * _b0 + white * 0.0555179;
                _b1 = 0.99332 * _b1 + white * 0.0750759;
                _b2 = 0.96900 * _b2 + white * 0.1538520;
                _b3 = 0.86650 * _b3 + white * 0.3104856;
                _b4 = 0.55000 * _b4 + white * 0.5329522;
                _b5 = -0.7616 * _b5 - white * 0.0168980;
                double pink = _b0 + _b1 + _b2 + _b3 + _b4 + _b5 + _b6 + white * 0.5362;
                _b6 = white * 0.115926;
                return pink * 0.11;
            }
        }
    }
}
