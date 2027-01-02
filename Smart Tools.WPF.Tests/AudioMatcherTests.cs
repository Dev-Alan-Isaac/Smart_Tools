using Smart_Tools.WPF.Controllers;
using System.IO;

namespace Smart_Tools.WPF.Tests;

public class AudioMatcherTests
{
    /// <summary>A made-up tune: every quarter of a second three new notes. <paramref name="speed"/> 1.25 = played faster, and <paramref name="pitch"/> higher.</summary>
    private static AudioSketch Tune(int seed, double seconds, double from = 0, double speed = 1, double pitch = 1, double noise = 0)
    {
        var random = new Random(seed);
        var notes = Enumerable.Range(0, 2000).Select(_ => Enumerable.Range(0, 3).Select(_ => 200 * Math.Pow(2, random.Next(48) / 12.0)).ToArray()).ToArray();
        var hiss = new Random(seed + 99);
        var pcm = new byte[(int)(seconds * AudioSketch.SampleRate) * 2];
        for (int i = 0; i < pcm.Length / 2; i++)
        {
            double at = from + (double)i / AudioSketch.SampleRate * speed, inNote = at * 4 % 1;
            double value = notes[(int)(at * 4)].Sum(hz => Math.Sin(2 * Math.PI * hz * pitch * at / speed)) * Math.Exp(-3 * inNote);
            BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(6000 * (value + noise * (hiss.NextDouble() * 2 - 1))));
        }
        var sketcher = new AudioSketcher();
        for (int i = 0; i < pcm.Length; i += 9998) sketcher.Add(pcm.AsSpan(i, Math.Min(9998, pcm.Length - i)));
        return sketcher.Finish()!;
    }

    [Fact]
    public void A_noisy_copy_matches_and_another_tune_does_not()
    {
        var match = Assert.Single(AudioMatcher.Find([Tune(1, 40), Tune(2, 40), Tune(1, 40, noise: 0.3)], 85));
        Assert.Equal([0, 2], new[] { match.A, match.B }.Order());
        Assert.False(match.OtherSpeed);
    }

    [Fact]
    public void Files_of_earlier_scans_are_compared_with_the_chosen_ones_only()
    {
        Assert.Single(AudioMatcher.Find([Tune(1, 40), Tune(2, 40), Tune(1, 40, noise: 0.3)], 85, own: 1));
        Assert.Empty(AudioMatcher.Find([Tune(2, 40), Tune(1, 40), Tune(1, 40, noise: 0.3)], 85, own: 1));
        Assert.True(Assert.Single(AudioMatcher.Find([Tune(4, 60), Tune(4, 60 / 1.1, speed: 1.1, pitch: 1.1)], 70, own: 1)).OtherSpeed);
    }

    [Fact]
    public void A_part_is_placed_where_it_starts()
    {
        var match = AudioMatcher.Between(Tune(3, 20, from: 61.3), Tune(3, 150));
        Assert.NotNull(match);
        Assert.InRange(match.Line.At(0), 61.1, 61.5);
    }

    [Theory]
    [InlineData(1.25, 1.25)]   // played faster, so higher too
    [InlineData(1.1, 1)]       // faster at the same pitch
    public void Another_speed_is_found_but_never_called_the_same(double speed, double pitch)
    {
        var match = Assert.Single(AudioMatcher.Find([Tune(4, 60), Tune(4, 60 / speed, speed: speed, pitch: pitch)], 70));
        Assert.True(match.OtherSpeed);
        Assert.InRange(match.Similarity, 70, AudioMatcher.OtherSpeedCap);
    }

    [Fact]
    public void Silence_has_no_sketch()
    {
        var sketcher = new AudioSketcher();
        sketcher.Add(new byte[AudioSketch.SampleRate * 2 * 10]);
        Assert.Null(sketcher.Finish());
    }

    [Fact]
    public void A_saved_sketch_reads_back_the_same()
    {
        var sketch = Tune(5, 15);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        sketch.Write(writer);
        stream.Position = 0;
        var read = AudioSketch.Read(new BinaryReader(stream));
        Assert.Equal((sketch.Version, sketch.Seconds), (read.Version, read.Seconds));
        Assert.Equal(sketch.Times, read.Times);
        Assert.Equal(sketch.Pitches, read.Pitches);
    }
}
