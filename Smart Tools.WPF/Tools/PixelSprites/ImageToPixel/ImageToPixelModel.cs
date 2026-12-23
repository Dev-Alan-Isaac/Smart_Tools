using Smart_Tools.WPF.Controllers;
using System.IO;

namespace Smart_Tools.WPF.Models
{
    public enum PixelItemStatus { Pending, Working, Done, Failed }

    /// <summary>A file or folder added on the Input card.</summary>
    public sealed class PixelSource
    {
        public required string FullPath { get; init; }
        public bool IsFolder { get; init; }
        public int Count { get; set; }

        public string Name => Path.GetFileName(FullPath.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : FullPath;
        public string Subtitle => IsFolder ? $"Folder · {Count} picture{(Count == 1 ? "" : "s")}" : "Picture";
    }

    /// <summary>One picture in the list: what it is, and how its conversion went.</summary>
    public sealed class PixelItem : FileListRow
    {
        private PixelItemStatus _status;
        private string _message = "";

        public PixelItemStatus Status
        {
            get => _status;
            set { if (Set(ref _status, value)) { OnChanged(nameof(Detail)); OnChanged(nameof(IsFailed)); } }
        }

        public string Message
        {
            get => _message;
            set { if (Set(ref _message, value)) OnChanged(nameof(Detail)); }
        }

        public override bool IsFailed => _status == PixelItemStatus.Failed;

        public override string Detail => _status switch
        {
            PixelItemStatus.Working => Loc.T("Str_AsciiArt_ItemWorking", "Working..."),
            PixelItemStatus.Done => Loc.F("Str_ImageToPixel_ItemSaved", "Saved {0}", _message),
            PixelItemStatus.Failed => _message,
            _ => base.Detail,
        };
    }
}
