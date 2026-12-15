using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Smart_Tools.WPF.Views
{
    /// <summary>The list of added pictures: each is read once, in turn, and keeps its own text.</summary>
    public partial class ScreenOcrView
    {
        private const int MaxFiles = 200;

        private readonly ObservableCollection<OcrFileRow> _files = new();
        private readonly ObservableCollection<OcrFileGroup> _groups = new();
        private OcrFileRow? _shownRow;   // null while the picture on screen is a capture or a paste
        private bool _batch;
        private bool _stopBatch;
        private bool _manyFiles;

        private void InitFiles()
        {
            InputCard.ItemsSource = _groups;
            InputCard.FileFilterProvider = () => S("FilterPictures", "Pictures") + "|" + string.Join(";", ImageExtensions.Select(x => "*" + x)) + "|"
                                                + S("FilterAll", "All files") + "|*.*";
        }

        private async void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => await AddFilesAsync(e.Paths);

        private void InputCard_ManageRequested(object? sender, EventArgs e)
        {
            if (_batch || _capturing) return;
            if (InputFilesDialog.Ask(S("ManageTitle", "Pictures in the list"), _files.Select(f => f.Path).ToList()) is not { Count: > 0 } gone) return;
            var set = new HashSet<string>(gone, StringComparer.OrdinalIgnoreCase);
            RemoveRows(_files.Where(f => set.Contains(f.Path)).ToList());
        }

        /// <summary>Takes off the pictures that are no longer on disk.</summary>
        private void InputCard_ReloadRequested(object? sender, EventArgs e)
        {
            if (_batch || _capturing || _files.Count == 0) return;
            var missing = _files.Where(f => !File.Exists(f.Path)).ToList();
            RemoveRows(missing);
            SetStatus(StatusKind.Done, missing.Count > 0 ? string.Format(S("ReloadGone", "{0} pictures were no longer there and were taken off the list"), missing.Count) : S("ReloadOk", "Every picture in the list is still there"), "");
        }

        private void RemoveRows(IReadOnlyCollection<OcrFileRow> rows)
        {
            bool shown = _shownRow != null && rows.Contains(_shownRow);
            foreach (var row in rows) _files.Remove(row);
            RefreshList();
            if (shown) ClearShown();
        }

        private async void BtnPrevPicture_Click(object sender, RoutedEventArgs e) => await StepPictureAsync(-1);

        private async void BtnNextPicture_Click(object sender, RoutedEventArgs e) => await StepPictureAsync(1);

        private async Task StepPictureAsync(int step)
        {
            if (_batch || _capturing || _files.Count == 0) return;
            int index = _shownRow == null ? (step > 0 ? 0 : _files.Count - 1) : _files.IndexOf(_shownRow) + step;
            if (index < 0 || index >= _files.Count) return;
            await ShowFileAsync(_files[index]);
        }

        private void UpdateNav()
        {
            PictureNav.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            int at = _shownRow == null ? -1 : _files.IndexOf(_shownRow);
            TxtPictureNav.Text = at < 0 ? string.Format(S("NavCount", "{0} pictures"), _files.Count) : $"{at + 1} / {_files.Count}  ·  {_shownRow!.Name}";
            bool idle = !_batch && !_capturing;
            BtnPrevPicture.IsEnabled = idle && (at < 0 ? _files.Count > 0 : at > 0);
            BtnNextPicture.IsEnabled = idle && (at < 0 ? _files.Count > 0 : at < _files.Count - 1);
        }

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            _files.Clear();
            RefreshList();
            ClearShown();
        }

        private async Task AddFilesAsync(IEnumerable<string> paths)
        {
            if (_batch || _capturing) return;
            bool subfolders = InputCard.IncludeSubfolders;
            var (found, _) = await Task.Run(() => BatchFiles.Find(paths, subfolders, IsImageFile, MaxFiles));
            if (_closed) return;
            if (found.Count == 0)
            {
                SetStatus(StatusKind.Empty, S("NoPictures", "No pictures there"), S("NoPicturesHint", "Choose PNG, JPG, BMP, GIF, TIFF, WebP or HEIC files."));
                return;
            }

            var added = new List<OcrFileRow>();
            foreach (var path in found)
            {
                if (_files.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                var row = new OcrFileRow(path);
                _files.Add(row);
                added.Add(row);
            }
            RefreshList();
            if (added.Count == 0) return;

            _manyFiles = added.Count > 1;
            SetBatch(true);
            int read = 0;
            try
            {
                foreach (var row in added)
                {
                    if (_stopBatch || _closed) break;
                    await ShowFileAsync(row);
                    read++;
                }
            }
            finally
            {
                SetBatch(false);
                _manyFiles = false;
            }

            if (read < 2 || _closed) return;
            await ShowFileAsync(added[0]);
            SetStatus(StatusKind.Done, string.Format(S("BatchDone", "{0} pictures read"), read), S("BatchHint", "Click a picture in the list to see its text."));
        }

        /// <summary>Shows one picture of the list: from memory if it was read before, otherwise reads it.</summary>
        private async Task ShowFileAsync(OcrFileRow row)
        {
            MarkShown(row);
            ScreenOcrImage image;
            try
            {
                image = ToOcrImage(LoadPicture(row.Path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or COMException)
            {
                row.Note = S("RowFailed", "can't open");
                SetStatus(StatusKind.Error, string.Format(S("OpenFailTitle", "Couldn't open {0}"), row.Name), ex is NotSupportedException or FileFormatException
                    ? S("CodecHint", "Windows can't decode this kind of picture (install its codec from the Microsoft Store, or save it as PNG or JPG).")
                    : ex.Message);
                return;
            }

            if (row.Result is not { } known)
            {
                await ReadAsync(image, row.Name);
                return;
            }

            _cts?.Cancel();
            _runVersion++;
            _source = image;
            _sourceLabel = row.Name;
            _result = known;
            string kept = row.Text;
            ShowPreview(image);
            ShowResult(known, row.Name, autoCopy: false);
            _applyingText = true;
            try { TxtResult.Text = kept; }
            finally { _applyingText = false; }
        }

        /// <summary>A finished read belongs to the picture of the list that is on screen, if any.</summary>
        private void Remember(ScreenOcrResult result)
        {
            if (_shownRow == null) return;
            _shownRow.Result = result;
            _shownRow.Text = result.IsEmpty ? "" : TxtResult.Text;
            _shownRow.Note = result.IsEmpty ? S("RowNoText", "no text") : string.Format(S("RowWords", "{0} words"), result.WordCount);
            RefreshList();
        }

        private void MarkShown(OcrFileRow? row)
        {
            if (_shownRow != null) _shownRow.IsShown = false;
            _shownRow = row;
            if (row != null) row.IsShown = true;
            UpdateNav();
        }

        private void RefreshList()
        {
            InputCard.SetEmpty(_files.Count == 0);
            _groups.Clear();
            foreach (var g in OcrFileGroup.Build(_files)) _groups.Add(g);
            UpdateNav();
            BtnCopyAll.Visibility = _files.Count(f => f.Text.Length > 0) > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetBatch(bool on)
        {
            _batch = on;
            _stopBatch = false;
            InputCard.IsLocked = on;
            UpdateNav();
            BtnPasteImage.IsEnabled = !on;
            TxtCapture.SetResourceReference(TextBlock.TextProperty, on ? "Str_Ocr_Stop" : "Str_Ocr_SelectArea");
            IconCapture.Kind = on ? PackIconKind.Stop : PackIconKind.SelectionDrag;
        }

        private async void FileRow_Click(object sender, RoutedEventArgs e)
        {
            if (!_batch && !_capturing && (sender as FrameworkElement)?.DataContext is OcrFileRow row) await ShowFileAsync(row);
        }

        private void BtnRemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if (_batch || (sender as FrameworkElement)?.DataContext is not OcrFileGroup group) return;
            RemoveRows(group.Members);
        }

        private void BtnCopyAll_Click(object sender, RoutedEventArgs e)
        {
            var read = _files.Where(f => f.Text.Length > 0).ToList();
            string all = string.Join(Environment.NewLine + Environment.NewLine, read.Select(f => f.Name + Environment.NewLine + f.Text));
            if (!CopyToClipboard(all))
            {
                SetStatus(StatusKind.Error, S("CopyFailTitle", "Couldn't copy"), S("CopyFailHint", "Another program has the clipboard open. Try again in a moment."));
                return;
            }
            SetStatus(StatusKind.Done, string.Format(S("CopiedAll", "Copied the text of {0} pictures"), read.Count), "");
        }
    }

    /// <summary>One picture in the list, with the text read from it.</summary>
    public sealed class OcrFileRow : INotifyPropertyChanged
    {
        private string _note = "";
        private bool _isShown;

        public OcrFileRow(string path) => Path = path;

        public string Path { get; }
        public string Name => System.IO.Path.GetFileName(Path);
        public string Display => _note.Length == 0 ? Name : $"{Name}  ·  {_note}";
        public ScreenOcrResult? Result { get; set; }
        public string Text { get; set; } = "";

        public string Note
        {
            set { _note = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display))); }
        }

        public bool IsShown
        {
            get => _isShown;
            set { _isShown = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsShown))); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>One row of the input card: the pictures that share a parent folder.</summary>
    public sealed class OcrFileGroup
    {
        public required string Name { get; init; }
        public required string Subtitle { get; init; }
        public required string ToolTipText { get; init; }
        public required List<OcrFileRow> Members { get; init; }

        public static List<OcrFileGroup> Build(IEnumerable<OcrFileRow> files) =>
            files.GroupBy(f => System.IO.Path.GetDirectoryName(f.Path) ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var members = g.ToList();
                    string name = System.IO.Path.GetFileName(g.Key.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : g.Key;
                    return new OcrFileGroup
                    {
                        Name = name,
                        Subtitle = members.Count == 1 ? members[0].Name : Loc.F("Str_Validate_SrcNFiles", "{0} files", members.Count),
                        ToolTipText = string.Join(Environment.NewLine, members.Take(15).Select(m => m.Path)) + (members.Count > 15 ? $"{Environment.NewLine}+{members.Count - 15} more" : ""),
                        Members = members,
                    };
                }).ToList();
    }
}
