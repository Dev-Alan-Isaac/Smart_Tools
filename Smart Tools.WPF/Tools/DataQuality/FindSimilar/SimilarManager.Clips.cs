using Smart_Tools.WPF.Models;
using SoundFingerprinting.Builder;
using SoundFingerprinting.Data;
using SoundFingerprinting.InMemory;
using System.Globalization;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The optional pass for short clips inside long videos or recordings. The normal scan samples a long file too
    /// thinly to see a short part of it, so each long file is read here in full: its sound first (cheap, and it gives
    /// the position), then, for videos whose sound doesn't match, two pictures a second.
    /// </summary>
    public sealed partial class SimilarManager
    {
        private const double ClipFramesPerSecond = 2;
        private const int ClipPictureTolerance = 10;         // differing bits of 64
        private const int ClipMaxSeconds = 3 * 3600;         // sound is held in memory: about 250 MB per 3 hours

        private readonly record struct ClipHit(int Clip, double StartSeconds, double Similarity);

        /// <summary>
        /// For each long file among <paramref name="candidates"/>, which of the shorter ones are a part of it and
        /// where they start. A clip is reported once, in the longest file that has it.
        /// </summary>
        private static async Task<List<(int Long, List<ClipHit> Hits)>> FindClipsAsync(
            IReadOnlyList<FileInfo> files, MediaSignature?[] sigs, IReadOnlyList<int> candidates, MediaKind kind,
            Action<int, int, string> onProgress, CancellationToken token)
        {
            double Seconds(int i) => sigs[i]!.DurationSeconds;

            var byLength = candidates.OrderByDescending(Seconds).ToList();
            var longs = byLength.Where(l => byLength.Any(c => ClipSearch.IsClipLength(Seconds(c), Seconds(l)))).ToList();
            var found = new List<(int, List<ClipHit>)>();
            var taken = new HashSet<int>();
            var clipSound = new Dictionary<int, (AVHashes? Hashes, double Seconds)>();
            var clipPictures = new Dictionary<int, MediaSignature?>();

            for (int n = 0; n < longs.Count; n++)
            {
                token.ThrowIfCancellationRequested();
                int longer = longs[n];
                if (taken.Contains(longer)) continue;
                onProgress(n, longs.Count, files[longer].FullName);

                var left = byLength.Where(c => !taken.Contains(c) && ClipSearch.IsClipLength(Seconds(c), Seconds(longer))).ToList();
                if (left.Count == 0) continue;
                var hits = new List<ClipHit>();

                var track = await ClipSoundAsync(files[longer].FullName, token).ConfigureAwait(false);
                if (track.Hashes != null)
                {
                    var model = new InMemoryModelService();
                    await model.InsertAsync(new TrackInfo("long", "long", "", MediaType.Audio), track.Hashes, token).ConfigureAwait(false);
                    foreach (int clip in left)
                    {
                        if (!clipSound.TryGetValue(clip, out var sound))
                            clipSound[clip] = sound = await ClipSoundAsync(files[clip].FullName, token).ConfigureAwait(false);
                        if (sound.Hashes == null) continue;

                        var result = await QueryCommandBuilder.Instance.BuildQueryCommand()
                            .From(sound.Hashes).UsingServices(model).Query(token).ConfigureAwait(false);
                        var match = result.Audio?.ResultEntries?.OrderByDescending(r => r.Coverage.TrackCoverageWithPermittedGapsLength).FirstOrDefault();
                        if (match == null) continue;
                        double coverage = Math.Min(1, match.Coverage.TrackCoverageWithPermittedGapsLength / sound.Seconds);
                        if (coverage < ClipSearch.MinSoundCoverage) continue;
                        hits.Add(new ClipHit(clip, Math.Max(0, match.TrackMatchStartsAt - match.QueryMatchStartsAt), coverage * 100));
                    }
                }

                // No sound, replaced sound or a silent clip: look at the pictures. The long video is read only if needed.
                var unheard = left.Where(c => hits.All(h => h.Clip != c)).ToList();
                if (kind == MediaKind.Video && unheard.Count > 0)
                {
                    var whole = await ClipPicturesAsync(files[longer].FullName, Seconds(longer), token).ConfigureAwait(false);
                    foreach (int clip in unheard)
                    {
                        if (whole == null) break;
                        if (!clipPictures.TryGetValue(clip, out var pictures))
                            clipPictures[clip] = pictures = await ClipPicturesAsync(files[clip].FullName, Seconds(clip), token).ConfigureAwait(false);
                        if (pictures == null) continue;

                        var plain = ClipSearch.FindFrames(pictures.Frames, whole.Frames, ClipPictureTolerance);
                        var mirrored = ClipSearch.FindFrames(pictures.FramesMirror, whole.Frames, ClipPictureTolerance);
                        var best = plain is { } p && (mirrored is not { } m || p.Coverage >= m.Coverage) ? plain : mirrored;
                        if (best is { } b) hits.Add(new ClipHit(clip, b.Start / ClipFramesPerSecond, b.Coverage * 100));
                    }
                }

                if (hits.Count == 0) continue;
                foreach (var hit in hits) taken.Add(hit.Clip);
                taken.Add(longer);
                found.Add((longer, hits));
                Log.Info($"Clips found in {files[longer].FullName}: {hits.Count}");
            }
            return found;
        }

        /// <summary>The whole soundtrack's fingerprint and how many seconds were read; no hashes when there is no sound.</summary>
        private static async Task<(AVHashes? Hashes, double Seconds)> ClipSoundAsync(string path, CancellationToken token)
        {
            byte[] pcm = await RunForBytesAsync(FfmpegExe, new[]
            {
                "-i", path, "-vn", "-sn", "-dn",
                "-t", ClipMaxSeconds.ToString(CultureInfo.InvariantCulture),
                "-ac", "1", "-ar", SimilarAudioEngine.SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "f32le", "-",
            }, token, ClipDecodeLimit).ConfigureAwait(false);

            var samples = new float[pcm.Length / sizeof(float)];
            Buffer.BlockCopy(pcm, 0, samples, 0, samples.Length * sizeof(float));
            var hashes = await SimilarAudioEngine.HashAsync(samples, path).ConfigureAwait(false);
            return (hashes, (double)samples.Length / SimilarAudioEngine.SampleRate);
        }

        private static readonly TimeSpan ClipDecodeLimit = TimeSpan.FromMinutes(20);

        private static async Task<MediaSignature?> ClipPicturesAsync(string path, double seconds, CancellationToken token)
        {
            string size = SimilarHashing.PHashSize.ToString(CultureInfo.InvariantCulture);
            byte[] raw = await RunForBytesAsync(FfmpegExe, new[]
            {
                "-i", path, "-an", "-sn", "-dn",
                "-t", ClipMaxSeconds.ToString(CultureInfo.InvariantCulture),
                "-vf", $"fps={ClipFramesPerSecond.ToString(CultureInfo.InvariantCulture)},scale={size}:{size}:flags=area,format=gray",
                "-f", "rawvideo", "-pix_fmt", "gray", "-",
            }, token, ClipDecodeLimit).ConfigureAwait(false);
            return SimilarVideoEngine.FromRawFrames(raw, seconds, 0, 0, 1);
        }
    }
}
