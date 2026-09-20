using System.IO.Compression;
using System.Text;
using LumenText.Core;
using LumenText.Diagnostics;
using Xunit;

namespace LumenText.Tests;
public sealed class DocumentImportTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "LumenFormats-" + Guid.NewGuid());
    private readonly Dictionary<string, string> files;
    public DocumentImportTests() => files = TestDocuments.Create(directory);
    public void Dispose() => Directory.Delete(directory, true);
    private string Text(string name)
    {
        using var doc = DocumentImport.Open(files[name], FileFormats.Inspect(files[name]).Kind);
        Assert.False(doc.IsModified); Assert.False(doc.Buffer.CanUndo); Assert.Equal(files[name], doc.ImportSourcePath);
        string text = doc.Buffer.Read(0, (int)doc.Buffer.Length); Assert.DoesNotContain('\r', text); return text;
    }
    [Fact] public void PdfReadsSelectableTextAndPages()
    { string text = Text("sample.pdf"); Assert.Contains("Page 1", text); Assert.Contains("Page 2", text); Assert.Contains("ORCHID", text); }
    [Fact] public void WordReadsRunsUnicodeTablesAndHeaders()
    { string text = Text("sample.docx"); Assert.Contains("Hello café 東京\tTabbed text\nNext line", text); Assert.Contains("Table cell", text); Assert.Contains("Header text", text); }
    [Fact] public void ExcelReadsSheetNamesStringsNumbersAndBooleans()
    { string text = Text("sample.xlsx"); Assert.Contains("Sheet: Inventory", text); Assert.Contains("Orchids\t42\tTrue", text); }
    [Fact] public void PowerPointFollowsPresentationRelationshipOrder()
    { string text = Text("sample.pptx"); Assert.True(text.IndexOf("First slide", StringComparison.Ordinal) < text.IndexOf("Last slide", StringComparison.Ordinal)); }
    [Fact] public void OpenDocumentPreservesSpacesTabsAndUnicode()
    { string text = Text("sample.odt"); Assert.Contains("Hello  world\tcafé", text); }
    [Fact] public void EpubUsesSpineOrderAndOmitsScripts()
    { string text = Text("sample.epub"); Assert.True(text.IndexOf("First chapter", StringComparison.Ordinal) < text.IndexOf("Last chapter", StringComparison.Ordinal)); Assert.DoesNotContain("Not displayed", text); Assert.DoesNotContain("Hidden metadata", text); }
    [Fact] public void ArchiveListingNeverExtractsTraversalPaths()
    { string text = Text("sample.zip"); Assert.Contains("../outside.txt", text); Assert.False(File.Exists(Path.Combine(directory, "outside.txt"))); }
    [Fact] public void ExportCannotOverwriteOriginalOrPretendToBeOffice()
    {
        string path = files["sample.docx"]; byte[] original = File.ReadAllBytes(path);
        using var doc = DocumentImport.Open(path, FileViewKind.Word); doc.Buffer.Replace(0, 0, "EDIT\n");
        Assert.Throws<IOException>(() => doc.Save(path)); Assert.Throws<IOException>(() => doc.Save(Path.Combine(directory, "another.docx")));
        string exported = Path.Combine(directory, "export.txt"); doc.Save(exported); Assert.StartsWith("EDIT\n", File.ReadAllText(exported)); Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Throws<IOException>(() => doc.Save(path));
    }
    [Fact] public void MacroEnabledWordUsesTextReaderWithoutExecutingContents()
    {
        string path = Path.Combine(directory, "sample.docm"); File.Copy(files["sample.docx"], path);
        Assert.Equal(FileViewKind.Word, FileFormats.Inspect(path).Kind); using var doc = DocumentImport.Open(path, FileViewKind.Word); Assert.True(doc.Buffer.Length > 0);
    }
    [Fact] public void CancellationStopsExtraction()
    { Assert.Throws<OperationCanceledException>(() => DocumentImport.Open(files["sample.pdf"], FileViewKind.Pdf, new CancellationToken(true))); }
    [Fact] public void XmlDoesNotLoadExternalEntities()
    {
        string path = Path.Combine(directory, "entity.docx"); TestDocuments.CreateZip(path, new() { ["word/document.xml"] = "<!DOCTYPE x [<!ENTITY secret SYSTEM 'file:///not-readable'>]><w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:p><w:t>&secret;</w:t></w:p></w:document>" });
        Assert.Throws<IOException>(() => DocumentImport.Open(path, FileViewKind.Word));
    }
    [Fact] public void OversizedXmlIsRejectedWithoutPartialImport()
    {
        string path = Path.Combine(directory, "oversized.docx"); using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        { using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()); for (int i = 0; i < 513; i++) writer.Write(new string(' ', 65536)); }
        Assert.Throws<IOException>(() => DocumentImport.Open(path, FileViewKind.Word));
    }
    [Theory] [InlineData(".c")] [InlineData(".dat")] [InlineData(".custom")]
    public void AnyTextExtensionCanBeEdited(string extension)
    {
        string path = Path.Combine(directory, "source" + extension); File.WriteAllText(path, "hello 東京", new UTF8Encoding(false));
        Assert.Equal(FileViewKind.Text, FileFormats.Inspect(path).Kind);
    }
    [Fact] public void BomlessUtf16AndLegacyTextAreDetected()
    {
        string path = Path.Combine(directory, "utf16.dat"); File.WriteAllBytes(path, new UnicodeEncoding(false, false).GetBytes("Hello Unicode text"));
        Assert.Equal(TextEncodingKind.Utf16LE, FileFormats.Inspect(path).Encoding);
        File.WriteAllBytes(path, [0x63, 0x61, 0x66, 0xe9]); Assert.Equal(TextEncodingKind.Windows1252, FileFormats.Inspect(path).Encoding);
    }
    [Fact] public void HexPreviewIsPagedAndPreservesTheSource()
    {
        string path = files["sample.bin"]; byte[] before = File.ReadAllBytes(path); Assert.Equal(FileViewKind.Binary, FileFormats.Inspect(path).Kind);
        using (var hex = new BinaryFileView(path))
        {
            Assert.Contains("0000000000000000   00 01 02 03", hex.ReadPage(0));
            Assert.Contains("0000000000004000", hex.ReadPage(BinaryFileView.PageBytes)); Assert.True(hex.ReadPage(0).Length < 100000);
            Assert.Throws<ArgumentOutOfRangeException>(() => hex.ReadPage(-1)); Assert.Throws<ArgumentOutOfRangeException>(() => hex.ReadPage(hex.Length + 1));
        }
        Assert.Equal(before, File.ReadAllBytes(path));
    }
    [Theory] [InlineData("Test10x10.xls")] [InlineData("Test10x10.xlsb")]
    public void LegacyAndBinaryWorkbooksExtractRealCells(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        byte[] original = File.ReadAllBytes(path);
        Assert.Equal(FileViewKind.Spreadsheet, FileFormats.Inspect(path).Kind);
        using var doc = DocumentImport.Open(path, FileViewKind.Spreadsheet);
        string text = doc.Buffer.Read(0, (int)doc.Buffer.Length);
        Assert.Contains("Sheet:", text); Assert.True(text.Count(c => c == '\t') >= 90); Assert.True(doc.Buffer.LineCount >= 11);
        Assert.Equal(original, File.ReadAllBytes(path));
    }
}
