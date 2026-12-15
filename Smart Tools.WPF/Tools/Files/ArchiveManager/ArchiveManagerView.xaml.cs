using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Archive Manager - UI only. 7-Zip runs in <see cref="ArchiveManager"/>; split-set detection, command lines and the reading of
    /// 7-Zip's listing are the pure code in Core\ (tested).
    /// </summary>
    public partial class ArchiveManagerView : UserControl
    {
        private static string DialogTitle => Loc.T("Str_Tool_archive-manager_Name", "Archive Manager");

        private readonly ArchiveSettings _settings = ArchiveManager.LoadSettings();
        private readonly ObservableCollection<FolderListEntry> _openList = new();
        private readonly ObservableCollection<FolderListEntry> _createList = new();
        private readonly ObservableCollection<ArchiveSourceGroup> _openGroups = new();
        private readonly ObservableCollection<ArchiveSourceGroup> _createGroups = new();
        private readonly ObservableCollection<ArchiveRow> _rows = new();
        private readonly List<OpenArchive> _opened = new();   // every archive added in Open / extract
        private OpenArchive? _created;                        // the archive Create just made
        private CancellationTokenSource? _cts;
        private bool _busy;
        private bool _loadedOnce;
        private bool _loading;                  // controls are being filled: their events are not the user's
        private string _resultPath = "";        // what "show in folder" opens (Create mode only): the new archive

        private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
            { ".7z", ".zip", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab", ".iso", ".wim", ".001", ".z01", ".r00" };

        private sealed class OpenArchive
        {
            public required string Path { get; init; }
            public SplitSet? Split { get; set; }
            public ArchiveListing? Listing { get; set; }
            public string Start => Split?.Start ?? Path;
            public string Name => System.IO.Path.GetFileName(Path);
        }

        /// <summary>What the grid, Test and the summary work on: the new archive while creating, else every opened one.</summary>
        private IReadOnlyList<OpenArchive> Current => Creating ? (_created == null ? Array.Empty<OpenArchive>() : new[] { _created }) : _opened;

        public ArchiveManagerView()
        {
            InitializeComponent();
            InputCard.ItemsSource = _openGroups;
            CreateInput.ItemsSource = _createGroups;
            GridEntries.ItemsSource = _rows;
            _openList.CollectionChanged += (_, _) =>
            {
                _openGroups.Clear();
                foreach (var g in ArchiveSourceGroup.Build(_openList)) _openGroups.Add(g);
                InputCard.SetEmpty(_openList.Count == 0);
            };
            _createList.CollectionChanged += (_, _) =>
            {
                _createGroups.Clear();
                foreach (var g in ArchiveSourceGroup.Build(_createList)) _createGroups.Add(g);
                CreateInput.SetEmpty(_createList.Count == 0);
            };
            InputCard.FileFilter = Loc.T("Str_Archive_OpenFilter", "Archives") + "|*.7z;*.zip;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.zst;*.cab;*.iso;*.wim;*.001;*.z01;*.r00|" + Loc.T("Str_Archive_AllFiles", "All files") + "|*.*";
        }

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            _loading = true;
            RbCreate.IsChecked = _settings.Creating;
            RbExtract.IsChecked = !_settings.Creating;
            Select(CmbFormat, _settings.Format.ToString());
            Select(CmbLevel, _settings.Level.ToString());
            ChkSplit.IsChecked = _settings.Split;
            TxtSplit.Text = _settings.SplitSize;
            ChkHideNames.IsChecked = _settings.HideNames;
            _loading = false;
            ApplyMode();
            if (!ArchiveManager.IsAvailable)
                ShowStatus(Loc.T("Str_Archive_NoEngine", "The 7-Zip program that Archive Manager uses is missing from this copy of Smart Tools (Engines\\7ZIP)."), StatusKind.Error);
        }

        private static void Select(ComboBox box, string tag)
        {
            foreach (var item in box.Items.OfType<ComboBoxItem>())
                if (item.Tag as string == tag)
                {
                    box.SelectedItem = item;
                    return;
                }
            box.SelectedIndex = 0;
        }

        private static string? TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

        private bool Creating => RbCreate.IsChecked == true;

        // =================================================================
        //  Mode and options
        // =================================================================

        private void Mode_Click(object sender, RoutedEventArgs e)
        {
            if (!_loadedOnce || _loading || Creating == _settings.Creating) return;   // building the page, or nothing changed
            if (_busy)
            {
                _loading = true;
                RbCreate.IsChecked = _settings.Creating;   // not while something runs
                RbExtract.IsChecked = !_settings.Creating;
                _loading = false;
                return;
            }
            _settings.Creating = Creating;
            ArchiveManager.SaveSettings(_settings);
            ApplyMode();
        }

        private void ApplyMode()
        {
            bool create = Creating;
            PanelExtract.Visibility = create ? Visibility.Collapsed : Visibility.Visible;
            PanelCreate.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
            BtnShowResult.Visibility = PanelCreate.Visibility;   // extracting opens its folder by itself
            OutputCard.Header = create ? Loc.T("Str_Archive_SaveTo", "Save the archive to") : Loc.T("Str_Archive_ExtractTo", "Extract to");
            UpdateRunButton();
            UpdateOptionState();
            HideStatus();
            ShowList();
            if (!create && _opened.Any(o => o.Listing == null)) _ = LoadListingAsync();
            UpdateEmpty();
        }

        private void UpdateRunButton()
        {
            bool create = Creating;
            TxtStart.Text = _busy ? Loc.T("Str_Archive_Stop", "Stop") : create ? Loc.T("Str_Archive_CreateButton", "Create archive") : Loc.T("Str_Archive_ExtractAll", "Extract all");
            IconStart.Kind = _busy ? PackIconKind.Stop : create ? PackIconKind.PackageDown : PackIconKind.PackageUp;
        }

        private void Option_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _loading) return;
            _settings.Format = Enum.TryParse(TagOf(CmbFormat), out ArchiveFormat f) ? f : ArchiveFormat.SevenZip;
            _settings.Level = Enum.TryParse(TagOf(CmbLevel), out ArchiveLevel l) ? l : ArchiveLevel.Normal;
            _settings.Split = ChkSplit.IsChecked == true;
            if (SevenZip.TryParseSize(TxtSplit.Text, out _)) _settings.SplitSize = TxtSplit.Text.Trim();
            _settings.HideNames = ChkHideNames.IsChecked == true;
            ArchiveManager.SaveSettings(_settings);
            UpdateOptionState();
        }

        private void Option_PasswordChanged(object sender, RoutedEventArgs e) => UpdateOptionState();

        private void UpdateOptionState()
        {
            if (PanelSplitSize == null) return;
            var format = Enum.TryParse(TagOf(CmbFormat), out ArchiveFormat f) ? f : ArchiveFormat.SevenZip;
            PanelSplitSize.Visibility = ChkSplit.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PwdCreate.IsEnabled = format != ArchiveFormat.Tar;
            ChkHideNames.IsEnabled = format == ArchiveFormat.SevenZip && PwdCreate.Password.Length > 0;
            TxtPasswordNote.Text = format switch
            {
                ArchiveFormat.Tar => Loc.T("Str_Archive_PasswordNoTar", "TAR files cannot be locked with a password. Choose 7z or ZIP."),
                ArchiveFormat.Zip => Loc.T("Str_Archive_PasswordZip", "The ZIP will use AES-256. File names inside a ZIP stay visible; choose 7z to hide them."),
                _ => Loc.T("Str_Archive_PasswordCreateNote", "Leave empty for no password. Lose the password and the files cannot be recovered."),
            };
        }

        private void Split_Chosen(object? sender, string value)
        {
            TxtSplit.Text = value;
            ChkSplit.IsChecked = true;
            Option_Changed(this, new RoutedEventArgs());
        }

        // =================================================================
        //  Open / extract: choosing the archive
        // =================================================================

        private async void InputCard_PathsAdded(object? sender, InputPathsEventArgs e)
        {
            if (_busy) return;
            var files = new List<string>();
            foreach (string path in e.Paths)
            {
                if (File.Exists(path)) files.Add(path);
                else if (Directory.Exists(path))
                    files.AddRange(SafeIo.EnumerateFiles(path, false).Where(f => ArchiveExtensions.Contains(Path.GetExtension(f))).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
            int before = _opened.Count;
            foreach (string file in files)
            {
                var split = ArchiveManager.FindParts(file);
                string shown = split.IsSplit ? split.Start : file;   // all the parts of a split archive are one row
                if (_opened.Any(o => o.Path.Equals(shown, StringComparison.OrdinalIgnoreCase))) continue;
                _opened.Add(new OpenArchive { Path = shown });
                _openList.Add(new FolderListEntry { FullPath = shown, IsFolder = false });
            }
            if (_opened.Count == before)
            {
                if (files.Count == 0) ShowStatus(Loc.T("Str_Archive_PickFile", "Choose an archive file (not a folder)."), StatusKind.Warning);
                return;
            }
            InputCard.PopDropArea();
            await LoadListingAsync();
        }

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            if (!_busy) ClearArchive();
        }

        private void BtnRemovePath_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || sender is not FrameworkElement { Tag: ArchiveSourceGroup group }) return;
            bool wasOpen = false;
            foreach (string path in group.Paths)
            {
                foreach (var entry in _openList.Where(x => x.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    _openList.Remove(entry);
                    wasOpen = true;
                }
                _opened.RemoveAll(o => o.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                foreach (var entry in _createList.Where(x => x.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList()) _createList.Remove(entry);
            }
            if (wasOpen)
            {
                ShowList();
                HideStatus();
                ResetProgress();
            }
            UpdateEmpty();
        }

        private void ClearArchive()
        {
            _opened.Clear();
            _openList.Clear();
            ShowList();
            HideStatus();
            ResetProgress();
            UpdateEmpty();
        }

        private void PwdOpen_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || _busy || _opened.Count == 0) return;
            e.Handled = true;
            foreach (var o in _opened) o.Listing = null;
            _ = LoadListingAsync();   // Enter in the password box: try the archives with it
        }

        /// <summary>Reads the list (not the content) of every added archive that has not been read. Says what is wrong: parts missing, a locked archive, a broken file.</summary>
        private async Task<bool> LoadListingAsync()
        {
            if (_opened.Count == 0 || _busy) return false;
            if (!SevenZip.CanUsePassword(PwdOpen.Password))
            {
                ShowStatus(Loc.T("Str_Archive_PasswordQuote", "7-Zip cannot take a password that contains a double quote (\")."), StatusKind.Warning);
                return false;
            }
            _cts = new CancellationTokenSource();
            SetBusy(true);
            Bar.IsIndeterminate = true;
            HideStatus();
            string? problem = null;
            var problemKind = StatusKind.Error;
            bool needsPassword = false;
            foreach (var o in _opened.Where(x => x.Listing == null).ToList())
            {
                TxtProgress.Text = Loc.T("Str_Archive_Reading", "Reading the archive...") + (_opened.Count > 1 ? " " + o.Name : "");
                string prefix = _opened.Count > 1 ? o.Name + ": " : "";
                ArchiveListResult result;
                try
                {
                    result = await ArchiveManager.ListAsync(o.Path, PwdOpen.Password, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    SetBusy(false);
                    ResetProgress();
                    ShowList();
                    return false;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Archive Manager: could not read {o.Path}", ex);
                    problem ??= prefix + Loc.F("Str_Archive_ReadFailed", "The archive could not be read: {0}", ex.Message);
                    continue;
                }
                o.Split = result.Split;
                switch (result.State)
                {
                    case ArchiveListState.Ok:
                        o.Listing = result.Listing;
                        break;
                    case ArchiveListState.MissingParts:
                        problem ??= prefix + Loc.F("Str_Archive_MissingParts", "This archive is split into parts and some are not in the folder: {0}. Put all the parts in the same folder, with their original names, and open it again.", result.Error);
                        break;
                    case ArchiveListState.NeedsPassword:
                        needsPassword = true;
                        problem ??= prefix + (PwdOpen.Password.Length > 0
                            ? Loc.T("Str_Archive_WrongPassword", "That password does not open this archive.")
                            : Loc.T("Str_Archive_Locked", "This archive is locked with a password. Type it in Password and press Enter."));
                        problemKind = StatusKind.Warning;
                        break;
                    case ArchiveListState.NoEngine:
                        problem ??= Loc.T("Str_Archive_NoEngine", "The 7-Zip program that Archive Manager uses is missing from this copy of Smart Tools (Engines\\7ZIP).");
                        break;
                    default:
                        problem ??= prefix + Loc.F("Str_Archive_NotArchive", "This file could not be opened as an archive: {0}", result.Error);
                        break;
                }
            }
            SetBusy(false);
            ResetProgress();
            ShowList();
            if (problem != null)
            {
                ShowStatus(problem, problemKind);
                if (needsPassword) PwdOpen.Focus();
                return false;
            }
            var first = _opened.FirstOrDefault(o => o.Listing != null);
            if (_opened.Count == 1 && first != null) ShowSplitInfo(first.Split!, first.Listing!);
            return true;
        }

        private void ShowSplitInfo(SplitSet split, ArchiveListing listing)
        {
            if (split.IsSplit)
                ShowStatus(Loc.F("Str_Archive_SplitOk", "A split archive: {0} parts found, all there. Extract it from any one of them; keep all the parts together in one folder.", split.Parts.Count), StatusKind.Info);
            else if (listing.Info.IsSplit)
                ShowStatus(Loc.F("Str_Archive_SplitOk", "A split archive: {0} parts found, all there. Extract it from any one of them; keep all the parts together in one folder.", listing.Info.Volumes), StatusKind.Info);
        }

        // =================================================================
        //  The list
        // =================================================================

        private void ShowList()
        {
            _rows.Clear();
            var shown = Current.Where(o => o.Listing != null).ToList();
            foreach (var o in shown)
                foreach (var entry in o.Listing!.Entries) _rows.Add(new ArchiveRow(entry, o.Path));
            ColArchive.Visibility = shown.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            bool has = shown.Count > 0;
            SummaryPanel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (has)
            {
                int folders = shown.Sum(o => o.Listing!.Folders);
                TxtSumFiles.Text = FilesText.Files(shown.Sum(o => o.Listing!.Files));
                TxtSumFolders.Text = FilesText.Folders(folders);
                PillFolders.Visibility = folders > 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtSumSize.Text = OutputFolderManager.FormatBytes(shown.Sum(o => o.Listing!.TotalSize));
                int parts = shown.Sum(o => o.Split is { IsSplit: true } ? o.Split.Parts.Count : o.Listing!.Info.IsSplit ? o.Listing.Info.Volumes : 0);
                PillParts.Visibility = parts > 1 ? Visibility.Visible : Visibility.Collapsed;
                TxtSumParts.Text = Loc.F("Str_Archive_SumParts", "{0} parts", parts);
                int locked = shown.Sum(o => o.Listing!.Entries.Count(x => x.Encrypted && !x.IsFolder));
                PillLocked.Visibility = locked > 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtSumLocked.Text = Loc.F("Str_Archive_SumLocked", "{0} locked", locked);
            }
            BtnTest.IsEnabled = has && !_busy;
            BtnExtractSelected.IsEnabled = has && GridEntries.SelectedItems.Count > 0 && !Creating && !_busy;
            UpdateEmpty();
        }

        private void GridEntries_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            BtnExtractSelected.IsEnabled = _rows.Count > 0 && GridEntries.SelectedItems.Count > 0 && !_busy && !Creating;

        private void UpdateEmpty()
        {
            if (EmptyState == null) return;
            EmptyState.Visibility = _rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            bool create = Creating;
            TxtEmptyTitle.Text = create ? Loc.T("Str_Archive_EmptyCreateTitle", "Nothing packed yet") : Loc.T("Str_Archive_EmptyTitle", "Open an archive");
            TxtEmptyHint.Text = create
                ? Loc.T("Str_Archive_EmptyCreateHint", "Add files and folders on the left, choose the format, and press Create archive. The new archive's contents will show here.")
                : Loc.T("Str_Archive_EmptyHint", "Drop a .zip, .7z, .rar, .tar or a split archive (.001, .z01, .part1.rar) here, or add it on the left. You see what is inside before anything is extracted.");
            if (!_busy) TxtProgress.Text = create
                ? (_createList.Count == 0 ? Loc.T("Str_Archive_ChooseFiles", "Add the files to pack.") : Loc.T("Str_Archive_ReadyCreate", "Ready - press Create archive."))
                : (_opened.Count == 0 ? Loc.T("Str_Archive_ChooseArchive", "Choose an archive to start.") : _opened.Any(o => o.Listing != null) ? Loc.T("Str_Archive_ReadyExtract", "Ready - press Extract all, or pick files first.") : "");
        }

        // =================================================================
        //  Create: choosing what to pack
        // =================================================================

        private void CreateInput_PathsAdded(object? sender, InputPathsEventArgs e)
        {
            if (_busy) return;
            foreach (string path in e.Paths)
            {
                bool folder = Directory.Exists(path);
                if (!folder && !File.Exists(path)) continue;
                if (_createList.Any(x => x.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                _createList.Add(new FolderListEntry { FullPath = path, IsFolder = folder });
            }
            if (_createList.Count > 0 && TxtName.Text.Trim().Length == 0)
                TxtName.Text = _createList.Count == 1 ? Path.GetFileNameWithoutExtension(_createList[0].Name.TrimEnd('\\')) : Loc.T("Str_Archive_DefaultName", "Archive");
            CreateInput.PopDropArea();
            UpdateEmpty();
        }

        private void CreateInput_ClearRequested(object? sender, EventArgs e)
        {
            if (_busy) return;
            _createList.Clear();
            UpdateEmpty();
        }

        // =================================================================
        //  Run
        // =================================================================

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                _cts?.Cancel();   // the same button stops what runs
                return;
            }
            if (!ArchiveManager.IsAvailable)
            {
                ShowStatus(Loc.T("Str_Archive_NoEngine", "The 7-Zip program that Archive Manager uses is missing from this copy of Smart Tools (Engines\\7ZIP)."), StatusKind.Error);
                return;
            }
            if (Creating) await CreateAsync();
            else await ExtractAsync(null);
        }

        private async void BtnExtractSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _opened.Count == 0) return;
            var picked = GridEntries.SelectedItems.OfType<ArchiveRow>().ToList();
            if (picked.Count == 0) return;
            await ExtractAsync(picked);
        }

        private async Task ExtractAsync(IReadOnlyList<ArchiveRow>? only)
        {
            if (_opened.Count == 0)
            {
                ShowStatus(Loc.T("Str_Archive_ChooseArchive", "Choose an archive to start."), StatusKind.Warning);
                InputCard.PopDropArea();
                return;
            }
            if (_opened.Any(o => o.Listing == null) && !await LoadListingAsync()) return;   // the reasons are already on screen
            if (OutputCard.Status.IsError)
            {
                ShowStatus(Loc.F("Str_Archive_CantSaveThere", "Can't save there: {0} Choose another folder.", OutputCard.Status.Text), StatusKind.Error);
                return;
            }

            var targets = _opened
                .Select(o => (Archive: o, Picked: only?.Where(r => r.Archive.Equals(o.Path, StringComparison.OrdinalIgnoreCase)).ToList()))
                .Where(x => only == null || x.Picked!.Count > 0)
                .ToList();
            if (targets.Count == 0) return;

            _cts = new CancellationTokenSource();
            HideStatus();
            SetBusy(true);
            var folders = new List<string>();
            var failures = new List<string>();
            var warnings = new List<string>();
            int count = 0;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    var (o, picked) = targets[i];
                    string destination = OutputCard.EffectiveFolder ?? Path.GetDirectoryName(o.Path) ?? "";
                    long needed = picked == null ? o.Listing!.TotalSize : picked.Where(r => !r.IsFolder).Sum(r => r.Size);
                    if (OutputFolderManager.FreeSpace(Directory.Exists(destination) ? destination : Path.GetPathRoot(destination) ?? destination) is { } free && free < needed)
                    {
                        failures.Add(o.Name + ": " + Loc.F("Str_Archive_NoSpace", "Not enough free space there: {0} needed, {1} free.", OutputFolderManager.FormatBytes(needed), OutputFolderManager.FormatBytes(free)));
                        break;
                    }

                    TxtProgress.Text = targets.Count > 1
                        ? Loc.F("Str_Archive_ExtractingN", "Extracting {0} of {1}: {2}", i + 1, targets.Count, o.Name)
                        : Loc.T("Str_Archive_Extracting", "Extracting...");
                    int index = i;
                    var progress = new Progress<int>(p => ShowPercent((index * 100 + p) / targets.Count));
                    var (result, folder) = await ArchiveManager.ExtractAsync(o.Start, destination, PwdOpen.Password, picked?.Select(r => r.Path).ToList(), progress, _cts.Token);
                    if (result.Cancelled)
                    {
                        SetBusy(false);
                        ResetProgress();
                        TxtProgress.Text = Loc.T("Str_Archive_Stopped", "Stopped. Nothing was left behind.");
                        return;
                    }
                    if (!result.Ok)
                    {
                        failures.Add(o.Name + ": " + (result.NeedsPassword
                            ? Loc.T("Str_Archive_WrongPassword", "That password does not open this archive.")
                            : Loc.F("Str_Archive_ExtractFailed", "Extracting failed: {0}", result.Error)));
                        continue;
                    }
                    folders.Add(folder);
                    count += picked == null ? o.Listing!.Files : picked.Count(r => !r.IsFolder);
                    if (result.Warning.Length > 0) warnings.Add(result.Warning);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Archive Manager: could not extract", ex);
                failures.Add(ex.Message);
            }
            SetBusy(false);
            if (folders.Count == 0)
            {
                ResetProgress();
                ShowStatus(Loc.F("Str_Archive_ExtractFailed", "Extracting failed: {0}", string.Join(" ", failures)), StatusKind.Error);
                return;
            }

            ShowPercent(100);
            string text = folders.Count == 1
                ? Loc.F("Str_Archive_Extracted", "Extracted to {0}. Files that were already there were not replaced.", folders[0])
                : Loc.F("Str_Archive_ExtractedMany", "Extracted {0} archives. Files that were already there were not replaced.", folders.Count);
            if (warnings.Count > 0) text += " " + Loc.F("Str_Archive_Warning", "Note: {0}", string.Join(" ", warnings));
            if (failures.Count > 0) text += " " + Loc.F("Str_Archive_ExtractFailed", "Extracting failed: {0}", string.Join(" ", failures));
            ShowStatus(text, failures.Count > 0 || warnings.Count > 0 ? StatusKind.Warning : StatusKind.Success);
            TxtProgress.Text = Loc.N(count, "Str_Archive_DoneOne", "{0:N0} file extracted.", "Str_Archive_DoneMany", "{0:N0} files extracted.", count);
            if (_settings.OpenFolderWhenDone) ShellExplorer.Show(folders[0]);
        }

        private async Task CreateAsync()
        {
            if (_createList.Count == 0)
            {
                ShowStatus(Loc.T("Str_Archive_ChooseFiles", "Add the files to pack."), StatusKind.Warning);
                CreateInput.PopDropArea();
                return;
            }
            if (OutputCard.Status.IsError)
            {
                ShowStatus(Loc.F("Str_Archive_CantSaveThere", "Can't save there: {0} Choose another folder.", OutputCard.Status.Text), StatusKind.Error);
                return;
            }
            Option_Changed(this, new RoutedEventArgs());
            if (_settings.Split && !SevenZip.TryParseSize(_settings.SplitSize, out _))
            {
                ShowStatus(Loc.T("Str_Archive_BadSplit", "The part size is not a size. Try 700 MB or 4 GB."), StatusKind.Warning);
                TxtSplit.Focus();
                return;
            }

            var inputs = _createList.Select(x => x.FullPath).Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (inputs.Count == 0)
            {
                ShowStatus(Loc.T("Str_Archive_InputsGone", "The files you added are no longer there."), StatusKind.Error);
                return;
            }
            string folder = OutputCard.EffectiveFolder ?? Path.GetDirectoryName(inputs[0]) ?? "";
            string name = TxtName.Text.Trim().Length > 0 ? TxtName.Text.Trim() : Loc.T("Str_Archive_DefaultName", "Archive");
            string? password = PwdCreate.IsEnabled && PwdCreate.Password.Length > 0 ? PwdCreate.Password : null;
            if (!SevenZip.CanUsePassword(password))
            {
                ShowStatus(Loc.T("Str_Archive_PasswordQuote", "7-Zip cannot take a password that contains a double quote (\")."), StatusKind.Warning);
                PwdCreate.Focus();
                return;
            }

            _cts = new CancellationTokenSource();
            HideStatus();
            SetBusy(true);
            Bar.IsIndeterminate = true;
            TxtProgress.Text = Loc.T("Str_Archive_Measuring", "Measuring what is to be packed...");
            try
            {
                long total = await Task.Run(() => InputSize(inputs, _cts.Token), _cts.Token);
                if (OutputFolderManager.FreeSpace(Directory.Exists(folder) ? folder : Path.GetPathRoot(folder) ?? folder) is { } free && free < total)
                {
                    SetBusy(false);
                    ResetProgress();
                    ShowStatus(Loc.F("Str_Archive_NoSpace", "Not enough free space there: {0} needed, {1} free.", OutputFolderManager.FormatBytes(total), OutputFolderManager.FormatBytes(free)), StatusKind.Error);
                    return;
                }

                Bar.IsIndeterminate = false;
                TxtProgress.Text = Loc.T("Str_Archive_Packing", "Packing...");
                var result = await ArchiveManager.CreateAsync(inputs, folder, name, _settings, password, new Progress<int>(ShowPercent), _cts.Token);
                SetBusy(false);
                if (result.Cancelled)
                {
                    ResetProgress();
                    TxtProgress.Text = Loc.T("Str_Archive_Stopped", "Stopped. Nothing was left behind.");
                    return;
                }
                if (!result.Ok)
                {
                    ResetProgress();
                    ShowStatus(Loc.F("Str_Archive_CreateFailed", "The archive could not be made: {0}", result.Error), StatusKind.Error);
                    return;
                }

                ShowPercent(100);
                long made = result.Files.Sum(f => SafeIo.TryGetLength(f, out long len) ? len : 0);
                _resultPath = result.Files[0];
                BtnShowResult.IsEnabled = true;
                string saved = result.Files.Count > 1
                    ? Loc.F("Str_Archive_CreatedParts", "Made {0} in {1} parts ({2}). Keep all the parts together; open any one to extract.", Path.GetFileName(result.Files[0])[..^4], result.Files.Count, OutputFolderManager.FormatBytes(made))
                    : Loc.F("Str_Archive_Created", "Made {0} ({1}).", Path.GetFileName(result.Files[0]), OutputFolderManager.FormatBytes(made));
                ShowStatus(saved + (result.Error.Length > 0 ? " " + Loc.F("Str_Archive_Warning", "Note: {0}", result.Error) : ""), result.Error.Length > 0 ? StatusKind.Warning : StatusKind.Success);
                if (_settings.OpenFolderWhenDone) ShellExplorer.Show(result.Files[0]);

                // show what is inside the new archive, like opening it
                _created = new OpenArchive { Path = result.Files[0] };
                var listed = await ArchiveManager.ListAsync(_created.Path, password, CancellationToken.None);
                if (listed.State == ArchiveListState.Ok)
                {
                    _created.Listing = listed.Listing;
                    _created.Split = listed.Split;
                    ShowList();
                }
            }
            catch (OperationCanceledException)
            {
                SetBusy(false);
                ResetProgress();
                TxtProgress.Text = Loc.T("Str_Archive_Stopped", "Stopped. Nothing was left behind.");
            }
            catch (Exception ex)
            {
                Log.Warn("Archive Manager: could not create the archive", ex);
                SetBusy(false);
                ResetProgress();
                ShowStatus(Loc.F("Str_Archive_CreateFailed", "The archive could not be made: {0}", ex.Message), StatusKind.Error);
            }
        }

        private static long InputSize(IReadOnlyList<string> inputs, CancellationToken token)
        {
            long total = 0;
            foreach (string input in inputs)
            {
                token.ThrowIfCancellationRequested();
                if (File.Exists(input))
                {
                    if (SafeIo.TryGetLength(input, out long len)) total += len;
                    continue;
                }
                foreach (string file in SafeIo.EnumerateFiles(input, true))
                {
                    token.ThrowIfCancellationRequested();
                    if (SafeIo.TryGetLength(file, out long len)) total += len;
                }
            }
            return total;
        }

        private async void BtnTest_Click(object sender, RoutedEventArgs e)
        {
            var targets = Current.Where(o => o.Listing != null).ToList();
            if (_busy || targets.Count == 0) return;
            _cts = new CancellationTokenSource();
            HideStatus();
            SetBusy(true);
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    var o = targets[i];
                    TxtProgress.Text = targets.Count > 1
                        ? Loc.F("Str_Archive_TestingN", "Checking {0} of {1}: {2}", i + 1, targets.Count, o.Name)
                        : Loc.T("Str_Archive_Testing", "Checking every file in the archive...");
                    int index = i;
                    var result = await ArchiveManager.TestAsync(o.Start, PwdOpen.Password, new Progress<int>(p => ShowPercent((index * 100 + p) / targets.Count)), _cts.Token);
                    if (result.Cancelled)
                    {
                        SetBusy(false);
                        ResetProgress();
                        return;
                    }
                    if (!result.Ok)
                    {
                        SetBusy(false);
                        ResetProgress();
                        ShowStatus(Loc.F("Str_Archive_TestBad", "The archive has a problem: {0}", (targets.Count > 1 ? o.Name + ": " : "") + result.Error), StatusKind.Error);
                        return;
                    }
                }
                SetBusy(false);
                ShowPercent(100);
                ShowStatus(Loc.T("Str_Archive_TestOk", "The archive is fine: every file read back correctly."), StatusKind.Success);
            }
            catch (Exception ex)
            {
                Log.Warn("Archive Manager: could not test", ex);
                SetBusy(false);
                ResetProgress();
                ShowStatus(Loc.F("Str_Archive_TestBad", "The archive has a problem: {0}", ex.Message), StatusKind.Error);
            }
        }

        private void BtnShowResult_Click(object sender, RoutedEventArgs e)
        {
            if (_resultPath.Length > 0) ShellExplorer.Show(_resultPath);
        }

        // =================================================================
        //  State and messages
        // =================================================================

        private void ShowPercent(int percent)
        {
            Bar.IsIndeterminate = false;
            Bar.Value = percent;
            TxtPercent.Text = percent + "%";
        }

        private void ResetProgress()
        {
            Bar.IsIndeterminate = false;
            Bar.Value = 0;
            TxtPercent.Text = "";
            UpdateEmpty();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            SidebarStack.IsEnabled = !busy;
            BtnTest.IsEnabled = !busy && Current.Any(o => o.Listing != null);
            BtnExtractSelected.IsEnabled = !busy && _rows.Count > 0 && GridEntries.SelectedItems.Count > 0 && !Creating;
            UpdateRunButton();
            if (!busy) Bar.IsIndeterminate = false;
        }

        private enum StatusKind { Info, Success, Warning, Error }

        private void ShowStatus(string text, StatusKind kind)
        {
            (string bg, string fg, PackIconKind icon) = kind switch
            {
                StatusKind.Error => ("StatusErrorBg", "StatusErrorFg", PackIconKind.AlertCircleOutline),
                StatusKind.Warning => ("StatusWarningBg", "StatusWarningFg", PackIconKind.AlertOutline),
                StatusKind.Success => ("StatusSuccessBg", "StatusSuccessFg", PackIconKind.CheckCircleOutline),
                _ => ("StatusInfoBg", "StatusInfoFg", PackIconKind.InformationOutline),
            };
            StatusBanner.SetResourceReference(Border.BackgroundProperty, bg);
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, fg);
            StatusIcon.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, fg);
            StatusIcon.Kind = icon;
            TxtStatus.Text = text;
            StatusBanner.Visibility = Visibility.Visible;
        }

        private void HideStatus() => StatusBanner.Visibility = Visibility.Collapsed;

        /// <summary>Called when the window closes: stops 7-Zip. A run that is stopped removes what it had started.</summary>
        public void CancelActiveRun() => _cts?.Cancel();
    }
}
