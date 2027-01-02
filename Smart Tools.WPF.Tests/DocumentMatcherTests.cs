using System.IO;
using System.IO.Compression;
using System.Text;
using Smart_Tools.WPF.Controllers;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    /// <summary>Altered copies that must be found, and lookalikes that must not, through real file bytes.</summary>
    public class DocumentMatcherTests
    {
        private static readonly string[] Vocabulary =
            ("river stone market garden winter letter engine bridge silver doctor morning window paper mountain island kitchen " +
             "summer teacher station number yellow forest simple travel village corner answer basket candle danger early figure").Split(' ');

        /// <summary>Sentences that never repeat between seeds.</summary>
        private static List<string> Paragraphs(int seed, int count = 20, int words = 25)
        {
            var random = new Random(seed);
            return Enumerable.Range(0, count).Select(_ => string.Join(' ', Enumerable.Range(0, words).Select(_ => Vocabulary[random.Next(Vocabulary.Length)])) + ".").ToList();
        }

        private static byte[] Zip(params (string Name, string Xml)[] parts)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, xml) in parts)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                    writer.Write(xml);
                }
            return buffer.ToArray();
        }

        private static byte[] Docx(IEnumerable<string> paragraphs, string? picture = null)
        {
            const string ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
            var parts = new List<(string, string)>
            {
                ("word/document.xml", $"<w:document {ns}><w:body>{string.Concat(paragraphs.Select(p => $"<w:p><w:r><w:t>{p}</w:t></w:r></w:p>"))}</w:body></w:document>"),
            };
            if (picture != null) parts.Add(("word/media/image1.png", picture));
            return Zip(parts.ToArray());
        }

        private static byte[] Pdf(IEnumerable<string> paragraphs, int wordsPerLine = 9, int linesPerPage = 20)
        {
            var builder = new PdfDocumentBuilder();
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            var lines = paragraphs.SelectMany(p => p.Split(' ').Chunk(wordsPerLine).Select(w => string.Join(' ', w))).ToList();
            int number = 0;
            foreach (var chunk in lines.Chunk(linesPerPage))
            {
                var page = builder.AddPage(PageSize.A4);
                page.AddText("Quarterly report draft", 10, new PdfPoint(50, 810), font);
                for (int i = 0; i < chunk.Length; i++) page.AddText(chunk[i], 11, new PdfPoint(50, 780 - i * 25), font);
                page.AddText($"Page {++number}", 10, new PdfPoint(50, 30), font);
            }
            return builder.Build();
        }

        private static byte[] Text(IEnumerable<string> lines) => Encoding.UTF8.GetBytes(string.Join("\n", lines));

        private static byte[] Xlsx(IEnumerable<string[]> rows, string sheet = "Data")
        {
            const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
            static string Cell(string v) => double.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out _)
                ? $"<c><v>{v}</v></c>" : $"<c t=\"inlineStr\"><is><t>{v}</t></is></c>";
            return Zip(
                ("xl/workbook.xml", $"<workbook {ns} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"{sheet}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
                ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
                ("xl/worksheets/sheet1.xml", $"<worksheet {ns}><sheetData>{string.Concat(rows.Select(r => $"<row>{string.Concat(r.Select(Cell))}</row>"))}</sheetData></worksheet>"));
        }

        private static byte[] Csv(IEnumerable<string[]> rows, char separator = ',') => Text(rows.Select(r => string.Join(separator, r)));

        private static List<string[]> Orders(int seed, int count = 60)
        {
            var random = new Random(seed);
            var rows = new List<string[]> { new[] { "Order", "Customer", "Amount", "Date" } };
            for (int i = 0; i < count; i++)
                rows.Add(new[] { (seed * 1000 + i).ToString(), Vocabulary[random.Next(Vocabulary.Length)] + " " + Vocabulary[random.Next(Vocabulary.Length)],
                    (random.Next(100, 99999) / 100.0).ToString(System.Globalization.CultureInfo.InvariantCulture), $"2026-{random.Next(1, 13):00}-{random.Next(1, 29):00}" });
            return rows;
        }

        private static DocumentSketch Sketch(string name, byte[] bytes) => DocumentSketcher.Create(name, bytes) ?? throw new InvalidOperationException($"{name} was not read");

        private static double Alike(DocumentSketch a, DocumentSketch b)
        {
            double similarity = DocumentMatcher.Similarity(a, b);
            // Whatever is alike must also be found without comparing every pair.
            if (similarity >= 70) Assert.Single(DocumentMatcher.Edges(new[] { a, b }, 70, null, default));
            return similarity;
        }

        // ---------------- Texts ----------------

        [Fact]
        public void SpacingLineBreaksAndEncodingDoNotMatter_ButCaseDoes()
        {
            var text = Paragraphs(1);
            var a = Sketch("a.txt", Text(text));
            var wrapped = Sketch("b.txt", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(string.Join("\r\n\r\n", text.Select(p => p.Replace(" ", "  "))))).ToArray());
            var shouting = Sketch("c.txt", Text(text.Select(p => p.ToUpperInvariant())));

            Assert.True(DocumentMatcher.IsSame(a, wrapped));
            Assert.Equal(100, Alike(a, wrapped));
            Assert.False(DocumentMatcher.IsSame(a, shouting));
            Assert.InRange(Alike(a, shouting), 95, 99);
        }

        [Fact]
        public void WordAndItsPdfAreTheSameText_WithoutPageHeadersAndNumbers()
        {
            var text = Paragraphs(2, 40);
            Assert.InRange(Alike(Sketch("a.docx", Docx(text)), Sketch("a.pdf", Pdf(text))), 95, 99);
        }

        [Fact]
        public void AnEditedDraftIsFoundButNeverCalledTheSame()
        {
            var text = Paragraphs(3);
            var edited = text.ToList();
            edited[4] = "This paragraph was written again from the start for the second version.";
            edited.RemoveAt(10);
            edited.Insert(2, "One new sentence near the top.");
            var a = Sketch("a.docx", Docx(text));
            var b = Sketch("b.docx", Docx(edited));

            Assert.InRange(Alike(a, b), 80, 98);
            Assert.False(DocumentMatcher.IsSame(a, b));
        }

        [Fact]
        public void OneChangedNumberIsReported()
        {
            var text = Paragraphs(4);
            var a = Sketch("a.docx", Docx(text.Append("Total to pay 1,250.00 before 3 May")));
            var b = Sketch("b.docx", Docx(text.Append("Total to pay 1,350.00 before 3 May")));

            Assert.InRange(Alike(a, b), 90, 99);
            Assert.True(DocumentMatcher.Describe(b, a).HasFlag(SimilarTag.DifferentNumbers));
        }

        [Fact]
        public void SameTextWithAnotherPictureIsNotTheSameDocument()
        {
            var text = Paragraphs(5);
            var a = Sketch("a.docx", Docx(text, "picture one"));
            var b = Sketch("b.docx", Docx(text, "picture two"));

            Assert.False(DocumentMatcher.IsSame(a, b));
            Assert.Equal(99, Alike(a, b));
            Assert.Equal(SimilarTag.DifferentPictures, DocumentMatcher.Describe(b, a));
        }

        [Fact]
        public void DifferentTextsAndSharedBoilerplateDoNotMatch()
        {
            var a = Sketch("a.txt", Text(Paragraphs(6)));
            Assert.InRange(DocumentMatcher.Similarity(a, Sketch("b.txt", Text(Paragraphs(7)))), 0, 10);

            // Two letters that share the same closing paragraphs.
            var closing = Paragraphs(8, 6);
            Assert.InRange(DocumentMatcher.Similarity(
                Sketch("c.txt", Text(Paragraphs(9, 14).Concat(closing))),
                Sketch("d.txt", Text(Paragraphs(10, 14).Concat(closing)))), 0, 45);
        }

        [Fact]
        public void ShortNotesOnlyMatchWhenEqual()
        {
            Assert.Equal(0, DocumentMatcher.Similarity(Sketch("a.txt", Text(new[] { "Buy milk" })), Sketch("b.txt", Text(new[] { "Buy bread" }))));
            Assert.Equal(100, DocumentMatcher.Similarity(Sketch("a.txt", Text(new[] { "Buy milk" })), Sketch("b.txt", Text(new[] { "Buy  milk\n" }))));
            Assert.Null(DocumentSketcher.Create("empty.txt", Array.Empty<byte>()));
        }

        [Fact]
        public void LongTextsAreSampledAndStillMeasuredRight()
        {
            var text = Paragraphs(11, 1500);
            var changed = text.Select((p, i) => i % 10 == 0 ? $"replaced sentence {i} with other things to say" : p).ToList();
            var a = Sketch("a.txt", Text(text));
            var b = Sketch("b.txt", Text(changed));

            Assert.True(a.Level > 0);
            Assert.InRange(Alike(a, b), 85, 95);
        }

        [Fact]
        public void ALineSplitWordIsPutBackTogether() =>
            Assert.Equal(new[] { "the", "mountain", "is", "1.5", "km", "日", "本" }, DocumentSketcher.Words(new[] { "The moun-", "tain is 1.5 km", "日本" }));

        // ---------------- Spreadsheets ----------------

        [Fact]
        public void AWorkbookAndItsCsvExportHoldTheSameRows()
        {
            var rows = Orders(1);
            Assert.InRange(Alike(Sketch("a.xlsx", Xlsx(rows)), Sketch("a.csv", Csv(rows))), 95, 100);
            Assert.InRange(Alike(Sketch("a.csv", Csv(rows)), Sketch("b.csv", Csv(rows.Select(r => r.Select(c => c.Replace('.', ',')).ToArray()), ';'))), 95, 100);
        }

        [Fact]
        public void SortedRowsAndMovedColumnsStillMatch()
        {
            var rows = Orders(2);
            var a = Sketch("a.xlsx", Xlsx(rows));
            Assert.Equal(99, Alike(a, Sketch("b.xlsx", Xlsx(rows.Take(1).Concat(rows.Skip(1).OrderBy(r => r[1]))))));
            Assert.Equal(99, Alike(a, Sketch("c.xlsx", Xlsx(rows.Select(r => new[] { r[3], r[0], r[2], r[1] })))));
        }

        [Fact]
        public void ALaterVersionWithNewRowsMatches()
        {
            var rows = Orders(3);
            var later = rows.Select(r => r.ToArray()).ToList();
            later[5][2] = "1.23";
            later.Add(new[] { "9999", "new customer", "10.5", "2026-12-01" });
            var a = Sketch("a.xlsx", Xlsx(rows));
            var b = Sketch("b.xlsx", Xlsx(later));

            Assert.InRange(Alike(a, b), 95, 99);
            Assert.False(DocumentMatcher.IsSame(a, b));
        }

        [Fact]
        public void OneRecalculatedColumnStillMatches()
        {
            var rows = Orders(4);
            var updated = rows.Select((r, i) => i == 0 ? r : new[] { r[0], r[1], (i * 3.7).ToString(System.Globalization.CultureInfo.InvariantCulture), r[3] });
            Assert.InRange(Alike(Sketch("a.xlsx", Xlsx(rows)), Sketch("b.xlsx", Xlsx(updated))), 70, 95);
        }

        [Fact]
        public void TheSameTemplateWithOtherDataDoesNotMatch()
        {
            Assert.InRange(DocumentMatcher.Similarity(Sketch("may.xlsx", Xlsx(Orders(5))), Sketch("june.xlsx", Xlsx(Orders(6)))), 0, 10);

            // Attendance: the same people and the same few answers, but on other days.
            static List<string[]> Attendance(int seed)
            {
                var random = new Random(seed);
                return new List<string[]> { new[] { "Name", "Mon", "Tue", "Wed", "Thu", "Fri", "Hours" } }
                    .Concat(Vocabulary.Select(n => Enumerable.Range(0, 5).Select(_ => random.Next(2) == 0 ? "yes" : "no").Prepend(n).Append(random.Next(10, 40).ToString()).ToArray())).ToList();
            }
            Assert.InRange(DocumentMatcher.Similarity(Sketch("w1.xlsx", Xlsx(Attendance(1))), Sketch("w2.xlsx", Xlsx(Attendance(2)))), 0, 40);
        }

        [Fact]
        public void OtherColumnNamesMeanAnotherTable()
        {
            var numbers = Enumerable.Range(1, 40).Select(i => new[] { i.ToString(), (i * 2).ToString() }).ToList();
            var a = Sketch("a.csv", Csv(numbers.Prepend(new[] { "Item", "Price" })));
            var b = Sketch("b.csv", Csv(numbers.Prepend(new[] { "Room", "Guests" })));
            Assert.Equal(0, DocumentMatcher.Similarity(a, b));
        }

        [Fact]
        public void EmptyTemplatesOfDifferentKindsDoNotMatch() =>
            Assert.Equal(0, DocumentMatcher.Similarity(Sketch("a.csv", Csv(new[] { new[] { "Name", "Age" } })), Sketch("b.csv", Csv(new[] { new[] { "Name", "Town" } }))));

        [Fact]
        public void CellChangesAreCounted()
        {
            static IReadOnlyList<DocumentTable> Table(IEnumerable<string[]> rows) => DocumentSketcher.ReadTables("a.csv", Csv(rows))!.Value.Tables;
            var rows = Orders(7);
            var later = rows.Select(r => r.ToArray()).ToList();
            later[3][2] = "1.11";
            later[9][1] = "someone else";
            later.RemoveAt(20);
            later.Add(new[] { "9998", "new", "1", "2026-01-01" });
            later.Add(new[] { "9999", "new", "2", "2026-01-01" });

            Assert.Equal(new SheetChanges(2, 2, 1), SheetChanges.Between(Table(rows), Table(later)));
            Assert.False(SheetChanges.Between(Table(rows), Table(rows.Take(1).Concat(rows.Skip(1).Reverse()))).Any);
        }

        [Theory]
        [InlineData("1.50", "1.5")]
        [InlineData("0.30000000000000004", "0.3")]
        [InlineData("007", "007")]
        [InlineData("12345678901234567890", "12345678901234567890")]
        [InlineData(" TRUE ", "true")]
        [InlineData("-0", "0")]
        [InlineData("2026-01-02", "2026-01-02")]
        public void ValuesAreWrittenOneWay(string value, string expected) => Assert.Equal(expected, SheetTable.Canonical(value));

        [Fact]
        public void QuotedCsvCells()
        {
            var rows = DelimitedText.Parse("a;\"b;1\";\"say \"\"hi\"\"\"\r\nc;\"two\nlines\";1,5\r\n").Rows;
            Assert.Equal(new[] { "a", "b;1", "say \"hi\"" }, rows[0].Select(c => c.Value));
            Assert.Equal(new[] { "c", "two lines", "1.5" }, rows[1].Select(c => c.Value));
        }

        // ---------------- Cache and size ----------------

        [Fact]
        public void ASketchSurvivesTheCache()
        {
            var a = Sketch("a.xlsx", Xlsx(Orders(8)));
            using var buffer = new MemoryStream();
            using (var w = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true)) a.Write(w);
            buffer.Position = 0;
            var b = DocumentSketch.Read(new BinaryReader(buffer));

            Assert.Equal(buffer.Length, buffer.Position);
            Assert.True(DocumentMatcher.IsSame(a, b));
            Assert.Equal(a.Features, b.Features);
            Assert.Equal(a.Header, b.Header);
            Assert.Equal(a.Columns, b.Columns);
        }

        [Fact]
        public void OnlyTheRealPairIsFoundAmongMany()
        {
            var docs = Enumerable.Range(100, 300).Select(i => (DocumentSketch?)Sketch($"{i}.txt", Text(Paragraphs(i, 8)))).ToList();
            docs.Add(Sketch("copy.txt", Text(Paragraphs(150, 8).Append("signed by the author"))));
            docs.Add(null);

            var edge = Assert.Single(DocumentMatcher.Edges(docs, 70, null, default));
            Assert.Equal((50, 300), (edge.A, edge.B));
            Assert.Equal(edge, Assert.Single(DocumentMatcher.Edges(docs, 70, null, default, own: 51)));
            Assert.Empty(DocumentMatcher.Edges(docs, 70, null, default, own: 50));   // both from earlier scans
        }
    }
}
