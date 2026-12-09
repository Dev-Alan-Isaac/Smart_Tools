using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.Management;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Lists optional Windows features through WMI (no admin needed) and switches them with dism.exe (admin needed).</summary>
    public static class WindowsFeaturesManager
    {
        public static Task<List<WindowsFeatureInfo>> ReadAsync(CancellationToken token) => Task.Run(() =>
        {
            var list = new List<WindowsFeatureInfo>();
            using var searcher = new ManagementObjectSearcher("SELECT Name, InstallState FROM Win32_OptionalFeature");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    token.ThrowIfCancellationRequested();
                    string name = mo["Name"] as string ?? "";
                    if (name.Length > 0) list.Add(new WindowsFeatureInfo { Name = name, InstallState = Convert.ToInt32(mo["InstallState"] ?? 0) });
                }
            }
            return list.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }, token);

        public static async Task<(bool Ok, bool Restart, string Message)> SwitchAsync(string name, bool enable, CancellationToken token)
        {
            var args = WindowsFeatureRules.Arguments(name, enable);
            if (args == null) return (false, false, "invalid feature name");
            var psi = new ProcessStartInfo("dism.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (false, false, "could not start dism");
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEndAsync(token);
            var error = p.StandardError.ReadToEndAsync(token);
            await p.WaitForExitAsync(token);
            string text = (await output).Trim();
            string err = (await error).Trim();
            if (err.Length > 0) text = err + Environment.NewLine + text;
            bool restart = WindowsFeatureRules.NeedsRestart(p.ExitCode);
            return (p.ExitCode == 0 || restart, restart, LastLines(text));
        }

        private static string LastLines(string text)
        {
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            return string.Join(" ", lines.TakeLast(2));
        }
    }
}
