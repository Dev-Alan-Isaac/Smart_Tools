namespace Smart_Tools.WPF.Models
{
    /// <summary>One hop of a trace: the router that answered and how fast, from the probes sent at this TTL.</summary>
    public sealed record HopRow(int Ttl, string Address, string Name, int Sent, int Lost, long MinMs, double AvgMs, long MaxMs, bool IsDestination)
    {
        public bool NoReply => Address.Length == 0;
        public string AvgText => Sent - Lost == 0 ? "*" : AvgMs < 1 ? "<1 ms" : $"{AvgMs:0.#} ms";
        public string MinMaxText => Sent - Lost == 0 ? "" : $"{MinMs}–{MaxMs} ms";
        public string LossText => Lost == 0 ? "" : $"{Lost * 100 / Math.Max(1, Sent)} %";
        /// <summary>Width of this hop's latency bar as a share of the slowest hop (set by <see cref="TracerouteMath.WithBars"/>).</summary>
        public double BarShare { get; init; }
        public double RestShare => 1 - BarShare;
    }

    public static class TracerouteMath
    {
        /// <summary>Turns what a text box holds (a URL, host:port, a path) into a plain host name or address. Null when nothing usable is left.</summary>
        public static string? CleanTarget(string? input)
        {
            string s = (input ?? "").Trim();
            if (s.Length == 0) return null;
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s[(scheme + 3)..];
            int cut = s.IndexOfAny(new[] { '/', '?', '#' });
            if (cut >= 0) s = s[..cut];
            int at = s.LastIndexOf('@');
            if (at >= 0) s = s[(at + 1)..];
            if (s.StartsWith('[')) { int close = s.IndexOf(']'); if (close > 0) s = s[1..close]; }   // [::1]:80
            else if (s.Count(c => c == ':') == 1) s = s[..s.IndexOf(':')];                              // host:80 (a bare IPv6 has many colons)
            s = s.Trim().TrimEnd('.');
            if (s.Length == 0 || s.Length > 253 || s.Any(char.IsWhiteSpace)) return null;
            return s;
        }

        /// <summary>The numbers of one hop from its probe times (null = no answer).</summary>
        public static HopRow Summarize(int ttl, string address, string name, IReadOnlyList<long?> times, bool isDestination)
        {
            var ok = times.Where(t => t.HasValue).Select(t => t!.Value).ToList();
            return new HopRow(ttl, address, name, times.Count, times.Count - ok.Count,
                ok.Count == 0 ? 0 : ok.Min(), ok.Count == 0 ? 0 : ok.Average(), ok.Count == 0 ? 0 : ok.Max(), isDestination);
        }

        public static List<HopRow> WithBars(IReadOnlyList<HopRow> rows)
        {
            double max = rows.Where(r => r.Sent > r.Lost).Select(r => r.AvgMs).DefaultIfEmpty(0).Max();
            return rows.Select(r => r with { BarShare = max <= 0 || r.Sent == r.Lost ? 0 : Math.Clamp(r.AvgMs / max, 0.02, 1) }).ToList();
        }
    }
}
