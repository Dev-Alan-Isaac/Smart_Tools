namespace Smart_Tools.WPF.Controllers
{
    public enum PitchNotationKind { Scientific, Letter, Solfege }

    public sealed class PitchNotationSettings
    {
        public PitchNotationKind Kind { get; set; }
    }

    /// <summary>How the music tools write note names. Remembered in pitch_notation.json; UI thread only.</summary>
    public static class PitchNotation
    {
        private const string SettingsName = "pitch_notation";
        private static readonly string[] Letters = { "C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B" };
        private static readonly string[] Solfege = { "Do", "Do♯", "Re", "Re♯", "Mi", "Fa", "Fa♯", "Sol", "Sol♯", "La", "La♯", "Si" };
        private static PitchNotationKind? _current;

        public static event Action? Changed;

        public static PitchNotationKind Current
        {
            get
            {
                if (_current is { } known) return known;
                var saved = JsonSettings.Load<PitchNotationSettings>(SettingsName).Kind;
                _current = Enum.IsDefined(saved) ? saved : PitchNotationKind.Scientific;
                return _current.Value;
            }
            set
            {
                if (Current == value) return;
                _current = value;
                JsonSettings.Save(SettingsName, new PitchNotationSettings { Kind = value });
                Changed?.Invoke();
            }
        }

        public static string Name(int note, PitchNotationKind kind) => note is < 0 or > 127 ? "" : kind switch
        {
            PitchNotationKind.Letter => Letters[note % 12],
            PitchNotationKind.Solfege => Solfege[note % 12],
            _ => Letters[note % 12] + (note / 12 - 1),
        };

        public static string Name(int note) => Name(note, Current);
    }
}
