namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The plain frames of a number of videos, and the quarters of those frames, to find which of them have a frame like
    /// some version (as it is, mirrored, cropped) of another video's.
    /// </summary>
    internal sealed class SimilarVideoIndex
    {
        private const int FramesPerBlock = 400_000;      // in one index: about 130 MB
        private const int FewFrames = 64;

        private readonly FrameHashIndex _whole;
        private readonly FrameHashIndex[] _quarters;

        public SimilarVideoIndex(IReadOnlyList<MediaSignature?> videos)
        {
            _whole = new FrameHashIndex(videos.Select(s => s?.Frames).ToList(), h => h == MediaSignature.FlatFrame);
            _quarters = Enumerable.Range(0, 4).Select(q => new FrameHashIndex(videos.Select(s => QuarterRow(s, q)).ToList(), h => !UsableQuarter(h))).ToArray();
        }

        /// <summary>Splits a long list so that no index gets larger than fits in memory comfortably.</summary>
        public static List<(int First, int Last)> Blocks(IReadOnlyList<MediaSignature?> videos)
        {
            var blocks = new List<(int First, int Last)>();
            for (int first = 0, i = 0, frames = 0; i < videos.Count; i++)
            {
                frames += videos[i]?.Frames.Length ?? 0;
                if (frames < FramesPerBlock && i < videos.Count - 1) continue;
                blocks.Add((first, i + 1));
                (first, frames) = (i + 1, 0);
            }
            return blocks;
        }

        /// <summary>
        /// The videos in this index with a frame like one of <paramref name="s"/>, and which versions of s that was: bit 0
        /// plain, 1 mirrored, 2.. the crop windows.
        /// </summary>
        public List<(int Video, uint Versions)> Partners(MediaSignature s)
        {
            if (s.Frames.Length == 0) return [];
            var versions = new Dictionary<int, uint>();
            var hit = new List<int>();
            bool wide = s.Frames.Length <= FewFrames;
            int slots = s.FrameZoom.Length / s.Frames.Length;
            for (int version = 0; version < 2 + slots; version++)
            {
                ulong before = MediaSignature.FlatFrame;
                for (int f = 0; f < s.Frames.Length; f++)
                {
                    if (s.Frames[f] == MediaSignature.FlatFrame) continue;
                    ulong h = version switch { 0 => s.Frames[f], 1 => s.FramesMirror[f], _ => s.FrameZoom[f * slots + version - 2] };
                    if (h != before) _whole.Find(h, SharedMoment.Tolerance, wide, hit);
                    before = h;
                }
                Mark(version);
            }
            for (int q = 0; q < s.FrameQuads.Length; q++)
            {
                if (UsableQuarter(s.FrameQuads[q]) && (q < 8 || s.FrameQuads[q] != s.FrameQuads[q - 8])) _quarters[q % 4].Find(s.FrameQuads[q], SharedMoment.QuarterTolerance, false, hit);
                if (q % 4 == 3) Mark(q % 8 / 4);
            }
            return versions.Select(v => (v.Key, v.Value)).ToList();

            void Mark(int version)
            {
                foreach (int video in hit) versions[video] = versions.GetValueOrDefault(video) | 1u << version;
                hit.Clear();
            }
        }

        private static ulong[]? QuarterRow(MediaSignature? s, int quarter) =>
            s != null && s.FrameQuads.Length == s.Frames.Length * 8 ? Enumerable.Range(0, s.Frames.Length).Select(f => s.FrameQuads[f * 8 + quarter]).ToArray() : null;

        /// <summary>A quarter with real structure (flat ones all hash alike and prove nothing).</summary>
        private static bool UsableQuarter(ulong h) => System.Numerics.BitOperations.PopCount(h) is >= 12 and <= 52;
    }
}
