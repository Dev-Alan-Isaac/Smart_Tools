using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class WebcamChecksTests
    {
        private static byte[] Flat(int w, int h, byte b, byte g, byte r)
        {
            var data = new byte[w * h * 3];
            for (int i = 0; i < data.Length; i += 3) { data[i] = b; data[i + 1] = g; data[i + 2] = r; }
            return data;
        }

        private static byte[] Checker(int w, int h, int cell)
        {
            var data = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    byte v = (byte)(((x / cell + y / cell) % 2 == 0) ? 40 : 215);
                    int i = (y * w + x) * 3;
                    data[i] = data[i + 1] = data[i + 2] = v;
                }
            return data;
        }

        [Fact]
        public void Flat_grey_picture_reads_balanced_and_featureless()
        {
            var m = WebcamChecks.Analyze(Flat(640, 480, 128, 128, 128), 640, 480, null, out _);
            Assert.InRange(m.Brightness, 49, 51);
            Assert.Equal(0, m.Sharpness, 3);
            Assert.Equal("Balanced", WebcamChecks.JudgeColor(m.Red, m.Green, m.Blue).Key);
            Assert.Equal(-1, m.Motion);
            Assert.Equal(WebcamTone.Bad, WebcamChecks.JudgeSharpness(m.Sharpness));
        }

        [Fact]
        public void Detail_scores_sharper_than_a_blur_and_the_same_at_any_resolution()
        {
            double fine = WebcamChecks.Sharpness(Checker(640, 480, 2), 640, 480);
            double coarse = WebcamChecks.Sharpness(Checker(640, 480, 40), 640, 480);
            Assert.True(fine > coarse);
            Assert.Equal(WebcamTone.Good, WebcamChecks.JudgeSharpness(fine));
            Assert.Equal(fine, WebcamChecks.Sharpness(Checker(1280, 960, 2), 1280, 960), 0);
        }

        [Fact]
        public void Exposure_names_dark_bright_and_harsh()
        {
            Assert.Equal("Dark", WebcamChecks.JudgeExposure(WebcamChecks.Analyze(Flat(320, 240, 4, 4, 4), 320, 240, null, out _)).Key);
            Assert.Equal("Bright", WebcamChecks.JudgeExposure(WebcamChecks.Analyze(Flat(320, 240, 250, 250, 250), 320, 240, null, out _)).Key);
            Assert.Equal("Good", WebcamChecks.JudgeExposure(WebcamChecks.Analyze(Flat(320, 240, 120, 120, 120), 320, 240, null, out _)).Key);
            Assert.Equal("Harsh", WebcamChecks.JudgeExposure(new WebcamFrameMetrics(50, 40, 0, 100, 128, 128, 128, 0, new int[32])).Key);
        }

        [Fact]
        public void Color_cast_names_the_leading_channel()
        {
            var warm = WebcamChecks.Analyze(Flat(320, 240, 60, 110, 200), 320, 240, null, out _);
            Assert.Equal(("Red", WebcamTone.Warn), WebcamChecks.JudgeColor(warm.Red, warm.Green, warm.Blue));
            Assert.Equal(WebcamTone.None, WebcamChecks.JudgeColor(2, 2, 2).Tone);
        }

        [Fact]
        public void Motion_is_zero_for_the_same_picture_and_positive_for_a_change()
        {
            var a = Flat(320, 240, 100, 100, 100);
            WebcamChecks.Analyze(a, 320, 240, null, out var sample);
            Assert.Equal(0, WebcamChecks.Analyze(a, 320, 240, sample, out _).Motion, 6);
            Assert.True(WebcamChecks.Analyze(Flat(320, 240, 160, 160, 160), 320, 240, sample, out _).Motion > 20);
        }

        [Fact]
        public void Histogram_counts_every_sampled_pixel()
        {
            var m = WebcamChecks.Analyze(Checker(320, 240, 10), 320, 240, null, out var sample);
            Assert.Equal(sample.Length, m.Histogram.Sum());
            Assert.True(m.Histogram[40 * 32 / 256] > 0 && m.Histogram[215 * 32 / 256] > 0);
        }

        [Fact]
        public void Timing_counts_lost_pictures_and_judges_the_rate()
        {
            var steady = Enumerable.Range(0, 60).Select(i => i / 30.0).ToList();
            var t = WebcamChecks.AnalyzeTiming(steady)!;
            Assert.Equal(30, t.AverageFps, 0);
            Assert.Equal(0, t.Dropped);
            Assert.Equal(WebcamTone.Good, WebcamChecks.JudgeSteadiness(t));
            Assert.Equal(WebcamTone.Good, WebcamChecks.JudgeRate(t.AverageFps, 30));

            // every 5th picture is missing
            var lossy = Enumerable.Range(0, 60).Where(i => i % 5 != 4).Select(i => i / 30.0).ToList();
            var l = WebcamChecks.AnalyzeTiming(lossy)!;
            Assert.True(l.Dropped >= 10);
            Assert.Equal(WebcamTone.Bad, WebcamChecks.JudgeSteadiness(l));
            Assert.Equal(WebcamTone.Warn, WebcamChecks.JudgeRate(20, 30));
            Assert.Equal(WebcamTone.Bad, WebcamChecks.JudgeRate(10, 30));
            Assert.Null(WebcamChecks.AnalyzeTiming(new List<double> { 0, 0.03, 0.06 }));
        }

        [Fact]
        public void Freeze_watch_counts_seconds_without_any_change()
        {
            var w = new FreezeWatch();
            Assert.Equal(0, w.Update(0, 5));
            Assert.Equal(0, w.Update(1, 0.001));
            Assert.Equal(2, w.Update(3, 0.0));
            Assert.Equal(0, w.Update(3.2, 4));   // it moved
            Assert.Equal(0, w.Update(3.3, -1));  // first sample: unknown
        }
    }
}
