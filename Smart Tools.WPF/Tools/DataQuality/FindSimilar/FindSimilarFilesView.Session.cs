using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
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

            var groups = saved.Groups.Select(FromSaved).Where(g => !g.IsClips || g.Items.Any(i => i.IsKeep)).ToList();
            _resultsAllowed = true;
            _resultKind = (MediaKind)saved.ResultKind;
            SetDetailsColumn(_resultKind);
            ShowGroups(groups);
            _thumbs.Refresh();

            string text = Loc.F("Str_Resume_Restored", "Showing the results from {0}.", saved.SavedAt.ToString("g"));
            if (check!.LeftOut > 0) text += " " + Loc.F("Str_Resume_LeftOut", "{0} file(s) left out: deleted, moved or changed since then.", check.LeftOut);
            TxtProgress.Text = text;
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
                    IsKeep = f.Keep,
                    IsSelected = f.Selected,
                });
            return group;
        }

        private SavedScan SnapshotResults() => new()
        {
            SavedAt = DateTime.Now,
            ResultKind = (int)_resultKind,
            Groups = _groups.Select(g => new SavedScanGroup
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
