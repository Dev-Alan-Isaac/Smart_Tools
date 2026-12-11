namespace Smart_Tools.WPF.Models
{
    /// <summary>A colour pair in CIE 1931 xy chromaticity coordinates.</summary>
    public readonly record struct MonitorHdrXy(double X, double Y);

    /// <summary>How a verdict should be shown: green tick, plain note, or amber warning.</summary>
    public enum MonitorHdrSeverity
    {
        Good,
        Info,
        Warning,
    }

    /// <summary>The colour primaries and white point a screen reports (xy), or all zeros when Windows doesn't say.</summary>
    public sealed record MonitorHdrPrimaries(MonitorHdrXy Red, MonitorHdrXy Green, MonitorHdrXy Blue, MonitorHdrXy White)
    {
        public bool IsKnown => Red.X > 0 && Green.X > 0 && Blue.Y > 0;
    }

    /// <summary>Everything Windows says about one screen's colour: size, refresh, bit depth, HDR and brightness.</summary>
    public sealed record MonitorHdrInfo(
        string DeviceName,
        string Name,
        string FriendlyName,
        int X,
        int Y,
        int Width,
        int Height,
        bool IsPrimary,
        int RefreshHz,
        int CurrentBits,            // bits per colour channel in use now (0 = unknown)
        int PanelMaxBits,           // bits per colour the screen declares in its EDID (0 = unknown)
        string ColorFormat,         // RGB, YCbCr 4:4:4 ... or empty
        bool HdrSupported,
        bool HdrEnabled,
        bool WideColorEnabled,
        double MinNits,
        double PeakNits,
        double FullFrameNits,
        double SdrWhiteNits,        // Windows "SDR content brightness" (0 = unknown)
        MonitorHdrPrimaries Primaries)
    {
        /// <summary>How the screen is plugged in (BuiltIn, Hdmi, DisplayPort ...), or empty when Windows doesn't say.</summary>
        public string Connection { get; init; } = string.Empty;
        /// <summary>The size the screen declares (EDID); zeros when it doesn't.</summary>
        public MonitorHdrPanelSize Panel { get; init; } = new(0, 0, 0, 0);
        /// <summary>The refresh rates Windows offers at the resolution in use, lowest first.</summary>
        public IReadOnlyList<int> Rates { get; init; } = Array.Empty<int>();

        /// <summary>The diagonal in inches, or 0 when the size is unknown.</summary>
        public double DiagonalInches => Panel.WidthMm > 0 && Panel.HeightMm > 0 ? Math.Sqrt((double)Panel.WidthMm * Panel.WidthMm + (double)Panel.HeightMm * Panel.HeightMm) / 25.4 : 0;

        /// <summary>Pixels per inch of the panel itself (its own resolution when declared, else the one in use), or 0.</summary>
        public double PixelsPerInch
        {
            get
            {
                if (DiagonalInches <= 0) return 0;
                double w = Panel.NativeWidth > 0 ? Panel.NativeWidth : Width;
                double h = Panel.NativeHeight > 0 ? Panel.NativeHeight : Height;
                return Math.Sqrt(w * w + h * h) / DiagonalInches;
            }
        }

        public override string ToString() => IsPrimary ? $"{Name} ★" : Name;
    }

    /// <summary>A panel's physical size in millimetres and its own resolution, as its EDID declares them (zeros = not declared).</summary>
    public sealed record MonitorHdrPanelSize(int WidthMm, int HeightMm, int NativeWidth, int NativeHeight);

    /// <summary>One conclusion about a screen. The text comes from the language files (<c>Str_MonitorHdr_Verdict_{Key}</c>).</summary>
    public sealed record MonitorHdrVerdict(string Key, MonitorHdrSeverity Severity, object[] Args);

    /// <summary>How much of a standard colour space a screen's primaries cover, and how big its triangle is next to it.</summary>
    public sealed record MonitorHdrGamut(string Name, double CoveragePercent, double SizePercent);

    /// <summary>What a test picture is for; the page groups its tiles by this.</summary>
    public enum MonitorHdrPatternGroup
    {
        Gradients,
        Levels,
        ColorBrightness,
    }

    /// <summary>One full-screen test picture. The name shown comes from the language files (<c>Str_MonitorHdr_Pat_{Id}</c>).</summary>
    public sealed record MonitorHdrPattern(string Id, MonitorHdrPatternGroup Group);
}
