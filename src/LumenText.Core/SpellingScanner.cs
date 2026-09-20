using System.Globalization;

namespace LumenText.Core;

public enum SpellingAction { None, Suggestions, Replace, Delete }
public sealed record SpellingCandidate(int Offset, int Length, SpellingAction Action, string? Replacement = null);
public sealed record SpellingHit(long Offset, string Word, SpellingAction Action, string? Replacement)
{
    public int Length => Word.Length;
}
public sealed record SpellingOptions(bool IgnoreUppercase = true, bool IgnoreNumbers = true, bool IgnoreCodeTokens = true);

/// <summary>Streams bounded text chunks to a spelling provider and preserves global UTF-16 offsets.</summary>
public static class SpellingScanner
{
    public const int ChunkCharacters = 16 * 1024;
    public const int MaximumWordLength = 128;
    public static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c is '\'' or '’' or '_' ||
        char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    public static SpellingHit? FindNext(DiskTextBuffer buffer, long start, long end,
        Func<string, IReadOnlyList<SpellingCandidate>> check, SpellingOptions options,
        IReadOnlySet<string>? ignored = null, CancellationToken token = default, IProgress<double>? progress = null)
    {
        if (start < 0 || end < start || end > buffer.Length) throw new ArgumentOutOfRangeException(nameof(start));
        long position = start, lastReport = 0;
        bool skipContinuation = start > 0 && start < buffer.Length && IsWordCharacter(buffer.Read(start - 1, 1)[0]) && IsWordCharacter(buffer.Read(start, 1)[0]);
        while (position < end)
        {
            token.ThrowIfCancellationRequested();
            string text = buffer.Read(position, (int)Math.Min(ChunkCharacters, end - position));
            int first = 0;
            if (skipContinuation)
            {
                while (first < text.Length && IsWordCharacter(text[first])) first++;
                position += first; text = text[first..];
                if (text.Length == 0) continue;
                skipContinuation = false;
            }
            int count = text.Length;
            if (count > 0 && char.IsHighSurrogate(text[count - 1]) && position + count < buffer.Length && char.IsLowSurrogate(buffer.Read(position + count, 1)[0])) count--;
            bool joinsWord = position + count < buffer.Length && count > 0 && IsWordCharacter(text[count - 1]) && IsWordCharacter(buffer.Read(position + count, 1)[0]);
            if (position + count < end || joinsWord)
                while (count > 0 && IsWordCharacter(text[count - 1])) count--;
            if (count == 0)
            {
                // A token longer than a chunk is not useful dictionary input. Skip it whole.
                position += text.Length; skipContinuation = true; Report(); continue;
            }
            string chunk = count == text.Length ? text : text[..count];
            foreach (var error in check(chunk))
            {
                token.ThrowIfCancellationRequested();
                if (error.Action == SpellingAction.None || error.Offset < 0 || error.Length <= 0 || error.Length > MaximumWordLength || error.Offset > chunk.Length - error.Length) continue;
                string word = chunk.Substring(error.Offset, error.Length);
                if (ignored?.Contains(word) == true || SkipWord(chunk, error.Offset, word, options)) continue;
                return new SpellingHit(position + error.Offset, word, error.Action, error.Replacement);
            }
            position += count; Report();
        }
        progress?.Report(1); return null;
        void Report()
        {
            long now = Environment.TickCount64;
            if (now - lastReport >= 80) { progress?.Report(end == start ? 1 : (double)(position - start) / (end - start)); lastReport = now; }
        }
    }

    private static bool SkipWord(string text, int start, string word, SpellingOptions options)
    {
        if (!word.Any(char.IsLetter)) return true;
        if (options.IgnoreUppercase && word.Where(char.IsLetter).All(char.IsUpper)) return true;
        if (options.IgnoreNumbers && word.Any(char.IsDigit)) return true;
        if (!options.IgnoreCodeTokens) return false;
        int left = start, right = start + word.Length;
        while (left > 0 && !char.IsWhiteSpace(text[left - 1]) && right - left < 512) left--;
        while (right < text.Length && !char.IsWhiteSpace(text[right]) && right - left < 512) right++;
        string surrounding = text[left..right];
        if (surrounding.Contains("://", StringComparison.Ordinal) || surrounding.Contains('@') || surrounding.Contains('\\') || surrounding.Contains('_')) return true;
        if (options.IgnoreNumbers && surrounding.Any(char.IsDigit)) return true;
        for (int i = 1; i < word.Length; i++) if (char.IsLower(word[i - 1]) && char.IsUpper(word[i])) return true;
        return false;
    }

    public static long Correct(DiskTextBuffer buffer, SpellingHit hit, string replacement)
    {
        if (hit.Offset < 0 || hit.Offset + hit.Length > buffer.Length || buffer.Read(hit.Offset, hit.Length) != hit.Word)
            throw new InvalidOperationException("The text changed since this spelling result. Restart the spelling check.");
        replacement = TextFileDocument.Normalize(replacement);
        if (replacement == hit.Word) return 0;
        buffer.Replace(hit.Offset, hit.Length, replacement);
        return replacement.Length - (long)hit.Length;
    }
}
