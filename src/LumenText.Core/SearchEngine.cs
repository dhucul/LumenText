using System.Text.RegularExpressions;

namespace LumenText.Core;

public sealed record SearchOptions(bool MatchCase = false, bool WholeWord = false, bool Regex = false);
public sealed record SearchHit(long Offset, int Length);
public sealed record ReplacementResult(SearchHit Hit, int ReplacementLength, long NextStart);

public static class SearchEngine
{
    public const int RegexLimit = 8 * 1024 * 1024;
    public const int RegexOutputLimit = 64 * 1024 * 1024;
    private static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static Regex MakeRegex(string query, SearchOptions options) => new(
        options.WholeWord ? @"(?<!\w)(?:" + query + @")(?!\w)" : query,
        RegexOptions.Multiline | RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase), TimeSpan.FromSeconds(2));

    public static IEnumerable<SearchHit> FindAll(DiskTextBuffer buffer, string query, SearchOptions options, long start = 0, CancellationToken cancellation = default)
    {
        if (query.Length == 0) yield break;
        if (query.Length > 1024 * 1024) throw new ArgumentException("Search text is limited to one million characters.");
        start = Math.Clamp(start, 0, buffer.Length);
        if (options.Regex)
        {
            if (buffer.Length > RegexLimit) throw new InvalidOperationException("Regular expression search is available for documents up to 8 million characters. Use literal search for larger files.");
            string all = buffer.Read(0, (int)buffer.Length);
            var regex = MakeRegex(query, options);
            for (var m = regex.Match(all, (int)start); m.Success; m = m.NextMatch())
            { cancellation.ThrowIfCancellationRequested(); yield return new SearchHit(m.Index, m.Length); }
            yield break;
        }
        int chunkSize = Math.Max(65536, query.Length * 2 + 2);
        long position = start;
        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        while (position < buffer.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            string text = buffer.Read(position, chunkSize);
            bool last = position + text.Length == buffer.Length;
            int safe = last ? text.Length : text.Length - query.Length;
            int cursor = 0;
            while (cursor <= safe)
            {
                int index = text.IndexOf(query, cursor, comparison);
                if (index < 0 || (!last && index >= safe)) break;
                long absolute = position + index; int end = index + query.Length;
                bool left = absolute == 0 || !Word(index > 0 ? text[index - 1] : buffer.Read(absolute - 1, 1)[0]);
                bool right = absolute + query.Length == buffer.Length || !Word(end < text.Length ? text[end] : buffer.Read(absolute + query.Length, 1)[0]);
                if (!options.WholeWord || (left && right))
                { yield return new SearchHit(absolute, query.Length); cursor = end; }
                else cursor = index + 1;
            }
            if (last) break;
            position += Math.Max(safe, cursor);
        }
    }

    public static SearchHit? FindNext(DiskTextBuffer buffer, string query, SearchOptions options, long start, bool backwards, CancellationToken cancellation)
    {
        if (!backwards)
        {
            var first = start <= buffer.Length ? FindAll(buffer, query, options, start, cancellation).FirstOrDefault() : null;
            if (first is not null || start <= 0) return first;
            return FindAll(buffer, query, options, 0, cancellation).FirstOrDefault();
        }
        SearchHit? previous = null, last = null;
        foreach (var hit in FindAll(buffer, query, options, 0, cancellation))
        {
            if (hit.Offset < start) previous = hit;
            else if (previous is not null) return previous;
            last = hit;
        }
        return previous ?? last;
    }

    public static long ReplaceAll(DiskTextBuffer buffer, string query, string replacement, SearchOptions options, CancellationToken cancellation, long regexOutputLimit = RegexOutputLimit)
    {
        if (string.IsNullOrEmpty(query)) return 0;
        if (query.Length > 1024 * 1024) throw new ArgumentException("Search text is limited to one million characters.");
        cancellation.ThrowIfCancellationRequested();
        if (options.Regex)
        {
            if (buffer.Length > RegexLimit) throw new InvalidOperationException("Regular expression replace is limited to 8 million characters.");
            ArgumentOutOfRangeException.ThrowIfNegative(regexOutputLimit);
            var regex = MakeRegex(query, options); var expansion = new RegexReplacement(regex, replacement); long count = 0;
            string input = buffer.Read(0, (int)buffer.Length); var match = regex.Match(input);
            if (!match.Success) return 0;
            buffer.Rewrite((_, destination) =>
            {
                using var output = new BoundedTextWriter(destination, regexOutputLimit, cancellation); int position = 0;
                do
                {
                    output.Write(input.AsSpan(position, match.Index - position)); expansion.Write(match, input, output);
                    position = match.Index + match.Length; count++; match = match.NextMatch();
                } while (match.Success);
                output.Write(input.AsSpan(position)); cancellation.ThrowIfCancellationRequested();
            });
            return count;
        }
        // Stream matches and unchanged ranges into new pieces. Publish only after the entire operation succeeds.
        long matches = 0;
        using var hits = FindAll(buffer, query, options, 0, cancellation).GetEnumerator();
        if (!hits.MoveNext()) return 0;
        buffer.Rewrite((reader, writer) =>
        {
            long position = 0; char[] chunk = new char[65536];
            do
            {
                cancellation.ThrowIfCancellationRequested(); var hit = hits.Current;
                Copy(hit.Offset - position); Skip(hit.Length); writer.Write(replacement); position = hit.Offset + hit.Length; matches++;
            } while (hits.MoveNext());
            Copy(buffer.Length - position);
            void Copy(long length)
            {
                while (length > 0)
                { cancellation.ThrowIfCancellationRequested(); int n = reader.Read(chunk, 0, (int)Math.Min(chunk.Length, length)); if (n == 0) throw new EndOfStreamException(); writer.Write(chunk.AsSpan(0, n)); length -= n; }
            }
            void Skip(int length) { while (length > 0) { int n = reader.Read(chunk, 0, Math.Min(chunk.Length, length)); if (n == 0) throw new EndOfStreamException(); length -= n; } }
        });
        return matches;
    }

    public static ReplacementResult? ReplaceNext(DiskTextBuffer buffer, string query, string replacement, SearchOptions options, long start, CancellationToken cancellation)
    {
        if (start > buffer.Length) return null;
        if (string.IsNullOrEmpty(query)) return null;
        if (query.Length > 1024 * 1024) throw new ArgumentException("Search text is limited to one million characters.");
        cancellation.ThrowIfCancellationRequested();
        SearchHit? hit;
        if (options.Regex)
        {
            if (buffer.Length > RegexLimit) throw new InvalidOperationException("Regular expression search is limited to 8 million characters.");
            string input = buffer.Read(0, (int)buffer.Length);
            var regex = MakeRegex(query, options);
            var match = regex.Match(input, (int)Math.Max(0, start));
            if (!match.Success) return null;
            hit = new SearchHit(match.Index, match.Length);
            using var result = new StringWriter(); using var output = new BoundedTextWriter(result, RegexLimit, cancellation);
            new RegexReplacement(regex, replacement).Write(match, input, output); replacement = result.ToString();
        }
        else
        {
            hit = FindAll(buffer, query, options, start, cancellation).FirstOrDefault();
            if (hit is null) return null;
        }
        int advance = 0;
        if (hit.Length == 0)
        {
            advance = 1;
            if (hit.Offset + 1 < buffer.Length)
            { string pair = buffer.Read(hit.Offset, 2); if (char.IsSurrogatePair(pair, 0)) advance = 2; }
        }
        cancellation.ThrowIfCancellationRequested(); buffer.Replace(hit.Offset, hit.Length, replacement);
        return new(hit, replacement.Length, hit.Offset + replacement.Length + advance);
    }
}
