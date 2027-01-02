using Smart_Tools.WPF.Models;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The second look at videos. The scan's sparse frames only suggest that two of them share something and where;
    /// a few frames of both are then read at those very moments and compared by their features, which survive a crop,
    /// a logo, a frame around the picture or another speed.
    /// </summary>
    public sealed partial class SimilarManager
    {
        private const int LooksPerVideo = 8;                 // moments of the shorter video that are looked at
        private const int FramesPerLook = 3;                 // of the longer one, half a second apart: the suggested time is not exact
        private const int LookSide = 480;
        private const int MinSameFeatures = 18;              // features that fit one placement of the picture
        private const int MinTellingLooks = 4;
        private const int DifferentPicture = 10;             // differing bits (of 64)
        private const int SecondLooksPerFile = 6;

        /// <summary>Frames read at chosen moments: all of them as a row of frame hashes, and the features of each when asked for.</summary>
        private sealed record Look(MediaSignature Row, Func<int, MediaSignature> Features);

        /// <summary><see cref="Read"/> is false when a file couldn't be read: that answer is not worth keeping.</summary>
        private readonly record struct LookAnswer(bool Read, LookResult? Found);

        /// <summary>
        /// Pairs whose frames hint at each other without reaching the threshold. Those that hold up in the pictures are
        /// returned as matches.
        /// </summary>
        private static async Task<List<SimilarEdge>> SecondLookAsync(IReadOnlyList<FileInfo> files, MediaSignature?[] sigs, IReadOnlyList<(int A, int B)> hints,
            double threshold, LookStore known, int parallelism, Action<int, int, string> onProgress, CancellationToken token)
        {
            var suggested = new ConcurrentBag<(int Short, int Long, List<TimeLine> Lines)>();
            await Task.Run(() => Parallel.ForEach(hints, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, pair =>
            {
                var (s, l) = sigs[pair.A]!.DurationSeconds <= sigs[pair.B]!.DurationSeconds ? pair : (pair.B, pair.A);
                if (SimilarMatcher.Placements(sigs[s]!, sigs[l]!, token: token) is { } lines) suggested.Add((s, l, lines));
            }), token).ConfigureAwait(false);

            // The likeliest first, and only a few per file: studio logos and test cards hint at half a library.
            var tries = new Dictionary<int, int>();
            var chosen = new List<(int Short, int Long, List<TimeLine> Lines)>();
            foreach (var s in suggested.OrderByDescending(s => s.Lines.Sum(l => l.Matches)).ThenBy(s => s.Short).ThenBy(s => s.Long))
            {
                if (tries.GetValueOrDefault(s.Short) >= SecondLooksPerFile) continue;
                tries[s.Short] = tries.GetValueOrDefault(s.Short) + 1;
                chosen.Add(s);
            }

            var edges = new ConcurrentBag<SimilarEdge>();
            int done = 0, read = 0;
            // All looks of one shorter video together: its frames are read once and let go after.
            await Parallel.ForEachAsync(chosen.GroupBy(s => s.Short), new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token }, async (group, ct) =>
            {
                double seconds = sigs[group.Key]!.DurationSeconds;
                Look? mine = null;
                foreach (var s in group)
                {
                    string key = LookStore.Key(files[s.Short], files[s.Long], s.Lines);
                    if (!known.TryGet(key, out var result))
                    {
                        Interlocked.Increment(ref read);
                        mine ??= await LookAsync(files[s.Short].FullName, seconds, LookTimes(seconds), 1, ct).ConfigureAwait(false);
                        var answer = await CompareLooksAsync(mine, seconds, files[s.Long].FullName, sigs[s.Long]!.DurationSeconds, s.Lines, ct).ConfigureAwait(false);
                        if (answer.Read) known.Put(key, answer.Found);
                        result = answer.Found;
                    }
                    if (result is { } r && r.Similarity >= threshold)
                    {
                        // Here and not in the look itself: answers of earlier scans are kept with the tag they got then.
                        var tags = r.Tags;
                        if (tags.HasFlag(SimilarTag.OtherSpeed) && !LineFit.IsOtherSpeed(s.Lines[0], seconds, sigs[s.Long]!.DurationSeconds, Math.Max(sigs[s.Short]!.StepSeconds, sigs[s.Long]!.StepSeconds)))
                            tags = tags & ~SimilarTag.OtherSpeed | SimilarTag.Trimmed | SimilarTag.LooseTiming;
                        edges.Add(new SimilarEdge(Math.Min(s.Short, s.Long), Math.Max(s.Short, s.Long), r.Similarity, tags));
                    }
                    onProgress(Interlocked.Increment(ref done), chosen.Count, files[s.Long].FullName);
                }
            }).ConfigureAwait(false);
            Log.Info($"Second look at videos: {hints.Count} hints, {chosen.Count} worth a look ({read} new), {edges.Count} confirmed");
            return edges.ToList();
        }

        private static double[] LookTimes(double seconds) => Enumerable.Range(0, LooksPerVideo).Select(i => seconds * (i + 0.5) / LooksPerVideo).ToArray();

        /// <summary>Checks a suggested placement: the frames at evenly spread moments of the shorter video against those the longer one has at the matching times.</summary>
        private static async Task<LookAnswer> CompareLooksAsync(Look? mine, double seconds, string longer, double longerSeconds, IReadOnlyList<TimeLine> lines, CancellationToken token)
        {
            if (mine == null) return default;
            // Frames that all look alike (a fixed camera, a slide) would agree at any time: they prove nothing.
            var telling = Enumerable.Range(0, mine.Row.Frames.Length).Where(i => mine.Row.Frames[i] != MediaSignature.FlatFrame).ToList();
            var different = new List<ulong>();
            foreach (int i in telling)
                if (different.All(h => System.Numerics.BitOperations.PopCount(h ^ mine.Row.Frames[i]) > DifferentPicture)) different.Add(mine.Row.Frames[i]);
            if (different.Count < MinTellingLooks) return new(true, null);

            var times = LookTimes(seconds);
            TimeLine LineAt(double t) => lines.MinBy(l => t < l.From ? l.From - t : t > l.To ? t - l.To : 0)!;

            // Every other moment first: when none of those agree the rest need not be read.
            // The hashes see most copies. The features see through any crop too, but cost far more, so they are only asked
            // about moments the hashes don't settle.
            var moments = new List<(int Moment, int[] Rows, Func<(bool Same, bool Flipped)> Features)>();
            foreach (int half in new[] { 0, 1 })
            {
                int[] some = telling.Where((_, n) => n % 2 == half).ToArray();
                var theirs = await LookAsync(longer, longerSeconds, some.Select(i => LineAt(times[i]).At(times[i])).ToArray(), FramesPerLook, token).ConfigureAwait(false);
                if (theirs == null) return default;
                bool any = await Task.Run(() =>
                {
                    AddMoments(mine, theirs, some, moments);
                    return moments.Any(m => m.Rows.Length > 0) || moments.Any(m => m.Features().Same);
                }, token).ConfigureAwait(false);
                if (!any) return new(true, null);
            }

            return await Task.Run(() =>
            {
                // The hashes count in one way of comparing only (as it is, mirrored, cropped...), the one that fits most moments.
                int row = moments.SelectMany(m => m.Rows).GroupBy(r => r).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(-1);
                var byHash = moments.Where(m => m.Rows.Contains(row)).ToList();
                var byFeatures = moments.Except(byHash).Select(m => m.Features()).Where(f => f.Same).ToList();
                int same = byHash.Count + byFeatures.Count;
                // Whether a crop is also mirrored only the features tell.
                bool hashFlipped = row == 1 || row > 1 && byHash.Select(m => m.Features()).FirstOrDefault(f => f.Same).Flipped;
                int flipped = (hashFlipped ? byHash.Count : 0) + byFeatures.Count(f => f.Flipped);

                var tags = flipped * 2 > same ? SimilarTag.Flipped : SimilarTag.None;
                if (Math.Abs(lines[0].Speed - 1) > 0.01) tags |= SimilarTag.OtherSpeed;
                else if (lines.Count > 1 || seconds < longerSeconds / 1.1) tags |= SimilarTag.Trimmed;
                else if (tags == SimilarTag.None) tags = SimilarTag.Cropped;
                return new LookAnswer(true, new LookResult((double)same / telling.Count, tags));
            }, token).ConfigureAwait(false);

            static void AddMoments(Look mine, Look theirs, int[] some, List<(int, int[], Func<(bool, bool)>)> moments)
            {
                var rows = SimilarVideoEngine.MomentRows(mine.Row, theirs.Row);
                for (int n = 0; n < some.Length; n++)
                {
                    int i = some[n];
                    int[] around = Enumerable.Range(n * FramesPerLook, FramesPerLook).ToArray();
                    int[] agreeing = Enumerable.Range(0, rows.Count).Where(r => rows[r].Left.Length > 0 && rows[r].Right.Length > 0 && around.Any(j => SharedMoment.Agreement(rows[r], i, j) > 0)).ToArray();
                    var features = new Lazy<(bool, bool)>(() =>
                    {
                        foreach (int j in around)
                            if (SimilarImageEngine.OrbInliers(mine.Features(i), theirs.Features(j), out bool flipped) >= MinSameFeatures) return (true, flipped);
                        return (false, false);
                    });
                    moments.Add((i, agreeing, () => features.Value));
                }
            }
        }

        /// <summary>A look takes a second or a few. It used to wait four minutes for a run that hung, in every scan again.</summary>
        private static readonly TimeSpan LookLimit = TimeSpan.FromSeconds(30);

        /// <summary>One or more frames around each of these times, described by their features. Null when the file didn't give any.</summary>
        private static async Task<Look?> LookAsync(string path, double seconds, double[] times, int frames, CancellationToken token)
        {
            string side = LookSide.ToString(CultureInfo.InvariantCulture);
            // The last frame is repeated when the file ends early, so every moment gives the same number.
            string picture = string.Create(CultureInfo.InvariantCulture, $"fps=2:start_time=0,scale={side}:{side}:force_original_aspect_ratio=decrease:flags=area,pad={side}:{side}:-1:-1,format=gray,tpad=stop={frames}:stop_mode=clone,trim=end_frame={frames},setpts=PTS-STARTPTS");
            string[] Input(double time) =>
            [
                "-ss", Math.Clamp(time - (frames - 1) * 0.25, 0, Math.Max(0, seconds - 0.5 * frames)).ToString("0.###", CultureInfo.InvariantCulture),
                "-t", (0.5 * frames + 0.6).ToString(CultureInfo.InvariantCulture), "-i", path,
            ];
            var args = new List<string> { "-threads", "1" };
            var filter = new System.Text.StringBuilder();
            for (int i = 0; i < times.Length; i++)
            {
                args.AddRange(Input(times[i]));
                filter.Append(CultureInfo.InvariantCulture, $"[{i}:v:0]{picture}[a{i}];");
            }
            for (int i = 0; i < times.Length; i++) filter.Append($"[a{i}]");
            filter.Append(CultureInfo.InvariantCulture, $"concat=n={times.Length}:v=1:a=0[o]");
            args.AddRange(["-filter_complex", filter.ToString(), "-map", "[o]", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "-"]);

            byte[] raw = await RunForBytesAsync(FfmpegExe, args, token, LookLimit).ConfigureAwait(false);
            const int bytes = LookSide * LookSide;
            if (raw.Length != times.Length * frames * bytes)
            {
                // With some files ffmpeg waits for ever when it has them open several times. One moment at a time works. A moment
                // that gives nothing (the pictures end before the sound) stays black, which never counts as alike.
                raw = new byte[times.Length * frames * bytes];
                bool any = false;
                for (int i = 0; i < times.Length; i++)
                {
                    byte[] one = await RunForBytesAsync(FfmpegExe, ["-threads", "1", .. Input(times[i]), "-map", "0:v:0", "-vf", picture, "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "-"], token, LookLimit).ConfigureAwait(false);
                    if (one.Length != frames * bytes) continue;
                    one.CopyTo(raw, i * frames * bytes);
                    any = true;
                }
                if (!any) return null;
            }
            return await Task.Run(() =>
            {
                var row = SimilarVideoEngine.FromLargeFrames(raw, token, LookSide);
                if (row == null) return null;
                var features = new Lazy<MediaSignature>[times.Length * frames];
                for (int i = 0; i < features.Length; i++)
                {
                    int at = i * bytes;
                    features[i] = new(() => SimilarImageEngine.FeaturesOf(raw.AsSpan(at, bytes), LookSide, LookSide));
                }
                return new Look(row, i => features[i].Value);
            }, token).ConfigureAwait(false);
        }

        // =================================================================
        //  Clips
        // =================================================================

        /// <summary>A video read frame by frame at known times.</summary>
        private sealed record Reel(MediaSignature Frames, double[] Times);

        [GeneratedRegex(@"pts_time:\s*(-?[\d.]+)")]
        private static partial Regex ShownTime();

        /// <summary>Only the frames that are stored whole, with their times: reading them costs a small part of playing the file.</summary>
        private static async Task<Reel?> KeyframesAsync(string path, CancellationToken token)
        {
            string size = SimilarVideoEngine.LargeFrameSide.ToString(CultureInfo.InvariantCulture);
            var times = new List<double>();
            byte[] raw = await RunForBytesAsync(FfmpegExe,
            [
                "-hide_banner", "-threads", "2", "-skip_frame", "nokey", "-i", path, "-an", "-sn", "-dn",
                "-t", ClipMaxSeconds.ToString(CultureInfo.InvariantCulture),
                // In some files every frame is stored whole: two a second are enough.
                "-vf", $"select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.45)',scale={size}:{size}:flags=area,format=gray,showinfo",
                "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "-",
            ], token, LongDecodeLimit, onErrorLine: line =>
            {
                if (ShownTime().Match(line) is { Success: true } m) times.Add(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }).ConfigureAwait(false);
            var frames = await Task.Run(() => SimilarVideoEngine.FromLargeFrames(raw, token), token).ConfigureAwait(false);
            if (frames == null || frames.Frames.Length != times.Count) return null;
            return new Reel(frames, times.ToArray());
        }

        /// <summary>A short video, several frames a second.</summary>
        private static async Task<Reel?> ClipReelAsync(string path, double seconds, CancellationToken token)
        {
            double rate = Math.Clamp(ClipMostFrames / Math.Max(1, seconds), 0.5, ClipFramesPerSecond);
            var frames = await MomentFramesAsync(path, rate, seconds, null, token).ConfigureAwait(false);
            return frames == null ? null : new Reel(frames, Enumerable.Range(0, frames.Frames.Length).Select(i => (i + 0.5) / rate).ToArray());
        }

        /// <summary>Clips whose sound was not found in any longer video, looked for by picture. A clip is reported in the video it fits best.</summary>
        private static async Task<List<(int Long, ClipHit Hit)>> ClipsByPictureAsync(IReadOnlyList<FileInfo> files, MediaSignature?[] sigs, IReadOnlyList<int> clips, IReadOnlyList<int> longs,
            LookStore known, int parallelism, Action<int, int, string> onProgress, CancellationToken token)
        {
            double Seconds(int i) => sigs[i]!.DurationSeconds;
            clips = clips.Where(c => longs.Any(l => ClipSearch.IsClipLength(Seconds(c), Seconds(l)))).ToList();
            longs = longs.Where(l => clips.Any(c => ClipSearch.IsClipLength(Seconds(c), Seconds(l)))).ToList();
            if (clips.Count == 0) return [];

            int done = 0, total = longs.Count + clips.Count * 2;
            var options = new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token };
            void Step(int file) => onProgress(Interlocked.Increment(ref done), total, files[file].FullName);

            // The long videos stay in memory (few frames each); the clips, read four times a second, come in batches.
            var read = new Reel?[longs.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, longs.Count), options, async (n, ct) =>
            {
                read[n] = await KeyframesAsync(files[longs[n]].FullName, ct).ConfigureAwait(false);
                Step(longs[n]);
            }).ConfigureAwait(false);
            var wholes = read.Select(r => r?.Frames).ToList();
            var blocks = SimilarVideoIndex.Blocks(wholes);

            var suggested = new ConcurrentBag<(int Clip, int Long, TimeLine Line)>();
            foreach (var batch in Batches(clips, c => Math.Min(ClipMostFrames, Seconds(c) * ClipFramesPerSecond)))
            {
                var reels = new Reel?[batch.Count];
                await Parallel.ForEachAsync(Enumerable.Range(0, batch.Count), options, async (n, ct) =>
                {
                    reels[n] = await ClipReelAsync(files[batch[n]].FullName, Seconds(batch[n]), ct).ConfigureAwait(false);
                    Step(batch[n]);
                }).ConfigureAwait(false);

                await Task.Run(() =>
                {
                    // Which versions of either are worth laying against the other: those with a frame in common.
                    var pairs = new ConcurrentDictionary<(int Clip, int Long), (uint Clip, uint Long)>();
                    void Add(int c, int l, uint clip, uint whole)
                    {
                        if (ClipSearch.IsClipLength(Seconds(batch[c]), Seconds(longs[l]))) pairs.AddOrUpdate((c, l), (clip, whole), (_, v) => (v.Clip | clip, v.Long | whole));
                    }
                    var sync = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
                    var clipIndex = new SimilarVideoIndex(reels.Select(r => r?.Frames).ToList());
                    Parallel.For(0, longs.Count, sync, l =>
                    {
                        if (wholes[l] is { } whole) foreach (var (c, versions) in clipIndex.Partners(whole)) Add(c, l, 0, versions);
                    });
                    foreach (var (first, last) in blocks)
                    {
                        var longIndex = new SimilarVideoIndex(wholes.GetRange(first, last - first));
                        Parallel.For(0, batch.Count, sync, c =>
                        {
                            if (reels[c] is { } reel) foreach (var (l, versions) in longIndex.Partners(reel.Frames)) Add(c, first + l, versions, 0);
                        });
                    }

                    Parallel.ForEach(pairs, sync, pair =>
                    {
                        Reel reel = reels[pair.Key.Clip]!, whole = read[pair.Key.Long]!;
                        double tolerance = Math.Max(0.3, 0.6 * (reel.Times.Length > 1 ? reel.Times[1] - reel.Times[0] : 1));
                        foreach (var line in FrameLines.Find(SimilarVideoEngine.MomentRows(reel.Frames, whole.Frames, pair.Value.Clip, pair.Value.Long), reel.Times, whole.Times, tolerance, 2, 4, everyRow: true, token: token))
                            suggested.Add((batch[pair.Key.Clip], longs[pair.Key.Long], line));
                    });
                }, token).ConfigureAwait(false);
            }

            var hits = new ConcurrentBag<(int, ClipHit)>();
            await Parallel.ForEachAsync(suggested.GroupBy(s => s.Clip), options, async (group, ct) =>
            {
                int c = group.Key;
                Look? mine = null;
                foreach (var (_, l, line) in group.OrderByDescending(s => s.Line.Matches).ThenByDescending(s => Seconds(s.Long)).Take(SecondLooksPerFile))
                {
                    string key = LookStore.Key(files[c], files[l], [line]);
                    if (!known.TryGet(key, out var looked))
                    {
                        mine ??= await LookAsync(files[c].FullName, Seconds(c), LookTimes(Seconds(c)), 1, ct).ConfigureAwait(false);
                        var answer = await CompareLooksAsync(mine, Seconds(c), files[l].FullName, Seconds(l), [line], ct).ConfigureAwait(false);
                        if (answer.Read) known.Put(key, answer.Found);
                        looked = answer.Found;
                    }
                    if (looked is not { } result || result.Share < MinClipShare) continue;
                    hits.Add((l, new ClipHit(c, Math.Max(0, line.At(0)), result.Similarity, result.Tags.HasFlag(SimilarTag.OtherSpeed))));
                    break;
                }
                Step(c);
            }).ConfigureAwait(false);
            return hits.ToList();

            static IEnumerable<List<int>> Batches(IReadOnlyList<int> clips, Func<int, double> frames)
            {
                var batch = new List<int>();
                double size = 0;
                foreach (int c in clips)
                {
                    batch.Add(c);
                    if ((size += frames(c)) < ClipFramesPerBatch) continue;
                    yield return batch;
                    (batch, size) = ([], 0);
                }
                if (batch.Count > 0) yield return batch;
            }
        }
    }
}
