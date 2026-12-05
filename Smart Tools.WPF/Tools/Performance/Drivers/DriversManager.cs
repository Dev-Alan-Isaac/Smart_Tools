using Smart_Tools.WPF.Models;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;

namespace Smart_Tools.WPF.Controllers
{
    public enum DriverBackupOutcome { Done, NeedsAdministrator, Declined, Failed }

    public sealed record DriverBackupResult(DriverBackupOutcome Outcome, string Folder = "", int Packages = 0, string Detail = "");

    /// <summary>
    /// Drivers - lists every device's driver through WMI (read only, no administrator needed), and backs up
    /// third-party driver packages with Windows' own pnputil (needs administrator). Nothing is installed or removed.
    /// </summary>
    public static class DriversManager
    {
        private const string SettingsName = "drivers";

        public static DriversSettings LoadSettings() => JsonSettings.Load<DriversSettings>(SettingsName);
        public static void SaveSettings(DriversSettings settings) => JsonSettings.Save(SettingsName, settings);

        /// <summary>Reads every driver. Safe off the UI thread; takes a few seconds on a busy PC.</summary>
        public static List<DriverInfo> Scan()
        {
            var problems = ReadProblemCodes();
            var list = new List<DriverInfo>();
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceName, DeviceClass, ClassGuid, DriverProviderName, Manufacturer, DriverVersion, DriverDate, IsSigned, Signer, InfName, DeviceID, HardWareID FROM Win32_PnPSignedDriver");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    string deviceId = Text(o, "DeviceID");
                    string name = Text(o, "DeviceName");
                    if (name.Length == 0 && deviceId.Length == 0) continue;
                    string provider = Text(o, "DriverProviderName");
                    string inf = Text(o, "InfName");
                    int code = problems.TryGetValue(deviceId, out int c) ? c : 0;
                    list.Add(new DriverInfo
                    {
                        DeviceName = name.Length > 0 ? name : deviceId,
                        DeviceClass = ClassName(Text(o, "ClassGuid"), Text(o, "DeviceClass")),
                        Provider = provider,
                        Manufacturer = Text(o, "Manufacturer"),
                        Version = Text(o, "DriverVersion"),
                        Date = DriversMath.ParseCimDate(Text(o, "DriverDate")),
                        IsSigned = o["IsSigned"] is bool signed && signed,
                        Signer = Text(o, "Signer"),
                        InfName = inf,
                        DeviceId = deviceId,
                        HardwareId = Text(o, "HardWareID"),
                        ProblemCode = code,
                        IsFromWindows = DriversMath.IsFromWindows(provider),
                        HasFault = DriversMath.IsFault(code),
                        IsOem = DriversMath.IsOemInf(inf),
                    });
                }
            }

            // Devices that have no driver at all (code 28) do not appear in Win32_PnPSignedDriver: add them from the device list.
            var seen = new HashSet<string>(list.Select(d => d.DeviceId), StringComparer.OrdinalIgnoreCase);
            foreach (var (id, (code, name, cls)) in ReadDevicesWithProblems())
            {
                if (seen.Contains(id)) continue;
                list.Add(new DriverInfo
                {
                    DeviceName = name.Length > 0 ? name : id,
                    DeviceClass = cls,
                    DeviceId = id,
                    ProblemCode = code,
                    HasFault = DriversMath.IsFault(code),
                });
            }

