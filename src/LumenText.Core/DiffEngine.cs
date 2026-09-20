using System.Collections;

namespace LumenText.Core;

public enum DiffKind { Equal, Added, Removed, Modified }
public sealed record DiffRow(long LeftLine, long LeftOffset, long LeftLength, long RightLine, long RightOffset, long RightLength, DiffKind Kind);
internal sealed record LineInfo(long Number, long Offset, long Length, ulong Hash, string? Text);

/// <summary>Disk-spooled comparison rows. The UI requests only visible rows.</summary>
public sealed class DiffResult : IDisposable
{
    private const int RecordSize = 52;
    private readonly FileStream file;
    private readonly BinaryWriter writer;
    public int Count { get; private set; }
    public long Added { get; internal set; }
    public long Removed { get; internal set; }
    public long Modified { get; internal set; }
    public List<int> Changes { get; } = [];
    public bool NavigationTruncated { get; private set; }
    private bool lastWasChange;
    public DiffResult()
    {
        string dir = Path.Combine(Path.GetTempPath(), "LumenText"); Directory.CreateDirectory(dir);
        file = new FileStream(Path.Combine(dir, Guid.NewGuid() + ".diff"), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.Read, 65536, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
        writer = new BinaryWriter(file, System.Text.Encoding.UTF8, true);
    }
    internal void Add(LineInfo? left, LineInfo? right, DiffKind kind)
    {
        if (Count == int.MaxValue) throw new InvalidOperationException("This comparison exceeds the maximum of 2.1 billion displayed rows.");
        if (kind != DiffKind.Equal && !lastWasChange)
        { if (Changes.Count < 100000) Changes.Add(Count); else NavigationTruncated = true; }
        lastWasChange = kind != DiffKind.Equal;
        writer.Write(left?.Number ?? 0); writer.Write(left?.Offset ?? 0); writer.Write(left?.Length ?? 0);
        writer.Write(right?.Number ?? 0); writer.Write(right?.Offset ?? 0); writer.Write(right?.Length ?? 0); writer.Write((int)kind);
        Count++;
        if (kind == DiffKind.Added) Added++;
        if (kind == DiffKind.Removed) Removed++;
        if (kind == DiffKind.Modified) Modified++;
    }
    internal void Complete() => writer.Flush();
    public DiffRow this[int index]
    {
        get
        {
            if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            Span<byte> data = stackalloc byte[RecordSize]; int read = 0;
            while (read < RecordSize)
            {
                int n = RandomAccess.Read(file.SafeFileHandle, data[read..], (long)index * RecordSize + read);
                if (n == 0) throw new EndOfStreamException(); read += n;
            }
            return new(BitConverter.ToInt64(data), BitConverter.ToInt64(data[8..]), BitConverter.ToInt64(data[16..]),
                BitConverter.ToInt64(data[24..]), BitConverter.ToInt64(data[32..]), BitConverter.ToInt64(data[40..]), (DiffKind)BitConverter.ToInt32(data[48..]));
        }
    }
    public void Dispose() { writer.Dispose(); file.Dispose(); }
}

/// <summary>Streaming line comparison with a bounded synchronization window, not a quadratic whole-file LCS.</summary>
public static class DiffEngine
{
    public static DiffResult Compare(DiskTextBuffer left, DiskTextBuffer right, bool ignoreWhitespace = false,
        CancellationToken cancellation = default, IProgress<double>? progress = null, int lookAhead = 128)
    {
        if (lookAhead < 2 || lookAhead > 1024) throw new ArgumentOutOfRangeException(nameof(lookAhead));
        var result = new DiffResult();
        try
        {
            using var le = Lines(left, ignoreWhitespace, cancellation).GetEnumerator();
            using var re = Lines(right, ignoreWhitespace, cancellation).GetEnumerator();
            List<LineInfo> l = [], r = [];
            bool lend = false, rend = false;
            Fill(l, le, ref lend); Fill(r, re, ref rend);
            long handled = 0;
            while (l.Count > 0 || r.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                if (l.Count == 0) { Emit(0, r.Count); Fill(r, re, ref rend); continue; }
                if (r.Count == 0) { Emit(l.Count, 0); Fill(l, le, ref lend); continue; }
                if (Equal(l[0], r[0]))
                { result.Add(l[0], r[0], DiffKind.Equal); handled += l[0].Length + r[0].Length + 2; l.RemoveAt(0); r.RemoveAt(0); }
                else
                {
                    int li = -1, ri = -1, cost = int.MaxValue;
                    // Hash lookup makes resynchronization linear in the bounded lookahead size.
                    var candidates = new Dictionary<ulong, List<int>>();
                    for (int j = 0; j < r.Count; j++)
                    { if (!candidates.TryGetValue(r[j].Hash, out var indices)) candidates[r[j].Hash] = indices = []; indices.Add(j); }
                    for (int i = 0; i < l.Count && i < cost; i++)
                        if (candidates.TryGetValue(l[i].Hash, out var indices))
                            foreach (int j in indices)
                                if (i + j < cost && Equal(l[i], r[j])) { li = i; ri = j; cost = i + j; break; }
                    if (li >= 0) Emit(li, ri); else Emit(1, 1);
                }
                Fill(l, le, ref lend); Fill(r, re, ref rend);
                if (result.Count % 4096 == 0) progress?.Report(Math.Min(1, (double)handled / Math.Max(1, left.Length + right.Length)));
            }
            result.Complete(); return result;

            void Fill(List<LineInfo> list, IEnumerator<LineInfo> source, ref bool ended)
            { while (!ended && list.Count < lookAhead) { if (source.MoveNext()) list.Add(source.Current); else ended = true; } }
            void Emit(int lc, int rc)
            {
                for (int i = 0; i < Math.Max(lc, rc); i++)
                {
                    LineInfo? a = i < lc ? l[i] : null, b = i < rc ? r[i] : null;
                    result.Add(a, b, a is null ? DiffKind.Added : b is null ? DiffKind.Removed : DiffKind.Modified);
                    handled += (a?.Length ?? 0) + (b?.Length ?? 0) + 2;
                }
                l.RemoveRange(0, lc); r.RemoveRange(0, rc);
            }
            bool Equal(LineInfo a, LineInfo b)
            {
                if (a.Hash != b.Hash || (!ignoreWhitespace && a.Length != b.Length)) return false;
                if (a.Text is not null && b.Text is not null)
                    return ignoreWhitespace ? a.Text.Where(c => !char.IsWhiteSpace(c)).SequenceEqual(b.Text.Where(c => !char.IsWhiteSpace(c))) : a.Text == b.Text;
                if (!ignoreWhitespace)
                {
                    long pos = 0;
                    while (pos < a.Length)
                    {
                        cancellation.ThrowIfCancellationRequested(); int n = (int)Math.Min(4096, a.Length - pos);
                        if (left.Read(a.Offset + pos, n) != right.Read(b.Offset + pos, n)) return false;
                        pos += n;
                    }
                    return true;
                }
                using var aa = Characters(left, a).Where(c => !char.IsWhiteSpace(c)).GetEnumerator();
                using var bb = Characters(right, b).Where(c => !char.IsWhiteSpace(c)).GetEnumerator();
                while (true)
                { cancellation.ThrowIfCancellationRequested(); bool av = aa.MoveNext(), bv = bb.MoveNext(); if (av != bv) return false; if (!av) return true; if (aa.Current != bb.Current) return false; }
            }
        }
        catch { result.Dispose(); throw; }
    }

