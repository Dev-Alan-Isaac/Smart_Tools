using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using MenuItem = System.Windows.Controls.MenuItem;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Installed Apps - UI only. Reading, uninstalling and leftovers are in <see cref="InstalledAppsManager"/>.
    /// </summary>
    public partial class InstalledAppsView : UserControl
    {
        private static string DialogTitle => Loc.T("Str_Tool_installed-apps_Name", "Installed Apps");

        private readonly ObservableCollection<InstalledApp> _shown = new();
        private readonly InstalledAppsSettings _settings = InstalledAppsManager.LoadSettings();
        private readonly CancellationTokenSource _life = new();
        private CancellationTokenSource? _measure;
        private List<InstalledApp> _all = new();
        private readonly bool _viewConstructed;
        private bool _loadedOnce, _scanning;

        public InstalledAppsView()
        {
            InitializeComponent();
            GridApps.ItemsSource = _shown;
            ChkPrograms.IsChecked = _settings.ShowPrograms;
            ChkStore.IsChecked = _settings.ShowStoreApps;
            ChkSystem.IsChecked = _settings.ShowSystemParts;
            ChkLeftovers.IsChecked = _settings.LookForLeftovers;
            _viewConstructed = true;
        }

        /// <summary>Called from MainWindow when the app closes: stop measuring and stop waiting for uninstallers.</summary>
        public void CancelActiveRun()
        {
            _measure?.Cancel();
            _life.Cancel();
        }

        private async void View_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            await ScanAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await ScanAsync();

        // =================================================================
        //  List
        // =================================================================

        private async Task ScanAsync()
        {
            if (_scanning) return;
            _scanning = true;
            BtnRefresh.IsEnabled = false;
            SetStatus(Loc.T("Str_InstalledApps_Reading", "Reading the list..."), "TextSecondary");
            _measure?.Cancel();
            try
            {
                var fresh = await Task.Run(InstalledAppsManager.Scan);
                // Keep a running uninstall's row object, so its "Uninstalling..." state stays on screen.
                var busy = _all.Where(a => a.IsBusy).ToList();
                foreach (var app in fresh) app.SourceText = SourceName(app);
                _all = fresh.Select(f => busy.FirstOrDefault(b => b.Kind == f.Kind && b.Key == f.Key) ?? f).ToList();
                Refresh();
                SetStatus(null, "TextSecondary");
                StartMeasuring();
            }
            catch (Exception ex)
            {
                Log.Info($"Installed Apps: scan failed: {ex.Message}");
                SetStatus(Loc.T("Str_InstalledApps_ReadFailed", "Couldn't read the list of installed apps."), "StatusErrorFg");
            }
            finally
            {
                BtnRefresh.IsEnabled = true;
                _scanning = false;
            }
        }

        private static string SourceName(InstalledApp app) => app.Kind == InstalledAppKind.StoreApp
            ? Loc.T("Str_InstalledApps_SourceStore", "Store app")
            : app.Scope switch
            {
                InstalledAppScope.CurrentUser => Loc.T("Str_InstalledApps_SourceUser", "Only you"),
                InstalledAppScope.AllUsers32 => Loc.T("Str_InstalledApps_SourceAll32", "All users (32-bit)"),
                _ => Loc.T("Str_InstalledApps_SourceAll", "All users"),
            };

        private IEnumerable<InstalledApp> Visible()
        {
            bool programs = ChkPrograms.IsChecked == true, store = ChkStore.IsChecked == true, system = ChkSystem.IsChecked == true;
            string query = TxtSearch.Text.Trim();
            return _all.Where(a =>
                (a.Kind == InstalledAppKind.Program ? programs : store) &&
                (system || !a.IsSystemPart) &&
                InstalledAppsMath.Matches(query, a.Name, a.Publisher, a.Version));
        }

        private void Refresh()
        {
            var selected = GridApps.SelectedItem;
            _shown.Clear();
            foreach (var app in Visible()) _shown.Add(app);
            if (selected != null && _shown.Contains(selected)) GridApps.SelectedItem = selected;
            UpdateTotals();

            PanelEmpty.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool any = _all.Count > 0;
            TxtEmptyTitle.Text = any ? Loc.T("Str_InstalledApps_NoMatches", "Nothing matches") : Loc.T("Str_InstalledApps_EmptyTitle", "No apps found");
            TxtEmptyHint.Text = any
                ? Loc.T("Str_InstalledApps_NoMatchesHint", "Try another search, or tick more kinds of apps on the right.")
                : Loc.T("Str_InstalledApps_EmptyHint", "Windows did not list any installed apps. Press Refresh to try again.");
        }

        private void UpdateTotals()
        {
            long bytes = _shown.Sum(a => a.SizeBytes ?? 0);
            TxtCount.Text = Loc.N(_shown.Count, "Str_InstalledApps_CountOne", "{0} app", "Str_InstalledApps_CountMany", "{0} apps", _shown.Count);
            TxtTotalSize.Text = ByteFormat.Format(bytes);
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_viewConstructed) Refresh();
        }

        private void Filter_Click(object sender, RoutedEventArgs e)
        {
            _settings.ShowPrograms = ChkPrograms.IsChecked == true;
            _settings.ShowStoreApps = ChkStore.IsChecked == true;
            _settings.ShowSystemParts = ChkSystem.IsChecked == true;
            InstalledAppsManager.SaveSettings(_settings);
            Refresh();
        }

        private void ChkLeftovers_Click(object sender, RoutedEventArgs e)
        {
            _settings.LookForLeftovers = ChkLeftovers.IsChecked == true;
            InstalledAppsManager.SaveSettings(_settings);
        }

        /// <summary>Programs that did not record a size get measured from their install folder, a few at a time, in the background.</summary>
        private void StartMeasuring()
        {
            _measure?.Cancel();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
            _measure = cts;
            var todo = _all.Where(a => a.Kind == InstalledAppKind.Program && a.SizeBytes == null && a.InstallLocation.Length > 0).ToList();
            if (todo.Count == 0) return;

            _ = Task.Run(() =>
            {
                Parallel.ForEach(todo, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cts.Token }, app =>
                {
                    if (InstalledAppsManager.UsableFolder(app.InstallLocation) is not { } folder) return;
                    long size = InstalledAppsManager.FolderSize(folder, cts.Token);
                    if (cts.IsCancellationRequested || size <= 0) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        app.SizeBytes = size;
                        app.SizeMeasured = true;
                        UpdateTotals();
                    });
                });
            }, cts.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        }

        // =================================================================
        //  Row actions
        // =================================================================

        private InstalledApp? Picked => GridApps.SelectedItem as InstalledApp;

        private static InstalledApp? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as InstalledApp;

        private void GridApps_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Right-click picks the row under the mouse first, so the menu acts on it.
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not DataGridRow) element = VisualTreeHelper.GetParent(element);
            if (element is DataGridRow row) GridApps.SelectedItem = row.Item;
        }

        private void RowMenu_Opened(object sender, RoutedEventArgs e)
        {
            var app = Picked;
            foreach (var item in RowMenu.Items.OfType<MenuItem>()) item.IsEnabled = app != null;
            if (app == null) return;
            MiUninstall.IsEnabled = app.CanUninstall && !app.IsBusy;
            MiLeftovers.IsEnabled = app.Kind == InstalledAppKind.Program && !app.IsBusy;
            MiOpenFolder.IsEnabled = InstalledAppsManager.UsableFolder(app.InstallLocation) != null;
            MiWebsite.IsEnabled = app.Website.Length > 0;
            MiMeasure.IsEnabled = InstalledAppsManager.UsableFolder(app.InstallLocation) != null;
            MiCopyCommand.IsEnabled = app.UninstallCommand.Length > 0;
        }

        private void GridApps_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) != null && Picked is { } app) OpenFolder(app);
        }

        private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            for (var p = child; p != null; p = VisualTreeHelper.GetParent(p)) if (p is T found) return found;
            return null;
        }

        private void BtnRowFolder_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is { } app) OpenFolder(app);
        }

        private async void BtnRowUninstall_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is { } app) await UninstallAsync(app);
        }

        private async void MiUninstall_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } app) await UninstallAsync(app);
        }

        private async void MiLeftovers_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } app) await OfferLeftoversAsync(app, afterUninstall: false);
        }

        private void MiOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } app) OpenFolder(app);
        }

        private void MiWebsite_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { Website.Length: > 0 } app) ShellOpen.OpenUrl(app.Website);
        }

        private async void MiMeasure_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is not { } app || InstalledAppsManager.UsableFolder(app.InstallLocation) is not { } folder) return;
            app.State = Loc.T("Str_InstalledApps_Measuring", "Measuring the folder...");
            long size = await Task.Run(() => InstalledAppsManager.FolderSize(folder, _life.Token));
            app.State = "";
            app.SizeBytes = size;
            app.SizeMeasured = true;
            UpdateTotals();
        }

        private void MiCopyName_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } app) CopyText(app.Name);
        }

        private void MiCopyCommand_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { UninstallCommand.Length: > 0 } app) CopyText(app.UninstallCommand);
        }

        private void CopyText(string text)
        {
            if (JsonSettings.TryCopy(text)) SetStatus(Loc.T("Str_InstalledApps_Copied", "Copied."), "TextSecondary");
        }

        private void OpenFolder(InstalledApp app)
        {
            if (InstalledAppsManager.UsableFolder(app.InstallLocation) is { } folder) ShellOpen.OpenFolder(folder);
            else SetStatus(string.Format(Loc.T("Str_InstalledApps_NoFolder", "{0} did not say where it is installed."), app.Name), "TextSecondary");
        }

        private void BtnWindowsApps_Click(object sender, RoutedEventArgs e) => InstalledAppsManager.OpenWindowsAppsSettings();

        // =================================================================
        //  Uninstall
        // =================================================================

        private async Task UninstallAsync(InstalledApp app)
        {
            if (app.IsBusy || !app.CanUninstall) return;
            string question = app.Kind == InstalledAppKind.StoreApp
                ? string.Format(Loc.T("Str_InstalledApps_ConfirmStore", "Remove \"{0}\"? Windows removes the app and its data for your account."), app.Name)
                : string.Format(Loc.T("Str_InstalledApps_ConfirmProgram", "Uninstall \"{0}\"? Its own uninstaller opens; follow its steps. Smart Tools waits until it is done."), app.Name);
            if (AppModal.Show(question, DialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            // Keep the full list from before, so leftovers are never a folder another app still uses.
            var snapshot = _all.ToList();
            app.IsBusy = true;
            app.State = Loc.T("Str_InstalledApps_Starting", "Starting the uninstaller...");
            try
            {
                var result = await InstalledAppsManager.UninstallAsync(app,
                    () => Dispatcher.BeginInvoke(() => app.State = Loc.T("Str_InstalledApps_Waiting", "Uninstalling... finish the steps in its window")),
                    _life.Token);
                if (_life.IsCancellationRequested) return;
                app.State = "";

                switch (result.Outcome)
                {
                    case UninstallOutcome.Removed:
                        SetStatus(string.Format(Loc.T("Str_InstalledApps_Removed", "{0} was uninstalled."), app.Name), "StatusSuccessFg");
                        _all.Remove(app);
                        _shown.Remove(app);
                        UpdateTotals();
                        if (_settings.LookForLeftovers) await OfferLeftoversAsync(app, afterUninstall: true, snapshot);
                        break;
                    case UninstallOutcome.StillThere:
                        SetStatus(string.Format(Loc.T("Str_InstalledApps_StillThere", "{0} is still installed. The uninstaller may have been cancelled, or it needs a restart."), app.Name), "StatusWarningFg");
                        break;
                    case UninstallOutcome.Declined:
                        SetStatus(Loc.T("Str_InstalledApps_Declined", "Nothing was changed: administrator rights were not given."), "TextSecondary");
                        break;
                    case UninstallOutcome.StoppedWaiting:
                        break;
                    default:
                        AppModal.Show(string.Format(Loc.T("Str_InstalledApps_Failed", "Couldn't uninstall {0} from here.\n\n{1}\n\nTry Windows' own Settings > Apps."), app.Name, result.Detail), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                        break;
                }
            }
            finally
            {
                app.IsBusy = false;
            }
        }

        // =================================================================
        //  Leftovers
        // =================================================================

        private async Task OfferLeftoversAsync(InstalledApp app, bool afterUninstall, List<InstalledApp>? snapshot = null)
        {
            if (app.Kind != InstalledAppKind.Program) return;
            var others = (snapshot ?? _all).Where(a => a != app).ToList();
            app.State = Loc.T("Str_InstalledApps_LookingForLeftovers", "Looking for leftover folders...");
            List<LeftoverFolder> found;
            try { found = await Task.Run(() => InstalledAppsManager.FindLeftovers(app, others, _life.Token)); }
            finally { app.State = ""; }
            if (_life.IsCancellationRequested) return;

            // While the program is still installed, the folders it runs from are in use: never offer them (or a folder holding them).
            if (!afterUninstall && InstalledAppsManager.StillInstalled(app))
            {
                var own = InstalledAppsManager.OwnFolders(app).ToList();
                found.RemoveAll(f => own.Any(o => o.Equals(f.Path, StringComparison.OrdinalIgnoreCase) ||
                                                  o.StartsWith(f.Path + "\\", StringComparison.OrdinalIgnoreCase) ||
                                                  f.Path.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase)));
            }

            if (found.Count == 0)
            {
                SetStatus(string.Format(Loc.T("Str_InstalledApps_NoLeftovers", "No leftover folders of {0} were found."), app.Name), "TextSecondary");
                return;
            }

            var picked = AskLeftovers(app, found, stillInstalled: !afterUninstall && InstalledAppsManager.StillInstalled(app));
            if (picked.Count == 0) return;
            var (moved, failed) = await Task.Run(() => InstalledAppsManager.RecycleFolders(picked));
            if (failed.Count == 0)
                SetStatus(Loc.N(moved, "Str_InstalledApps_RecycledOne", "{0} folder went to the Recycle Bin.", "Str_InstalledApps_RecycledMany", "{0} folders went to the Recycle Bin.", moved), "StatusSuccessFg");
            else
                AppModal.Show(Loc.T("Str_InstalledApps_RecycleFailed", "Some folders could not be moved (in use or protected):") + "\n\n" + string.Join("\n", failed), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>The list of found folders with a tick each; returns the ticked paths (empty = keep everything).</summary>
        private List<string> AskLeftovers(InstalledApp app, List<LeftoverFolder> found, bool stillInstalled)
        {
            var result = new List<string>();
            bool shown = AppModal.Present(Window.GetWindow(this), close =>
            {
                var stack = new StackPanel();
                stack.Children.Add(AppModal.Heading(string.Format(Loc.T("Str_InstalledApps_LeftoversTitle", "Leftovers of {0}"), app.Name)));
                var intro = new TextBlock
                {
                    Text = stillInstalled
                        ? Loc.T("Str_InstalledApps_LeftoversIntroInstalled", "These folders have the app's name. It is still installed, so it may need them: only remove what you are sure about. They go to the Recycle Bin.")
                        : Loc.T("Str_InstalledApps_LeftoversIntro", "The app is gone, but these folders with its name are still there. Ticked ones go to the Recycle Bin, so you can get them back."),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 0, 10),
                };
                intro.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                stack.Children.Add(intro);

                var list = new StackPanel();
                foreach (var folder in found)
                {
                    folder.IsChecked = !stillInstalled;
                    var box = new CheckBox { Margin = new Thickness(0, 0, 0, 8), IsChecked = folder.IsChecked, ToolTip = folder.Path };
                    box.Click += (_, _) => folder.IsChecked = box.IsChecked == true;
                    var text = new StackPanel();
                    var path = new TextBlock { Text = folder.Path, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
                    path.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                    var size = new TextBlock { Text = folder.SizeText, FontSize = 11 };
                    size.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    text.Children.Add(path);
                    text.Children.Add(size);
                    box.Content = text;
                    list.Children.Add(box);
                }
                stack.Children.Add(new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

                var keep = AppModal.MakeButton(Loc.T("Str_InstalledApps_KeepAll", "Keep all"), primary: false);
                keep.Click += (_, _) => close();
                var recycle = AppModal.MakeButton(Loc.T("Str_InstalledApps_RecycleTicked", "Move ticked to Recycle Bin"), primary: true, PackIconKind.DeleteOutline);
                recycle.Click += (_, _) =>
                {
                    result.AddRange(found.Where(f => f.IsChecked).Select(f => f.Path));
                    close();
                };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
                buttons.Children.Add(keep);
                buttons.Children.Add(recycle);
                stack.Children.Add(buttons);
                AppModal.CancelOnEscape(stack, close);
                return (stack, keep);
            }, 480, 680);

            if (!shown)
            {
                // No window to host the list: ask once for all of them.
                string all = string.Join("\n", found.Select(f => $"{f.Path} ({f.SizeText})"));
                if (AppModal.Show(Loc.T("Str_InstalledApps_LeftoversAskAll", "Move these folders to the Recycle Bin?") + "\n\n" + all, DialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    result.AddRange(found.Select(f => f.Path));
            }
            return result;
        }

        // =================================================================
        //  Export
        // =================================================================

        private void ExportCsv_Click(object sender, RoutedEventArgs e) => Export(csv: true);

        private void ExportTxt_Click(object sender, RoutedEventArgs e) => Export(csv: false);

        private void Export(bool csv)
        {
            var dialog = new SaveFileDialog
            {
                Title = DialogTitle,
                FileName = $"installed-apps-{DateTime.Now:yyyy-MM-dd}" + (csv ? ".csv" : ".txt"),
                Filter = csv ? "CSV (*.csv)|*.csv" : "Text (*.txt)|*.txt",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            var sb = new StringBuilder();
            if (csv)
            {
                sb.AppendLine(string.Join(",", new[] { "Name", "Publisher", "Version", "Installed", "SizeBytes", "Kind", "InstallLocation" }));
                foreach (var a in _shown)
                    sb.AppendLine(string.Join(",", new[] { a.Name, a.Publisher, a.Version, a.InstallDate?.ToString("yyyy-MM-dd") ?? "", a.SizeBytes?.ToString() ?? "", a.SourceText, a.InstallLocation }.Select(Csv)));
            }
            else
            {
                foreach (var a in _shown)
                    sb.AppendLine($"{a.Name}\t{a.Version}\t{a.Publisher}\t{a.DateText}\t{a.SizeText}\t{a.SourceText}");
            }

            string path = SafeFileOps.UniquePath(dialog.FileName);
            try
            {
                AtomicFile.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
                SavedFileDialog.Show(DialogTitle, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppModal.Show(string.Format(Loc.T("Str_InstalledApps_SaveFailed", "Couldn't save the file: {0}"), ex.Message), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string Csv(string value) =>
            value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

        private void SetStatus(string? text, string colorKey)
        {
            TxtStatus.Text = text ?? "";
            TxtStatus.ToolTip = text;
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            TxtStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
