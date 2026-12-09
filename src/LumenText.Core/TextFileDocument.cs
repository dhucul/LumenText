using System.Text;

namespace LumenText.Core;

public enum TextEncodingKind { Utf8, Utf8Bom, Utf16LE, Utf16BE, Utf32LE, Utf32BE, Windows1252 }
public enum LineEndingKind { CRLF, LF, CR }
public sealed record FileStamp(long Length, DateTime LastWriteUtc)
{
    public static FileStamp? Read(string path) { var f = new FileInfo(path); return f.Exists ? new(f.Length, f.LastWriteTimeUtc) : null; }
}

public sealed class TextFileDocument : IDisposable
{
    public DiskTextBuffer Buffer { get; }
    public string? FilePath { get; private set; }
    public string? ImportSourcePath { get; private set; }
    public string? ImportDescription { get; private set; }
    public TextEncodingKind EncodingKind { get; set; } = TextEncodingKind.Utf8;
    public LineEndingKind LineEnding { get; set; } = LineEndingKind.CRLF;
    public bool HadMixedLineEndings { get; private set; }
    public bool FormatModified => EncodingKind != savedEncoding || LineEnding != savedLineEnding;
    public bool IsModified => Buffer.IsModified || FormatModified;
    public FileStamp? LastSavedStamp { get; private set; }
    private TextEncodingKind savedEncoding;
    private byte[]? savedDigest;

    private static byte[] Digest(Stream stream, CancellationToken token)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        byte[] block = new byte[131072];
        int count;
        while ((count = stream.Read(block)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(block, 0, count);
        }
        return hash.GetHashAndReset();
    }
    private LineEndingKind savedLineEnding = LineEndingKind.CRLF;

    private TextFileDocument(DiskTextBuffer buffer) => Buffer = buffer;
    public static TextFileDocument New() => new(new DiskTextBuffer());
    public static TextFileDocument FromText(string text) => new(DiskTextBuffer.FromText(Normalize(text)));
    public static TextFileDocument Import(string sourcePath, string description, Action<TextWriter> extract)
    {
        var document = New();
        try
        {
            document.Buffer.Rewrite((_, writer) => extract(writer)); document.Buffer.MarkSaved(); document.Buffer.ClearUndoHistory();
            document.ImportSourcePath = Path.GetFullPath(sourcePath); document.ImportDescription = description;
            document.LineEnding = document.savedLineEnding = LineEndingKind.LF;
            return document;
        }
        catch { document.Dispose(); throw; }
    }
    public static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static Encoding GetEncoding(TextEncodingKind kind) => GetEncoding(kind, true);

