using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// App Connections - UI only. It watches the connection table (as Network Connections does), keeps every "app -> address:port"
    /// it sees in a log, and names addresses from the Windows DNS cache. It cannot see a connection that opens and closes between two readings.
    /// </summary>
    public partial class AppConnectionsView : UserControl
    {
        private readonly AppConnectionLog _log = new();
        private readonly ObservableCollection<AppLink> _items = new();
        private readonly ListCollectionView _view;
        private readonly ConnectionsManager _manager = new();
        private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
        private DateTime _namesAt = DateTime.MinValue;
        private bool _paused, _started;
        private CancellationTokenSource _lookups = new();

        public AppConnectionsView()
        {
            InitializeComponent();
            _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_items);
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AppLink.App)));
            _view.SortDescriptions.Add(new SortDescription(nameof(AppLink.App), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription(nameof(AppLink.Name), ListSortDirection.Ascending));
            _view.Filter = Match;
            _view.IsLiveSorting = false;
            GridLinks.ItemsSource = _view;
            AppLink.ActiveWord = Loc.T("Str_AppConn_Now", "Now");
            AppLink.EarlierWord = Loc.T("Str_AppConn_Earlier", "Earlier");
            _manager.Updated += Manager_Updated;
            UpdatePills();
            Loaded += (_, _) => ElevationBanner.ShowIfNotElevated();
        }

        public void CancelActiveRun() { _manager.Stop(); _lookups.Cancel(); }

        private void Root_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible && !_started && !_paused) { _started = true; _manager.Start(2); }
            else if (!IsVisible && _started) { _started = false; _manager.Stop(); }   // the log stays; it just stops growing while you are elsewhere
        }

        private void Root_Unloaded(object sender, RoutedEventArgs e) { if (_started) { _started = false; _manager.Stop(); } }

        private async void Manager_Updated(IReadOnlyList<ConnectionInfo> all, IReadOnlySet<string> fresh)
        {
            if (_paused) return;
            if (DateTime.UtcNow - _namesAt > TimeSpan.FromSeconds(10))
            {
                _namesAt = DateTime.UtcNow;
                _names = await DnsCacheReader.ReadNamesAsync();
                _log.ApplyNames(_names);
            }
            var reading = ConnectionsManager.ActiveOutside(all)
                .Where(c => c.Protocol.StartsWith("TCP", StringComparison.OrdinalIgnoreCase))
                .Select(c => new Sighting(c.AppName, c.Protocol, c.RemoteAddress, c.RemotePort));
            var created = _log.Observe(reading, _names, DateTime.Now);
            foreach (var l in created) _items.Add(l);
            if (ChkLookUp.IsChecked == true) foreach (var l in created.Where(l => l.Name.Length == 0)) _ = NameAsync(l);
            foreach (var l in _log.Trim()) _items.Remove(l);
            _view.Refresh();
            UpdatePills();
        }

        /// <summary>Asks the PC's own DNS server for the name of an address (opt-in; the manager caches and limits these).</summary>
        private async Task NameAsync(AppLink link)
        {
            var token = _lookups.Token;
            try
            {
                string host = await _manager.LookUpHostAsync(link.Address, token);
                if (host.Length > 0 && link.Name.Length == 0) { link.Name = host; _view.Refresh(); }
            }
            catch (OperationCanceledException) { }
        }

        private void LookUp_Click(object sender, RoutedEventArgs e)
        {
            if (ChkLookUp.IsChecked == true)
                foreach (var l in _log.Links.Where(l => l.Name.Length == 0)) _ = NameAsync(l);
            else { _lookups.Cancel(); _lookups = new CancellationTokenSource(); }
        }

        private bool Match(object o)
        {
            var l = (AppLink)o;
            if (ChkOnlyNow.IsChecked == true && !l.IsActive) return false;
            string s = TxtSearch.Text.Trim();
            return s.Length == 0 || l.App.Contains(s, StringComparison.CurrentCultureIgnoreCase) || l.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase)
                || l.Address.Contains(s, StringComparison.OrdinalIgnoreCase) || l.Port.ToString() == s;
        }

        private void UpdatePills()
        {
            int total = _log.Links.Count, now = _log.Links.Count(l => l.IsActive);
            TxtCount.Text = Loc.F("Str_AppConn_Count", "{0} links from {1} apps", total, _log.Links.Select(l => l.App).Distinct().Count());
            TxtNow.Text = Loc.F("Str_AppConn_NowCount", "{0} open now", now);
            TxtEmpty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtStatus.Text = _paused ? Loc.T("Str_AppConn_Paused", "Paused") : "";
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) _view.Refresh(); }
        private void Filter_Click(object sender, RoutedEventArgs e) => _view.Refresh();

        private void BtnPause_Click(object sender, RoutedEventArgs e)
        {
            _paused = !_paused;
            IconPause.Kind = _paused ? MaterialDesignThemes.Wpf.PackIconKind.Play : MaterialDesignThemes.Wpf.PackIconKind.Pause;
            if (_paused && _started) { _started = false; _manager.Stop(); }
            else if (!_paused && IsVisible) { _started = true; _manager.Start(2); }
            UpdatePills();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            _lookups.Cancel();
            _lookups = new CancellationTokenSource();
            _log.Clear();
            _items.Clear();
            UpdatePills();
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            var rows = GridLinks.SelectedItems.Count > 0 ? GridLinks.SelectedItems.Cast<AppLink>() : _view.Cast<AppLink>();
            var lines = rows.Select(l => string.Join("\t", l.App, l.Name, l.Endpoint, l.Protocol, l.FirstText, l.LastText));
            try { System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, lines)); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }
    }
}
