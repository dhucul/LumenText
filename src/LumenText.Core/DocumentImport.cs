using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ExcelDataReader;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace LumenText.Core;
public static class DocumentImport
{
    public const long MaxSourceBytes = 128L * 1024 * 1024;
    public const int MaxTextCharacters = 16 * 1024 * 1024;
    public const long MaxExpandedBytes = 256L * 1024 * 1024;
    public const long MaxXmlBytes = 32L * 1024 * 1024;

    public static TextFileDocument Open(string path, FileViewKind kind, CancellationToken cancellation = default, IProgress<double>? progress = null)
    {
        if (new FileInfo(path).Length > MaxSourceBytes) throw new IOException("PDF and Office text extraction is limited to 128 MiB source files. Open this file in the read-only hex view to inspect its bytes.");
        cancellation.ThrowIfCancellationRequested(); var before = FileStamp.Read(path);
        string description = kind switch
        {
            FileViewKind.Pdf => "PDF text • page layout and scanned images are not included",
            FileViewKind.Word => "Word text • original formatting and images are not included",
            FileViewKind.Spreadsheet => "Workbook values • sheets separated by headings; cells separated by tabs; formulas are not recalculated",
            FileViewKind.Presentation => "Presentation text • slide layout and images are not included",
            FileViewKind.OpenDocument => "OpenDocument text • original layout is not included",
            FileViewKind.Ebook => "EPUB text • chapters follow the book's reading order",
            FileViewKind.Archive => "ZIP directory • file names and sizes only; no files are extracted",
            _ => throw new NotSupportedException("This format does not support text extraction.")
        };
        return TextFileDocument.Import(path, description, destination =>
        {
            using var writer = new LimitedTextWriter(destination, cancellation) { NewLine = "\n" };
            try
            {
                switch (kind)
                {
                    case FileViewKind.Pdf: ReadPdf(path, writer, cancellation, progress); break;
                    case FileViewKind.Spreadsheet: ReadWorkbook(path, writer, cancellation); break;
                    case FileViewKind.Archive:
                        using (var zip = ZipFile.OpenRead(path))
                        {
                            if (zip.Entries.Count > 10000) throw new IOException("The archive contains more than 10,000 entries.");
                            writer.WriteLine("Path\tUncompressed bytes\tCompressed bytes");
                            foreach (var entry in zip.Entries) { cancellation.ThrowIfCancellationRequested(); writer.WriteLine($"{entry.FullName}\t{entry.Length}\t{entry.CompressedLength}"); }
                        }
                        break;
                    case FileViewKind.Word: case FileViewKind.Presentation: case FileViewKind.OpenDocument: case FileViewKind.Ebook:
                        ReadPackage(path, kind, writer, cancellation); break;
                }
                cancellation.ThrowIfCancellationRequested();
                if (FileStamp.Read(path) != before) throw new IOException("The source changed during extraction. Open it again.");
            }
            catch (OperationCanceledException) { throw; }
            catch (IOException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            { throw new IOException("The document could not be read. It may be damaged, encrypted or unsupported. " + ex.Message, ex); }
        });
    }

    private static void ReadPdf(string path, TextWriter writer, CancellationToken token, IProgress<double>? progress)
    {
        using var document = PdfDocument.Open(path);
        bool any = false;
        for (int i = 1; i <= document.NumberOfPages; i++)
        {
            token.ThrowIfCancellationRequested();
            string text = ContentOrderTextExtractor.GetText(document.GetPage(i));
            writer.WriteLine($"── Page {i} ──"); writer.WriteLine(TextFileDocument.Normalize(text)); writer.WriteLine();
            any |= !string.IsNullOrWhiteSpace(text); progress?.Report((double)i / document.NumberOfPages);
        }
        if (!any) writer.WriteLine("[No selectable text was found. This may be a scanned PDF; OCR is not included.]");
    }

    private static void ReadWorkbook(string path, TextWriter writer, CancellationToken token)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> head = stackalloc byte[2]; input.ReadExactly(head); input.Position = 0;
        if (head.SequenceEqual("PK"u8)) { using var package = new ZipArchive(input, ZipArchiveMode.Read, true); ValidatePackage(package); input.Position = 0; }
        using var reader = ExcelReaderFactory.CreateReader(input);
        do
        {
            token.ThrowIfCancellationRequested(); writer.WriteLine($"── Sheet: {reader.Name} ──");
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    if (i > 0) writer.Write('\t');
                    object? value = reader.GetValue(i);
                    string text = value switch { DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => value?.ToString() ?? "" };
                    if (text.IndexOfAny(['\t', '\r', '\n', '"']) >= 0) writer.Write('"' + TextFileDocument.Normalize(text).Replace("\"", "\"\"") + '"');
                    else writer.Write(text);
                }
                writer.WriteLine();
            }
            writer.WriteLine();
        } while (reader.NextResult());
    }

    public static void ValidatePackage(ZipArchive zip)
    {
        if (zip.Entries.Count > 10000) throw new IOException("This archive contains more than 10,000 entries.");
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && entry.Length > MaxXmlBytes) throw new IOException("A document XML section exceeds the 32 MiB extraction limit.");
            if (entry.Length > MaxExpandedBytes || total > MaxExpandedBytes - entry.Length) throw new IOException("This document expands beyond the 256 MiB extraction limit.");
            total += entry.Length;
        }
    }
    private static XDocument Xml(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxXmlBytes) throw new IOException("A document section exceeds the 32 MiB XML limit.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxXmlBytes, IgnoreComments = true });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
    private static ZipArchiveEntry Entry(ZipArchive zip, string path) => zip.GetEntry(path) ?? throw new IOException("Missing document part: " + path);
    private static void ReadPackage(string path, FileViewKind kind, TextWriter writer, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read); ValidatePackage(zip);
        switch (kind)
        {
            case FileViewKind.Word:
                WriteOfficeParagraphs(Xml(Entry(zip, "word/document.xml")), writer, token, "http://schemas.openxmlformats.org/wordprocessingml/2006/main");
                foreach (var part in zip.Entries.Where(e => e.FullName.StartsWith("word/", StringComparison.Ordinal) && (e.Name.StartsWith("header") || e.Name.StartsWith("footer") || e.Name is "footnotes.xml" or "endnotes.xml") && e.Name.EndsWith(".xml")))
                { token.ThrowIfCancellationRequested(); writer.WriteLine($"\n── {part.Name} ──"); WriteOfficeParagraphs(Xml(part), writer, token, "http://schemas.openxmlformats.org/wordprocessingml/2006/main"); }
                break;
            case FileViewKind.Presentation:
                XNamespace p = "http://schemas.openxmlformats.org/presentationml/2006/main", r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
                var rels = Xml(Entry(zip, "ppt/_rels/presentation.xml.rels")).Root!.Elements().Where(e => (string?)e.Attribute("TargetMode") != "External").ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
                int slide = 0;
                foreach (var id in Xml(Entry(zip, "ppt/presentation.xml")).Descendants(p + "sldId"))
                {
                    token.ThrowIfCancellationRequested(); string key = (string)id.Attribute(r + "id")!;
                    string part = ResolvePackagePath("ppt/presentation.xml", rels[key]);
                    writer.WriteLine($"── Slide {++slide} ──"); WriteOfficeParagraphs(Xml(Entry(zip, part)), writer, token, "http://schemas.openxmlformats.org/drawingml/2006/main"); writer.WriteLine();
                }
                break;
            case FileViewKind.OpenDocument:
                WriteMarkupText(Xml(Entry(zip, "content.xml")), writer, token); break;
            case FileViewKind.Ebook:
                var container = Xml(Entry(zip, "META-INF/container.xml"));
                string root = (string?)container.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path") ?? throw new IOException("EPUB package was not found.");
                var book = Xml(Entry(zip, root));
                var manifest = book.Descendants().Where(e => e.Name.LocalName == "item" && e.Attribute("id") is not null).ToDictionary(e => (string)e.Attribute("id")!, e => (string)e.Attribute("href")!);
                foreach (var item in book.Descendants().Where(e => e.Name.LocalName == "itemref"))
                {
                    token.ThrowIfCancellationRequested(); string id = (string)item.Attribute("idref")!;
                    string chapter = ResolvePackagePath(root, manifest[id]); writer.WriteLine($"── {Path.GetFileName(chapter)} ──"); WriteMarkupText(Xml(Entry(zip, chapter)), writer, token); writer.WriteLine();
                }
                break;
        }
    }
    private static string ResolvePackagePath(string source, string relative)
    {
        var target = new Uri(new Uri("https://package.local/" + source), relative);
        if (target.Host != "package.local" || target.Scheme != "https") throw new IOException("External document resources are not loaded.");
        return Uri.UnescapeDataString(target.AbsolutePath.TrimStart('/'));
    }
    private static void WriteOfficeParagraphs(XDocument document, TextWriter writer, CancellationToken token, XNamespace ns)
    {
        foreach (var paragraph in document.Descendants(ns + "p"))
        {
            token.ThrowIfCancellationRequested();
            foreach (var item in paragraph.Descendants().Where(item => item.Ancestors(ns + "p").FirstOrDefault() == paragraph))
            {
                if (item.Name == ns + "t") writer.Write(TextFileDocument.Normalize(item.Value));
                else if (item.Name == ns + "tab") writer.Write('\t');
                else if (item.Name == ns + "br" || item.Name == ns + "cr") writer.WriteLine();
            }
            writer.WriteLine();
        }
    }
    private static void WriteMarkupText(XDocument document, TextWriter writer, CancellationToken token)
    {
        if (document.Root is not null) Visit(document.Root);
        void Visit(XNode node, int depth = 0)
        {
            if (depth > 128) throw new IOException("Document markup is nested too deeply to extract safely.");
            token.ThrowIfCancellationRequested();
            if (node is XText text) { writer.Write(TextFileDocument.Normalize(text.Value)); return; }
            if (node is not XElement element || element.Name.LocalName is "script" or "style" or "head" or "binary-data") return;
            string name = element.Name.LocalName;
            XNamespace odfText = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
            if (element.Name == odfText + "tab") { writer.Write('\t'); return; }
            if (element.Name == odfText + "s")
            {
                int count = (int?)element.Attribute(odfText + "c") ?? 1;
                if (count < 1 || count > MaxTextCharacters) throw new IOException("Invalid or excessive OpenDocument space count.");
                const int block = 1024;
                string spaces = new(' ', Math.Min(count, block));
                while (count > 0)
                {
                    int take = Math.Min(count, block);
                    writer.Write(spaces.AsSpan(0, take));
                    count -= take;
                }
                return;
            }
            foreach (var child in element.Nodes()) Visit(child, depth + 1);
            if (name is "p" or "h" or "h1" or "h2" or "h3" or "h4" or "br" or "line-break" or "div" or "li" or "table-row" or "tr") writer.WriteLine();
            else if (name is "table-cell" or "td" or "th") writer.Write('\t');
        }
    }
    private sealed class LimitedTextWriter(TextWriter inner, CancellationToken token) : TextWriter
    {
        private long count;
        public override Encoding Encoding => Encoding.Unicode;
        public override void Write(char value) { Check(1); inner.Write(value); }
        public override void Write(string? value) { if (value is not null) { Check(value.Length); inner.Write(value); } }
        public override void Write(ReadOnlySpan<char> value) { Check(value.Length); inner.Write(value); }
        private void Check(int length) { token.ThrowIfCancellationRequested(); count += length; if (count > MaxTextCharacters) throw new IOException("The extracted text exceeds the 16 Mi-character limit. No partial extraction was opened."); }
    }
}
