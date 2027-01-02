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

        /// <param name="quarters">False leaves out the quarters of the frames, which are for logos and other overlays.</param>
        public SimilarVideoIndex(IReadOnlyList<MediaSignature?> videos, bool quarters = true)
        {
            _whole = new FrameHashIndex(videos.Select(s => s?.Frames).ToList(), h => h == MediaSignature.FlatFrame);
            _quarters = !quarters ? [] : Enumerable.Range(0, 4).Select(q => new FrameHashIndex(videos.Select(s => QuarterRow(s, q)).ToList(), h => !UsableQuarter(h))).ToArray();
        }

        /// <summary>Splits a long list so that no index gets larger than fits in memory comfortably.</summary>
        /// <param name="own">A new block starts here, so that the files of earlier scans from this index on need not be looked up among each other.</param>
        public static List<(int First, int Last)> Blocks(IReadOnlyList<MediaSignature?> videos, int own = int.MaxValue)
        {
            var blocks = new List<(int First, int Last)>();
            for (int first = 0, i = 0, frames = 0; i < videos.Count; i++)
            {
                frames += videos[i]?.Frames.Length ?? 0;
                if (frames < FramesPerBlock && i < videos.Count - 1 && i + 1 != own) continue;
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
            for (int q = 0; _quarters.Length > 0 && q < s.FrameQuads.Length; q++)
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

        /// <summary>
        /// The videos in this index that share pictures with <paramref name="s"/>, and how many of its frames were found there
        /// in the best way of comparing (plain, mirrored or one crop window). Quarters are not looked at.
        /// </summary>
        public List<(int Video, int Frames)> Shared(MediaSignature s, int tolerance)
        {
            if (s.Frames.Length == 0) return [];
            var best = new Dictionary<int, int>();
            var counts = new Dictionary<int, int>();
            var hit = new List<int>();
            bool wide = s.Frames.Length <= FewFrames;
            int slots = s.FrameZoom.Length / s.Frames.Length;
            for (int version = 0; version < 2 + slots; version++)
            {
                counts.Clear();
                ulong before = MediaSignature.FlatFrame;
                for (int f = 0; f < s.Frames.Length; f++)
                {
                    if (s.Frames[f] == MediaSignature.FlatFrame) continue;
                    ulong h = version switch { 0 => s.Frames[f], 1 => s.FramesMirror[f], _ => s.FrameZoom[f * slots + version - 2] };
                    if (h == before) continue;
                    before = h;
                    _whole.Find(h, tolerance, wide, hit);
                    foreach (int video in hit.Distinct()) counts[video] = counts.GetValueOrDefault(video) + 1;
                    hit.Clear();
                }
                foreach (var (video, count) in counts) best[video] = Math.Max(best.GetValueOrDefault(video), count);
            }
            return best.Select(b => (b.Key, b.Value)).ToList();
        }

        private static ulong[]? QuarterRow(MediaSignature? s, int quarter) =>
            s != null && s.FrameQuads.Length == s.Frames.Length * 8 ? Enumerable.Range(0, s.Frames.Length).Select(f => s.FrameQuads[f * 8 + quarter]).ToArray() : null;

        /// <summary>A quarter with real structure (flat ones all hash alike and prove nothing).</summary>
        private static bool UsableQuarter(ulong h) => System.Numerics.BitOperations.PopCount(h) is >= 12 and <= 52;
    }
}
