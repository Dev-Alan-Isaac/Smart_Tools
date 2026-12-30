using Smart_Tools.WPF.Models;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Reading the videos of a scan. Decoding one completely takes seconds to minutes and most videos of a library have no
    /// copy, so a fast scan first has a quick look at every file (the frames that are stored whole, and the sound). Only
    /// those that have something in common with another file are then read in full. An exact scan reads them all.
    /// </summary>
    public sealed partial class SimilarManager
    {
        private const string KeysPart = "keys", SoundPart = "sound";

        /// <summary>Up to this many pixels x seconds (8 s of 1080p) a full read costs no more than the quick look.</summary>
        private static double s_cheapRead = 1920.0 * 1080 * 8;

        /// <summary>
        /// Differing bits (of 64) for two stored frames to count as the same picture here. Tighter than when videos are
        /// compared: with thousands of files chance alone would otherwise give every one a partner.
        /// </summary>
        private const int QuickTolerance = 8;

        /// <summary>
        /// Of the different frames of the video that has fewest, how many must be in the other one, and at least two. Parts of
        /// different photos agree by chance once in 26,000 times: among thousands of videos every one shares a frame with some other.
        /// </summary>
        private const double QuickShare = 0.34;

        /// <summary>
        /// What the quick look saw. No <see cref="Keys"/> = the file is to be read in full; <see cref="Whole"/> = that was
        /// so little work that it is done. <see cref="Sound"/> is empty for a silent video.
        /// </summary>
        private sealed record QuickLook(MediaSignature? Keys, AudioSketch Sound, MediaSignature? Whole = null);

        /// <summary>The signatures of these videos, in <paramref name="sigs"/>. One without any partner only gets its length and size: there is nothing to compare it with.</summary>
        /// <returns>How many files needed no reading at all.</returns>
        private async Task<int> ReadVideosAsync(IReadOnlyList<FileInfo> files, MediaSignature?[] sigs, SimilarFingerprintCache cache, ScanState state, int parallelism, CancellationToken token)
        {
            var quick = new QuickLook?[files.Count];
            var sounds = new AudioSketch?[files.Count];
            int cached = 0;
            await ForEachFileAsync(files, Enumerable.Range(0, files.Count).ToList(), state, parallelism, async (i, ct) =>
            {
                if (cache.TryGet(files[i]) is { } known && CacheUsable(known, MediaKind.Video))
                {
                    sigs[i] = known;
                    if (_fastVideo) sounds[i] = (await SoundOfVideoAsync(files[i], cache, null, ct).ConfigureAwait(false)).Sound;
                    Interlocked.Increment(ref cached);
                    return;
                }
                if (_fastVideo)
                {
                    bool read = false;
                    var look = await QuickLookAsync(files[i], cache, () => read = true, ct).ConfigureAwait(false);
                    sounds[i] = look.Sound;
                    if (look.Keys != null)
                    {
                        quick[i] = look;
                        if (!read) Interlocked.Increment(ref cached);
                        return;
                    }
                    if (look.Whole != null)
                    {
                        sigs[i] = look.Whole;
                        cache.Put(files[i], look.Whole);
                        return;
                    }
                }
                sigs[i] = await FullReadAsync(i, ct).ConfigureAwait(false);
                if (sigs[i] == null) Interlocked.Increment(ref state.Unreadable);
            }, token).ConfigureAwait(false);
            if (!_fastVideo) return cached;

            int looked = quick.Count(q => q != null), readInFull = 0;
            var fresh = Enumerable.Range(0, files.Count).ToList();   // what the files still waiting were not yet compared with
            for (bool first = true; ; first = false)
            {
                var wanted = await Task.Run(() => WithPartner(sigs, quick, first ? sounds : null, fresh, token), token).ConfigureAwait(false);
                if (wanted.Count == 0) break;
                readInFull += wanted.Count;
                state.Restart(SimilarScanPhase.Reading, wanted.Count);
                await ForEachFileAsync(files, wanted, state, parallelism, async (i, ct) =>
                {
                    sigs[i] = await FullReadAsync(i, ct).ConfigureAwait(false);
                    if (sigs[i] == null) Interlocked.Increment(ref state.Unreadable);
                }, token).ConfigureAwait(false);
                foreach (int i in wanted) quick[i] = null;
                fresh = wanted.Where(i => sigs[i] != null).ToList();
            }

            for (int i = 0; i < files.Count; i++)
                if (quick[i]?.Keys is { } alone)
                    sigs[i] = new MediaSignature { Kind = MediaKind.Video, DurationSeconds = alone.DurationSeconds, Width = alone.Width, Height = alone.Height };
            Log.Info($"Videos: {looked} had a quick look, {readInFull} of them share something and were read in full");
            return cached;

            async Task<MediaSignature?> FullReadAsync(int i, CancellationToken ct)
            {
                var sig = await _signer(files[i].FullName, MediaKind.Video, ct).ConfigureAwait(false);
                if (sig != null) cache.Put(files[i], sig);
                return sig;
            }
        }

        /// <summary>Does this for every file, some at a time. A file that can't be read, or hangs, is left out and the rest go on.</summary>
        private static Task ForEachFileAsync(IReadOnlyList<FileInfo> files, IReadOnlyList<int> which, ScanState state, int parallelism, Func<int, CancellationToken, Task> work, CancellationToken token) =>
            Parallel.ForEachAsync(which, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token }, async (i, ct) =>
            {
                string path = files[i].FullName;
                state.InFlight[i] = (path, state.Watch.ElapsedMilliseconds);
                try
                {
                    await work(i, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    Interlocked.Increment(ref state.Unreadable);
                    Log.Warn($"Fingerprint timed out, skipped: {path}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // Capped: a bad drive could fail thousands of files.
                    if (Interlocked.Increment(ref state.Unreadable) < 50) Log.Info($"Fingerprint failed, skipped: {path} ({ex.GetType().Name}: {ex.Message})");
                }
                finally
                {
                    state.InFlight.TryRemove(i, out _);
                }
                Interlocked.Increment(ref state.Processed);
                state.Report(path);
            });

        /// <summary>Without frames when the full read is as cheap (as for a long video, of which a fast scan only reads some frames), or when the file didn't give what is needed.</summary>
        private async Task<QuickLook> QuickLookAsync(FileInfo file, SimilarFingerprintCache cache, Action onRead, CancellationToken token)
        {
            var keys = cache.TryGet(file, KeysPart);
            if (keys == null)
            {
                onRead();
                var probe = await ProbeAsync(file.FullName, video: true, token).ConfigureAwait(false);
                if (probe.Duration <= 0) return new QuickLook(null, new AudioSketch());
                if (probe.Duration <= WholeReadSecondsFast)
                {
                    bool whole = probe.Width * (double)probe.Height * probe.Duration <= s_cheapRead;
                    var (raw, heard) = await FramesAndSoundAsync(file.FullName, whole ? WholeFilter(probe.Duration) : StoredFilter, storedOnly: !whole, token).ConfigureAwait(false);
                    if (heard != null) cache.Put(file, heard, SoundPart);
                    if (whole)
                    {
                        var signature = await WholeSignatureAsync(raw, probe, token).ConfigureAwait(false);
                        return new QuickLook(null, (await SoundOfVideoAsync(file, cache, onRead, token).ConfigureAwait(false)).Sound!, signature);
                    }
                    if (await Task.Run(() => SimilarVideoEngine.FromLargeFrames(raw, token), token).ConfigureAwait(false) is { } frames)
                    {
                        keys = WithFacts(frames, probe, 1, keyframes: true);
                        cache.Put(file, keys, KeysPart);
                    }
                }
            }
            return new QuickLook(keys, (await SoundOfVideoAsync(file, cache, onRead, token).ConfigureAwait(false)).Sound!);
        }

        /// <summary>From the cache if it is there. A silent video has an empty one.</summary>
        private async Task<MediaSignature> SoundOfVideoAsync(FileInfo file, SimilarFingerprintCache? cache, Action? onRead, CancellationToken token)
        {
            if (cache?.TryGet(file, SoundPart) is { } known && CacheUsable(known, MediaKind.Audio)) return known;
            onRead?.Invoke();
            var sound = await AudioSignatureAsync(file.FullName, token).ConfigureAwait(false) ?? new MediaSignature { Kind = MediaKind.Audio, Sound = new AudioSketch() };
            cache?.Put(file, sound, SoundPart);
            return sound;
        }

        /// <summary>At most two a second of the frames that are stored whole.</summary>
        private static readonly string StoredFilter = $"select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.45)',{LargeGray}";

        /// <summary>
        /// The pictures <paramref name="filter"/> gives and the sound, from one run of ffmpeg: starting it takes longer than
        /// either read. The sound is null when nothing came, so that it is tried on its own.
        /// </summary>
        /// <param name="storedOnly">Leaves out the frames in between; where the file has an index they are not even read from the disk.</param>
        private static async Task<(byte[] Frames, MediaSignature? Sound)> FramesAndSoundAsync(string path, string filter, bool storedOnly, CancellationToken token)
        {
            string[] only = storedOnly ? ["-threads", "1", "-discard:v", "nokey", "-skip_frame:v", "nokey"] : ["-threads", "2"];
            byte[] avi = await RunForBytesAsync(FfmpegExe,
            [
                .. only, "-i", path, "-map", "0:v:0", "-map", "0:a:0?",
                "-vf", filter, "-fps_mode:v", "passthrough", "-c:v", "rawvideo", "-pix_fmt", "gray",
                "-c:a", "pcm_s16le", "-ac", "1", "-ar", AudioSketch.SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "avi", "-",
            ], token, DecodeTimeout).ConfigureAwait(false);

            return await Task.Run(() =>
            {
                using var frames = new MemoryStream();
                var sketcher = new AudioSketcher();
                foreach (var (sound, from, count) in AviParts.Of(avi))
                    if (sound) sketcher.Add(avi.AsSpan(from, count));
                    else frames.Write(avi, from, count);
                return (frames.ToArray(), sketcher.Finish() is { } heard ? new MediaSignature { Kind = MediaKind.Audio, DurationSeconds = heard.Seconds, Sound = heard } : null);
            }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Which of the files still waiting must be read in full: those with pictures or the sound of another file, and,
        /// the first time, those without sound, as a few stored frames alone can miss a copy that was cut and saved again.
        /// </summary>
        /// <param name="sounds">Of every file, also those read in full already; null after the first time.</param>
        /// <param name="fresh">Files whose frames were not looked up yet.</param>
        private static List<int> WithPartner(MediaSignature?[] sigs, QuickLook?[] quick, AudioSketch?[]? sounds, IReadOnlyList<int> fresh, CancellationToken token)
        {
            var wanted = new ConcurrentDictionary<int, bool>();
            void Want(int i) { if (quick[i] != null) wanted[i] = true; }
            int silent = 0, heard = 0;

            if (sounds != null)
            {
                for (int i = 0; i < quick.Length; i++)
                    if (quick[i] is { Sound.Times.Length: 0 }) Want(i);
                silent = wanted.Count;
                foreach (var m in AudioMatcher.Find(sounds, ClipSearch.MinSoundCoverage * 100, null, token, alsoOtherSpeeds: false))
                {
                    Want(m.A);
                    Want(m.B);
                }
                heard = wanted.Count - silent;
            }

            // At first everything is looked up among everything, later the files just read among those still waiting.
            var rows = quick.Select((q, i) => q?.Keys ?? (sounds != null ? sigs[i] : null)).ToList();
            static int Different(MediaSignature s) => s.Frames.Where(h => h != MediaSignature.FlatFrame).Distinct().Count();
            int[] different = rows.Select(r => r == null ? 0 : Different(r)).ToArray();
            foreach (var (from, to) in SimilarVideoIndex.Blocks(rows))
            {
                var index = new SimilarVideoIndex(rows.GetRange(from, to - from), quarters: false);
                Parallel.ForEach(Partitioner.Create(fresh, EnumerablePartitionerOptions.NoBuffering),
                    new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
                {
                    if ((quick[i]?.Keys ?? sigs[i]) is not { } s) return;
                    int own = Different(s);
                    foreach (var (other, frames) in index.Shared(s, QuickTolerance))
                    {
                        int fewest = Math.Min(own, different[from + other]);
                        if (from + other == i || frames < Math.Max(Math.Min(2, fewest), QuickShare * fewest)) continue;
                        Want(i);
                        Want(from + other);
                    }
                });
            }
            Log.Info($"Videos to read in full: {silent} silent, {heard} by sound, {wanted.Count - silent - heard} by picture");
            return wanted.Keys.Order().ToList();
        }
    }
}