    private static Encoding GetEncoding(TextEncodingKind kind, bool emitSignature)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return kind switch
        {
            TextEncodingKind.Utf8 => new UTF8Encoding(false, true),
            TextEncodingKind.Utf8Bom => new UTF8Encoding(emitSignature, true),
            TextEncodingKind.Utf16LE => new UnicodeEncoding(false, emitSignature, true),
            TextEncodingKind.Utf16BE => new UnicodeEncoding(true, emitSignature, true),
            TextEncodingKind.Utf32LE => new UTF32Encoding(false, emitSignature, true),
            TextEncodingKind.Utf32BE => new UTF32Encoding(true, emitSignature, true),
            TextEncodingKind.Windows1252 => Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    public static TextFileDocument Open(string path, CancellationToken cancellation = default,
        IProgress<double>? progress = null, TextEncodingKind? forcedEncoding = null)
    {
        path = Path.GetFullPath(path);
        cancellation.ThrowIfCancellationRequested();
        var before = FileStamp.Read(path) ?? throw new FileNotFoundException("File not found.", path);
        var buffer = new DiskTextBuffer();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan);
            Span<byte> head = stackalloc byte[4]; int bytes = stream.Read(head); stream.Position = 0;
            var (detected, bom) = Detect(head[..bytes]);
            var encoding = forcedEncoding ?? detected;
            if (forcedEncoding is null || GetEncoding(forcedEncoding.Value).CodePage == GetEncoding(detected).CodePage) stream.Position = bom;
            using var reader = new StreamReader(stream, GetEncoding(encoding, false), false, 65536, true);
            char[] input = new char[65536], output = new char[65537];
            bool pendingCr = false; long crlf = 0, lf = 0, cr = 0; int n;
            while ((n = reader.Read(input, 0, input.Length)) > 0)
            {
                cancellation.ThrowIfCancellationRequested(); int written = 0;
                for (int i = 0; i < n; i++)
                {
                    char c = input[i];
                    if (c == '\0') throw new InvalidDataException("This looks like a binary file or text with an unsupported encoding. Try Open with encoding for UTF-16 text without a BOM.");
                    if (pendingCr)
                    {
                        output[written++] = '\n'; pendingCr = false;
                        if (c == '\n') { crlf++; continue; }
                        cr++;
                    }
                    if (c == '\r') pendingCr = true;
                    else { output[written++] = c; if (c == '\n') lf++; }
                }
                buffer.AppendInitial(output.AsSpan(0, written));
                progress?.Report(stream.Length == 0 ? 1 : (double)stream.Position / stream.Length);
            }
            if (pendingCr) { buffer.AppendInitial("\n".AsSpan()); cr++; }
            cancellation.ThrowIfCancellationRequested();
            buffer.CompleteInitial();
            if (FileStamp.Read(path) != before) throw new IOException("The file changed while opening. Please open it again.");
            stream.Position = 0;
            byte[] digest = Digest(stream, cancellation);
            var eol = crlf >= lf && crlf >= cr ? LineEndingKind.CRLF : lf >= cr ? LineEndingKind.LF : LineEndingKind.CR;
            return new TextFileDocument(buffer)
            {
                FilePath = path, savedDigest = digest, EncodingKind = encoding, savedEncoding = encoding,
                LineEnding = eol, savedLineEnding = eol, LastSavedStamp = before,
                HadMixedLineEndings = (crlf > 0 ? 1 : 0) + (lf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0) > 1
            };
        }
        catch { buffer.Dispose(); throw; }
    }

    private static (TextEncodingKind, int) Detect(ReadOnlySpan<byte> h)
    {
        if (h.StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) return (TextEncodingKind.Utf32LE, 4);
        if (h.StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) return (TextEncodingKind.Utf32BE, 4);
        if (h.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) return (TextEncodingKind.Utf8Bom, 3);
        if (h.StartsWith(new byte[] { 0xff, 0xfe })) return (TextEncodingKind.Utf16LE, 2);
        if (h.StartsWith(new byte[] { 0xfe, 0xff })) return (TextEncodingKind.Utf16BE, 2);
        return (TextEncodingKind.Utf8, 0);
    }

    public bool HasExternalChanges() => FilePath is not null && FileStamp.Read(FilePath) != LastSavedStamp;

    public void Save(string path, bool allowExternalOverwrite = false, CancellationToken cancellation = default, IProgress<double>? progress = null)
    {
        path = Path.GetFullPath(path);
        if (ImportSourcePath is not null && (string.Equals(path, ImportSourcePath, StringComparison.OrdinalIgnoreCase) || FileFormats.IsDocumentExtension(Path.GetExtension(path))))
            throw new IOException("This tab contains extracted text. Save it as a separate .txt file; PDF and Office originals cannot be overwritten with extracted text.");
        bool same = string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase);
        var expected = FileStamp.Read(path);
        if (same && !allowExternalOverwrite && expected != LastSavedStamp)
            throw new IOException("The file was changed by another program. Reload it or use Save As to keep your edits.");
        string temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." + Guid.NewGuid() + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.SequentialScan))
            {
                using (var writer = new StreamWriter(file, GetEncoding(EncodingKind), 65536, true))
                using (var reader = Buffer.CreateReader())
                {
                    char[] chars = new char[65536]; long total = 0; int n;
                    string newline = LineEnding switch { LineEndingKind.CRLF => "\r\n", LineEndingKind.CR => "\r", _ => "\n" };
                    while ((n = reader.Read(chars, 0, chars.Length)) > 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (LineEnding == LineEndingKind.LF) writer.Write(chars, 0, n);
                        else
                        {
                            int start = 0;
                            for (int i = 0; i < n; i++) if (chars[i] == '\n')
                            { writer.Write(chars, start, i - start); writer.Write(newline); start = i + 1; }
                            writer.Write(chars, start, n - start);
                        }
                        total += n; progress?.Report(Buffer.Length == 0 ? 1 : (double)total / Buffer.Length);
                    }
                }
                file.Flush(true);
            }
            cancellation.ThrowIfCancellationRequested();
            byte[] nextDigest;
            using (var staged = File.OpenRead(temp)) nextDigest = Digest(staged, cancellation);
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
            using var gate = new Mutex(false, @"Local\LumenText.Save." + key);
            bool acquired;
            try { acquired = gate.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Another Lumen Text window is saving this file.");
            try
            {
                if (FileStamp.Read(path) != expected) throw new IOException("The destination changed during saving.");
                if (same && !allowExternalOverwrite && savedDigest is not null)
                {
                    using var current = File.OpenRead(path);
                    if (!Digest(current, cancellation).AsSpan().SequenceEqual(savedDigest))
                        throw new IOException("The file contents changed. Use Save As to keep your edits.");
                }
                cancellation.ThrowIfCancellationRequested();
                if (expected is not null) File.Replace(temp, path, null);
                else File.Move(temp, path);
                FilePath = path; LastSavedStamp = FileStamp.Read(path); savedDigest = nextDigest; Buffer.MarkSaved();
            }
            finally { gate.ReleaseMutex(); }
            savedEncoding = EncodingKind; savedLineEnding = LineEnding; HadMixedLineEndings = false;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Dispose() => Buffer.Dispose();
}
