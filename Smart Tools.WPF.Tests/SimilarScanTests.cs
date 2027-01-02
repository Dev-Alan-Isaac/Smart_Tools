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


public class OtherSpeedTests
{
    [Theory]
    [InlineData(1.042, 128, 135, 247, 8, false)]   // frames 8 s apart can't tell 4 %
    [InlineData(0.648, 24, 39, 133, 8, false)]
    [InlineData(1.005, 128, 135, 136, 1, false)]
    [InlineData(1.25, 76, 80, 100, 1, true)]       // measured well enough
    [InlineData(1.066, 144, 282, 299, 16, true)]   // not measured well, but the lengths say the same
    public void Only_a_lean_the_frames_or_the_lengths_confirm_is_another_speed(double speed, double span, double shorter, double longer, double step, bool expected) =>
        Assert.Equal(expected, LineFit.IsOtherSpeed(new TimeLine(speed, 0, 0, span, 7), shorter, longer, step));
}
