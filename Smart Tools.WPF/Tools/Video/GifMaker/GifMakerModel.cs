using Smart_Tools.WPF.Controllers;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Smart_Tools.WPF.Models
{
    // =====================================================================
    //  GIF Maker - plain data only. Planning (filters, sizes, estimates,
    //  the image list, settings) is in Controllers/GifMakerManager.cs;
    //  ffmpeg/ffprobe in GifMakerManager.Run.cs; decoding a finished GIF
    //  for the animated preview in GifMakerManager.Render.cs.
    // =====================================================================

    /// <summary>Where the frames come from (mode chips, read by Tag = enum name).</summary>
    public enum GifSourceMode
    {
        Video,
        Images
    }

    /// <summary>Colours and dithering: smaller files or better looks.</summary>
    public enum GifQuality
    {
        /// <summary>64 colours, light ordered dither.</summary>
        Small,

        /// <summary>128 colours, ordered dither.</summary>
        Balanced,

        /// <summary>256 colours, error-diffusion dither.</summary>
        Best
    }

    /// <summary>What fills the space around images of a different shape.</summary>
    public enum GifFill
    {
        Transparent,
        White,
        Black
    }

    /// <summary>The video picked in Video mode, as ffprobe reports it (rotation already applied to the size).</summary>
    public sealed record GifVideoInfo(string FullPath, TimeSpan Duration, int Width, int Height, double FrameRate, long SizeBytes)
    {
        public string Name => Path.GetFileName(FullPath);

        /// <summary>"0:42 · 1920×1080 · 30 fps".</summary>
        public string Details
        {
            get
            {
                var parts = new List<string> { GifText.FormatTime(Duration) };
                if (Width > 0 && Height > 0) parts.Add($"{Width}×{Height}");
                if (FrameRate > 0) parts.Add($"{FrameRate:0.##} fps");
                return string.Join(" · ", parts);
            }
        }
    }

    /// <summary>A file or folder to list images from.</summary>
    public sealed class GifImageSource
    {
        public required string FullPath { get; init; }
        public bool IsFolder { get; init; }
    }

    /// <summary>The input card's row for videos: their parent folder and how many are in it.</summary>
    public sealed class GifVideoFolder
    {
        public required string Name { get; init; }
        public required string Subtitle { get; init; }
        public required string ToolTip { get; init; }
        public required List<GifVideoJob> Members { get; init; }

        public static IEnumerable<GifVideoFolder> Build(IEnumerable<GifVideoJob> videos)
        {
            foreach (var g in videos.GroupBy(v => Path.GetDirectoryName(v.FullPath) ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var list = g.ToList();
                string name = Path.GetFileName(g.Key.TrimEnd('\\', '/'));
                if (name.Length == 0) name = g.Key;
                yield return new GifVideoFolder
                {
                    Name = name,
                    Subtitle = list.Count == 1 ? Path.GetFileName(list[0].FullPath) : Smart_Tools.WPF.Loc.F("Str_Validate_SrcNFiles", "{0} files", list.Count),
                    ToolTip = string.Join("\n", list.Take(15).Select(v => v.FullPath)),
                    Members = list,
                };
            }
        }
    }

    /// <summary>One row of the list, and one GIF when Create is pressed: a video, or a group of pictures.</summary>
    public abstract class GifJob : FileListRow
    {
        private string _picture = "";

        public abstract string Subtitle { get; }
        public abstract string ToolTip { get; }
        public override string Detail => Subtitle;

        /// <summary>The GIF's file name (no extension) when several are made at once.</summary>
        public abstract string OutputName { get; }

        /// <summary>The name, the line under it or the picture changed.</summary>
        public void Describe()
        {
            OnChanged(nameof(Name));
            OnChanged(nameof(Subtitle));
            OnChanged(nameof(Detail));
            OnChanged(nameof(IsFailed));
            if (_picture == PicturePath) return;
            _picture = PicturePath;
            Thumbnail = null;
            OnChanged(nameof(PicturePath));
        }
    }

    /// <summary>A video in the list, with its own start and end.</summary>
    public sealed class GifVideoJob : GifJob
    {
        /// <summary>The added folder it came from, or null when the file was added by itself.</summary>
        public string? FromFolder { get; init; }

        public GifVideoInfo? Info { get; set; }
        public string? Problem { get; set; }
        public double Start { get; set; }
        public double End { get; set; }

        public override bool IsFailed => Problem != null;
        public override string OutputName => Path.GetFileNameWithoutExtension(FullPath);
        public override string ToolTip => FullPath;
        public override string Subtitle => Problem
            ?? (Info == null ? "…" : $"{GifText.FormatPrecise(Start)} – {GifText.FormatPrecise(End)} · {Info.Details}");
    }

    /// <summary>Pictures that make one GIF, in play order: a folder's, or a set the user made.</summary>
    public sealed class GifImageGroup : GifJob
    {
        private string _name = "";

        /// <summary>The folder the group was made from, or null for a group of hand-picked files.</summary>
        public string? FolderPath => FullPath.Length > 0 ? FullPath : null;

        public BulkObservableCollection<GifImageItem> Frames { get; } = new();

        /// <summary>Folder pictures the user took out: listing the folder again doesn't bring them back.</summary>
        public HashSet<string> Removed { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Rename(string name)
        {
            _name = name;
            Describe();
        }

        public override string Name => _name;
        public override string PicturePath => Frames.FirstOrDefault()?.FullPath ?? "";
        public override string OutputName => _name;
        public override string ToolTip => FolderPath ?? _name;
        public override string Subtitle => Smart_Tools.WPF.Loc.N(Frames.Count, "Str_GifMaker_MsgImage1", "{0:N0} image", "Str_GifMaker_MsgImageN", "{0:N0} images", Frames.Count);
    }

    /// <summary>One frame in Images mode (one row in the Frames list).</summary>
    public sealed class GifImageItem : FileListRow
    {
        private int _number, _width, _height;
        private string? _problem;

        public long SizeBytes { get; init; }

        /// <summary>1-based place in the GIF.</summary>
        public int Number { get => _number; set { if (Set(ref _number, value)) OnChanged(nameof(Detail)); } }

        public int Width { get => _width; set { if (Set(ref _width, value)) OnChanged(nameof(Detail)); } }
        public int Height { get => _height; set { if (Set(ref _height, value)) OnChanged(nameof(Detail)); } }

        /// <summary>Why the image can't be used (ffprobe couldn't read it), else null.</summary>
        public string? Problem
        {
            get => _problem;
            set
            {
                if (!Set(ref _problem, value)) return;
                OnChanged(nameof(Detail));
                OnChanged(nameof(IsFailed));
            }
        }

        public override bool IsFailed => _problem != null;
        public override string SortName => FullPath;
        public override string Detail => _problem ?? $"{_number} · " + (_width > 0 && _height > 0 ? $"{_width} × {_height} · " : "") + GifText.FormatBytes(SizeBytes);
    }

    /// <summary>Everything one GIF needs from the sidebar and the trim bar.</summary>
    public sealed record GifOptions
    {
        public GifSourceMode Mode { get; init; } = GifSourceMode.Video;

        /// <summary>Video mode: frames per second in the GIF.</summary>
        public int Fps { get; init; } = 15;

        /// <summary>Largest width in pixels (0 = keep the source width). Never upscales.</summary>
        public int MaxWidth { get; init; } = 480;
        public GifQuality Quality { get; init; } = GifQuality.Balanced;

        /// <summary>How many times it plays: 0 = forever.</summary>
        public int Plays { get; init; }

        /// <summary>Video mode: playback speed (0.5 = slow motion, 2 = twice as fast).</summary>
        public double Speed { get; init; } = 1;

        /// <summary>Video mode: the selection in the source video.</summary>
        public double StartSeconds { get; init; }
        public double EndSeconds { get; init; }

        /// <summary>Images mode: how long each image stays on screen.</summary>
        public double SecondsPerImage { get; init; } = 0.5;

        /// <summary>Images mode: what's around images of another shape.</summary>
        public GifFill Fill { get; init; } = GifFill.Transparent;
    }

    /// <summary>A stage of making a GIF and how far along it is (0-100).</summary>
    public sealed record GifProgress(string Stage, double Percent);

    /// <summary>A finished GIF.</summary>
    public sealed record GifResult(string Path, long Bytes, int Width, int Height, int Frames, TimeSpan Length);

    /// <summary>Saved choices (%AppData%\Smart Tools\gif_maker.json). No folders.</summary>
    public sealed class GifSettings
    {
        public GifSourceMode Mode { get; set; } = GifSourceMode.Video;
        public int Fps { get; set; } = 15;
        public int MaxWidth { get; set; } = 480;
        public GifQuality Quality { get; set; } = GifQuality.Balanced;
        public int Plays { get; set; }
        public double Speed { get; set; } = 1;
        public double SecondsPerImage { get; set; } = 0.5;
        public GifFill Fill { get; set; } = GifFill.Transparent;
        public bool IncludeSubfolders { get; set; } = true;
        public bool AskEachTime { get; set; }
        public bool ClipsCollapsed { get; set; }
    }

    /// <summary>Small text helpers for this tool.</summary>
    public static class GifText
    {
        public static string FormatBytes(long bytes) => Smart_Tools.WPF.Controllers.ByteFormat.Format(bytes);

        /// <summary>"0:42", "1:02:03".</summary>
        public static string FormatTime(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

        /// <summary>"0:04.2" - the trim bar needs tenths.</summary>
        public static string FormatPrecise(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 100}"
                : $"{t.Minutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
        }

        public static string Plural(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";
    }
}
