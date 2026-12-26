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
using RadioButton = System.Windows.Controls.RadioButton;
using MenuItem = System.Windows.Controls.MenuItem;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Drivers - UI only. Reading and backup are in <see cref="DriversManager"/>.</summary>
    public partial class DriversView : UserControl
    {
        private static string DialogTitle => Loc.T("Str_Tool_drivers_Name", "Drivers");

        private readonly ObservableCollection<DriverInfo> _shown = new();
        private readonly DriversSettings _settings = DriversManager.LoadSettings();
        private readonly CancellationTokenSource _life = new();
        private List<DriverInfo> _all = new();
        private readonly bool _viewConstructed;
        private bool _loadedOnce, _scanning, _backingUp, _fillingClasses;

        public DriversView()
        {
            InitializeComponent();
            GridDrivers.ItemsSource = _shown;
            (_settings.Show switch
            {
                DriversShow.All => RbAll,
                DriversShow.Problems => RbProblems,
                _ => RbThirdParty,
            }).IsChecked = true;
            ChkHideAbsent.IsChecked = _settings.HideNotConnected;
            _viewConstructed = true;
        }

        /// <summary>Called from MainWindow when the app closes: a running backup is stopped (its folder removed).</summary>
        public void CancelActiveRun() => _life.Cancel();

        private async void View_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            await ScanAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await ScanAsync();

        private void BtnDeviceManager_Click(object sender, RoutedEventArgs e) => DriversManager.OpenDeviceManager();

        // =================================================================
        //  List
        // =================================================================

        private async Task ScanAsync()
        {
            if (_scanning) return;
            _scanning = true;
            BtnRefresh.IsEnabled = false;
            SetStatus(Loc.T("Str_Drivers_Reading", "Reading drivers..."), "TextSecondary");
            try
            {
                var list = await Task.Run(DriversManager.Scan);
                var today = DateTime.Today;
                foreach (var d in list) Describe(d, today);
                _all = list;
                FillClasses();
                Refresh();
                SetStatus(null, "TextSecondary");
            }
            catch (Exception ex)
            {
                Log.Info($"Drivers: scan failed: {ex.Message}");
                SetStatus(Loc.T("Str_Drivers_ReadFailed", "Couldn't read the drivers. Windows Management (WMI) did not answer."), "StatusErrorFg");
            }
            finally
            {
                BtnRefresh.IsEnabled = true;
                _scanning = false;
            }
        }

        private static void Describe(DriverInfo d, DateTime today)
        {
            d.ClassText = d.DeviceClass.Length > 0 ? d.DeviceClass : Loc.T("Str_Drivers_NoClass", "Other devices");
            var (key, fallback) = DriversMath.ProblemText(d.ProblemCode);
            d.StateText = Loc.F(key, fallback, d.ProblemCode);
            d.StateTone = d.ProblemCode == 0 ? "ok" : d.HasFault ? "bad" : "off";
            d.SignedTone = d.InfName.Length == 0 && d.Provider.Length == 0 ? "none" : d.IsSigned ? "ok" : "warn";
            d.SignedText = d.InfName.Length == 0 && d.Provider.Length == 0
                ? ""
                : d.IsSigned ? Loc.T("Str_Drivers_Signed", "Signed") : Loc.T("Str_Drivers_NotSigned", "Not signed");
            d.AgeText = DriversMath.AgeYears(d.Date, today) switch
            {
                null => "",
                0 => Loc.T("Str_Drivers_AgeNew", "under a year"),
                int y => Loc.N(y, "Str_Drivers_AgeOne", "{0} year old", "Str_Drivers_AgeMany", "{0} years old", y),
            };
        }

        private void FillClasses()
        {
            _fillingClasses = true;
            string? was = ComboClass.SelectedItem as string;
            string all = Loc.T("Str_Drivers_AllClasses", "All kinds");
            var classes = _all.Select(d => d.ClassText).Distinct(StringComparer.CurrentCultureIgnoreCase)
                              .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
            ComboClass.Items.Clear();
            ComboClass.Items.Add(all);
            foreach (string c in classes) ComboClass.Items.Add(c);
            ComboClass.SelectedItem = was != null && classes.Contains(was) ? was : all;
            _fillingClasses = false;
        }

        private DriversShow CurrentShow =>
            RbAll.IsChecked == true ? DriversShow.All : RbProblems.IsChecked == true ? DriversShow.Problems : DriversShow.ThirdParty;

        private void Refresh()
        {
            var show = CurrentShow;
            bool hideAbsent = ChkHideAbsent.IsChecked == true;
            string? cls = ComboClass.SelectedIndex > 0 ? ComboClass.SelectedItem as string : null;
            string query = TxtSearch.Text.Trim();

            _shown.Clear();
            foreach (var d in _all)
            {
                if (show == DriversShow.ThirdParty && (d.IsFromWindows || d.Provider.Length == 0) && !d.HasFault) continue;
                if (show == DriversShow.Problems && !d.HasFault) continue;
                if (hideAbsent && d.ProblemCode == 45) continue;
                if (cls != null && !d.ClassText.Equals(cls, StringComparison.CurrentCultureIgnoreCase)) continue;
                if (!InstalledAppsMath.Matches(query, d.DeviceName, d.Provider, d.Manufacturer, d.Version, d.ClassText, d.InfName, d.HardwareId)) continue;
                _shown.Add(d);
            }

            TxtCount.Text = Loc.N(_shown.Count, "Str_Drivers_CountOne", "{0} driver", "Str_Drivers_CountMany", "{0} drivers", _shown.Count);
            int problems = _all.Count(d => d.HasFault);
            PillProblems.Visibility = problems > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtProblems.Text = Loc.N(problems, "Str_Drivers_ProblemsOne", "{0} with a problem", "Str_Drivers_ProblemsMany", "{0} with problems", problems);
            int unsigned = _all.Count(d => !d.IsSigned && d.InfName.Length > 0);
            PillUnsigned.Visibility = unsigned > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtUnsigned.Text = Loc.N(unsigned, "Str_Drivers_UnsignedOne", "{0} not signed", "Str_Drivers_UnsignedMany", "{0} not signed", unsigned);

            PanelEmpty.Visibility = _shown.Count == 0 && !_scanning ? Visibility.Visible : Visibility.Collapsed;
            bool none = show == DriversShow.Problems && query.Length == 0 && cls == null;
            TxtEmptyTitle.Text = none ? Loc.T("Str_Drivers_NoProblemsTitle", "No problems found") : Loc.T("Str_Drivers_NoMatches", "Nothing matches");
            TxtEmptyHint.Text = none
                ? Loc.T("Str_Drivers_NoProblemsHint", "Every device reports that it works.")
                : Loc.T("Str_Drivers_NoMatchesHint", "Try another search, or show all drivers on the right.");
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_viewConstructed) Refresh();
        }

        private void Show_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || sender is not RadioButton { IsChecked: true }) return;
            _settings.Show = CurrentShow;
            DriversManager.SaveSettings(_settings);
            Refresh();
        }

        private void ComboClass_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_viewConstructed && !_fillingClasses) Refresh();
        }

        private void ChkHideAbsent_Click(object sender, RoutedEventArgs e)
        {
            _settings.HideNotConnected = ChkHideAbsent.IsChecked == true;
            DriversManager.SaveSettings(_settings);
            Refresh();
        }

        // =================================================================
        //  Row actions
        // =================================================================

        private DriverInfo? Picked => GridDrivers.SelectedItem as DriverInfo;

        private void GridDrivers_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not DataGridRow) element = VisualTreeHelper.GetParent(element);
            if (element is DataGridRow row) GridDrivers.SelectedItem = row.Item;
        }

        private void GridDrivers_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not DataGridRow) element = VisualTreeHelper.GetParent(element);
            if (element is DataGridRow && Picked is { } d) DriversManager.OpenDeviceProperties(d.DeviceId);
        }

        private void RowMenu_Opened(object sender, RoutedEventArgs e)
        {
            var d = Picked;
            foreach (var item in RowMenu.Items.OfType<MenuItem>()) item.IsEnabled = d != null;
            if (d == null) return;
            MiProperties.IsEnabled = d.DeviceId.Length > 0;
            MiShowInf.IsEnabled = DriversManager.InfPath(d.InfName) != null;
            MiBackupOne.IsEnabled = d.IsOem && !_backingUp;
            MiCopyId.IsEnabled = d.HardwareId.Length > 0 || d.DeviceId.Length > 0;
        }

        private void MiProperties_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } d) DriversManager.OpenDeviceProperties(d.DeviceId);
        }

        private void MiShowInf_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } d && DriversManager.InfPath(d.InfName) is { } path) ShellOpen.Reveal(path);
        }

        private async void MiBackupOne_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { IsOem: true } d) await BackupAsync(d.InfName, d.DeviceName);
        }

        private void MiCopyId_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } d) CopyText(d.HardwareId.Length > 0 ? d.HardwareId : d.DeviceId);
        }

        private void MiCopyDetails_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is { } d) CopyText(Details(d));
        }

        private static string Details(DriverInfo d) => string.Join(Environment.NewLine, new[]
        {
            d.DeviceName,
            $"{Loc.T("Str_Drivers_ColProvider", "Provider")}: {d.Provider}",
            $"{Loc.T("Str_Drivers_ColVersion", "Version")}: {d.Version}",
            $"{Loc.T("Str_Drivers_ColDate", "Date")}: {d.DateText}",
            $"{Loc.T("Str_Drivers_ColSigned", "Signed")}: {d.SignedText} {d.Signer}".TrimEnd(),
            $"{Loc.T("Str_Drivers_ColState", "State")}: {d.StateText}",
            $"INF: {d.InfName}",
            $"ID: {d.HardwareId}",
        });

        private void CopyText(string text)
        {
            if (JsonSettings.TryCopy(text)) SetStatus(Loc.T("Str_Drivers_Copied", "Copied."), "TextSecondary");
        }

        // =================================================================
        //  Backup
        // =================================================================

        private async void BtnBackup_Click(object sender, RoutedEventArgs e) => await BackupAsync("*", null);

        private async Task BackupAsync(string infName, string? deviceName)
        {
            if (_backingUp) return;
            if (!HardwareSensorsManager.IsAdministrator())
            {
                ElevationBanner.ShowIfNotElevated();
                SetStatus(Loc.T("Str_Drivers_NeedsAdmin", "Backing up drivers needs administrator rights."), "StatusWarningFg");
                return;
            }

            var dialog = new OpenFolderDialog { Title = Loc.T("Str_Drivers_PickFolder", "Choose where the backup folder goes") };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            _backingUp = true;
            BtnBackup.IsEnabled = false;
            SetStatus(deviceName == null
                ? Loc.T("Str_Drivers_BackingUpAll", "Copying the third-party drivers...")
                : Loc.F("Str_Drivers_BackingUpOne", "Copying the driver of {0}...", deviceName), "TextSecondary");
            try
            {
                DriverBackupResult result;
                using (Log.Activity("drivers-backup"))
                    result = await DriversManager.BackupAsync(dialog.FolderName, infName, _life.Token);
                switch (result.Outcome)
                {
                    case DriverBackupOutcome.Done:
                        SetStatus(Loc.N(result.Packages, "Str_Drivers_BackedUpOne", "{0} driver package copied.", "Str_Drivers_BackedUpMany", "{0} driver packages copied.", result.Packages), "StatusSuccessFg");
                        ShellOpen.OpenFolder(result.Folder);
                        break;
                    case DriverBackupOutcome.NeedsAdministrator:
                        ElevationBanner.ShowIfNotElevated();
                        break;
                    default:
                        SetStatus(Loc.T("Str_Drivers_BackupFailed", "The backup did not work."), "StatusErrorFg");
                        AppModal.Show(Loc.T("Str_Drivers_BackupFailed", "The backup did not work.") + "\n\n" + result.Detail, DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                // The app is closing; the half-made folder was removed.
            }
            finally
            {
                _backingUp = false;
                BtnBackup.IsEnabled = true;
            }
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
                FileName = $"drivers-{DateTime.Now:yyyy-MM-dd}" + (csv ? ".csv" : ".txt"),
                Filter = csv ? "CSV (*.csv)|*.csv" : "Text (*.txt)|*.txt",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            var sb = new StringBuilder();
            if (csv)
            {
                sb.AppendLine("Device,Class,Provider,Version,Date,Signed,Signer,State,INF,HardwareId");
                foreach (var d in _shown)
                    sb.AppendLine(string.Join(",", new[] { d.DeviceName, d.ClassText, d.Provider, d.Version, d.Date?.ToString("yyyy-MM-dd") ?? "", d.IsSigned ? "yes" : "no", d.Signer, d.StateText, d.InfName, d.HardwareId }.Select(Csv)));
            }
            else
            {
                foreach (var d in _shown)
                    sb.AppendLine($"{d.DeviceName}\t{d.ClassText}\t{d.Provider}\t{d.Version}\t{d.DateText}\t{d.SignedText}\t{d.StateText}");
            }

            string path = SafeFileOps.UniquePath(dialog.FileName);
            try
            {
                AtomicFile.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
                SavedFileDialog.Show(DialogTitle, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppModal.Show(Loc.F("Str_Drivers_SaveFailed", "Couldn't save the file: {0}", ex.Message), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Error);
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
