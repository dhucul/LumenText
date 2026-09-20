using System.Text.RegularExpressions;
using System.Reflection;
using System.Text;
using LumenText.Core;
using LumenText.Diagnostics;
using Xunit;

namespace LumenText.Tests;

public sealed class AuditRegressionTests
{
    [Theory]
    [InlineData("(?<name>a)(b)?", "ab a", "${name}:$2:$&:$$:$`:$':$_:$+")]
    [InlineData("(?<10>a)(?<name>b)?", "ab a", "$10:${name}:$+:$1:$01:$99:${missing}")]
    [InlineData("(?=a)|$", "a a", "[$&]${0}")]
    [InlineData("a", "a", "$${name}|${missing}|${|$z|$")]
    [InlineData("(a)|(b)", "a b", "$+")]
    public void StreamingRegexReplacementMatchesDotNet(string query, string text, string replacement)
    {
        var regex = new Regex(query, RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        using var buffer = DiskTextBuffer.FromText(text);
        long count = SearchEngine.ReplaceAll(buffer, query, replacement, new(Regex: true), default);
        Assert.Equal(regex.Matches(text).Count, count); Assert.Equal(regex.Replace(text, replacement), buffer.Read(0, (int)buffer.Length));
        buffer.Undo(); Assert.Equal(text, buffer.Read(0, (int)buffer.Length)); Assert.False(buffer.CanUndo);
    }

    [Fact] public void RegexOutputLimitKeepsDocumentAndUndoIntact()
    {
        using var buffer = DiskTextBuffer.FromText(new string('a', 4096)); buffer.Replace(0, 1, "b"); long revision = buffer.Revision;
        Assert.Throws<InvalidOperationException>(() => SearchEngine.ReplaceAll(buffer, ".", "$`", new(Regex: true), default, 1024));
        Assert.Equal(revision, buffer.Revision); Assert.Equal('b', buffer.Read(0, 1)[0]);
        buffer.Undo(); Assert.Equal(new string('a', 4096), buffer.Read(0, 4096)); Assert.False(buffer.CanUndo);
    }

    [Fact] public void InvalidRegexReplacementIsRejectedBeforeMutation()
    {
        using var buffer = DiskTextBuffer.FromText("aaa");
        Assert.ThrowsAny<ArgumentException>(() => SearchEngine.ReplaceAll(buffer, "a", "$9999999999999999", new(Regex: true), default));
        Assert.Equal("aaa", buffer.Read(0, 10)); Assert.False(buffer.IsModified);
    }

    [Fact] public void SingleZeroWidthReplacementsAdvanceThroughOriginalTextAndStopAtEof()
    {
        using var buffer = DiskTextBuffer.FromText("a a"); var options = new SearchOptions(Regex: true);
        var first = SearchEngine.ReplaceNext(buffer, "(?=a)", "x", options, 0, default)!;
        var second = SearchEngine.ReplaceNext(buffer, "(?=a)", "x", options, first.NextStart, default)!;
        Assert.Equal("xa xa", buffer.Read(0, 100)); Assert.Null(SearchEngine.ReplaceNext(buffer, "(?=a)", "x", options, second.NextStart, default));
        var atEnd = SearchEngine.ReplaceNext(buffer, "$", "!", options, 0, default)!;
        Assert.Null(SearchEngine.ReplaceNext(buffer, "$", "!", options, atEnd.NextStart, default)); Assert.Equal("xa xa!", buffer.Read(0, 100));
    }

    [Fact] public void EmptyZeroWidthReplacementSkipsWholeSurrogatePairs()
    {
        using var buffer = DiskTextBuffer.FromText("😀a");
        var first = SearchEngine.ReplaceNext(buffer, "(?=.)", "", new(Regex: true), 0, default)!;
        Assert.Equal(2, first.NextStart); Assert.False(buffer.IsModified);
        var second = SearchEngine.ReplaceNext(buffer, "(?=.)", "", new(Regex: true), first.NextStart, default)!; Assert.Equal(2, second.Hit.Offset);
    }

    [Fact] public void SpliceReadFailureDoesNotPublishPartialPieceMetadata()
    {
        using var buffer = DiskTextBuffer.FromText("abcd"); var field = typeof(DiskTextBuffer).GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = (FileStream)field.GetValue(buffer)!; string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Encoding.Unicode.GetBytes("a")); using var incomplete = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            field.SetValue(buffer, incomplete);
            try { Assert.Throws<EndOfStreamException>(() => buffer.Replace(1, 1, "")); }
            finally { field.SetValue(buffer, original); }
            Assert.Equal(4, buffer.Length); Assert.Equal("abcd", buffer.Read(0, 4)); Assert.False(buffer.CanUndo); Assert.False(buffer.IsModified);
        }
        finally { File.Delete(path); }
    }

    [Fact] public void EpubStrikeThroughIsTextWhileOdfSpaceRetainsItsMeaning()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".epub");
        try
        {
            TestDocuments.CreateZip(path, new() {
                ["META-INF/container.xml"] = "<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>",
                ["book.opf"] = "<package><manifest><item id='c' href='chapter.xhtml'/></manifest><spine><itemref idref='c'/></spine></package>",
                ["chapter.xhtml"] = "<html xmlns='http://www.w3.org/1999/xhtml'><body><p>Before <s>important original text</s> after</p></body></html>" });
            using var doc = DocumentImport.Open(path, FileViewKind.Ebook); Assert.Contains("Before important original text after", doc.Buffer.Read(0, 1000));
        }
        finally { File.Delete(path); }
    }

    [Fact] public void WordTextBoxTextIsEmittedOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".docx");
        try
        {
            TestDocuments.CreateZip(path, new() { ["word/document.xml"] = "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main' xmlns:v='urn:schemas-microsoft-com:vml'><w:body><w:p><w:r><w:t>outer</w:t><w:pict><v:shape><v:textbox><w:txbxContent><w:p><w:r><w:t>inner</w:t></w:r></w:p></w:txbxContent></v:textbox></v:shape></w:pict></w:r></w:p></w:body></w:document>" });
            using var doc = DocumentImport.Open(path, FileViewKind.Word); Assert.Equal("outer\ninner\n", doc.Buffer.Read(0, 1000));
        }
        finally { File.Delete(path); }
    }
}
