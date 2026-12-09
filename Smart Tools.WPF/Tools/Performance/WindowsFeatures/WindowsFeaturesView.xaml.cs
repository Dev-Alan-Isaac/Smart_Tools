using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Windows Features - UI only. Listing/switching is in <see cref="WindowsFeaturesManager"/>, the rules in <see cref="WindowsFeatureRules"/>.</summary>
    public partial class WindowsFeaturesView : UserControl
    {
        private static string Title => Loc.T("Str_Tool_windows-features_Name", "Windows Features");
        private List<WindowsFeatureInfo> _all = new();
        private CancellationTokenSource? _cts;
        private bool _loaded, _busy;

        public WindowsFeaturesView() => InitializeComponent();

        public void CancelActiveRun() => _cts?.Cancel();

        private async void Root_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible || _loaded) return;
            _loaded = true;
            await LoadAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

        private async Task LoadAsync()
        {
            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            TxtStatus.Text = Loc.T("Str_Features_Reading", "Reading the features...");
            try
            {
                var list = await WindowsFeaturesManager.ReadAsync(cts.Token);
                if (cts.IsCancellationRequested) return;
                foreach (var f in list)
                {
                    int k = WindowsFeatureRules.KnownIndex(f.Name);
                    f.Description = k >= 0 ? Loc.T("Str_Features_D_" + k, "") : "";
                    f.StateText = f.InstallState switch
                    {
                        1 => Loc.T("Str_Features_On", "On"),
                        2 => Loc.T("Str_Features_Off", "Off"),
                        _ => Loc.T("Str_Features_NotHere", "Not available"),
                    };
                }
                _all = list;
                TxtStatus.Text = string.Empty;
                Apply();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { TxtStatus.Text = Loc.F("Str_Features_Failed", "Couldn't read the features: {0}", ex.Message); }
        }

        private void Tab_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) Apply(); }
        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) Apply(); }

        private void Apply()
        {
            IEnumerable<WindowsFeatureInfo> q = _all;
            if (TabOn.IsChecked == true) q = q.Where(f => f.IsOn);
            else if (TabOff.IsChecked == true) q = q.Where(f => !f.IsOn);
            string s = TxtSearch.Text.Trim();
            if (s.Length > 0)
                q = q.Where(f => f.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase) || f.Title.Contains(s, StringComparison.CurrentCultureIgnoreCase) || f.Description.Contains(s, StringComparison.CurrentCultureIgnoreCase));
            var shown = q.ToList();
            GridFeatures.ItemsSource = shown;
            TxtCount.Text = Loc.N(shown.Count, "Str_Features_CountOne", "{0} feature", "Str_Features_CountMany", "{0} features", shown.Count);
            TxtEmpty.Text = shown.Count == 0 ? Loc.T("Str_Features_Empty", "No features match.") : string.Empty;
        }

        private async void RowToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || ((FrameworkElement)sender).DataContext is not WindowsFeatureInfo f || !f.CanChange) return;
            bool enable = !f.IsOn;
            string why = f.Description.Length > 0 ? "\n\n" + f.Description : "";
            string ask = enable
                ? Loc.F("Str_Features_ConfirmOn", "Turn on \"{0}\"?{1}\n\nWindows may need to restart to finish.", f.Title, why)
                : Loc.F("Str_Features_ConfirmOff", "Turn off \"{0}\"?{1}\n\nPrograms that need it may stop working. Windows may need to restart to finish.", f.Title, why);
            if (AppModal.Show(ask, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            _busy = true;
            TxtStatus.Text = Loc.T("Str_Features_Working", "Working... this can take a minute.");
            try
            {
                var (ok, restart, message) = await WindowsFeaturesManager.SwitchAsync(f.Name, enable, CancellationToken.None);
                if (ok)
                {
                    await LoadAsync();
                    TxtStatus.Text = restart ? Loc.T("Str_Features_Restart", "Done. Restart Windows to finish the change.") : Loc.T("Str_Features_Done", "Done.");
                }
                else
                {
                    ElevationBanner.ShowIfNotElevated();
                    TxtStatus.Text = Loc.F("Str_Features_ChangeFailed", "Windows refused: {0}", message);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                TxtStatus.Text = Loc.F("Str_Features_ChangeFailed", "Windows refused: {0}", ex.Message);
            }
            finally { _busy = false; }
        }
    }
}
