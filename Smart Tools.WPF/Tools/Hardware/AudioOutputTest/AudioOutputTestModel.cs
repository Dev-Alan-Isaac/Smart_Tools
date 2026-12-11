namespace Smart_Tools.WPF.Models
{
    /// <summary>What the Audio Output Tester plays.</summary>
    public enum AudioTestKind
    {
        /// <summary>Each channel in turn, N beeps for channel N: shows every channel works and which is which.</summary>
        Channels,
        /// <summary>Same signal on both sides, or one side flipped: shows polarity / phase wiring.</summary>
        Phase,
        /// <summary>A steady tone of any pitch and shape.</summary>
        Tone,
        /// <summary>A slow glide from low to high pitch: finds dropouts, rattles and weak ranges.</summary>
        Sweep,
        /// <summary>Hiss, independent on every channel: compares loudness and balance.</summary>
        Noise,
        /// <summary>A tune made by the app, on both sides or one at a time.</summary>
        Music,
        /// <summary>The same blip on both sides, one of them late.</summary>
        Delay,
        /// <summary>Sound that moves from one side to the other, or is held louder on one side.</summary>
        Fly,
    }

    public enum AudioWaveform { Sine, Square, Triangle, Saw }

    public enum AudioNoiseColor { Pink, White }

    public enum AudioSide { Both, Left, Right, Alternate }

    public enum AudioFlySound { Music, Noise }

    public enum AudioPhaseMode
    {
        /// <summary>Every channel the same: the sound sits in the middle.</summary>
        InPhase,
        /// <summary>Right (every second channel) upside down: the sound is diffuse and thin in the bass.</summary>
        OutOfPhase,
        /// <summary>Switches between the two every few seconds.</summary>
        Alternate,
        /// <summary>A click that is positive on both sides, then positive left / negative right: the click should be the same direction.</summary>
        Click,
    }

    /// <summary>A song the user chose, decoded once to 16-bit stereo at the sound card's rate (at most <see cref="AudioOutputTestManager.MaxSongSeconds"/> seconds), so the audio thread only reads memory.</summary>
    public sealed class AudioSong
    {
        public AudioSong(string name, short[] samples, int rate, bool truncated)
        {
            Name = name;
            Samples = samples;
            Rate = rate;
            Truncated = truncated;
        }

        public string Name { get; }
        /// <summary>Interleaved left, right.</summary>
        public short[] Samples { get; }
        public int Rate { get; }
        public bool Truncated { get; }
        public long Frames => Samples.Length / 2;
        public double Seconds => Frames / (double)Rate;
    }

    /// <summary>Everything the generator needs to know; replaced as a whole when the user changes anything.</summary>
    public sealed record AudioTestConfig(
        AudioTestKind Kind,
        uint ChannelMask,
        double LevelDb,
        double Frequency,
        AudioWaveform Waveform,
        double SweepSeconds,
        AudioPhaseMode Phase,
        AudioNoiseColor Noise)
    {
        public AudioSide MusicSide { get; init; } = AudioSide.Both;
        /// <summary>Which ranges the tune is played in: <see cref="FullRange"/>, <see cref="EachRange"/> or one range's number.</summary>
        public int MusicBand { get; init; } = FullRange;

        public const int FullRange = -1, EachRange = -2;
        public double SweepFrom { get; init; } = 20;
        public double SweepTo { get; init; } = 20000;
        public double DelayMs { get; init; } = 150;
        /// <summary>Delay test: steady clicks to tap along with, instead of one side being late.</summary>
        public bool DelayTap { get; init; }
        public bool DelayLeftLate { get; init; }
        public bool FlyAuto { get; init; } = true;
        public double FlySeconds { get; init; } = 6;
        /// <summary>Where the sound is held when it is not flying: -1 = all left, 1 = all right.</summary>
        public double Balance { get; init; }
        public AudioFlySound FlySound { get; init; } = AudioFlySound.Music;
        /// <summary>The user's own song, played instead of the built-in tune in the Music test and in Fly; null = the built-in tune.</summary>
        public AudioSong? Song { get; init; }

        public static AudioTestConfig Default { get; } = new(AudioTestKind.Channels, uint.MaxValue, -30, 1000, AudioWaveform.Sine, 12, AudioPhaseMode.Alternate, AudioNoiseColor.Pink);
    }

    /// <summary>An output device Windows has active.</summary>
    public sealed record AudioOutputDevice(string Id, string Name, int Channels, int SampleRate, uint SpeakerMask, bool IsDefault)
    {
        public override string ToString() => IsDefault ? Name + " ★" : Name;
    }

    public sealed class AudioOutputTestSettings
    {
        public AudioTestKind Kind { get; set; } = AudioTestKind.Channels;
        public double LevelDb { get; set; } = -30;
        public double Frequency { get; set; } = 1000;
        public AudioWaveform Waveform { get; set; } = AudioWaveform.Sine;
        public double SweepSeconds { get; set; } = 12;
        public AudioPhaseMode Phase { get; set; } = AudioPhaseMode.Alternate;
        public AudioNoiseColor Noise { get; set; } = AudioNoiseColor.Pink;
        public AudioSide MusicSide { get; set; } = AudioSide.Both;
        public int MusicBand { get; set; } = AudioTestConfig.FullRange;
        public double SweepFrom { get; set; } = 20;
        public double SweepTo { get; set; } = 20000;
        public double DelayMs { get; set; } = 150;
        public bool DelayTap { get; set; } = true;
        /// <summary>The delay last measured by tapping, in ms, by device name.</summary>
        public Dictionary<string, int> MeasuredDelays { get; set; } = new();
        public bool DelayLeftLate { get; set; }
        public bool FlyAuto { get; set; } = true;
        public double FlySeconds { get; set; } = 6;
        public double Balance { get; set; }
        public AudioFlySound FlySound { get; set; } = AudioFlySound.Music;
        /// <summary>The song the user chose (a path; the file is read again when needed, never copied) and whether it replaces the built-in tune.</summary>
        public string SongPath { get; set; } = "";
        public bool UseSong { get; set; }
    }
}
