using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// ASCII videos from files: the input card (folders, and loose files by parent folder) and the Files card (every video): video files and folders, made one after another with the same
    /// options. A click on a video makes it the one the preview shows. The list is not remembered between sessions.
    /// </summary>
    public partial class AsciiVideoView
    {
        private const int MaxVideos = 500;

        private readonly ObservableCollection<BatchSource> _sources = new();
        private readonly ObservableCollection<SourceRowGroup> _groups = new();   // the input card
        private readonly ObservableCollection<VideoRow> _files = new();   // the Files card: one row per video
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
            }
            if (!_fromFiles) PageRequested?.Invoke(true);
            HideStatus();
        }

        private void InputCard_IncludeSubfoldersChanged(object? sender, EventArgs e) => _ = CountAsync();

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            if (_busy) return;
            _sources.Clear();
        }

        private void RebuildGroups()
        {
            _groups.Clear();
            foreach (var g in SourceRowGroup.Build(_sources, s => s.FullPath, s => s.IsFolder, s => s.Name, s => s.Subtitle)) _groups.Add(g);
        }

        private void BtnRemoveGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as FrameworkElement)?.Tag is not SourceRowGroup group) return;
            foreach (var source in group.Members.Cast<BatchSource>().ToList()) _sources.Remove(source);
        }

        private void BtnRemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as FrameworkElement)?.Tag is not VideoRow row) return;
            foreach (var source in _sources.Where(s => !s.IsFolder && string.Equals(s.FullPath, row.FullPath, StringComparison.OrdinalIgnoreCase)).ToList())
                _sources.Remove(source);
            e.Handled = true;
        }

        private void ShowFilesPanel() => FilesPanel.Visibility = _fromFiles && _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        private void SourceRow_Click(object sender, MouseButtonEventArgs e)
        {
            if (_busy || (sender as FrameworkElement)?.Tag is not VideoRow row) return;
            PickForPreview(row);
        }

        /// <summary>The video the Preview button reads a frame from.</summary>
        private void PickForPreview(VideoRow row)
        {
            foreach (var f in _files) f.IsCurrent = ReferenceEquals(f, row);
            _file = row.FullPath;
            UpdateState();
        }

        /// <summary>Lists the videos (folders opened up) for the Files card and the "n videos ready" line; folder rows show their own count.</summary>
        private async Task CountAsync()
        {
            int run = ++_countRun;
            var paths = _sources.ToList();
            bool include = InputCard.IncludeSubfolders;
            var (all, perFolder) = await Task.Run(() =>
            {
                var folders = paths.Where(p => p.IsFolder).ToDictionary(p => p, p => FindVideos(new[] { p.FullPath }, include).Count);
                return (FindVideos(paths.Select(p => p.FullPath).ToList(), include), folders);
            });
            if (run != _countRun) return;
            foreach (var (folder, count) in perFolder) folder.Count = count;
            RebuildGroups();

            var loose = new HashSet<string>(paths.Where(p => !p.IsFolder).Select(p => p.FullPath), StringComparer.OrdinalIgnoreCase);
            _files.Clear();
            foreach (string file in all) _files.Add(new VideoRow { FullPath = file, IsLoose = loose.Contains(file) });
            _fileCount = all.Count;

            var current = _files.FirstOrDefault(f => string.Equals(f.FullPath, _file, StringComparison.OrdinalIgnoreCase)) ?? _files.FirstOrDefault();
            _file = current?.FullPath ?? "";
            if (current != null) current.IsCurrent = true;
            ShowFilesPanel();
            UpdateState();
        }
    }
}