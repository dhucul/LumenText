using System.Runtime.InteropServices;

namespace LumenText.Core;

/// <summary>A UTF-16 disk-backed piece table. Only piece metadata, undo records and requested windows live in RAM.</summary>
public sealed class DiskTextBuffer : IDisposable
{
    public const int BlockSize = 32 * 1024;
    private readonly FileStream store;
    private List<Piece> pieces = [];
    private long[] ends = [], lineEnds = [];
    private long storeEnd, nextRevision;
    private readonly List<Edit> undo = [], redo = [];
    private int transactionDepth;
    private bool rewriting;
    private void RequireEditable()
    {
        if (rewriting) throw new InvalidOperationException("An edit cannot run inside a rewrite callback.");
    }
    private List<Piece>? transactionBefore;
    private long transactionRevision;
    private record struct Piece(long Offset, int Length, int Breaks);
    private sealed record Edit(long Position, Piece[] Removed, Piece[] Inserted, long Before, long After);

    public DiskTextBuffer()
    {
        string folder = Path.Combine(Path.GetTempPath(), "LumenText");
        Directory.CreateDirectory(folder);
        store = new FileStream(Path.Combine(folder, Guid.NewGuid() + ".buffer"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.Read, BlockSize * 2, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
    }

    public long Length { get; private set; }
    public long LineCount => (lineEnds.Length == 0 ? 0 : lineEnds[^1]) + 1;
    public long Revision { get; private set; }
    public long SavedRevision { get; private set; }
    public bool IsModified => Revision != SavedRevision;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public int PieceCount => pieces.Count;
    public void MarkSaved() => SavedRevision = Revision;
    public void ClearUndoHistory()
    {
        RequireEditable();
        if (transactionDepth != 0) throw new InvalidOperationException("Cannot clear history during an edit transaction.");
        undo.Clear(); redo.Clear();
    }

    public static DiskTextBuffer FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var b = new DiskTextBuffer();
        try
        {
            b.AppendInitial(text.AsSpan());
            b.CompleteInitial();
            return b;
        }
        catch { b.Dispose(); throw; }
    }

    internal void AppendInitial(ReadOnlySpan<char> text) => pieces.AddRange(Store(text));
    internal void CompleteInitial() { Reindex(); MarkSaved(); }

    private Piece[] Store(ReadOnlySpan<char> text)
    {
        List<Piece> result = [];
        while (!text.IsEmpty)
        {
            var part = text[..Math.Min(BlockSize, text.Length)];
            int breaks = 0;
            foreach (char c in part) if (c == '\n') breaks++;
            RandomAccess.Write(store.SafeFileHandle, MemoryMarshal.AsBytes(part), storeEnd * 2);
            result.Add(new Piece(storeEnd, part.Length, breaks));
            storeEnd += part.Length;
            text = text[part.Length..];
        }
        return result.ToArray();
    }

    private int Locate(long offset)
    {
        int i = Array.BinarySearch(ends, offset + 1);
        return i < 0 ? ~i : i;
    }

    private void Reindex()
    {
        ends = new long[pieces.Count]; lineEnds = new long[pieces.Count];
        long length = 0, lines = 0;
        for (int i = 0; i < pieces.Count; i++)
        { length += pieces[i].Length; lines += pieces[i].Breaks; ends[i] = length; lineEnds[i] = lines; }
        Length = length;
    }

    public int Read(long offset, Span<char> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (offset > Length) throw new ArgumentOutOfRangeException(nameof(offset));
        int remaining = (int)Math.Min(destination.Length, Length - offset), total = remaining;
        if (remaining == 0) return 0;
        int index = Locate(offset);
        long start = index == 0 ? 0 : ends[index - 1];
        while (remaining > 0)
        {
            var p = pieces[index++];
            int within = (int)(offset - start), count = Math.Min(remaining, p.Length - within);
            ReadStore(p.Offset + within, destination[..count]);
            destination = destination[count..]; remaining -= count; offset += count; start += p.Length;
        }
        return total;
    }

    private void ReadStore(long position, Span<char> chars)
    {
        var bytes = MemoryMarshal.AsBytes(chars);
        long offset = position * 2;
        while (!bytes.IsEmpty)
        {
            int read = RandomAccess.Read(store.SafeFileHandle, bytes, offset);
            if (read == 0) throw new EndOfStreamException("The document backing store is incomplete.");
            offset += read; bytes = bytes[read..];
        }
    }

    public string Read(long offset, int count)
    {
        count = (int)Math.Min(count, Length - offset);
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        return string.Create(count, (Buffer: this, Offset: offset), (chars, s) => s.Buffer.Read(s.Offset, chars));
    }

    private Piece Slice(Piece p, int start, int length)
    {
        if (start == 0 && length == p.Length) return p;
        var chars = new char[length]; ReadStore(p.Offset + start, chars);
        return new Piece(p.Offset + start, length, chars.Count(c => c == '\n'));
    }

    private Piece[] Splice(long offset, long length, IReadOnlyCollection<Piece> inserted)
    {
        if (offset < 0 || length < 0 || offset > Length - length) throw new ArgumentOutOfRangeException(nameof(offset));
        var next = new List<Piece>(pieces.Count + inserted.Count + 2);
        var removed = new List<Piece>();
        AddRange(0, offset, next); next.AddRange(inserted);
        AddRange(offset, length, removed); AddRange(offset + length, Length - offset - length, next);
        // Finish all backing-store reads and allocation before changing live metadata.
        var result = removed.ToArray(); Publish(next); return result;

        void AddRange(long position, long count, List<Piece> destination)
        {
            if (count == 0) return;
            int index = Locate(position); long start = index == 0 ? 0 : ends[index - 1];
            while (count > 0)
            {
                var piece = pieces[index++]; int within = (int)(position - start);
                int take = (int)Math.Min(count, piece.Length - within);
                destination.Add(Slice(piece, within, take)); position += take; count -= take; start += piece.Length;
            }
        }
    }

    private void Publish(List<Piece> next)
    {
        var nextEnds = new long[next.Count]; var nextLines = new long[next.Count]; long length = 0, lines = 0;
        for (int i = 0; i < next.Count; i++) { length += next[i].Length; lines += next[i].Breaks; nextEnds[i] = length; nextLines[i] = lines; }
        pieces = next; ends = nextEnds; lineEnds = nextLines; Length = length;
    }

    public void Replace(long offset, long length, string text)
    {
        RequireEditable();
        ArgumentNullException.ThrowIfNull(text);
        if (offset < 0 || length < 0 || offset > Length - length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (length == 0 && text.Length == 0) return;
        var inserted = Store(text.AsSpan());
        var removed = Splice(offset, length, inserted);
        long before = Revision; Revision = ++nextRevision;
        if (transactionDepth == 0) PushUndo(new Edit(offset, removed, inserted, before, Revision));
    }

    private void PushUndo(Edit edit)
    {
        undo.Add(edit); redo.Clear();
        if (undo.Count > 500) undo.RemoveAt(0);
    }

    public void BeginTransaction()
    {
        RequireEditable();
        if (transactionDepth++ == 0) { transactionBefore = [.. pieces]; transactionRevision = Revision; }
    }

    public void EndTransaction()
    {
        RequireEditable();
        if (transactionDepth == 0) throw new InvalidOperationException("No edit transaction is active.");
        if (--transactionDepth == 0 && transactionBefore is not null)
        {
            if (Revision != transactionRevision)
                PushUndo(new Edit(0, transactionBefore.ToArray(), pieces.ToArray(), transactionRevision, Revision));
            transactionBefore = null;
        }
    }

    public long Undo()
    {
        RequireEditable();
        if (transactionDepth != 0) throw new InvalidOperationException("Finish the edit transaction first.");
        if (!CanUndo) return 0;
        var e = undo[^1];
        Splice(e.Position, e.Inserted.Sum(p => (long)p.Length), e.Removed);
        undo.RemoveAt(undo.Count - 1); Revision = e.Before; redo.Add(e); return e.Position;
    }

    public long Redo()
    {
        RequireEditable();
        if (transactionDepth != 0) throw new InvalidOperationException("Finish the edit transaction first.");
        if (!CanRedo) return 0;
        var e = redo[^1];
        Splice(e.Position, e.Removed.Sum(p => (long)p.Length), e.Inserted);
        redo.RemoveAt(redo.Count - 1); Revision = e.After; undo.Add(e); return e.Position;
    }

    public long GetLineNumber(long offset)
    {
        offset = Math.Clamp(offset, 0, Length);
        if (offset == Length) return LineCount;
        int i = Locate(offset);
        long before = i == 0 ? 0 : ends[i - 1];
        long lines = i == 0 ? 0 : lineEnds[i - 1];
        return lines + Read(before, (int)(offset - before)).Count(c => c == '\n') + 1;
    }

    public long GetLineOffset(long line)
    {
        line = Math.Clamp(line, 1, LineCount);
        if (line == 1) return 0;
        long target = line - 1;
        int lo = 0, hi = lineEnds.Length - 1;
        while (lo < hi) { int mid = (lo + hi) / 2; if (lineEnds[mid] >= target) hi = mid; else lo = mid + 1; }
        long offset = lo == 0 ? 0 : ends[lo - 1];
        long seen = lo == 0 ? 0 : lineEnds[lo - 1];
        var text = Read(offset, pieces[lo].Length);
        for (int j = 0; j < text.Length; j++) if (text[j] == '\n' && ++seen == target) return offset + j + 1;
        return Length;
    }

    public TextReader CreateReader(long offset = 0) => new BufferReader(this, offset);
    public void Rewrite(Action<TextReader, TextWriter> transform)
    {
        RequireEditable();
        using var reader = CreateReader();
        using var writer = new StoreWriter(this);
        long checkpoint = storeEnd;
        rewriting = true;
        Piece[] inserted, removed;
        try
        {
            transform(reader, writer);
            writer.Flush();
            inserted = writer.Result.ToArray();
            removed = pieces.ToArray();
            Publish(new List<Piece>(inserted));
        }
        catch
        {
            // The writer is the only appender during the transform.
            if (store.CanWrite)
                RandomAccess.SetLength(store.SafeFileHandle, checked(checkpoint * sizeof(char)));
            storeEnd = checkpoint;
            throw;
        }
        finally { rewriting = false; }
        long before = Revision; Revision = ++nextRevision;
        if (transactionDepth == 0) PushUndo(new Edit(0, removed, inserted, before, Revision));
    }

    private sealed class StoreWriter(DiskTextBuffer owner) : TextWriter
    {
        private readonly char[] pending = new char[BlockSize];
        private int count;
        internal readonly List<Piece> Result = [];
        public override System.Text.Encoding Encoding => System.Text.Encoding.Unicode;
        public override void Write(char value) { pending[count++] = value; if (count == pending.Length) Flush(); }
        public override void Write(string? value) { if (value is not null) Write(value.AsSpan()); }
        public override void Write(ReadOnlySpan<char> text)
        {
            while (!text.IsEmpty)
            {
                int n = Math.Min(pending.Length - count, text.Length);
                text[..n].CopyTo(pending.AsSpan(count)); count += n; text = text[n..];
                if (count == pending.Length) Flush();
            }
        }
        public override void Flush() { if (count == 0) return; Result.AddRange(owner.Store(pending.AsSpan(0, count))); count = 0; }
    }

    private sealed class BufferReader(DiskTextBuffer owner, long offset) : TextReader
    {
        private long position = offset;
        public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));
        public override int Read(Span<char> buffer) { int n = owner.Read(position, buffer); position += n; return n; }
        public override int Read() { Span<char> c = stackalloc char[1]; return Read(c) == 0 ? -1 : c[0]; }
        public override int Peek() { Span<char> c = stackalloc char[1]; return owner.Read(position, c) == 0 ? -1 : c[0]; }
    }
    public void Dispose() => store.Dispose();
}
