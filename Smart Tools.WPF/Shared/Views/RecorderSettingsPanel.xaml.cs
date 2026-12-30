using System.Globalization;
using System.Windows;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Settings page of one history recorder: record in the background (the same flag as the tool's own Start / Stop button)
    /// and warn when a program stays above a limit.
    /// </summary>
    public partial class RecorderSettingsPanel : UserControl
    {
        /// <summary>A setting was saved; the host shows its "Saved" pill.</summary>
        public event Action? SettingChanged;

        private UsageRecorder _recorder = null!;

        public RecorderSettingsPanel() => InitializeComponent();

        /// <summary>Says which recorder this page is for. Call once, before Load.</summary>
        public void Use(UsageRecorder recorder)
        {
            _recorder = recorder;
            RowRecord.SetResourceReference(SettingRow.HintProperty, recorder.SettingsNoteKey);
            TxtUnit.Text = recorder.AlertUnit;
            RowAlert.Visibility = RowLimit.Visibility = recorder.AlertUnit.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Called each time the page opens (the tool may have changed the flag meanwhile).</summary>
        public void Load()
        {
            var s = _recorder.LoadSettings();
            ChkRecord.IsChecked = s.Recording;
            ChkAlert.IsChecked = s.AlertOn;
            RowLimit.IsEnabled = s.AlertOn;
            ShowLimit(s);
            ShowStatus(null);
        }

        private void ShowLimit(UsageSettings s) =>
            TxtLimit.Text = (s.AlertLimit > 0 ? s.AlertLimit : _recorder.AlertDefaultLimit).ToString("0.##", CultureInfo.CurrentCulture);

        private void Record_Click(object sender, RoutedEventArgs e)
        {
            bool wanted = ChkRecord.IsChecked == true;
            var s = _recorder.LoadSettings();
            s.Recording = wanted;
            _recorder.SaveSettings(s);

            string? problem = null;
            if (wanted) problem = _recorder.Start();
            else if (_recorder.IsRunning) _recorder.Stop();
            ShowStatus(problem == UsageRecorder.NotAdministrator
                ? Loc.T("Str_Settings_UhNeedsAdmin", "Bandwidth per App needs administrator rights. It will start by itself the next time you run Smart Tools as administrator.")
                : problem != null ? Loc.F("Str_Bandwidth_StartFailed", "Couldn't start: {0}", problem) : null);
            SettingChanged?.Invoke();
        }

        private void Alert_Changed(object sender, RoutedEventArgs e)
        {
            var s = _recorder.LoadSettings();
            bool wasOn = s.AlertOn;
            double was = s.AlertLimit > 0 ? s.AlertLimit : _recorder.AlertDefaultLimit;
            s.AlertOn = ChkAlert.IsChecked == true;
            if (double.TryParse(TxtLimit.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && value > 0) s.AlertLimit = value;
            ShowLimit(s);   // a number that can't be read goes back to the last good one
            RowLimit.IsEnabled = s.AlertOn;
            double now = s.AlertLimit > 0 ? s.AlertLimit : _recorder.AlertDefaultLimit;
            if (wasOn == s.AlertOn && was == now) return;
            _recorder.SaveSettings(s);
            SettingChanged?.Invoke();
        }

        private void ShowStatus(string? text)
        {
            TxtStatus.Text = text ?? "";
            TxtStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