    private static IEnumerable<char> Characters(DiskTextBuffer buffer, LineInfo line)
    {
        long position = 0;
        while (position < line.Length)
        { string text = buffer.Read(line.Offset + position, (int)Math.Min(4096, line.Length - position)); foreach (char c in text) yield return c; position += text.Length; }
    }
    private static IEnumerable<LineInfo> Lines(DiskTextBuffer buffer, bool ignoreWhitespace, CancellationToken cancellation)
    {
        using var reader = buffer.CreateReader(); char[] chunk = new char[65536];
        long offset = 0, start = 0, number = 1, length = 0;
        const ulong basis = 14695981039346656037; ulong hash = basis; int n;
        var shortText = new System.Text.StringBuilder(256);
        while ((n = reader.Read(chunk, 0, chunk.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int i = 0; i < n; i++, offset++)
            {
                char c = chunk[i];
                if (c == '\n') { yield return new(number++, start, length, hash, length <= 4096 ? shortText.ToString() : null); start = offset + 1; length = 0; hash = basis; shortText.Clear(); }
                else { length++; if (length <= 4096) shortText.Append(c); if (!ignoreWhitespace || !char.IsWhiteSpace(c)) hash = unchecked((hash ^ c) * 1099511628211); }
            }
        }
        yield return new(number, start, length, hash, length <= 4096 ? shortText.ToString() : null);
    }
}
