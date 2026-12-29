using System.Numerics;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Which videos have a frame that looks like a given one, without going through all of them. A hash is filed under each
    /// of its four 16-bit parts; looking one up compares the whole hash, so what comes back really is alike and nothing has
    /// to be left out of a crowded entry.
    /// </summary>
    public sealed class FrameHashIndex
    {
        private const int Parts = 4, Keys = Parts << 16;
        private readonly int[] _from = new int[Keys + 1];
        private readonly (ulong Hash, int File)[] _entries;

        /// <param name="frames">Per file its frame hashes. Files are numbered as they come; null = nothing to file.</param>
        /// <param name="skip">Hashes that say nothing (blank frames).</param>
        public FrameHashIndex(IReadOnlyList<ulong[]?> frames, Func<ulong, bool> skip)
        {
            // A still picture gives the same hash again and again: once is enough.
            var rows = frames.Select(f => f?.Where(h => !skip(h)).Distinct().ToArray() ?? []).ToArray();
            foreach (var row in rows)
                foreach (ulong h in row)
                    for (int part = 0; part < Parts; part++) _from[Key(h, part) + 1]++;
            for (int k = 0; k < Keys; k++) _from[k + 1] += _from[k];

            _entries = new (ulong, int)[_from[Keys]];
            var next = _from.AsSpan(0, Keys).ToArray();
            for (int file = 0; file < rows.Length; file++)
                foreach (ulong h in rows[file])
                    for (int part = 0; part < Parts; part++) _entries[next[Key(h, part)]++] = (h, file);
        }

        private static int Key(ulong hash, int part) => part << 16 | (int)(hash >> (part * 16) & 0xFFFF);

        /// <summary>Files with a hash at most <paramref name="tolerance"/> bits away; a file can come more than once.</summary>
        /// <param name="wide">Also finds those with one wrong bit in every part: 17 times the work, for videos with few frames to find them by.</param>
        public void Find(ulong hash, int tolerance, bool wide, List<int> files)
        {
            for (int part = 0; part < Parts; part++)
            {
                int key = Key(hash, part);
                Add(key);
                for (int bit = 0; wide && bit < 16; bit++) Add(key ^ 1 << bit);
            }

            void Add(int key)
            {
                foreach (ref readonly var e in _entries.AsSpan(_from[key], _from[key + 1] - _from[key]))
                    if (BitOperations.PopCount(e.Hash ^ hash) <= tolerance) files.Add(e.File);
            }
        }
    }
}
