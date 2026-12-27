using Smart_Tools.WPF.Controllers;

public class ClipSearchTests
{
    private static ulong[] Random(int count, int seed)
    {
        var random = new System.Random(seed);
        return Enumerable.Range(0, count).Select(_ => (ulong)random.NextInt64()).ToArray();
    }

    [Theory]
    [InlineData(40, 45 * 60, true)]
    [InlineData(60, 2 * 3600, true)]
    [InlineData(400, 600, false)]   // close in length: the normal scan's job
    [InlineData(5, 600, false)]     // too short to be sure
    public void ClipLengths(double clip, double longer, bool expected) =>
        Assert.Equal(expected, ClipSearch.IsClipLength(clip, longer));

    [Fact]
    public void FindsWhereTheClipStarts()
    {
        var longer = Random(5000, 1);
        var clip = longer.Skip(3210).Take(80).Select(h => h ^ 0b101).ToArray();   // a re-encode: a few bits differ
        Assert.Equal((3210, 1.0), ClipSearch.FindFrames(clip, longer, 10));
    }

    [Fact]
    public void AnUnrelatedOrStillClipIsNotFound()
    {
        var longer = Random(2000, 1);
        Assert.Null(ClipSearch.FindFrames(Random(80, 2), longer, 10));
        Assert.Null(ClipSearch.FindFrames(Enumerable.Repeat(longer[5], 80).ToArray(), longer, 10));
    }
}
