using Smart_Tools.WPF.Models;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The optional pass for short clips inside long videos or recordings. The normal scan samples a long file too
    /// thinly to see a short part of it, so its whole sound is compared here (cheap, and it gives the position) and,
    /// for videos whose sound doesn't match, all the frames that are stored whole.
    /// </summary>
    public sealed partial class SimilarManager
    {
        private const double ClipFramesPerSecond = 4, ClipMostFrames = 1200, ClipFramesPerBatch = 200_000;
        private const double MinClipShare = 0.55;            // share of the looked-at moments that must agree
        private const int ClipMaxSeconds = 3 * 3600;

        private readonly record struct ClipHit(int Clip, double StartSeconds, double Similarity, bool OtherSpeed = false);

        /// <summary>
        /// For each long file among <paramref name="candidates"/>, which of the shorter ones are a part of it and
        /// where they start. A clip is reported once, in the longest file that has it.
        /// </summary>
        private async Task<List<(int Long, List<ClipHit> Hits)>> FindClipsAsync(
            IReadOnlyList<FileInfo> files, MediaSignature?[] sigs, IReadOnlyList<int> candidates, MediaKind kind, IReadOnlyList<AudioMatch> sounds,
            SimilarFingerprintCache? cache, LookStore known, int parallelism, Action<int, int, string> onProgress, CancellationToken token)
        {
            double Seconds(int i) => sigs[i]!.DurationSeconds;

            var byLength = candidates.OrderByDescending(Seconds).ToList();
            var longs = byLength.Where(l => byLength.Any(c => ClipSearch.IsClipLength(Seconds(c), Seconds(l)))).ToList();
            var found = new Dictionary<int, List<ClipHit>>();
            var taken = new HashSet<int>();

            if (kind == MediaKind.Video && longs.Count > 0) sounds = await VideoSoundsAsync(files, byLength, cache, parallelism, onProgress, token).ConfigureAwait(false);
            var heard = sounds.Where(m => m.Similarity >= ClipSearch.MinSoundCoverage * 100).ToLookup(m => m.B);

            // Sound first: it is cheap, exact, and kept in the cache.
            foreach (int longer in longs)
            {
                var hits = heard[longer].Where(m => ClipSearch.IsClipLength(Seconds(m.A), Seconds(longer)) && taken.Add(m.A))
                    .Select(m => new ClipHit(m.A, Math.Max(0, m.Line.At(0)), m.Similarity, m.OtherSpeed)).ToList();
                if (hits.Count > 0) found[longer] = hits;
            }

            // No sound, replaced sound or a silent clip: look at the pictures.
            if (kind == MediaKind.Video)
                foreach (var (longer, hit) in await ClipsByPictureAsync(files, sigs, byLength.Where(c => !taken.Contains(c)).ToList(), longs, known, parallelism, onProgress, token).ConfigureAwait(false))
                    (found.TryGetValue(longer, out var hits) ? hits : found[longer] = []).Add(hit);
            Log.Info($"Clips: {found.Sum(f => f.Value.Count)} in {found.Count} of {longs.Count} long files");
            return found.OrderByDescending(f => Seconds(f.Key)).Select(f => (f.Key, f.Value)).ToList();
        }

        /// <summary>The soundtracks of these videos compared with each other. Each is read once and kept in the cache, also when there is nothing to hear.</summary>
        private async Task<List<AudioMatch>> VideoSoundsAsync(IReadOnlyList<FileInfo> files, IReadOnlyList<int> videos, SimilarFingerprintCache? cache, int parallelism,
            Action<int, int, string> onProgress, CancellationToken token)
        {
            const string part = "sound";
            var sounds = new AudioSketch?[files.Count];
            int done = 0;
            await Parallel.ForEachAsync(videos, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token }, async (i, ct) =>
            {
                var sig = cache?.TryGet(files[i], part);
                if (!CacheUsable(sig, MediaKind.Audio))
                {
                    sig = await AudioSignatureAsync(files[i].FullName, ct).ConfigureAwait(false) ?? new MediaSignature { Kind = MediaKind.Audio, Sound = new AudioSketch() };
                    cache?.Put(files[i], sig, part);
                }
                sounds[i] = sig!.Sound;
                onProgress(Interlocked.Increment(ref done), videos.Count, files[i].FullName);
            }).ConfigureAwait(false);
            return AudioMatcher.Find(sounds, ClipSearch.MinSoundCoverage * 100, null, token);
        }
    }
}
