using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// MD &amp; HTML Editor, the files: Markdown / HTML / text files and folders are added on the input card (one row per
    /// folder, loose files grouped by parent folder). The Files card on the right lists every file, those inside folders
    /// too; a click or the back / next buttons open one (asking first when there are unsaved changes).
    /// Nothing is remembered between sessions.
    /// </summary>
    public partial class MarkdownHtmlEditorView
    {
        private const int MaxListedFiles = 500;

        private readonly ObservableCollection<BatchSource> _files = new();        // the Files card
        private readonly List<BatchSource> _folders = new();
        private readonly Dictionary<BatchSource, BatchSource?> _origin = new();   // file -> the folder it came from (null = added on its own)
        private readonly ObservableCollection<SourceRowGroup> _groups = new();    // the input card
        private bool _filesReady;
        private bool _openingFromList;

        private void EnsureFilesList()
        {
            if (_filesReady) return;
            _filesReady = true;
            InputCard.ItemsSource = _groups;
            FilesList.ItemsSource = _files;
            InputCard.FileFilter = $"{Str("Str_MdHtml_FilterSupported")}|*.md;*.markdown;*.mdown;*.mkd;*.html;*.htm;*.xhtml;*.txt|{Str("Str_MdHtml_FilterAll")} (*.*)|*.*";
            InputCard.SetEmpty(true);
        }

        private async void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => await AddFilesAsync(e.Paths, openFirst: true);

        private async void InputCard_IncludeSubfoldersChanged(object? sender, EventArgs e)
        {
            foreach (var file in _files.Where(f => _origin[f] != null).ToList()) Forget(file);
            var loose = _files.Where(f => _origin[f] == null).ToList();
            foreach (var folder in _folders.ToList()) await AddFolderFilesAsync(folder);
            foreach (var file in loose.Where(_files.Contains)) _files.Move(_files.IndexOf(file), _files.Count - 1);   // folder files stay on top
            RebuildRows();
        }

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            _files.Clear();
            _origin.Clear();
            _folders.Clear();
            RebuildRows();
        }

        /// <summary>Adds files and folders and, when asked, opens the first new file.</summary>
        private async Task AddFilesAsync(IReadOnlyList<string> paths, bool openFirst)
        {
            EnsureFilesList();
            BatchSource? first = null;
            bool any = false;
            foreach (string path in paths)
            {
                if (Directory.Exists(path))
                {
                    var folder = _folders.FirstOrDefault(f => Same(f.FullPath, path));
                    if (folder == null) _folders.Add(folder = new BatchSource { FullPath = path, IsFolder = true });
                    var added = await AddFolderFilesAsync(folder);
                    first ??= added;
                    any |= folder.Count > 0;
                }
                else if (File.Exists(path) && MarkdownHtmlEditorManager.CanOpen(path))
                {
                    any = true;
                    var added = AddFile(path, null);   // always added, even when a first one is already picked
                    first ??= added;
                }
            }
            RebuildRows();

            if (!any && paths.Count > 0) ShowError(Str("Str_MdHtml_UnsupportedDrop"));
            else if (openFirst && first != null) await OpenFromListAsync(first);
        }

        /// <summary>Lists the folder's files that are not listed yet; returns the first new one.</summary>
        private async Task<BatchSource?> AddFolderFilesAsync(BatchSource folder)
        {
            bool sub = InputCard.IncludeSubfolders;
            var found = await Task.Run(() => BatchFiles.Find(new[] { folder.FullPath }, sub, MarkdownHtmlEditorManager.CanOpen, MaxListedFiles).Files);
            if (!_folders.Contains(folder)) return null;   // removed while it was being read

            BatchSource? first = null;
            foreach (var file in found)
            {
                var added = AddFile(file, folder);
                first ??= added;
            }
            folder.Count = _origin.Values.Count(o => o == folder);
            return first;
        }

        private BatchSource? AddFile(string path, BatchSource? folder)
        {
            if (_files.Count >= MaxListedFiles || _files.Any(f => Same(f.FullPath, path))) return null;
            var row = new BatchSource { FullPath = path };
            _origin[row] = folder;
            _files.Add(row);
            return row;
        }

        private void Forget(BatchSource file)
        {
            _files.Remove(file);
            _origin.Remove(file);
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private void RebuildRows()
        {
            foreach (var folder in _folders) folder.Count = _origin.Values.Count(o => o == folder);
            var sources = _folders.Concat(_files.Where(f => _origin[f] == null)).ToList();

            _groups.Clear();
            foreach (var g in SourceRowGroup.Build(sources, s => s.FullPath, s => s.IsFolder, s => s.Name, s => s.Subtitle)) _groups.Add(g);
            InputCard.SetEmpty(sources.Count == 0);
            FilesPanel.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            MarkCurrent();
        }

        private async void FileRow_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BatchSource row) await OpenFromListAsync(row);
        }

        private async void BtnPreviousFile_Click(object sender, RoutedEventArgs e) => await StepAsync(-1);

        private async void BtnNextFile_Click(object sender, RoutedEventArgs e) => await StepAsync(1);

        private int CurrentIndex => _files.ToList().FindIndex(f => f.IsCurrent);

        /// <summary>Opens the file before or after the open one (the first one when the open document is not in the list).</summary>
        private async Task StepAsync(int by)
        {
            int current = CurrentIndex;
            int next = current < 0 ? 0 : current + by;
            if (next >= 0 && next < _files.Count) await OpenFromListAsync(_files[next]);
        }

        private async Task OpenFromListAsync(BatchSource row)
        {
            if (_openingFromList) return;
            if (!File.Exists(row.FullPath))
            {
                Forget(row);   // moved or deleted since it was added
                RebuildRows();
                ShowError(string.Format(Str("Str_MdHtml_OpenFailed"), row.Name, Str("Str_MdHtml_FileGone")));
                return;
            }
            _openingFromList = true;
            try { await OpenPathAsync(row.FullPath, askFirst: true); }
            finally { _openingFromList = false; }
            if (row.IsCurrent) FilesList.ScrollIntoView(row);
        }

        /// <summary>Highlights the row of the file that is open now and updates the position and the back / next buttons.</summary>
        private void MarkCurrent()
        {
            foreach (var f in _files) f.IsCurrent = _filePath != null && Same(f.FullPath, _filePath);
            int current = CurrentIndex;
            TxtFilePosition.Text = current < 0 ? $"- / {_files.Count}" : $"{current + 1} / {_files.Count}";
            BtnPreviousFile.IsEnabled = current > 0;
            BtnNextFile.IsEnabled = _files.Count > 0 && current < _files.Count - 1;
        }

        private void BtnRemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BatchSource row) { Forget(row); RebuildRows(); }
            e.Handled = true;
        }

        private void BtnRemoveGroup_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not SourceRowGroup group) return;
            foreach (var source in group.Members.Cast<BatchSource>().ToList())
            {
                if (!source.IsFolder) { Forget(source); continue; }
                foreach (var file in _files.Where(f => _origin[f] == source).ToList()) Forget(file);
                _folders.Remove(source);
            }
            RebuildRows();
        }
    }
}
