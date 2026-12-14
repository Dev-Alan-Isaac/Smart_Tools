using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Keeps the results between sessions: saved shortly after every change, continued on request.</summary>
    public partial class DuplicateFinderView
    {
        private static string ResultsFile => ScanSession.PathFor("duplicate_results");

        private DispatcherTimer? _resultsTimer;
        private Task _resultsSave = Task.CompletedTask;
        private bool _resultsDirty;
        private bool _resultsAllowed;          // false until a scan or a Continue, so an empty page never erases the saved file
        private SavedScan? _pendingResults;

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

            var saved = await Task.Run(() => ScanSession.Load(ResultsFile));
            if (saved == null || _results.Count > 0 || _isScanning) return;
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

            var groups = saved.Groups.Select(FromSaved).ToList();
            _resultsAllowed = true;
            _lastScanVerified = saved.Verified;
            NotVerifiedPill.Visibility = saved.Verified ? Visibility.Collapsed : Visibility.Visible;
            ShowGroups(groups);
            _thumbs.Refresh();

            string text = Loc.F("Str_Resume_Restored", "Showing the results from {0}.", saved.SavedAt.ToString("g"));
            if (check!.LeftOut > 0) text += " " + Loc.F("Str_Resume_LeftOut", "{0} file(s) left out: deleted, moved or changed since then.", check.LeftOut);
            TxtProgress.Text = text;
        }

        private static DuplicateGroup FromSaved(SavedScanGroup saved)
        {
            var group = new DuplicateGroup
            {
                Kind = (DuplicateGroupKind)saved.Kind,
                SimilarityPercent = saved.Percent,
                Hash = saved.Hash,
                IsContentVerified = saved.Verified,
                IsExpanded = saved.Expanded,
            };
            foreach (var f in saved.Files)
                group.Files.Add(new DuplicateFileItem
                {
                    FullPath = f.Path,
                    Name = Path.GetFileName(f.Path),
                    Folder = Path.GetDirectoryName(f.Path) ?? "",
                    SizeBytes = f.Size,
                    ModifiedTime = f.Modified,
                    Hash = f.Hash,
                    Pixels = f.Pixels,
                    GroupInfo = group,
                    IsKeep = f.Keep,
                    IsSelected = f.Selected,
                });
            return group;
        }

        private SavedScan SnapshotResults() => new()
        {
            SavedAt = DateTime.Now,
            Verified = _lastScanVerified,
            Groups = _groups.Select(g => new SavedScanGroup
            {
                Kind = (int)g.Kind,
                Percent = g.SimilarityPercent,
                Hash = g.Hash,
                Verified = g.IsContentVerified,
                Expanded = g.IsExpanded,
                Files = g.Files.Select(i => new SavedScanFile
                {
                    Path = i.FullPath,
                    Size = i.SizeBytes,
                    Modified = i.ModifiedTime,
                    Selected = i.IsSelected,
                    Keep = i.IsKeep,
                    Hash = i.Hash,
                    Pixels = i.Pixels,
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
            var snapshot = SnapshotResults();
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
