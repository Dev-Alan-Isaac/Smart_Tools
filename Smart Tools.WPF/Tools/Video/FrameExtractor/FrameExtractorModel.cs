using Smart_Tools.WPF.Controllers;
using System.ComponentModel;
using System.IO;

namespace Smart_Tools.WPF.Models
{
    /// <summary>A file or folder added on the Input card.</summary>
    public sealed class VideoSource
    {
        public required string FullPath { get; init; }
        public bool IsFolder { get; init; }
        public int Count { get; set; }

        public string Name => Path.GetFileName(FullPath.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : FullPath;
        public string Subtitle => IsFolder ? $"Folder · {Count} video{(Count == 1 ? "" : "s")}" : "Video";
    }

    /// <summary>A row of the input card: an added folder, or the loose videos that share a parent folder.</summary>
    public sealed class VideoSourceGroup
    {
        public required string Name { get; init; }
        public required string Subtitle { get; init; }
        public required string ToolTip { get; init; }
        public required bool IsFolder { get; init; }
        public required List<VideoSource> Members { get; init; }

        public static List<VideoSourceGroup> Build(IEnumerable<VideoSource> sources)
        {
            var list = sources.ToList();
            var result = new List<VideoSourceGroup>();
            foreach (var f in list.Where(s => s.IsFolder))
                result.Add(new VideoSourceGroup { Name = f.Name, Subtitle = f.Subtitle, ToolTip = f.FullPath, IsFolder = true, Members = new() { f } });
            foreach (var g in list.Where(s => !s.IsFolder).GroupBy(s => Path.GetDirectoryName(s.FullPath) ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var members = g.ToList();
                string name = Path.GetFileName(g.Key.TrimEnd('\\', '/'));
                if (name.Length == 0) name = g.Key;
                result.Add(new VideoSourceGroup
                {
                    Name = name,
                    Subtitle = members.Count == 1 ? Path.GetFileName(members[0].FullPath) : Smart_Tools.WPF.Loc.F("Str_Validate_SrcNFiles", "{0} files", members.Count),
                    ToolTip = string.Join("\n", members.Take(15).Select(m => m.FullPath)),
                    IsFolder = false,
                    Members = members,
                });
            }
            return result;
        }
    }

    /// <summary>One video in the list. The length is read in the background; a file that can't be read says why.</summary>
    public sealed class VideoItem : INotifyPropertyChanged
    {
        private double? _duration;
        private string? _problem;
        private bool _reading = true;

        public required string FullPath { get; init; }
        public string Name => Path.GetFileName(FullPath);

        public double? Duration
        {
            get => _duration;
            set { _duration = value; _reading = false; OnChanged(); OnChanged(nameof(Detail)); }
        }

        /// <summary>Why the video can't be used; null when it is fine (or not read yet).</summary>
        public string? Problem
        {
            get => _problem;
            set { _problem = value; _reading = false; OnChanged(); OnChanged(nameof(Detail)); OnChanged(nameof(HasProblem)); }
        }

        public bool HasProblem => _problem != null;

        public string Detail => _problem != null ? "Can't be read" : _duration is { } d ? "Length " + FrameExtractorManager.FormatTime(d) : _reading ? "Reading..." : "";

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>A moment chosen for "Pick moments", shown as a chip that can be removed.</summary>
    public sealed record MomentChip(double Seconds)
    {
        public string Label => FrameExtractorManager.FormatTime(Seconds);
    }
}
