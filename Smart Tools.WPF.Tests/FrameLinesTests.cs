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

    [Fact]
    public void Asking_for_a_least_only_leaves_out_what_falls_short_of_it()
    {
        var film = Film(600, 6);
        var row = new MomentRow([.. film[200..212], .. Film(18, 7)], film);      // 12 of 30 moments agree
        List<TimeLine> With(int least) => FrameLines.Find([row], Seconds(30), Seconds(600), 0.6, 3, 3, least: least);
        var all = With(0);
        Assert.NotEmpty(all);
        Assert.Equal(all, With(12));
        Assert.Empty(With(13));
    }

    [Fact]
    public void One_scene_that_looks_alike_is_no_sign_when_two_are_asked_for()
    {
        // A title card of 5 s in two films that share nothing else.
        ulong[] a = [.. Film(20, 8), .. Enumerable.Repeat(0x0F0F_3C3C_5A5A_9999UL, 5), .. Film(20, 9)], b = [.. Film(50, 10), .. Enumerable.Repeat(0x0F0F_3C3C_5A5A_9999UL, 5), .. Film(50, 11)];
        List<TimeLine> With(int scenes) => FrameLines.Find([new MomentRow(a, b)], Seconds(a.Length), Seconds(b.Length), 0.6, 3, 3, scenes: scenes);
        Assert.NotEmpty(With(0));
        Assert.Empty(With(2));
        Assert.NotEmpty(FrameLines.Find([new MomentRow(b[45..60], b)], Seconds(15), Seconds(b.Length), 0.6, 3, 3, scenes: 2));
    }
}
