using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Application = System.Windows.Application;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Connections - UI only. Reading, outside or local, filtering and the CSV are in <see cref="ConnectionsManager"/>.</summary>
    public partial class ConnectionsView : UserControl
    {
        private static readonly int[] RefreshChoices = [0, 2, 5, 10, 30];

        private readonly ConnectionsManager _manager = new();
        private readonly ConnectionsSettings _settings = ConnectionsManager.LoadSettings();
        private readonly ObservableCollection<ConnectionRow> _rows = new();
        private readonly Dictionary<string, ConnectionRow> _byKey = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _hostNames = new(StringComparer.Ordinal);
        private readonly HashSet<string> _asking = new(StringComparer.Ordinal);
        private readonly ICollectionView _view;
        private readonly bool _viewConstructed;
        private CancellationTokenSource? _lookups;
        private bool _loaded;
        private int _shownApps = -1, _shownActive = -1;

        public ConnectionsView()
        {
            InitializeComponent();

            _view = CollectionViewSource.GetDefaultView(_rows);
            _view.Filter = o => o is ConnectionRow r && ConnectionsManager.Matches(r, _settings.Scope, _settings.HideListening, TxtSearch.Text);
            _view.SortDescriptions.Add(new SortDescription(nameof(ConnectionRow.Title), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription(nameof(ConnectionRow.RemoteAddress), ListSortDirection.Ascending));
            GridConnections.ItemsSource = _view;

            FillRefreshChoices();
            RadioOutside.IsChecked = _settings.Scope == ConnectionScope.Outside;
            RadioLocal.IsChecked = _settings.Scope == ConnectionScope.Local;
            RadioAll.IsChecked = _settings.Scope == ConnectionScope.All;
            ChkHideListening.IsChecked = _settings.HideListening;
            ChkLookUp.IsChecked = _settings.LookUpNames;
            CmbRefresh.SelectedIndex = Math.Max(0, Array.IndexOf(RefreshChoices, _settings.RefreshSeconds));

            InitHistory();
            TabHistory.IsChecked = _settings.HistoryTab;
            ShowTab(_settings.HistoryTab);

            _manager.Updated += OnUpdated;
            ProcessIconConverter.IconsLoaded += OnIconsLoaded;
            _viewConstructed = true;
            UpdateEmpty();
        }

        /// <summary>Called from MainWindow.Window_Closing: stops reading and any name lookups.</summary>
        public void CancelActiveRun()
        {
            StopReading();
            ProcessIconConverter.IconsLoaded -= OnIconsLoaded;
            _manager.Dispose();
        }

        /// <summary>Icons are read in the background; the rows and history groups of those programs then show theirs.</summary>
        private void OnIconsLoaded(IReadOnlyCollection<string> paths)
        {
            var loaded = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            foreach (var row in _rows.Where(r => loaded.Contains(r.Path))) row.RefreshIcon();
            foreach (var group in _log.Groups.Where(g => loaded.Contains(g.Path))) group.RefreshIcon();
        }

        private static string T(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;

        private void FillRefreshChoices()
        {
            foreach (int seconds in RefreshChoices)
                CmbRefresh.Items.Add(new ComboBoxItem
                {
                    Tag = seconds,
                    Content = seconds == 0 ? T("Str_Connections_Paused", "Paused") : string.Format(T("Str_Connections_EverySeconds", "Every {0} s"), seconds),
                });
        }

        // =================================================================
        //  Reading (only while the page is showing)
        // =================================================================

        private void Root_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!_viewConstructed) return;
            if (IsVisible) StartReading();
            else StopReading();
        }

        private void StartReading()
        {
            if (_settings.LookUpNames) _lookups ??= new CancellationTokenSource();
            if (_settings.RefreshSeconds > 0) _manager.Start(_settings.RefreshSeconds);
            else Task.Run(_manager.ReadNow);   // paused: one reading so the page isn't empty
        }

        private void StopReading()
        {
            _manager.Stop();
            _lookups?.Cancel();
            _lookups = null;
            _asking.Clear();
        }

        private void OnUpdated(IReadOnlyList<ConnectionInfo> list, IReadOnlySet<string> added)
        {
            _loaded = true;
            var seen = new HashSet<string>(list.Count, StringComparer.Ordinal);
            // No _view.DeferRefresh() here: WPF throws when the collection changes while the view's refresh is deferred.
            foreach (var info in list)
            {
                if (!seen.Add(info.Key)) continue;   // the table can list the same endpoint twice in one reading
                ConnectionRow row;
                if (_byKey.TryGetValue(info.Key, out var existing))
                {
                    if (existing.Info == info)
                    {
                        existing.IsNew = false;
                        continue;
                    }
                    _rows.Remove(existing);   // its state changed: a fresh row keeps the sort and filter honest
                    row = new ConnectionRow(info) { Host = existing.Host };
                }
                else
                {
                    row = new ConnectionRow(info) { IsNew = added.Contains(info.Key) };
                }
                _byKey[info.Key] = row;
                _rows.Add(row);
            }

            foreach (var gone in _byKey.Where(p => !seen.Contains(p.Key)).ToList())
            {
                _rows.Remove(gone.Value);
                _byKey.Remove(gone.Key);
            }

            var active = ConnectionsManager.ActiveOutside(list).ToList();
            ShowCount(TxtApps, ref _shownApps, active.Select(c => c.Pid).Distinct().Count());
            ShowCount(TxtActive, ref _shownActive, active.Count);
            UpdateEmpty();
            Record(list);
            if (_settings.LookUpNames) LookUpHosts();
        }

        private static void ShowCount(TextBlock label, ref int shown, int value)
        {
            if (shown == value) return;
            bool first = shown < 0;
            shown = value;
            label.Text = value.ToString(CultureInfo.CurrentCulture);
            if (!first) UiMotion.Pop(label);
        }

        private void UpdateEmpty()
        {
            bool empty = _view.IsEmpty;
            EmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (!empty) return;
            TxtEmpty.Text = !_loaded
                ? T("Str_Connections_Waiting", "Reading connections...")
                : _rows.Count == 0 || TxtSearch.Text.Trim().Length > 0
                    ? T("Str_Connections_NoMatch", "No connections match")
                    : T("Str_Connections_NothingOutside", "No app is connected outside right now");
        }

        // =================================================================
        //  Host names (only when the option is on)
        // =================================================================

        private void LookUpHosts()
        {
            var token = _lookups?.Token ?? CancellationToken.None;
            if (_lookups == null) return;
            var addresses = _rows.Where(r => r.IsOutside && r.Host.Length == 0).Select(r => r.RemoteAddress)
                .Concat(_log.Links.Where(l => l.Name.Length == 0).Select(l => l.Address))
                .Distinct().ToList();
            foreach (string address in addresses)
            {
                if (_hostNames.TryGetValue(address, out string? known)) ShowHost(address, known);
                else if (_asking.Add(address)) _ = ResolveAsync(address, token);
            }
        }

        /// <summary>Puts a looked-up name on the live rows and on the history lines of that address.</summary>
        private void ShowHost(string address, string host)
        {
            foreach (var row in _rows.Where(r => r.RemoteAddress == address)) row.Host = host;
            if (host.Length == 0) return;
            var unnamed = _log.Links.Where(l => l.Address == address && l.Name.Length == 0).ToList();
            if (unnamed.Count == 0) return;
            _log.ApplyNames(new Dictionary<string, string> { [address] = host });
            _linksView.Refresh();
        }

        private async Task ResolveAsync(string address, CancellationToken token)
        {
            try
            {
                string host = await _manager.LookUpHostAsync(address, token);
                _hostNames[address] = host;
                ShowHost(address, host);
            }
            catch (OperationCanceledException)
            {
                // the page was hidden or the option turned off: nothing to show
            }
            finally
            {
                _asking.Remove(address);
            }
        }

        // =================================================================
        //  Options
        // =================================================================

        private void Scope_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || sender is not RadioButton { Tag: string tag }) return;
            _settings.Scope = Enum.Parse<ConnectionScope>(tag);
            Save();
            Refilter();
        }

        private void ChkHideListening_Click(object sender, RoutedEventArgs e)
        {
            _settings.HideListening = ChkHideListening.IsChecked == true;
            Save();
            Refilter();
        }

        private void CmbRefresh_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_viewConstructed || CmbRefresh.SelectedItem is not ComboBoxItem { Tag: int seconds }) return;
            _settings.RefreshSeconds = seconds;
            Save();
            if (!IsVisible) return;   // the next time the page shows, StartReading uses the new interval
            if (seconds > 0) _manager.Start(seconds);
            else _manager.Stop();   // paused: keep what is on screen
        }

        private void ChkLookUp_Click(object sender, RoutedEventArgs e)
        {
            _settings.LookUpNames = ChkLookUp.IsChecked == true;
            Save();
            if (_settings.LookUpNames)
            {
                _lookups ??= new CancellationTokenSource();
                LookUpHosts();
            }
            else
            {
                _lookups?.Cancel();
                _lookups = null;
                _asking.Clear();
            }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_viewConstructed) Refilter();
        }

        private void Refilter()
        {
            _view.Refresh();
            UpdateEmpty();
        }

        private void Save() => ConnectionsManager.SaveSettings(_settings);

        // =================================================================
        //  Rows: copy, export
        // =================================================================

        /// <summary>A right-click selects the row under the pointer, like in Explorer.</summary>
        private void GridConnections_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not DataGridRow) element = VisualTreeHelper.GetParent(element);
            if (element is not DataGridRow row || row.IsSelected) return;
            GridConnections.SelectedItems.Clear();
            row.IsSelected = true;
        }

        private void MenuCopy_Click(object sender, RoutedEventArgs e)
        {
            var addresses = GridConnections.SelectedItems.OfType<ConnectionRow>()
                .Select(r => r.RemoteAddress).Where(a => a != "*").Distinct().ToList();
            if (addresses.Count == 0) return;
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, addresses));
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // another program is using the clipboard; nothing was copied
            }
        }

        /// <summary>Right-click > show only the program of this row (types its name into the search box).</summary>
        private void MenuOnlyApp_Click(object sender, RoutedEventArgs e)
        {
            if (GridConnections.SelectedItem is ConnectionRow row) TxtSearch.Text = row.Title;
        }

        private void MenuOnlyRemote_Click(object sender, RoutedEventArgs e)
        {
            if (GridConnections.SelectedItem is ConnectionRow { RemoteAddress: not "*" } row) TxtSearch.Text = row.RemoteAddress;
        }

        /// <summary>Right-click > close the selected connection (IPv4 TCP, administrator only). Asks first.</summary>
        private void MenuClose_Click(object sender, RoutedEventArgs e)
        {
            if (GridConnections.SelectedItem is not ConnectionRow row) return;
            var c = row.Info;
            string title = T("Str_Tool_network-connections_Name", "Network Connections");
            string target = $"{c.App.Title} (PID {c.Pid})  {c.LocalAddress}:{c.LocalPort} -> {c.RemoteAddress}:{c.RemotePort}";
            if (AppModal.Show(Window.GetWindow(this), string.Format(T("Str_Connections_CloseAsk", "Close this connection?\n\n{0}\n\nThe program may open a new one."), target),
                    title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            var result = TcpUdpTable.CloseConnection(c.LocalAddress, c.LocalPort, c.RemoteAddress, c.RemotePort);
            string message = result switch
            {
                TcpUdpTable.CloseResult.Closed => T("Str_Connections_CloseDone", "The connection was closed."),
                TcpUdpTable.CloseResult.NeedsAdministrator => T("Str_Connections_CloseAdmin", "Closing a connection needs administrator rights. Start Smart Tools as administrator and try again."),
                TcpUdpTable.CloseResult.NotSupported => T("Str_Connections_CloseUnsupported", "Only IPv4 TCP connections can be closed."),
                _ => T("Str_Connections_CloseFailed", "Windows could not close the connection (it may already be gone)."),
            };
            AppModal.Show(Window.GetWindow(this), message, title, MessageBoxButton.OK,
                result == TcpUdpTable.CloseResult.Closed ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            var rows = _view.Cast<ConnectionRow>().ToList();
            string kind = (sender as System.Windows.Controls.MenuItem)?.Tag as string ?? "csv";
            var dialog = new SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv|PDF (*.pdf)|*.pdf|HTML (*.html)|*.html|Text (*.txt)|*.txt",
                FilterIndex = Math.Max(1, Array.IndexOf(new[] { "csv", "pdf", "html", "txt" }, kind) + 1),
                FileName = "connections-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture),
                AddExtension = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            string title = T("Str_Tool_network-connections_Name", "Network Connections");
            try
            {
                switch (Path.GetExtension(dialog.FileName).ToLowerInvariant())
                {
                    case ".pdf": AtomicFile.WriteAllBytes(dialog.FileName, ConnectionsExport.ToPdf(rows, title)); break;
                    case ".html": AtomicFile.WriteAllText(dialog.FileName, ConnectionsExport.ToHtml(rows, title), new UTF8Encoding(false)); break;
                    case ".txt": AtomicFile.WriteAllText(dialog.FileName, ConnectionsExport.ToText(rows), new UTF8Encoding(true)); break;
                    default: AtomicFile.WriteAllText(dialog.FileName, ConnectionsManager.ToCsv(rows), new UTF8Encoding(true)); break;
                }
                SavedFileDialog.Show(title, dialog.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppModal.Show(Window.GetWindow(this), ex.Message, T("Str_Connections_Export", "Export"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
