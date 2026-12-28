using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Why a document's text could not be read (the files are then compared byte for byte).</summary>
    public enum DocumentTextProblem
    {
        None,
        Protected,   // password
        NoText,      // e.g. a scanned PDF: pictures of pages
        Damaged,
        OldFormat,   // .doc / .xls / .ppt
        TooLarge,    // unpacks to more text than is worth comparing
    }

    /// <summary>The lines of a document, or the reason there are none.</summary>
    public sealed record DocumentTextResult(string Kind, string[]? Lines, DocumentTextProblem Problem)
    {
        /// <summary>The sheets of a spreadsheet, cell by cell; only filled when asked for.</summary>
        public IReadOnlyList<DocumentTable> Tables { get; init; } = Array.Empty<DocumentTable>();

        /// <summary>
        /// What the text doesn't show, one entry each: pictures, charts, comments, macros, tracked changes, formulas.
        /// Two files with equal text but different extras are not the same document. Only filled when asked for.
        /// </summary>
        public IReadOnlyList<string> Extras { get; init; } = Array.Empty<string>();
    }

    /// <summary>One spreadsheet cell: what it shows, and its formula ("" when it has none).</summary>
    public readonly record struct DocumentCell(string Value, string Formula = "")
    {
        /// <summary>A changed formula counts even when the result is the same.</summary>
        public string Text => Formula.Length > 0 ? $"{Value} {{={Formula}}}" : Value;
    }

    public sealed record DocumentTable(string Name, List<DocumentCell[]> Rows);

    /// <summary>
    /// The readable text of Word, Excel, PowerPoint, OpenDocument and PDF files as lines, so File
    /// Differences can compare them like text files. Formatting and pictures are not part of it.
    /// No WPF types.
    /// </summary>
    public static class DocumentText
    {
        private const int MaxChars = 32 * 1024 * 1024;
        private const int MaxRepeatedCells = 64;

        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
        private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
        private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

        private sealed class TooMuchText : Exception { }

        private sealed class Lines
        {
            private readonly List<string> _lines = new();
            private long _chars;

            public void Add(string line)
            {
                _chars += line.Length + 1;
                if (_chars > MaxChars) throw new TooMuchText();
                _lines.Add(line);
            }

            public string[] ToArray() => _lines.ToArray();

            // Kept only for callers that compare cells and extras.
            public bool Structure { get; init; }
            public List<DocumentTable> Tables { get; } = new();
            public List<string> Extras { get; } = new();

            public void StartTable(string kind, string? name)
            {
                Add($"=== {kind}: {name} ===");
                if (Structure) Tables.Add(new DocumentTable(name ?? "", new()));
            }

            /// <summary>One row; empty cells at its end, and empty rows, are left out.</summary>
            public void AddRow(List<DocumentCell> cells)
            {
                while (cells.Count > 0 && cells[^1].Text.Length == 0) cells.RemoveAt(cells.Count - 1);
                if (cells.Count == 0) return;
                Add(string.Join(" | ", cells.Select(c => c.Text)));
                if (Structure) Tables[^1].Rows.Add(cells.ToArray());
            }

            public void Extra(string what)
            {
                if (Structure) Extras.Add(what);
            }
        }

        /// <summary>
        /// Plain text from bytes. A BOM decides the encoding first (UTF-8/16/32); only then is a NUL byte taken as
        /// "binary" (null): the other order treats every UTF-16 file as binary. Without a BOM: UTF-8, or Latin-1 when
        /// that turns into lots of replacement characters (old Windows-1252 text).
        /// </summary>
        public static (string Text, string EncodingName)? Decode(byte[] bytes)
        {
            var (encoding, bomLength, name) = DetectBom(bytes);
            if (encoding != null) return (encoding.GetString(bytes, bomLength, bytes.Length - bomLength), name);
            if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, SniffBytes)) >= 0) return null;

            string text = new UTF8Encoding(false, false).GetString(bytes);
            return text.AsSpan().Count('\uFFFD') > Math.Max(8, text.Length / 200)
                ? (Encoding.Latin1.GetString(bytes), "ANSI (Latin-1)")
                : (text, "UTF-8");
        }

        private const int SniffBytes = 8192;

        private static (Encoding? Encoding, int BomLength, string Name) DetectBom(byte[] b)
        {
            if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xFE && b[2] == 0 && b[3] == 0) return (new UTF32Encoding(false, true), 4, "UTF-32 LE");
            if (b.Length >= 4 && b[0] == 0 && b[1] == 0 && b[2] == 0xFE && b[3] == 0xFF) return (new UTF32Encoding(true, true), 4, "UTF-32 BE");
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return (new UTF8Encoding(false), 3, "UTF-8 BOM");
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return (new UnicodeEncoding(false, true), 2, "UTF-16 LE");
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return (new UnicodeEncoding(true, true), 2, "UTF-16 BE");
            return (null, 0, "");
        }

        /// <summary>"Word", "Excel", "PDF"... for a file this class reads; null for any other.</summary>
        public static string? KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".docx" or ".docm" or ".dotx" or ".doc" => "Word",
            ".xlsx" or ".xlsm" or ".xltx" or ".xls" => "Excel",
            ".pptx" or ".pptm" or ".ppsx" or ".ppt" => "PowerPoint",
            ".odt" or ".ods" or ".odp" => "OpenDocument",
            ".pdf" => "PDF",
            _ => null,
        };

        /// <summary>Null when the file is not one of the document types (read it as text instead).</summary>
        public static DocumentTextResult? Read(string path, byte[] bytes, CancellationToken token = default) => Read(path, bytes, false, token);

        /// <param name="structure">Also fill <see cref="DocumentTextResult.Tables"/> and <see cref="DocumentTextResult.Extras"/>.</param>
        public static DocumentTextResult? Read(string path, byte[] bytes, bool structure, CancellationToken token)
        {
            if (KindOf(path) is not string kind) return null;

            DocumentTextResult Failed(DocumentTextProblem problem) => new(kind, null, problem);

            // Old binary Office files, and password-protected new ones, are both "OLE" containers.
            bool ole = bytes.Length >= 4 && bytes[0] == 0xD0 && bytes[1] == 0xCF && bytes[2] == 0x11 && bytes[3] == 0xE0;
            if (ole)
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                return Failed(ext is ".doc" or ".xls" or ".ppt" ? DocumentTextProblem.OldFormat : DocumentTextProblem.Protected);
            }

            try
            {
                var lines = new Lines { Structure = structure };
                if (kind == "PDF") ReadPdf(bytes, lines, token);
                else
                {
                    using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                    switch (kind)
                    {
                        case "Word": ReadWord(zip, lines, token); break;
                        case "Excel": ReadExcel(zip, lines, token); break;
                        case "PowerPoint": ReadPowerPoint(zip, lines, token); break;
                        default: ReadOpenDocument(zip, lines, token); break;
                    }
                    if (structure) ReadExtraParts(zip, lines);
                }
                var all = lines.ToArray();
                // A scanned PDF still has its "Page n" headings, so look for anything else.
                return all.All(l => l.Length == 0 || l.StartsWith("=== ", StringComparison.Ordinal))
                    ? Failed(DocumentTextProblem.NoText)
                    : new DocumentTextResult(kind, all, DocumentTextProblem.None) { Tables = lines.Tables, Extras = lines.Extras };
            }
            catch (TooMuchText) { return Failed(DocumentTextProblem.TooLarge); }
            catch (PdfDocumentEncryptedException) { return Failed(DocumentTextProblem.Protected); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return Failed(DocumentTextProblem.Damaged); }   // any broken file: compared by bytes
        }

        /// <summary>
        /// A JSON file written on one huge line, laid out one value per line; anything else is
        /// returned as it was (a normally formatted file keeps its own line numbers).
        /// </summary>
        public static string LayOutMinifiedJson(string path, string text)
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || text.Length < 200) return text;
            int breaks = text.AsSpan().Count('\n');
            if (text.Length / (breaks + 1) < 200) return text;
            try
            {
                using var json = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                using var buffer = new MemoryStream();
                using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                    json.RootElement.WriteTo(writer);
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
            catch (JsonException)
            {
                return text;
            }
        }

        // =================================================================
        //  PDF
        // =================================================================

        private static void ReadPdf(byte[] bytes, Lines lines, CancellationToken token)
        {
            using var pdf = PdfDocument.Open(bytes);
            foreach (var page in pdf.GetPages())
            {
                token.ThrowIfCancellationRequested();
                lines.Add($"=== Page {page.Number} ===");
                foreach (string line in ContentOrderTextExtractor.GetText(page).Split('\n'))
                {
                    string clean = line.TrimEnd();
                    if (clean.Length > 0) lines.Add(clean);
                }
                if (!lines.Structure) continue;
                foreach (var image in page.GetImages())
                    lines.Extra($"image {image.WidthInSamples}x{image.HeightInSamples} {image.RawBytes.Length}");
            }
            lines.Extra($"pages {pdf.NumberOfPages}");
        }

        /// <summary>Pictures, charts, embedded files, comments and macros, told apart by the checksum the zip already holds.</summary>
        private static void ReadExtraParts(ZipArchive zip, Lines lines)
        {
            foreach (var entry in zip.Entries)
                if (Regex.IsMatch(entry.FullName, @"(^|/)(media|embeddings|charts|Pictures|Object [^/]*)/|(^|/)(comments[^/]*\.xml|threadedComments/.*|vbaProject\.bin)$")
                    && !entry.FullName.EndsWith('/') && !entry.FullName.Contains("/_rels/"))
                    lines.Extra($"part {entry.Crc32:X8} {entry.Length}");
        }

        // =================================================================
        //  Office files (zips of XML)
        // =================================================================

        private static XDocument? Part(ZipArchive zip, string name)
        {
            var entry = zip.GetEntry(name);
            if (entry == null) return null;
            if (entry.Length > 4L * MaxChars) throw new TooMuchText();
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }

        private static void ReadWord(ZipArchive zip, Lines lines, CancellationToken token)
        {
            var body = Part(zip, "word/document.xml")?.Root?.Element(W + "body")
                       ?? throw new InvalidDataException("No document part.");
            WordBlocks(body, lines, token);
            if (lines.Structure)
                foreach (var change in body.Descendants().Where(e => e.Name == W + "ins" || e.Name == W + "del"))
                    lines.Extra($"tracked {change.Name.LocalName} {change.Value}");

            var extra = zip.Entries.Select(e => e.FullName)
                .Where(n => Regex.IsMatch(n, @"^word/(header\d*|footer\d*|footnotes|endnotes)\.xml$"))
                .Order(StringComparer.Ordinal);
            foreach (string name in extra)
            {
                if (Part(zip, name)?.Root is not { } root) continue;
                if (!root.Descendants(W + "t").Any(t => t.Value.Trim().Length > 0)) continue;
                lines.Add($"=== {Path.GetFileNameWithoutExtension(name)} ===");
                WordBlocks(root, lines, token);
            }
        }

        private static void WordBlocks(XElement parent, Lines lines, CancellationToken token)
        {
            foreach (var element in parent.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (element.Name == W + "p")
                {
                    foreach (string line in WordParagraph(element).Split('\n')) lines.Add(line);
                }
                else if (element.Name == W + "tbl")
                {
                    foreach (var row in element.Elements(W + "tr"))
                        lines.Add(string.Join(" | ", row.Elements(W + "tc")
                            .Select(cell => string.Join(" ", cell.Descendants(W + "p").Select(WordParagraph)).Replace('\n', ' '))));
                }
                else WordBlocks(element, lines, token);   // content controls, footnotes...
            }
        }

        private static string WordParagraph(XElement paragraph)
        {
            var sb = new StringBuilder();
            foreach (var e in paragraph.Descendants())
            {
                if (e.Ancestors(Mc + "Fallback").Any()) continue;   // the same text boxes a second time
                if (e.Name == W + "t") sb.Append(e.Value);
                else if (e.Name == W + "tab" && e.Parent?.Name == W + "r") sb.Append('\t');
                else if (e.Name == W + "br") sb.Append('\n');
            }
            return sb.ToString();
        }

        private static Dictionary<string, string> Relations(ZipArchive zip, string relsPart, string folder) =>
            Part(zip, relsPart)?.Root?.Elements(Rel + "Relationship").ToDictionary(
                r => (string?)r.Attribute("Id") ?? "",
                r =>
                {
                    string target = (string?)r.Attribute("Target") ?? "";
                    return target.StartsWith('/') ? target.TrimStart('/') : folder + target;
                }) ?? new Dictionary<string, string>();

        private static void ReadExcel(ZipArchive zip, Lines lines, CancellationToken token)
        {
            var workbook = Part(zip, "xl/workbook.xml")?.Root ?? throw new InvalidDataException("No workbook part.");
            var relations = Relations(zip, "xl/_rels/workbook.xml.rels", "xl/");
            var shared = Part(zip, "xl/sharedStrings.xml")?.Root?.Elements(S + "si").Select(RichText).ToList() ?? new List<string>();
            var dateStyles = DateStyles(Part(zip, "xl/styles.xml")?.Root);
            bool from1904 = (string?)workbook.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true";

            foreach (var sheet in workbook.Element(S + "sheets")?.Elements(S + "sheet") ?? Enumerable.Empty<XElement>())
            {
                lines.StartTable("Sheet", (string?)sheet.Attribute("name"));
                if (!relations.TryGetValue((string?)sheet.Attribute(R + "id") ?? "", out string? part)) continue;

                foreach (var row in Part(zip, part)?.Root?.Element(S + "sheetData")?.Elements(S + "row") ?? Enumerable.Empty<XElement>())
                {
                    token.ThrowIfCancellationRequested();
                    var cells = new List<DocumentCell>();
                    foreach (var cell in row.Elements(S + "c"))
                    {
                        int column = ColumnOf((string?)cell.Attribute("r"), cells.Count);
                        while (cells.Count < column) cells.Add(new DocumentCell(""));
                        cells.Add(CellOf(cell, shared, dateStyles, from1904));
                    }
                    // No row numbers: one inserted row must not make every later row "changed".
                    lines.AddRow(cells);
                }
            }
        }

        private static string RichText(XElement item) =>
            string.Concat(item.Descendants(S + "t").Where(t => t.Parent?.Name != S + "rPh").Select(t => t.Value));

        /// <summary>"C7" → 2. Without a reference the cell follows the one before it.</summary>
        private static int ColumnOf(string? reference, int fallback)
        {
            int column = 0;
            foreach (char c in reference ?? "")
            {
                if (c is < 'A' or > 'Z' || column > 16_384) break;
                column = column * 26 + (c - 'A' + 1);
            }
            return column is > 0 and <= 16_384 ? column - 1 : fallback;
        }

        private static DocumentCell CellOf(XElement cell, List<string> shared, HashSet<int> dateStyles, bool from1904)
        {
            string type = (string?)cell.Attribute("t") ?? "";
            string value = cell.Element(S + "v")?.Value ?? "";

            if (type == "s")
                value = int.TryParse(value, out int i) && i >= 0 && i < shared.Count ? shared[i] : value;
            else if (type == "inlineStr")
                value = cell.Element(S + "is") is { } inline ? RichText(inline) : "";
            else if (type == "b")
                value = value == "1" ? "TRUE" : "FALSE";
            else if (type.Length == 0 && int.TryParse((string?)cell.Attribute("s"), out int style) && dateStyles.Contains(style)
                     && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double serial))
                value = DateText(serial, from1904);

            static string OneLine(string s) => s.Replace("\r", "").Replace('\n', ' ');
            return new DocumentCell(OneLine(value), OneLine(cell.Element(S + "f")?.Value ?? ""));
        }

        private static string DateText(double serial, bool from1904)
        {
            if (serial is < 0 or > 2_958_465) return serial.ToString(CultureInfo.InvariantCulture);
            var date = DateTime.FromOADate(from1904 && serial >= 1 ? Math.Min(serial + 1462, 2_958_465) : serial);
            string format = serial < 1 ? "HH:mm:ss" : date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss";
            return date.ToString(format, CultureInfo.InvariantCulture);
        }

        /// <summary>The cell style numbers that show a number as a date or time.</summary>
        private static HashSet<int> DateStyles(XElement? styles)
        {
            var result = new HashSet<int>();
            if (styles == null) return result;

            var custom = new HashSet<int>();
            foreach (var format in styles.Element(S + "numFmts")?.Elements(S + "numFmt") ?? Enumerable.Empty<XElement>())
            {
                // Quoted words, [colours] and escaped characters are not date letters.
                string code = Regex.Replace((string?)format.Attribute("formatCode") ?? "", "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "");
                if (code.IndexOfAny(new[] { 'y', 'm', 'd', 'h', 's', 'Y', 'M', 'D', 'H', 'S' }) >= 0 && int.TryParse((string?)format.Attribute("numFmtId"), out int id))
                    custom.Add(id);
            }

            int index = 0;
            foreach (var xf in styles.Element(S + "cellXfs")?.Elements(S + "xf") ?? Enumerable.Empty<XElement>())
            {
                int.TryParse((string?)xf.Attribute("numFmtId"), out int id);
                if (id is (>= 14 and <= 22) or (>= 45 and <= 47) || custom.Contains(id)) result.Add(index);
                index++;
            }
            return result;
        }

        private static void ReadPowerPoint(ZipArchive zip, Lines lines, CancellationToken token)
        {
            var presentation = Part(zip, "ppt/presentation.xml")?.Root ?? throw new InvalidDataException("No presentation part.");
            var relations = Relations(zip, "ppt/_rels/presentation.xml.rels", "ppt/");
            int number = 0;
            foreach (var id in presentation.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? Enumerable.Empty<XElement>())
            {
                token.ThrowIfCancellationRequested();
                lines.Add($"=== Slide {++number} ===");
                if (!relations.TryGetValue((string?)id.Attribute(R + "id") ?? "", out string? part)) continue;
                foreach (var paragraph in Part(zip, part)?.Root?.Descendants(A + "p") ?? Enumerable.Empty<XElement>())
                {
                    string line = string.Concat(paragraph.Descendants(A + "t").Select(t => t.Value));
                    if (line.Length > 0) lines.Add(line);
                }
            }
        }

        private static void ReadOpenDocument(ZipArchive zip, Lines lines, CancellationToken token)
        {
            OpenBlocks(Part(zip, "content.xml")?.Root ?? throw new InvalidDataException("No content part."), lines, token);
        }

        private static void OpenBlocks(XElement parent, Lines lines, CancellationToken token)
        {
            foreach (var element in parent.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (element.Name == Text + "p" || element.Name == Text + "h")
                {
                    foreach (string line in OpenParagraph(element).Split('\n')) lines.Add(line);
                }
                else if (element.Name == Table + "table")
                {
                    lines.StartTable("Table", (string?)element.Attribute(Table + "name"));
                    foreach (var row in element.Descendants(Table + "table-row"))
                    {
                        var cells = new List<DocumentCell>();
                        foreach (var cell in row.Elements().Where(c => c.Name == Table + "table-cell" || c.Name == Table + "covered-table-cell"))
                        {
                            string value = string.Join(" ", cell.Elements(Text + "p").Select(OpenParagraph)).Replace('\n', ' ');
                            int.TryParse((string?)cell.Attribute(Table + "number-columns-repeated"), out int repeat);
                            for (int i = 0; i < Math.Clamp(repeat, 1, MaxRepeatedCells); i++) cells.Add(new DocumentCell(value));
                            if ((string?)cell.Attribute(Table + "formula") is { } formula) lines.Extra($"formula {formula}");
                        }
                        lines.AddRow(cells);
                    }
                }
                else OpenBlocks(element, lines, token);
            }
        }

        private static string OpenParagraph(XElement paragraph)
        {
            var sb = new StringBuilder();
            void Walk(XElement e)
            {
                foreach (var node in e.Nodes())
                {
                    if (node is XText text) sb.Append(text.Value);
                    else if (node is XElement child)
                    {
                        if (child.Name == Text + "s")
                        {
                            int.TryParse((string?)child.Attribute(Text + "c"), out int count);
                            sb.Append(' ', Math.Clamp(count, 1, 1000));
                        }
                        else if (child.Name == Text + "tab") sb.Append('\t');
                        else if (child.Name == Text + "line-break") sb.Append('\n');
                        else Walk(child);
                    }
                }
            }
            Walk(paragraph);
            return sb.ToString();
        }
    }
}