            return list.OrderByDescending(d => d.HasFault).ThenBy(d => d.DeviceName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static readonly Dictionary<string, string> ClassNames = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The device kind as Device Manager shows it ("System devices", in the Windows language), read from the class's
        /// SetupAPI call, else the class registry key; the internal class name when both are missing.
        /// </summary>
        private static string ClassName(string classGuid, string fallback)
        {
            if (classGuid.Length == 0) return fallback;
            lock (ClassNames)
            {
                if (ClassNames.TryGetValue(classGuid, out string? known)) return known.Length > 0 ? known : fallback;
                string name = SetupClassDescription(classGuid);
                if (name.Length == 0) try
                {
                    using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{classGuid}");
                    name = key?.GetValue("ClassDesc") as string ?? key?.GetValue("") as string ?? "";
                    if (name.Length == 0) name = key?.GetValue("Class") as string ?? "";
                    if (name.StartsWith('@')) name = IndirectString(name) is { Length: > 0 } text ? text : name[(name.LastIndexOf(';') + 1)..];
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
                ClassNames[classGuid] = name.Trim();
                return name.Trim().Length > 0 ? name.Trim() : fallback;
            }
        }

        /// <summary>Resolves "@%SystemRoot%\System32\x.dll,-123" to its text in the Windows language ("" on failure).</summary>
        private static string IndirectString(string source)
        {
            var buffer = new System.Text.StringBuilder(512);
            return SHLoadIndirectString(source, buffer, buffer.Capacity, IntPtr.Zero) == 0 ? buffer.ToString() : "";
        }

        /// <summary>Device Manager's own name for a device class, in the Windows language ("" when Windows has none).</summary>
        private static string SetupClassDescription(string classGuid)
        {
            if (!Guid.TryParse(classGuid, out var guid)) return "";
            var buffer = new System.Text.StringBuilder(256);
            return SetupDiGetClassDescription(ref guid, buffer, buffer.Capacity, out _) ? buffer.ToString() : "";
        }

        [System.Runtime.InteropServices.DllImport("setupapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDescriptionW")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool SetupDiGetClassDescription(ref Guid classGuid, System.Text.StringBuilder classDescription, int classDescriptionSize, out int requiredSize);

        [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SHLoadIndirectString(string pszSource, System.Text.StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

        private static string Text(ManagementBaseObject o, string property)
        {
            try { return o[property]?.ToString()?.Trim() ?? ""; }
            catch (ManagementException) { return ""; }
        }

        private static Dictionary<string, int> ReadProblemCodes()
        {
            var codes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, (code, _, _)) in ReadDevicesWithProblems()) codes[id] = code;
            return codes;
        }

        private static List<(string Id, (int Code, string Name, string Class) Info)> ReadDevicesWithProblems()
        {
            var list = new List<(string, (int, string, string))>();
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass, ClassGuid, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
                using var results = searcher.Get();
                foreach (ManagementObject o in results)
                {
                    using (o)
                    {
                        string id = Text(o, "DeviceID");
                        if (id.Length == 0) continue;
                        int code = o["ConfigManagerErrorCode"] is uint u ? (int)u : 0;
                        list.Add((id, (code, Text(o, "Name"), ClassName(Text(o, "ClassGuid"), Text(o, "PNPClass")))));
                    }
                }
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                Log.Info($"Drivers: device states could not be read: {ex.Message}");
            }
            return list;
        }

        // =================================================================
        //  Windows tools
        // =================================================================

        public static void OpenDeviceManager() => StartQuietly("devmgmt.msc", "");

        /// <summary>Opens the device's own Properties window (the same one Device Manager shows).</summary>
        public static void OpenDeviceProperties(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || deviceId.Contains('"')) return;
            StartQuietly("rundll32.exe", $"devmgr.dll,DeviceProperties_RunDLL /DeviceID \"{deviceId}\"");
        }

        private static void StartQuietly(string file, string args)
        {
            try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Log.Info($"Drivers: could not start {file}: {ex.Message}"); }
        }

        /// <summary>The INF file of a driver package in Windows' INF folder (null when it is not there).</summary>
        public static string? InfPath(string infName)
        {
            if (string.IsNullOrWhiteSpace(infName) || infName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", infName);
            return File.Exists(path) ? path : null;
        }

        // =================================================================
        //  Backup
        // =================================================================

        /// <summary>
        /// Copies the third-party driver packages (all, or one INF) into a NEW folder inside <paramref name="parent"/>
        /// with Windows' pnputil. Needs administrator; the existing folder is never written into.
        /// </summary>
        public static async Task<DriverBackupResult> BackupAsync(string parent, string infName, CancellationToken token)
        {
            if (!HardwareSensorsManager.IsAdministrator()) return new DriverBackupResult(DriverBackupOutcome.NeedsAdministrator);

            string folder = SafeFileOps.UniquePath(Path.Combine(parent, $"Drivers backup {DateTime.Now:yyyy-MM-dd}"));
            string? args = DriversMath.ExportArguments(infName, folder);
            if (args == null) return new DriverBackupResult(DriverBackupOutcome.Failed, Detail: "bad name");

            try
            {
                Directory.CreateDirectory(folder);
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                };
                using var process = Process.Start(info) ?? throw new InvalidOperationException("pnputil did not start");
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync(token);
                var error = process.StandardError.ReadToEndAsync(token);
                try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    try { process.Kill(true); } catch (Exception) { }
                    throw;
                }
                string text = (await output.ConfigureAwait(false)) + (await error.ConfigureAwait(false));

                int packages = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories).Length : 0;
                if (process.ExitCode != 0 && packages == 0)
                {
                    TryRemoveFolder(folder);
                    return new DriverBackupResult(DriverBackupOutcome.Failed, Detail: text.Trim());
                }
                return new DriverBackupResult(DriverBackupOutcome.Done, folder, packages, text.Trim());
            }
            catch (OperationCanceledException)
            {
                TryRemoveFolder(folder);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
            {
                TryRemoveFolder(folder);
                return new DriverBackupResult(DriverBackupOutcome.Failed, Detail: ex.Message);
            }
        }

        /// <summary>Removes the backup folder this run made (a stopped or failed backup leaves nothing half-written).</summary>
        private static void TryRemoveFolder(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
