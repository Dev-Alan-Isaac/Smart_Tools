using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    /// <summary>What moved from the old Convert Files tool into Video Converter, Audio Converter and Image Converter &amp; Resizer.</summary>
    public class ConvertMergeTests
    {
        // ---------------- video ----------------

        [Fact]
        public void Each_file_type_offers_only_codecs_it_can_hold()
        {
            Assert.Equal(new[] { VcCodec.Vp9, VcCodec.Av1 }, VideoFormats.CodecsFor(VcContainer.Webm));
            Assert.Equal(new[] { VcCodec.H264 }, VideoFormats.CodecsFor(VcContainer.Avi));
            Assert.DoesNotContain(VcCodec.Vp9, VideoFormats.CodecsFor(VcContainer.Mov));
            Assert.Equal(4, VideoFormats.CodecsFor(VcContainer.Mkv).Count);
            Assert.Equal(VcCodec.Vp9, VideoFormats.ResolveCodec(VcContainer.Webm, VcCodec.H264));   // H.264 can't go in WebM
            Assert.Equal(VcCodec.H265, VideoFormats.ResolveCodec(VcContainer.Mp4, VcCodec.H265));
        }

        [Fact]
        public void Every_codec_has_its_own_quality_scale_and_encoder()
        {
            Assert.Equal(23, VideoFormats.CrfFor(VcCodec.H264, VcQuality.Balanced));
            Assert.Equal(26, VideoFormats.CrfFor(VcCodec.H265, VcQuality.Balanced));
            Assert.True(VideoFormats.CrfFor(VcCodec.Vp9, VcQuality.Small) > VideoFormats.CrfFor(VcCodec.Vp9, VcQuality.High));

            var hevc = VideoFormats.CpuEncoderArgs(VcCodec.H265, 26, VcContainer.Mp4, svtAv1: false);
            Assert.Contains("libx265", hevc);
            Assert.Contains("hvc1", hevc);                                                     // Apple players need the tag
            Assert.DoesNotContain("hvc1", VideoFormats.CpuEncoderArgs(VcCodec.H265, 26, VcContainer.Mkv, false));
            var vp9 = VideoFormats.CpuEncoderArgs(VcCodec.Vp9, 32, VcContainer.Webm, false);
            Assert.Equal("0", vp9[vp9.IndexOf("-b:v") + 1]);                                   // makes VP9 honour the CRF
            Assert.Contains("libsvtav1", VideoFormats.CpuEncoderArgs(VcCodec.Av1, 32, VcContainer.Mkv, svtAv1: true));
            Assert.Contains("libaom-av1", VideoFormats.CpuEncoderArgs(VcCodec.Av1, 32, VcContainer.Mkv, svtAv1: false));
        }

        [Fact]
        public void Sound_fits_the_file_type()
        {
            Assert.Contains("libopus", VideoFormats.AudioArgs(VcContainer.Webm, VcAudio.Keep)!);
            Assert.Contains("libmp3lame", VideoFormats.AudioArgs(VcContainer.Avi, VcAudio.Keep)!);
            var small = VideoFormats.AudioArgs(VcContainer.Mkv, VcAudio.Smaller)!;
            Assert.Contains("aac", small);
            Assert.Contains("64k", small);
            Assert.Null(VideoFormats.AudioArgs(VcContainer.Mp4, VcAudio.Remove));
            Assert.True(VideoFormats.FastStart(VcContainer.Mov));
            Assert.False(VideoFormats.FastStart(VcContainer.Mkv));
        }

        [Fact]
        public void A_copy_is_refused_only_when_a_stream_does_not_fit()
        {
            Assert.Null(VideoFormats.CopyProblem(VcContainer.Mkv, "vp9", "opus", true));
            Assert.Null(VideoFormats.CopyProblem(VcContainer.Mp4, "h264", "aac", true));
            Assert.Equal("h264", VideoFormats.CopyProblem(VcContainer.Webm, "h264", "aac", true));
            Assert.Equal("aac", VideoFormats.CopyProblem(VcContainer.Webm, "vp9", "aac", true));
            Assert.Null(VideoFormats.CopyProblem(VcContainer.Webm, "vp9", "aac", keepAudio: false));
            Assert.Equal("pcm_s24le", VideoFormats.CopyProblem(VcContainer.Mp4, "h264", "pcm_s24le", true));
            Assert.Null(VideoFormats.CopyProblem(VcContainer.Mp4, null, null, true));   // unknown streams: let FFmpeg try
        }

        [Fact]
        public void Target_size_writes_mp4_mkv_or_mov()
        {
            Assert.Equal(VcContainer.Mkv, VideoFormats.TargetSizeContainer(VcContainer.Mkv));
            Assert.Equal(VcContainer.Mp4, VideoFormats.TargetSizeContainer(VcContainer.Webm));
            Assert.Equal(VcContainer.Mp4, VideoFormats.TargetSizeContainer(VcContainer.Avi));
            Assert.Equal("matroska", VideoFormats.Muxer(VcContainer.Mkv));
            Assert.Equal(".webm", VideoFormats.Extension(VcContainer.Webm));
        }

        // ---------------- audio ----------------

        [Theory]
        [InlineData(VtaFormat.Aac, ".aac", "adts")]
        [InlineData(VtaFormat.Ogg, ".ogg", "ogg")]
        [InlineData(VtaFormat.M4a, ".m4a", "ipod")]
        [InlineData(VtaFormat.Mp3, ".mp3", "mp3")]
        [InlineData(VtaFormat.Flac, ".flac", "flac")]
        public void Each_audio_format_has_its_extension_and_container(VtaFormat format, string extension, string muxer)
        {
            Assert.Equal(extension, AudioFormats.Extension(format));
            var args = AudioFormats.CodecArgs(format, 192);
            Assert.Equal(muxer, args[args.IndexOf("-f") + 1]);
        }

        [Fact]
        public void Ogg_uses_a_quality_level_not_a_bitrate()
        {
            var args = AudioFormats.CodecArgs(VtaFormat.Ogg, 256);
            Assert.DoesNotContain("-b:a", args);   // a bitrate makes libvorbis refuse mono files
            Assert.Equal("8", args[args.IndexOf("-q:a") + 1]);
            Assert.Equal("4", AudioFormats.VorbisQuality(128));
            Assert.Equal("9", AudioFormats.VorbisQuality(320));
        }

        [Fact]
        public void Mp3_is_capped_at_48_kHz_and_lossless_formats_have_no_bitrate()
        {
            Assert.Equal(48000, AudioFormats.SampleRate(VtaFormat.Mp3, null, 96000));
            Assert.Null(AudioFormats.SampleRate(VtaFormat.Flac, null, 96000));
            Assert.Equal(44100, AudioFormats.SampleRate(VtaFormat.Mp3, 44100, 96000));
            Assert.True(AudioFormats.IsLossless(VtaFormat.Wav));
            Assert.False(AudioFormats.IsLossless(VtaFormat.Ogg));
            Assert.DoesNotContain("-b:a", AudioFormats.CodecArgs(VtaFormat.Flac, 320));
        }

        // ---------------- images ----------------

        [Theory]
        [InlineData(ResizeFormat.Avif, ".avif")]
        [InlineData(ResizeFormat.Bmp, ".bmp")]
        [InlineData(ResizeFormat.Tiff, ".tif")]
        [InlineData(ResizeFormat.Gif, ".gif")]
        [InlineData(ResizeFormat.Ico, ".ico")]
        public void The_new_image_formats_have_their_extension(ResizeFormat format, string extension) =>
            Assert.Equal(extension, BulkImageResizerManager.OutputExtension(@"C:\x\photo.png", format));

        [Fact]
        public void Keep_writes_formats_it_can_and_turns_the_rest_into_jpg()
        {
            Assert.Equal(".avif", BulkImageResizerManager.OutputExtension("a.avif", ResizeFormat.Keep));
            Assert.Equal(".ico", BulkImageResizerManager.OutputExtension("a.ico", ResizeFormat.Keep));
            Assert.Equal(".jpg", BulkImageResizerManager.OutputExtension("a.cr2", ResizeFormat.Keep));
            Assert.Equal(".jpg", BulkImageResizerManager.OutputExtension("a.psd", ResizeFormat.Keep));
        }

        [Fact]
        public void Image_rules_for_quality_transparency_animation_and_icon_size()
        {
            Assert.True(BulkImageResizerManager.IsLossy(".avif"));
            Assert.False(BulkImageResizerManager.IsLossy(".bmp"));
            Assert.True(BulkImageResizerManager.NeedsFlatten(".bmp"));
            Assert.False(BulkImageResizerManager.NeedsFlatten(".png"));
            Assert.True(BulkImageResizerManager.KeepsAnimation(".webp"));
            Assert.False(BulkImageResizerManager.KeepsAnimation(".avif"));
            var size = BulkImageResizerManager.ComputeSize(1024, 512, new ResizeOptions { Mode = BulkResizeMode.Percent, Percent = 100 }, ".ico");
            Assert.Equal((256, 128), size);   // an icon is at most 256 px
        }

        [Fact]
        public void The_converters_inputs_are_read()
        {
            foreach (var ext in new[] { ".cr2", ".nef", ".psd", ".tga", ".jxl", ".ico", ".jfif" })
                Assert.True(BulkImageResizerManager.IsPictureFile("x" + ext), ext);
        }
    }
}
