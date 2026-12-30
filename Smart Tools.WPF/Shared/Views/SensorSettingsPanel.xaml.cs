using System.ComponentModel;
using System.IO;
using System.Windows;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Smart_Tools.WPF.Modules;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Settings page of Hardware Sensors: refresh rate, temperature unit and the sensor dump.</summary>
    public partial class SensorSettingsPanel : UserControl
    {
        /// <summary>A setting was saved; the host shows its "Saved" pill.</summary>
        public event Action? SettingChanged;

        private bool _dumping;

        public SensorSettingsPanel() => InitializeComponent();

        /// <summary>Called each time the page opens.</summary>
        public void Load()
        {
            var settings = HardwareSensorsManager.LoadSettings();
            RowRefresh.Select(settings.RefreshMs.ToString());
            RowUnits.Select(settings.Fahrenheit ? "F" : "C");
        }

        private void Refresh_Chosen(string value) => Change(s => s.RefreshMs = int.Parse(value));

        private void Units_Chosen(string value) => Change(s => s.Fahrenheit = value == "F");

        private void Change(Action<HardwareSensorsSettings> change)
        {
            var settings = HardwareSensorsManager.LoadSettings();
            change(settings);
            HardwareSensorsManager.SaveSettings(settings);
            SettingChanged?.Invoke();
        }

        /// <summary>Writes sensors_dump.txt (every sensor with its source, null values included); a taken name gets " (2)".</summary>
        private async void BtnDump_Click(object sender, RoutedEventArgs e)
        {
            if (_dumping) return;
            string title = Loc.T("Str_HardwareSensors_DumpTitle", "Save sensor dump");
            var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = Loc.T("Str_SystemMonitor_ReportFilterTxt", "Text file (*.txt)|*.txt"),
                FileName = HardwareSensorsManager.DumpFileName,
                AddExtension = true,
                OverwritePrompt = false,
            };
            if (dialog.ShowDialog() != true) return;
            _dumping = true;
            BtnDump.IsEnabled = false;
            TxtDumpStatus.Visibility = Visibility.Visible;
            try
            {
                var readings = await ReadSensorsAsync();
                string path = OutputFolderManager.UniquePath(dialog.FileName);
                AtomicFile.WriteAllText(path, HardwareSensorsManager.BuildDump(readings, DateTime.Now), new System.Text.UTF8Encoding(false));
                SavedFileDialog.Show(title, path, path != dialog.FileName ? "\n\n" + Loc.F("Str_HardwareSensors_KeptExisting", "{0} already exists, so it was kept and this report got its own name.", Path.GetFileName(dialog.FileName)) : "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                AppModal.Show(Loc.T("Str_MB_CouldnTSaveThe2", "Couldn't save the report: ") + ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _dumping = false;
                BtnDump.IsEnabled = true;
                TxtDumpStatus.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>Reads the sensors for a couple of seconds (the WMI ones answer later than the first reading).</summary>
        private static async Task<IReadOnlyList<HardwareReading>> ReadSensorsAsync()
        {
            using var done = new SemaphoreSlim(0);
            IReadOnlyList<HardwareReading> readings = Array.Empty<HardwareReading>();
            int count = 0;
            var manager = new HardwareSensorsManager { IntervalMs = 500 };
            manager.SnapshotReady += snapshot =>
            {
                readings = snapshot.Readings;
                if (++count == 5) done.Release();
            };
            try
            {
                manager.Start();
                await done.WaitAsync(TimeSpan.FromSeconds(20));
            }
            finally
            {
                manager.Dispose();
            }
            return readings;
        }
    }
}
