using System.Collections.Concurrent;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Which documents are the same or versions of each other. Exact copies first, then likely pairs from the
    /// MinHash bands (so not every pair has to be compared), then the real overlap of each likely pair.
    /// </summary>
    public static class DocumentMatcher
    {
        /// <summary>Anything that isn't the same content is never called 100 %.</summary>
        private const double MostWhenDifferent = 99;
        private const double MostByColumns = 95;
        private const int MinSharedColumns = 2;
        private const double MinSharedHeader = 0.5;

        public static bool IsSame(DocumentSketch a, DocumentSketch b) => a.ContentId == b.ContentId;

        /// <summary>
        /// 0-100. Texts: the share of three-word runs both have. Spreadsheets: the share of rows both have, or of
        /// whole columns when that is more.
        /// </summary>
        public static double Similarity(DocumentSketch a, DocumentSketch b)
        {
            if (IsSame(a, b)) return 100;
            if (a.IsSheet != b.IsSheet) return 0;
            if (a.ContentHash == b.ContentHash) return MostWhenDifferent;   // same text in another format, or with other pictures
            if (a.IsSheet && !HeadersAgree(a, b)) return 0;

            double overlap = Shared(a, b) * 100;
            if (a.IsSheet) overlap = Math.Max(overlap, Math.Min(MostByColumns, SharedColumns(a, b) * 100));
            return Math.Min(MostWhenDifferent, Math.Round(overlap));
        }

        public static double? Compare(DocumentSketch a, DocumentSketch b, double threshold) =>
            Similarity(a, b) is var s && s >= threshold ? s : null;

        public static SimilarTag Describe(DocumentSketch copy, DocumentSketch original)
        {
            if (IsSame(copy, original)) return SimilarTag.None;
            if (copy.ContentHash == original.ContentHash)
                return copy.Format == original.Format ? SimilarTag.DifferentPictures : SimilarTag.None;   // the format gets its own tag
            if (copy.IsSheet) return SimilarTag.EditedText;
            return copy.NumbersHash != original.NumbersHash ? SimilarTag.EditedText | SimilarTag.DifferentNumbers : SimilarTag.EditedText;
        }

        /// <param name="own">Files from this index on are only compared with those before it.</param>
        public static List<SimilarEdge> Edges(IReadOnlyList<DocumentSketch?> docs, double threshold, Action<int, int>? onProgress, CancellationToken token, int own = int.MaxValue)
        {
            own = Math.Min(own, docs.Count);
            var buckets = new Dictionary<ulong, List<int>>();
            var keys = new ulong[docs.Count][];
            for (int i = 0; i < docs.Count; i++)
            {
                if (docs[i] is not { } doc) continue;
                keys[i] = Keys(doc).Distinct().ToArray();
                foreach (ulong key in keys[i])
                {
                    if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<int>();
                    list.Add(i);
                }
            }

            var edges = new ConcurrentBag<SimilarEdge>();
            int done = 0;
            Parallel.For(0, own, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
            {
                if (docs[i] is { } doc)
                {
                    var likely = new HashSet<int>();
                    foreach (ulong key in keys[i])
                        foreach (int j in buckets[key])
                            if (j > i) likely.Add(j);
                    foreach (int j in likely)
                        if (Compare(doc, docs[j]!, threshold) is { } similarity)
                            edges.Add(new SimilarEdge(i, j, similarity, SimilarTag.None));
                }
                onProgress?.Invoke(Interlocked.Increment(ref done), own);
            });
            return edges.ToList();
        }

        /// <summary>Two documents that share any of these are worth comparing.</summary>
        private static IEnumerable<ulong> Keys(DocumentSketch doc)
        {
            yield return TextHash.Mix(doc.ContentHash);
            foreach (ulong column in doc.Columns)
                if ((column & 1) != 0) yield return TextHash.Mix(column + 2);

            for (int band = 0; band < DocumentSketch.MinHashBands && doc.MinHash.Length == DocumentSketch.MinHashes; band++)
            {
                ulong key = (ulong)band + 3;
                for (int r = 0; r < DocumentSketch.MinHashRows; r++) key = TextHash.Mix(key + doc.MinHash[band * DocumentSketch.MinHashRows + r]);
                yield return key;
            }
        }

        private static bool HeadersAgree(DocumentSketch a, DocumentSketch b) =>
            a.Header.Length == 0 || b.Header.Length == 0
            || Common(a.Header, b.Header, 0) >= MinSharedHeader * Math.Min(a.Header.Length, b.Header.Length);

        private static double Shared(DocumentSketch a, DocumentSketch b)
        {
            int level = Math.Max(a.Level, b.Level);
            var kept = DocumentSketcher.KeptAt(level);
            int total = a.Features.Count(h => kept(h)) + b.Features.Count(h => kept(h));
            return total == 0 ? 0 : 2.0 * Common(a.Features, b.Features, level) / total;
        }

        private static double SharedColumns(DocumentSketch a, DocumentSketch b)
        {
            var both = a.Columns.Intersect(b.Columns).ToList();
            return both.Count(c => (c & 1) != 0) < MinSharedColumns ? 0 : 2.0 * both.Count / (a.Columns.Length + b.Columns.Length);
        }

        /// <summary>How many values two sorted rows share, counting only those kept at <paramref name="level"/>.</summary>
        private static int Common(ulong[] a, ulong[] b, int level)
        {
            var kept = DocumentSketcher.KeptAt(level);
            int i = 0, j = 0, common = 0;
            while (i < a.Length && j < b.Length)
            {
                if (a[i] == b[j])
                {
                    if (kept(a[i])) common++;
                    i++;
                    j++;
                }
                else if (a[i] < b[j]) i++;
                else j++;
            }
            return common;
        }
    }
}
