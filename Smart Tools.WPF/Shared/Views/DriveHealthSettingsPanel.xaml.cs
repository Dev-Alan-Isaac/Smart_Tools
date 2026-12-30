using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Smart_Tools.WPF.Controllers;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Settings page of Drive Health: record the drives' health once a day, and at which hour.</summary>
    public partial class DriveHealthSettingsPanel : UserControl
    {
        /// <summary>A setting was saved; the host shows its "Saved" pill.</summary>
        public event Action? SettingChanged;

        private bool _loading;

        public DriveHealthSettingsPanel() => InitializeComponent();

        /// <summary>Called each time the page opens.</summary>
        public void Load()
        {
            _loading = true;
            var s = SmartHistorySchedule.Load();
            if (CmbDriveLogHour.Items.Count == 0)
                for (int h = 0; h < 24; h++)
                    CmbDriveLogHour.Items.Add(DateTime.Today.AddHours(h).ToString("t", CultureInfo.CurrentCulture));
            ChkDriveLog.IsChecked = s.Enabled;
            CmbDriveLogHour.SelectedIndex = Math.Clamp(s.Hour, 0, 23);
            RowHour.IsEnabled = s.Enabled;
            TxtDriveLogStatus.Visibility = s.Enabled && s.LastFailed != null ? Visibility.Visible : Visibility.Collapsed;
            _loading = false;
        }

        private void DriveLog_Changed(object sender, RoutedEventArgs e) => Save();

        private void DriveLogHour_Changed(object sender, SelectionChangedEventArgs e) => Save();

        private void Save()
        {
            if (_loading || CmbDriveLogHour.SelectedIndex < 0) return;
            SmartHistorySchedule.Configure(ChkDriveLog.IsChecked == true, CmbDriveLogHour.SelectedIndex, DateTime.Now);
            Load();
            SettingChanged?.Invoke();
        }
    }
}
