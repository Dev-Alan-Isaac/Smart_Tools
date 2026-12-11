using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class AudioSignalGeneratorTests
    {
        private const int Rate = 48000;

        private static (float[] Left, float[] Right) Play(AudioTestConfig config, double seconds)
        {
            var generator = new AudioSignalGenerator(Rate, 2);
            generator.Configure(config);
            generator.IsPlaying = true;
            var buffer = new float[(int)(seconds * Rate) * 2];
            generator.Fill(buffer);
            var left = new float[buffer.Length / 2];
            var right = new float[buffer.Length / 2];
            for (int i = 0; i < left.Length; i++) (left[i], right[i]) = (buffer[2 * i], buffer[2 * i + 1]);
            return (left, right);
        }

        private static AudioTestConfig Config(AudioTestKind kind) => AudioTestConfig.Default with { Kind = kind, LevelDb = -12 };

        [Fact]
        public void Music_on_one_side_leaves_the_other_silent()
        {
            var (left, right) = Play(Config(AudioTestKind.Music) with { MusicSide = AudioSide.Left }, 1);
            Assert.Contains(left, v => v != 0);
            Assert.All(right, v => Assert.Equal(0f, v));
        }

        [Fact]
        public void The_ranges_run_from_deep_bass_to_the_top()
        {
            Assert.InRange(AudioSignalGenerator.BandHz(0).Low, 20, 40);
            Assert.InRange(AudioSignalGenerator.BandHz(AudioSignalGenerator.BandCount - 1).High, 10000, 20000);
        }

        [Fact]
        public void One_range_plays_only_that_range()
        {
            var config = Config(AudioTestKind.Music) with { MusicBand = 4 };
            var (left, _) = Play(config, 0.3);
            int crossings = 0;
            for (int i = 1; i < left.Length; i++) if (left[i - 1] <= 0 && left[i] > 0) crossings++;
            var (low, high) = AudioSignalGenerator.BandHz(4);
            Assert.InRange(crossings / 0.3, low * 0.9, high * 1.1);
        }

        [Fact]
        public void Steady_taps_give_the_delay_whatever_the_first_ones_were()
        {
            var offsets = new List<double> { 0.5, -0.2, 0.4, 0.0 };   // practice
            for (int k = 0; k < TapDelay.Counted; k++) offsets.Add(TapDelay.Offset(k + 10.18 + (k % 2) * 0.01));
            var result = TapDelay.Result(offsets);
            Assert.NotNull(result);
            Assert.InRange(result!.Value.Ms, 180, 190);
            Assert.True(result.Value.Spread < 20);
        }

        [Fact]
        public void A_tap_just_before_a_click_counts_as_early()
        {
            Assert.InRange(TapDelay.Offset(7.97), -0.04, -0.02);
            Assert.Null(TapDelay.Result(new[] { 0.1, 0.1 }));
        }

        [Fact]
        public void Delay_starts_the_late_side_that_much_later()
        {
            var (left, right) = Play(Config(AudioTestKind.Delay) with { DelayMs = 200 }, 0.5);
            int first = Array.FindIndex(left, v => Math.Abs(v) > 0.001f);
            int second = Array.FindIndex(right, v => Math.Abs(v) > 0.001f);
            Assert.InRange((second - first) * 1000.0 / Rate, 180, 220);
        }

        [Fact]
        public void Held_balance_makes_one_side_louder()
        {
            var (left, right) = Play(Config(AudioTestKind.Fly) with { FlyAuto = false, Balance = 0.8, FlySound = AudioFlySound.Noise }, 1);
            Assert.True(right.Max(Math.Abs) > 3 * left.Max(Math.Abs));
        }

        [Fact]
        public void Flying_sound_visits_both_ends()
        {
            var (left, right) = Play(Config(AudioTestKind.Fly) with { FlySeconds = 2 }, 2);
            // a quarter of the way round it is all on the right, three quarters all on the left
            var middle = Rate / 20;
            Assert.True(left.Skip(Rate / 2 - middle).Take(2 * middle).Max(Math.Abs) < 0.05f);
            Assert.True(right.Skip(3 * Rate / 2 - middle).Take(2 * middle).Max(Math.Abs) < 0.05f);
        }
    }
}
