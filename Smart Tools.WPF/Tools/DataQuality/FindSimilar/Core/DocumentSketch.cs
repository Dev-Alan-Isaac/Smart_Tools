using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// What the matcher knows about one document. Made once per file and cached; the text itself is not kept.
    /// </summary>
    public sealed class DocumentSketch
    {
        /// <summary>Bump when anything below is computed differently, so cached sketches are made again.</summary>
        public const int CurrentVersion = 1;

        public const int MinHashes = MinHashBands * MinHashRows;
        internal const int MinHashBands = 40;
        internal const int MinHashRows = 3;

        public int Version { get; init; } = CurrentVersion;

        /// <summary>A spreadsheet (compared by rows and cells) rather than running text (compared by words).</summary>
        public bool IsSheet { get; init; }

        /// <summary>Extension with its dot, lower case.</summary>
        public string Format { get; init; } = "";

        /// <summary>Exact check: the whole content with only spacing and line breaks evened out.</summary>
        public ulong ContentHash { get; init; }

        /// <summary>Pictures, charts, comments, tracked changes... (<see cref="DocumentTextResult.Extras"/>).</summary>
        public ulong ExtrasHash { get; init; }

        /// <summary>Every number in a text, in any order: two invoices from one template differ here.</summary>
        public ulong NumbersHash { get; init; }

        /// <summary>Words of a text, data rows of a spreadsheet.</summary>
        public int Units { get; init; }

        /// <summary>
        /// Hashes of three-word runs, or of rows; sorted, no repeats. A long document keeps only those whose lowest
        /// <see cref="Level"/> bits are zero, so any two documents still keep the same ones of what they share.
        /// </summary>
        public ulong[] Features { get; init; } = Array.Empty<ulong>();
        public int Level { get; init; }
        public ulong[] MinHash { get; init; } = Array.Empty<ulong>();

        /// <summary>Spreadsheets: column names, when the first row clearly is a header; sorted.</summary>
        public ulong[] Header { get; init; } = Array.Empty<ulong>();

        /// <summary>Spreadsheets: each column's values top to bottom; sorted. The lowest bit is set when they vary enough to mean something.</summary>
        public ulong[] Columns { get; init; } = Array.Empty<ulong>();

        /// <summary>Files with the same id hold the same content in the same format; only those may be ticked for deletion.</summary>
        public ulong ContentId => TextHash.Mix(TextHash.Mix(ContentHash ^ TextHash.Of(Format)) + ExtrasHash);

        public void Write(BinaryWriter w)
        {
            w.Write(Version);
            w.Write(IsSheet);
            w.Write(Format);
            w.Write(ContentHash);
            w.Write(ExtrasHash);
            w.Write(NumbersHash);
            w.Write(Units);
            w.Write(Level);
            foreach (var row in new[] { Features, MinHash, Header, Columns })
            {
                w.Write(row.Length);
                foreach (ulong v in row) w.Write(v);
            }
        }

        public static DocumentSketch Read(BinaryReader r)
        {
            ulong[] Row()
            {
                int n = r.ReadInt32();
                if (n is < 0 or > 1_000_000) throw new InvalidDataException("Bad length in the fingerprint cache.");
                var row = new ulong[n];
                for (int i = 0; i < n; i++) row[i] = r.ReadUInt64();
                return row;
            }

            return new DocumentSketch
            {
                Version = r.ReadInt32(),
                IsSheet = r.ReadBoolean(),
                Format = r.ReadString(),
                ContentHash = r.ReadUInt64(),
                ExtrasHash = r.ReadUInt64(),
                NumbersHash = r.ReadUInt64(),
                Units = r.ReadInt32(),
                Level = r.ReadInt32(),
                Features = Row(),
                MinHash = Row(),
                Header = Row(),
                Columns = Row(),
            };
        }
    }

    /// <summary>64-bit hashes that stay the same between runs (string.GetHashCode doesn't, and these are saved).</summary>
    public static class TextHash
    {
        public const ulong Start = 14695981039346656037;

        public static ulong Add(ulong hash, char c) => (hash ^ c) * 1099511628211;

        public static ulong Of(ReadOnlySpan<char> text)
        {
            ulong h = Start;
            foreach (char c in text) h = Add(h, c);
            return Mix(h);
        }

        public static ulong Mix(ulong h)
        {
            h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9;
            h = (h ^ (h >> 27)) * 0x94D049BB133111EB;
            return h ^ (h >> 31);
        }
    }

    /// <summary>Reads documents into <see cref="DocumentSketch"/>es. No WPF types.</summary>
    public static partial class DocumentSketcher
    {
        public const long MaxBytes = 64L * 1024 * 1024;

        private const int WordsPerRun = 3;
        private const int MinWords = 8;            // shorter texts are only checked for being the same
        private const int MinRows = 3;
        private const int MaxFeatures = 4096;
        private const int MaxWords = 2_000_000;    // the exact check still covers all of a longer text
        private const int MaxSameRow = 4;          // a row repeated a thousand times must not outweigh the rest

        private static readonly FrozenSet<string> SheetFormats = new[] { ".xlsx", ".xlsm", ".xltx", ".ods", ".csv", ".tsv" }.ToFrozenSet();

        /// <summary>The formats that can be read; old .doc / .xls / .ppt files cannot.</summary>
        public static readonly FrozenSet<string> Formats = new[]
        {
            ".docx", ".docm", ".dotx", ".odt", ".pdf", ".txt", ".md", ".pptx", ".pptm", ".ppsx", ".odp",
            ".xlsx", ".xlsm", ".xltx", ".ods", ".csv", ".tsv",
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        public static bool IsSheet(string path) => SheetFormats.Contains(Path.GetExtension(path).ToLowerInvariant());

        /// <summary>
        /// Both files as lines that can be put side by side. Two texts whose line breaks mean nothing to each other
        /// (a Word file and its PDF, or two PDFs) are cut into sentences instead; spreadsheets give a line per row.
        /// Null when one of them can't be read.
        /// </summary>
        public static (string[] A, string[] B)? LinesToCompare(string pathA, byte[] a, string pathB, byte[] b, CancellationToken token = default)
        {
            bool sentences = !Path.GetExtension(pathA).Equals(Path.GetExtension(pathB), StringComparison.OrdinalIgnoreCase)
                             || pathA.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
            return Lines(pathA, a) is { } left && Lines(pathB, b) is { } right ? (left, right) : null;

            string[]? Lines(string path, byte[] bytes)
            {
                if (IsSheet(path))
                    return ReadTables(path, bytes, token) is var (tables, _)
                        ? tables.SelectMany(t => t.Rows).Select(row => string.Join(" | ", row.Select(c => (c with { Value = SheetTable.Shown(c.Value) }).Text))).ToArray()
                        : null;

                var lines = DocumentText.KindOf(path) != null
                    ? DocumentText.Read(path, bytes, token)?.Lines
                    : DocumentText.Decode(bytes) is var (text, _) ? text.Split('\n').Select(l => l.TrimEnd()).ToArray() : null;
                if (lines == null || !sentences) return lines;
                string whole = string.Join(' ', string.Join(' ', MainText(lines)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                return SentenceEnd().Split(whole);
            }
        }

        [GeneratedRegex(@"(?<=[.!?:;])\s+")]
        private static partial Regex SentenceEnd();

        /// <summary>Null when there is nothing to compare: protected, damaged, a scan without text, empty.</summary>
        public static DocumentSketch? Create(string path, byte[] bytes, CancellationToken token = default)
        {
            string format = Path.GetExtension(path).ToLowerInvariant();
            if (SheetFormats.Contains(format))
                return ReadTables(path, bytes, token) is var (tables, extras) ? OfTables(tables, extras, format) : null;

            if (DocumentText.KindOf(path) != null)
                return DocumentText.Read(path, bytes, structure: true, token) is { Lines: { } lines } read ? OfText(lines, read.Extras, format, token) : null;

            return DocumentText.Decode(bytes) is var (text, _) ? OfText(text.Split('\n'), Array.Empty<string>(), format, token) : null;
        }

        /// <summary>The sheets of a spreadsheet file, null when it can't be read.</summary>
        public static (IReadOnlyList<DocumentTable> Tables, IReadOnlyList<string> Extras)? ReadTables(string path, byte[] bytes, CancellationToken token = default)
        {
            if (DocumentText.KindOf(path) != null)
                return DocumentText.Read(path, bytes, structure: true, token) is { Lines: not null } read ? (read.Tables, read.Extras) : null;
            if (DocumentText.Decode(bytes) is not var (text, _)) return null;
            return (new[] { DelimitedText.Parse(text, tabs: path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)) }, Array.Empty<string>());
        }

        // =================================================================
        //  Text
        // =================================================================

        private static DocumentSketch? OfText(IReadOnlyList<string> lines, IReadOnlyList<string> extras, string format, CancellationToken token)
        {
            ulong content = TextHash.Start;
            bool any = false, space = false;
            foreach (string line in lines)
            {
                if (PageMark().IsMatch(line)) continue;
                space = true;   // where a line breaks doesn't matter
                foreach (char c in Normalize(line, NormalizationForm.FormC))
                {
                    if (char.IsWhiteSpace(c)) { space = true; continue; }
                    if (space && any) content = TextHash.Add(content, ' ');
                    space = false;
                    any = true;
                    content = TextHash.Add(content, c);
                }
            }
            if (!any) return null;
            token.ThrowIfCancellationRequested();

            var words = Words(MainText(lines));
            ulong numbers = 0;
            var runs = new HashSet<ulong>();
            ulong before = 0, last = 0;
            for (int i = 0; i < words.Count; i++)
            {
                ulong word = TextHash.Of(words[i]);
                if (char.IsAsciiDigit(words[i][0])) numbers += TextHash.Mix(word + 1);
                if (words.Count >= MinWords && i >= WordsPerRun - 1)
                    runs.Add(TextHash.Mix(TextHash.Mix(TextHash.Mix(before) + last) + word));
                (before, last) = (last, word);
            }

            var (features, level) = Thin(runs);
            return new DocumentSketch
            {
                Format = format,
                ContentHash = TextHash.Mix(content),
                ExtrasHash = SumOf(extras),
                NumbersHash = numbers,
                Units = words.Count,
                Features = features,
                Level = level,
                MinHash = MinHashOf(runs),
            };
        }

        [GeneratedRegex(@"^=== Page \d+ ===$")]
        private static partial Regex PageMark();

        [GeneratedRegex(@"^=== (header|footer)\d* ===$")]
        private static partial Regex HeaderOrFooterMark();

        /// <summary>
        /// The lines without what only belongs to the page: headers, footers and page numbers. A Word file lists its
        /// headers once and a PDF repeats them on each page, so the two would otherwise never read alike.
        /// </summary>
        internal static List<string> MainText(IReadOnlyList<string> lines)
        {
            var pages = new List<List<string>> { new() };
            bool skipping = false;
            foreach (string line in lines)
            {
                if (PageMark().IsMatch(line)) { pages.Add(new()); continue; }
                if (line.StartsWith("=== ", StringComparison.Ordinal) && line.EndsWith(" ===", StringComparison.Ordinal))
                {
                    skipping = HeaderOrFooterMark().IsMatch(line);
                    continue;
                }
                if (!skipping) pages[^1].Add(line);
            }

            const int edge = 2;   // lines at the top and bottom of a page that may belong to it
            int filled = pages.Count(p => p.Count > 0);
            var repeated = new HashSet<string>();
            if (pages.Count > 3)
                repeated = pages.SelectMany(p => p.Take(edge).Concat(p.TakeLast(edge)).Select(PageLine).Distinct())
                    .GroupBy(l => l).Where(g => g.Count() >= Math.Max(3, filled * 0.6)).Select(g => g.Key).ToHashSet();

            var text = new List<string>();
            foreach (var page in pages)
                for (int i = 0; i < page.Count; i++)
                    if (!((i < edge || i >= page.Count - edge) && repeated.Contains(PageLine(page[i])))) text.Add(page[i]);
            return text;
        }

        /// <summary>"Page 3 of 12" and "Page 4 of 12" are the same page line.</summary>
        private static string PageLine(string line) => Digits().Replace(line.Trim(), "#");

        [GeneratedRegex(@"\d+")]
        private static partial Regex Digits();

        /// <summary>
        /// Words in lower case, without punctuation, accents kept. Numbers keep their decimals ("1.5" is not "15"),
        /// a word split at a line end is put back together, and Chinese and Japanese characters count one by one.
        /// </summary>
        public static List<string> Words(IReadOnlyList<string> lines)
        {
            var words = new List<string>();
            var word = new StringBuilder();
            void End()
            {
                if (word.Length == 0) return;
                words.Add(word.ToString());
                word.Clear();
            }

            foreach (string line in lines)
            {
                if (words.Count >= MaxWords) break;
                string s = Normalize(line, NormalizationForm.FormKC).ToLowerInvariant().Trim();
                if (word.Length > 0 && !(s.Length > 0 && char.IsLower(s[0]))) End();   // the last line ended in "-"
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF')
                    {
                        End();
                        words.Add(c.ToString());
                    }
                    else if (char.IsLetterOrDigit(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                        word.Append(c);
                    else if (c is '.' or ',' && word.Length > 0 && char.IsAsciiDigit(word[^1]) && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))
                        word.Append(c);
                    else if (c is '\u00AD' or '\u200B' or '\u200C' or '\u200D' or '\uFEFF')
                        continue;   // invisible
                    else if (c == '-' && i == s.Length - 1 && word.Length > 0 && char.IsLetter(word[^1]))
                        continue;   // hyphenated at the line end
                    else End();
                }
                if (!s.EndsWith('-')) End();
            }
            End();
            return words;
        }

        private static string Normalize(string s, NormalizationForm form)
        {
            try { return s.Normalize(form); }
            catch (ArgumentException) { return s; }   // half of a surrogate pair in a damaged text
        }

        // =================================================================
        //  Spreadsheets
        // =================================================================

        private static DocumentSketch? OfTables(IReadOnlyList<DocumentTable> tables, IReadOnlyList<string> extras, string format)
        {
            tables = tables.Where(t => t.Rows.Count > 0).ToList();
            if (tables.Count == 0) return null;

            ulong content = 0;
            foreach (var table in tables)
            {
                content = TextHash.Mix(content + TextHash.Of(table.Name));
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row) content = TextHash.Mix(content + TextHash.Of(cell.Text.Trim()));
                    content = TextHash.Mix(content + 1);
                }
            }

            var header = new HashSet<ulong>();
            var columns = new HashSet<ulong>();
            var rows = new Dictionary<ulong, int>();
            var features = new HashSet<ulong>();
            int count = 0;
            foreach (var table in tables)
            {
                var sheet = SheetTable.From(table);
                if (sheet.HasHeader && sheet.HeaderIsSure)
                    foreach (string name in sheet.Header.Where(n => n.Length > 0)) header.Add(TextHash.Of(name));

                foreach (var row in sheet.Rows)
                {
                    count++;
                    // The cells in any order: a moved column must not make every row different.
                    ulong hash = 0;
                    int filled = 0;
                    foreach (string cell in row)
                        if (cell.Length > 0) { hash += TextHash.Mix(TextHash.Of(cell)); filled++; }
                    if (filled == 0 || (filled == 1 && sheet.Width > 1)) continue;   // says too little

                    // A row that is there three times gives three features, so losing one of them counts.
                    int seen = rows[hash] = rows.GetValueOrDefault(hash) + 1;
                    if (seen <= MaxSameRow) features.Add(TextHash.Mix(hash + (ulong)seen));
                }
                foreach (ulong column in sheet.ColumnHashes()) columns.Add(column);
            }
            if (count < MinRows) { features.Clear(); columns.Clear(); }

            var (kept, level) = Thin(features);
            return new DocumentSketch
            {
                IsSheet = true,
                Format = format,
                ContentHash = content,
                ExtrasHash = SumOf(extras),
                Units = count,
                Features = kept,
                Level = level,
                MinHash = MinHashOf(features),
                Header = header.Order().ToArray(),
                Columns = columns.Order().ToArray(),
            };
        }

        // =================================================================
        //  Sets of hashes
        // =================================================================

        private static ulong SumOf(IEnumerable<string> items)
        {
            ulong sum = 0;
            foreach (string item in items) sum += TextHash.Of(item);   // in any order
            return sum;
        }

        private static (ulong[] Kept, int Level) Thin(HashSet<ulong> all)
        {
            var kept = all.ToArray();
            int level = 0;
            while (kept.Length > MaxFeatures) kept = Array.FindAll(kept, KeptAt(++level));
            Array.Sort(kept);
            return (kept, level);
        }

        internal static Predicate<ulong> KeptAt(int level)
        {
            ulong low = (1UL << level) - 1;
            return h => (h & low) == 0;
        }

        /// <summary>
        /// The smallest value of each of many differently shuffled copies of the set. Two sets agree on one of them
        /// about as often as they overlap, which is what lets alike documents be found without comparing every pair.
        /// </summary>
        private static ulong[] MinHashOf(HashSet<ulong> set)
        {
            if (set.Count == 0) return Array.Empty<ulong>();
            var smallest = new ulong[DocumentSketch.MinHashes];
            Array.Fill(smallest, ulong.MaxValue);
            foreach (ulong h in set)
                for (int i = 0; i < smallest.Length; i++)
                {
                    ulong v = TextHash.Mix(h ^ Seeds[i]);
                    if (v < smallest[i]) smallest[i] = v;
                }
            return smallest;
        }

        private static readonly ulong[] Seeds = Enumerable.Range(1, DocumentSketch.MinHashes).Select(i => TextHash.Mix((ulong)i * 0x9E3779B97F4A7C15)).ToArray();
    }
}
