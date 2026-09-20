using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit;
using LumenText.Core;

namespace LumenText.App;
public sealed class PreviewSession : UserControl, IDisposable
{
    public string FilePath { get; }
    public bool IsHex => binary is not null;
    public TabItem Tab { get; } = new();
    public string Description { get; private set; }
    public event EventHandler? CloseRequested;
    public event EventHandler? Updated;
    private readonly BinaryFileView? binary;
    private readonly TextEditor? editor;
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private long offset;
    private Button? previous, next;
    public PreviewSession(string path, UserSettings settings, BitmapSource? image = null)
    {
        FilePath = path; var root = new DockPanel(); var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        var bar = new Border { Padding = new Thickness(10, 7, 10, 7), Child = toolbar }; bar.SetResourceReference(Border.BackgroundProperty, "PanelBrush"); DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        if (image is not null)
        {
            Description = $"Image preview • {image.PixelWidth:N0} × {image.PixelHeight:N0} preview pixels • first frame • read only";
            var picture = new Image { Source = image, Stretch = Stretch.Uniform, Margin = new Thickness(20) };
            var viewport = new ScrollViewer { Content = picture, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var fit = new Button { Content = "Fit" }; var actual = new Button { Content = "Actual size" };
            fit.Click += (_, _) => { picture.Stretch = Stretch.Uniform; viewport.HorizontalScrollBarVisibility = viewport.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled; };
            actual.Click += (_, _) => { picture.Stretch = Stretch.None; viewport.HorizontalScrollBarVisibility = viewport.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; };
            toolbar.Children.Add(fit); toolbar.Children.Add(actual); root.Children.Add(viewport);
            status.Text = Description;
        }
        else
        {
            binary = new BinaryFileView(path); Description = "Hex / ASCII • read only";
            if (Path.GetExtension(path).ToLowerInvariant() is ".doc" or ".ppt") Description = "Legacy Office binary • use DOCX/PPTX for extracted text";
            previous = new Button { Content = "← Previous" }; next = new Button { Content = "Next →" }; var go = new Button { Content = "Go to offset…" };
            previous.Click += (_, _) => PreviousPage(); next.Click += (_, _) => NextPage(); go.Click += (_, _) => GoToOffset();
            toolbar.Children.Add(previous); toolbar.Children.Add(next); toolbar.Children.Add(go);
            editor = new TextEditor { IsReadOnly = true, ShowLineNumbers = false, Padding = new Thickness(12) };
            editor.SetResourceReference(BackgroundProperty, "EditorBrush"); editor.SetResourceReference(ForegroundProperty, "TextBrush");
            editor.Options.EnableHyperlinks = false; editor.Options.EnableEmailHyperlinks = false;
            var menu = new ContextMenu(); var copy = new MenuItem { Header = "Copy", InputGestureText = "Ctrl+C" }; copy.Click += (_, _) => editor.Copy(); menu.Items.Add(copy); editor.ContextMenu = menu;
            root.Children.Add(editor); ApplySettings(settings); Load(0);
        }
        toolbar.Children.Add(status); Content = root;
        var header = new StackPanel { Orientation = Orientation.Horizontal }; header.Children.Add(new TextBlock { Text = Path.GetFileName(path) + (image is null ? "  [hex]" : "  [image]"), VerticalAlignment = VerticalAlignment.Center });
        var close = new Button { Content = "×", Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(10, 0, 0, 0) }; close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty); header.Children.Add(close);
        Tab.Header = header; Tab.ToolTip = path; Tab.Content = this;
    }
    public static BitmapSource LoadImage(string path)
    {
        if (new FileInfo(path).Length > 128L * 1024 * 1024) throw new IOException("Image preview is limited to 128 MiB. Use the hex view for larger files.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 128_000_000) throw new IOException("The image dimensions exceed the preview limit.");
        int width = Math.Min(frame.PixelWidth, 2048); stream.Position = 0;
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.DecodePixelWidth = width; image.EndInit(); image.Freeze(); return image;
    }
    public void ApplySettings(UserSettings settings)
    {
        if (editor is null) return; editor.FontFamily = new FontFamily("Consolas"); editor.FontSize = Math.Clamp(settings.FontSize, 8, 96);
        editor.ToolTip = "Hex bytes use a fixed-width font to keep columns aligned.";
        editor.FontWeight = settings.FontBold ? FontWeights.Bold : FontWeights.Normal; editor.FontStyle = settings.FontItalic ? FontStyles.Italic : FontStyles.Normal;
    }
    public void Copy() => editor?.Copy();
    public void SelectAll() { editor?.SelectAll(); editor?.Focus(); }
    public void PreviousPage() { if (binary is not null) Load(Math.Max(0, offset - BinaryFileView.PageBytes)); }
    public void NextPage() { if (binary is not null && offset + BinaryFileView.PageBytes < binary.Length) Load(offset + BinaryFileView.PageBytes); }
    public void GoToOffset()
    {
        if (binary is null) return;
        string? value = InputDialog.Ask(Window.GetWindow(this), "Go to byte offset", $"Decimal offset (0–{Math.Max(0, binary.Length - 1):N0}) or hexadecimal with 0x:", "0x" + offset.ToString("X"));
        if (value is null) return;
        bool hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!long.TryParse(hex ? value[2..] : value, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out long position) || position < 0 || position >= Math.Max(1, binary.Length))
        { MessageBox.Show(Window.GetWindow(this), "Enter an offset within the file.", "Go to offset"); return; }
        Load(position - position % 16);
    }
    private void Load(long position)
    {
        if (binary is null || editor is null) return;
        try
        {
            offset = Math.Clamp(position, 0, Math.Max(0, binary.Length - 1)); editor.Text = binary.ReadPage(offset);
            status.Text = $"Bytes {offset:N0}–{Math.Min(binary.Length, offset + BinaryFileView.PageBytes):N0} of {binary.Length:N0} • read only";
            previous!.IsEnabled = offset > 0; next!.IsEnabled = offset + BinaryFileView.PageBytes < binary.Length; Updated?.Invoke(this, EventArgs.Empty);
        }
        catch (IOException ex) { status.Text = ex.Message; }
    }
    public void Dispose() => binary?.Dispose();
}
