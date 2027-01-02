using Smart_Tools.WPF.Controllers;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Smart_Tools.WPF.Models
{
    // =====================================================================
    //  Find Similar Files data model. No WPF types: thumbnails are held as
    //  object (the view assigns an ImageSource) and the old Visibility
    //  properties are gone - the XAML uses DataTriggers on IsKeep instead.
    // =====================================================================

    /// <summary>
    /// How similarity is measured. Every value the old combo box had is kept
    /// so saved settings and other code still parse, but only the ones
    /// <see cref="IsImplemented"/> reports are offered in the sidebar (the
    /// old view listed nine methods that just threw "not implemented").
    /// </summary>
    public enum SimilarDetectionMethod
    {
        // Images
        PHash,
        WHash,
        DHash,
        Ssim,
        FeatureMatching,

        // Video
        VideoFrameHash,
        VideoFrameSsim,
        VideoPerceptualHash,
        VideoSceneDetection,
        VideoMotionFlow,

        // Audio
        AudioChromaprint,
        AudioMfcc,
        AudioSpectrogramSsim,
        AudioShazam,

        // Current engines (the values above are older ones, kept so saved settings still parse and mapped to these)
        /// <summary>Images: perceptual hash in every rotation/mirror, plus ORB + RANSAC for crops and edits (OpenCV).</summary>
        ImageOpenCv,
        /// <summary>Video: frame hashes aligned over time, so trims, other codecs/resolutions and mirrored copies match (OpenCV).</summary>
        VideoOpenCv,
        /// <summary>Audio: spectrum peaks, any format, trims and offsets.</summary>
        AudioFingerprint,
        /// <summary>Every picture, video and song in the folders in one run: each file is compared only with files of its own kind, by that kind's method.</summary>
        AutoAllTypes,
        /// <summary>Documents and spreadsheets by the words or rows inside them (<see cref="DocumentMatcher"/>).</summary>
        DocumentContents,
    }

    public enum MediaKind
    {
        Image,
        Video,
        Audio,
        Unsupported,
        Document,   // last: saved results hold these as numbers
    }

    /// <summary>Which copy in each group to keep when auto-selecting.</summary>
    public enum SimilarKeepRule
    {
        /// <summary>Highest resolution, then largest file - usually the original.</summary>
        BestQuality,
        LargestFile,
        Oldest,
        Newest,
        /// <summary>Video and audio: the longest one; files without a length fall back to the best quality.</summary>
        Longest,
        SmallestFile,
    }

    public enum SimilarScanPhase
    {
        Listing,
        Fingerprinting,
        /// <summary>Reading in full the videos that share something with another one.</summary>
        Reading,
        /// <summary>Comparing every file with the others (hash pass, crop check, frame alignment, audio queries).</summary>
        Matching,
        /// <summary>Opening the video pairs that may be copies, to look closer.</summary>
        Checking,
        /// <summary>Looking for short files inside long ones.</summary>
        Clips,
        Grouping,
        Done,
    }

    public sealed class SimilarScanOptions
    {
        public List<string> Folders { get; init; } = new();
        public bool IncludeSubfolders { get; init; } = true;
        public bool IgnoreSystemFiles { get; init; } = true;
        public SimilarDetectionMethod Method { get; init; } = SimilarDetectionMethod.ImageOpenCv;

        /// <summary>Images: also look for cropped/edited copies (slower, uses ORB feature matching).</summary>
        public bool FindCroppedCopies { get; init; } = true;

        /// <summary>Smaller files are left out.</summary>
        public long MinFileSizeBytes { get; init; }

        /// <summary>
        /// Videos: a quick look at every one, a full read only for those that share their sound or several pictures with
        /// another, and only some frames of long ones. Misses a copy with other sound that was also cut or saved again.
        /// </summary>
        public bool FastVideo { get; init; } = true;

        /// <summary>Video and audio: also look for short files that are a part of a long one (reads every long file in full).</summary>
        public bool FindShortClips { get; init; }

        /// <summary>Also compare with files outside the folders whose signature an earlier scan saved.</summary>
        public bool CompareEarlier { get; init; }

        /// <summary>70-100: how alike files must be to the kept one to share its group. Same scale as the "% alike" in the results.</summary>
        public double ThresholdPercent { get; set; } = 85;

        /// <summary>False when one of the folders is on a hard disk, which gets slower when many files are read at once.</summary>
        public bool SolidState { get; set; } = true;

        /// <summary>
        /// Files of this kind read at once (also bounds concurrent ffmpeg processes). Videos and sounds each start a program
        /// that uses about two cores. That also holds on a hard disk: files are read ahead there, one at a time
        /// (<c>ReadAheadAsync</c>), and decoded from memory (measured: 4 -> 8 = almost twice as fast).
        /// </summary>
        public int Workers(MediaKind kind)
        {
            int cores = Math.Max(2, Environment.ProcessorCount);
            if (kind == MediaKind.Video) return Math.Clamp(cores / 2, Math.Min(4, cores), 8);
            if (!SolidState) return 2;
            return kind == MediaKind.Image ? cores : Math.Clamp(cores / 2, Math.Min(4, cores), 8);
        }
    }

    /// <summary>Posted about ten times a second.</summary>
    public readonly record struct SimilarScanProgress(SimilarScanPhase Phase, int Processed, int Total, string CurrentPath, MediaKind? Kind = null)
    {
        /// <summary>0-100 of the step that is running; null while listing.</summary>
        public double? Percent => Phase switch
        {
            SimilarScanPhase.Listing => null,
            not (SimilarScanPhase.Grouping or SimilarScanPhase.Done) => Total > 0 ? Processed * 100.0 / Total : 100,
            _ => 100,
        };
    }

    public sealed class SimilarScanResult
    {
        public List<SimilarGroup> Groups { get; init; } = new();
        public MediaKind Kind { get; init; }
        public int FilesScanned { get; init; }
        public int UnreadableFiles { get; init; }
        /// <summary>Files whose picture/video signature was already known from an earlier (or interrupted) scan, so they were not read again.</summary>
        public int FilesFromCache { get; init; }
        /// <summary>Files of earlier scans, outside the folders, that were compared with as well. Not counted in the two above.</summary>
        public int EarlierFiles { get; init; }
        public int InaccessibleFolders { get; init; }
        public int SkippedLinks { get; init; }
        public TimeSpan Elapsed { get; init; }

        /// <summary>Auto scans only: songs were left out because ffmpeg.exe / ffprobe.exe were not found.</summary>
        public bool SkippedAudioNoFfmpeg { get; init; }

        /// <summary>Where each clip found starts in its long file, so the compare view opens there.</summary>
        public List<(MomentPair Pair, SharedMoment Moment)> ClipMoments { get; init; } = new();

        public int FileCount => Groups.Sum(g => g.ItemCount);
        public long ReclaimableBytes => Groups.Sum(g => g.PotentialBytes);
    }

    /// <summary>One file in a similarity group.</summary>
    public sealed class SimilarFileItem : INotifyPropertyChanged, Views.IPickableRow
    {
        private bool _isSelected;
        private bool _isKeep;
        private object? _thumbnail;

        public required string FullPath { get; init; }
        public required string Name { get; init; }
        public required string Folder { get; init; }
        public required long SizeBytes { get; init; }
        public string Size => SimilarText.FormatBytes(SizeBytes);
        public MediaKind Kind { get; init; }
        public DateTime ModifiedTime { get; init; }
        public string Modified => ModifiedTime == default ? "" : ModifiedTime.ToString("yyyy-MM-dd HH:mm");

        /// <summary>Fingerprint as hex (shown in the Hash column).</summary>
        public string Hash { get; init; } = "";

        /// <summary>How this copy differs from the rest of its group: "Flipped · Cropped · Different format". Empty for the original.</summary>
        public string Why { get; set; } = "";
        public bool HasWhy => Why.Length > 0;

        /// <summary>Paths of files in this group that match the kept copy but not this one; null when it matches all of them.</summary>
        public HashSet<string>? Unlike { get; set; }

        /// <summary>
        /// May this be ticked as a copy of <paramref name="other"/>? A document only when the content is the same
        /// (<see cref="DocumentSketch.ContentId"/>): an older version is worth showing, not worth deleting by rule.
        /// A file outside the chosen folders never.
        /// </summary>
        public bool Matches(SimilarFileItem other) =>
            !Earlier && (Kind == MediaKind.Document ? Hash == other.Hash : Unlike?.Contains(other.FullPath) != true);

        /// <summary>Not in the folders of this scan: known from an earlier one.</summary>
        public bool Earlier { get; init; }

        /// <summary>Documents: words, or rows of a spreadsheet.</summary>
        public int Units { get; init; }
        public string Length => Kind != MediaKind.Document ? "" : DocumentSketcher.IsSheet(Name)
            ? Loc.F("Str_Similar_Rows", "{0:N0} rows", Units)
            : Loc.F("Str_Similar_Words", "{0:N0} words", Units);

        /// <summary>Seconds, for video and audio (0 = unknown).</summary>
        public double DurationSeconds { get; init; }
        public string Duration => DurationSeconds > 0 ? SimilarText.FormatDuration(DurationSeconds) : "";

        public int Width { get; init; }
        public int Height { get; init; }
        public string Resolution => Width > 0 && Height > 0 ? $"{Width}x{Height}" : "";
        public long PixelCount => (long)Width * Height;

        /// <summary>"4032x3024 · 3.1 MB" / "0:42 · 1920x1080 · 12 MB" - the compare cards' detail line.</summary>
        public string Details => string.Join(" · ", new[] { Duration, Resolution, Length, Size }.Where(s => s.Length > 0));

        /// <summary>Resolution for a picture, words or rows for a document, length for a video or song (the one details column when a scan mixes kinds).</summary>
        public string Shape => Kind switch { MediaKind.Image => Resolution, MediaKind.Document => Length, _ => Duration };

        public bool HasDuration => Duration.Length > 0;
        public bool HasResolution => Resolution.Length > 0;

        /// <summary>Set once groups are numbered.</summary>
        public SimilarGroup? GroupInfo { get; set; }

        Views.IPickableGroup? Views.IPickableRow.Owner => GroupInfo;

        /// <summary>Old group id, kept for callers that read it.</summary>
        public int Group => GroupInfo?.Id ?? 0;

        /// <summary>Marked for Move / Delete.</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                OnPropertyChanged();
                GroupInfo?.Refresh();
            }
        }

        /// <summary>The copy to keep.</summary>
        public bool IsKeep
        {
            get => _isKeep;
            set
            {
                if (_isKeep == value) return;
                _isKeep = value;
                OnPropertyChanged();
            }
        }

        /// <summary>An ImageSource set by the view.</summary>
        public object? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public static string FormatBytes(long bytes) => SimilarText.FormatBytes(bytes);
    }

    /// <summary>Files judged similar to each other - always one media kind.</summary>
    public sealed class SimilarGroup : INotifyPropertyChanged, Views.IPickableGroup
    {
        /// <summary>Position in the results (1-based, renumbered after files are removed).</summary>
        public int Id { get; set; }
        public List<SimilarFileItem> Items { get; init; } = new();
        public int SimilarityPercent { get; set; }
        public MediaKind Kind { get; init; }

        /// <summary>A long file (kept) and short files that are parts of it. They are not copies: nothing is ever ticked by rule.</summary>
        public bool IsClips { get; init; }

        public int ItemCount => Items.Count;

        IReadOnlyList<Views.IPickableRow> Views.IPickableGroup.Rows => Items;

        private bool _isPicked;

        /// <summary>The group's rows are all highlighted in the grid.</summary>
        public bool IsPicked
        {
            get => _isPicked;
            set
            {
                if (_isPicked == value) return;
                _isPicked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPicked)));
            }
        }

        /// <summary>Ticks every copy that matches the kept one; a group of clips is never ticked.</summary>
        public void CheckAllButKept()
        {
            var keeper = Items.FirstOrDefault(i => i.IsKeep);
            foreach (var i in Items) i.IsSelected = !IsClips && !i.IsKeep && (keeper == null || i.Matches(keeper));
        }

        /// <summary>What keeping only the keeper, and what doesn't match it, would free.</summary>
        public long PotentialBytes
        {
            get
            {
                if (IsClips) return 0;
                var keeper = Items.FirstOrDefault(i => i.IsKeep);
                return Items.Where(i => !i.IsKeep && (keeper == null || i.Matches(keeper))).Sum(i => i.SizeBytes);
            }
        }

        /// <summary>Old name, kept for callers.</summary>
        public long ReclaimableBytes => PotentialBytes;

        public long SelectedReclaimableBytes => Items.Where(i => i.IsSelected).Sum(i => i.SizeBytes);
        public int SelectedCount => Items.Count(i => i.IsSelected);
        public bool AllSelected => Items.Count > 0 && Items.All(i => i.IsSelected);

        /// <summary>Space all the group's files take up.</summary>
        public long TotalBytes => Items.Sum(f => f.SizeBytes);
        public string TotalText => Loc.F("Str_Groups_TotalSize", "{0} in total", SimilarText.FormatBytes(TotalBytes));

        public string Title => $"Group {Id}";
        public string Subtitle => $"{ItemCount} files · {SimilarityPercent}% alike";
        public string FilesText => $"{ItemCount} files";
        public string PercentText => $"{SimilarityPercent}%";
        public string SelectionText => SelectedCount == 0
            ? "nothing selected"
            : $"{SelectedCount} selected · {SimilarText.FormatBytes(SelectedReclaimableBytes)}";

        private bool _isExpanded = true;

        /// <summary>Whether the group's rows are showing. Lives on the group, not the grid row, so scrolling and recycling can't mix states up.</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }

        /// <summary>Makes <paramref name="chosen"/> the keeper and selects every other copy that matches it (one that only matched the old keeper is left alone).</summary>
        public void SetKeep(SimilarFileItem chosen)
        {
            if (IsClips) return;
            foreach (var item in Items)
            {
                bool keep = ReferenceEquals(item, chosen);
                item.IsKeep = keep;
                item.IsSelected = !keep && item.Matches(chosen);
            }
            Refresh();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Refresh()
        {
            foreach (string name in new[] { nameof(SelectedReclaimableBytes), nameof(SelectedCount), nameof(AllSelected), nameof(SelectionText),
                                             nameof(ItemCount), nameof(Subtitle), nameof(FilesText), nameof(PercentText), nameof(PotentialBytes), nameof(TotalBytes), nameof(TotalText), nameof(Title) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>Remembered between sessions (similar_files.json in %AppData%\Smart Tools).</summary>
    public sealed class SimilarFinderSettings
    {
        public List<string> Folders { get; set; } = new();
        public SimilarDetectionMethod Method { get; set; } = SimilarDetectionMethod.ImageOpenCv;
        public bool FindCroppedCopies { get; set; } = true;
        public bool FastVideo { get; set; } = true;
        public bool FindShortClips { get; set; }
        public bool CompareEarlier { get; set; }
        public double ThresholdPercent { get; set; } = 85;
        public bool IncludeSubfolders { get; set; } = true;
        public bool IgnoreSystemFiles { get; set; } = true;
        public long MinFileSizeBytes { get; set; }
        public SimilarKeepRule KeepRule { get; set; } = SimilarKeepRule.BestQuality;
        /// <summary>Kinds that keep by their own rule instead of <see cref="KeepRule"/>.</summary>
        public Dictionary<MediaKind, SimilarKeepRule> KindKeepRules { get; set; } = new();
        public SimilarKeepRule RuleFor(MediaKind kind) => KindKeepRules.TryGetValue(kind, out var rule) ? rule : KeepRule;
        public bool SendToRecycleBin { get; set; } = true;
        public GroupSortOrder GroupSort { get; set; }
        /// <summary>Compare player volume/mute; null until the user changes them (then the compare starts muted).</summary>
        public double? CompareVolume { get; set; }
        public bool? CompareMuted { get; set; }
        /// <summary>Work out where video pairs match as soon as they are found; off = only when a pair is opened.</summary>
        public bool PrepareMoments { get; set; } = true;
    }

    public static class SimilarText
    {
        /// <summary>The longest length taken as real: 7 days. Anything beyond is a damaged header, not a recording.</summary>
        public const double MaxSaneSeconds = 7 * 24 * 3600.0;

        /// <summary>A length from a file header, or 0 ("unknown") when it is NaN, infinite, negative or absurd.</summary>
        public static double SaneSeconds(double seconds) =>
            double.IsFinite(seconds) && seconds > 0 && seconds <= MaxSaneSeconds ? seconds : 0;

        public static string FormatBytes(long bytes) => Smart_Tools.WPF.Controllers.ByteFormat.Format(bytes);

        /// <summary>"m:ss", or "h:mm:ss" past an hour - like media players.</summary>
        public static string FormatDuration(double totalSeconds)
        {
            // A damaged file can report a length of 9223372036854775807 or NaN; TimeSpan.FromSeconds would throw on it.
            if (!double.IsFinite(totalSeconds) || totalSeconds > MaxSaneSeconds) return "?";
            var span = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes}:{span.Seconds:00}";
        }
    }

    /// <summary>Media kind by extension.</summary>
    public static class FileTypeDetector
    {
        private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif",
        };

        private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp", ".ts", ".mts", ".m2ts",
        };

        private static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".aac", ".ogg", ".wma", ".m4a", ".opus", ".aiff", ".aif",
        };

        /// <summary>Documents only exist for Find Similar; for other tools (<see cref="Detect"/>) they are not media.</summary>
        public static bool IsKind(string path, MediaKind kind) =>
            kind == MediaKind.Document ? DocumentSketcher.Formats.Contains(Path.GetExtension(path)) : Detect(path) == kind;

        public static MediaKind Detect(string path)
        {
            string ext = Path.GetExtension(path);
            if (ImageExt.Contains(ext)) return MediaKind.Image;
            if (VideoExt.Contains(ext)) return MediaKind.Video;
            if (AudioExt.Contains(ext)) return MediaKind.Audio;
            return MediaKind.Unsupported;
        }
    }
}
