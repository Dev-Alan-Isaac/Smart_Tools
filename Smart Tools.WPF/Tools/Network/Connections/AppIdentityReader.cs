using Smart_Tools.WPF.Models;
using Smart_Tools.WPF.Modules;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Finds out which app a process number belongs to: its file's description and company, and the Windows services inside it.
    /// Works without administrator; for processes Windows keeps private the service list still gives a name. Not for the UI thread.
    /// </summary>
    public static class AppIdentityReader
    {
        private const uint QueryLimitedInformation = 0x1000;

        private sealed record ServiceProcess(List<string> Names, string Path);

        public static Dictionary<int, AppIdentity> Read(IReadOnlyCollection<int> pids)
        {
            var result = new Dictionary<int, AppIdentity>();
            if (pids.Count == 0) return result;
            var services = pids.Any(p => p > 4) ? ReadServices() : [];
            foreach (int pid in pids) result[pid] = Identify(pid, services.GetValueOrDefault(pid));
            return result;
        }

        private static AppIdentity Identify(int pid, ServiceProcess? service)
        {
            // Windows lists connections that are being cleaned up under process 0, and its own under 4.
            if (pid == 0) return new AppIdentity("System", Loc.T("Str_Connections_AppNone", "Closed (no app any more)"));
            if (pid == 4) return new AppIdentity("System", Loc.T("Str_Connections_AppSystem", "Windows (system)"), "Microsoft Corporation");

            string process = ProcessName(pid);
            if (process.Length == 0 && service == null)
                return new AppIdentity("Unknown", Loc.T("Str_Connections_AppUnknown", "Unknown (already closed or private)"));

            string path = PathOf(pid);
            if (path.Length == 0) path = service?.Path ?? "";
            if (process.Length == 0) process = Path.GetFileNameWithoutExtension(path);
            var (description, company) = Describe(path);
            return AppIdentity.Describe(process, path, description, company, service?.Names ?? []);
        }

        private static string ProcessName(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return "";   // it ended since the table was read, or Windows keeps its details private
            }
        }

        private static string PathOf(int pid)
        {
            IntPtr handle = OpenProcess(QueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero) return "";
            try
            {
                var name = new StringBuilder(1024);
                int size = name.Capacity;
                return QueryFullProcessImageName(handle, 0, name, ref size) ? name.ToString() : "";
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        private static (string? Description, string? Company) Describe(string path)
        {
            if (path.Length == 0) return (null, null);
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                return (info.FileDescription, info.CompanyName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return (null, null);
            }
        }

        private static Dictionary<int, ServiceProcess> ReadServices()
        {
            var result = new Dictionary<int, ServiceProcess>();
            try
            {
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                using var searcher = new ManagementObjectSearcher("SELECT ProcessId, DisplayName, PathName FROM Win32_Service WHERE ProcessId > 0");
                using var found = searcher.Get();
                foreach (ManagementObject service in found)
                {
                    using (service)
                    {
                        int pid = Convert.ToInt32(service["ProcessId"]);
                        if (!result.TryGetValue(pid, out var entry))
                            result[pid] = entry = new ServiceProcess([], ServiceRemoval.ProgramPath(service["PathName"] as string ?? "", windows));
                        if (service["DisplayName"] is string { Length: > 0 } name) entry.Names.Add(name);
                    }
                }
                foreach (var entry in result.Values) entry.Names.Sort(StringComparer.CurrentCultureIgnoreCase);
            }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            {
                Log.Warn("Couldn't read which services belong to which process", ex);
            }
            return result;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
