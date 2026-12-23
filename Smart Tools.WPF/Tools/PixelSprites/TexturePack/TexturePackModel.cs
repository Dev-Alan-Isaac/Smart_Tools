using Smart_Tools.WPF.Controllers;
using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;

namespace Smart_Tools.WPF.Models
{
    /// <summary>How a texture row stands: fine, worth a look, or left out of the pack.</summary>
    public enum PackTextureState { Ok, Warning, Error }

    /// <summary>One Minecraft version (or range) and the number its pack.mcmeta needs.</summary>
    public sealed record PackVersion(string Label, int Format, bool UsesMinMax)
    {
        public override string ToString() => Label;
    }

    /// <summary>A file or folder the user added (the card's list; the pictures themselves are in the texture list).</summary>
    public sealed class TextureSource
    {
        public required string FullPath { get; init; }
        public bool IsFolder { get; init; }
        public int Count { get; set; }

        public string Name => Path.GetFileName(FullPath.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : FullPath;
        public string Subtitle => IsFolder ? Loc.F("Str_TexturePack_MsgFolderSubtitle", "Folder · {0} PNG", Count) : Loc.T("Str_TexturePack_MsgFileSubtitle", "PNG file");
    }

    /// <summary>One picture and the Minecraft texture it will replace (for example "block/stone").</summary>
    public sealed class PackTexture : FileListRow
    {
        private string _slot = "";
        private int _width, _height;
        private PackTextureState _state;
        private string _message = "";

        /// <summary>The tick means "put it in the pack".</summary>
        public PackTexture() => IsChecked = true;

        public string FileName => Name;

        /// <summary>Where it goes inside assets/minecraft/textures, without ".png". Editable in the list.</summary>
        public string Slot { get => _slot; set => Set(ref _slot, value); }

        public int Width { get => _width; set { if (Set(ref _width, value)) OnChanged(nameof(Detail)); } }
        public int Height { get => _height; set { if (Set(ref _height, value)) OnChanged(nameof(Detail)); } }
        public override string Detail => _width > 0 ? $"{_width} × {_height}" : "";

        public PackTextureState State { get => _state; set => Set(ref _state, value); }
        public string Message { get => _message; set => Set(ref _message, value); }
    }

    /// <summary>The setup that is remembered (never the pictures or their paths).</summary>
    public sealed class TexturePackSettings
    {
        public string PackName { get; set; } = "My Texture Pack";
        public string Description { get; set; } = "Made with Smart Tools";
        public string VersionLabel { get; set; } = "";
        public bool IncludeSubfolders { get; set; } = true;
        public bool AsZip { get; set; } = true;
    }

    /// <summary>What an export did.</summary>
    public sealed record TexturePackResult(string? Path, int Written, int Skipped, string? Problem);
}
