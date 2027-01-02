namespace Smart_Tools.WPF.Controllers
{
    /// <summary>One moment of the shorter file (<paramref name="Query"/>) that looks or sounds like one of the longer (<paramref name="Target"/>), in seconds.</summary>
    public readonly record struct TimeMatch(double Query, double Target);

    /// <summary>
    /// A stretch both files share: second t of the shorter one is second Speed x t + Offset of the longer one.
    /// Speed 1.25 = the shorter file plays 1.25 times as fast. From and To are seconds of the shorter file.
    /// </summary>
    public sealed record TimeLine(double Speed, double Offset, double From, double To, int Matches)
    {
        public double At(double query) => Speed * query + Offset;
    }

    /// <summary>
    /// Finds the straight lines in a cloud of matching moments, most of which may be chance. Every speed on a grid
    /// votes for an offset; the best pair is then refined by least squares on ever closer points. A re-cut file gives
    /// one line per piece.
    /// </summary>
    public static class LineFit
    {
        private const double CoarseSpeedStep = 0.004;
        private const long MaxVotes = 40_000_000;

        /// <summary>
        /// Does the shorter video really play at another speed? With frames seconds apart a line can lean without it: then the
        /// lean must be more than the frames can be off, or be the very one that makes the two lengths fit.
        /// </summary>
        /// <param name="step">Seconds between the frames of the less finely read video.</param>
        public static bool IsOtherSpeed(TimeLine line, double shorterSeconds, double longerSeconds, double step)
        {
            double lean = Math.Abs(line.Speed - 1);
            if (lean <= 0.01) return false;
            double ratio = shorterSeconds > 0 ? longerSeconds / shorterSeconds : 1;
            return lean > 1.1 * step / Math.Max(0.1, line.To - line.From) || ratio > 1.01 && Math.Abs(line.Speed - ratio) <= 0.03 * ratio;
        }

        /// <param name="tolerance">How far, in seconds, a match may lie from the line.</param>
        /// <param name="minMatches">Fewer different moments than this on one line is chance.</param>
        public static List<TimeLine> Find(IReadOnlyList<TimeMatch> matches, double tolerance, int minMatches,
            int maxLines = 1, double minSpeed = 0.5, double maxSpeed = 2, CancellationToken token = default)
        {
            var left = matches.OrderBy(m => m.Query).ThenBy(m => m.Target).ToArray();
            var lines = new List<TimeLine>();
            while (lines.Count < maxLines && left.Length >= minMatches)
            {
                if (Best(left, tolerance, minSpeed, maxSpeed, token) is not { } line || line.Matches < minMatches) break;
                lines.Add(line);
                // A moment that is explained takes its other, chance partners with it.
                var explained = left.Where(m => On(m, line.Speed, line.Offset, tolerance)).Select(m => m.Query).ToHashSet();
                left = left.Where(m => !explained.Contains(m.Query)).ToArray();
            }
            return lines;
        }

        private static bool On(TimeMatch m, double speed, double offset, double tolerance) =>
            Math.Abs(m.Target - speed * m.Query - offset) <= tolerance;

        private static TimeLine? Best(TimeMatch[] points, double tolerance, double minSpeed, double maxSpeed, CancellationToken token)
        {
            // Offsets are counted from the middle of the file, where a slightly wrong speed moves them least.
            double middle = (points[0].Query + points[^1].Query) / 2, half = points[^1].Query - middle;
            double range = Math.Log(maxSpeed / minSpeed);
            double step = half > 0 ? Math.Clamp(tolerance / half, range * points.Length / MaxVotes, CoarseSpeedStep) : CoarseSpeedStep;
            int speeds = (int)Math.Ceiling(range / step) + 1;
            double bin = Math.Max(2 * tolerance, half * step * maxSpeed);

            double lowest = points.Min(p => p.Target) - maxSpeed * half, highest = points.Max(p => p.Target) + maxSpeed * half;
            int bins = (int)((highest - lowest) / bin) + 2;

            var gate = new object();
            int bestVotes = 0;
            double bestSpeed = 1, bestCentre = 0;
            Parallel.For(0, speeds + 1, new ParallelOptions { CancellationToken = token }, () => (Votes: new int[bins], Last: new double[bins]), (n, _, local) =>
            {
                // The last turn is speed 1 itself, which the grid may step over.
                double speed = n == speeds ? 1 : minSpeed * Math.Exp(n * step);
                if (speed < minSpeed || speed > maxSpeed * (1 + step)) return local;
                var (votes, last) = local;
                Array.Clear(votes);
                Array.Fill(last, double.NaN);
                foreach (var p in points)
                {
                    int b = (int)((p.Target - speed * (p.Query - middle) - lowest) / bin);
                    if (last[b] == p.Query) continue;   // one vote per moment, however many partners it has
                    last[b] = p.Query;
                    votes[b]++;
                }
                for (int b = 0; b + 1 < bins; b++)
                {
                    int sum = votes[b] + votes[b + 1];   // a line may sit on the edge of two bins
                    if (sum < bestVotes) continue;
                    lock (gate)
                    {
                        // Equal votes: the speed closest to 1.
                        if (sum < bestVotes || (sum == bestVotes && Math.Abs(Math.Log(speed)) >= Math.Abs(Math.Log(bestSpeed)))) continue;
                        (bestVotes, bestSpeed, bestCentre) = (sum, speed, lowest + (b + 1) * bin);
                    }
                }
                return local;
            }, _ => { });
            if (bestVotes == 0) return null;

            var line = Refine(points, bestSpeed, bestCentre - bestSpeed * middle, bin, tolerance, freeSpeed: true);
            // A short clip can't tell 1.01 from 1. Unchanged speed wins unless it explains clearly less.
            if (line != null && line.Speed != 1)
            {
                double centre = (line.From + line.To) / 2;
                var plain = Refine(points, 1, line.At(centre) - centre, bin, tolerance, freeSpeed: false);
                if (plain != null && plain.Matches >= 0.95 * line.Matches) line = plain;
            }
            return line is { } l && l.Speed >= minSpeed * 0.99 && l.Speed <= maxSpeed * 1.01 ? l : null;
        }

        private static TimeLine? Refine(TimeMatch[] points, double speed, double offset, double reach, double tolerance, bool freeSpeed)
        {
            var near = new List<TimeMatch>();
            for (; ; reach = Math.Max(tolerance, reach / 2))
            {
                near.Clear();
                foreach (var sameMoment in Moments(points))
                {
                    var closest = sameMoment[0];
                    foreach (var m in sameMoment)
                        if (Math.Abs(m.Target - speed * m.Query - offset) < Math.Abs(closest.Target - speed * closest.Query - offset)) closest = m;
                    if (On(closest, speed, offset, reach)) near.Add(closest);
                }
                if (near.Count == 0) return null;
                if (reach <= tolerance) break;

                double q = near.Average(m => m.Query), t = near.Average(m => m.Target), spread = near.Sum(m => (m.Query - q) * (m.Query - q));
                if (freeSpeed && spread > 0) speed = near.Sum(m => (m.Query - q) * (m.Target - t)) / spread;
                offset = t - speed * q;
            }
            return new TimeLine(speed, offset, near[0].Query, near[^1].Query, near.Count);
        }

        /// <summary>The points in runs that share the same moment of the shorter file (they are sorted by it).</summary>
        private static IEnumerable<ArraySegment<TimeMatch>> Moments(TimeMatch[] points)
        {
            for (int start = 0, end; start < points.Length; start = end)
            {
                for (end = start + 1; end < points.Length && points[end].Query == points[start].Query; end++) { }
                yield return new ArraySegment<TimeMatch>(points, start, end - start);
            }
        }
    }
}
