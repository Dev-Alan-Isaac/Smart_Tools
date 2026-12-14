using System.Globalization;
using System.Net;

namespace Smart_Tools.WPF.Models
{
    public enum ScanTargetKind
    {
        /// <summary>This computer: loopback plus every adapter address it has.</summary>
        ThisPc,

        /// <summary>The other devices on the network one adapter is connected to.</summary>
        Network,

        /// <summary>A host name, an IP address or a range typed by the user.</summary>
        Custom
    }

    /// <summary>
    /// One choice in the Port Scanner's Target card. For <see cref="ScanTargetKind.Network"/>, <see cref="Address"/> is the
    /// adapter's own IPv4 address and <see cref="Prefix"/> its prefix length (what the prefix chips narrow from).
    /// </summary>
    public sealed record ScanTarget(string Id, ScanTargetKind Kind, string Label, string Detail, IPAddress? Address = null, int Prefix = 0, string Adapter = "");

    /// <summary>One address to port-scan; <see cref="Source"/> is the adapter address the connections leave from (null = Windows picks).</summary>
    public sealed record ScanHost(string Label, IPAddress Address, IPAddress? Source);

    /// <summary>What a scan will do: scan <see cref="Hosts"/> as they are, and the live ones found among <see cref="Sweep"/> (when given).</summary>
    public sealed record ScanPlan(string Title, IReadOnlyList<ScanHost> Hosts, IReadOnlyList<IPAddress>? Sweep, IPAddress? SweepSource, string SweepNetwork = "");

    public readonly record struct SweepProgress(int Checked, int Total, int Found);

    /// <summary>
    /// One line of the results grid: an open port, or (with <see cref="Port"/> 0) a host that has none to show yet, with
    /// why in <see cref="Service"/> ("scanning...", "no open ports", an error).
    /// </summary>
    public sealed record PortRow(IPAddress Address, string Label, int Port, string Service, long LatencyMs)
    {
        public string Host => Address.ToString();

        /// <summary>Sorts 10.0.0.2 before 10.0.0.10.</summary>
        public string HostKey => Convert.ToHexString(Address.GetAddressBytes());

        public string PortText => Port > 0 ? Port.ToString(CultureInfo.InvariantCulture) : "";

        public string LatencyText => Port > 0 ? LatencyMs.ToString(CultureInfo.InvariantCulture) + " ms" : "";
    }
}
