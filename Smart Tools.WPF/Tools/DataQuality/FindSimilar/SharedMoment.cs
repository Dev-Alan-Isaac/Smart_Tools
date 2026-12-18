using System.Numerics;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Where two videos show the same thing: the second in each one at which that stretch begins.</summary>
    public readonly record struct SharedMoment(double LeftSeconds, double RightSeconds)
    {
        /// <summary>Same value <see cref="MediaSignature.FlatFrame"/> has: a blank frame, which matches nothing.</summary>
        private const ulong Flat = ulong.MaxValue;

        private const int Tolerance = 12;      // differing bits (of 64) for two frames to still be the same picture
        private const int MinFrames = 4;       // fewer agreeing frames than this is chance
        private const int RunLength = 3;       // the stretch starts where this many frames in a row agree

        /// <summary>
        /// Slides one row of frame hashes over the other (both taken <paramref name="framesPerSecond"/> times a
        /// second) and returns where the best overlap begins. <paramref name="rightMirrored"/> are the right video's
        /// frames flipped, for a mirrored copy. Null when the two share nothing that can be seen.
        /// </summary>
        public static SharedMoment? Find(ulong[] left, ulong[] right, ulong[] rightMirrored, double framesPerSecond)
        {
            if (framesPerSecond <= 0) return null;

            long bestScore = 0;
            int bestOffset = 0;
            ulong[]? bestRow = null;
            foreach (var row in new[] { right, rightMirrored })
                for (int offset = -(left.Length - 1); offset < row.Length; offset++)
                {
                    long score = 0;
                    int matched = 0;
                    int to = Math.Min(left.Length, row.Length - offset);
                    for (int i = Math.Max(0, -offset); i < to; i++)
                    {
                        if (!Same(left[i], row[i + offset], out int distance)) continue;
                        matched++;
                        score += Tolerance + 1 - distance;
                    }
                    if (matched < MinFrames) continue;
                    // Equal scores (a picture that hardly moves): the smallest shift.
                    if (score > bestScore || (score == bestScore && Math.Abs(offset) < Math.Abs(bestOffset)))
                    {
                        bestScore = score;
                        bestOffset = offset;
                        bestRow = row;
                    }
                }
            if (bestRow == null) return null;

            int first = Math.Max(0, -bestOffset), end = Math.Min(left.Length, bestRow.Length - bestOffset);
            int start = first, run = 0;
            for (int i = first; i < end; i++)
            {
                run = Same(left[i], bestRow[i + bestOffset], out _) ? run + 1 : 0;
                if (run == RunLength) { start = i - RunLength + 1; break; }
            }
            return new SharedMoment(start / framesPerSecond, (start + bestOffset) / framesPerSecond);
        }

        private static bool Same(ulong a, ulong b, out int distance)
        {
            distance = BitOperations.PopCount(a ^ b);
            return a != Flat && b != Flat && distance <= Tolerance;
        }
    }
}
