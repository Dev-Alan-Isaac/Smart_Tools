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
    public class DocumentTextTests
    {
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

        private static string[] Lines(string fileName, byte[] bytes)
        {
            var result = DocumentText.Read(fileName, bytes)!;
            Assert.Equal(DocumentTextProblem.None, result.Problem);
            return result.Lines!;
        }

        [Fact]
        public void PlainTextTypesAreNotDocuments()
        {
            Assert.Null(DocumentText.Read("a.csv", new byte[] { 65 }));
            Assert.Null(DocumentText.Read("a.json", new byte[] { 65 }));
            Assert.Null(DocumentText.Read("a.txt", new byte[] { 65 }));
        }

        [Fact]
        public void WordParagraphsAndTableRows()
        {
            const string ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
            var docx = Zip(("word/document.xml",
                $"<w:document {ns}><w:body><w:p><w:r><w:t xml:space=\"preserve\">Hello </w:t></w:r><w:r><w:t>world</w:t></w:r></w:p>" +
                "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>b</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>"));

            Assert.Equal(new[] { "Hello world", "a | b" }, Lines("x.docx", docx));
        }

        [Fact]
        public void ExcelSharedStringsGapsDatesAndFormulas()
        {
            const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
            var xlsx = Zip(
                ("xl/workbook.xml", $"<workbook {ns} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Data\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
                ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
                ("xl/sharedStrings.xml", $"<sst {ns}><si><t>Name</t></si></sst>"),
                ("xl/styles.xml", $"<styleSheet {ns}><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/></cellXfs></styleSheet>"),
                ("xl/worksheets/sheet1.xml", $"<worksheet {ns}><sheetData><row><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"C1\" s=\"1\"><v>45292</v></c></row>" +
                    "<row><c r=\"A2\"><f>1+1</f><v>2</v></c></row></sheetData></worksheet>"));

            Assert.Equal(new[] { "=== Sheet: Data ===", "Name |  | 2024-01-01", "2 {=1+1}" }, Lines("x.xlsx", xlsx));
        }

        [Fact]
        public void PowerPointSlidesInOrder()
        {
            const string p = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";
            const string a = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";
            var pptx = Zip(
                ("ppt/presentation.xml", $"<p:presentation {p} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId2\"/></p:sldIdLst></p:presentation>"),
                ("ppt/_rels/presentation.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId2\" Target=\"slides/slide1.xml\"/></Relationships>"),
                ("ppt/slides/slide1.xml", $"<p:sld {p} {a}><a:p><a:r><a:t>Title</a:t></a:r></a:p></p:sld>"));

            Assert.Equal(new[] { "=== Slide 1 ===", "Title" }, Lines("x.pptx", pptx));
        }

        [Fact]
        public void OpenDocumentParagraphsAndSheetRows()
        {
            var ods = Zip(("content.xml",
                "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\">" +
                "<office:body><text:p>Hi<text:s/>there</text:p><table:table table:name=\"S1\"><table:table-row><table:table-cell><text:p>1</text:p></table:table-cell>" +
                "<table:table-cell><text:p>2</text:p></table:table-cell><table:table-cell table:number-columns-repeated=\"1000\"/></table:table-row></table:table></office:body></office:document-content>"));

            Assert.Equal(new[] { "Hi there", "=== Table: S1 ===", "1 | 2" }, Lines("x.ods", ods));
        }

        [Fact]
        public void PdfTextByPage_AndAPageWithoutTextIsReported()
        {
            var builder = new PdfDocumentBuilder();
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            var page = builder.AddPage(PageSize.A4);
            page.AddText("First line", 12, new PdfPoint(50, 700), font);
            page.AddText("Second line", 12, new PdfPoint(50, 670), font);

            Assert.Equal(new[] { "=== Page 1 ===", "First line", "Second line" }, Lines("x.pdf", builder.Build()));

            var blank = new PdfDocumentBuilder();
            blank.AddPage(PageSize.A4);
            Assert.Equal(DocumentTextProblem.NoText, DocumentText.Read("x.pdf", blank.Build())!.Problem);
        }

        [Fact]
        public void UnreadableDocumentsSayWhy()
        {
            var ole = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0 };
            Assert.Equal(DocumentTextProblem.OldFormat, DocumentText.Read("x.xls", ole)!.Problem);
            Assert.Equal(DocumentTextProblem.Protected, DocumentText.Read("x.xlsx", ole)!.Problem);
            Assert.Equal(DocumentTextProblem.Damaged, DocumentText.Read("x.docx", new byte[] { 1, 2, 3 })!.Problem);
        }

        [Fact]
        public void OnlyMinifiedJsonIsLaidOut()
        {
            string minified = "{\"items\":[" + string.Join(",", Enumerable.Range(0, 60).Select(i => $"{{\"n\":{i},\"t\":\"café\"}}")) + "]}";
            string laid = DocumentText.LayOutMinifiedJson("a.json", minified);

            Assert.Contains("\n", laid);
            Assert.Contains("café", laid);
            Assert.Equal("{\"a\":1}", DocumentText.LayOutMinifiedJson("a.json", "{\"a\":1}"));
            Assert.Equal(minified, DocumentText.LayOutMinifiedJson("a.txt", minified));
        }
    }
}
