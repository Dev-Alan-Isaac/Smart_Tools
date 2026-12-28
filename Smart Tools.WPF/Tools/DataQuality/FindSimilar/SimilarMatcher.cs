using Smart_Tools.WPF.Models;
using System.Collections.Concurrent;
using System.Numerics;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Turns signatures into "these two files are the same content" pairs; <see cref="SimilarGrouping"/> turns the pairs into groups.
    /// Nothing here touches files: it works on <see cref="MediaSignature"/>s only.
    /// </summary>
    internal static class SimilarMatcher
    {
        /// <summary>The 0-100 slider mapped to what each media kind needs.</summary>
        public static int HashDistanceFor(double thresholdPercent) => (int)Math.Floor((100.0 - thresholdPercent) / 100.0 * 64.0);
        public static int FrameToleranceFor(double thresholdPercent) => 6 + (int)Math.Round((100.0 - thresholdPercent) / 100.0 * 14.0);
        public static int OrbInliersFor(double thresholdPercent) => 12 + (int)Math.Round(Math.Clamp(thresholdPercent - 50, 0, 50) * 0.3);

        /// <summary>A cropped or edited picture is never called a perfect match.</summary>
        private static double OrbSimilarity(int inliers) => Math.Min(98, 55 + inliers);

        private const double FlatVariance = 10.0;
        private const int OrbMinVotes = 15;
        private const int OrbVerifyPerImage = 4;
        private const int PostingCap = 64;

        // =================================================================
        //  Images
        // =================================================================

        public static List<SimilarEdge> ImageEdges(IReadOnlyList<MediaSignature?> sigs, double threshold, bool findCrops,
            Action<int, int>? onProgress, CancellationToken token)
        {
            int n = sigs.Count;
            int maxDistance = HashDistanceFor(threshold);
            var edges = new ConcurrentBag<SimilarEdge>();
            var found = new ConcurrentDictionary<long, byte>();
            int done = 0;

            // 1. Hash pass: every pair, 8 variants of one side against the other (flip/rotate proof).
            Parallel.For(0, n, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
            {
                var a = sigs[i];
                if (a != null && a.ImageHashes.Length == 8)
                {
                    for (int j = i + 1; j < n; j++)
                    {
                        var b = sigs[j];
                        if (b == null || b.ImageHashes.Length != 8) continue;

                        if (HashMatch(a, b, maxDistance) is not { } match) continue;
                        edges.Add(new SimilarEdge(i, j, match.Similarity, match.Tags));
                        found[Pair(i, j)] = 0;
                    }
                }
                onProgress?.Invoke(Interlocked.Increment(ref done), n * 2);
            });

            if (!findCrops) return edges.ToList();

            // 2. Crop/edit pass: shortlist by shared ORB descriptor prefixes, then verify with RANSAC.
            var index = new Dictionary<uint, List<int>>();
            for (int i = 0; i < n; i++)
            {
                var s = sigs[i];
                if (s == null || s.OrbRows < 12) continue;
                foreach (uint key in Keys(s.Orb))
                {
                    if (!index.TryGetValue(key, out var list)) index[key] = list = new List<int>();
                    if (list.Count < PostingCap && (list.Count == 0 || list[^1] != i)) list.Add(i);
                }
            }

            Parallel.For(0, n, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
            {
                var a = sigs[i];
                if (a != null && a.OrbRows >= 12)
                {
                    var votes = new Dictionary<int, int>();
                    CountVotes(index, Keys(a.Orb), i, votes);
                    CountVotes(index, Keys(a.OrbMirror), i, votes);

                    foreach (var (j, count) in votes.Where(v => v.Value >= OrbMinVotes).OrderByDescending(v => v.Value).Take(OrbVerifyPerImage))
                    {
                        token.ThrowIfCancellationRequested();
                        long pair = Pair(i, j);
                        if (found.ContainsKey(pair)) continue;

                        if (CropMatch(a, sigs[j]!, threshold) is not { } match) continue;

                        // The same pair can be reached from both sides; the first to claim it wins.
                        if (!found.TryAdd(pair, 0)) continue;
                        edges.Add(new SimilarEdge(Math.Min(i, j), Math.Max(i, j), match.Similarity, match.Tags));
                    }
                }
                onProgress?.Invoke(Interlocked.Increment(ref done), n * 2);
            });

            return edges.ToList();
        }

        private static (double Similarity, SimilarTag Tags)? HashMatch(MediaSignature a, MediaSignature b, int maxDistance)
        {
            if (a.ImageHashes.Length != 8 || b.ImageHashes.Length != 8) return null;
            var (distance, variant) = SimilarImageEngine.BestHashDistance(a, b);
            bool flat = a.Variance < FlatVariance || b.Variance < FlatVariance;
            double allowed = flat ? maxDistance * 0.5 : maxDistance;
            if (variant != 0) allowed *= 0.75;   // 8 chances to collide: demand a closer hash
            if (distance > allowed) return null;

            var tags = SimilarTag.None;
            if ((variant & 1) != 0) tags |= SimilarTag.Flipped;
            if ((variant >> 1) != 0) tags |= SimilarTag.Rotated;
            return (Math.Round(100.0 * (1 - distance / 64.0)), tags);
        }

        private static (double Similarity, SimilarTag Tags)? CropMatch(MediaSignature a, MediaSignature b, double threshold)
        {
            if (a.OrbRows < 12 || b.OrbRows < 12) return null;
            int inliers = SimilarImageEngine.OrbInliers(a, b, out bool mirrored);
            if (inliers < OrbInliersFor(threshold) || OrbSimilarity(inliers) < threshold) return null;
            return (OrbSimilarity(inliers), SimilarTag.Cropped | (mirrored ? SimilarTag.Flipped : SimilarTag.None));
        }

        /// <summary>
        /// How alike two files are, or null when that is below the threshold. The edge passes only look at likely
        /// pairs, so grouping asks this before it decides that a file does not match the kept one.
        /// </summary>
        public static double? Compare(MediaKind kind, MediaSignature a, MediaSignature b, double threshold, bool findCrops) => kind switch
        {
            MediaKind.Image => (HashMatch(a, b, HashDistanceFor(threshold)) ?? (findCrops ? CropMatch(a, b, threshold) : null))?.Similarity,
            MediaKind.Video => VideoMatch(a, b, threshold)?.Similarity,
            MediaKind.Document => DocumentMatcher.Compare(a.Document!, b.Document!, threshold),
            MediaKind.Audio => AudioMatcher.Between(a.Sound!, b.Sound!) is { } m && m.Similarity >= threshold ? m.Similarity : null,
            _ => null,
        };

        /// <summary>Two 16-bit prefixes of each ORB descriptor, tagged by which prefix they are.</summary>
        private static IEnumerable<uint> Keys(byte[] orb)
        {
            int rows = orb.Length / MediaSignature.OrbBytesPerRow;
            for (int r = 0; r < rows; r++)
            {
                int o = r * MediaSignature.OrbBytesPerRow;
                yield return (uint)(orb[o] | orb[o + 1] << 8);
                yield return 0x10000u | (uint)(orb[o + 2] | orb[o + 3] << 8);
            }
        }

        private static void CountVotes(Dictionary<uint, List<int>> index, IEnumerable<uint> keys, int self, Dictionary<int, int> votes)
        {
            foreach (uint key in keys)
            {
                if (!index.TryGetValue(key, out var list)) continue;
                foreach (int other in list)
                {
                    if (other == self) continue;
                    votes[other] = votes.GetValueOrDefault(other) + 1;
                }
            }
        }

        private static long Pair(int a, int b) => ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);

        // =================================================================
        //  Video
        // =================================================================

        /// <param name="hints">Gets the pairs that share some frames but not enough of them.</param>
        public static List<SimilarEdge> VideoEdges(IReadOnlyList<MediaSignature?> sigs, double threshold, List<(int A, int B)> hints, Action<int, int>? onProgress, CancellationToken token)
        {
            int n = sigs.Count;

            // Index the frame hashes by four 16-bit slices, so a pair needs only a few near-identical frames to be considered.
            var index = new Dictionary<uint, List<int>>();
            for (int i = 0; i < n; i++)
            {
                var s = sigs[i];
                if (s == null) continue;
                foreach (uint key in IndexKeys(s))
                {
                    if (!index.TryGetValue(key, out var list)) index[key] = list = new List<int>();
                    if (list.Count < PostingCap && (list.Count == 0 || list[^1] != i)) list.Add(i);
                }
            }

            var candidates = new ConcurrentDictionary<long, byte>();
            Parallel.For(0, n, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
            {
                var s = sigs[i];
                if (s == null) return;
                var votes = new Dictionary<int, int>();
                CountVotes(index, QueryKeys(s), i, votes);
                foreach (var (j, count) in votes)
                    if (count >= 3) candidates[Pair(i, j)] = 0;
            });

            var pairs = candidates.Keys.ToArray();
            var edges = new ConcurrentBag<SimilarEdge>();
            int done = 0;
            Parallel.ForEach(pairs, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, pair =>
            {
                int i = (int)(pair >> 32), j = (int)(pair & 0xFFFFFFFF);
                if (VideoMatch(sigs[i]!, sigs[j]!, threshold) is { } match)
                    edges.Add(new SimilarEdge(i, j, match.Similarity, match.Tags));
                else lock (hints) hints.Add((i, j));
                onProgress?.Invoke(Interlocked.Increment(ref done), pairs.Length);
            });
            return edges.ToList();
        }

        /// <summary>The share of matching frames, less a little for how far apart they are. That number is what the results show, so it is also what must reach the threshold.</summary>
        private static (double Similarity, SimilarTag Tags)? VideoMatch(MediaSignature a, MediaSignature b, double threshold)
        {
            var align = SimilarVideoEngine.Align(a, b, FrameToleranceFor(threshold));
            if (!align.Matched) return null;
            double similarity = Math.Round(Math.Clamp(align.Coverage * 100 - align.MeanDistance * 0.5, 0, 100));
            if (similarity < threshold) return null;

            var tags = SimilarTag.None;
            if (align.Mirrored) tags |= SimilarTag.Flipped;
            if (align.Cropped) tags |= SimilarTag.Cropped;
            if (IsTrimmed(a, b, align.OffsetSeconds)) tags |= SimilarTag.Trimmed;
            return (similarity, tags);
        }

        private static IEnumerable<uint> SliceKeys(ulong h)
        {
            for (int slice = 0; slice < 4; slice++)
                yield return (uint)(slice << 16) | (uint)((h >> (slice * 16)) & 0xFFFF);
        }

        /// <summary>A quadrant hash with real structure (flat quarters all hash alike and prove nothing).</summary>
        private static bool UsableQuad(ulong h)
        {
            int ones = System.Numerics.BitOperations.PopCount(h);
            return ones >= 12 && ones <= 52;
        }

        /// <summary>What a video is filed under: its plain frames and plain quadrants.</summary>
        private static IEnumerable<uint> IndexKeys(MediaSignature s)
        {
            foreach (ulong h in s.Frames)
                if (h != MediaSignature.FlatFrame)
                    foreach (uint k in SliceKeys(h)) yield return k;

            if (s.FrameQuads.Length == s.Frames.Length * 8)
                for (int f = 0; f < s.Frames.Length; f++)
                    for (int q = 0; q < 4; q++)
                    {
                        ulong h = s.FrameQuads[f * 8 + q];
                        if (UsableQuad(h)) yield return (uint)((4 + q) << 16) | (uint)(h & 0xFFFF);
                    }
        }

        /// <summary>What a video looks up: plain, mirrored and cropped frames, plain and mirrored quadrants.</summary>
        private static IEnumerable<uint> QueryKeys(MediaSignature s)
        {
            foreach (var row in new[] { s.Frames, s.FramesMirror, s.FrameZoom })
                foreach (ulong h in row)
                    if (h != MediaSignature.FlatFrame)
                        foreach (uint k in SliceKeys(h)) yield return k;

            if (s.FrameQuads.Length == s.Frames.Length * 8)
                for (int f = 0; f < s.Frames.Length; f++)
                    for (int q = 0; q < 8; q++)
                    {
                        ulong h = s.FrameQuads[f * 8 + q];
                        if (UsableQuad(h)) yield return (uint)((4 + (q & 3)) << 16) | (uint)(h & 0xFFFF);
                    }
        }

        // =================================================================
        //  Describing a copy
        // =================================================================

        /// <summary>
        /// How <paramref name="copy"/> differs from <paramref name="original"/> (flipped, rotated, cropped, trimmed),
        /// worked out for this one pair so a group of many copies doesn't smear every tag onto every file.
        /// </summary>
        public static SimilarTag Describe(MediaKind kind, MediaSignature copy, MediaSignature original, double threshold)
        {
            switch (kind)
            {
                case MediaKind.Document:
                    return DocumentMatcher.Describe(copy.Document!, original.Document!);
                case MediaKind.Image:
                    {
                        if (copy.ImageHashes.Length != 8 || original.ImageHashes.Length != 8) return SimilarTag.None;
                        var (distance, variant) = SimilarImageEngine.BestHashDistance(copy, original);
                        int allowed = HashDistanceFor(threshold);
                        if (distance <= allowed * (variant != 0 ? 0.75 : 1.0))
                        {
                            var tags = SimilarTag.None;
                            if ((variant & 1) != 0) tags |= SimilarTag.Flipped;
                            if ((variant >> 1) != 0) tags |= SimilarTag.Rotated;
                            return tags;
                        }
                        // The hashes disagree but the file is in this group, so it was found by its features: a crop or an
                        // edit. Only the mirrored-or-not question is asked of the features (it may have joined through
                        // another copy, so its fit to this one can be weaker than the group's cut-off).
                        SimilarImageEngine.OrbInliers(copy, original, out bool mirrored);
                        return SimilarTag.Cropped | (mirrored ? SimilarTag.Flipped : SimilarTag.None);
                    }
                case MediaKind.Video:
                    {
                        var align = SimilarVideoEngine.Align(copy, original, FrameToleranceFor(threshold));
                        if (!align.Matched) return SimilarTag.None;
                        var tags = align.Mirrored ? SimilarTag.Flipped : SimilarTag.None;
                        if (align.Cropped) tags |= SimilarTag.Cropped;
                        if (IsTrimmed(copy, original, align.OffsetSeconds)) tags |= SimilarTag.Trimmed;
                        return tags;
                    }
                default:
                    return IsTrimmed(copy, original, 0) ? SimilarTag.Trimmed : SimilarTag.None;
            }
        }

        private static bool IsTrimmed(MediaSignature a, MediaSignature b, double offsetSeconds)
        {
            double ratio = a.DurationSeconds > 0 && b.DurationSeconds > 0
                ? Math.Max(a.DurationSeconds, b.DurationSeconds) / Math.Min(a.DurationSeconds, b.DurationSeconds) : 1;
            return ratio > 1.1 || (a.VideoStep > 0 && Math.Abs(offsetSeconds) >= Math.Max(a.VideoStep, b.VideoStep) * 2);
        }
    }
}
