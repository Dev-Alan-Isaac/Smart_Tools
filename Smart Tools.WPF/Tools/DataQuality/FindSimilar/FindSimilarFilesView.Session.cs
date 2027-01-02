using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Keeps the results between sessions: saved shortly after every change, continued on request.</summary>
    public partial class SimilarFileFinderView
    {
        private static string ResultsFile => ScanSession.PathFor("similar_results");

        private DispatcherTimer? _resultsTimer;
        private Task _resultsSave = Task.CompletedTask;
        private bool _resultsDirty;
        private bool _resultsAllowed;          // false until a scan or a Continue, so an empty page never erases the saved file
        private MediaKind _resultKind;
        private SavedScan? _pendingResults;

        /// <summary>A scan that finished while the list had results in it. Also on disk, so closing the app doesn't lose it.</summary>
        private SavedScan? _heldScan;
        private static string HeldFile => ScanSession.PathFor("similar_results_new");

        private async void OfferSavedResults()
        {
            ResumeCard.ContinueClicked += ContinueSavedResults;
            ResumeCard.IsVisibleChanged += (_, _) => UpdateEmptyState();   // the two share the middle of the list
            ResumeCard.DiscardClicked += () =>
            {
                ScanSession.Discard(ResultsFile);
                _pendingResults = null;
                ResumeCard.Hide();
            };

            var (saved, held) = await Task.Run(() => (ScanSession.Load(ResultsFile), ScanSession.Load(HeldFile)));
            _heldScan ??= held;
            UpdateHeldBar();
            if (saved == null || _rows.Count > 0 || _isScanning) return;
            _pendingResults = saved;
            ResumeCard.Show(Loc.F("Str_Resume_Found", "Last results: {0} · groups: {1}", saved.SavedAt.ToString("g"), saved.Groups.Count));
        }

        private async void ContinueSavedResults()
        {
            if (_pendingResults == null || _isScanning || _isBusy) return;
            ResumeCard.Busy();
            var saved = await Task.Run(() => ScanSession.Load(ResultsFile));
            var check = saved == null ? null : await Task.Run(() => ScanSession.Check(saved));
            if (_isScanning) return;

            if (check is { MissingDrives.Count: > 0 })
            {
                ResumeCard.Show(Loc.F("Str_Resume_Drive", "Connect {0} first, then press Continue.", string.Join(", ", check.MissingDrives)));
                return;
            }

            _pendingResults = null;
            ResumeCard.Hide();
            if (saved == null || saved.Groups.Count == 0)
            {
                ScanSession.Discard(ResultsFile);
                TxtProgress.Text = Loc.T("Str_Resume_Nothing", "Those files are gone or changed, so there is nothing left to continue.");
                return;
            }

            ShowSaved(saved, check!);
        }

        private static List<SimilarGroup> GroupsOf(SavedScan saved) =>
            saved.Groups.Select(FromSaved).Where(g => (!g.IsClips || g.Items.Any(i => i.IsKeep)) && !g.Items.All(i => i.Earlier)).ToList();

        private void ShowSaved(SavedScan saved, ScanCheck check)
        {
            ShowResults(GroupsOf(saved), (MediaKind)saved.ResultKind);
            string text = Loc.F("Str_Resume_Restored", "Showing the results from {0}.", saved.SavedAt.ToString("g"));
            if (check.LeftOut > 0) text += " " + Loc.F("Str_Resume_LeftOut", "{0} file(s) left out: deleted, moved or changed since then.", check.LeftOut);
            TxtProgress.Text = text;
        }

        /// <summary>Puts other results in the list; what was open on the old ones closes.</summary>
        private void ShowResults(List<SimilarGroup> groups, MediaKind kind)
        {
            CloseCompare();
            CloseReview();
            _resultsAllowed = true;
            _resultKind = kind;
            SetDetailsColumn(kind);
            ShowGroups(groups);
            _thumbs.Reset();
        }

        // ---------------- A scan that finished while the list was in use ----------------

        /// <summary>Keeps the results aside. A newer scan takes the place of an older one; one that found nothing does not.</summary>
        private void HoldResults(SimilarScanResult result)
        {
            if (result.Groups.Count == 0) return;
            var held = _heldScan = Snapshot(result.Groups, result.Kind);
            _resultsSave = _resultsSave.ContinueWith(_ => ScanSession.Save(HeldFile, held), TaskScheduler.Default);
            UpdateHeldBar();
        }

        private void UpdateHeldBar()
        {
            HeldBar.Visibility = _heldScan != null ? Visibility.Visible : Visibility.Collapsed;
            if (_heldScan is { } held)
                TxtHeld.Text = Loc.F("Str_FindSimilar_HeldReady", "The scan from {0} is ready · groups: {1}. Your list was not changed.", held.SavedAt.ToString("g"), held.Groups.Count);
        }

        private void DropHeld()
        {
            _heldScan = null;
            _resultsSave = _resultsSave.ContinueWith(_ => ScanSession.Discard(HeldFile), TaskScheduler.Default);
            UpdateHeldBar();
            UpdateEmptyState();
        }

        private void BtnDiscardHeld_Click(object sender, RoutedEventArgs e) => DropHeld();

        private async void BtnShowHeld_Click(object sender, RoutedEventArgs e)
        {
            if (_heldScan is not { } held || _isBusy) return;
            HeldBar.IsEnabled = false;
            try
            {
                // Files deleted or moved from the list since the scan saw them are left out.
                await _resultsSave.ContinueWith(_ => { }, TaskScheduler.Default);   // it may still be being written
                var check = await Task.Run(() => ScanSession.Check(held));
                if (_isBusy || !ReferenceEquals(held, _heldScan)) return;   // a delete or a newer scan came in between
                if (check.MissingDrives.Count > 0)
                {
                    TxtHeld.Text = Loc.F("Str_FindSimilar_HeldDrive", "Connect {0} first, then show the new results.", string.Join(", ", check.MissingDrives));
                    return;
                }

                if (GroupsOf(held).Count == 0)
                    TxtProgress.Text = Loc.T("Str_FindSimilar_HeldGone", "The files of the new results are gone or changed, so your list stays.");
                else
                {
                    _pendingResults = null;
                    ResumeCard.Hide();
                    ShowSaved(held, check);
                    SaveResultsNow();   // before the copy on disk goes
                }
                DropHeld();
            }
            finally
            {
                HeldBar.IsEnabled = true;
            }
        }

        private static SimilarGroup FromSaved(SavedScanGroup saved)
        {
            var group = new SimilarGroup { Kind = (MediaKind)saved.Kind, SimilarityPercent = saved.Percent, IsExpanded = saved.Expanded, IsClips = saved.Clips };
            foreach (var f in saved.Files)
                group.Items.Add(new SimilarFileItem
                {
                    FullPath = f.Path,
                    Name = Path.GetFileName(f.Path),
                    Folder = Path.GetDirectoryName(f.Path) ?? "",
                    SizeBytes = f.Size,
                    ModifiedTime = f.Modified,
                    Kind = group.Kind,
                    Hash = f.Hash,
                    Why = f.Why,
                    DurationSeconds = f.Duration,
                    Width = f.Width,
                    Height = f.Height,
                    Units = f.Units,
                    GroupInfo = group,
                    Unlike = f.Unlike == null ? null : new(f.Unlike, StringComparer.OrdinalIgnoreCase),
                    Earlier = f.Earlier,
                    IsKeep = f.Keep,
                    IsSelected = f.Selected,
                });
            return group;
        }

        private static SavedScan Snapshot(List<SimilarGroup> groups, MediaKind kind) => new()
        {
            SavedAt = DateTime.Now,
            ResultKind = (int)kind,
            Groups = groups.Select(g => new SavedScanGroup
            {
                Kind = (int)g.Kind,
                Percent = g.SimilarityPercent,
                Expanded = g.IsExpanded,
                Clips = g.IsClips,
                Files = g.Items.Select(i => new SavedScanFile
                {
                    Path = i.FullPath,
                    Size = i.SizeBytes,
                    Modified = i.ModifiedTime,
                    Selected = i.IsSelected,
                    Keep = i.IsKeep,
                    Unlike = i.Unlike?.ToList(),
                    Hash = i.Hash,
                    Why = i.Why,
                    Duration = i.DurationSeconds,
                    Width = i.Width,
                    Height = i.Height,
                    Units = i.Units,
                    Earlier = i.Earlier,
                }).ToList(),
            }).ToList(),
        };

        private void QueueResultsSave()
        {
            if (!_resultsAllowed) return;
            _resultsDirty = true;
            if (_resultsTimer == null)
            {
                _resultsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                _resultsTimer.Tick += (_, _) => SaveResultsNow();
            }
            _resultsTimer.Stop();
            _resultsTimer.Start();
        }

        /// <summary>Copies the list here, writes it in the background (one write after another).</summary>
        private void SaveResultsNow()
        {
            _resultsTimer?.Stop();
            if (!_resultsDirty) return;
            _resultsDirty = false;
            UpdateMomentQueue();
            var snapshot = Snapshot(_groups, _resultKind);
            _resultsSave = _resultsSave.ContinueWith(_ => ScanSession.Save(ResultsFile, snapshot), TaskScheduler.Default);
        }

        /// <summary>Closing the app: also records folded groups, and waits for the write.</summary>
        private void FlushResults()
        {
            if (!_resultsAllowed) return;
            _resultsDirty = true;
            SaveResultsNow();
            _resultsSave.Wait(TimeSpan.FromSeconds(3));
        }
    }
}
