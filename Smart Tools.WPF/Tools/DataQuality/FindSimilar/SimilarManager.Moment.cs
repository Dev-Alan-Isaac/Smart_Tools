using System.Globalization;

namespace Smart_Tools.WPF.Controllers
{
    public sealed partial class SimilarManager
    {
        private const double MomentMaxFramesPerSecond = 8;
        private const double MomentMaxFrames = 4800;

        /// <summary>
        /// Where two similar videos show the same thing, for the compare view. The scan's signatures are too coarse
        /// for this (a second or more between frames), so both files are read again with ffmpeg, several frames a
        /// second (fewer for long videos). Null when ffmpeg is missing, a file can't be read or nothing lines up.
        /// <paramref name="progress"/> gets 0..1 while the two are read; nothing is reported when a length is unknown.
        /// </summary>
        internal static async Task<MomentResult> FindSharedMomentAsync(
            string left, string right, double leftSeconds, double rightSeconds, IProgress<double>? progress, CancellationToken token)
        {
            if (!FfmpegAvailable) return default;

            double longestSeconds = Math.Max(leftSeconds, rightSeconds);
            double rate = longestSeconds > 0 ? Math.Clamp(MomentMaxFrames / longestSeconds, 1, MomentMaxFramesPerSecond) : 4;
            // The output size is known in advance (frames x bytes), so what has arrived says how far along it is.
            double frameBytes = SimilarVideoEngine.LargeFrameSide * SimilarVideoEngine.LargeFrameSide;
            double leftBytes = leftSeconds * rate * frameBytes, rightBytes = rightSeconds * rate * frameBytes;
            bool known = leftSeconds > 0 && rightSeconds > 0;
            Action<long>? Report(double before) => !known || progress == null
                ? null
                : bytes => progress.Report(Math.Min(1, (before + bytes) / (leftBytes + rightBytes)));

            var a = await MomentFramesAsync(left, rate, leftSeconds, Report(0), token).ConfigureAwait(false);
            var b = await MomentFramesAsync(right, rate, rightSeconds, Report(leftBytes), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (a == null || b == null) return default;

            var moment = await Task.Run(() => SharedMoment.Find(SimilarVideoEngine.MomentRows(a, b), rate), token).ConfigureAwait(false);
            // A picture changed too much (a frame around it, heavy effects) often still has its own sound.
            moment ??= await MomentFromSoundAsync(left, right, token).ConfigureAwait(false);
            return new MomentResult(true, moment);
        }

        /// <summary>Where the two soundtracks line up, or null when one has none or they differ.</summary>
        private static async Task<SharedMoment?> MomentFromSoundAsync(string left, string right, CancellationToken token)
        {
            var a = await AudioSignatureAsync(left, token).ConfigureAwait(false);
            var b = await AudioSignatureAsync(right, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (a?.Sound == null || b?.Sound == null) return null;
            var match = AudioMatcher.Find([a.Sound, b.Sound], 0, null, token).FirstOrDefault();
            if (match == null) return null;
            double shorter = Math.Max(0, match.Line.From), longer = Math.Max(0, match.Line.At(shorter));
            return match.A == 0 ? new SharedMoment(shorter, longer) : new SharedMoment(longer, shorter);
        }

        private static async Task<MediaSignature?> MomentFramesAsync(string path, double rate, double seconds, Action<long>? onBytes, CancellationToken token)
        {
            string size = SimilarVideoEngine.LargeFrameSide.ToString(CultureInfo.InvariantCulture);
            // Every frame is decoded, so a long video needs longer than the usual limit: allow up to its own length.
            var limit = TimeSpan.FromSeconds(Math.Max(DecodeTimeout.TotalSeconds, seconds));
            byte[] raw = await RunForBytesAsync(FfmpegExe, new[]
            {
                "-i", path, "-an", "-sn", "-dn",
                "-vf", $"fps={rate.ToString("0.####", CultureInfo.InvariantCulture)},scale={size}:{size}:flags=area,format=gray",
                "-f", "rawvideo", "-pix_fmt", "gray", "-",
            }, token, limit, onBytes).ConfigureAwait(false);

            return await Task.Run(() => SimilarVideoEngine.FromLargeFrames(raw, token), token).ConfigureAwait(false);
        }
    }
}
