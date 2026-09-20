using System.IO;
using System.Windows;
using System.Windows.Documents;
using LumenText.Core;

namespace LumenText.App;
internal static class RichTextImport
{
    public static TextFileDocument Open(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new IOException("RTF text extraction is limited to 16 MiB source files.");
        string? text = null; Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var document = new FlowDocument(); var range = new TextRange(document.ContentStart, document.ContentEnd);
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); range.Load(file, DataFormats.Rtf);
                text = TextFileDocument.Normalize(range.Text);
                if (text.Length > DocumentImport.MaxTextCharacters) throw new IOException("The extracted RTF text exceeds the limit.");
                token.ThrowIfCancellationRequested();
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true, Name = "Lumen RTF reader" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error is OperationCanceledException) throw error;
        if (error is not null) throw new IOException("The RTF file could not be read: " + error.Message, error);
        return TextFileDocument.Import(path, "RTF text • original formatting and images are not included", writer => writer.Write(text));
    }
}
