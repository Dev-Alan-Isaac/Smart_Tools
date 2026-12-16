using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    public sealed class SmartScheduleSettings
    {
        public bool Enabled { get; set; }
        public int Hour { get; set; } = 9;

        /// <summary>When a reading was last taken for the schedule (or when it was switched on).</summary>
        public DateTime? LastDone { get; set; }

        /// <summary>The last attempt read no SMART data; it is tried again an hour later.</summary>
        public DateTime? LastFailed { get; set; }
    }

    /// <summary>
    /// Records the drives' SMART numbers once a day at the hour chosen in Settings, while Smart Tools is running (the tray counts).
    /// A day whose hour passed with the app closed is caught up at the next start. Only notifies when a drive got worse.
    /// </summary>
    public static class SmartHistorySchedule
    {
        private const string SettingsName = "drive_health_schedule";
        private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
        private static readonly object Gate = new();
        private static System.Threading.Timer? _timer;
        private static int _running;

        public static SmartScheduleSettings Load()
        {
            lock (Gate) return JsonSettings.Load<SmartScheduleSettings>(SettingsName);
        }

        public static void Configure(bool enabled, int hour, DateTime now)
        {
            lock (Gate)
            {
                var s = JsonSettings.Load<SmartScheduleSettings>(SettingsName);
                bool wasEnabled = s.Enabled;
                s.Enabled = enabled;
                s.Hour = Math.Clamp(hour, 0, 23);
                if (enabled)
                {
                    bool hourPassed = now >= now.Date.AddHours(s.Hour);
                    bool loggedToday = SmartHistoryManager.Load().Drives.Any(d => d.Readings.Any(r => r.When.Date == now.Date));
                    if (hourPassed && !loggedToday) { s.LastDone = null; s.LastFailed = null; }   // due now
                    else if (!wasEnabled) { s.LastDone = now; s.LastFailed = null; }              // wait for the next chosen hour
                }
                JsonSettings.Save(SettingsName, s);
            }
        }

        public static bool IsDue(SmartScheduleSettings s, DateTime now)
        {
            if (!s.Enabled) return false;
            if (s.LastFailed is DateTime failed && now >= failed && now - failed < RetryAfter) return false;
            var slot = now.Date.AddHours(Math.Clamp(s.Hour, 0, 23));
            if (slot > now) slot = slot.AddDays(-1);
            return s.LastDone is not DateTime done || done < slot;
        }

        public static void Start()
        {
            // A date comparison once a minute; the drives are only touched when a reading is due.
            _timer ??= new System.Threading.Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));
        }

        private static async Task TickAsync()
        {
            if (Interlocked.Exchange(ref _running, 1) == 1) return;
            try
            {
                var notices = await RunIfDueAsync(DateTime.Now, () => DriveHealthManager.GetAllDrivesAsync());
                if (notices.Count > 0)
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                        ToastNotificationManager.ShowToast(Loc.T("Str_SmartSchedule_WorseTitle", "A drive's health got worse"), string.Join("\n", notices)));
            }
            catch (Exception ex)
            {
                Log.Info($"Drive health schedule: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }

        /// <summary>Takes the reading if one is due. Returns one line per drive that got worse since its previous reading.</summary>
        public static async Task<IReadOnlyList<string>> RunIfDueAsync(DateTime now, Func<Task<DriveHealthScan>> scanDrives)
        {
            var notices = new List<string>();
            if (!IsDue(Load(), now)) return notices;

            var scan = await scanDrives();
            bool read = scan.ErrorMessage == null && scan.Drives.Any(d => d.Smart != null);
            if (read)
            {
                var (file, _) = SmartHistoryManager.RecordAndSave(scan.Drives, now, force: false);
                foreach (var h in file.Drives)
                {
                    if (h.Readings.Count < 2 || h.Readings[^1].When != now) continue;
                    string change = SmartHistoryManager.DescribeChange(h.Readings[^1], h.Readings[^2]);
                    if (change.Length > 0) notices.Add($"{h.Name}: {change}");
                }
            }

            lock (Gate)
            {
                var s = JsonSettings.Load<SmartScheduleSettings>(SettingsName);
                if (read) { s.LastDone = now; s.LastFailed = null; }
                else s.LastFailed = now;
                JsonSettings.Save(SettingsName, s);
            }
            return notices;
        }
    }
}
