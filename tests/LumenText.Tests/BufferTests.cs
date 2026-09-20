using LumenText.Core;
using Xunit;

namespace LumenText.Tests;

public sealed class BufferTests
{
    [Fact]
    public void RandomEditsUndoRedoMatchAReferenceString()
    {
        var random = new Random(8164);
        string expected = string.Concat(Enumerable.Repeat("Hello 😀\nWorld\n", 6000));
        using var buffer = DiskTextBuffer.FromText(expected);
        List<string> versions = [expected];
        for (int i = 0; i < 180; i++)
        {
            int offset = random.Next(expected.Length + 1), remove = random.Next(Math.Min(2000, expected.Length - offset) + 1);
            string inserted = new('x', random.Next(80)); if (i % 3 == 0) inserted += "\n🦊\n";
            buffer.Replace(offset, remove, inserted); expected = expected.Remove(offset, remove).Insert(offset, inserted); versions.Add(expected);
            Assert.Equal(expected, buffer.Read(0, (int)buffer.Length));
            Assert.Equal(expected.Count(c => c == '\n') + 1, buffer.LineCount);
            int check = random.Next(expected.Length + 1);
            Assert.Equal(expected[..check].Count(c => c == '\n') + 1, buffer.GetLineNumber(check));
        }
        for (int i = versions.Count - 2; i >= 0; i--) { buffer.Undo(); Assert.Equal(versions[i], buffer.Read(0, (int)buffer.Length)); }
        Assert.False(buffer.CanUndo);
        foreach (string version in versions.Skip(1)) { buffer.Redo(); Assert.Equal(version, buffer.Read(0, (int)buffer.Length)); }
        Assert.False(buffer.CanRedo);
    }

    [Fact]
    public void LineNavigationWorksAcrossStorageBoundaries()
    {
        string text = new string('a', 32767) + "\n" + new string('b', 70000) + "\nfinal\n";
        using var b = DiskTextBuffer.FromText(text);
        Assert.Equal(4, b.LineCount); Assert.Equal(32768, b.GetLineOffset(2)); Assert.Equal(102769, b.GetLineOffset(3));
        Assert.Equal(text.Length, b.GetLineOffset(4)); Assert.Equal(4, b.GetLineNumber(text.Length));
        b.Replace(32767, 1, "\nnew\n"); Assert.Equal(5, b.LineCount); Assert.Equal("new", b.Read(b.GetLineOffset(2), 3));
    }

    [Fact]
    public void SaveRevisionTracksUndoRedoAndBranches()
    {
        using var b = DiskTextBuffer.FromText("one"); b.Replace(3, 0, "two"); b.MarkSaved();
        Assert.False(b.IsModified); b.Undo(); Assert.True(b.IsModified); b.Redo(); Assert.False(b.IsModified);
        b.Undo(); b.Replace(0, 3, "other"); Assert.False(b.CanRedo); Assert.True(b.IsModified);
    }

    [Fact]
    public void RewriteIsAtomicOnFailureAndUndoableOnSuccess()
    {
        using var b = DiskTextBuffer.FromText("before");
        Assert.Throws<OperationCanceledException>(() => b.Rewrite((r, w) => { w.Write("after"); throw new OperationCanceledException(); }));
        Assert.Equal("before", b.Read(0, 99)); Assert.False(b.IsModified);
        b.Rewrite((r, w) => w.Write("after")); Assert.Equal("after", b.Read(0, 99)); b.Undo(); Assert.Equal("before", b.Read(0, 99));
    }

    [Fact]
    public void TransactionUndoesMultipleEditsAsOne()
    {
        using var b = DiskTextBuffer.FromText("abcd"); b.BeginTransaction(); b.Replace(1, 1, "X"); b.Replace(3, 1, "Y"); b.EndTransaction();
        Assert.Equal("aXcY", b.Read(0, 99)); b.Undo(); Assert.Equal("abcd", b.Read(0, 99)); Assert.False(b.CanUndo);
    }

    [Fact]
    public void EmptyDocumentAndBoundsAreWellDefined()
    {
        using var b = new DiskTextBuffer(); Assert.Equal(1, b.LineCount); Assert.Equal("", b.Read(0, 50));
        b.Replace(0, 0, "😀\n"); Assert.Equal(2, b.LineCount); b.Replace(0, b.Length, ""); Assert.Equal(0, b.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => b.Replace(1, 0, "x"));
    }
}
