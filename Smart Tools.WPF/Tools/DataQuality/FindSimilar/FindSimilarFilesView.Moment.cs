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
        private readonly Dictionary<(string Left, string Right), SharedMoment?> _moments = new();

        private SharedMoment? ActiveMoment => _matchMoment ? _moment : null;

        /// <summary>How far the right video is ahead of the left one.</summary>
        private double RightAhead => ActiveMoment is { } m ? m.RightSeconds - m.LeftSeconds : 0;

        private async void FindMoment()
        {
            CancelMoment();
            var left = _compareLeft;
            var right = CompareRight;
            if (!_matchMoment || _compareGroup?.Kind != MediaKind.Video || left == null || right == null) return;
            if (!File.Exists(left.FullPath) || !File.Exists(right.FullPath)) return;

            var cts = _momentCts = new CancellationTokenSource();
            var key = (left.FullPath, right.FullPath);
            try
            {
                if (!_moments.TryGetValue(key, out var found))
                {
                    ShowCompareStatus(Loc.T("Str_Similar_MomentSearching", "Looking for the matching moment..."));
                    found = await SimilarManager.FindSharedMomentAsync(left.FullPath, right.FullPath,
                        Math.Max(left.DurationSeconds, right.DurationSeconds), cts.Token);
                    if (cts.IsCancellationRequested) return;
                    _moments[key] = found;
                }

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
        }

        private void CancelMoment()
        {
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
