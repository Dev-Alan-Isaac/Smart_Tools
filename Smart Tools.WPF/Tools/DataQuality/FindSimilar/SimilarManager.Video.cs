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
        private const double SecondLookCap = 97;
        private const int SecondLooksPerFile = 6;
        private const double HintShare = 0.15;               // of the shorter video's frames must hint at the same placement

        /// <summary>Frames read at chosen moments: all of them as a row of frame hashes, and the features of each when asked for.</summary>
        private sealed record Look(MediaSignature Row, Func<int, MediaSignature> Features);

        /// <summary>What a second look found: how much of the shorter video is in the longer one, and what was done to it.</summary>
        private readonly record struct LookResult(double Share, SimilarTag Tags)
        {
            /// <summary>As the results show it. A moment next to a cut can disagree in a true copy, so one that does counts for half.</summary>
            public double Similarity => Math.Min(SecondLookCap, Math.Round(100 - 50 * (1 - Share)));
        }

        /// <summary>
        /// Pairs whose frames hint at each other without reaching the threshold. Those that hold up in the pictures are
        /// returned as matches.
        /// </summary>
        private static async Task<List<SimilarEdge>> SecondLookAsync(IReadOnlyList<FileInfo> files, MediaSignature?[] sigs, IReadOnlyList<(int A, int B)> hints,
            double threshold, int parallelism, Action<int, int, string> onProgress, CancellationToken token)
        {
            var suggested = new ConcurrentBag<(int Short, int Long, List<TimeLine> Lines)>();
            await Task.Run(() => Parallel.ForEach(hints, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, pair =>
            {
                var (s, l) = sigs[pair.A]!.DurationSeconds <= sigs[pair.B]!.DurationSeconds ? pair : (pair.B, pair.A);
                MediaSignature a = sigs[s]!, b = sigs[l]!;
                var lines = FrameLines.Find(SimilarVideoEngine.MomentRows(a, b), Times(a), Times(b), Math.Max(a.VideoStep, b.VideoStep) * 0.55, 3, 3, token: token);
                if (lines.Sum(line => line.Matches) >= HintShare * a.Frames.Count(f => f != MediaSignature.FlatFrame)) suggested.Add((s, l, lines));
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
            var looks = new ConcurrentDictionary<int, Lazy<Task<Look?>>>();
            int done = 0;
            await Parallel.ForEachAsync(chosen, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token }, async (s, ct) =>
            {
                var mine = await looks.GetOrAdd(s.Short, i => new(() => LookAsync(files[i].FullName, sigs[i]!.DurationSeconds, LookTimes(sigs[i]!.DurationSeconds), 1, ct))).Value.ConfigureAwait(false);
                if (await CompareLooksAsync(mine, sigs[s.Short]!.DurationSeconds, files[s.Long].FullName, sigs[s.Long]!.DurationSeconds, s.Lines, ct).ConfigureAwait(false) is { } result
                    && result.Similarity >= threshold)
                    edges.Add(new SimilarEdge(Math.Min(s.Short, s.Long), Math.Max(s.Short, s.Long), result.Similarity, result.Tags));
                onProgress(Interlocked.Increment(ref done), chosen.Count, files[s.Long].FullName);
            }).ConfigureAwait(false);
            Log.Info($"Second look at videos: {hints.Count} hints, {chosen.Count} looked at, {edges.Count} confirmed");
            return edges.ToList();
        }

        private static double[] Times(MediaSignature s) => Enumerable.Range(0, s.Frames.Length).Select(i => (double)i * s.VideoStep).ToArray();

        private static double[] LookTimes(double seconds) => Enumerable.Range(0, LooksPerVideo).Select(i => seconds * (i + 0.5) / LooksPerVideo).ToArray();

        /// <summary>Checks a suggested placement: the frames at evenly spread moments of the shorter video against those the longer one has at the matching times.</summary>
        private static async Task<LookResult?> CompareLooksAsync(Look? mine, double seconds, string longer, double longerSeconds, IReadOnlyList<TimeLine> lines, CancellationToken token)
        {
            if (mine == null) return null;
            // Frames that all look alike (a fixed camera, a slide) would agree at any time: they prove nothing.
            var telling = Enumerable.Range(0, mine.Row.Frames.Length).Where(i => mine.Row.Frames[i] != MediaSignature.FlatFrame).ToList();
            var different = new List<ulong>();
            foreach (int i in telling)
                if (different.All(h => System.Numerics.BitOperations.PopCount(h ^ mine.Row.Frames[i]) > DifferentPicture)) different.Add(mine.Row.Frames[i]);
            if (different.Count < MinTellingLooks) return null;

            var times = LookTimes(seconds);
            TimeLine LineAt(double t) => lines.MinBy(l => t < l.From ? l.From - t : t > l.To ? t - l.To : 0)!;

            // Every other moment first: when none of those agree the rest need not be read.
            var agreed = new List<(int Moment, int Row, bool Mirrored)>();
            foreach (int half in new[] { 0, 1 })
            {
                int[] moments = telling.Where((_, n) => n % 2 == half).ToArray();
                var theirs = await LookAsync(longer, longerSeconds, moments.Select(i => LineAt(times[i]).At(times[i])).ToArray(), FramesPerLook, token).ConfigureAwait(false);
                if (theirs == null) return null;
                agreed.AddRange(await Task.Run(() => Agreeing(mine, theirs, moments), token).ConfigureAwait(false));
                if (agreed.Count == 0) return null;
            }

            // The hashes count in one way of comparing only (as it is, mirrored, cropped...), the one that fits most moments.
            const int features = -1;
            int row = agreed.Where(x => x.Row != features).GroupBy(x => x.Row).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(features);
            var same = agreed.Where(x => x.Row == features || x.Row == row).GroupBy(x => x.Moment).Select(g => g.Any(x => x.Mirrored)).ToList();

            var tags = same.Count(mirrored => mirrored) * 2 > same.Count ? SimilarTag.Flipped : SimilarTag.None;
            if (Math.Abs(lines[0].Speed - 1) > 0.01) tags |= SimilarTag.OtherSpeed;
            else if (lines.Count > 1 || seconds < longerSeconds / 1.1) tags |= SimilarTag.Trimmed;
            else if (tags == SimilarTag.None) tags = SimilarTag.Cropped;
            return new LookResult((double)same.Count / telling.Count, tags);

            static List<(int, int, bool)> Agreeing(Look mine, Look theirs, int[] moments)
            {
                var found = new List<(int, int, bool)>();
                var rows = SimilarVideoEngine.MomentRows(mine.Row, theirs.Row);
                for (int n = 0; n < moments.Length; n++)
                {
                    int i = moments[n];
                    var around = Enumerable.Range(n * FramesPerLook, FramesPerLook).ToArray();
                    for (int r = 0; r < rows.Count; r++)
                        if (rows[r].Left.Length > 0 && rows[r].Right.Length > 0 && around.Any(j => SharedMoment.Agreement(rows[r], i, j) > 0)) found.Add((i, r, r == 1));
                    // The features see through any crop, but a smooth picture has few; the hashes need no detail. Either will do.
                    foreach (int j in around)
                    {
                        if (SimilarImageEngine.OrbInliers(mine.Features(i), theirs.Features(j), out bool flipped) < MinSameFeatures) continue;
                        found.Add((i, features, flipped));
                        break;
                    }
                }
                return found;
            }
        }

        /// <summary>One or more frames around each of these times, described by their features. Null when the file didn't give them all.</summary>
        private static async Task<Look?> LookAsync(string path, double seconds, double[] times, int frames, CancellationToken token)
        {
            string side = LookSide.ToString(CultureInfo.InvariantCulture);
            var args = new List<string> { "-threads", "1" };
            var filter = new System.Text.StringBuilder();
            for (int i = 0; i < times.Length; i++)
            {
                double at = Math.Clamp(times[i] - (frames - 1) * 0.25, 0, Math.Max(0, seconds - 0.5 * frames));
                args.AddRange(["-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-t", (0.5 * frames + 0.6).ToString(CultureInfo.InvariantCulture), "-i", path]);
                // The last frame is repeated when the file ends early, so every moment gives the same number.
                filter.Append(CultureInfo.InvariantCulture, $"[{i}:v:0]fps=2:start_time=0,scale={side}:{side}:force_original_aspect_ratio=decrease:flags=area,pad={side}:{side}:-1:-1,format=gray,tpad=stop={frames}:stop_mode=clone,trim=end_frame={frames},setpts=PTS-STARTPTS[a{i}];");
            }
            for (int i = 0; i < times.Length; i++) filter.Append($"[a{i}]");
            filter.Append(CultureInfo.InvariantCulture, $"concat=n={times.Length}:v=1:a=0[o]");
            args.AddRange(["-filter_complex", filter.ToString(), "-map", "[o]", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "-"]);

            byte[] raw = await RunForBytesAsync(FfmpegExe, args, token, DecodeTimeout).ConfigureAwait(false);
            const int bytes = LookSide * LookSide;
            if (raw.Length != times.Length * frames * bytes) return null;
            return await Task.Run(() =>
            {
                var row = SimilarVideoEngine.FromLargeFrames(raw, token, LookSide);
                if (row == null) return null;
                MediaSignature Features(int i) => SimilarImageEngine.FeaturesOf(raw.AsSpan(i * bytes, bytes), LookSide, LookSide);
                if (frames > 1) return new Look(row, Features);
                // One frame per moment = the shorter video, kept for all its partners: its features, not its pixels.
                var kept = Enumerable.Range(0, times.Length).Select(Features).ToArray();
                return new Look(row, i => kept[i]);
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
            int parallelism, Action<int, int, string> onProgress, CancellationToken token)
        {
            double Seconds(int i) => sigs[i]!.DurationSeconds;
            clips = clips.Where(c => longs.Any(l => ClipSearch.IsClipLength(Seconds(c), Seconds(l)))).ToList();
            longs = longs.Where(l => clips.Any(c => ClipSearch.IsClipLength(Seconds(c), Seconds(l)))).ToList();
            if (clips.Count == 0) return [];

            int done = 0, total = longs.Count + clips.Count * 2;
            var options = new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token };
            void Step(int file) => onProgress(Interlocked.Increment(ref done), total, files[file].FullName);

            var reels = new ConcurrentDictionary<int, Reel>();
            await Parallel.ForEachAsync(clips, options, async (c, ct) =>
            {
                if (await ClipReelAsync(files[c].FullName, Seconds(c), ct).ConfigureAwait(false) is { } reel) reels[c] = reel;
                Step(c);
            }).ConfigureAwait(false);

            // One long video at a time per worker: its frames are dropped when every clip was tried on it.
            var suggested = new ConcurrentBag<(int Clip, int Long, TimeLine Line)>();
            await Parallel.ForEachAsync(longs, options, async (l, ct) =>
            {
                if (await KeyframesAsync(files[l].FullName, ct).ConfigureAwait(false) is { } whole)
                    foreach (int c in clips)
                    {
                        if (!ClipSearch.IsClipLength(Seconds(c), Seconds(l)) || !reels.TryGetValue(c, out var reel)) continue;
                        double tolerance = Math.Max(0.3, 0.6 * (reel.Times.Length > 1 ? reel.Times[1] - reel.Times[0] : 1));
                        foreach (var line in FrameLines.Find(SimilarVideoEngine.MomentRows(reel.Frames, whole.Frames), reel.Times, whole.Times, tolerance, 2, 4, everyRow: true, ct))
                            suggested.Add((c, l, line));
                    }
                Step(l);
            }).ConfigureAwait(false);

            var hits = new ConcurrentBag<(int, ClipHit)>();
            await Parallel.ForEachAsync(suggested.GroupBy(s => s.Clip), options, async (group, ct) =>
            {
                int c = group.Key;
                var mine = await LookAsync(files[c].FullName, Seconds(c), LookTimes(Seconds(c)), 1, ct).ConfigureAwait(false);
                foreach (var (_, l, line) in group.OrderByDescending(s => s.Line.Matches).ThenByDescending(s => Seconds(s.Long)).Take(SecondLooksPerFile))
                {
                    if (await CompareLooksAsync(mine, Seconds(c), files[l].FullName, Seconds(l), [line], ct).ConfigureAwait(false) is not { } result
                        || result.Share < MinClipShare) continue;
                    hits.Add((l, new ClipHit(c, Math.Max(0, line.At(0)), result.Similarity, result.Tags.HasFlag(SimilarTag.OtherSpeed))));
                    break;
                }
                Step(c);
            }).ConfigureAwait(false);
            return hits.ToList();
        }
    }
}
