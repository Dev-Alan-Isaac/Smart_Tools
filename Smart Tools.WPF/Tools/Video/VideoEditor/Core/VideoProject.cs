using System.Globalization;

namespace Smart_Tools.WPF.Models
{
    // =====================================================================
    //  Video Editor project: plain immutable data, no WPF, no ffmpeg.
    //  One video track (clips play back to back, a clip may cross-fade into
    //  the one before it), one title track and two audio tracks where clips
    //  sit at any time. Every edit makes a new project (see TimelineEdit),
    //  which is what undo keeps.
    // =====================================================================

    public enum TransitionKind
    {
        None,
        Fade,
        FadeBlack,
        FadeWhite,
        Dissolve,
        WipeLeft,
        WipeRight,
        SlideLeft,
        SlideRight,
        CircleOpen,
    }

    /// <summary>How a video clip blends in from the one before it.</summary>
    public sealed record ClipTransition(TransitionKind Kind, double Seconds);

    /// <summary>A stretch of a video file on the video track. <see cref="In"/>/<see cref="Out"/> are seconds inside the file.</summary>
    public sealed record TimelineVideoClip(
        string Id,
        string Path,
        double In,
        double Out,
        double SourceSeconds,
        bool HasAudio,
        double Volume = 1,
        bool Muted = false,
        ClipTransition? Into = null)
    {
        public double Length => Math.Max(0, Out - In);
    }

    /// <summary>Where a title sits on the picture (3 x 3 grid).</summary>
    public enum TitlePlace
    {
        TopLeft, Top, TopRight,
        Left, Center, Right,
        BottomLeft, Bottom, BottomRight,
    }

    /// <summary>Text drawn over the picture from <see cref="Start"/> for <see cref="Length"/> seconds.</summary>
    public sealed record TimelineTitle(
        string Id,
        string Text,
        double Start,
        double Length,
        double Size = 0.08,          // text height as a share of the picture height
        string Color = "#FFFFFF",
        TitlePlace Place = TitlePlace.Bottom,
        bool Box = true,             // dark band behind the text
        double Fade = 0.3)
    {
        public double End => Start + Length;
    }

    /// <summary>A stretch of a sound (or the sound of a video) on audio track 0 or 1.</summary>
    public sealed record TimelineAudio(
        string Id,
        string Path,
        int Track,
        double Start,
        double In,
        double Out,
        double SourceSeconds,
        double Volume = 1,
        double FadeIn = 0,
        double FadeOut = 0)
    {
        public double Length => Math.Max(0, Out - In);
        public double End => Start + Length;
    }

    /// <summary>Picture size and frame rate of the result.</summary>
    public sealed record VideoProjectFrame(int Width, int Height, double Fps)
    {
        public static readonly VideoProjectFrame Default = new(1920, 1080, 30);
    }

    public sealed record VideoProject(
        string Name,
        VideoProjectFrame? Frame,
        IReadOnlyList<TimelineVideoClip> Video,
        IReadOnlyList<TimelineTitle> Titles,
        IReadOnlyList<TimelineAudio> Audio)
    {
        public static VideoProject Empty(string name) => new(name, null, Array.Empty<TimelineVideoClip>(), Array.Empty<TimelineTitle>(), Array.Empty<TimelineAudio>());

        public bool IsEmpty => Video.Count == 0 && Titles.Count == 0 && Audio.Count == 0;

        /// <summary>Every file the project reads.</summary>
        public IEnumerable<string> Files => Video.Select(v => v.Path).Concat(Audio.Select(a => a.Path)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What ffprobe said about a file the editor can use.</summary>
    public sealed record MediaFileInfo(string Path, double Seconds, bool HasVideo, bool HasAudio, int Width, int Height, double Fps)
    {
        public string Name => System.IO.Path.GetFileName(Path);
    }

    /// <summary>"1:02.40" style times for the editor (minutes:seconds.hundredths; hours when needed).</summary>
    public static class TimeText
    {
        public static string Format(double seconds, bool hundredths = true)
        {
            if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
            var t = TimeSpan.FromSeconds(Math.Round(seconds, 2));
            string frac = hundredths ? "." + (t.Milliseconds / 10).ToString("00", CultureInfo.InvariantCulture) : "";
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}{frac}"
                : $"{t.Minutes}:{t.Seconds:00}{frac}";
        }

        /// <summary>Reads "75", "1:15", "1:15.5", "0:01:15,5". False for anything else or a negative time.</summary>
        public static bool TryParse(string? text, out double seconds)
        {
            seconds = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] parts = text.Trim().Replace(',', '.').Split(':');
            if (parts.Length > 3) return false;
            double total = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                bool last = i == parts.Length - 1;
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < 0) return false;
                if (!last && (v != Math.Floor(v))) return false;
                if (i > 0 && v >= 60) return false;
                total = total * 60 + v;
            }
            seconds = total;
            return true;
        }
    }
}
