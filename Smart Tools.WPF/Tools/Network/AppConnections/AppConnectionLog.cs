using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Smart_Tools.WPF.Models
{
    /// <summary>One remote endpoint an app was seen talking to, in one reading.</summary>
    public readonly record struct Sighting(string App, string Protocol, string Address, int Port);

    /// <summary>One line of the log: an app, a remote address and port, and when it was seen.</summary>
    public sealed class AppLink : INotifyPropertyChanged
    {
        private string _name = "";
        private DateTime _last;
        private int _seen;
        private bool _active;

        public AppLink(string app, string protocol, string address, int port, DateTime now)
        {
            App = app; Protocol = protocol; Address = address; Port = port; First = _last = now; _seen = 1; _active = true;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public string App { get; }
        public string Protocol { get; }
        public string Address { get; }
        public int Port { get; }
        public DateTime First { get; }
        public string Name { get => _name; set => Set(ref _name, value); }
        public DateTime Last { get => _last; set { if (Set(ref _last, value)) Raise(nameof(LastText)); } }
        /// <summary>In how many readings it was present.</summary>
        public int Seen { get => _seen; set => Set(ref _seen, value); }
        public bool IsActive { get => _active; set { if (Set(ref _active, value)) Raise(nameof(StateText)); } }

        public string Endpoint => AppConnectionLog.Endpoint(Address, Port);
        /// <summary>Set by the view in the current language.</summary>
        public string StateText => _active ? ActiveWord : EarlierWord;
        public static string ActiveWord { get; set; } = "Now";
        public static string EarlierWord { get; set; } = "Earlier";
        public string FirstText => First.ToString("HH:mm:ss");
        public string LastText => _last.ToString("HH:mm:ss");

        private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name!);
            return true;
        }

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// The pure core of App Connections: folds readings of the connection table into a log of "app -> address:port",
    /// and turns the Windows DNS cache into address -> name. No WPF, no I/O.
    /// </summary>
    public sealed class AppConnectionLog
    {
        public const int MaxLinks = 5000;
        private readonly Dictionary<string, AppLink> _links = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<AppLink> _order = new();

        public IReadOnlyList<AppLink> Links => _order;

        public static string Endpoint(string address, int port) =>
            port <= 0 ? address : address.Contains(':') ? $"[{address}]:{port}" : $"{address}:{port}";

        /// <summary>
        /// Applies one reading. Returns the links that are new, so the caller can add them to the screen.
        /// Links not in this reading stay in the log but turn inactive.
        /// </summary>
        public List<AppLink> Observe(IEnumerable<Sighting> reading, IReadOnlyDictionary<string, string> names, DateTime now)
        {
            var created = new List<AppLink>();
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in reading)
            {
                if (s.Address.Length == 0 || s.Port <= 0) continue;
                string key = $"{s.App}|{s.Protocol}|{s.Address}|{s.Port}";
                if (!present.Add(key)) continue;   // two sockets to the same place count once per reading
                if (_links.TryGetValue(key, out var link))
                {
                    link.Last = now;
                    link.Seen++;
                    link.IsActive = true;
                    if (link.Name.Length == 0 && names.TryGetValue(s.Address, out var n)) link.Name = n;
                }
                else
                {
                    link = new AppLink(s.App, s.Protocol, s.Address, s.Port, now);
                    if (names.TryGetValue(s.Address, out var n)) link.Name = n;
                    _links[key] = link;
                    _order.Add(link);
                    created.Add(link);
                }
            }
            foreach (var (key, link) in _links)
                if (!present.Contains(key)) link.IsActive = false;
            return created;
        }

        /// <summary>Drops the oldest inactive links beyond <see cref="MaxLinks"/>. Returns them.</summary>
        public List<AppLink> Trim()
        {
            var removed = new List<AppLink>();
            if (_order.Count <= MaxLinks) return removed;
            foreach (var l in _order.Where(l => !l.IsActive).OrderBy(l => l.Last).Take(_order.Count - MaxLinks).ToList())
            {
                _order.Remove(l);
                _links.Remove($"{l.App}|{l.Protocol}|{l.Address}|{l.Port}");
                removed.Add(l);
            }
            return removed;
        }

        public void Clear() { _links.Clear(); _order.Clear(); }

        /// <summary>Gives a name to links that have none yet (the DNS cache can learn a name after the connection started).</summary>
        public void ApplyNames(IReadOnlyDictionary<string, string> names)
        {
            foreach (var l in _order)
                if (l.Name.Length == 0 && names.TryGetValue(l.Address, out var n)) l.Name = n;
        }

        /// <summary>
        /// Address -> the name the app asked for, from DNS cache rows (name, record type, data). Type 1 = A, 28 = AAAA, 5 = CNAME.
        /// When a CNAME points at the name an address belongs to, the name that was asked for wins ("www.example.com", not "e1234.cdn.net").
        /// </summary>
        public static Dictionary<string, string> NamesFromCache(IEnumerable<(string Entry, string Name, int Type, string Data)> rows)
        {
            var list = rows.ToList();
            var asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // canonical name -> first name that points at it
            foreach (var r in list.Where(r => r.Type == 5 && r.Data.Length > 0))
            {
                string target = r.Data.TrimEnd('.');
                if (!asked.ContainsKey(target)) asked[target] = r.Name.TrimEnd('.');
            }
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in list.Where(r => r.Type is 1 or 28 && r.Data.Length > 0))
            {
                string name = r.Name.TrimEnd('.');
                for (int depth = 0; depth < 5 && asked.TryGetValue(name, out var up) && !up.Equals(name, StringComparison.OrdinalIgnoreCase); depth++)
                    name = up;
                if (name.Length > 0) map.TryAdd(r.Data.Trim(), name);
            }
            return map;
        }
    }
}
