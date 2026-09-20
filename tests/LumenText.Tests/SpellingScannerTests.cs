using System.Text.RegularExpressions;
using LumenText.Core;
using Xunit;

namespace LumenText.Tests;
public sealed class SpellingScannerTests
{
    private static IReadOnlyList<SpellingCandidate> Check(string text) => Regex.Matches(text, "mispelled|wrng", RegexOptions.IgnoreCase)
        .Select(m => new SpellingCandidate(m.Index, m.Length, SpellingAction.Suggestions)).ToArray();
    [Fact] public void ScansWordAcrossChunkBoundaryWithoutSplittingIt()
    {
        string text = new string(' ', SpellingScanner.ChunkCharacters - 4) + "mispelled text";
        using var buffer = DiskTextBuffer.FromText(text); int largest = 0;
        var hit = SpellingScanner.FindNext(buffer, 0, buffer.Length, value => { largest = Math.Max(largest, value.Length); return Check(value); }, new());
        Assert.Equal(SpellingScanner.ChunkCharacters - 4, hit!.Offset); Assert.Equal("mispelled", hit.Word);
        Assert.True(largest <= SpellingScanner.ChunkCharacters); Assert.False(buffer.IsModified);
    }
    [Fact] public void LongTokenDoesNotProduceFalsePartialWords()
    {
        using var buffer = DiskTextBuffer.FromText(new string('x', SpellingScanner.ChunkCharacters * 3) + " mispelled");
        var hit = SpellingScanner.FindNext(buffer, 0, buffer.Length, Check, new());
        Assert.Equal(SpellingScanner.ChunkCharacters * 3 + 1, hit!.Offset);
    }
    [Fact] public void SelectionRangeExcludesOutsideWords()
    {
        using var buffer = DiskTextBuffer.FromText("mispelled wrng mispelled");
        var hit = SpellingScanner.FindNext(buffer, 10, 14, Check, new());
        Assert.Equal("wrng", hit!.Word); Assert.Equal(10, hit.Offset);
        Assert.Null(SpellingScanner.FindNext(buffer, 2, 7, Check, new()));
    }
    [Fact] public void SurrogatePairsRemainIntactAtChunkBoundary()
    {
        using var buffer = DiskTextBuffer.FromText(new string(' ', SpellingScanner.ChunkCharacters - 1) + "😀 mispelled");
        var hit = SpellingScanner.FindNext(buffer, 0, buffer.Length, text =>
        {
            for (int i = 0; i < text.Length; i++)
            { if (char.IsHighSurrogate(text[i])) { Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])); i++; } else Assert.False(char.IsLowSurrogate(text[i])); }
            return Check(text);
        }, new());
        Assert.Equal(SpellingScanner.ChunkCharacters + 2, hit!.Offset);
    }
    [Fact] public void IgnoreOptionsSkipUppercaseNumbersAndCodeTokens()
    {
        string text = "MISPELLED mispelled2 my_mispelled_word https://mispelled.test mispelled";
        using var buffer = DiskTextBuffer.FromText(text);
        Assert.Equal(text.LastIndexOf("mispelled", StringComparison.Ordinal), SpellingScanner.FindNext(buffer, 0, buffer.Length, Check, new())!.Offset);
        Assert.Equal(0, SpellingScanner.FindNext(buffer, 0, buffer.Length, Check, new(false, false, false))!.Offset);
    }
    [Fact] public void IgnoredAndPersonalWordsAreExcluded()
    {
        using var buffer = DiskTextBuffer.FromText("mispelled wrng");
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "MISPELLED" };
        Assert.Equal("wrng", SpellingScanner.FindNext(buffer, 0, buffer.Length, Check, new(), ignored)!.Word);
    }
    [Fact] public void CorrectionSupportsUndoAndRejectsStaleResults()
    {
        using var buffer = DiskTextBuffer.FromText("This is mispelled.");
        var hit = SpellingScanner.FindNext(buffer, 0, buffer.Length, Check, new())!;
        Assert.Equal(1, SpellingScanner.Correct(buffer, hit, "misspelled")); Assert.Equal("This is misspelled.", buffer.Read(0, 100));
        Assert.Throws<InvalidOperationException>(() => SpellingScanner.Correct(buffer, hit, "other"));
        buffer.Undo(); Assert.Equal("This is mispelled.", buffer.Read(0, 100));
    }
    [Fact] public void DeleteCorrectionsAndNoOpCorrectionsBehaveCorrectly()
    {
        using var buffer = DiskTextBuffer.FromText("word word");
        var hit = new SpellingHit(5, "word", SpellingAction.Delete, null);
        Assert.Equal(0, SpellingScanner.Correct(buffer, hit, "word")); Assert.False(buffer.IsModified);
        Assert.Equal(-4, SpellingScanner.Correct(buffer, hit, "")); Assert.Equal("word ", buffer.Read(0, 100)); buffer.Undo(); Assert.Equal("word word", buffer.Read(0, 100));
    }
    [Fact] public void CancellationStopsBeforeCallingProvider()
    {
        using var buffer = DiskTextBuffer.FromText("mispelled"); bool called = false;
        Assert.Throws<OperationCanceledException>(() => SpellingScanner.FindNext(buffer, 0, buffer.Length, text => { called = true; return Check(text); }, new(), token: new CancellationToken(true)));
        Assert.False(called);
    }
    [Fact] public void EmptyAndInvalidRangesAreHandled()
    {
        using var buffer = DiskTextBuffer.FromText("words");
        Assert.Null(SpellingScanner.FindNext(buffer, 0, 0, Check, new()));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpellingScanner.FindNext(buffer, -1, 3, Check, new()));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpellingScanner.FindNext(buffer, 0, 100, Check, new()));
    }
}
