using System.Numerics;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// One way of laying two videos side by side: a hash per frame of each (whole, mirrored or cropped), and optionally
    /// the hashes of each frame's four quarters, for a picture with a logo or subtitles over part of it.
    /// </summary>
    public sealed record MomentRow(ulong[] Left, ulong[] Right, ulong[]? LeftQuarters = null, ulong[]? RightQuarters = null);

    /// <summary>Where two videos show the same thing: the second in each one at which that stretch begins.</summary>
    public readonly record struct SharedMoment(double LeftSeconds, double RightSeconds)
    {
        /// <summary>Same value <see cref="MediaSignature.FlatFrame"/> has: a blank frame, which matches nothing.</summary>
        private const ulong Flat = ulong.MaxValue;

        internal const int Tolerance = 12;     // differing bits (of 64) for two frames to still be the same picture
        internal const int QuarterTolerance = 10;
        private const int MinFrames = 4;       // fewer agreeing frames than this is chance
        private const int RunLength = 3;       // the stretch starts where this many frames in a row agree

        /// <summary>
        /// Slides one row of frame hashes over the other (both taken <paramref name="framesPerSecond"/> times a
        /// second) and returns where the best overlap begins. <paramref name="rightMirrored"/> are the right video's
        /// frames flipped, for a mirrored copy. Null when the two share nothing that can be seen.
        /// </summary>
        public static SharedMoment? Find(ulong[] left, ulong[] right, ulong[] rightMirrored, double framesPerSecond) =>
            Find(new[] { new MomentRow(left, right), new MomentRow(left, rightMirrored) }, framesPerSecond);

        /// <summary>The same over several ways of comparing the two; the one with the most agreement decides.</summary>
        public static SharedMoment? Find(IReadOnlyList<MomentRow> rows, double framesPerSecond)
        {
            if (framesPerSecond <= 0) return null;

            var results = new (long Score, int Offset)[rows.Count];
            Parallel.For(0, rows.Count, r => results[r] = Slide(rows[r]));

            int best = -1;
            for (int r = 0; r < results.Length; r++)
                if (results[r].Score > (best < 0 ? 0 : results[best].Score)) best = r;
            if (best < 0) return null;

            var row = rows[best];
            int offset = results[best].Offset;
            int first = Math.Max(0, -offset), end = Math.Min(row.Left.Length, row.Right.Length - offset);
            int start = first, run = 0;
            for (int i = first; i < end; i++)
            {
                run = Agreement(row, i, i + offset) > 0 ? run + 1 : 0;
                if (run == RunLength) { start = i - RunLength + 1; break; }
            }
            return new SharedMoment(start / framesPerSecond, (start + offset) / framesPerSecond);
        }

        private static (long Score, int Offset) Slide(MomentRow row)
        {
            long bestScore = 0;
            int bestOffset = 0;
            for (int offset = -(row.Left.Length - 1); offset < row.Right.Length; offset++)
            {
                long score = 0;
                int matched = 0;
                int to = Math.Min(row.Left.Length, row.Right.Length - offset);
                for (int i = Math.Max(0, -offset); i < to; i++)
                {
                    int agreement = Agreement(row, i, i + offset);
                    if (agreement == 0) continue;
                    matched++;
                    score += agreement;
                }
                if (matched < MinFrames) continue;
                // Equal scores (a picture that hardly moves): the smallest shift.
                if (score > bestScore || (score == bestScore && Math.Abs(offset) < Math.Abs(bestOffset)))
                {
                    bestScore = score;
                    bestOffset = offset;
                }
            }
            return (bestScore, bestOffset);
        }

        /// <summary>0 = different pictures; higher = closer.</summary>
        internal static int Agreement(MomentRow row, int left, int right)
        {
            ulong a = row.Left[left], b = row.Right[right];
            if (a == Flat || b == Flat) return 0;
            int distance = BitOperations.PopCount(a ^ b);
            if (distance <= Tolerance) return Tolerance + 1 - distance;
            if (row.LeftQuarters == null || row.RightQuarters == null) return 0;

            int same = 0, apart = 0;
            for (int q = 0; q < 4; q++)
            {
                ulong x = row.LeftQuarters[left * 4 + q], y = row.RightQuarters[right * 4 + q];
                int ones = BitOperations.PopCount(x);
                if (ones is < 12 or > 52) continue;   // a plain quarter looks alike in every video
                int off = BitOperations.PopCount(x ^ y);
                if (off > QuarterTolerance) continue;
                same++;
                apart += off;
            }
            return same >= 3 ? QuarterTolerance + 1 - apart / same : 0;
        }
    }
}
