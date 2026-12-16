using MeltySynth;
using NAudio.Dsp;
using NAudio.Wave;
using Smart_Tools.WPF.Models;
using System.Collections.Concurrent;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Music Studio's sound: MeltySynth plays the SoundFont instruments and drums, decoded samples play themselves,
    /// and every channel goes through its own EQ, delay, reverb, volume and pan. Used live (through NAudio) and for export.
    /// </summary>
    public sealed class MusicStudioEngine : ISampleProvider
    {
        public const int Rate = 44100;
        private const int Block = 64;

        private static SoundFont? _font;
        private static readonly object FontGate = new();
        private static readonly ConcurrentDictionary<string, float[]?> Samples = new(StringComparer.OrdinalIgnoreCase);

        public static string FontPath => Path.Combine(AppContext.BaseDirectory, "Engines", "SoundFont", "GeneralUser-GS.sf2");

        private static SoundFont Font
        {
            get { lock (FontGate) return _font ??= new SoundFont(FontPath); }
        }

        /// <summary>A sample file as 44.1 kHz stereo, decoded once. Null when it cannot be read. Call off the UI thread.</summary>
        public static float[]? LoadSample(string path) => Samples.GetOrAdd(path, static p =>
        {
            try
            {
                using var reader = new AudioFileReader(p);
                ISampleProvider source = reader;
                if (source.WaveFormat.SampleRate != Rate) source = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(source, Rate);
                int channels = source.WaveFormat.Channels;
                var data = new List<float>();
                var buffer = new float[Rate * channels];
                int read;
                while ((read = source.Read(buffer)) > 0 && data.Count < Rate * 2 * 600)
                    for (int i = 0; i + channels <= read; i += channels)
                    {
                        data.Add(buffer[i]);
                        data.Add(buffer[i + (channels > 1 ? 1 : 0)]);
                    }
                return data.ToArray();
            }
            catch (Exception)
            {
                return null;   // unreadable or gone: the caller tells the user
            }
        });

        public static void ForgetSample(string path) => Samples.TryRemove(path, out _);

        private readonly record struct Event(int Tick, bool On, string Channel, int Key, int Velocity);

        private sealed class Strip
        {
            public StudioChannelKind Kind;
            public int Program = -1;
            public string SamplePath = "";
            public Synthesizer? Synth;
            public readonly List<(float[] Data, double Pos, double Step, float Gain)> Voices = new();
            public float Volume = 0.8f, Pan, Reverb, Delay;
            public bool Audible = true;
            public double Low = double.NaN, Mid, High;
            public BiQuadFilter[]? Eq;
            public float[]? DelayL, DelayR;
            public int DelayPos;
            public Freeverb? Verb;
        }

        /// <summary>A small Schroeder/Moorer reverb (the Freeverb layout), one per channel that uses it.</summary>
        private sealed class Freeverb
        {
            private static readonly int[] CombSizes = { 1116, 1188, 1277, 1356 };
            private static readonly int[] PassSizes = { 556, 441 };
            private readonly float[][] _comb = new float[8][];
            private readonly float[][] _pass = new float[4][];
            private readonly int[] _ci = new int[8], _pi = new int[4];
            private readonly float[] _store = new float[8];

            public Freeverb()
            {
                for (int i = 0; i < 8; i++) _comb[i] = new float[CombSizes[i % 4] + (i / 4) * 23];
                for (int i = 0; i < 4; i++) _pass[i] = new float[PassSizes[i % 2] + (i / 2) * 23];
            }

            public void Process(float input, out float left, out float right)
            {
                left = Side(input * 0.06f, 0);
                right = Side(input * 0.06f, 1);
            }

            private float Side(float input, int side)
            {
                float sum = 0;
                for (int k = side * 4; k < side * 4 + 4; k++)
                {
                    var buf = _comb[k];
                    float y = buf[_ci[k]];
                    _store[k] = y * 0.7f + _store[k] * 0.3f + 1e-20f;
                    buf[_ci[k]] = input + _store[k] * 0.84f;
                    if (++_ci[k] == buf.Length) _ci[k] = 0;
                    sum += y;
                }
                for (int k = side * 2; k < side * 2 + 2; k++)
                {
                    var buf = _pass[k];
                    float b = buf[_pi[k]];
                    buf[_pi[k]] = sum + b * 0.5f + 1e-20f;
                    if (++_pi[k] == buf.Length) _pi[k] = 0;
                    sum = b - sum;
                }
                return sum;
            }
        }

        private readonly object _gate = new();
        private readonly Dictionary<string, Strip> _strips = new();
        private Event[] _events = Array.Empty<Event>();
        private readonly List<(string Channel, int Key)> _sounding = new();
        private int _next, _length = StudioProject.Bar;
        private double _tick, _bpm = 120;
        private bool _playing, _loop = true;
        private readonly float[] _l = new float[Block], _r = new float[Block];

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

        public bool IsPlaying { get { lock (_gate) return _playing; } }
        public double Position { get { lock (_gate) return _tick; } }
        public int Length { get { lock (_gate) return _length; } }

        /// <summary>Takes the project's channels and what should play: one pattern (looped), or the song. Safe to call while playing.</summary>
        public void Load(StudioProject project, StudioPattern pattern, bool song)
        {
            var events = new List<Event>();
            int length = 0;
            void Add(StudioPattern p, int offset)
            {
                int end = p.Bars * StudioProject.Bar;
                foreach (var n in p.Notes)
                {
                    events.Add(new Event(offset + n.Start, true, n.Channel, n.Key, n.Velocity));
                    events.Add(new Event(offset + Math.Min(end, n.Start + n.Length), false, n.Channel, n.Key, 0));
                }
                length = Math.Max(length, offset + end);
            }
            if (song)
            {
                foreach (var clip in project.Clips)
                    if (project.Patterns.FirstOrDefault(x => x.Id == clip.Pattern) is { } p) Add(p, clip.Bar * StudioProject.Bar);
            }
            else Add(pattern, 0);
            var sorted = events.OrderBy(e => e.Tick).ThenBy(e => e.On).ToArray();

            lock (_gate)
            {
                SilenceScheduled();
                _events = sorted;
                _length = Math.Max(StudioProject.Bar, length);
                _loop = !song;
                if (_tick >= _length) _tick = 0;
                _next = FirstAt(_tick);
            }
            Mix(project);
        }

        /// <summary>Applies instruments, volumes, pans, mutes and effects. Cheap enough to call on every slider move.</summary>
        public void Mix(StudioProject project)
        {
            var font = project.Channels.Any(c => c.Kind != StudioChannelKind.Sample) ? Font : null;
            lock (_gate)
            {
                _bpm = project.Bpm;
                bool anySolo = project.Channels.Any(c => c.Solo);
                var keep = project.Channels.Select(c => c.Id).ToHashSet();
                foreach (string gone in _strips.Keys.Where(k => !keep.Contains(k)).ToList()) _strips.Remove(gone);
                foreach (var c in project.Channels)
                {
                    if (!_strips.TryGetValue(c.Id, out var s)) _strips[c.Id] = s = new Strip();
                    s.Kind = c.Kind;
                    s.SamplePath = c.SamplePath;
                    if (c.Kind == StudioChannelKind.Sample) s.Synth = null;
                    else
                    {
                        s.Synth ??= new Synthesizer(font!, new SynthesizerSettings(Rate) { EnableReverbAndChorus = false, BlockSize = Block });
                        if (s.Program != c.Program)
                        {
                            s.Program = c.Program;
                            if (c.Kind == StudioChannelKind.Instrument) s.Synth.ProcessMidiMessage(0, 0xC0, c.Program, 0);
                        }
                    }
                    s.Volume = (float)Math.Clamp(c.Volume, 0, 1.5);
                    s.Pan = (float)Math.Clamp(c.Pan, -1, 1);
                    s.Reverb = (float)Math.Clamp(c.Reverb, 0, 1);
                    s.Delay = (float)Math.Clamp(c.Delay, 0, 1);
                    s.Audible = !c.Mute && (!anySolo || c.Solo);
                    if (s.Low != c.EqLow || s.Mid != c.EqMid || s.High != c.EqHigh)
                    {
                        (s.Low, s.Mid, s.High) = (c.EqLow, c.EqMid, c.EqHigh);
                        s.Eq = c.EqLow == 0 && c.EqMid == 0 && c.EqHigh == 0 ? null : new[]
                        {
                            BiQuadFilter.LowShelf(Rate, 200, 1, (float)c.EqLow), BiQuadFilter.PeakingEQ(Rate, 1000, 0.8f, (float)c.EqMid), BiQuadFilter.HighShelf(Rate, 5000, 1, (float)c.EqHigh),
                            BiQuadFilter.LowShelf(Rate, 200, 1, (float)c.EqLow), BiQuadFilter.PeakingEQ(Rate, 1000, 0.8f, (float)c.EqMid), BiQuadFilter.HighShelf(Rate, 5000, 1, (float)c.EqHigh),
                        };
                    }
                    if (s.Delay > 0 && s.DelayL == null) { s.DelayL = new float[Rate * 4]; s.DelayR = new float[Rate * 4]; }
                    if (s.Reverb > 0) s.Verb ??= new Freeverb();
                }
            }
        }

        /// <summary>Changes the tempo without touching what is playing; the position is in ticks, so it carries on from the same spot.</summary>
        public void SetBpm(double bpm) { lock (_gate) _bpm = bpm; }

        public void Play(double fromTick)
        {
            lock (_gate)
            {
                SilenceScheduled();
                _tick = fromTick >= _length ? 0 : Math.Max(0, fromTick);
                _next = FirstAt(_tick);
                _playing = true;
            }
        }

        public void Stop(bool rewind)
        {
            lock (_gate)
            {
                _playing = false;
                SilenceScheduled();
                if (rewind) { _tick = 0; _next = 0; }
            }
        }

        public void NoteOn(string channel, int key, int velocity) { lock (_gate) Start(channel, key, velocity); }
        public void NoteOff(string channel, int key) { lock (_gate) Release(channel, key); }

        private void Start(string channel, int key, int velocity)
        {
            if (!_strips.TryGetValue(channel, out var s)) return;
            if (s.Kind == StudioChannelKind.Sample)
            {
                // Only what is already decoded: this can run on the audio thread.
                if (Samples.TryGetValue(s.SamplePath, out var data) && data is { Length: > 3 } && s.Voices.Count < 64)
                    s.Voices.Add((data, 0, Math.Pow(2, (key - 60) / 12.0), velocity / 127f));
            }
            else s.Synth?.NoteOn(s.Kind == StudioChannelKind.Drums ? 9 : 0, key, velocity);
        }

        private void Release(string channel, int key)
        {
            if (_strips.TryGetValue(channel, out var s)) s.Synth?.NoteOff(s.Kind == StudioChannelKind.Drums ? 9 : 0, key);
        }

        private void SilenceScheduled()
        {
            foreach (var (channel, key) in _sounding) Release(channel, key);
            _sounding.Clear();
        }

        private int FirstAt(double tick)
        {
            int i = 0;
            while (i < _events.Length && _events[i].Tick < tick) i++;
            return i;
        }

        private void Schedule(int frames)
        {
            if (!_playing) return;
            double until = _tick + frames * _bpm * StudioProject.Ppq / (60.0 * Rate);
            while (true)
            {
                double stop = Math.Min(until, _length);
                while (_next < _events.Length && _events[_next].Tick < stop)
                {
                    var e = _events[_next++];
                    if (e.On) { Start(e.Channel, e.Key, e.Velocity); _sounding.Add((e.Channel, e.Key)); }
                    else if (_sounding.Remove((e.Channel, e.Key))) Release(e.Channel, e.Key);
                }
                if (until < _length) { _tick = until; return; }
                SilenceScheduled();
                _next = 0;
                if (!_loop) { _playing = false; _tick = 0; return; }
                until -= _length;
                _tick = 0;
            }
        }

        public int Read(Span<float> buffer)
        {
            buffer.Clear();
            int frames = buffer.Length / 2;
            lock (_gate)
            {
                for (int at = 0; at < frames; at += Block)
                {
                    int n = Math.Min(Block, frames - at);
                    Schedule(n);
                    foreach (var s in _strips.Values) RenderStrip(s, buffer.Slice(at * 2, n * 2), n);
                }
            }
            for (int i = 0; i < buffer.Length; i++) buffer[i] = Math.Clamp(buffer[i], -1f, 1f);
            return buffer.Length;
        }

        private void RenderStrip(Strip s, Span<float> output, int n)
        {
            var l = _l.AsSpan(0, n);
            var r = _r.AsSpan(0, n);
            if (s.Synth != null) s.Synth.Render(l, r);
            else
            {
                l.Clear();
                r.Clear();
                for (int v = s.Voices.Count - 1; v >= 0; v--)
                {
                    var (data, pos, step, gain) = s.Voices[v];
                    int last = data.Length / 2 - 1;
                    for (int i = 0; i < n && pos < last; i++, pos += step)
                    {
                        int k = (int)pos;
                        float f = (float)(pos - k);
                        l[i] += (data[k * 2] * (1 - f) + data[k * 2 + 2] * f) * gain;
                        r[i] += (data[k * 2 + 1] * (1 - f) + data[k * 2 + 3] * f) * gain;
                    }
                    if (pos >= last) s.Voices.RemoveAt(v);
                    else s.Voices[v] = (data, pos, step, gain);
                }
            }

            float gainAll = s.Audible ? s.Volume * (s.Synth != null ? 2f : 1f) : 0;
            float gl = gainAll * Math.Min(1, 1 - s.Pan), gr = gainAll * Math.Min(1, 1 + s.Pan);
            int delay = Math.Clamp((int)(Rate * 60.0 / _bpm * 0.75), 1, Rate * 4 - 1);
            var eq = s.Eq;
            for (int i = 0; i < n; i++)
            {
                float a = l[i], b = r[i];
                if (eq != null)
                {
                    a = eq[2].Transform(eq[1].Transform(eq[0].Transform(a)));
                    b = eq[5].Transform(eq[4].Transform(eq[3].Transform(b)));
                }
                a *= gl;
                b *= gr;
                if (s.DelayL is { } dl)
                {
                    var dr = s.DelayR!;
                    int read = (s.DelayPos - delay + dl.Length) % dl.Length;
                    float ea = dl[read], eb = dr[read];
                    dl[s.DelayPos] = a * s.Delay + ea * 0.35f + 1e-20f;
                    dr[s.DelayPos] = b * s.Delay + eb * 0.35f + 1e-20f;
                    if (++s.DelayPos == dl.Length) s.DelayPos = 0;
                    a += ea;
                    b += eb;
                }
                if (s.Verb is { } verb)
                {
                    verb.Process((a + b) * s.Reverb, out float wa, out float wb);
                    a += wa;
                    b += wb;
                }
                output[i * 2] += a;
                output[i * 2 + 1] += b;
            }
        }

        /// <summary>Renders the song (or the given pattern when the song is empty) to a .wav or .mp3. Call off the UI thread.</summary>
        public static void Export(StudioProject project, StudioPattern pattern, string path)
        {
            foreach (var c in project.Channels.Where(c => c.Kind == StudioChannelKind.Sample && c.SamplePath.Length > 0)) LoadSample(c.SamplePath);
            var engine = new MusicStudioEngine();
            engine.Load(project, pattern, project.Clips.Count > 0);
            engine.Play(0);
            long frames = (long)(engine.Length * 60.0 * Rate / (project.Bpm * StudioProject.Ppq));
            long total = frames + Rate * 3;   // room for releases, delay and reverb to die away

            string temp = Path.Combine(Path.GetTempPath(), $"SmartTools-Studio-{Guid.NewGuid():N}.wav");
            try
            {
                using (var writer = new WaveFileWriter(temp, new WaveFormat(Rate, 16, 2)))
                {
                    var buffer = new float[Block * 2 * 16];
                    for (long done = 0; done < total;)
                    {
                        int want = (int)Math.Min(buffer.Length / 2, (done < frames ? frames : total) - done);
                        engine.Read(buffer.AsSpan(0, want * 2));
                        writer.WriteSamples(buffer, 0, want * 2);
                        done += want;
                        if (done == frames) engine.Stop(rewind: false);   // a looping pattern ends here
                    }
                }
                if (Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
                {
                    string mp3 = temp + ".mp3";
                    try
                    {
                        using (var reader = new WaveFileReader(temp)) MediaFoundationEncoder.EncodeToMp3(reader, mp3, 192000);
                        File.Move(mp3, path, overwrite: true);
                    }
                    finally { File.Delete(mp3); }
                }
                else File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
    }
}
