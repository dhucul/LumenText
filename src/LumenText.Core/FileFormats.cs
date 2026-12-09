using System.IO.Compression;
using System.Text;

namespace LumenText.Core;
public enum FileViewKind { Text, Pdf, Word, Spreadsheet, Presentation, OpenDocument, Ebook, Rtf, Image, Archive, Binary }
public sealed record FileInspection(FileViewKind Kind, TextEncodingKind? Encoding = null);
public static class FileFormats
{
    public const string OpenFilter = "All files (*.*)|*.*|PDF and Office documents|*.pdf;*.docx;*.docm;*.dotx;*.dotm;*.xlsx;*.xlsm;*.xlsb;*.xls;*.xltx;*.xltm;*.pptx;*.pptm;*.ppsx;*.ppsm;*.potx;*.rtf;*.odt;*.ods;*.odp;*.epub|Source code and text data|*.txt;*.log;*.md;*.csv;*.tsv;*.json;*.xml;*.yaml;*.yml;*.ini;*.cfg;*.c;*.h;*.cpp;*.hpp;*.asm;*.s;*.cs;*.py;*.js;*.ts;*.html;*.css;*.sql|Images|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff;*.ico|ZIP archives|*.zip;*.jar;*.nupkg|Binary and other files|*.*";
    private static readonly HashSet<string> documents = new(StringComparer.OrdinalIgnoreCase)
    { ".pdf", ".docx", ".docm", ".dotx", ".dotm", ".doc", ".xlsx", ".xlsm", ".xlsb", ".xls", ".xltx", ".xltm", ".pptx", ".pptm", ".ppsx", ".ppsm", ".potx", ".potm", ".ppt", ".odt", ".ods", ".odp", ".epub", ".rtf" };
    public static bool IsDocumentExtension(string extension) => documents.Contains(extension);
    public static FileInspection Inspect(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] buffer = new byte[8192]; int n = stream.Read(buffer); var head = buffer.AsSpan(0, n);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (head.StartsWith("%PDF-"u8)) return new(FileViewKind.Pdf);
        if (head.StartsWith("{\\rtf"u8)) return new(FileViewKind.Rtf);
        if (head.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }) || head.StartsWith(new byte[] { 0xff, 0xd8, 0xff }) || (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
            || (n >= 14 && head.StartsWith("BM"u8) && head[6..10].SequenceEqual(new byte[4])) || head.StartsWith("II*\0"u8) || head.StartsWith("MM\0*"u8) || head.StartsWith(new byte[] { 0, 0, 1, 0 })) return new(FileViewKind.Image);
        if (head.StartsWith("PK\x03\x04"u8) || head.StartsWith("PK\x05\x06"u8))
        {
            return extension switch
            {
                ".docx" or ".docm" or ".dotx" or ".dotm" => new(FileViewKind.Word),
                ".xlsx" or ".xlsm" or ".xlsb" or ".xltx" or ".xltm" => new(FileViewKind.Spreadsheet),
                ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm" => new(FileViewKind.Presentation),
                ".odt" or ".ods" or ".odp" => new(FileViewKind.OpenDocument),
                ".epub" => new(FileViewKind.Ebook), _ => new(FileViewKind.Archive)
            };
        }
        if (head.StartsWith(new byte[] { 0xd0, 0xcf, 0x11, 0xe0 })) return new(extension == ".xls" ? FileViewKind.Spreadsheet : FileViewKind.Binary);
        if (extension == ".xls" && n >= 4 && BitConverter.ToUInt16(head[..2]) is 0x0009 or 0x0209 or 0x0409 or 0x0809) return new(FileViewKind.Spreadsheet);
        if ((n >= 28 && head.StartsWith("MZ"u8) && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(head[2..]) <= 511) || head.StartsWith(new byte[] { 0x7f, 0x45, 0x4c, 0x46 }) || head.StartsWith("SQLite format 3\0"u8)) return new(FileViewKind.Binary);
        if (head.StartsWith(new byte[] { 0xff, 0xfe }) || head.StartsWith(new byte[] { 0xfe, 0xff }) || head.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) || head.StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) return new(FileViewKind.Text);
        if (n >= 8)
        {
            int evenZeros = 0, oddZeros = 0;
            for (int i = 0; i < n; i++) if (buffer[i] == 0) { if ((i & 1) == 0) evenZeros++; else oddZeros++; }
            if (oddZeros > n / 5 && evenZeros < n / 32 + 1) return new(FileViewKind.Text, TextEncodingKind.Utf16LE);
            if (evenZeros > n / 5 && oddZeros < n / 32 + 1) return new(FileViewKind.Text, TextEncodingKind.Utf16BE);
        }
        int controls = 0;
        foreach (byte value in head) { if (value == 0) return new(FileViewKind.Binary); if (value < 9 || (value > 13 && value < 32)) controls++; }
        if (controls > Math.Max(1, n / 100)) return new(FileViewKind.Binary);
        try { new UTF8Encoding(false, true).GetDecoder().GetCharCount(buffer, 0, n, stream.Position == stream.Length); return new(FileViewKind.Text); }
        catch (DecoderFallbackException) { return new(FileViewKind.Text, TextEncodingKind.Windows1252); }
    }
}
