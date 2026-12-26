using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DragEventArgs = System.Windows.DragEventArgs;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// ASCII Art Maker, the picture list: files and folders from the Pictures card (or dropped on the page), the list on the
    /// right, saving every picture in one go, and zooming the art with the mouse wheel.
    /// </summary>
    public partial class AsciiArtView
    {
        private const int MaxPictures = 2000;

        private readonly ObservableCollection<PixelSource> _sources = new();
        private readonly ObservableCollection<Smart_Tools.WPF.Controllers.SourceRowGroup> _groups = new();

        private void RebuildGroups()
        {
            _groups.Clear();
            foreach (var g in Smart_Tools.WPF.Controllers.SourceRowGroup.Build(_sources, s => s.FullPath, s => s.IsFolder, s => s.Name, s => s.Subtitle)) _groups.Add(g);
        }
        private readonly BulkObservableCollection<AsciiItem> _items = new();
        private readonly RemovedFiles _removed = new();
        private int _syncRun;
        private AsciiItem? _current;
        private CancellationTokenSource? _batchCts;

        private bool BatchBusy => _batchCts != null;

        private void InitPictures()
        {
            InputCard.ItemsSource = _groups;
            InputCard.FileFilterProvider = () => Loc.F("Str_AsciiArt_FilterPictures", "Pictures|{0}|All files|*.*", string.Join(";", AsciiArtManager.PictureExtensions.Select(x => "*" + x)));
            FilesPanel.Attach(_items, PickPicture, RemovePictures, () => InputCard_ClearRequested(this, EventArgs.Empty));
            _sources.CollectionChanged += (_, _) => { RebuildGroups(); InputCard.SetEmpty(_sources.Count == 0); };
            _items.CollectionChanged += (_, _) => UpdateListState();
            StageScroll.PreviewMouseWheel += StageScroll_PreviewMouseWheel;
            StageScroll.SizeChanged += (_, _) => { if (_autoFit) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FitToStage)); };
            Loaded += (_, _) => { if (CmbBatchFormat.SelectedIndex < 0) CmbBatchFormat.SelectedIndex = 0; };
        }

        // =================================================================
        //  Pictures in
        // =================================================================

        private void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => AddSources(e.Paths);

        private void InputCard_IncludeSubfoldersChanged(object? sender, EventArgs e) => _ = ResyncAsync();

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            if (BatchBusy) return;
            _syncRun++;
            _sources.Clear();
            _items.Clear();
            _removed.Clear();
            _current = null;
        }

        private void BtnRemoveSource_Click(object sender, RoutedEventArgs e)
        {
            if (BatchBusy || (sender as FrameworkElement)?.Tag is not Smart_Tools.WPF.Controllers.SourceRowGroup group) return;
            foreach (var source in group.Members.Cast<PixelSource>().ToList()) _sources.Remove(source);
            _ = ResyncAsync();
        }

        private void Root_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = !BatchBusy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Root_Drop(object sender, DragEventArgs e)
        {
            if (!BatchBusy && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) AddSources(files);
        }

        internal void AddSources(IReadOnlyList<string> paths)
        {
            if (BatchBusy) return;
            var videos = paths.Where(p => File.Exists(p) && AsciiVideoMath.IsVideo(p)).ToList();
            if (videos.Count > 0) VideosAdded?.Invoke(videos, videos.Count == paths.Count);
            if (videos.Count == paths.Count) return;
            foreach (string path in paths)
            {
                bool isFolder = Directory.Exists(path);
                if (!isFolder && !(File.Exists(path) && AsciiArtManager.IsPicture(path))) continue;
                _removed.Restore(path);
                if (_sources.Any(s => string.Equals(s.FullPath, path, StringComparison.OrdinalIgnoreCase))) continue;
                _sources.Add(new PixelSource { FullPath = path, IsFolder = isFolder });
            }
            if (_mode == AsciiMode.Draw && IsLoaded) PageRequested?.Invoke(false);   // show where they went
            _ = ResyncAsync();
        }

        /// <summary>Makes the list match the sources: new pictures are added, ones no longer wanted are removed.</summary>
        private async Task ResyncAsync()
        {
            int run = ++_syncRun;
            var paths = _sources.Select(s => s.FullPath).ToList();
            bool include = InputCard.IncludeSubfolders;
            var removed = _removed.Copy();
            var (files, inaccessible) = await Task.Run(() => BatchFiles.Find(paths, include, p => AsciiArtManager.IsPicture(p) && !removed.Contains(p), MaxPictures + 1));
            if (run != _syncRun) return;

            bool capped = files.Count > MaxPictures;
            if (capped) files = files.Take(MaxPictures).ToList();
            var wanted = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);

            for (int i = _items.Count - 1; i >= 0; i--)
                if (!wanted.Contains(_items[i].FullPath)) _items.RemoveAt(i);

            var have = new HashSet<string>(_items.Select(t => t.FullPath), StringComparer.OrdinalIgnoreCase);
            var added = new List<AsciiItem>();
            foreach (string file in files)
            {
                if (have.Contains(file)) continue;
                var item = new AsciiItem { FullPath = file };
                _items.Add(item);
                added.Add(item);
            }

            foreach (var source in _sources)
            {
                if (!source.IsFolder) continue;
                string prefix = source.FullPath.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                source.Count = files.Count(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            }
            RebuildGroups();

            if (inaccessible > 0) ShowStatus(Loc.F("Str_AsciiArt_MsgInaccessible", "{0} folder(s) could not be read and were skipped.", inaccessible), StatusKind.Info);
            else if (capped) ShowStatus(Loc.F("Str_AsciiArt_MsgListFull", "The list is full ({0:N0} pictures).", MaxPictures), StatusKind.Info);
            else if (_sources.Count > 0 && files.Count == 0) ShowStatus(Loc.T("Str_AsciiArt_MsgNoneFound", "No pictures were found there."), StatusKind.Info);
            else HideStatus();

            if (_items.Count > 0 && (_current == null || !_items.Contains(_current))) PickPicture(_items[0]);
        }

        private void UpdateListState()
        {
            bool convert = _mode == AsciiMode.Convert;   // Draw is about one grid, not the list
            bool many = _items.Count > 1 && convert;
            FilesPanel.Visibility = _items.Count > 0 && convert ? Visibility.Visible : Visibility.Collapsed;
            PanelBatch.Visibility = OutputCard.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
            if (_items.Count == 0)
            {
                _current = null;
                _sourcePath = null;
            }
        }

        // =================================================================
        //  Picking one of them
        // =================================================================

        private void PickPicture(AsciiItem item)
        {
            if (ReferenceEquals(item, _current) || !LoadPicture(item.FullPath)) return;   // false: the user kept the drawing
            _current = item;
            foreach (var other in _items) other.IsCurrent = ReferenceEquals(other, item);
        }

        private void RemovePictures(IReadOnlyList<AsciiItem> items)
        {
            foreach (var item in items)
            {
                _removed.Add(item.FullPath);
                if (_sources.FirstOrDefault(s => !s.IsFolder && string.Equals(s.FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase)) is { } source) _sources.Remove(source);
            }
            _ = ResyncAsync();
        }

        // =================================================================
        //  Save every picture
        // =================================================================

        private async void BtnSaveAll_Click(object sender, RoutedEventArgs e)
        {
            if (BatchBusy) { _batchCts?.Cancel(); return; }
            if (_items.Count == 0) return;
            if (OutputCard.Status.IsError)
            {
                ShowStatus(Loc.F("Str_AsciiArt_MsgCantSaveThere", "Can't save there: {0}", OutputCard.Status.Text), StatusKind.Error);
                return;
            }
            string folder;
            try { folder = OutputCard.EnsureFolder(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ShowStatus(Loc.F("Str_AsciiArt_MsgCantSaveThere", "Can't save there: {0}", ex.Message), StatusKind.Error);
                return;
            }

            var settings = Snapshot();
            string ext = TagOf(CmbBatchFormat);
            AsciiGlyphs glyphs;
            try { glyphs = AsciiGlyphs.Create(settings.FontName); }
            catch (InvalidOperationException ex)
            {
                ShowStatus(Loc.F("Str_AsciiArt_MsgNoFont", "No monospace font could be loaded: {0}", ex.Message), StatusKind.Error);
                return;
            }

            var cts = _batchCts = new CancellationTokenSource();
            SetBatchUi(true);
            foreach (var item in _items) { item.Status = AsciiItemStatus.Waiting; item.Message = ""; }
            HideStatus();
            int done = 0, failed = 0;
            try
            {
                foreach (var item in _items.ToList())
                {
                    cts.Token.ThrowIfCancellationRequested();
                    item.Status = AsciiItemStatus.Working;
                    var result = await AsciiArtManager.ConvertFileAsync(item.FullPath, settings, cts.Token);
                    if (result.Grid == null || result.Info == null)
                    {
                        item.Status = AsciiItemStatus.Failed;
                        item.Message = result.Problem == AsciiProblem.TooFewChars
                            ? Loc.T("Str_AsciiArt_MsgTooFewChars", "Pick at least two different characters (the font must be able to draw them).")
                            : Loc.T("Str_AsciiArt_ItemFailed", "Could not be made");
                        failed++;
                        if (result.Problem == AsciiProblem.TooFewChars) break;   // every picture would fail the same way
                        continue;
                    }
                    try
                    {
                        bool animated = result.Info.Frames > 1;
                        string kind = ext == "auto" ? animated ? "gif" : "png" : ext;   // Auto gives back the same kind of file
                        string path = Path.Combine(folder, Path.GetFileNameWithoutExtension(item.FullPath) + "." + kind);
                        string saved = kind == "gif" && animated
                            ? await AsciiArtManager.SaveGifAsync(item.FullPath, path, settings, glyphs,
                                new Progress<(int Frame, int Frames)>(p => { if (item.Status == AsciiItemStatus.Working) item.Message = Loc.F("Str_AsciiArt_FrameOf", "Frame {0} of {1}", p.Frame, p.Frames); }), cts.Token)
                            : (await AsciiArtManager.SaveAsync(path, result.Grid, settings, glyphs, result.Info.SourceWidth)).Path;
                        item.Status = AsciiItemStatus.Done;
                        item.Message = Path.GetFileName(saved);
                        done++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.ExternalException or ImageMagick.MagickException)
                    {
                        Log.Warn($"ASCII art batch save failed for {item.FullPath}: {ex.Message}");
                        item.Status = AsciiItemStatus.Failed;
                        item.Message = ex.Message;
                        failed++;
                    }
                }
                ShowStatus(failed == 0
                    ? Loc.N(done, "Str_AsciiArt_MsgAllSavedOne", "Saved {0} picture.", "Str_AsciiArt_MsgAllSavedMany", "Saved {0} pictures.", done)
                    : Loc.F("Str_AsciiArt_MsgSavedSome", "Saved {0}, {1} could not be made.", done, failed),
                    failed == 0 ? StatusKind.Success : StatusKind.Info);
            }
            catch (OperationCanceledException)
            {
                foreach (var item in _items.Where(i => i.Status is AsciiItemStatus.Working or AsciiItemStatus.Waiting)) item.Status = AsciiItemStatus.Waiting;
                ShowStatus(Loc.F("Str_AsciiArt_MsgBatchStopped", "Stopped after {0}. Nothing already saved was removed.", done), StatusKind.Info);
            }
            finally
            {
                _batchCts = null;
                cts.Dispose();
                SetBatchUi(false);
                OutputCard.Refresh();
            }
        }

        private Log.ActivityScope? _activity;

        private void SetBatchUi(bool busy)
        {
            Log.Track(ref _activity, busy, "ascii-art");
            TxtSaveAll.Text = busy ? Loc.T("Str_Common_Cancel", "Cancel") : Loc.T("Str_AsciiArt_SaveAll", "Save all");
            IconSaveAll.Kind = busy ? MaterialDesignThemes.Wpf.PackIconKind.Stop : MaterialDesignThemes.Wpf.PackIconKind.ContentSaveAll;
            RunProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            InputCard.IsLocked = busy;
            OutputCard.IsLocked = busy;
            CmbBatchFormat.IsEnabled = !busy;
            FilesPanel.IsLocked = busy;
        }

        // =================================================================
        //  Zoom with the mouse wheel
        // =================================================================

        /// <summary>
        /// The wheel zooms the art around the mouse pointer (the picture under the pointer stays under it). The scroll bars and
        /// the Fit button are still there for moving around. Shift + wheel scrolls sideways.
        /// </summary>
        private void StageScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!_hasGrid) return;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                StageScroll.ScrollToHorizontalOffset(StageScroll.HorizontalOffset - e.Delta);
                e.Handled = true;
                return;
            }

            double old = ZoomScale.ScaleX;
            double next = Math.Clamp(old * Math.Pow(1.1, e.Delta / 120.0), SliderZoom.Minimum, SliderZoom.Maximum);
            if (Math.Abs(next - old) < 0.0001) { e.Handled = true; return; }

            var mouse = e.GetPosition(StageScroll);
            var origin = ZoomHost.TranslatePoint(new System.Windows.Point(), StageScroll);   // the art is centred, so ask where it is
            double contentX = (mouse.X - origin.X) / old;
            double contentY = (mouse.Y - origin.Y) / old;

            _autoFit = false;
            SliderZoom.Value = next;   // its handler sets the scale
            StageScroll.UpdateLayout();
            var moved = ZoomHost.TranslatePoint(new System.Windows.Point(), StageScroll);
            StageScroll.ScrollToHorizontalOffset(Math.Max(0, StageScroll.HorizontalOffset + moved.X + contentX * next - mouse.X));
            StageScroll.ScrollToVerticalOffset(Math.Max(0, StageScroll.VerticalOffset + moved.Y + contentY * next - mouse.Y));
            e.Handled = true;
        }
    }
}
