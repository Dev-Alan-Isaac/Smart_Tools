using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Smart_Tools.WPF
{
    /// <summary>A Smart Tools installed by the old Windows installer (.msi, "Setup"): its product code and version.</summary>
    public sealed record OldSetup(string ProductCode, string Version);

    /// <summary>
    /// Finds and removes copies installed by the old .msi Setup (SmartToolsWPF.Setup). The app now installs itself per user, so an old
    /// Setup copy in Program Files is a second, outdated Smart Tools that the app's own install never replaces. Found two ways: Windows
    /// Installer products with the Setup's upgrade code, and Apps &amp; features entries named Smart Tools that Windows Installer owns.
    /// Removal runs msiexec, which asks for administrator rights itself (the Setup installed for all users).
    /// </summary>
    public static class OldSetupCleanup
    {
        /// <summary>The UpgradeCode of SmartToolsWPF.Setup.vdproj (the same in every version of the Setup).</summary>
        public const string SetupUpgradeCode = "{5DED29E9-3DD5-4386-B62E-E4CC3DA7A264}";

        public static IReadOnlyList<OldSetup> Find()
        {
            var found = new Dictionary<string, OldSetup>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var code = new StringBuilder(39);
                for (uint i = 0; MsiEnumRelatedProducts(SetupUpgradeCode, 0, i, code) == 0; i++, code.Clear())
                {
                    string product = code.ToString();
                    found[product] = new OldSetup(product, ProductVersion(product));
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Trace.WriteLine($"Windows Installer not available: {ex.Message}");
            }

            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var uninstall = hklm.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (uninstall == null) continue;
                    foreach (string name in uninstall.GetSubKeyNames())
                    {
                        if (!name.StartsWith('{') || found.ContainsKey(name)) continue;
                        using var entry = uninstall.OpenSubKey(name);
                        if (entry?.GetValue("DisplayName") is not string display || !display.Trim().Equals(AppMode.ProductName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (entry.GetValue("WindowsInstaller") is not int msi || msi != 1) continue;
                        found[name] = new OldSetup(name, entry.GetValue("DisplayVersion") as string ?? "");
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
                {
                    Trace.WriteLine($"Uninstall entries not read: {ex.Message}");
                }
            }
            return found.Values.ToList();
        }

        /// <summary>The outcome of removing one Setup copy.</summary>
        public enum RemoveResult { Removed, Cancelled, Failed }

        /// <summary>Runs "msiexec /x" with a progress bar and no restart, and waits for it. Windows shows its own administrator prompt.</summary>
        public static RemoveResult Remove(OldSetup setup)
        {
            if (!Guid.TryParse(setup.ProductCode, out _)) return RemoveResult.Failed;   // only ever a product code, never other arguments
            try
            {
                using var process = Process.Start(new ProcessStartInfo("msiexec.exe", $"/x {setup.ProductCode} /passive /norestart") { UseShellExecute = true });
                if (process == null) return RemoveResult.Failed;
                process.WaitForExit();
                return process.ExitCode switch
                {
                    0 or 3010 or 1605 => RemoveResult.Removed,   // 3010 = done, restart later; 1605 = already gone
                    1602 => RemoveResult.Cancelled,              // the user said no
                    _ => RemoveResult.Failed,
                };
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return RemoveResult.Cancelled;   // the administrator prompt was declined
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Trace.WriteLine($"Setup removal failed: {ex.Message}");
                return RemoveResult.Failed;
            }
        }

        private static string ProductVersion(string productCode)
        {
            try
            {
                int length = 32;
                var value = new StringBuilder(length);
                return MsiGetProductInfo(productCode, "VersionString", value, ref length) == 0 ? value.ToString() : "";
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return "";
            }
        }

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint productIndex, StringBuilder productCode);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetProductInfo(string product, string property, StringBuilder value, ref int length);
    }
}
