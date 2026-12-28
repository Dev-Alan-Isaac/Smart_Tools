using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Tests;

public class FrameLinesTests
{
    private static ulong[] Film(int seconds, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, seconds).Select(_ => (ulong)random.NextInt64()).ToArray();
    }

    private static double[] Seconds(int count, double step = 1) => Enumerable.Range(0, count).Select(i => i * step).ToArray();

    private static List<TimeLine> Find(ulong[] shorter, double[] times, ulong[] longer, bool everyRow = false) =>
        FrameLines.Find([new MomentRow(shorter, longer)], times, Seconds(longer.Length), 0.6, 3, 3, everyRow);

    [Fact]
    public void A_piece_lies_where_it_was_cut_from()
    {
        var film = Film(600, 1);
        var line = Assert.Single(Find(film[200..230], Seconds(30), film));
        Assert.Equal(1, line.Speed);
        Assert.InRange(line.At(0), 199.4, 200.6);
    }

    [Fact]
    public void Two_halves_in_the_other_order_are_two_lines()
    {
        var film = Film(60, 2);
        var lines = Find([.. film[30..], .. film[..30]], Seconds(60), film);
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => Math.Abs(l.Offset - 30) < 0.6);
        Assert.Contains(lines, l => Math.Abs(l.Offset + 30) < 0.6);
    }

    [Fact]
    public void A_faster_copy_gives_its_speed()
    {
        var film = Film(100, 3);
        var line = Find(film, Seconds(100, 0.8), film)[0];
        Assert.InRange(line.Speed, 1.23, 1.27);
    }

    [Fact]
    public void Other_films_and_still_pictures_give_nothing()
    {
        Assert.Empty(Find(Film(60, 4), Seconds(60), Film(600, 5)));
        Assert.Empty(Find(Enumerable.Repeat(7UL, 60).ToArray(), Seconds(60), Enumerable.Repeat(7UL, 600).ToArray()));
    }
}
