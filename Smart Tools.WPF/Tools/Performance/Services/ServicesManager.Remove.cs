using Smart_Tools.WPF.Models;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    // Removing a service. Its own file because SystemSnapshot.Collector compiles the other
    // ServicesManager files (also for .NET 4.5) and only ever reads services.
    public sealed partial class ServicesManager
    {
        /// <summary>Where the .reg backups of removed services go.</summary>
        public static string BackupFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Smart Tools", "Service backups");

        /// <summary>
        /// Removes (deletes) a service: first saves its settings as a .reg file (double-click it to put the service back), then stops it
        /// and deletes it. Nothing happens when the backup cannot be saved. The service's program files are not touched.
        /// The caller checks <see cref="ServiceRemoval.Check"/> and running dependents first.
        /// </summary>
        public WinServiceChangeResult Remove(WinService service, out string? backupFile)
        {
            backupFile = ExportSettings(service.Name, BackupFolder);
            if (backupFile == null) return WinServiceChangeResult.BackupFailed;

            var stopped = StopOne(service.Name);
            if (stopped is WinServiceChangeResult.NeedsAdministrator or WinServiceChangeResult.HasRunningDependents) return stopped;

            uint code = InvokeCode(service.Name, "Delete");
            return code == 16 ? WinServiceChangeResult.Done : FromCode(code);   // 16 = marked for deletion: gone once nothing holds it open
        }

        /// <summary>
        /// Saves HKLM\SYSTEM\CurrentControlSet\Services\&lt;name&gt; with reg.exe into a new file in <paramref name="folder"/> (never over
        /// an existing one). Returns the file, or null when it could not be saved.
        /// </summary>
        private static string? ExportSettings(string name, string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                string file = SafeFileOps.UniquePath(Path.Combine(folder, ServiceRemoval.BackupFileName(name)));
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                info.ArgumentList.Add("export");
                info.ArgumentList.Add(@"HKLM\SYSTEM\CurrentControlSet\Services\" + name);
                info.ArgumentList.Add(file);
                using var process = Process.Start(info);
                if (process == null) return null;
                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                if (!process.WaitForExit(15000)) return null;
                return process.ExitCode == 0 && File.Exists(file) && new FileInfo(file).Length > 0 ? file : null;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
