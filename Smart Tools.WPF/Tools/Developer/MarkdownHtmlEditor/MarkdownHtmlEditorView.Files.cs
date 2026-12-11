using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// MD &amp; HTML Editor, the Files card: Markdown / HTML / text files and folders go into a list (folders are opened
    /// up into their files), and a click on one opens it in the editor (asking first when there are unsaved changes).
    /// The list is not remembered between sessions.
    /// </summary>
    public partial class MarkdownHtmlEditorView
    {
        private const int MaxListedFiles = 500;

        private readonly ObservableCollection<BatchSource> _files = new();
        private readonly List<string> _addedFolders = new();
        private bool _filesReady;

        private void EnsureFilesList()
        {
            if (_filesReady) return;
            _filesReady = true;
            InputCard.ItemsSource = _files;
            InputCard.FileFilter = $"{Str("Str_MdHtml_FilterSupported")}|*.md;*.markdown;*.mdown;*.mkd;*.html;*.htm;*.xhtml;*.txt|{Str("Str_MdHtml_FilterAll")} (*.*)|*.*";
            _files.CollectionChanged += (_, _) => InputCard.SetEmpty(_files.Count == 0);
            InputCard.SetEmpty(true);
        }

        private async void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => await AddFilesAsync(e.Paths, openFirst: true);

        private async void InputCard_IncludeSubfoldersChanged(object? sender, EventArgs e)
        {
            if (_addedFolders.Count > 0) await AddFilesAsync(_addedFolders.ToList(), openFirst: false);
        }

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            _files.Clear();
            _addedFolders.Clear();
        }

        /// <summary>Adds the files (folders opened up into their files) and, when asked, opens the first new one.</summary>
        private async Task AddFilesAsync(IReadOnlyList<string> paths, bool openFirst)
        {
            EnsureFilesList();
            foreach (var folder in paths.Where(Directory.Exists))
                if (!_addedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _addedFolders.Add(folder);

            bool sub = InputCard.IncludeSubfolders;
            var found = await Task.Run(() => BatchFiles.Find(paths, sub, MarkdownHtmlEditorManager.CanOpen, MaxListedFiles).Files);

            BatchSource? first = null;
            foreach (var file in found)
            {
                if (_files.Count >= MaxListedFiles) break;
                if (_files.Any(f => string.Equals(f.FullPath, file, StringComparison.OrdinalIgnoreCase))) continue;
                var row = new BatchSource { FullPath = file };
                _files.Add(row);
                first ??= row;
            }

            if (found.Count == 0 && paths.Count > 0) ShowError(Str("Str_MdHtml_UnsupportedDrop"));
            else if (openFirst && first != null) await OpenFromListAsync(first);
        }

        private async void FileRow_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BatchSource row) await OpenFromListAsync(row);
        }

        private async Task OpenFromListAsync(BatchSource row)
        {
            if (!File.Exists(row.FullPath))
            {
                _files.Remove(row);   // moved or deleted since it was added
                ShowError(string.Format(Str("Str_MdHtml_OpenFailed"), row.Name, Str("Str_MdHtml_FileGone")));
                return;
            }
            string? before = _filePath;
            await OpenPathAsync(row.FullPath, askFirst: true);
            if (!string.Equals(before, _filePath, StringComparison.OrdinalIgnoreCase) || string.Equals(_filePath, row.FullPath, StringComparison.OrdinalIgnoreCase))
                MarkCurrent();
        }

        /// <summary>Highlights the row of the file that is open now (none for a new or saved-elsewhere document).</summary>
        private void MarkCurrent()
        {
            foreach (var f in _files) f.IsCurrent = string.Equals(f.FullPath, _filePath, StringComparison.OrdinalIgnoreCase);
        }

        private void BtnRemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BatchSource row) _files.Remove(row);
            e.Handled = true;
        }
    }
}
