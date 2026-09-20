using System.Text;
using LumenText.Core;
using Xunit;

namespace LumenText.Tests;
public sealed class FileTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "LumenText-tests-" + Guid.NewGuid());
    public FileTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    [Theory]
    [InlineData(TextEncodingKind.Utf8)][InlineData(TextEncodingKind.Utf8Bom)][InlineData(TextEncodingKind.Utf16LE)]
    [InlineData(TextEncodingKind.Utf16BE)][InlineData(TextEncodingKind.Utf32LE)][InlineData(TextEncodingKind.Utf32BE)]
    public void UnicodeEncodingAndNewlinesRoundTrip(TextEncodingKind encoding)
    {
        string path = Path.Combine(folder, "sample.txt"); const string content = "alpha 😀\r\n東京 café\r\n";
        File.WriteAllText(path, content, TextFileDocument.GetEncoding(encoding));
        using var doc = TextFileDocument.Open(path);
        Assert.Equal(encoding, doc.EncodingKind); Assert.Equal(LineEndingKind.CRLF, doc.LineEnding);
        Assert.Equal(content.Replace("\r\n", "\n"), doc.Buffer.Read(0, 100));
        byte[] original = File.ReadAllBytes(path); doc.Save(path); Assert.Equal(original, File.ReadAllBytes(path));
        doc.LineEnding = LineEndingKind.LF; Assert.True(doc.IsModified); doc.Save(path);
        Assert.DoesNotContain('\r', File.ReadAllText(path)); Assert.False(doc.IsModified);
    }
    [Fact]
    public void StrictDecodingDoesNotSilentlyCorruptLegacyText()
    {
        string path = Path.Combine(folder, "legacy.txt"); File.WriteAllBytes(path, [0x63, 0x61, 0x66, 0xe9]);
        Assert.Throws<DecoderFallbackException>(() => TextFileDocument.Open(path));
        using var doc = TextFileDocument.Open(path, forcedEncoding: TextEncodingKind.Windows1252);
        Assert.Equal("café", doc.Buffer.Read(0, 100)); doc.Save(path); Assert.Equal(new byte[] { 0x63, 0x61, 0x66, 0xe9 }, File.ReadAllBytes(path));
    }
    [Fact]
    public void SaveRefusesExternallyChangedFiles()
    {
        string path = Path.Combine(folder, "external.txt"); File.WriteAllText(path, "original");
        using var doc = TextFileDocument.Open(path); doc.Buffer.Replace(0, 8, "mine"); File.WriteAllText(path, "externally changed");
        Assert.True(doc.HasExternalChanges()); Assert.Throws<IOException>(() => doc.Save(path)); Assert.Equal("externally changed", File.ReadAllText(path));
        doc.Save(Path.Combine(folder, "mine.txt")); Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "mine.txt")));
    }
    [Fact]
    public void CancelledSaveLeavesOriginalUntouchedAndNoPartialFiles()
    {
        string path = Path.Combine(folder, "cancel.txt"); File.WriteAllText(path, "original"); using var doc = TextFileDocument.Open(path);
        doc.Buffer.Replace(0, 8, new string('x', 300000));
        Assert.Throws<OperationCanceledException>(() => doc.Save(path, cancellation: new CancellationToken(true)));
        Assert.Equal("original", File.ReadAllText(path)); Assert.Single(Directory.GetFiles(folder)); Assert.True(doc.IsModified);
    }
    [Fact]
    public void UnrepresentableLegacySaveKeepsExistingFile()
    {
        string path = Path.Combine(folder, "legacy.txt"); File.WriteAllText(path, "original"); using var doc = TextFileDocument.Open(path);
        doc.Buffer.Replace(0, 8, "😀"); doc.EncodingKind = TextEncodingKind.Windows1252;
        Assert.Throws<EncoderFallbackException>(() => doc.Save(path)); Assert.Equal("original", File.ReadAllText(path));
    }
    [Fact]
    public void MixedNewlinesAndCrBoundaryNormalizeCorrectly()
    {
        string path = Path.Combine(folder, "mixed.txt"); string text = new string('a', 65535) + "\r\nb\rc\n";
        File.WriteAllText(path, text, new UTF8Encoding(false)); using var doc = TextFileDocument.Open(path);
        Assert.True(doc.HadMixedLineEndings); Assert.Equal(TextFileDocument.Normalize(text), doc.Buffer.Read(0, 100000)); Assert.Equal(4, doc.Buffer.LineCount);
    }
    [Fact]
    public void BinaryInputIsRejected()
    {
        string path = Path.Combine(folder, "binary.bin"); File.WriteAllBytes(path, [1, 2, 0, 3]);
        Assert.Throws<InvalidDataException>(() => TextFileDocument.Open(path));
    }
    [Fact]
    public void ForcedUtf8CanRemoveABomWithoutKeepingItAsText()
    {
        string path = Path.Combine(folder, "bom.txt"); File.WriteAllText(path, "hello", new UTF8Encoding(true));
        using var doc = TextFileDocument.Open(path, forcedEncoding: TextEncodingKind.Utf8);
        Assert.Equal("hello", doc.Buffer.Read(0, 100)); doc.Save(path);
        Assert.Equal(Encoding.UTF8.GetBytes("hello"), File.ReadAllBytes(path));
    }
}
