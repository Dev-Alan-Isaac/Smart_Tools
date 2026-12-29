using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>What a second look found: how much of the shorter video is in the longer one, and what was done to it.</summary>
    public readonly record struct LookResult(double Share, SimilarTag Tags)
    {
        /// <summary>As the results show it. A moment next to a cut can disagree in a true copy, so one that does counts for half.</summary>
        public double Similarity => Math.Min(97, Math.Round(100 - 50 * (1 - Share)));
    }

    /// <summary>
    /// The outcome of every second look at two videos, also when they had nothing in common, so that the next scan only opens
    /// new or changed files. The key is a hash of both files (path, size, change date) and of the placement that was
    /// checked: no paths are written down.
    /// </summary>
    public sealed class LookStore : IDisposable
    {
        /// <summary>Change it when a second look judges differently, so that older answers are worked out again.</summary>
        private const string Revision = "looks 1";
        private const int MaxEntries = 500_000;

        private readonly string _file;
        private readonly ConcurrentDictionary<string, LookResult?> _known = new();
        private readonly ConcurrentDictionary<string, bool> _used = new();
        private bool _changed;

        public LookStore(string file)
        {
            _file = file;
            try
            {
                if (!File.Exists(file)) return;
                using var lines = File.ReadLines(file).GetEnumerator();
                if (!lines.MoveNext() || lines.Current != Revision) return;
                while (lines.MoveNext())
                {
                    string[] part = lines.Current.Split(' ');
                    if (part.Length == 1) _known[part[0]] = null;
                    else if (part.Length == 3 && double.TryParse(part[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double share) && int.TryParse(part[2], out int tags))
                        _known[part[0]] = new LookResult(share, (SimilarTag)tags);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // looked at again
            }
        }

        public static string Key(FileInfo shorter, FileInfo longer, IEnumerable<TimeLine> lines)
        {
            static string Of(FileInfo f) => $"{f.FullName.ToUpperInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}\n";
            string text = Of(shorter) + Of(longer) + string.Join("\n", lines.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Speed:R} {l.Offset:R} {l.From:R} {l.To:R}")));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);
        }

        public bool TryGet(string key, out LookResult? result)
        {
            if (!_known.TryGetValue(key, out result)) return false;
            _used[key] = true;
            return true;
        }

        public void Put(string key, LookResult? result)
        {
            _known[key] = result;
            _used[key] = true;
            _changed = true;
        }

        public void Dispose()
        {
            if (!_changed) return;
            try
            {
                var lines = _known.OrderByDescending(e => _used.ContainsKey(e.Key)).Take(MaxEntries)
                    .Select(e => e.Value is { } r ? string.Create(CultureInfo.InvariantCulture, $"{e.Key} {r.Share:R} {(int)r.Tags}") : e.Key);
                AtomicFile.WriteAllText(_file, Revision + "\n" + string.Join("\n", lines) + "\n");
                _changed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("The second looks could not be saved.", ex);
            }
        }
    }
}
