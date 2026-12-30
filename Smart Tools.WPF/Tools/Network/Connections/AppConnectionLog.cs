using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Smart_Tools.WPF.Models
{
    /// <summary>One remote endpoint an app was seen talking to, in one reading.</summary>
    public readonly record struct Sighting(string App, string Protocol, string Address, int Port, int Pid = 0, AppIdentity? Who = null);

    /// <summary>One app in the log, with the totals of its links. Folding it hides the links, so the totals have to say enough on their own.</summary>
    public sealed class AppGroup : INotifyPropertyChanged
    {
        private const int PlacesShown = 3;
        private const int PidsShown = 4;
        private readonly List<int> _pids = new();
        private bool _expanded;
        private int _count, _active;
        private string _places = "", _times = "";

        public AppGroup(AppIdentity who) => Who = who;

        public event PropertyChangedEventHandler? PropertyChanged;
        public AppIdentity Who { get; }
        public string Title => Who.Title;
        public string Path => Who.Path;
        public string PidText => PidList(_pids, PidsShown);

        public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value, nameof(IsExpanded)); }
        public int Count { get => _count; private set => Set(ref _count, value, nameof(Count)); }
        public int ActiveCount { get => _active; private set { if (Set(ref _active, value, nameof(ActiveCount))) Raise(nameof(HasActive)); } }
        public bool HasActive => _active > 0;
        /// <summary>The first few places it talked to, those open now first.</summary>
        public string Places { get => _places; private set => Set(ref _places, value, nameof(Places)); }
        public string Times { get => _times; private set => Set(ref _times, value, nameof(Times)); }

        public void AddPid(int pid)
        {
            if (AddLatest(_pids, pid)) Raise(nameof(PidText));
        }

        public void Update(IReadOnlyCollection<AppLink> links)
        {
            Count = links.Count;
            ActiveCount = links.Count(l => l.IsActive);
            if (links.Count == 0) return;
            var places = links.OrderByDescending(l => l.IsActive).ThenBy(l => l.Name.Length == 0).Select(l => l.Place)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Places = string.Join(", ", places.Take(PlacesShown)) + (places.Count > PlacesShown ? $" +{places.Count - PlacesShown}" : "");
            Times = $"{links.Min(l => l.First):HH:mm} - {links.Max(l => l.Last):HH:mm}";
        }

        /// <summary>The program's icon arrived: whatever shows it reads it again.</summary>
        public void RefreshIcon() => Raise(nameof(Path));

        internal static bool AddLatest(List<int> pids, int pid)
        {
            if (pid <= 0 || (pids.Count > 0 && pids[0] == pid)) return false;
            pids.Remove(pid);
            pids.Insert(0, pid);
            return true;
        }

        internal static string PidList(List<int> pids, int shown) =>
            string.Join(", ", pids.Take(shown)) + (pids.Count > shown ? $" +{pids.Count - shown}" : "");

        private bool Set<T>(ref T field, T value, string name)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>One line of the log: an app, a remote address and port, and when it was seen.</summary>
    public sealed class AppLink : INotifyPropertyChanged
    {
        private const int PidsShown = 2;
        private readonly List<int> _pids = new();
        private string _name = "";
        private DateTime _last;
        private int _seen;
        private bool _active;

        public AppLink(AppGroup group, string app, string protocol, string address, int port, DateTime now)
        {
            Group = group; App = app; Protocol = protocol; Address = address; Port = port; First = _last = now; _seen = 1; _active = true;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public AppGroup Group { get; }
        /// <summary>The process name; <see cref="Group"/> has the name people know.</summary>
        public string App { get; }
        /// <summary>Keeps two groups with the same title apart when sorting.</summary>
        public string SortKey => Group.Title + "|" + App;
        public string Protocol { get; }
        public string Address { get; }
        public int Port { get; }
        public DateTime First { get; }
        public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Place)); } }
        /// <summary>The name when there is one, else the address: never blank.</summary>
        public string Place => _name.Length > 0 ? _name : Address;
        /// <summary>The process numbers it was seen under, the latest first.</summary>
        public string PidText => AppGroup.PidList(_pids, PidsShown);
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

        public void AddPid(int pid)
        {
            if (AppGroup.AddLatest(_pids, pid)) Raise(nameof(PidText));
        }

        public bool HasPid(int pid) => _pids.Contains(pid);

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
        private readonly Dictionary<string, AppGroup> _groups = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<AppLink> Links => _order;
        public IReadOnlyCollection<AppGroup> Groups => _groups.Values;
        /// <summary>Whether an app seen for the first time starts with its links showing.</summary>
        public bool ExpandNewGroups { get; set; }
        /// <summary>An app was opened or folded.</summary>
        public event Action? FoldChanged;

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
                var who = s.Who ?? new AppIdentity(s.App, s.App);
                string groupKey = GroupKey(who);
                string key = $"{groupKey}|{s.Protocol}|{s.Address}|{s.Port}";
                if (_links.TryGetValue(key, out var known)) { known.AddPid(s.Pid); known.Group.AddPid(s.Pid); }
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
                    if (!_groups.TryGetValue(groupKey, out var group))
                    {
                        _groups[groupKey] = group = new AppGroup(who) { IsExpanded = ExpandNewGroups };
                        group.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppGroup.IsExpanded)) FoldChanged?.Invoke(); };
                    }
                    link = new AppLink(group, s.App, s.Protocol, s.Address, s.Port, now);
                    link.AddPid(s.Pid);
                    group.AddPid(s.Pid);
                    if (names.TryGetValue(s.Address, out var n)) link.Name = n;
                    _links[key] = link;
                    _order.Add(link);
                    created.Add(link);
                }
            }
            foreach (var (key, link) in _links)
                if (!present.Contains(key)) link.IsActive = false;
            UpdateGroups();
            return created;
        }

        private static string GroupKey(AppIdentity who) => who.Process + "|" + who.Title;

        private void UpdateGroups()
        {
            foreach (var links in _order.GroupBy(l => l.Group)) links.Key.Update(links.ToList());
        }

        /// <summary>Drops the oldest inactive links beyond <see cref="MaxLinks"/>. Returns them.</summary>
        public List<AppLink> Trim()
        {
            var removed = new List<AppLink>();
            if (_order.Count <= MaxLinks) return removed;
            foreach (var l in _order.Where(l => !l.IsActive).OrderBy(l => l.Last).Take(_order.Count - MaxLinks).ToList())
            {
                _order.Remove(l);
                _links.Remove($"{GroupKey(l.Group.Who)}|{l.Protocol}|{l.Address}|{l.Port}");
                removed.Add(l);
            }
            foreach (var empty in _groups.Where(g => removed.Any(l => l.Group == g.Value) && !_order.Any(l => l.Group == g.Value)).ToList())
                _groups.Remove(empty.Key);
            UpdateGroups();
            return removed;
        }

        public void Clear() { _links.Clear(); _order.Clear(); _groups.Clear(); }

        /// <summary>Gives a name to links that have none yet (the DNS cache can learn a name after the connection started).</summary>
        public void ApplyNames(IReadOnlyDictionary<string, string> names)
        {
            foreach (var l in _order)
                if (l.Name.Length == 0 && names.TryGetValue(l.Address, out var n)) l.Name = n;
            UpdateGroups();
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
