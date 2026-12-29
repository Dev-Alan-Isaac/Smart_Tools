using Smart_Tools.WPF.Controllers;

public class FrameStepsTests
{
    [Fact]
    public void StepsThatDivideEvenlyTakeEveryNthFrame()
    {
        Assert.Equal(3, FrameSteps.Phases(1, 3));
        Assert.Equal(new[] { 2, 5, 8 }, FrameSteps.Indices(10, 2, 1, 3));
    }

    // Steps are given in eighths of a second: that must not change which frames whole seconds take.
    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 3)]
    [InlineData(3, 4)]
    [InlineData(5, 7)]
    public void TheUnitOfTheStepsDoesNotMatter(int own, int step)
    {
        Assert.Equal(FrameSteps.Phases(own, step), FrameSteps.Phases(own * 8, step * 8));
        for (int phase = 0; phase < FrameSteps.Phases(own, step); phase++)
            Assert.Equal(FrameSteps.Indices(50, phase, own, step), FrameSteps.Indices(50, phase, own * 8, step * 8));
    }

    // A 7-minute video is sampled every 2 s and a 10-minute one every 3 s.
    [Fact]
    public void StepsThatDoNotDivideTakeTheNearestFrame()
    {
        Assert.Equal(2, FrameSteps.Phases(2, 3));
        Assert.Equal(new[] { 0, 2, 3, 5, 6, 8, 9 }, FrameSteps.Indices(10, 0, 2, 3));
        Assert.Equal(new[] { 1, 3, 4, 6, 7, 9 }, FrameSteps.Indices(10, 1, 2, 3));
    }
}
