using Smart_Tools.WPF.Models;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Reading the videos of a scan. Decoding one completely takes seconds to minutes and most videos of a library have no
    /// copy, so a fast scan first has a quick look at every file (the frames that are stored whole). Only
    /// those that have something in common with another file are then read in full. An exact scan reads them all.
    /// </summary>
    public sealed partial class SimilarManager
    {
        private const string KeysPart = "keys", SoundPart = "sound";

        /// <summary>
        /// Up to this many pixels x seconds (90 s of 1080p) a video is read in full at once. That finds more, and measured on a real
        /// library it took no longer than the quick look: getting a file off the disk is what costs. Decoding long 4K does cost more.
        /// </summary>
        private static double s_cheapRead = 1920.0 * 1080 * 90;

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
        /// With fewer different stored frames than one in so many seconds, two cuts of one video may not have any in common:
        /// such a file is read in full at once. (Sound used to fill that gap, at the price of reading whole files for it.)
        /// </summary>
        private const double SecondsPerQuickFrame = 4;

        /// <summary>
        /// On a hard disk a file up to this size is first read from start to end, one file at a time, so that ffmpeg finds it in
        /// memory. Four ffmpegs reading at once got 15 MB/s out of a disk that gives 110 to 165 this way. Of a larger one
        /// mostly a few frames are needed, and jumping to them is quicker.
        /// </summary>
        private const long MostReadAhead = 128L << 20;

        private static readonly SemaphoreSlim s_oneReader = new(1, 1);
        private volatile bool _hardDisk;

        private async Task ReadAheadAsync(FileInfo file, CancellationToken token)
        {
            if (!_hardDisk || file.Length > MostReadAhead) return;
            await s_oneReader.WaitAsync(token).ConfigureAwait(false);
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(4 << 20);
            try
            {
                await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, useAsync: true);
                while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) > 0) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ffmpeg says what is wrong with it
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
                s_oneReader.Release();
            }
        }

        /// <summary>The signatures of these videos, in <paramref name="sigs"/>. One without any partner only gets its length and size: there is nothing to compare it with.</summary>
        /// <param name="own">From this index on they are files of earlier scans: only read in full when one before it has something in common with them.</param>
        /// <returns>How many files needed no reading at all.</returns>
        private async Task<int> ReadVideosAsync(IReadOnlyList<FileInfo> files, int own, MediaSignature?[] sigs, SimilarFingerprintCache cache, ScanState state, int parallelism, CancellationToken token)
        {
            var quick = new MediaSignature?[files.Count];   // those that only had a quick look so far
            int cached = 0;
            await ForEachFileAsync(files, Enumerable.Range(0, files.Count).ToList(), state, parallelism, async (i, ct) =>
            {
                if (cache.TryGet(files[i]) is { } known && CacheUsable(known, MediaKind.Video))
                {
                    sigs[i] = known;
                    Interlocked.Increment(ref cached);
                    return;
                }
                if (_fastVideo)
                {
                    quick[i] = cache.TryGet(files[i], KeysPart);
                    if (quick[i] != null)
                    {
                        Interlocked.Increment(ref cached);
                        return;
                    }
                    await ReadAheadAsync(files[i], ct).ConfigureAwait(false);
                    quick[i] = await QuickLookAsync(files[i], cache, ct).ConfigureAwait(false);
                    if (quick[i] != null) return;
                }
                sigs[i] = await FullReadAsync(i, ct).ConfigureAwait(false);
                if (sigs[i] == null) Interlocked.Increment(ref state.Unreadable);
            }, token).ConfigureAwait(false);

            int looked = quick.Count(q => q != null), readInFull = 0;
            var fresh = Enumerable.Range(0, files.Count).ToList();   // what the files still waiting were not yet compared with
            for (bool first = true; quick.Any(q => q != null); first = false)
            {
                var wanted = await Task.Run(() => WithPartner(own, sigs, quick, first, fresh, token), token).ConfigureAwait(false);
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
                if (quick[i] is { } alone)
                    sigs[i] = new MediaSignature { Kind = MediaKind.Video, DurationSeconds = alone.DurationSeconds, Width = alone.Width, Height = alone.Height };
            Log.Info($"Videos: {cached} known, {looked} had a quick look, {readInFull} of them share something and were read in full");
            return cached;

            async Task<MediaSignature?> FullReadAsync(int i, CancellationToken ct)
            {
                await ReadAheadAsync(files[i], ct).ConfigureAwait(false);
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

        /// <summary>Null when the full read is as cheap (as for a long video, of which a fast scan only reads some frames), or when the file didn't give what is needed.</summary>
        private static async Task<MediaSignature?> QuickLookAsync(FileInfo file, SimilarFingerprintCache cache, CancellationToken token)
        {
            var probe = await ProbeAsync(file.FullName, video: true, token).ConfigureAwait(false);
            if (probe.Duration is <= 0 or > WholeReadSecondsFast || probe.Width * (double)probe.Height * probe.Duration <= s_cheapRead) return null;

            // Leaves out the frames in between; where the file has an index they are not even read from the disk.
            byte[] raw = await RunForBytesAsync(FfmpegExe,
            [
                "-threads", "1", "-discard:v", "nokey", "-skip_frame:v", "nokey", "-i", file.FullName, "-map", "0:v:0", "-an", "-sn", "-dn",
                "-vf", StoredFilter, "-fps_mode:v", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "-",
            ], token, DecodeTimeout).ConfigureAwait(false);
            if (await Task.Run(() => SimilarVideoEngine.FromLargeFrames(raw, token), token).ConfigureAwait(false) is not { } frames || Different(frames) * SecondsPerQuickFrame < probe.Duration) return null;
            var keys = WithFacts(frames, probe, 1, keyframes: true);
            cache.Put(file, keys, KeysPart);
            return keys;
        }

        /// <summary>For the clip search. From the cache if it is there; a silent video has an empty one.</summary>
        private async Task<MediaSignature> SoundOfVideoAsync(FileInfo file, SimilarFingerprintCache? cache, CancellationToken token)
        {
            if (cache?.TryGet(file, SoundPart) is { } known && CacheUsable(known, MediaKind.Audio)) return known;
            await ReadAheadAsync(file, token).ConfigureAwait(false);
            var sound = await AudioSignatureAsync(file.FullName, token).ConfigureAwait(false) ?? new MediaSignature { Kind = MediaKind.Audio, Sound = new AudioSketch() };
            cache?.Put(file, sound, SoundPart);
            return sound;
        }

        /// <summary>At most two a second of the frames that are stored whole.</summary>
        private static readonly string StoredFilter = $"select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.45)',{LargeGray}";

        private static int Different(MediaSignature s) => s.Frames.Where(h => h != MediaSignature.FlatFrame).Distinct().Count();

        /// <summary>Which of the files still waiting must be read in full: those with pictures of another file.</summary>
        /// <param name="first">The first time everything is looked up among everything, later the files just read among those still waiting.</param>
        /// <param name="fresh">Files whose frames were not looked up yet.</param>
        private static List<int> WithPartner(int own, MediaSignature?[] sigs, MediaSignature?[] quick, bool first, IReadOnlyList<int> fresh, CancellationToken token)
        {
            var wanted = new ConcurrentDictionary<int, bool>();
            void Want(int i) { if (quick[i] != null) wanted[i] = true; }

            var rows = quick.Select((q, i) => q ?? (first ? sigs[i] : null)).ToList();
            int[] different = rows.Select(r => r == null ? 0 : Different(r)).ToArray();
            foreach (var (from, to) in SimilarVideoIndex.Blocks(rows, own))
            {
                var asking = from >= own ? fresh.Where(i => i < own).ToList() : fresh;
                if (asking.Count == 0) continue;
                var index = new SimilarVideoIndex(rows.GetRange(from, to - from), quarters: false);
                Parallel.ForEach(Partitioner.Create(asking, EnumerablePartitionerOptions.NoBuffering),
                    new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
                {
                    if ((quick[i] ?? sigs[i]) is not { } s) return;
                    int mine = Different(s);
                    foreach (var (other, frames) in index.Shared(s, QuickTolerance))
                    {
                        int fewest = Math.Min(mine, different[from + other]);
                        if (from + other == i || frames < Math.Max(Math.Min(2, fewest), QuickShare * fewest)) continue;
                        Want(i);
                        Want(from + other);
                    }
                });
            }
            return wanted.Keys.Order().ToList();
        }
    }
}
