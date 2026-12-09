using Smart_Tools.WPF.Models;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Traces the route to a host with ICMP echo requests of growing TTL (what tracert does), with no admin rights needed.</summary>
    public static class TracerouteManager
    {
        public sealed record TraceOptions(int MaxHops, int Probes, int TimeoutMs, bool ResolveNames);

        public static async Task<IPAddress?> ResolveAsync(string host, CancellationToken token)
        {
            if (IPAddress.TryParse(host, out var literal)) return literal;
            var all = await Dns.GetHostAddressesAsync(host, token);
            return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault();
        }

        /// <summary>Runs the trace; <paramref name="onHop"/> gets every finished hop so the page can draw as it goes. Returns true when the destination answered.</summary>
        public static async Task<bool> TraceAsync(IPAddress target, TraceOptions options, Action<HopRow> onHop, CancellationToken token)
        {
            var buffer = new byte[32];
            var names = new Dictionary<string, string>();
            int silent = 0;
            for (int ttl = 1; ttl <= options.MaxHops; ttl++)
            {
                token.ThrowIfCancellationRequested();
                var times = new List<long?>();
                IPAddress? hop = null;
                bool reached = false;
                for (int p = 0; p < options.Probes; p++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var ping = new Ping();
                        var reply = await ping.SendPingAsync(target, options.TimeoutMs, buffer, new PingOptions(ttl, true));
                        if (reply.Status is IPStatus.Success or IPStatus.TtlExpired)
                        {
                            times.Add(reply.RoundtripTime);
                            hop ??= reply.Address;
                            if (reply.Status == IPStatus.Success) reached = true;
                        }
                        else times.Add(null);
                    }
                    catch (PingException) { times.Add(null); }
                }

                string addr = hop?.ToString() ?? "", name = "";
                if (hop != null && options.ResolveNames && !names.TryGetValue(addr, out name!))
                {
                    name = await ReverseAsync(hop, token);
                    names[addr] = name;
                }
                onHop(TracerouteMath.Summarize(ttl, addr, name ?? "", times, reached));
                if (reached) return true;
                silent = hop == null ? silent + 1 : 0;
                if (silent >= 8) return false;   // eight silent hops in a row: nothing further will answer
            }
            return false;
        }

        private static async Task<string> ReverseAsync(IPAddress address, CancellationToken token)
        {
            try
            {
                var task = Dns.GetHostEntryAsync(address);
                var done = await Task.WhenAny(task, Task.Delay(1500, token));
                return done == task ? (await task).HostName : "";
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException or OperationCanceledException) { return ""; }
        }
    }
}
