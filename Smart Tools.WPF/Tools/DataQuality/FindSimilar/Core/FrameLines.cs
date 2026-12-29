namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Where a shorter video may lie in a longer one, from a few frames of each taken at any times. It only suggests:
    /// the frames are sparse and their hashes coarse, so what comes out still has to be checked in the pictures.
    /// </summary>
    public static class FrameLines
    {
        /// <summary>A frame that looks like this many times its fair share of the other video's is a still picture: it says nothing about time.</summary>
        private const double MostPartners = 0.2;
        private const int DifferentPicture = 6;       // differing bits (of 64)

        /// <param name="rows">Ways of comparing (plain, mirrored, cropped); the shorter video is on the left.</param>
        /// <param name="tolerance">Seconds a match may be off: half the time between two frames of the more finely read video, or more.</param>
        /// <param name="minMatches">Frames that must agree at the usual speed. Other speeds need two more: any two frames lie on some line.</param>
        /// <param name="everyRow">False: the lines of the way of comparing that fits best, together one placement (several when the video was re-cut). True: the best lines of all ways, each a placement of its own.</param>
        /// <param name="least">Of no use to the caller with fewer moments in all: a way of comparing that can't give that many is passed over.</param>
        /// <param name="scenes">The agreeing moments must show at least so many different pictures: among thousands of videos some scene always looks like another.</param>
        public static List<TimeLine> Find(IReadOnlyList<MomentRow> rows, IReadOnlyList<double> shorter, IReadOnlyList<double> longer,
            double tolerance, int minMatches, int maxLines, bool everyRow = false, int least = 0, int scenes = 0, CancellationToken token = default)
        {
            var best = new List<TimeLine>();
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                var matches = Matches(row, shorter, longer);
                if (matches.Count < Math.Max(minMatches, least) || matches.DistinctBy(m => m.Query).Count() < least) continue;
                var lines = LineFit.Find(matches, tolerance, minMatches, maxLines, 1, 1, token);
                if (matches.Count >= minMatches + 2)
                    lines.AddRange(LineFit.Find(matches, tolerance, minMatches + 2, maxLines, token: token).Where(l => l.Speed != 1));

                // A still scene fits many speeds. The usual one wins unless another explains clearly more.
                int usual = lines.Where(l => l.Speed == 1).Select(l => l.Matches).DefaultIfEmpty().Max();
                var kept = lines.Where(l => l.Speed == 1 || l.Matches > usual * 1.3).OrderByDescending(l => l.Matches).Take(maxLines).ToList();
                if (scenes > 0 && Scenes(row, shorter, matches.Where(m => kept.Any(line => Math.Abs(m.Target - line.At(m.Query)) <= tolerance)).Select(m => m.Query).ToHashSet()) < scenes) continue;
                if (everyRow)
                {
                    foreach (var line in kept)
                        if (!best.Any(b => Math.Abs(b.At(0) - line.At(0)) < 1 && b.Matches >= line.Matches)) best.Add(line);
                    continue;
                }
                kept.RemoveAll(l => l.Matches * 3 < kept[0].Matches);   // chance, beside the real one
                if (kept.Sum(l => l.Matches) > best.Sum(l => l.Matches)) best = kept;
            }
            return best.OrderByDescending(l => l.Matches).Take(maxLines).ToList();
        }

        private static int Scenes(MomentRow row, IReadOnlyList<double> shorter, HashSet<double> moments)
        {
            var different = new List<ulong>();
            for (int i = 0; i < shorter.Count; i++)
                if (moments.Contains(shorter[i]) && different.All(h => System.Numerics.BitOperations.PopCount(h ^ row.Left[i]) > DifferentPicture)) different.Add(row.Left[i]);
            return different.Count;
        }

        private static List<TimeMatch> Matches(MomentRow row, IReadOnlyList<double> shorter, IReadOnlyList<double> longer)
        {
            var matches = new List<TimeMatch>();
            if (row.Left.Length != shorter.Count || row.Right.Length != longer.Count) return matches;
            int most = Math.Max(3, (int)(row.Right.Length * MostPartners));
            for (int i = 0; i < row.Left.Length; i++)
            {
                int first = matches.Count;
                for (int j = 0; j < row.Right.Length; j++)
                    if (SharedMoment.Agreement(row, i, j) > 0) matches.Add(new TimeMatch(shorter[i], longer[j]));
                if (matches.Count - first > most) matches.RemoveRange(first, matches.Count - first);
            }
            return matches;
        }
    }
}
