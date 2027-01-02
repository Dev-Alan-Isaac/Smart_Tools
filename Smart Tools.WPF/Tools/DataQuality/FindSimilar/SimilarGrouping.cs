namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Why two files were judged the same content (shown as small tags in the results).</summary>
    [Flags]
    public enum SimilarTag
    {
        None = 0,
        Flipped = 1,
        Rotated = 2,
        Cropped = 4,
        Trimmed = 8,
        DifferentResolution = 16,
        DifferentFormat = 32,
        EditedText = 64,
        DifferentNumbers = 128,
        /// <summary>Same text, but not the same pictures, charts, comments, tracked changes or formulas.</summary>
        DifferentPictures = 256,
        /// <summary>Played faster, slower, higher or lower. A version, never ticked as a copy.</summary>
        OtherSpeed = 512,
        /// <summary>The same pictures, but too few frames are known to say exactly how the two line up. The longer one is never ticked as a copy of the shorter.</summary>
        LooseTiming = 1024,
    }

    /// <summary>A pair of files the matcher judged to be the same content.</summary>
    public readonly record struct SimilarEdge(int A, int B, double Similarity, SimilarTag Tags);

    /// <summary>
    /// Pairs into groups. Every file in a group matches the file being kept. Matching through a third file is not
    /// enough: A like B and B like C used to put C in A's group, and offer it for deletion, however different the two were.
    /// </summary>
    public static class SimilarGrouping
    {
        /// <summary>Above this many linked files only the pairs already found are used: asking about every other one would take too long.</summary>
        private const int MaxCompared = 500;

        /// <summary>Up to this size, files other than the keeper are compared with each other too.</summary>
        private const int MaxCrossCompared = 12;

        /// <param name="Members">The keeper first.</param>
        /// <param name="MeanSimilarity">Of the members to the keeper.</param>
        /// <param name="Unlike">Members that both match the keeper but not each other.</param>
        public sealed record Found(List<int> Members, double MeanSimilarity, List<(int A, int B)> Unlike);

        /// <param name="pickKeeper">Chooses which of these files to keep.</param>
        /// <param name="compare">Similarity of a pair that is not among <paramref name="edges"/>, null when too low.</param>
        public static List<Found> Group(int count, IReadOnlyList<SimilarEdge> edges, Func<IReadOnlyList<int>, int> pickKeeper,
            Func<int, int, double?> compare, CancellationToken token = default)
        {
            var known = new Dictionary<(int, int), double>();
            foreach (var e in edges) known[(Math.Min(e.A, e.B), Math.Max(e.A, e.B))] = e.Similarity;

            var groups = new List<Found>();
            foreach (var linked in Linked(count, edges))
            {
                bool ask = linked.Count <= MaxCompared;
                double? Similarity(int a, int b, bool mayAsk) =>
                    known.TryGetValue((Math.Min(a, b), Math.Max(a, b)), out double s) ? s : mayAsk ? compare(a, b) : null;

                var left = linked;
                while (left.Count > 1)
                {
                    token.ThrowIfCancellationRequested();
                    int keeper = pickKeeper(left);
                    var members = new List<int> { keeper };
                    double total = 0;
                    foreach (int i in left)
                        if (i != keeper && Similarity(keeper, i, ask) is { } s)
                        {
                            members.Add(i);
                            total += s;
                        }
                    left = left.Except(members).ToList();
                    if (members.Count < 2) continue;

                    var unlike = new List<(int, int)>();
                    for (int a = 1; a < members.Count; a++)
                        for (int b = a + 1; b < members.Count; b++)
                            if (Similarity(members[a], members[b], members.Count <= MaxCrossCompared) == null) unlike.Add((members[a], members[b]));
                    groups.Add(new Found(members, total / (members.Count - 1), unlike));
                }
            }
            return groups;
        }

        /// <summary>Files connected by any chain of pairs: whatever ends up in one group is inside one of these.</summary>
        private static List<List<int>> Linked(int count, IReadOnlyList<SimilarEdge> edges)
        {
            var parent = Enumerable.Range(0, count).ToArray();
            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }

            foreach (var e in edges)
            {
                int a = Find(e.A), b = Find(e.B);
                if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
            }
            return edges.SelectMany(e => new[] { e.A, e.B }).Distinct().OrderBy(i => i).GroupBy(Find).Select(g => g.ToList()).ToList();
        }
    }
}
