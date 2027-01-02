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

        /// <param name="own">Files from this index on are only compared with those before it.</param>
        public static List<SimilarEdge> ImageEdges(IReadOnlyList<MediaSignature?> sigs, double threshold, bool findCrops,
            Action<int, int>? onProgress, CancellationToken token, int own = int.MaxValue)
        {
            int n = sigs.Count;
            own = Math.Min(own, n);
            int maxDistance = HashDistanceFor(threshold);
            var edges = new ConcurrentBag<SimilarEdge>();
            var found = new ConcurrentDictionary<long, byte>();
            int done = 0;

            // 1. Hash pass: every pair, 8 variants of one side against the other (flip/rotate proof).
            Parallel.For(0, own, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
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
                onProgress?.Invoke(Interlocked.Increment(ref done), own + n);
            });

            if (!findCrops) return edges.ToList();

            // 2. Crop/edit pass: shortlist by shared ORB descriptor prefixes, then verify with RANSAC.
            var index = new Dictionary<uint, List<int>>();
            for (int i = 0; i < own; i++)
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
                onProgress?.Invoke(Interlocked.Increment(ref done), own + n);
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

        /// <summary>Of the shorter video's frames, how many must hint at the same placement for a second look.</summary>
        private const double HintShare = 0.15;

        /// <summary>
        /// Only videos with a frame in common are compared: every frame of every video (as it is, mirrored, cropped) is
        /// looked up among the plain frames of all others. The comparison then starts from the versions that had one.
        /// </summary>
        /// <param name="hints">Gets the pairs that share some frames in the right order, but not enough of them.</param>
        /// <param name="own">Files from this index on are only compared with those before it.</param>
        public static List<SimilarEdge> VideoEdges(IReadOnlyList<MediaSignature?> sigs, double threshold, List<(int A, int B)> hints, Action<int, int>? onProgress, CancellationToken token, int own = int.MaxValue)
        {
            int n = sigs.Count, tolerance = FrameToleranceFor(threshold), done = 0;
            var found = new ConcurrentDictionary<long, SimilarEdge?>();   // null = a hint
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };

            var blocks = SimilarVideoIndex.Blocks(sigs, own);
            int Asking(int block) => block >= own ? own : n;
            int total = blocks.Sum(b => Asking(b.First));
            foreach (var (first, last) in blocks)
            {
                var index = new SimilarVideoIndex(Enumerable.Range(first, last - first).Select(i => sigs[i]).ToList());
                // One file at a time per worker: some are hours long, others seconds.
                Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, Asking(first)), EnumerablePartitionerOptions.NoBuffering), options, i =>
                {
                    if (sigs[i] is { } s)
                        foreach (var (other, versions) in index.Partners(s))
                            if (first + other != i) Judge(i, first + other, versions);
                    onProgress?.Invoke(Interlocked.Increment(ref done), total);
                });
            }

            foreach (var (pair, edge) in found)
                if (edge == null) hints.Add(((int)(pair >> 32), (int)(pair & 0xFFFFFFFF)));
            hints.Sort();
            return found.Values.OfType<SimilarEdge>().ToList();

            void Judge(int i, int j, uint versions)
            {
                token.ThrowIfCancellationRequested();
                if (found.TryGetValue(Pair(i, j), out var known) && known != null) return;
                MediaSignature a = sigs[i]!, b = sigs[j]!;
                if (SimilarVideoEngine.CanReach(a, b, tolerance, LeastCoverage(threshold), versions) && VideoMatch(sigs[Math.Min(i, j)]!, sigs[Math.Max(i, j)]!, threshold) is { } match)
                    found[Pair(i, j)] = new SimilarEdge(Math.Min(i, j), Math.Max(i, j), match.Similarity, match.Tags);
                else if (a.DurationSeconds <= b.DurationSeconds ? Placements(a, b, versions, 0) != null : Placements(b, a, 0, versions) != null)
                    found.TryAdd(Pair(i, j), null);
            }
        }

        /// <summary>
        /// Where the shorter video may lie in the longer one, or null when too few frames agree on it. The versions (bits as
        /// in <see cref="SimilarVideoIndex.Partners"/>) of either that are worth trying; by default all.
        /// </summary>
        public static List<TimeLine>? Placements(MediaSignature shorter, MediaSignature longer, uint shorterVersions = uint.MaxValue, uint longerVersions = uint.MaxValue, CancellationToken token = default)
        {
            static double[] Times(MediaSignature s) => Enumerable.Range(0, s.Frames.Length).Select(i => i * s.StepSeconds).ToArray();
            double least = HintShare * shorter.Frames.Count(f => f != MediaSignature.FlatFrame);
            var lines = FrameLines.Find(SimilarVideoEngine.MomentRows(shorter, longer, shorterVersions, longerVersions), Times(shorter), Times(longer),
                Math.Max(shorter.StepSeconds, longer.StepSeconds) * 0.55, 3, 3, least: (int)Math.Ceiling(least), scenes: 2, token: token);
            return lines.Count > 0 && lines.Sum(line => line.Matches) >= least ? lines : null;
        }

        /// <summary>Per file the first one with exactly the same frames, itself if there is none before it. Copies are compared once for all.</summary>
        public static int[] FirstOfSame(IReadOnlyList<MediaSignature?> sigs)
        {
            var first = new int[sigs.Count];
            var known = new Dictionary<(ulong, int, double), List<int>>();
            for (int i = 0; i < first.Length; i++)
            {
                first[i] = i;
                if (sigs[i] is not { Frames.Length: > 0 } s) continue;
                var key = (s.Frames.Aggregate(0UL, (sum, h) => sum * 31 + h), s.Frames.Length, s.DurationSeconds);
                if (!known.TryGetValue(key, out var list)) known[key] = list = [];
                int same = list.FindIndex(j => sigs[j] is { } o && o.VideoStep == s.VideoStep && o.KeyframeSampled == s.KeyframeSampled && o.Frames.AsSpan().SequenceEqual(s.Frames)
                    && o.FramesMirror.AsSpan().SequenceEqual(s.FramesMirror) && o.FrameZoom.AsSpan().SequenceEqual(s.FrameZoom) && o.FrameQuads.AsSpan().SequenceEqual(s.FrameQuads));
                if (same >= 0) first[i] = list[same]; else list.Add(i);
            }
            return first;
        }

        /// <summary>What was found for the first of each set of same videos, said of all of them.</summary>
        public static List<SimilarEdge> ForAllSame(IEnumerable<SimilarEdge> edges, int[] first)
        {
            var same = Enumerable.Range(0, first.Length).ToLookup(i => first[i]);
            return edges.SelectMany(e => same[e.A].SelectMany(a => same[e.B].Select(b => e with { A = Math.Min(a, b), B = Math.Max(a, b) }))).ToList();
        }

        /// <summary>The pairs within each set of same videos. Too few frames to go by (a blank film) is no match, however equal.</summary>
        public static List<SimilarEdge> AmongSame(IReadOnlyList<MediaSignature?> sigs, int[] first, double threshold) =>
            Enumerable.Range(0, first.Length).GroupBy(i => first[i]).Where(g => g.Count() > 1).SelectMany(g =>
            {
                var files = g.ToArray();
                return VideoMatch(sigs[files[0]]!, sigs[files[1]]!, threshold) is { } match
                    ? files.SelectMany((a, n) => files.Skip(n + 1).Select(b => new SimilarEdge(a, b, match.Similarity, match.Tags)))
                    : [];
            }).ToList();

        /// <summary>Less than this and the similarity below can't reach the threshold.</summary>
        private static double LeastCoverage(double threshold) => (threshold - 0.5) / 100;

        /// <summary>The share of matching frames, less a little for how far apart they are. That number is what the results show, so it is also what must reach the threshold.</summary>
        private static (double Similarity, SimilarTag Tags)? VideoMatch(MediaSignature a, MediaSignature b, double threshold)
        {
            var align = SimilarVideoEngine.Align(a, b, FrameToleranceFor(threshold), LeastCoverage(threshold));
            if (!align.Matched) return null;
            double similarity = Math.Round(Math.Clamp(align.Coverage * 100 - align.MeanDistance * 0.5, 0, 100));
            if (similarity < threshold) return null;

            var tags = SimilarTag.None;
            if (align.Mirrored) tags |= SimilarTag.Flipped;
            if (align.Cropped) tags |= SimilarTag.Cropped;
            if (IsTrimmed(a, b, align.OffsetSeconds)) tags |= SimilarTag.Trimmed;
            return (similarity, tags);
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
            return ratio > 1.1 || (a.StepEighths > 0 && Math.Abs(offsetSeconds) >= Math.Max(a.StepSeconds, b.StepSeconds) * 2);
        }
    }
}
