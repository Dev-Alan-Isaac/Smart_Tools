using System.Globalization;
using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Models
{
    /// <summary>The file type a converted video is written as.</summary>
    public enum VcContainer { Mp4, Mkv, Mov, Webm, Avi }

    /// <summary>How the picture is compressed.</summary>
    public enum VcCodec { H264, H265, Vp9, Av1 }
}

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Which codecs each file type can hold, the quality scale of each codec, the processor encoders, the sound each file type takes,
    /// and whether a video can be copied into a file type as it is (trim only). Moved from the old Convert Files tool. Pure: no I/O.
    /// </summary>
    public static class VideoFormats
    {
        public static string Extension(VcContainer c) => c switch
        {
            VcContainer.Mkv => ".mkv",
            VcContainer.Mov => ".mov",
            VcContainer.Webm => ".webm",
            VcContainer.Avi => ".avi",
            _ => ".mp4",
        };

        /// <summary>FFmpeg's name for the file type (its -f value).</summary>
        public static string Muxer(VcContainer c) => c switch
        {
            VcContainer.Mkv => "matroska",
            VcContainer.Mov => "mov",
            VcContainer.Webm => "webm",
            VcContainer.Avi => "avi",
            _ => "mp4",
        };

        /// <summary>
        /// Codecs each file type can actually hold. Picking any pair (e.g. WebM + H.264 or AVI + AV1) just fails in FFmpeg for every file.
        /// </summary>
        public static IReadOnlyList<VcCodec> CodecsFor(VcContainer c) => c switch
        {
            VcContainer.Webm => new[] { VcCodec.Vp9, VcCodec.Av1 },
            VcContainer.Mov => new[] { VcCodec.H264, VcCodec.H265 },
            VcContainer.Avi => new[] { VcCodec.H264 },
            _ => new[] { VcCodec.H264, VcCodec.H265, VcCodec.Vp9, VcCodec.Av1 },
        };

        /// <summary>The requested codec if the file type allows it, otherwise the file type's first codec.</summary>
        public static VcCodec ResolveCodec(VcContainer c, VcCodec requested)
        {
            var allowed = CodecsFor(c);
            return allowed.Contains(requested) ? requested : allowed[0];
        }

        public static string CodecLabel(VcCodec codec) => codec switch
        {
            VcCodec.H265 => "H.265 (HEVC)",
            VcCodec.Vp9 => "VP9",
            VcCodec.Av1 => "AV1",
            _ => "H.264 (AVC)",
        };

        /// <summary>
        /// The quality number for each codec: the scales differ (x265 CRF 28 looks like x264 CRF 23), so one scale for all makes H.265
        /// files needlessly big and VP9/AV1 ones blurry.
        /// </summary>
        public static int CrfFor(VcCodec codec, VcQuality q) => (codec, q) switch
        {
            (VcCodec.H264, VcQuality.High) => 18,
            (VcCodec.H264, VcQuality.Small) => 28,
            (VcCodec.H264, _) => 23,
            (VcCodec.H265, VcQuality.High) => 20,
            (VcCodec.H265, VcQuality.Small) => 30,
            (VcCodec.H265, _) => 26,
            (VcCodec.Vp9, VcQuality.High) => 24,
            (VcCodec.Vp9, VcQuality.Small) => 40,
            (VcCodec.Vp9, _) => 32,
            (_, VcQuality.High) => 24,
            (_, VcQuality.Small) => 42,
            _ => 32,
        };

        private static string I(int v) => v.ToString(CultureInfo.InvariantCulture);

        /// <summary>The processor encoder for a codec at a quality number. <paramref name="svtAv1"/>: this FFmpeg has the fast SVT-AV1.</summary>
        public static List<string> CpuEncoderArgs(VcCodec codec, int crf, VcContainer container, bool svtAv1)
        {
            switch (codec)
            {
                case VcCodec.H265:
                    var x265 = new List<string> { "-c:v", "libx265", "-preset", "medium", "-crf", I(crf), "-pix_fmt", "yuv420p" };
                    if (container is VcContainer.Mp4 or VcContainer.Mov) x265.AddRange(new[] { "-tag:v", "hvc1" });   // Apple players need this tag
                    return x265;
                case VcCodec.Vp9:
                    // -b:v 0 makes VP9 honour the CRF (without it the CRF is just a cap on a default bitrate)
                    return new() { "-c:v", "libvpx-vp9", "-crf", I(crf), "-b:v", "0", "-row-mt", "1", "-deadline", "good", "-cpu-used", "2", "-pix_fmt", "yuv420p" };
                case VcCodec.Av1:
                    return svtAv1
                        ? new() { "-c:v", "libsvtav1", "-preset", "8", "-crf", I(crf), "-pix_fmt", "yuv420p" }
                        : new() { "-c:v", "libaom-av1", "-crf", I(crf), "-b:v", "0", "-cpu-used", "6", "-row-mt", "1", "-pix_fmt", "yuv420p" };
                default:
                    return new() { "-c:v", "libx264", "-preset", "fast", "-crf", I(crf), "-pix_fmt", "yuv420p" };
            }
        }

        /// <summary>The sound each file type takes (WebM Opus, AVI MP3, the rest AAC) at the chosen size; null when the sound is removed.</summary>
        public static List<string>? AudioArgs(VcContainer c, VcAudio audio)
        {
            if (audio == VcAudio.Remove) return null;
            bool smaller = audio == VcAudio.Smaller;
            string rate = smaller ? "64k" : "128k";
            var args = c switch
            {
                VcContainer.Webm => new List<string> { "-c:a", "libopus", "-b:a", rate },
                VcContainer.Avi => new List<string> { "-c:a", "libmp3lame", "-b:a", rate },
                _ => new List<string> { "-c:a", "aac", "-b:a", rate },
            };
            if (smaller) args.AddRange(new[] { "-ac", "1" });
            return args;
        }

        /// <summary>MP4 and MOV get their index at the front, so they start playing before they are fully downloaded.</summary>
        public static bool FastStart(VcContainer c) => c is VcContainer.Mp4 or VcContainer.Mov;

        /// <summary>Target size encodes H.264 in two passes; it writes MP4, MKV or MOV (the others fall back to MP4).</summary>
        public static VcContainer TargetSizeContainer(VcContainer c) => c is VcContainer.Mp4 or VcContainer.Mkv or VcContainer.Mov ? c : VcContainer.Mp4;

        private static readonly HashSet<string> Mp4Video = new(StringComparer.OrdinalIgnoreCase) { "h264", "hevc", "av1", "mpeg4", "vp9" };
        private static readonly HashSet<string> MovVideo = new(StringComparer.OrdinalIgnoreCase) { "h264", "hevc", "mpeg4", "prores", "mjpeg" };
        private static readonly HashSet<string> Mp4Audio = new(StringComparer.OrdinalIgnoreCase) { "aac", "mp3", "ac3", "eac3", "alac", "opus", "flac" };
        private static readonly HashSet<string> MovAudio = new(StringComparer.OrdinalIgnoreCase) { "aac", "mp3", "ac3", "alac", "pcm_s16le", "pcm_s24le" };
        private static readonly HashSet<string> WebmVideo = new(StringComparer.OrdinalIgnoreCase) { "vp8", "vp9", "av1" };
        private static readonly HashSet<string> WebmAudio = new(StringComparer.OrdinalIgnoreCase) { "opus", "vorbis" };
        private static readonly HashSet<string> AviVideo = new(StringComparer.OrdinalIgnoreCase) { "h264", "mpeg4", "msmpeg4v3", "mjpeg", "mpeg2video", "huffyuv" };
        private static readonly HashSet<string> AviAudio = new(StringComparer.OrdinalIgnoreCase) { "mp3", "ac3", "pcm_s16le", "mp2" };

        /// <summary>
        /// Whether a video whose streams are <paramref name="videoCodec"/> and <paramref name="audioCodec"/> (FFmpeg names, null = none or
        /// unknown) can be copied into <paramref name="c"/> as they are. MKV takes anything. Null = fine, else the stream that does not fit.
        /// </summary>
        public static string? CopyProblem(VcContainer c, string? videoCodec, string? audioCodec, bool keepAudio)
        {
            if (c == VcContainer.Mkv) return null;
            var (video, audio) = c switch
            {
                VcContainer.Mov => (MovVideo, MovAudio),
                VcContainer.Webm => (WebmVideo, WebmAudio),
                VcContainer.Avi => (AviVideo, AviAudio),
                _ => (Mp4Video, Mp4Audio),
            };
            if (!string.IsNullOrEmpty(videoCodec) && !video.Contains(videoCodec)) return videoCodec;
            if (keepAudio && !string.IsNullOrEmpty(audioCodec) && !audio.Contains(audioCodec)) return audioCodec;
            return null;
        }
    }
}
