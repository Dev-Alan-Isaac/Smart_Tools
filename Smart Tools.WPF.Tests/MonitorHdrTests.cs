using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

public class MonitorHdrTests
{
    private static byte[] Edid(bool timing)
    {
        var e = new byte[128];
        e[0x15] = 34; e[0x16] = 19;            // 340 x 190 mm
        if (!timing) return e;
        e[0x36] = 1;                           // a pixel clock: this is a timing
        e[0x38] = 0x80; e[0x3A] = 0x70;        // 1920 wide
        e[0x3B] = 0x38; e[0x3D] = 0x40;        // 1080 high
        e[0x42] = 0x58; e[0x43] = 0xC2; e[0x44] = 0x10;   // 344 x 194 mm
        return e;
    }

    private static MonitorHdrInfo Screen(int hz, params int[] rates) => new(
        "d", "n", "", 0, 0, 1920, 1080, true, hz, 8, 8, "RGB", false, false, false, 0, 0, 0, 0,
        new MonitorHdrPrimaries(default, default, default, default)) { Rates = rates };

    [Fact]
    public void SizeComesFromTheDetailedTiming() =>
        Assert.Equal(new MonitorHdrPanelSize(344, 194, 1920, 1080), MonitorHdrManager.ParseEdidSize(Edid(true)));

    [Fact]
    public void WithoutATimingTheCentimetresAreUsed() =>
        Assert.Equal(new MonitorHdrPanelSize(340, 190, 0, 0), MonitorHdrManager.ParseEdidSize(Edid(false)));

    [Fact]
    public void MissingOrShortEdidIsUnknown()
    {
        Assert.Equal(0, MonitorHdrManager.ParseEdidSize(null).WidthMm);
        Assert.Equal(0, MonitorHdrManager.ParseEdidSize(new byte[10]).WidthMm);
    }

    [Fact]
    public void DiagonalAndDensity()
    {
        var m = Screen(60) with { Panel = new MonitorHdrPanelSize(344, 194, 1920, 1080) };
        Assert.Equal(15.55, m.DiagonalInches, 2);
        Assert.Equal(141.7, m.PixelsPerInch, 1);
        Assert.Equal(0, Screen(60).PixelsPerInch);
    }

    [Theory]
    [InlineData(60, true, 60, 144)]
    [InlineData(59, false, 59, 60)]
    [InlineData(144, false, 60, 144)]
    public void WarnsWhenAHigherRateIsOffered(int hz, bool warns, int low, int high) =>
        Assert.Equal(warns, MonitorHdrManager.BuildVerdicts(Screen(hz, low, high)).Any(v => v.Key == "rate_higher"));
}
