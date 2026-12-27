using System.Numerics;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>The rules for finding a short clip inside a long file, and the picture half of the search.</summary>
    public static class ClipSearch
    {
        /// <summary>The long file must be at least this many times the clip; closer lengths are the normal scan's job.</summary>
        public const double MinLengthRatio = 2;
        public const double MinClipSeconds = 10;

        /// <summary>Share of the clip's sound that must be found in the long file.</summary>
        public const double MinSoundCoverage = 0.6;

        private const double MinPictureCoverage = 0.8;
        private const int MinPictureFrames = 8;      // fewer agreeing frames than this is chance
        private const int MinDifferentFrames = 4;    // a still or black picture matches anywhere

        public static bool IsClipLength(double clipSeconds, double longSeconds) =>
            clipSeconds >= MinClipSeconds && longSeconds >= clipSeconds * MinLengthRatio;

        /// <summary>
        /// Slides the clip's frame hashes along the long video's (both sampled at the same rate) and returns the
        /// frame where the clip starts and the share of it that agrees there; null when it is not in it.
        /// </summary>
        public static (int Start, double Coverage)? FindFrames(ulong[] clip, ulong[] longer, int tolerance)
        {
            const ulong flat = ulong.MaxValue;   // MediaSignature.FlatFrame: blank, matches nothing
            var usableFrames = clip.Where(h => h != flat).ToArray();
            if (usableFrames.Length < MinPictureFrames || usableFrames.Distinct().Count() < MinDifferentFrames) return null;

            int bestStart = -1, bestMatched = 0;
            long bestDistance = long.MaxValue;
            for (int start = 0; start <= longer.Length - clip.Length; start++)
            {
                int matched = 0;
                long distance = 0;
                for (int i = 0; i < clip.Length; i++)
                {
                    if (clip[i] == flat || longer[start + i] == flat) continue;
                    int d = BitOperations.PopCount(clip[i] ^ longer[start + i]);
                    if (d > tolerance) continue;
                    matched++;
                    distance += d;
                }
                if (matched > bestMatched || (matched == bestMatched && distance < bestDistance))
                {
                    bestStart = start;
                    bestMatched = matched;
                    bestDistance = distance;
                }
            }

            double coverage = (double)bestMatched / usableFrames.Length;
            return bestStart >= 0 && bestMatched >= MinPictureFrames && coverage >= MinPictureCoverage ? (bestStart, coverage) : null;
        }
    }
}
