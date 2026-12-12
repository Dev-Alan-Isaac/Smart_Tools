using NAudio.Wave;
using Smart_Tools.WPF.Models;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Behind MicTestView: opens the microphone, measures the level, and optionally plays it back so
    /// you can hear it, through the equalizer. A short take can be kept in memory to play back or to
    /// analyse; nothing is ever written to disk. The view reads <see cref="Snapshot"/> on a timer.
    ///
    /// Threads: buffers arrive on NAudio's capture thread and update the numbers behind a lock.
    /// WaveInEvent is created on the UI thread, so <see cref="Stopped"/> comes back on it.
    /// </summary>
    public sealed partial class MicTestManager : IDisposable
    {
        public const int SampleRate = 44100;

        private static readonly WaveFormat Format = new(SampleRate, 16, 1);

        private readonly object _gate = new();

        private WaveInEvent? _waveIn;
        private BufferedWaveProvider? _hearBuffer;
        private WaveOutEvent? _hearOut;
        private volatile bool _hear;
        private volatile MicEqualizer? _hearEq;

        // The newest samples, for the live graphs.
        // Longer than one window, so the graphs can read a little behind the newest sample and advance evenly between the driver's buffers.
        private readonly float[] _recent = new float[MicAnalysis.FftSize * 4];
        private long _written;

        // The take being collected (record and play, noise, even out).
        private float[]? _take;
        private int _takeAt;

        private WaveOutEvent? _playOut;
        private RawSourceWaveStream? _playStream;

        private double _current;
        private double _peak;
        private double _quietest;
        private int _clipped;
        private int _buffers;
        private DateTime _startedAt;

        public bool IsRunning => _waveIn != null;

        /// <summary>The microphone stopped: null when you stopped it, else why (unplugged, taken by another app). UI thread.</summary>
        public event Action<string?>? Stopped;

        /// <summary>A take finished playing, or was stopped. UI thread.</summary>
        public event Action? PlaybackEnded;

        /// <summary>Opens the microphone. Throws (e.g. MmException) if it won't open; nothing is left running then.</summary>
        public void Start(MicRecorderDevice device, bool hearYourself)
        {
            if (_waveIn != null) throw new InvalidOperationException("Already running.");
            var waveIn = new WaveInEvent { DeviceNumber = device.Number, WaveFormat = Format, BufferMilliseconds = 30 };
            lock (_gate)
            {
                _current = _peak = 0;
                _quietest = 100;
                _clipped = _buffers = 0;
                _startedAt = DateTime.Now;
                Array.Clear(_recent);
                _written = 0;
                _take = null;
            }
            _hear = hearYourself;
            try
            {
                waveIn.DataAvailable += WaveIn_DataAvailable;
                waveIn.RecordingStopped += WaveIn_RecordingStopped;
                if (hearYourself) StartHearing();
                waveIn.StartRecording();
            }
            catch
            {
                waveIn.DataAvailable -= WaveIn_DataAvailable;
                waveIn.RecordingStopped -= WaveIn_RecordingStopped;
                waveIn.Dispose();
                StopHearing();
                throw;
            }
            _waveIn = waveIn;
        }

        /// <summary>Asks the driver to stop; <see cref="Stopped"/> follows.</summary>
        public void Stop()
        {
            try { _waveIn?.StopRecording(); }
            catch (NAudio.MmException) { /* already gone */ }
        }

        /// <summary>Forgets the loudest sound so far, so you can test again without stopping.</summary>
        public void ResetPeak()
        {
            lock (_gate)
            {
                _peak = 0;
                _quietest = 100;
                _clipped = 0;
                _buffers = 0;
                _startedAt = DateTime.Now;
            }
        }

        public MicTestSnapshot Snapshot()
        {
            lock (_gate)
            {
                // Until a few buffers have arrived there is no "quietest moment" to report.
                double quietest = _buffers < 5 ? 0 : _quietest;
                return new MicTestSnapshot(_current, _peak, quietest, _clipped,
                    _waveIn == null ? TimeSpan.Zero : DateTime.Now - _startedAt);
            }
        }

        public void SetHear(bool on)
        {
            _hear = on;
            if (!on) StopHearing();
            else if (_waveIn != null && _hearOut == null) StartHearing();
        }

        private void WaveIn_DataAvailable(object? sender, WaveInEventArgs e)
        {
            double percent = MicRecorderManager.PeakLevel(e.Buffer, e.BytesRecorded, Format.BitsPerSample);
            lock (_gate)
            {
                _current = percent;
                _buffers++;
                if (percent > _peak) _peak = percent;
                if (_buffers >= 5 && percent < _quietest) _quietest = percent;
                if (percent >= ClipPercent) _clipped++;
            }

            var samples = new float[e.BytesRecorded / 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            lock (_gate)
            {
                foreach (float s in samples)
                {
                    _recent[_written % _recent.Length] = s;
                    _written++;
                    if (_take != null && _takeAt < _take.Length) _take[_takeAt++] = s;
                }
            }

            // Not while a take is playing: the microphone would hear it and play it again.
            if (!_hear || _playOut != null) return;
            var eq = _hearEq;
            if (eq == null || eq.IsFlat)
                _hearBuffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);
            else
            {
                var bytes = ToPcm(samples, eq);
                _hearBuffer?.AddSamples(bytes, 0, bytes.Length);
            }
        }

        private static byte[] ToPcm(float[] samples, MicEqualizer? eq)
        {
            var bytes = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                float v = eq?.Run(samples[i]) ?? samples[i];
                short s = (short)Math.Clamp((int)(v * 32767), short.MinValue, short.MaxValue);
                bytes[i * 2] = (byte)s;
                bytes[i * 2 + 1] = (byte)(s >> 8);
            }
            return bytes;
        }

        /// <summary>The equalizer applied to what you hear; the numbers and graphs stay those of the microphone.</summary>
        public void SetEqualizer(IReadOnlyList<double> gainsDb) => _hearEq = new MicEqualizer(gainsDb, SampleRate);

        /// <summary>Copies the newest samples, oldest first.</summary>
        public void CopyRecent(float[] into) => CopyRecent(into, long.MaxValue);

        /// <summary>The window of samples that ends at sample number <paramref name="end"/> (or at the newest one).</summary>
        public void CopyRecent(float[] into, long end)
        {
            lock (_gate)
            {
                long from = Math.Min(end, _written) - into.Length;
                for (int i = 0; i < into.Length; i++)
                    into[i] = from + i < 0 ? 0 : _recent[(from + i) % _recent.Length];
            }
        }

        /// <summary>How many samples have arrived since the microphone started.</summary>
        public long Written
        {
            get { lock (_gate) return _written; }
        }

        // ---------------- A short take, kept in memory ----------------

        public void BeginTake(double seconds)
        {
            lock (_gate)
            {
                _take = new float[(int)(seconds * SampleRate)];
                _takeAt = 0;
            }
        }

        /// <summary>0 to 1 while a take is being collected, else null.</summary>
        public double? TakeProgress
        {
            get { lock (_gate) return _take == null ? null : _takeAt / (double)_take.Length; }
        }

        /// <summary>The finished take, once. Null until it is full.</summary>
        public float[]? CollectTake()
        {
            lock (_gate)
            {
                if (_take == null || _takeAt < _take.Length) return null;
                var done = _take;
                _take = null;
                return done;
            }
        }

        public void CancelTake()
        {
            lock (_gate) _take = null;
        }

        // ---------------- Playing a take back ----------------

        /// <summary>Seconds into the take being played; NaN when nothing is playing.</summary>
        public double PlaybackSeconds => _playStream is { } s ? s.Position / (double)Format.AverageBytesPerSecond : double.NaN;

        /// <summary>Plays a take, as recorded or through the equalizer. UI thread.</summary>
        public void Play(float[] samples, IReadOnlyList<double>? gainsDb)
        {
            StopPlayback();
            var eq = gainsDb == null ? null : new MicEqualizer(gainsDb, SampleRate);
            var stream = new RawSourceWaveStream(new MemoryStream(ToPcm(samples, eq)), Format);
            var output = new WaveOutEvent();
            try
            {
                output.Init(stream);
                output.PlaybackStopped += (_, _) =>
                {
                    if (!ReferenceEquals(_playOut, output)) return;
                    StopPlayback();
                    PlaybackEnded?.Invoke();
                };
                output.Play();
            }
            catch
            {
                output.Dispose();
                stream.Dispose();
                throw;
            }
            _playStream = stream;
            _playOut = output;
        }

        public void StopPlayback()
        {
            var output = _playOut;
            var stream = _playStream;
            _playOut = null;
            _playStream = null;
            output?.Dispose();
            stream?.Dispose();
        }

        private void WaveIn_RecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (sender is WaveInEvent waveIn)
            {
                waveIn.DataAvailable -= WaveIn_DataAvailable;
                waveIn.RecordingStopped -= WaveIn_RecordingStopped;
                waveIn.Dispose();
            }
            StopHearing();
            _waveIn = null;
            lock (_gate) _current = 0;
            Stopped?.Invoke(e.Exception?.Message);
        }

        private void StartHearing()
        {
            var buffer = new BufferedWaveProvider(Format, TimeSpan.FromSeconds(1)) { DiscardOnBufferOverflow = true };
            var output = new WaveOutEvent { BufferMilliseconds = 60 };
            output.Init(buffer);
            output.Play();
            _hearBuffer = buffer;
            _hearOut = output;
        }

        private void StopHearing()
        {
            var output = _hearOut;
            _hearOut = null;
            _hearBuffer = null;
            output?.Stop();
            output?.Dispose();
        }

        /// <summary>Closing the app or leaving the tool: stops at once and lets go of the microphone.</summary>
        public void Dispose()
        {
            StopPlayback();
            var waveIn = _waveIn;
            if (waveIn != null)
            {
                waveIn.DataAvailable -= WaveIn_DataAvailable;
                waveIn.RecordingStopped -= WaveIn_RecordingStopped;
                try { waveIn.StopRecording(); }
                catch (NAudio.MmException) { /* already gone */ }
                waveIn.Dispose();
                _waveIn = null;
            }
            StopHearing();
        }
    }
}
