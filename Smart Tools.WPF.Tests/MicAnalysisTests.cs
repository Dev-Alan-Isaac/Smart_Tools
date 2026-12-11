using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Tests
{
    public class MicAnalysisTests
    {
        private const int Rate = 44100;

        private static float[] Tone(double hz, double amplitude, int length = MicAnalysis.FftSize) =>
            Enumerable.Range(0, length).Select(i => (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / Rate))).ToArray();

        [Fact]
        public void A_tone_lands_on_its_bin_at_its_level()
        {
            double hz = 93 * Rate / (double)MicAnalysis.FftSize;
            var db = MicAnalysis.SpectrumDb(Tone(hz, 0.5));
            Assert.Equal(93, Array.IndexOf(db, db.Max()));
            Assert.InRange(db[93], -6.5, -5.5);
        }

        [Fact]
        public void A_tone_fills_only_its_own_range()
        {
            var bands = MicAnalysis.BandsDb(MicAnalysis.SpectrumDb(Tone(1000, 0.5)), Rate);
            int range = Array.IndexOf(bands, bands.Max());
            var (low, high) = MicAnalysis.BandHz(range);
            Assert.InRange(1000, low, high);
            Assert.InRange(bands[range], -7, -5);
            Assert.True(bands[0] < -60);
        }

        [Fact]
        public void Mains_hum_is_named_and_quiet_is_not()
        {
            Assert.Equal(60, MicAnalysis.HumHz(MicAnalysis.AverageSpectrumDb(Tone(60, 0.05, Rate))!, Rate));
            Assert.Equal(50, MicAnalysis.HumHz(MicAnalysis.AverageSpectrumDb(Tone(50, 0.05, Rate))!, Rate));
            Assert.Equal(0, MicAnalysis.HumHz(MicAnalysis.AverageSpectrumDb(new float[Rate])!, Rate));
        }

        [Fact]
        public void An_average_of_silence_below_the_gate_is_nothing() =>
            Assert.Null(MicAnalysis.AverageSpectrumDb(new float[Rate], -50));

        [Fact]
        public void The_filters_do_what_the_curve_says()
        {
            var gains = new double[MicAnalysis.BandCount];
            gains[5] = -9;
            double hz = MicAnalysis.BandCentreHz(5);
            Assert.InRange(MicEqualizer.ResponseDb(gains, hz, Rate), -9.1, -8.9);
            Assert.InRange(MicEqualizer.ResponseDb(gains, 60, Rate), -0.2, 0.2);

            var eq = new MicEqualizer(gains, Rate);
            var output = Tone(hz, 0.5, Rate).Select(eq.Run).ToArray();
            double change = MicAnalysis.RmsDb(output.AsSpan(Rate / 2)) - MicAnalysis.RmsDb(Tone(hz, 0.5, Rate).AsSpan(Rate / 2));
            Assert.InRange(change, -9.3, -8.7);
        }

        [Fact]
        public void A_boost_turns_the_volume_down_so_nothing_clips()
        {
            var gains = new double[] { 0, 0, 0, 6, 0, 0, 0, 0, 0 };
            Assert.Equal(-6, MicEqualizer.PreampDb(gains));
            var eq = new MicEqualizer(gains, Rate);
            Assert.True(Tone(MicAnalysis.BandCentreHz(3), 1, Rate).Select(eq.Run).Max() <= 1);
            Assert.True(new MicEqualizer(new double[9], Rate).IsFlat);
        }

        [Fact]
        public void Evening_out_pink_noise_cuts_what_sticks_out_and_ignores_silence()
        {
            var measured = new double[] { -120, -30, -30, -30, -24, -30, -30, -30, -30 };
            var gains = MicEqualizer.EvenOut(measured, MicEqTarget.PinkNoise);
            Assert.Equal(0, gains[0]);
            Assert.True(gains[4] < -4);
            Assert.True(gains[2] > 0);
        }

        [Fact]
        public void The_equalizer_apo_text_names_each_filter()
        {
            var text = MicEqualizer.ToEqualizerApo(new double[] { 0, 0, 0, 0, 0, 0, 0, 3.5, 0 });
            Assert.Contains("Preamp: -3.5 dB", text);
            Assert.Contains("Filter 1: ON PK Fc 5919 Hz Gain 3.5 dB Q 1.41", text);
        }
    }
}
