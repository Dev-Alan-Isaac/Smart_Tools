using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The videos: the input card (folders, and loose files by parent folder) and the Files card (every video), made one after another with
    /// the same options. A click on a video makes it the one the preview shows. The list is not remembered between sessions.
    /// </summary>
    public partial class AsciiVideoView
    {
        private const int MaxFiles = 500;

        private readonly ObservableCollection<BatchSource> _sources = new();
        private readonly ObservableCollection<SourceRowGroup> _groups = new();   // the input card
        private readonly BulkObservableCollection<FileListRow> _files = new();   // the Files card
        private readonly RemovedFiles _removed = new();
        private Task _listing = Task.CompletedTask;
        private int _listRun;

        private void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => AddSources(e.Paths);

        internal void AddSources(IReadOnlyList<string> paths)
        {
            if (_busy) return;
            var pictures = paths.Where(p => File.Exists(p) && AsciiArtManager.IsPicture(p)).ToList();
            if (pictures.Count > 0) PicturesAdded?.Invoke(pictures, pictures.Count == paths.Count);
            foreach (string path in paths)
            {
                bool folder = Directory.Exists(path);
                if (!folder && !(File.Exists(path) && AsciiVideoMath.IsVideo(path))) continue;
                _removed.Restore(path);
                if (!_sources.Any(s => string.Equals(s.FullPath, path, StringComparison.OrdinalIgnoreCase)))
                    _sources.Add(new BatchSource { FullPath = path, IsFolder = folder });
            }
            HideStatus();
            _listing = ListFilesAsync();
        }

        private void InputCard_IncludeSubfoldersChanged(object? sender, EventArgs e) => _listing = ListFilesAsync();

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            if (_busy) return;
            _removed.Clear();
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

        private void RemoveFiles(IReadOnlyList<FileListRow> rows)
        {
            foreach (var row in rows)
            {
                _removed.Add(row.FullPath);
                if (_sources.FirstOrDefault(s => !s.IsFolder && string.Equals(s.FullPath, row.FullPath, StringComparison.OrdinalIgnoreCase)) is { } source) _sources.Remove(source);
            }
            _listing = ListFilesAsync();
        }

        /// <summary>The video the Preview button reads a frame from.</summary>
        private void PickForPreview(FileListRow row)
        {
            foreach (var f in _files) f.IsCurrent = ReferenceEquals(f, row);
            _file = row.FullPath;
            UpdateState();
        }

        /// <summary>Lists the videos (folders opened up) in the Files card; folder rows show their own count.</summary>
        private async Task ListFilesAsync()
        {
            int run = ++_listRun;
            var paths = _sources.ToList();
            var removed = _removed.Copy();
            bool include = InputCard.IncludeSubfolders;   // read here: a control can't be read from the worker thread
            List<string> Find(IEnumerable<string> from) =>
                BatchFiles.Find(from, include, p => AsciiVideoMath.IsVideo(p) && !removed.Contains(p), MaxFiles).Files;
            var (all, perFolder) = await Task.Run(() =>
                (Find(paths.Select(p => p.FullPath)), paths.Where(p => p.IsFolder).ToDictionary(p => p, p => Find(new[] { p.FullPath }).Count)));
            if (run != _listRun) return;
            foreach (var (folder, count) in perFolder) folder.Count = count;
            RebuildGroups();

            _files.ReplaceAll(FilesPanel.Arrange(all.Select(f => new FileListRow { FullPath = f })));
            var current = _files.FirstOrDefault(f => string.Equals(f.FullPath, _file, StringComparison.OrdinalIgnoreCase)) ?? _files.FirstOrDefault();
            _file = current?.FullPath ?? "";
            if (current != null) current.IsCurrent = true;
            FilesPanel.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_files.Count == 0 && _sources.Count > 0) ShowStatus(Loc.T("Str_AsciiVideo_NoVideosFound", "No videos were found in the list."), StatusKind.Warning);
            UpdateState();
        }
    }
}
