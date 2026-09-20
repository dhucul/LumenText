using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LumenText.Core;

/// <summary>Expands .NET replacement tokens into a bounded writer, without allocating the expanded string.</summary>
internal sealed class RegexReplacement
{
    private readonly List<(string? Text, int Group)> parts = [];
    public RegexReplacement(Regex regex, string replacement)
    {
        if (replacement.Length > 1024 * 1024) throw new ArgumentException("Replacement text is limited to one million characters.");
        // Let .NET validate token syntax without performing any replacements or expansion.
        _ = regex.Replace(string.Empty, replacement, 0);
        var literal = new StringBuilder();
        for (int i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c != '$' || i + 1 == replacement.Length) { literal.Append(c); continue; }
            char next = replacement[i + 1]; int group = int.MinValue, end = i + 1;
            switch (next)
            {
                case '$': literal.Append('$'); i++; continue;
                case '&': group = 0; break;
                case '`': group = -1; break;
                case '\'': group = -2; break;
                case '_': group = -3; break;
                case '+': group = regex.GetGroupNumbers()[^1]; break;
                case '{':
                    int close = replacement.IndexOf('}', i + 2);
                    if (close >= 0) { int id = regex.GroupNumberFromName(replacement[(i + 2)..close]); if (id >= 0) { group = id; end = close; } }
                    break;
                default:
                    if (char.IsAsciiDigit(next))
                    {
                        int after = i + 2; while (after < replacement.Length && char.IsAsciiDigit(replacement[after])) after++;
                        string number = replacement[(i + 1)..after];
                        if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && regex.GetGroupNumbers().Contains(id)) { group = id; end = after - 1; }
                    }
                    break;
            }
            if (group == int.MinValue) { literal.Append('$'); continue; }
            if (literal.Length > 0) { parts.Add((literal.ToString(), 0)); literal.Clear(); }
            parts.Add((null, group)); i = end;
        }
        if (literal.Length > 0) parts.Add((literal.ToString(), 0));
    }

    public void Write(Match match, string input, BoundedTextWriter writer)
    {
        foreach (var part in parts)
        {
            if (part.Text is { } text) writer.Write(text.AsSpan());
            else switch (part.Group)
            {
                case -1: writer.Write(input.AsSpan(0, match.Index)); break;
                case -2: writer.Write(input.AsSpan(match.Index + match.Length)); break;
                case -3: writer.Write(input.AsSpan()); break;
                default: var group = match.Groups[part.Group]; writer.Write(input.AsSpan(group.Index, group.Length)); break;
            }
        }
    }
}

internal sealed class BoundedTextWriter(TextWriter inner, long limit, CancellationToken token) : TextWriter
{
    private long count;
    public override Encoding Encoding => inner.Encoding;
    public override void Write(ReadOnlySpan<char> text)
    {
        token.ThrowIfCancellationRequested();
        if (text.Length > limit - count) throw new InvalidOperationException($"Regular expression output exceeds the {limit:N0}-character limit. Use a smaller replacement or literal search. The document is unchanged.");
        count += text.Length;
        while (!text.IsEmpty) { token.ThrowIfCancellationRequested(); int n = Math.Min(text.Length, 32768); inner.Write(text[..n]); text = text[n..]; }
    }
}
