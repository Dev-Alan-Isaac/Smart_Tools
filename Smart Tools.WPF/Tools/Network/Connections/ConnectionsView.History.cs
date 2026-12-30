using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Clipboard = System.Windows.Clipboard;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The History tab: every "app -> address:port" seen outside this PC while the tool is open, built from the same
    /// readings as the Live tab. A connection that opens and closes between two readings is not seen.
    /// </summary>
    public partial class ConnectionsView
    {
        private readonly AppConnectionLog _log = new();
        private readonly ObservableCollection<AppLink> _links = new();
        private ListCollectionView _linksView = null!;
        private IReadOnlyDictionary<string, string> _dnsNames = new Dictionary<string, string>();
        private DateTime _dnsNamesAt = DateTime.MinValue;

        private void InitHistory()
        {
            _linksView = (ListCollectionView)CollectionViewSource.GetDefaultView(_links);
            _linksView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AppLink.Group)));
            _linksView.SortDescriptions.Add(new SortDescription(nameof(AppLink.SortKey), ListSortDirection.Ascending));
            _linksView.SortDescriptions.Add(new SortDescription(nameof(AppLink.Place), ListSortDirection.Ascending));
            _linksView.Filter = MatchLink;
            _linksView.IsLiveSorting = false;
            GridLinks.ItemsSource = _linksView;
            AppLink.ActiveWord = Loc.T("Str_AppConn_Now", "Now");
            AppLink.EarlierWord = Loc.T("Str_AppConn_Earlier", "Earlier");
            _log.ExpandNewGroups = _settings.HistoryExpanded;
            _log.FoldChanged += ShowHeadersWhenOpen;
            ShowFoldButton();
            UpdateHistoryPills();
            Loaded += (_, _) => ElevationBanner.ShowIfNotElevated();
        }

        private void Record(IReadOnlyList<ConnectionInfo> all)
        {
            var reading = ConnectionsManager.ActiveOutside(all)
                .Where(c => c.Protocol.StartsWith("TCP", StringComparison.OrdinalIgnoreCase))
                .Select(c => new Sighting(c.App.Process, c.Protocol, c.RemoteAddress, c.RemotePort, c.Pid, c.App));
            foreach (var l in _log.Observe(reading, _dnsNames, DateTime.Now)) _links.Add(l);
            foreach (var l in _log.Trim()) _links.Remove(l);
            // Refreshing rebuilds the groups, so only when the filter can change what is shown.
            if (ChkOnlyNow.IsChecked == true || TxtHistorySearch.Text.Length > 0) _linksView.Refresh();
            UpdateHistoryPills();
            _ = ReadDnsNamesAsync();
        }

        private async Task ReadDnsNamesAsync()
        {
            if (DateTime.UtcNow - _dnsNamesAt <= TimeSpan.FromSeconds(10)) return;
            _dnsNamesAt = DateTime.UtcNow;
            _dnsNames = await DnsCacheReader.ReadNamesAsync();
            if (_dnsNames.Count == 0) return;
            _log.ApplyNames(_dnsNames);
            _linksView.Refresh();
        }

        private bool MatchLink(object o)
        {
            var l = (AppLink)o;
            if (ChkOnlyNow.IsChecked == true && !l.IsActive) return false;
            string s = TxtHistorySearch.Text.Trim();
            return s.Length == 0 || ConnectionsManager.MatchesApp(l.Group.Who, s) || l.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase)
                || l.Address.Contains(s, StringComparison.OrdinalIgnoreCase) || l.Port.ToString() == s || (int.TryParse(s, out int pid) && l.HasPid(pid));
        }

        private void UpdateHistoryPills()
        {
            TxtLinkCount.Text = Loc.F("Str_AppConn_Count", "{0} links from {1} apps", _log.Links.Count, _log.Groups.Count);
            TxtLinkNow.Text = Loc.F("Str_AppConn_NowCount", "{0} open now", _log.Links.Count(l => l.IsActive));
            TxtHistoryEmpty.Visibility = _links.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowHeadersWhenOpen();
        }

        /// <summary>
        /// The column headers belong to the addresses, so they go away while every app is folded. The grid can only size its
        /// columns once a row was laid out: opened from all folded, they would stay at their starting widths, so they are set again.
        /// </summary>
        private void ShowHeadersWhenOpen()
        {
            bool open = _log.Groups.Any(g => g.IsExpanded);
            GridLinks.HeadersVisibility = open ? DataGridHeadersVisibility.Column : DataGridHeadersVisibility.None;
            if (open) Dispatcher.BeginInvoke(FitColumns, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void FitColumns()
        {
            var last = GridLinks.Columns[^1];
            if (!GridLinks.IsVisible || last.ActualWidth >= last.Width.Value) return;
            foreach (var column in GridLinks.Columns)
            {
                var width = column.Width;
                column.Width = 0;
                column.Width = width;
            }
        }

        /// <summary>Live and History share the sidebar; each card shows on the tab it belongs to.</summary>
        private void ShowTab(bool history)
        {
            var live = history ? Visibility.Collapsed : Visibility.Visible;
            var past = history ? Visibility.Visible : Visibility.Collapsed;
            LivePage.Visibility = CardShow.Visibility = CardExport.Visibility = TxtLiveHint.Visibility = live;
            HistoryPage.Visibility = CardHistoryShow.Visibility = CardLog.Visibility = TxtHistoryHint.Visibility = past;
        }

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed) return;
            _settings.HistoryTab = TabHistory.IsChecked == true;
            Save();
            ShowTab(_settings.HistoryTab);
        }

        private void TxtHistorySearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_viewConstructed) return;
            // A match inside a folded app would stay hidden, so searching unfolds; an empty box goes back to the chosen way.
            ExpandAll(TxtHistorySearch.Text.Trim().Length > 0 || _settings.HistoryExpanded);
            _linksView.Refresh();
        }

        private void ExpandAll(bool expanded)
        {
            _log.ExpandNewGroups = expanded;
            foreach (var group in _log.Groups) group.IsExpanded = expanded;
        }

        private void BtnFoldAll_Click(object sender, RoutedEventArgs e)
        {
            _settings.HistoryExpanded = !_settings.HistoryExpanded;
            Save();
            ExpandAll(_settings.HistoryExpanded);
            ShowFoldButton();
        }

        private void ShowFoldButton()
        {
            IconFoldAll.Kind = _settings.HistoryExpanded ? PackIconKind.UnfoldLessHorizontal : PackIconKind.UnfoldMoreHorizontal;
            BtnFoldAll.SetResourceReference(ToolTipProperty, _settings.HistoryExpanded ? "Str_AppConn_FoldAll" : "Str_AppConn_UnfoldAll");
        }

        /// <summary>The whole app line folds and unfolds, not only its arrow.</summary>
        private void HistoryGroup_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: CollectionViewGroup { Name: AppGroup group } }) group.IsExpanded = !group.IsExpanded;
        }

        private void ChkOnlyNow_Click(object sender, RoutedEventArgs e) => _linksView.Refresh();

        private void BtnCopyLog_Click(object sender, RoutedEventArgs e)
        {
            var rows = GridLinks.SelectedItems.Count > 0 ? GridLinks.SelectedItems.Cast<AppLink>() : _linksView.Cast<AppLink>();
            var lines = rows.Select(l => string.Join("\t", l.Group.Title, l.App, l.PidText, l.Name, l.Endpoint, l.Protocol, l.FirstText, l.LastText));
            try { Clipboard.SetText(string.Join(Environment.NewLine, lines)); }
            catch (System.Runtime.InteropServices.ExternalException) { /* another program is using the clipboard */ }
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            _log.Clear();
            _links.Clear();
            UpdateHistoryPills();
        }
    }
}
