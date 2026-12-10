using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Smart_Tools.WPF.Modules;
using RadioButton = System.Windows.Controls.RadioButton;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Refresh rates, temperature unit and sensor dump (Settings &gt; Live monitors).</summary>
    public partial class MonitorSettingsPanel : UserControl
    {
        private bool _dumping;

        public MonitorSettingsPanel() => InitializeComponent();

        /// <summary>Called each time the section opens.</summary>
        public void Load()
        {
            var sensors = HardwareSensorsManager.LoadSettings();
            Check(SystemChips, SystemMonitorManager.LoadSettings().RefreshMs);
            Check(SensorsChips, sensors.RefreshMs);
            Check(ProcessChips, ProcessKillerManager.LoadSettings().RefreshSeconds);
            Check(EventChips, EventExplorerManager.LoadSettings().LiveSeconds);
            RadioFahrenheit.IsChecked = sensors.Fahrenheit;
            RadioCelsius.IsChecked = !sensors.Fahrenheit;
        }

        private static void Check(System.Windows.Controls.Panel chips, int value)
        {
            foreach (var chip in chips.Children.OfType<RadioButton>()) chip.IsChecked = (string)chip.Tag == value.ToString();
        }

        private static bool Chosen(object sender, out int value)
        {
            value = 0;
            return sender is RadioButton { Tag: string tag } && int.TryParse(tag, out value);
        }

        private void SystemRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (!Chosen(sender, out int ms)) return;
            var settings = SystemMonitorManager.LoadSettings();
            settings.RefreshMs = ms;
            Save(() => SystemMonitorManager.SaveSettings(settings));
        }

        private void SensorsRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (!Chosen(sender, out int ms)) return;
            var settings = HardwareSensorsManager.LoadSettings();
            settings.RefreshMs = ms;
            Save(() => HardwareSensorsManager.SaveSettings(settings));
        }

        private void ProcessRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (!Chosen(sender, out int seconds)) return;
            var settings = ProcessKillerManager.LoadSettings();
            settings.RefreshSeconds = seconds;
            Save(() => ProcessKillerManager.SaveSettings(settings));
        }

        private void EventRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (!Chosen(sender, out int seconds)) return;
            var settings = EventExplorerManager.LoadSettings();
            settings.LiveSeconds = seconds;
            Save(() => EventExplorerManager.SaveSettings(settings));
        }

        private void Units_Click(object sender, RoutedEventArgs e)
        {
            var settings = HardwareSensorsManager.LoadSettings();
            settings.Fahrenheit = RadioFahrenheit.IsChecked == true;
            Save(() => HardwareSensorsManager.SaveSettings(settings));
        }

        private static void Save(Action save)
        {
            try
            {
                save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Settings: could not save the monitor options", ex);
            }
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
