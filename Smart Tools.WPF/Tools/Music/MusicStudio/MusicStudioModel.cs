namespace Smart_Tools.WPF.Models
{
    public enum StudioChannelKind { Instrument, Drums, Sample }

    /// <summary>One sound of the project (a row of the Beats grid, a strip of the Mixer).</summary>
    public sealed class StudioChannel
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public StudioChannelKind Kind { get; set; }
        public int Program { get; set; }
        /// <summary>The note a step of the Beats grid plays on this channel.</summary>
        public int Key { get; set; } = 60;
        public string SamplePath { get; set; } = "";
        public double Volume { get; set; } = 0.8;
        public double Pan { get; set; }
        public bool Mute { get; set; }
        public bool Solo { get; set; }
        public double Reverb { get; set; }
        public double Delay { get; set; }
        public double EqLow { get; set; }
        public double EqMid { get; set; }
        public double EqHigh { get; set; }
    }

    public sealed class StudioNote
    {
        public string Channel { get; set; } = "";
        public int Key { get; set; }
        public int Start { get; set; }
        public int Length { get; set; } = 24;
        public int Velocity { get; set; } = 100;
    }

    public sealed class StudioPattern
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public int Bars { get; set; } = 1;
        public List<StudioNote> Notes { get; set; } = new();
    }

    /// <summary>A pattern placed on the song timeline. It is as long as its pattern.</summary>
    public sealed class StudioClip
    {
        public string Pattern { get; set; } = "";
        public int Lane { get; set; }
        public int Bar { get; set; }
    }

    public sealed class StudioProject
    {
        /// <summary>Ticks in a quarter note; a step of the Beats grid is a sixteenth.</summary>
        public const int Ppq = 96;
        public const int Step = Ppq / 4;
        public const int Bar = Ppq * 4;
        public const int MaxBars = 2048;

        public double Bpm { get; set; } = 120;
        public List<StudioChannel> Channels { get; set; } = new();
        public List<StudioPattern> Patterns { get; set; } = new();
        public List<StudioClip> Clips { get; set; } = new();
    }

    public sealed class MusicStudioSettings
    {
        public string Project { get; set; } = "";
        public string InputDevice { get; set; } = "";
        public int Tab { get; set; }
        public bool ShowNoteNames { get; set; } = true;
    }
}
