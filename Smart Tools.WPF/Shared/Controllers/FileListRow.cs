using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>One file in a <see cref="Controls.FileListPanel"/>. Tools add what they need to know about their files in a subclass.</summary>
    public class FileListRow : INotifyPropertyChanged
    {
        private bool _isCurrent;
        private bool _isChecked;
        private BitmapSource? _thumbnail;

        public string FullPath { get; init; } = "";

        public virtual string Name => Path.GetFileName(FullPath);

        /// <summary>The second line: the folder it is in, unless the tool has something better to say (size, "Saved").</summary>
        public virtual string Detail => Path.GetDirectoryName(FullPath) is { Length: > 0 } dir ? Path.GetFileName(dir) is { Length: > 0 } name ? name : dir : "";

        /// <summary>Short text in the picture's place while there is no picture (a clip's number, "PDF").</summary>
        public virtual string? Badge => null;

        /// <summary>What the small picture is made from.</summary>
        public virtual string PicturePath => FullPath;

        /// <summary>For "sort by name".</summary>
        public virtual string SortName => Name;

        /// <summary>For "sort by date".</summary>
        public virtual DateTime Modified => FullPath.Length == 0 ? default : File.GetLastWriteTimeUtc(FullPath);

        /// <summary>The row's tooltip: the path, and the second line in full (it is cut off in the list).</summary>
        public string Hint => (FullPath.Length > 0 ? FullPath : Name) + (Detail.Length > 0 ? "\n" + Detail : "");

        /// <summary>The second line is an error.</summary>
        public virtual bool IsFailed => false;

        /// <summary>The file that is open or previewed now (highlighted).</summary>
        public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

        /// <summary>Ticked, for "take the ticked files off the list".</summary>
        public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

        public BitmapSource? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            if (name == nameof(Detail)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Hint)));
        }

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnChanged(name);
            return true;
        }
    }

    /// <summary>
    /// Files the user took off a list one by one although the folder they are in is still added: a folder is read again when the list is
    /// remade, so the list has to remember them. Adding the file or its folder again brings them back.
    /// </summary>
    public sealed class RemovedFiles
    {
        private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string file) => _paths.Add(file);

        public void Clear() => _paths.Clear();

        /// <summary>A file or folder was added again.</summary>
        public void Restore(string path)
        {
            string inside = path.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            _paths.RemoveWhere(p => p.Equals(path, StringComparison.OrdinalIgnoreCase) || p.StartsWith(inside, StringComparison.OrdinalIgnoreCase));
        }

        public HashSet<string> Copy() => new(_paths, StringComparer.OrdinalIgnoreCase);
    }
}
