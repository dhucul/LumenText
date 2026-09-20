using LumenText.Core;
using Xunit;

namespace LumenText.Tests;
public sealed class SearchAndDiffTests
{
    [Fact]
    public void LiteralSearchFindsBoundarySpanningMatchesExactlyOnce()
    {
        string text = new string('x', 65534) + "Needle" + new string('y', 65534) + "NEEDLE";
        using var b = DiskTextBuffer.FromText(text);
        var hits = SearchEngine.FindAll(b, "needle", new()).ToArray(); Assert.Equal(2, hits.Length);
        Assert.Equal(65534, hits[0].Offset); Assert.Equal(text.Length - 6, hits[1].Offset);
        Assert.Single(SearchEngine.FindAll(b, "Needle", new(MatchCase: true)));
    }
    [Fact]
    public void WholeWordsRespectChunkAndDocumentBoundaries()
    {
        using var b = DiskTextBuffer.FromText("cat cats _cat cat! Cat");
        Assert.Equal(new long[] { 0, 14, 19 }, SearchEngine.FindAll(b, "cat", new(WholeWord: true)).Select(h => h.Offset));
    }
    [Fact]
    public void LiteralReplaceAllIsOneUndoAndDoesNotReprocessInsertedText()
    {
        using var b = DiskTextBuffer.FromText("a a aa");
        long count = SearchEngine.ReplaceAll(b, "a", "aa", new(), default); Assert.Equal(4, count); Assert.Equal("aa aa aaaa", b.Read(0, 100));
        b.Undo(); Assert.Equal("a a aa", b.Read(0, 100)); Assert.False(b.CanUndo); b.Redo(); Assert.Equal("aa aa aaaa", b.Read(0, 100));
    }
    [Fact]
    public void RegexGroupsAndZeroLengthMatchesAreSupported()
    {
        using var b = DiskTextBuffer.FromText("a1\nb22");
        Assert.Equal(2, SearchEngine.ReplaceAll(b, @"(\w)(\d+)", "$2:$1", new(Regex: true), default));
        Assert.Equal("1:a\n22:b", b.Read(0, 100));
        Assert.Equal(2, SearchEngine.FindAll(b, "^", new(Regex: true)).Count());
    }
    [Fact]
    public void RegexRejectsDocumentsAboveItsMemoryLimit()
    {
        using var b = DiskTextBuffer.FromText(new string('x', SearchEngine.RegexLimit + 1));
        Assert.Throws<InvalidOperationException>(() => SearchEngine.FindAll(b, "x", new(Regex: true)).ToArray());
    }
    [Fact]
    public void SearchCancellationIsObserved()
    {
        using var b = DiskTextBuffer.FromText(new string('x', 100000));
        Assert.Throws<OperationCanceledException>(() => SearchEngine.FindAll(b, "z", new(), cancellation: new CancellationToken(true)).ToArray());
        Assert.Throws<OperationCanceledException>(() => SearchEngine.ReplaceAll(b, "x", "z", new(), new CancellationToken(true)));
        Assert.False(b.IsModified);
    }
    [Fact]
    public void SearchWrapsInBothDirections()
    {
        using var b = DiskTextBuffer.FromText("one two one");
        Assert.Equal(0, SearchEngine.FindNext(b, "one", new(), b.Length, false, default)!.Offset);
        Assert.Equal(8, SearchEngine.FindNext(b, "one", new(), 0, true, default)!.Offset);
    }
    [Fact]
    public void ZeroWidthSearchWrapsAfterTheEndOfFile()
    {
        using var b = DiskTextBuffer.FromText("one\ntwo");
        Assert.Equal(3, SearchEngine.FindNext(b, "$", new(Regex: true), b.Length + 1, false, default)!.Offset);
    }
    [Fact]
    public void DiffFindsInsertionsDeletionsAndModifications()
    {
        using var a = DiskTextBuffer.FromText("A\nB\nC\nD\nE"); using var b = DiskTextBuffer.FromText("A\ninserted\nB\nchanged\nD");
        using var diff = DiffEngine.Compare(a, b);
        Assert.Equal(1, diff.Added); Assert.Equal(1, diff.Removed); Assert.Equal(1, diff.Modified);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, Enumerable.Range(0, diff.Count).Select(i => diff[i].LeftLine).Where(l => l > 0));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, Enumerable.Range(0, diff.Count).Select(i => diff[i].RightLine).Where(l => l > 0));
    }
    [Fact]
    public void DiffCanIgnoreWhitespaceWithoutIgnoringRealChanges()
    {
        using var a = DiskTextBuffer.FromText("  alpha beta\nnext"); using var b = DiskTextBuffer.FromText("alpha\tbeta \nnext");
        using var exact = DiffEngine.Compare(a, b); using var ignore = DiffEngine.Compare(a, b, true);
        Assert.Equal(1, exact.Modified); Assert.Equal(0, ignore.Modified);
    }
    [Fact]
    public void HugeLinesDoNotNeedToBeMaterializedForDiff()
    {
        using var a = DiskTextBuffer.FromText(new string('x', 2_000_000)); using var b = DiskTextBuffer.FromText(new string('x', 2_000_000));
        using var equal = DiffEngine.Compare(a, b); Assert.Equal(DiffKind.Equal, equal[0].Kind);
        b.Replace(1_500_000, 1, "y"); using var different = DiffEngine.Compare(a, b); Assert.Equal(DiffKind.Modified, different[0].Kind);
    }
    [Fact]
    public void RandomDiffRowsPreserveEverySourceLineInOrder()
    {
        var random = new Random(49);
        for (int iteration = 0; iteration < 20; iteration++)
        {
            var lines = Enumerable.Range(0, 250).Select(i => "line " + random.Next(30)).ToList(); var altered = new List<string>(lines);
            for (int j = 0; j < 30; j++) { int i = random.Next(altered.Count); if (j % 3 == 0) altered.RemoveAt(i); else if (j % 3 == 1) altered.Insert(i, "added"); else altered[i] = "changed"; }
            using var a = DiskTextBuffer.FromText(string.Join('\n', lines)); using var b = DiskTextBuffer.FromText(string.Join('\n', altered)); using var diff = DiffEngine.Compare(a, b);
            var left = new List<string>(); var right = new List<string>();
            for (int i = 0; i < diff.Count; i++)
            {
                var row = diff[i]; string l = a.Read(row.LeftOffset, (int)row.LeftLength), r = b.Read(row.RightOffset, (int)row.RightLength);
                if (row.LeftLine > 0) left.Add(l); if (row.RightLine > 0) right.Add(r); if (row.Kind == DiffKind.Equal) Assert.Equal(l, r);
            }
            Assert.Equal(lines, left); Assert.Equal(altered, right);
        }
    }
}
