using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// ASCII Video Maker, the Videos list (From files): video files and folders, made one after another with the same
    /// options. A click on a video makes it the one the preview shows. The list is not remembered between sessions.
    /// </summary>
    public partial class AsciiVideoView
    {
        private const int MaxVideos = 500;

        private readonly ObservableCollection<BatchSource> _sources = new();
        private int _fileCount;
        private int _countRun;

        private static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        private static List<string> FindVideos(IReadOnlyList<string> paths, bool includeSubfolders) =>
            BatchFiles.Find(paths, includeSubfolders, IsVideo, MaxVideos).Files;

        private void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => AddSources(e.Paths);

        private void AddSources(IEnumerable<string> paths)
        {
            if (_busy) return;
            foreach (string path in paths)
            {
                bool folder = Directory.Exists(path);
                if (!folder && !(File.Exists(path) && IsVideo(path))) continue;
                if (_sources.Any(s => string.Equals(s.FullPath, path, StringComparison.OrdinalIgnoreCase))) continue;
                var row = new BatchSource { FullPath = path, IsFolder = folder };
                _sources.Add(row);
                if (!folder && _file.Length == 0) PickForPreview(row);
            }
            RbFile.IsChecked = true;
            HideStatus();
        }

        private void InputCard_IncludeSubfoldersChanged(object? sender, EventArgs e) => _ = CountAsync();

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            if (_busy) return;
            _sources.Clear();
            _file = "";
            UpdateState();
        }

        private void BtnRemoveSource_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as FrameworkElement)?.Tag is not BatchSource row) return;
            _sources.Remove(row);
            if (string.Equals(row.FullPath, _file, StringComparison.OrdinalIgnoreCase)) _file = "";
            UpdateState();
            e.Handled = true;
        }

        private void SourceRow_Click(object sender, MouseButtonEventArgs e)
        {
            if (_busy || (sender as FrameworkElement)?.Tag is not BatchSource { IsFolder: false } row) return;
            PickForPreview(row);
        }

        /// <summary>The video the Preview button reads a frame from.</summary>
        private void PickForPreview(BatchSource row)
        {
            foreach (var s in _sources) s.IsCurrent = ReferenceEquals(s, row);
            _file = row.FullPath;
            UpdateState();
        }

        /// <summary>Counts the videos in the list (folders opened up) for the "n videos ready" line; folders show their own count.</summary>
        private async Task CountAsync()
        {
            int run = ++_countRun;
            var paths = _sources.ToList();
            bool include = InputCard.IncludeSubfolders;
            var (total, perFolder) = await Task.Run(() =>
            {
                var folders = paths.Where(p => p.IsFolder).ToDictionary(p => p, p => FindVideos(new[] { p.FullPath }, include).Count);
                return (FindVideos(paths.Select(p => p.FullPath).ToList(), include).Count, folders);
            });
            if (run != _countRun) return;
            foreach (var (folder, count) in perFolder) folder.Count = count;
            _fileCount = total;
            UpdateState();
        }
    }
}
