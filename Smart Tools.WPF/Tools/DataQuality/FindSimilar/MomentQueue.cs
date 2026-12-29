using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Two videos to line up, with their lengths in seconds.</summary>
    public sealed record MomentPair(string Left, string Right, double LeftSeconds, double RightSeconds);

    /// <summary><see cref="Read"/> is false when a file couldn't be read: that answer is not worth keeping.</summary>
    public readonly record struct MomentResult(bool Read, SharedMoment? Moment);

    /// <summary>
    /// The matching moments already worked out, kept between sessions. The key is a fingerprint of the two files
    /// (path, size and change date), so no paths are written down and a changed file is worked out again.
    /// </summary>
    public sealed class MomentStore
    {
        private const int MaxEntries = 5000;
        private readonly string _file;
        private readonly Dictionary<string, double[]> _items;

        /// <summary>
        /// What is stored for "nothing in common". It changes when the search learns to find more, so that older
        /// answers are looked up again. 3.11.22 and before stored an empty list: crops, logos and sound weren't tried yet.
        /// </summary>
        private static readonly double[] Nothing = { 2 };

        public MomentStore(string file)
        {
            _file = file;
            try
            {
                _items = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, double[]>>(ProtectedFile.ReadAllText(file)) ?? new() : new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _items = new();
            }
        }

        public bool TryGet(MomentPair pair, out SharedMoment? moment)
        {
            moment = null;
            foreach (bool swapped in new[] { false, true })
            {
                string? key = swapped ? Key(pair.Right, pair.Left) : Key(pair.Left, pair.Right);
                if (key == null || !_items.TryGetValue(key, out var v) || v == null || (v.Length != 2 && !v.SequenceEqual(Nothing))) continue;
                if (v.Length == 2) moment = swapped ? new SharedMoment(v[1], v[0]) : new SharedMoment(v[0], v[1]);
                return true;
            }
            return false;
        }

        public void Put(MomentPair pair, SharedMoment? moment)
        {
            if (Key(pair.Left, pair.Right) is not { } key) return;
            _items[key] = moment is { } m ? new[] { m.LeftSeconds, m.RightSeconds } : Nothing;
            while (_items.Count > MaxEntries) _items.Remove(_items.Keys.First());
            JsonSettings.SaveFile(_file, _items, new JsonSerializerOptions(), secret: true);
        }

        private static string? Key(string left, string right)
        {
            static string? Identity(string path)
            {
                var info = new FileInfo(path);
                return info.Exists ? $"{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : null;
            }
            try
            {
                string? a = Identity(left), b = Identity(right);
                return a == null || b == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(a + "\n" + b)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Works out matching moments one pair at a time, in the background. The pair someone is waiting for goes first.
    /// Use from one thread (the UI's): nothing here is locked.
    /// </summary>
    public sealed class MomentQueue
    {
        private sealed class Job
        {
            public required MomentPair Pair { get; init; }
            public CancellationTokenSource Cancel { get; } = new();
            public bool Requeue { get; set; }
            public double Done { get; set; }
            public Stopwatch Watch { get; } = Stopwatch.StartNew();
            public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly MomentStore _store;
        private readonly Func<MomentPair, IProgress<double>, CancellationToken, Task<MomentResult>> _compute;
        private readonly List<MomentPair> _pending = new();
        private readonly Dictionary<MomentPair, TaskCompletionSource<SharedMoment?>> _waiting = new();
        private readonly HashSet<MomentPair> _failed = new();   // unreadable: not tried again in the background
        private Job? _current;
        private bool _paused, _running, _held;
        private MomentPair? _latest;   // the pair asked for last

        public MomentQueue(MomentStore store, Func<MomentPair, IProgress<double>, CancellationToken, Task<MomentResult>> compute)
        {
            _store = store;
            _compute = compute;
        }

        /// <summary>Pairs still to do, counting the one being worked on.</summary>
        public int Left => _pending.Count + (_current == null ? 0 : 1);

        public double CurrentDone => _current?.Done ?? 0;

        /// <summary>The queue or its progress changed.</summary>
        public event Action? Changed;

        /// <summary>How far one pair is (0..1) and how long it has been running.</summary>
        public event Action<MomentPair, double, TimeSpan>? Progressed;

        /// <summary>Stores a moment already known (the clip search finds it while scanning).</summary>
        public void Remember(MomentPair pair, SharedMoment moment) => _store.Put(pair, moment);

        /// <summary>Replaces the background work with these pairs; those already known are skipped.</summary>
        public void SetPairs(IEnumerable<MomentPair> pairs)
        {
            var wanted = _waiting.Keys.Concat(pairs).Distinct()
                .Where(p => !_failed.Contains(p) && !_store.TryGet(p, out _)).ToList();
            if (_current != null && !wanted.Remove(_current.Pair))
            {
                _current.Requeue = false;
                _current.Cancel.Cancel();
            }
            _pending.Clear();
            _pending.AddRange(wanted);
            Pump();
            Changed?.Invoke();
        }

        /// <summary>The moment for one pair, from the store or computed ahead of everything else.</summary>
        public Task<SharedMoment?> RequestAsync(MomentPair pair, CancellationToken token)
        {
            if (_store.TryGet(pair, out var known)) return Task.FromResult(known);

            _failed.Remove(pair);   // asked for by hand: try again
            _latest = pair;
            if (!_waiting.TryGetValue(pair, out var waiter)) _waiting[pair] = waiter = new();
            if (_current?.Pair != pair)
            {
                _pending.Remove(pair);
                _pending.Insert(0, pair);
                if (_current != null)
                {
                    _current.Requeue = true;
                    _current.Cancel.Cancel();
                }
            }
            var result = waiter.Task.WaitAsync(token);
            Pump();
            return result;
        }

        /// <summary>
        /// While set, only the pair asked for last is read. Used while files are playing: more readers on the same
        /// disk made the players stall.
        /// </summary>
        public bool HoldBackground
        {
            set
            {
                if (_held == value) return;
                _held = value;
                if (!value) Pump();
                else if (_current != null && _current.Pair != _latest)
                {
                    _current.Requeue = true;
                    _current.Cancel.Cancel();
                }
            }
        }

        /// <summary>Stops reading files (before they are moved or deleted); <see cref="Resume"/> starts again.</summary>
        public async Task PauseAsync()
        {
            _paused = true;
            if (_current is not { } job) return;
            job.Requeue = true;
            job.Cancel.Cancel();
            await job.Finished.Task;
        }

        public void Resume()
        {
            _paused = false;
            Pump();
        }

        /// <summary>Drops all work; what is already stored stays.</summary>
        public void Stop()
        {
            _pending.Clear();
            foreach (var waiter in _waiting.Values) waiter.TrySetCanceled();
            _waiting.Clear();
            if (_current != null)
            {
                _current.Requeue = false;
                _current.Cancel.Cancel();
            }
            Changed?.Invoke();
        }

        private async void Pump()
        {
            if (_running) return;
            _running = true;
            while (!_paused && _pending.Count > 0 && (!_held || _pending[0] == _latest))
            {
                var pair = _pending[0];
                _pending.RemoveAt(0);
                if (_store.TryGet(pair, out var known))
                {
                    Complete(pair, known);
                    continue;
                }

                var job = _current = new Job { Pair = pair };
                Changed?.Invoke();
                try
                {
                    var progress = new Progress<double>(done =>
                    {
                        if (_current != job) return;   // a late report of a job that has ended
                        job.Done = done;
                        Progressed?.Invoke(pair, done, job.Watch.Elapsed);
                        Changed?.Invoke();
                    });
                    MomentResult result;
                    using (Log.Activity("matching-moments"))
                        result = await _compute(pair, progress, job.Cancel.Token);
                    job.Cancel.Token.ThrowIfCancellationRequested();
                    if (result.Read) _store.Put(pair, result.Moment);
                    else _failed.Add(pair);
                    Complete(pair, result.Moment);
                }
                catch (OperationCanceledException)
                {
                    if (job.Requeue && !_pending.Contains(pair)) _pending.Insert(Math.Min(1, _pending.Count), pair);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    _failed.Add(pair);
                    Complete(pair, null);
                }
                finally
                {
                    _current = null;
                    job.Cancel.Dispose();
                    job.Finished.TrySetResult();
                }
            }
            _running = false;
            Changed?.Invoke();
        }

        private void Complete(MomentPair pair, SharedMoment? moment)
        {
            if (_waiting.Remove(pair, out var waiter)) waiter.TrySetResult(moment);
        }
    }
}
