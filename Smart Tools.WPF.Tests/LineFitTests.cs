using Smart_Tools.WPF.Controllers;
using System.Diagnostics;

namespace Smart_Tools.WPF.Tests;

public class LineFitTests
{
    /// <summary>Matches on a line, a little off, among <paramref name="chance"/> random ones.</summary>
    private static List<TimeMatch> Cloud(double speed, double offset, double from, double to, double every, int chance, double targetLength, double share = 1, int seed = 1)
    {
        var random = new Random(seed);
        var list = new List<TimeMatch>();
        for (double t = from; t < to; t += every)
            if (random.NextDouble() < share) list.Add(new(t, speed * t + offset + (random.NextDouble() - 0.5) * 0.2));
        for (int i = 0; i < chance; i++) list.Add(new(from + random.Next((int)((to - from) / every)) * every, random.NextDouble() * targetLength));
        return list;
    }

    [Theory]
    [InlineData(1.0, 1800)]
    [InlineData(1.25, 700)]
    [InlineData(0.8, 60)]
    [InlineData(25 / 23.976, 2400)]
    [InlineData(1.5, 0)]
    public void Finds_a_30_second_clip_in_an_hour_at_any_speed(double speed, double offset)
    {
        var line = Assert.Single(LineFit.Find(Cloud(speed, offset, 0, 30, 0.5, 400, 3600, share: 0.6), 0.3, 12));
        Assert.InRange(line.Speed, speed - 0.02, speed + 0.02);
        Assert.InRange(line.At(15), speed * 15 + offset - 0.3, speed * 15 + offset + 0.3);
    }

    [Fact]
    public void Finds_a_whole_hour_at_television_speed_without_drifting()
    {
        const double speed = 25 / 23.976;
        var clock = Stopwatch.StartNew();
        var line = Assert.Single(LineFit.Find(Cloud(speed, 12, 0, 3400, 1, 20000, 3600, share: 0.5), 0.3, 50));
        Assert.InRange(line.Speed, speed - 0.0005, speed + 0.0005);
        Assert.InRange(line.At(3400), speed * 3400 + 11.7, speed * 3400 + 12.3);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }

    [Fact]
    public void Chance_matches_give_no_line() =>
        Assert.Empty(LineFit.Find(Cloud(1, 0, 0, 30, 0.5, 400, 3600, share: 0), 0.3, 12));

    [Fact]
    public void A_still_picture_that_matches_everywhere_counts_once()
    {
        // Three moments, each like a hundred others: many matches, three votes.
        var still = Enumerable.Range(0, 300).Select(i => new TimeMatch(i % 3, 100 + i * 0.1)).ToList();
        Assert.Empty(LineFit.Find(still, 0.3, 5));
    }

    [Fact]
    public void Unchanged_speed_is_reported_as_exactly_1() =>
        Assert.Equal(1.0, Assert.Single(LineFit.Find(Cloud(1, 50, 0, 10, 0.5, 20, 600), 0.3, 8)).Speed);

    [Fact]
    public void A_recut_video_gives_one_line_for_each_piece()
    {
        var cut = Cloud(1, 500, 0, 20, 0.5, 100, 3600, seed: 2);
        cut.AddRange(Cloud(1, 80, 20, 45, 0.5, 100, 3600, seed: 3));
        var lines = LineFit.Find(cut, 0.3, 12, maxLines: 4).OrderBy(l => l.From).ToList();
        Assert.Equal(2, lines.Count);
        Assert.InRange(lines[0].Offset, 499.7, 500.3);
        Assert.InRange(lines[1].Offset, 79.7, 80.3);
    }

    [Fact]
    public void Nothing_in_nothing_out()
    {
        Assert.Empty(LineFit.Find([], 0.3, 1));
        Assert.Single(LineFit.Find([new(0, 5)], 0.3, 1));
    }
}
