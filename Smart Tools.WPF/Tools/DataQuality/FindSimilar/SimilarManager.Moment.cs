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
        /// </summary>
        internal static async Task<SharedMoment?> FindSharedMomentAsync(string left, string right, double longestSeconds, CancellationToken token)
        {
            if (!FfmpegAvailable) return null;

            double rate = longestSeconds > 0 ? Math.Clamp(MomentMaxFrames / longestSeconds, 1, MomentMaxFramesPerSecond) : 4;
            var a = await MomentFramesAsync(left, rate, token).ConfigureAwait(false);
            var b = await MomentFramesAsync(right, rate, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (a == null || b == null) return null;

            return await Task.Run(() => SharedMoment.Find(a.Frames, b.Frames, b.FramesMirror, rate), token).ConfigureAwait(false);
        }

        private static async Task<MediaSignature?> MomentFramesAsync(string path, double rate, CancellationToken token)
        {
            string size = SimilarHashing.PHashSize.ToString(CultureInfo.InvariantCulture);
            byte[] raw = await RunForBytesAsync(FfmpegExe, new[]
            {
                "-threads", "2", "-i", path, "-an", "-sn", "-dn",
                "-vf", $"fps={rate.ToString("0.####", CultureInfo.InvariantCulture)},scale={size}:{size}:flags=area,format=gray",
                "-f", "rawvideo", "-pix_fmt", "gray", "-",
            }, token, DecodeTimeout).ConfigureAwait(false);

            return SimilarVideoEngine.FromRawFrames(raw, 0, 0, 0, 1);
        }
    }
}
