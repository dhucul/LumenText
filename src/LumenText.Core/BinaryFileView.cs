using System.Text;

namespace LumenText.Core;
public sealed class BinaryFileView : IDisposable
{
    public const int PageBytes = 16 * 1024;
    private readonly FileStream file;
    public long Length => file.Length;
    public BinaryFileView(string path) => file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
    public string ReadPage(long offset)
    {
        if (offset < 0 || offset > Length) throw new ArgumentOutOfRangeException(nameof(offset));
        byte[] data = new byte[(int)Math.Min(PageBytes, Length - offset)]; int read = 0;
        while (read < data.Length) { int n = RandomAccess.Read(file.SafeFileHandle, data.AsSpan(read), offset + read); if (n == 0) break; read += n; }
        var text = new StringBuilder();
        text.AppendLine("Offset             Hex bytes                                         ASCII");
        for (int i = 0; i < read; i += 16)
        {
            text.Append((offset + i).ToString("X16")).Append("   ");
            for (int j = 0; j < 16; j++) text.Append(i + j < read ? data[i + j].ToString("X2") + " " : "   ");
            text.Append("  ");
            for (int j = 0; j < 16 && i + j < read; j++) { byte b = data[i + j]; text.Append(b is >= 32 and <= 126 ? (char)b : '.'); }
            text.Append('\n');
        }
        return text.ToString();
    }
    public void Dispose() => file.Dispose();
}
