using Smart_Tools.WPF.Controllers;

public class ClipSearchTests
{
    [Theory]
    [InlineData(40, 45 * 60, true)]
    [InlineData(60, 2 * 3600, true)]
    [InlineData(400, 600, false)]   // close in length: the normal scan's job
    [InlineData(5, 600, false)]     // too short to be sure
    public void ClipLengths(double clip, double longer, bool expected) =>
        Assert.Equal(expected, ClipSearch.IsClipLength(clip, longer));
}
