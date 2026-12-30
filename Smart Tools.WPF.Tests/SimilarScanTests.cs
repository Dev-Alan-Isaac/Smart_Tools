using Smart_Tools.WPF.Controllers;
using System.Text;

namespace Smart_Tools.WPF.Tests;

public class SimilarEtaTests
{
    /// <summary>Feeds one report a second and returns what the last one said.</summary>
    private static TimeSpan? Feed(SimilarEta eta, int seconds, Func<int, double> percent, string stage = "video", int from = 0)
    {
        TimeSpan? left = null;
        for (int s = from; s <= from + seconds; s++) left = eta.Update(stage, percent(s), s * 1000L);
        return left;
    }

    [Fact]
    public void Steady_progress_gives_the_time_that_is_left() =>
        Assert.Equal(900, Feed(new SimilarEta(), 100, s => s * 0.1)!.Value.TotalSeconds, 5.0);

    [Fact]
    public void Nothing_is_said_while_the_rate_is_noise() => Assert.Null(Feed(new SimilarEta(), 30, s => s * 0.1));

    [Fact]
    public void Files_known_from_an_earlier_scan_do_not_make_it_look_fast() =>
        Assert.Equal(400, Feed(new SimilarEta(), 100, s => s == 0 ? 0 : 50 + s * 0.1)!.Value.TotalSeconds, 5.0);

    [Fact]
    public void A_stuck_scan_shows_nothing_instead_of_days() => Assert.Null(Feed(new SimilarEta(), 600, s => Math.Min(s, 60) * 0.01));

    [Fact]
    public void One_long_file_does_not_turn_minutes_into_days()
    {
        // 0.1 % a second, but nothing at all for a minute and a half.
        var left = Feed(new SimilarEta(), 400, s => (s < 200 ? s : s < 290 ? 200 : s - 90) * 0.1);
        Assert.InRange(left!.Value.TotalSeconds, 690, 1100);
    }

    [Fact]
    public void Workers_reporting_out_of_order_do_not_start_it_over() =>
        Assert.NotNull(Feed(new SimilarEta(), 100, s => Math.Max(0, s * 0.1 - s % 3)));

    [Fact]
    public void The_next_step_starts_over()
    {
        var eta = new SimilarEta();
        Feed(eta, 100, s => s * 0.1);
        Assert.Null(Feed(eta, 10, s => s * 0.1, "reading", 101));
    }
}

public class AviPartsTests
{
    private static byte[] Chunk(string name, params byte[] data) =>
        [.. Encoding.ASCII.GetBytes(name), .. BitConverter.GetBytes(data.Length), .. data, .. new byte[data.Length & 1]];

    private static readonly byte[] Unknown = [255, 255, 255, 255];   // the size, in a pipe

    private static byte[] Avi(params byte[][] parts) =>
        [.. "RIFF"u8, .. Unknown, .. "AVI "u8, .. Chunk("LIST", [.. "hdrl00dc"u8]), .. Chunk("JUNK", 1, 2, 3), .. "LIST"u8, .. Unknown, .. "movi"u8, .. parts.SelectMany(p => p)];

    private static string Read(byte[] avi) => string.Join(" ", AviParts.Of(avi).Select(p => (p.Sound ? "s" : "p") + string.Join(",", avi.Skip(p.From).Take(p.Count))));

    [Fact]
    public void Pictures_and_sound_come_out_in_order() =>
        Assert.Equal("p1,2 s7,8,9 p3,4", Read(Avi(Chunk("00dc", 1, 2), Chunk("01wb", 7, 8, 9), Chunk("00dc", 3, 4), Chunk("idx1", 5, 5))));

    [Fact]
    public void An_empty_picture_stands_for_none() => Assert.Equal("p1,2", Read(Avi(Chunk("00dc"), Chunk("00dc", 1, 2))));

    [Fact]
    public void A_cut_off_file_gives_what_is_whole()
    {
        byte[] avi = Avi(Chunk("00dc", 1, 2), Chunk("00dc", 3, 4));
        Assert.Equal("p1,2", Read(avi[..^1]));
        Assert.Equal("p1,2", Read(avi[..^5]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(14)]
    public void Nothing_useful_gives_nothing(int length) => Assert.Empty(AviParts.Of(new byte[length]));
}
