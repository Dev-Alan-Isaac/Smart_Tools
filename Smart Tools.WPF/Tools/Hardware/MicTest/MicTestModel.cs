namespace Smart_Tools.WPF.Models
{
    /// <summary>What the Microphone test makes of the sound so far. The view turns each value into a message.</summary>
    public enum MicTestVerdict
    {
        Waiting,
        Silent,
        TooQuiet,
        Good,
        TooLoud,
        Clipping,
    }

    /// <summary>The pages of the Microphone test.</summary>
    public enum MicTestPage
    {
        Level,
        Record,
        Noise,
        Ranges,
        Spectrum,
        Tuning,
    }

    /// <summary>A reading of the running test. Levels are linear, 0-100 (100 is the loudest the microphone can send).</summary>
    public sealed record MicTestSnapshot(
        double CurrentPercent,
        double PeakPercent,
        double QuietestPercent,
        int ClippedBuffers,
        TimeSpan Elapsed);

    /// <summary>Remembered between visits: the microphone, whether to hear it and the sound tuning. Never a path.</summary>
    public sealed class MicTestSettings
    {
        public string DeviceName { get; set; } = "";
        public bool HearYourself { get; set; }
        public MicTestPage Page { get; set; }
        public int RecordSeconds { get; set; } = 5;

        /// <summary>The chosen curve (a MicEqPreset by name) and the nine gains of "my own" one.</summary>
        public string Preset { get; set; } = "Off";
        public double[] OwnGains { get; set; } = new double[9];

        /// <summary>Plugged into the pink jack (true) or USB (false): only changes the advice shown.</summary>
        public bool Jack { get; set; }
    }
}
