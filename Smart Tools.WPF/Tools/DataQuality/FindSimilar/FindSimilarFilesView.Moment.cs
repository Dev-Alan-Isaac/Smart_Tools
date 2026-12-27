using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Compare, videos: both sides play from the moment they have in common (a clip of an explosion beside the
    /// full recording starts both at the explosion), loop back to it and stay that far apart while linked.
    /// </summary>
    public partial class SimilarFileFinderView
    {
        private bool _matchMoment = true;
        private SharedMoment? _moment;
        private bool _openedLeft, _openedRight;
        private CancellationTokenSource? _momentCts;
        private MomentQueue _momentQueue = null!;

        /// <summary>Called from the constructor.</summary>
        private void InitMomentQueue()
        {
            _momentQueue = new MomentQueue(new MomentStore(ScanSession.PathFor("similar_moments")),
                (pair, progress, token) => SimilarManager.FindSharedMomentAsync(pair.Left, pair.Right, pair.LeftSeconds, pair.RightSeconds, progress, token));
            _momentQueue.Changed += ShowMomentQueue;
        }

        /// <summary>Lines up every video pair the compare view will open with, ahead of time.</summary>
        private void UpdateMomentQueue()
        {
            if (_isScanning) return;
            // Switched off: nothing is queued. A pair that is opened is still worked out and kept.
            var groups = ChkPrepareMoments.IsChecked == true ? _groups : new List<SimilarGroup>();
            _momentQueue.SetPairs(groups.Where(g => g.Kind == MediaKind.Video && g.Items.Count > 1).SelectMany(g =>
            {
                var keeper = g.Items.FirstOrDefault(i => i.IsKeep) ?? g.Items[0];
                return g.Items.Where(i => !ReferenceEquals(i, keeper)).Select(i => PairOf(keeper, i));
            }));
        }

        private void ChkPrepareMoments_Changed(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applyingSettings) return;
            SaveSettings();
            UpdateMomentQueue();
        }

        private static MomentPair PairOf(SimilarFileItem left, SimilarFileItem right) =>
            new(left.FullPath, right.FullPath, left.DurationSeconds, right.DurationSeconds);

        private void ShowMomentQueue()
        {
            int left = _momentQueue.Left;
            TxtMomentQueue.Visibility = left > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (left > 0)
                TxtMomentQueue.Text = Loc.F("Str_Similar_MomentPreparing", "Preparing matching moments · {0} left · {1}%",
                    left, (int)(_momentQueue.CurrentDone * 100));
        }

        private SharedMoment? ActiveMoment => _matchMoment ? _moment : null;

        /// <summary>How far the right video is ahead of the left one.</summary>
        private double RightAhead => ActiveMoment is { } m ? m.RightSeconds - m.LeftSeconds : 0;

        private async void FindMoment()
        {
            CancelMoment();
            var left = _compareLeft;
            var right = CompareRight;
            if (!_matchMoment || (_compareGroup?.Kind != MediaKind.Video && _compareGroup?.IsClips != true) || left == null || right == null) return;
            if (!File.Exists(left.FullPath) || !File.Exists(right.FullPath)) return;

            var cts = _momentCts = new CancellationTokenSource();
            var pair = PairOf(left, right);
            void OnProgress(MomentPair p, double done, TimeSpan spent)
            {
                if (p == pair) ShowMomentProgress(cts, done, spent);
            }
            try
            {
                var search = _momentQueue.RequestAsync(pair, cts.Token);
                if (!search.IsCompleted)
                {
                    ShowCompareStatus(Loc.T("Str_Similar_MomentSearching", "Looking for the matching moment..."));
                    ShowMomentProgress(cts, 0, TimeSpan.Zero);
                    _momentQueue.Progressed += OnProgress;
                }
                var found = await search;
                if (cts.IsCancellationRequested) return;
                ProgressMoment.Visibility = Visibility.Collapsed;
                _moment = found;
                ShowCompareStatus(found is { } m
                    ? Loc.F("Str_Similar_MomentFound", "Matching moment: left {0}, right {1}",
                        SimilarText.FormatDuration(m.LeftSeconds), SimilarText.FormatDuration(m.RightSeconds))
                    : Loc.T("Str_Similar_MomentNone", "No matching moment found, so each video plays from its start."));
                SeekToMoment();
            }
            catch (OperationCanceledException)
            {
                // another pair, or the compare view closed
            }
            finally
            {
                _momentQueue.Progressed -= OnProgress;
            }
        }

        private void ShowMomentProgress(CancellationTokenSource search, double done, TimeSpan spent)
        {
            // Reports arrive late on the UI thread: ignore those of a search that was replaced or has finished.
            if (search != _momentCts || search.IsCancellationRequested || (done > 0 && ProgressMoment.Visibility != Visibility.Visible)) return;

            ProgressMoment.Visibility = Visibility.Visible;
            ProgressMoment.IsIndeterminate = done <= 0;
            ProgressMoment.Value = done * 100;
            if (done <= 0) return;

            int percent = (int)(done * 100);
            // The first seconds say too little about the speed to guess the time left.
            ShowCompareStatus(spent.TotalSeconds < 3 || done < 0.03
                ? Loc.F("Str_Similar_MomentPercent", "Looking for the matching moment... {0}%", percent)
                : Loc.F("Str_Similar_MomentTimeLeft", "Looking for the matching moment... {0}% (about {1} left)",
                    percent, SimilarText.FormatDuration(spent.TotalSeconds * (1 - done) / done)));
        }

        private void CancelMoment()
        {
            ProgressMoment.Visibility = Visibility.Collapsed;
            _momentCts?.Cancel();
            _momentCts = null;
            _moment = null;
        }

        /// <summary>Puts both sides at the start of what they share, once both are open and it is known.</summary>
        private void SeekToMoment()
        {
            if (ActiveMoment is not { } m || !_openedLeft || !_openedRight) return;
            _holdLeft = SeekTo(_playerLeft, m.LeftSeconds);
            _holdRight = SeekTo(_playerRight, m.RightSeconds);
        }

        private static (double Target, DateTime Until)? SeekTo(IReplayBackend? player, double seconds)
        {
            if (player is not { HasMedia: true }) return null;
            // Past the end, the video ends at once, loops, seeks there again: a black picture for good.
            if (player.Duration is { } length) seconds = Math.Min(seconds, Math.Max(0, length.TotalSeconds - 1));
            // Already there (a file just opened at 0): a seek would only stall the picture.
            if (Math.Abs(player.Position.TotalSeconds - seconds) < 0.5) return null;
            player.Position = TimeSpan.FromSeconds(seconds);
            return (seconds, DateTime.UtcNow.AddSeconds(4));
        }

        private void BtnMatchMoment_Click(object sender, RoutedEventArgs e)
        {
            _matchMoment = !_matchMoment;
            UpdateMomentIcon();
            if (_matchMoment) FindMoment();
            else
            {
                CancelMoment();
                HideCompareStatus();
                BtnRestartBoth_Click(sender, e);
            }
        }

        private void UpdateMomentIcon()
        {
            BtnMatchMoment.Opacity = _matchMoment ? 1 : 0.55;
            BtnMatchMoment.ToolTip = _matchMoment
                ? Loc.T("Str_Similar_MomentOnTip", "Playing from the moment both videos share. Click to play each from its start.")
                : Loc.T("Str_Similar_MomentOffTip", "Each video plays from its start. Click to play from the moment they share.");
        }
    }
}
