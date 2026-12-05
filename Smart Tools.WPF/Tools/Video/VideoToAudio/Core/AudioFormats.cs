using System.Globalization;
using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The Audio Converter's formats: file extension, which ones are lossless, and the encoder arguments for each (AAC and OGG moved
    /// from the old Convert Files tool). Pure: no I/O.
    /// </summary>
    public static class AudioFormats
    {
        public static string Extension(VtaFormat format) => format switch
        {
            VtaFormat.M4a => ".m4a",
            VtaFormat.Wav => ".wav",
            VtaFormat.Flac => ".flac",
            VtaFormat.Aac => ".aac",
            VtaFormat.Ogg => ".ogg",
            _ => ".mp3",
        };

        /// <summary>WAV and FLAC keep every bit: no bitrate to choose.</summary>
        public static bool IsLossless(VtaFormat format) => format is VtaFormat.Wav or VtaFormat.Flac;

        /// <summary>
        /// Vorbis takes a quality level, not a bitrate: "-b:a 256k" makes libvorbis refuse mono files outright. These levels come out
        /// near each bitrate for stereo (4 ~ 128k ... 9 ~ 320k).
        /// </summary>
        public static string VorbisQuality(int kbps) => kbps switch
        {
            <= 128 => "4",
            <= 192 => "6",
            <= 256 => "8",
            _ => "9",
        };

        /// <summary>The codec and file-type arguments for one output (-f is named: the file is written to a .tmp name first).</summary>
        public static List<string> CodecArgs(VtaFormat format, int bitrateKbps)
        {
            int clamped = Math.Clamp(bitrateKbps, 32, 320);
            string kbps = clamped.ToString(CultureInfo.InvariantCulture) + "k";
            return format switch
            {
                VtaFormat.M4a => new() { "-c:a", "aac", "-b:a", kbps, "-movflags", "+faststart", "-f", "ipod" },
                VtaFormat.Aac => new() { "-c:a", "aac", "-b:a", kbps, "-f", "adts" },
                VtaFormat.Ogg => new() { "-c:a", "libvorbis", "-q:a", VorbisQuality(clamped), "-f", "ogg" },
                VtaFormat.Wav => new() { "-c:a", "pcm_s16le", "-rf64", "auto", "-f", "wav" },
                VtaFormat.Flac => new() { "-c:a", "flac", "-compression_level", "5", "-f", "flac" },
                _ => new() { "-c:a", "libmp3lame", "-b:a", kbps, "-id3v2_version", "3", "-write_id3v1", "1", "-f", "mp3" },
            };
        }

        /// <summary>MP3 only goes up to 48 kHz: a higher track would make FFmpeg fail, so it is capped. Null = keep the source rate.</summary>
        public static int? SampleRate(VtaFormat format, int? chosenHz, int sourceHz) =>
            chosenHz ?? (format == VtaFormat.Mp3 && sourceHz > 48000 ? 48000 : null);
    }
}
