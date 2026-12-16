using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;
using System.Windows.Threading;
using CheckBox = System.Windows.Controls.CheckBox;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Icon Maker - UI only. Resizing, the .ico and the favicon set are <see cref="IconMakerManager"/>'s.</summary>
    public partial class IconMakerView : UserControl
    {
        /// <summary>One size in the real-size column. <c>Box</c> is the picture's frame (the size plus a 4 px margin each side).</summary>
        public sealed record IconPreview(int Size, int Box, string Label, string Note, BitmapSource Picture, bool IsSelected);

        /// <summary>One picture in the list. Only the open one is decoded.</summary>
        public sealed class IconSource : INotifyPropertyChanged
        {
            private bool _isCurrent;
            public event PropertyChangedEventHandler? PropertyChanged;
            public string Path { get; init; } = "";
            /// <summary>The added folder this picture came from; null when the file was added on its own.</summary>
            public string? Folder { get; init; }
            public string Name => System.IO.Path.GetFileName(Path);
            public bool IsCurrent
            {
                get => _isCurrent;
                set { if (_isCurrent == value) return; _isCurrent = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent))); }
            }
        }

        private readonly BulkObservableCollection<IconSource> _files = new();
        private readonly System.Collections.ObjectModel.ObservableCollection<SourceRowGroup> _groups = new();   // the input card's rows: pictures by parent folder
        private readonly List<object> _pngItems = new();
        private int _loadToken;
        private bool _savingAll;

        private readonly List<(int Size, BitmapSource Picture)> _pictures = new();
        private int _selectedSize;

        private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp" };

        private readonly DispatcherTimer _saveTimer;
        private readonly DispatcherTimer _doneTimer;
        private readonly bool _viewConstructed;
        private bool _loadedOnce;
        private bool _applying;
        private byte[]? _bgra;
        private int _width, _height;
        private string _name = "";

        public IconMakerView()
        {
            InitializeComponent();
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveSettings(); };
            _doneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _doneTimer.Tick += (_, _) => { _doneTimer.Stop(); DonePill.Visibility = Visibility.Collapsed; };
            InputCard.ItemsSource = _groups;
            FilesList.ItemsSource = _files;
            _files.CollectionChanged += (_, _) => RebuildGroups();
            InputCard.FileFilterProvider = () => Loc.T("Str_IconMaker_MsgPictureFilter", "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.webp|All files|*.*");
            _viewConstructed = true;
        }

        // =================================================================
        //  Settings
        // =================================================================

        private IEnumerable<CheckBox> SizeBoxes => new[] { Size16, Size24, Size32, Size48, Size64, Size128, Size256 };

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            var s = IconMakerManager.Clamp(JsonSettings.Load<IconMakerSettings>(IconMakerManager.SettingsName));
            _applying = true;
            (s.Fit == IconFit.Fill ? RadioFill : RadioFit).IsChecked = true;
            foreach (var box in SizeBoxes) box.IsChecked = s.Sizes.Contains(int.Parse((string)box.Tag));
            _applying = false;
            UpdateHint();
        }

        private void Root_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_saveTimer.IsEnabled) { _saveTimer.Stop(); SaveSettings(); }
        }

        private IconFit Fit => RadioFill.IsChecked == true ? IconFit.Fill : IconFit.Fit;

        private List<int> ChosenSizes() => SizeBoxes.Where(b => b.IsChecked == true).Select(b => int.Parse((string)b.Tag)).ToList();

        private void SaveSettings() => JsonSettings.Save(IconMakerManager.SettingsName, new IconMakerSettings { Fit = Fit, Sizes = ChosenSizes() });

        private void UpdateHint() =>
            TxtFitHint.Text = Fit == IconFit.Fit
                ? Loc.T("Str_IconMaker_MsgFitHint", "Keeps the whole picture and adds see-through space if it is not square.")
                : Loc.T("Str_IconMaker_MsgFillHint", "Fills the square and crops the edges of a picture that is not square.");

        private void Option_Click(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            UpdateHint();
            BuildPreview();
            UpdateNav();
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        // =================================================================
        //  Picture in
        // =================================================================

        private void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => AddPaths(e.Paths);

        private void Root_DragOver(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Root_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
            AddPaths(files);
        }

        /// <summary>Pictures and folders (with their subfolders when the card's tick is on) join the list; the first picture added opens when nothing is open yet.</summary>
        private async void AddPaths(IEnumerable<string> paths)
        {
            var given = paths.ToList();
            bool subfolders = InputCard.IncludeSubfolders;
            var found = await Task.Run(() => FindPictures(given, subfolders));
            if (found.Count == 0) { ShowStatus(Loc.T("Str_IconMaker_MsgNotPicture", "That isn't a picture I can open."), error: true); return; }

            var known = new HashSet<string>(_files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            var added = found.Where(f => known.Add(f.Path)).Select(f => new IconSource { Path = f.Path, Folder = f.Folder }).ToList();
            _files.AddRange(added);
            InputCard.SetEmpty(_files.Count == 0);
            bool single = found.Count == 1;
            var target = single ? _files.First(f => string.Equals(f.Path, found[0].Path, StringComparison.OrdinalIgnoreCase))
                : _bgra == null ? added.FirstOrDefault() : null;
            UpdateNav();
            if (target != null) LoadPicture(target);
        }

        private static List<(string Path, string? Folder)> FindPictures(IReadOnlyList<string> paths, bool subfolders)
        {
            var found = new List<(string Path, string? Folder)>();
            var options = new EnumerationOptions { RecurseSubdirectories = subfolders, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
            foreach (string path in paths)
            {
                try
                {
                    if (File.Exists(path)) { if (Extensions.Contains(Path.GetExtension(path).ToLowerInvariant())) found.Add((path, null)); }
                    else if (Directory.Exists(path))
                    {
                        var here = Directory.EnumerateFiles(path, "*", options).Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList();
                        here.Sort(NaturalStringComparer.Instance);
                        found.AddRange(here.Select(f => (f, (string?)path)));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return found;
        }
        private void PictureRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: IconSource file }) LoadPicture(file);
        }

        private void BtnRemovePicture_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.Tag is not IconSource file) return;
            int index = _files.IndexOf(file);
            bool wasCurrent = file.IsCurrent;
            _files.Remove(file);
            InputCard.SetEmpty(_files.Count == 0);
            if (wasCurrent)
            {
                if (_files.Count > 0) LoadPicture(_files[Math.Min(index, _files.Count - 1)]);
                else ClearPicture();
            }
            UpdateNav();
        }

        private void RebuildGroups()
        {
            _groups.Clear();
            // An added folder is one row (subfolders included); loose files are grouped by the folder they share.
            foreach (var g in _files.Where(f => f.Folder != null).GroupBy(f => f.Folder!, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(g.Key));
                _groups.Add(new SourceRowGroup
                {
                    Name = name.Length > 0 ? name : g.Key,
                    Subtitle = Loc.T("Str_Color_FolderRow", "Folder") + " · " + Loc.F("Str_Validate_SrcNFiles", "{0} files", g.Count()),
                    ToolTip = g.Key,
                    IsFolder = true,
                    Members = g.Cast<object>().ToList(),
                });
            }
            foreach (var g in SourceRowGroup.Build(_files.Where(f => f.Folder == null), f => f.Path, _ => false, f => f.Name, _ => "")) _groups.Add(g);
        }

        private void BtnRemoveGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_savingAll || (sender as FrameworkElement)?.Tag is not SourceRowGroup group) return;
            var rows = group.Members.Cast<IconSource>().ToList();
            foreach (var row in rows) _files.Remove(row);
            InputCard.SetEmpty(_files.Count == 0);
            if (rows.Any(r => r.IsCurrent))
            {
                if (_files.Count > 0) LoadPicture(_files[0]);
                else ClearPicture();
            }
            UpdateNav();
        }

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            _files.Clear();
            InputCard.SetEmpty(true);
            ClearPicture();
            UpdateNav();
        }

        private void BtnPrev_Click(object sender, RoutedEventArgs e) => Step(-1);

        private void BtnNext_Click(object sender, RoutedEventArgs e) => Step(1);

        private void Step(int delta)
        {
            if (_files.Count < 2) return;
            int index = _files.ToList().FindIndex(f => f.IsCurrent);
            int next = ((index < 0 ? 0 : index) + delta + _files.Count) % _files.Count;
            LoadPicture(_files[next]);
        }

        private void UpdateNav()
        {
            int index = _files.ToList().FindIndex(f => f.IsCurrent);
            BtnPrev.Visibility = BtnNext.Visibility = _files.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            FilesPanel.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtPictureCount.Text = $"{index + 1} / {_files.Count}";
            UpdateExport();
        }

        /// <summary>Enables what can be saved now and lists one "PNG" entry per ticked size under the fixed menu items.</summary>
        private void UpdateExport()
        {
            var sizes = ChosenSizes();
            MiIco.IsEnabled = _bgra != null && sizes.Count > 0;
            MiSet.IsEnabled = _bgra != null;
            MiAll.IsEnabled = _files.Count > 0 && sizes.Count > 0;
            BtnExport.IsEnabled = !_savingAll && (_bgra != null || MiAll.IsEnabled);

            foreach (var item in _pngItems) ExportMenu.Items.Remove(item);
            _pngItems.Clear();
            if (_bgra == null || sizes.Count == 0) return;
            _pngItems.Add(new Separator());
            foreach (int size in sizes.OrderByDescending(s => s))
            {
                var item = new System.Windows.Controls.MenuItem
                {
                    Header = $"PNG {size} × {size}",
                    Icon = new MaterialDesignThemes.Wpf.PackIcon { Kind = MaterialDesignThemes.Wpf.PackIconKind.FileImageOutline },
                };
                int chosen = size;
                item.Click += (_, _) => SavePng(chosen);
                _pngItems.Add(item);
            }
            foreach (var item in _pngItems) ExportMenu.Items.Add(item);
        }

        private void ClearPicture()
        {
            _loadToken++;
            _bgra = null;
            HeroPanel.Visibility = Visibility.Collapsed;
            BuildPreview();
        }

        private async void LoadPicture(IconSource file)
        {
            int token = ++_loadToken;
            string path = file.Path;
            var result = await Task.Run(() =>
            {
                var bgra = SpritePackerManager.LoadBgra(path, out int w, out int h, out string problem);
                return (bgra, w, h, problem);
            });
            if (token != _loadToken) return;
            if (result.bgra == null)
            {
                ShowStatus(result.problem == "ImageTooBig" ? Loc.T("Str_IconMaker_MsgTooBig", "That picture is too big to open.") : Loc.T("Str_IconMaker_MsgCantOpen", "That picture couldn't be opened."), error: true);
                return;
            }
            foreach (var f in _files) f.IsCurrent = ReferenceEquals(f, file);
            _bgra = result.bgra;
            _width = result.w;
            _height = result.h;
            _name = Path.GetFileNameWithoutExtension(path);
            string info = Loc.F("Str_IconMaker_MsgSourceInfo", "{0} × {1} px", _width, _height) + (Math.Min(_width, _height) < 256 ? " - " + Loc.T("Str_IconMaker_MsgBiggerHint", "a bigger picture gives sharper large icons.") : "");
            StatusBanner.Visibility = Visibility.Collapsed;
            HeroPanel.Visibility = Visibility.Visible;
            HeroName.Text = Path.GetFileName(path);
            HeroInfo.Text = info;
            UpdateNav();
            BuildPreview();
        }

        /// <summary>One .ico per picture in the list, into a folder the user picks; each is loaded, written and released in turn.</summary>
        private async void BtnAll_Click(object sender, RoutedEventArgs e)
        {
            var sizes = ChosenSizes();
            if (_files.Count == 0 || sizes.Count == 0) return;
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Str_IconMaker_MsgChooseAllFolder", "Choose where to save the icons") };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            string folder = dialog.FolderName;
            var fit = Fit;
            var paths = _files.Select(f => f.Path).ToList();
            _savingAll = true;
            BtnExport.IsEnabled = false;
            var progress = new Progress<int>(n => { TxtDonePill.Text = Loc.F("Str_IconMaker_MsgSavingAll", "Saving {0} of {1}", n, paths.Count); DonePill.Visibility = Visibility.Visible; });
            try
            {
                int saved = await Task.Run(() =>
                {
                    int n = 0, seen = 0;
                    foreach (string path in paths)
                    {
                        ((IProgress<int>)progress).Report(++seen);
                        var bgra = SpritePackerManager.LoadBgra(path, out int w, out int h, out _);
                        if (bgra == null) continue;
                        string target = SafeFileOps.UniquePath(Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + ".ico"));
                        AtomicFile.WriteAllBytes(target, IconMakerManager.BuildIcoFrom(bgra, w, h, sizes, fit));
                        n++;
                    }
                    return n;
                });
                ShowDone(Loc.F("Str_IconMaker_MsgSavedAll", "Saved {0} icons in {1}", saved, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowStatus(Loc.F("Str_IconMaker_MsgCouldntSave", "Couldn't save: {0}", ex.Message), error: true);
            }
            finally { _savingAll = false; UpdateNav(); }
        }

        // =================================================================
        //  Preview, saving
        // =================================================================

        private void BuildPreview()
        {
            if (_bgra == null)
            {
                PreviewList.ItemsSource = null;
                PreviewArea.Visibility = Visibility.Collapsed;
                PreviewEmpty.Visibility = Visibility.Visible;
                UpdateExport();
                return;
            }

            var sizes = ChosenSizes();
            _pictures.Clear();
            foreach (int size in sizes)
            {
                var square = IconMakerManager.ToSquare(_bgra, _width, _height, size, Fit);
                _pictures.Add((size, SpritePackerManager.CreateBitmap(square, size, size)));
            }
            if (!sizes.Contains(_selectedSize)) _selectedSize = sizes.Count > 0 ? sizes.Max() : 0;
            ShowCards();
            PreviewArea.Visibility = sizes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PreviewEmpty.Visibility = sizes.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateExport();
            if (sizes.Count == 0) ShowStatus(Loc.T("Str_IconMaker_MsgTickSize", "Tick at least one size for the .ico."), error: false);
            else StatusBanner.Visibility = Visibility.Collapsed;
        }

        // =================================================================
        //  Stage (the chosen size, fitted to the free space) and the real-size column
        // =================================================================

        /// <summary>The column lists every size at its real pixel size; the stage shows the chosen one as large as the space allows.</summary>
        private void ShowCards()
        {
            var items = _pictures
                .Select(p => new IconPreview(p.Size, p.Size + 8, $"{p.Size} × {p.Size}", UseNote(p.Size), p.Picture, p.Size == _selectedSize))
                .OrderByDescending(i => i.Size)
                .ToList();
            PreviewList.ItemsSource = items;
            ShowStage();
        }

        private void ShowStage()
        {
            var chosen = _pictures.FirstOrDefault(p => p.Size == _selectedSize);
            StageImage.Source = chosen.Picture;
        }

        private static string UseNote(int size) => size switch
        {
            16 => Loc.T("Str_IconMaker_Use16", "Title bars, small lists"),
            24 => Loc.T("Str_IconMaker_Use24", "Toolbars"),
            32 => Loc.T("Str_IconMaker_Use32", "Desktop shortcuts, lists"),
            48 => Loc.T("Str_IconMaker_Use48", "Large lists, Explorer"),
            64 => Loc.T("Str_IconMaker_Use64", "Large views"),
            128 => Loc.T("Str_IconMaker_Use128", "Big thumbnails"),
            256 => Loc.T("Str_IconMaker_Use256", "Largest, the jumbo size"),
            _ => "",
        };

        private void Tile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not int size || size == _selectedSize) return;
            _selectedSize = size;
            ShowCards();
        }

        private void SavePng(int size)
        {
            if (_bgra == null || size <= 0) return;
            var dialog = new Microsoft.Win32.SaveFileDialog { Title = Loc.T("Str_IconMaker_MsgSavePngTitle", "Save PNG"), Filter = Loc.T("Str_IconMaker_MsgPngFilter", "PNG picture|*.png"), FileName = $"{(_name.Length > 0 ? _name : "icon")}-{size}.png", OverwritePrompt = true };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                AtomicFile.WriteAllBytes(dialog.FileName, IconMakerManager.ToPng(IconMakerManager.ToSquare(_bgra, _width, _height, size, Fit), size));
                ShowDone(Loc.F("Str_IconMaker_MsgSaved", "Saved {0}", Path.GetFileName(dialog.FileName)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowStatus(Loc.F("Str_IconMaker_MsgCouldntSave", "Couldn't save: {0}", ex.Message), error: true);
            }
        }

        private void BtnIco_Click(object sender, RoutedEventArgs e)
        {
            if (_bgra == null) return;
            var sizes = ChosenSizes();
            if (sizes.Count == 0) return;
            var dialog = new Microsoft.Win32.SaveFileDialog { Title = Loc.T("Str_IconMaker_MsgSaveIconTitle", "Save icon"), Filter = Loc.T("Str_IconMaker_MsgIcoFilter", "Icon|*.ico"), FileName = (_name.Length > 0 ? _name : "icon") + ".ico", OverwritePrompt = true };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                var ico = IconMakerManager.BuildIcoFrom(_bgra, _width, _height, sizes, Fit);
                AtomicFile.WriteAllBytes(dialog.FileName, ico);
                ShowDone(Loc.F("Str_IconMaker_MsgSavedSizes", "Saved {0} · {1} sizes", Path.GetFileName(dialog.FileName), sizes.Count));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowStatus(Loc.F("Str_IconMaker_MsgCouldntSave", "Couldn't save: {0}", ex.Message), error: true);
            }
        }

        private void BtnSet_Click(object sender, RoutedEventArgs e)
        {
            if (_bgra == null) return;
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Str_IconMaker_MsgFaviconTitle", "Choose where to put the favicon folder") };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                string folder = SpritePackerManager.UniqueFolder(Path.Combine(dialog.FolderName, "favicons"));
                Directory.CreateDirectory(folder);
                var files = IconMakerManager.BuildFaviconSet(_bgra, _width, _height, Fit, _name);
                foreach (var (name, data) in files) AtomicFile.WriteAllBytes(Path.Combine(folder, name), data);
                ShowDone(Loc.F("Str_IconMaker_MsgSavedFiles", "Saved {0} files in {1}", files.Count, Path.GetFileName(folder)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowStatus(Loc.F("Str_IconMaker_MsgCouldntSave", "Couldn't save: {0}", ex.Message), error: true);
            }
        }

        // =================================================================
        //  Messages
        // =================================================================

        private void ShowDone(string text)
        {
            TxtDonePill.Text = text;
            DonePill.Visibility = Visibility.Visible;
            _doneTimer.Stop();
            _doneTimer.Start();
        }

        private void ShowStatus(string text, bool error)
        {
            StatusBanner.SetResourceReference(Border.BackgroundProperty, error ? "StatusErrorBg" : "StatusWarningBg");
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "StatusErrorFg" : "StatusWarningFg");
            TxtStatus.Text = text;
            StatusBanner.Visibility = Visibility.Visible;
        }

        public void CancelActiveRun()
        {
            _doneTimer.Stop();
            if (_saveTimer.IsEnabled)
            {
                _saveTimer.Stop();
                if (_loadedOnce) SaveSettings();
            }
        }
    }
}
