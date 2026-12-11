using System.ComponentModel;

namespace Smart_Tools.WPF.Models
{
    // =====================================================================
    //  DNS lookup, WHOIS and traceroute - plain data only (no WPF, no I/O).
    //  Every type carries a "Dns" or "Whois" prefix because all tools share this namespace.
    // =====================================================================

    public enum DnsToolMode
    {
        Dns,
        Whois,
    }

    /// <summary>The record types that can be asked for. The numbers are the ones DNS uses on the wire.</summary>
    public enum DnsRecordType : ushort
    {
        A = 1,
        NS = 2,
        CNAME = 5,
        SOA = 6,
        PTR = 12,
        MX = 15,
        TXT = 16,
        AAAA = 28,
        SRV = 33,
        CAA = 257,
    }

    /// <summary>How a lookup ended. The view turns each into a plain sentence.</summary>
    public enum DnsLookupStatus
    {
        Ok,
        NoRecords,        // the name exists, but has no record of that type
        NameNotFound,     // NXDOMAIN
        ServerFailure,    // SERVFAIL: the server couldn't answer
        Refused,          // the server won't answer this client
        Timeout,
        Unreachable,      // no DNS server to ask, or it can't be reached
        BadName,          // not a valid host name or address
        BadReply,
    }

    /// <summary>One answer line.</summary>
    public sealed record DnsRecord(DnsRecordType Type, string Name, int Ttl, string Value)
    {
        public string TypeText => Type.ToString();
        public string TtlText => Ttl.ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    public sealed class DnsLookupResult
    {
        public DnsLookupStatus Status { get; init; }
        public string Server { get; init; } = "";
        public List<DnsRecord> Records { get; init; } = new();
        public TimeSpan Elapsed { get; init; }

        /// <summary>The name that was really asked: the reverse name when an address was typed.</summary>
        public string QueryName { get; init; } = "";

        public bool IsReverse { get; init; }
        public string Detail { get; init; } = "";
    }

    /// <summary>A DNS server the person can ask. Id "system" means the ones Windows is using.</summary>
    public sealed record DnsServerChoice(string Id, string Name, string Address);

    // ---------------------------------------------------------------------
    //  WHOIS
    // ---------------------------------------------------------------------

    public enum WhoisStatus
    {
        Ok,
        BadQuery,
        NoServer,      // the registry for this ending doesn't run a WHOIS server
        NotFound,      // the server answered that it has no such name
        Failed,        // network trouble
    }

    public enum WhoisFieldKind
    {
        Registrar,
        Created,
        Updated,
        Expires,
        NameServer,
        Status,
        Organization,
        Country,
        NetName,
        Range,
    }

    public sealed record WhoisField(WhoisFieldKind Kind, string Value);

    public sealed class WhoisResult
    {
        public WhoisStatus Status { get; init; }
        public string Query { get; init; } = "";

        /// <summary>The server whose answer is shown (after following a referral).</summary>
        public string Server { get; init; } = "";

        public string Raw { get; init; } = "";
        public List<WhoisField> Fields { get; init; } = new();

        /// <summary>When the name stops being registered, when the text says so in a date we can read.</summary>
        public DateTimeOffset? ExpiryDate { get; init; }

        public string Detail { get; init; } = "";
    }

    /// <summary>What the tool remembers between sessions: the setup, never a host name.</summary>
    public sealed class DnsToolsSettings
    {
        public DnsToolMode Mode { get; set; } = DnsToolMode.Dns;

        /// <summary>The record type asked for; null = "all common records".</summary>
        public DnsRecordType? RecordType { get; set; }

        public string ServerId { get; set; } = "system";
        public string CustomServer { get; set; } = "";
    }
}
