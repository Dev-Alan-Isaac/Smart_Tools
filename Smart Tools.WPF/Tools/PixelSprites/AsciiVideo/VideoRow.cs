using System.ComponentModel;
using System.IO;

namespace Smart_Tools.WPF.Views
{
    /// <summary>One video in the Files card of ASCII Studio's "Videos from files" tab.</summary>
    public sealed class VideoRow : INotifyPropertyChanged
    {
        private bool _isCurrent;

        public required string FullPath { get; init; }

        /// <summary>Added on its own (not found inside an added folder), so it can be taken off on its own.</summary>
        public bool IsLoose { get; init; }

        public string Name => Path.GetFileName(FullPath);

        /// <summary>The folder it is in.</summary>
        public string Subtitle => Path.GetFileName(Path.GetDirectoryName(FullPath) ?? "") is { Length: > 0 } n ? n : Path.GetDirectoryName(FullPath) ?? "";

        /// <summary>The one the Preview button reads (highlighted).</summary>
        public bool IsCurrent
        {
            get => _isCurrent;
            set
            {
                if (_isCurrent == value) return;
                _isCurrent = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}