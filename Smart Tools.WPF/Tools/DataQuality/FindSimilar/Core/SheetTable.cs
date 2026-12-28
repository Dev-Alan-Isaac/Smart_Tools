using System.Globalization;
using System.Text;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Reads CSV and TSV: quoted cells, and whichever of , ; tab | separates this file.</summary>
    public static class DelimitedText
    {
        public static DocumentTable Parse(string text, bool tabs = false)
        {
            char separator = tabs ? '\t' : SeparatorOf(text);
            var table = new DocumentTable("", new());
            var row = new List<DocumentCell>();
            var cell = new StringBuilder();
            bool quoted = false;

            void EndCell()
            {
                string value = cell.ToString().Replace("\r", "").Replace('\n', ' ');
                // "12,5" in a file separated by ; is a number.
                if (separator == ';' && SheetTable.IsDecimalComma(value)) value = value.Replace(',', '.');
                row.Add(new DocumentCell(value));
                cell.Clear();
            }
            void EndRow()
            {
                EndCell();
                while (row.Count > 0 && row[^1].Value.Length == 0) row.RemoveAt(row.Count - 1);
                if (row.Count > 0) table.Rows.Add(row.ToArray());
                row.Clear();
            }

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c != '"') cell.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else if (c == '"' && cell.Length == 0) quoted = true;
                else if (c == separator) EndCell();
                else if (c == '\n') EndRow();
                else if (c == '\r') { if (i + 1 >= text.Length || text[i + 1] != '\n') EndRow(); }
                else cell.Append(c);
            }
            if (cell.Length > 0 || row.Count > 0) EndRow();
            return table;
        }

        /// <summary>The one found the same number of times on most of the first lines.</summary>
        private static char SeparatorOf(string text)
        {
            const int look = 20;
            const string separators = ",;\t|";
            var counts = new List<int[]>();
            var line = new int[separators.Length];
            bool quoted = false;
            foreach (char c in text)
            {
                if (c == '"') quoted = !quoted;
                if (quoted) continue;
                if (c == '\n')
                {
                    counts.Add(line);
                    if (counts.Count == look) break;
                    line = new int[separators.Length];
                }
                else if (separators.IndexOf(c) is >= 0 and int s) line[s]++;
            }
            if (counts.Count == 0) counts.Add(line);

            char best = ',';
            int bestScore = 0;
            for (int s = 0; s < separators.Length; s++)
            {
                var usual = counts.Select(l => l[s]).Where(n => n > 0).GroupBy(n => n).MaxBy(g => g.Count());
                if (usual == null || usual.Count() <= bestScore) continue;
                bestScore = usual.Count();
                best = separators[s];
            }
            return best;
        }
    }

    /// <summary>A sheet ready to compare: its header apart from its data, and every value written one way.</summary>
    public sealed class SheetTable
    {
        private const int HeaderSearchRows = 10;      // a title or a date often stands above the header
        private const int MinDifferentValues = 10;    // a column of "yes" and "no" is in many tables

        public string Name { get; private init; } = "";
        public string[] Header { get; private init; } = Array.Empty<string>();
        public bool HasHeader => Header.Length > 0;

        /// <summary>The columns under the header hold numbers, so that row can only be a header (and not the first of a list of names).</summary>
        public bool HeaderIsSure { get; private init; }

        /// <summary>The data, without the header. Rows can be shorter than <see cref="Width"/>.</summary>
        public List<string[]> Rows { get; private init; } = new();
        public int Width { get; private init; }

        public static SheetTable From(DocumentTable table)
        {
            var rows = table.Rows.Select(r => r.Select(c => Canonical(c.Value)).ToArray()).ToList();
            int width = rows.Count == 0 ? 0 : rows.Max(r => r.Length);

            int head = -1;
            int widest = rows.Take(HeaderSearchRows * 5).Select(Filled).DefaultIfEmpty().Max();
            for (int i = 0; i < Math.Min(HeaderSearchRows, rows.Count - 1) && head < 0; i++)
            {
                var filled = rows[i].Where(c => c.Length > 0).ToList();
                if (filled.Count >= widest * 0.8 && filled.All(c => !IsValue(c)) && filled.Distinct().Count() == filled.Count) head = i;
                else if (filled.Count >= widest * 0.8) break;   // the data has begun
            }

            var header = head < 0 ? Array.Empty<string>() : rows[head];
            bool sure = head >= 0 && rows.Skip(head + 1).Take(HeaderSearchRows).Any(r => r.Where((c, i) => i < header.Length && header[i].Length > 0 && IsValue(c)).Any());
            if (head >= 0) rows.RemoveAt(head);
            return new SheetTable { Name = table.Name, Header = header, HeaderIsSure = sure, Rows = rows, Width = width };
        }

        private static int Filled(string[] row) => row.Count(c => c.Length > 0);

        /// <summary>A number or a date: something a column name is not.</summary>
        private static bool IsValue(string cell) =>
            cell.Length > 0 && (char.IsAsciiDigit(cell[0]) || (cell[0] is '-' or '$' or '€' && cell.Length > 1 && char.IsAsciiDigit(cell[1])));

        /// <summary>
        /// One spelling per value, so a workbook and its CSV export agree: "1.50" is "1.5", "TRUE" is "true".
        /// Codes stay as they are ("007", long card or account numbers).
        /// </summary>
        public static string Canonical(string value)
        {
            string s;
            try { s = value.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { s = value; }
            s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

            int first = s.StartsWith('-') ? 1 : 0;
            if (s.Length <= first || !(char.IsAsciiDigit(s[first]) || s[first] == '.')) return s;
            bool code = (s.Length > first + 1 && s[first] == '0' && char.IsAsciiDigit(s[first + 1])) || s.Count(char.IsAsciiDigit) > 15 && !s.Contains('.');
            if (code || !double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double number)) return s;
            // 12 digits: Excel stores 0.1 + 0.2 as 0.30000000000000004 and exports 0.3.
            return number == 0 ? "0" : number.ToString(Math.Abs(number) >= 1e12 ? "R" : "G12", CultureInfo.InvariantCulture);
        }

        /// <summary>A value as it is shown to the user: numbers written one way, words left as they are.</summary>
        public static string Shown(string value) => Canonical(value) is var c && IsValue(c) ? c : value.Trim();

        public static bool IsDecimalComma(string s)
        {
            int comma = s.IndexOf(',');
            return comma > 0 && comma == s.LastIndexOf(',') && comma < s.Length - 1
                && s.Where((_, i) => i != comma).Skip(s[0] == '-' ? 1 : 0).All(char.IsAsciiDigit);
        }

        /// <summary>
        /// A hash of each filled column. When only one column of a table was recalculated no row is the same any
        /// more, but all its other columns are.
        /// </summary>
        public IEnumerable<ulong> ColumnHashes()
        {
            for (int c = 0; c < Width; c++)
            {
                ulong hash = 0;
                var different = new HashSet<string>();
                foreach (var row in Rows)
                {
                    string cell = c < row.Length ? row[c] : "";
                    hash = TextHash.Mix(hash + TextHash.Of(cell));
                    if (cell.Length > 0 && different.Count < MinDifferentValues) different.Add(cell);
                }
                if (different.Count > 0) yield return different.Count >= MinDifferentValues ? hash | 1 : hash & ~1UL;
            }
        }
    }

    /// <summary>What changed between two versions of a spreadsheet, counted cell by cell.</summary>
    public readonly record struct SheetChanges(int Cells, int RowsAdded, int RowsRemoved)
    {
        public bool Any => Cells + RowsAdded + RowsRemoved > 0;

        public static SheetChanges Between(IReadOnlyList<DocumentTable> before, IReadOnlyList<DocumentTable> after)
        {
            var left = before.Where(t => t.Rows.Count > 0).Select(SheetTable.From).ToList();
            var right = after.Where(t => t.Rows.Count > 0).Select(SheetTable.From).ToList();
            int cells = 0, added = 0, removed = 0;

            foreach (var a in left.ToList())
            {
                // By name; a CSV has none, so what is left is paired in order.
                var b = right.FirstOrDefault(t => t.Name == a.Name);
                if (b == null) continue;
                Count(a, b);
                left.Remove(a);
                right.Remove(b);
            }
            for (int i = 0; i < Math.Max(left.Count, right.Count); i++)
            {
                if (i >= right.Count) removed += left[i].Rows.Count;
                else if (i >= left.Count) added += right[i].Rows.Count;
                else Count(left[i], right[i]);
            }
            return new SheetChanges(cells, added, removed);

            void Count(SheetTable a, SheetTable b)
            {
                var part = Compare(a, b);
                cells += part.Cells;
                added += part.RowsAdded;
                removed += part.RowsRemoved;
            }
        }

        private static SheetChanges Compare(SheetTable a, SheetTable b)
        {
            var columns = PairColumns(a, b);

            // 1. Rows that didn't change, wherever they are now.
            string Key(string[] row, bool left) => string.Join('\u001F', columns.Select(c => Cell(row, left ? c.A : c.B)));
            var same = new Dictionary<string, int>();
            foreach (var row in b.Rows) { string k = Key(row, false); same[k] = same.GetValueOrDefault(k) + 1; }
            var restA = new List<string[]>();
            foreach (var row in a.Rows)
            {
                string k = Key(row, true);
                if (same.GetValueOrDefault(k) > 0) same[k]--;
                else restA.Add(row);
            }
            var restB = new List<string[]>();
            foreach (var row in Enumerable.Reverse(b.Rows))   // the counts left over are the last ones of each
            {
                string k = Key(row, false);
                if (same.GetValueOrDefault(k) > 0) { same[k]--; restB.Add(row); }
            }
            restB.Reverse();

            // 2. The same row with other values: known by a column that names each row once (an id), else by order.
            int cells = 0;
            int Changed(string[] x, string[] y) => columns.Count(c => Cell(x, c.A) != Cell(y, c.B));
            foreach (var (ca, cb) in columns)
            {
                if (ca < 0 || cb < 0 || restA.Count == 0) continue;
                if (!NamesEachRow(a.Rows, ca) || !NamesEachRow(b.Rows, cb)) continue;
                var byId = restB.ToDictionary(r => Cell(r, cb));
                var pairs = restA.Where(r => byId.ContainsKey(Cell(r, ca))).Select(r => (A: r, B: byId[Cell(r, ca)])).ToList();
                if (pairs.Count == 0) continue;
                cells += pairs.Sum(p => Changed(p.A, p.B));
                restA = restA.Except(pairs.Select(p => p.A)).ToList();
                restB = restB.Except(pairs.Select(p => p.B)).ToList();
                return new SheetChanges(cells, restB.Count, restA.Count);
            }
            if (restA.Count == restB.Count) return new SheetChanges(restA.Zip(restB, Changed).Sum(), 0, 0);
            return new SheetChanges(cells, restB.Count, restA.Count);
        }

        private static string Cell(string[] row, int column) => column >= 0 && column < row.Length ? row[column] : "";

        private static bool NamesEachRow(List<string[]> rows, int column)
        {
            var seen = new HashSet<string>();
            return rows.All(r => Cell(r, column) is { Length: > 0 } id && seen.Add(id));
        }

        /// <summary>Which column of one is which of the other: by header name if both have one, else by position. -1 = only in the other.</summary>
        private static List<(int A, int B)> PairColumns(SheetTable a, SheetTable b)
        {
            if (!a.HasHeader || !b.HasHeader || !a.Header.Intersect(b.Header).Any(n => n.Length > 0))
                return Enumerable.Range(0, Math.Max(a.Width, b.Width)).Select(i => (i, i)).ToList();

            var pairs = new List<(int A, int B)>();
            var taken = new HashSet<int>();
            for (int i = 0; i < a.Width; i++)
            {
                string name = i < a.Header.Length ? a.Header[i] : "";
                int j = name.Length > 0 ? Array.IndexOf(b.Header, name) : i < b.Width && (i >= b.Header.Length || b.Header[i].Length == 0) ? i : -1;
                if (j >= 0) taken.Add(j);
                pairs.Add((i, j));
            }
            for (int j = 0; j < b.Width; j++) if (!taken.Contains(j)) pairs.Add((-1, j));
            return pairs;
        }
    }
}
