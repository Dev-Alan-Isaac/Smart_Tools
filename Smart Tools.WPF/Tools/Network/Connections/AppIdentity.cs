namespace Smart_Tools.WPF.Models
{
    /// <summary>
    /// Who is behind a process number, in words a person knows: "Google Chrome" by "Google LLC" instead of "chrome" and 1234.
    /// </summary>
    /// <param name="Process">The process name Windows uses ("chrome").</param>
    /// <param name="Title">The name to show.</param>
    /// <param name="Services">The Windows services running inside it, comma separated; empty for ordinary apps.</param>
    public sealed record AppIdentity(string Process, string Title, string Company = "", string Path = "", string Services = "")
    {
        private const int ServicesInTitle = 2;

        /// <summary>
        /// Picks the name to show. svchost.exe only hosts services, so its services are its name; other programs use the
        /// description in their file, then the service they run as, then the process name.
        /// </summary>
        public static AppIdentity Describe(string process, string path, string? description, string? company, IReadOnlyList<string> services)
        {
            bool isServiceHost = process.Equals("svchost", StringComparison.OrdinalIgnoreCase);
            string described = description?.Trim() ?? "";
            string title =
                isServiceHost && services.Count > 0 ? ShortList(services)
                : described.Length > 0 ? described
                : services.Count > 0 ? ShortList(services)
                : process;
            return new AppIdentity(process, title, company?.Trim() ?? "", path, string.Join(", ", services));
        }

        private static string ShortList(IReadOnlyList<string> names) =>
            string.Join(", ", names.Take(ServicesInTitle)) + (names.Count > ServicesInTitle ? $" +{names.Count - ServicesInTitle}" : "");
    }

    /// <summary>What a remote port is normally used for. A convention, not a proof: any app can use any port.</summary>
    public enum PortUse { Unknown, SecureWeb, Web, Dns, Mail, Push, RemoteDesktop, Ssh, FileTransfer, Clock, Calls, Devices, Database, FileSharing }

    public static class PortUses
    {
        public static PortUse Of(int port) => port switch
        {
            443 or 8443 => PortUse.SecureWeb,
            80 or 8080 => PortUse.Web,
            53 or 853 => PortUse.Dns,
            25 or 110 or 143 or 465 or 587 or 993 or 995 => PortUse.Mail,
            5222 or 5223 or (>= 5228 and <= 5230) => PortUse.Push,
            3389 => PortUse.RemoteDesktop,
            22 => PortUse.Ssh,
            20 or 21 or 989 or 990 => PortUse.FileTransfer,
            123 => PortUse.Clock,
            (>= 3478 and <= 3481) or 5060 or 5061 => PortUse.Calls,
            1883 or 8883 => PortUse.Devices,
            1433 or 3306 or 5432 or 27017 => PortUse.Database,
            139 or 445 => PortUse.FileSharing,
            _ => PortUse.Unknown,
        };
    }
}
