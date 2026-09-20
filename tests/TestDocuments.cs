using System.IO;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;

namespace LumenText.Diagnostics;
internal static class TestDocuments
{
    public static Dictionary<string, string> Create(string folder)
    {
        Directory.CreateDirectory(folder); var paths = new Dictionary<string, string>();
        string Add(string name) { string path = Path.Combine(folder, name); paths[name] = path; return path; }
        var pdf = new PdfDocumentBuilder(); var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        pdf.AddPage(595, 842).AddText("Lumen PDF sample: selectable text and page boundaries.", 14, new PdfPoint(35, 700), font);
        pdf.AddPage(595, 842).AddText("Second PDF page contains the search target: ORCHID.", 14, new PdfPoint(35, 700), font);
        File.WriteAllBytes(Add("sample.pdf"), pdf.Build());

        CreateZip(Add("sample.docx"), new Dictionary<string, string>
        {
            ["word/document.xml"] = """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
            <w:p><w:r><w:t>Lumen Word document</w:t></w:r></w:p>
            <w:p><w:r><w:t xml:space="preserve">Hello </w:t></w:r><w:r><w:t>café 東京</w:t></w:r><w:r><w:tab/><w:t>Tabbed text</w:t><w:br/><w:t>Next line</w:t></w:r></w:p>
            <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Table cell</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            </w:body></w:document>
            """,
            ["word/header1.xml"] = "<w:hdr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:p><w:r><w:t>Header text</w:t></w:r></w:p></w:hdr>"
        });
        CreateZip(Add("sample.xlsx"), new Dictionary<string, string>
        {
            ["[Content_Types].xml"] = """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/></Types>
            """,
            ["_rels/.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>",
            ["xl/workbook.xml"] = "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Inventory\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/></Relationships>",
            ["xl/sharedStrings.xml"] = "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"3\" uniqueCount=\"3\"><si><t>Item</t></si><si><t>Count</t></si><si><t>Orchids</t></si></sst>",
            ["xl/worksheets/sheet1.xml"] = "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><dimension ref=\"A1:C2\"/><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c></row><row r=\"2\"><c r=\"A2\" t=\"s\"><v>2</v></c><c r=\"B2\"><v>42</v></c><c r=\"C2\" t=\"b\"><v>1</v></c></row></sheetData></worksheet>"
        });
        CreateZip(Add("sample.pptx"), new Dictionary<string, string>
        {
            ["ppt/presentation.xml"] = "<p:presentation xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId2\"/><p:sldId id=\"257\" r:id=\"rId1\"/></p:sldIdLst></p:presentation>",
            ["ppt/_rels/presentation.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"slides/slide1.xml\"/><Relationship Id=\"rId2\" Target=\"slides/slide2.xml\"/></Relationships>",
            ["ppt/slides/slide1.xml"] = "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:p><a:r><a:t>Last slide in reading order</a:t></a:r></a:p></p:sld>",
            ["ppt/slides/slide2.xml"] = "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:p><a:r><a:t>First slide in reading order</a:t></a:r></a:p></p:sld>"
        });
        CreateZip(Add("sample.odt"), new Dictionary<string, string>
        { ["content.xml"] = "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\"><office:body><office:text><text:h>OpenDocument title</text:h><text:p>Hello<text:s text:c=\"2\"/>world<text:tab/>café</text:p></office:text></office:body></office:document-content>" });
        CreateZip(Add("sample.epub"), new Dictionary<string, string>
        {
            ["META-INF/container.xml"] = "<container xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles><rootfile full-path=\"OPS/book.opf\"/></rootfiles></container>",
            ["OPS/book.opf"] = "<package xmlns=\"http://www.idpf.org/2007/opf\"><manifest><item id=\"a\" href=\"a.xhtml\"/><item id=\"b\" href=\"b.xhtml\"/></manifest><spine><itemref idref=\"b\"/><itemref idref=\"a\"/></spine></package>",
            ["OPS/a.xhtml"] = "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Hidden metadata</title></head><body><p>Last chapter.</p></body></html>",
            ["OPS/b.xhtml"] = "<!DOCTYPE html><html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>First chapter.</p><script>Not displayed.</script></body></html>"
        });
        File.WriteAllText(Add("sample.rtf"), "{\\rtf1\\ansi Lumen RTF sample.\\par Second paragraph.}", Encoding.ASCII);
        CreateZip(Add("sample.zip"), new Dictionary<string, string> { ["folder/readme.txt"] = "Archive text", ["../outside.txt"] = "Never extracted" });
        File.WriteAllBytes(Add("sample.bin"), Enumerable.Range(0, 40000).Select(i => (byte)(i % 256)).ToArray());
        return paths;
    }
    public static void CreateZip(string path, Dictionary<string, string> entries)
    {
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var pair in entries) { using var writer = new StreamWriter(zip.CreateEntry(pair.Key).Open(), new UTF8Encoding(false)); writer.Write(pair.Value); }
    }
}
