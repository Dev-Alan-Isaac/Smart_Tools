using Smart_Tools.WPF.Models;
using System.Management;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Reads the Windows DNS client cache (no administrator needed): the names this PC looked up lately and the addresses they gave.</summary>
    public static class DnsCacheReader
    {
        public static Task<Dictionary<string, string>> ReadNamesAsync() => Task.Run(ReadNames);

        public static Dictionary<string, string> ReadNames()
        {
            var rows = new List<(string, string, int, string)>();
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT * FROM MSFT_DNSClientCache");
                foreach (ManagementObject mo in searcher.Get())
                {
                    using (mo)
                    {
                        rows.Add((Text(mo, "Entry"), Text(mo, "Name"), Number(mo, "Type"), Text(mo, "Data")));
                    }
                }
            }
            catch (ManagementException) { }   // the cache can be unavailable (service stopped); names are then just empty
            return AppConnectionLog.NamesFromCache(rows);
        }

        private static string Text(ManagementBaseObject mo, string name)
        {
            try { return mo[name] as string ?? ""; } catch (ManagementException) { return ""; }
        }

        private static int Number(ManagementBaseObject mo, string name)
        {
            try { return Convert.ToInt32(mo[name] ?? 0); } catch (Exception ex) when (ex is ManagementException or FormatException or InvalidCastException) { return 0; }
        }
    }
}
