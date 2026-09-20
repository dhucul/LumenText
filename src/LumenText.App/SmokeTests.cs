using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LumenText.Core;

namespace LumenText.App;

// Explicit diagnostic mode used by scripts/Test-Ui.ps1; it does not run during normal startup.
public partial class MainWindow
{
    internal async Task RunSmokeTests(string output)
    {
        Directory.CreateDirectory(output);
        var log = new List<string>();
        try
        {
            if (sessions.Count == 0) NewDocument();
            await VerifyAuditFixes(output, log);
            await VerifySpelling(output, log);
            await VerifyMenusAndSyntax(output, log);
            await VerifyFontsAndFormats(output, log);
            var s = Active!;
            s.ReplaceSelection("// Lumen Text · a little room to think\n\nusing System;\n\nnamespace Workspace;\n\npublic static class Program\n{\n    public static void Main()\n    {\n        var message = \"Hello, clearer workspace.\";\n        Console.WriteLine(message);\n    }\n}\n\n// Open text, source code, logs or large data files.\n// Ctrl+F to find. Ctrl+Shift+D to compare.\n");
            s.UpdateSyntax("C#");
            Check(s.File.Buffer.Read(0, 2) == "//", "WPF edits update the disk buffer");
            s.Undo(); Check(s.File.Buffer.Length == 0, "WPF document-wide undo"); s.Redo();
            Check(s.File.Buffer.Length > 0, "WPF document-wide redo");
            string path = Path.Combine(output, "ui-roundtrip.txt"); s.File.Save(path); s.RefreshHeader();
            using (var roundtrip = TextFileDocument.Open(path)) Check(roundtrip.Buffer.Read(0, 2000) == s.File.Buffer.Read(0, 2000), "UI edit/save/open round trip");
            s.LoadAt(s.File.Buffer.GetLineOffset(10));
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Render(this, Path.Combine(output, "editor-dark.png"));
            settings.Dark = false; ApplyTheme(); s.ApplySettings(settings);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Render(this, Path.Combine(output, "editor-light.png"));
            settings.Dark = true; ApplyTheme(); s.ApplySettings(settings);

            var left = DiskTextBuffer.FromText("# Release checklist\n\nversion = 1.0\ntheme = dark\nlarge_files = enabled\ncomparison = side_by_side\n\nOpen, edit, compare.\n");
            var right = TextFileDocument.FromText("# Release checklist\n\nversion = 1.1\ntheme = dark\nlarge_files = enabled\nsearch = whole_file\ncomparison = side_by_side\n\nOpen, edit, compare.\nReady to ship.\n");
            var diff = DiffEngine.Compare(left, right.Buffer);
            var diffWindow = new DiffWindow(new Comparison(left, right, diff, "release-before.txt", "release-after.txt", false)) { ShowInTaskbar = false, Left = -16000, Top = 0 };
            diffWindow.Show();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(diffWindow.IsLoaded, "WPF virtual diff view loads"); Render(diffWindow, Path.Combine(output, "diff.png")); diffWindow.Close();

            var large = TextFileDocument.New(); string chunk = string.Concat(Enumerable.Repeat("2026-09-19 INFO sample log record with a stable line index\n", 2000));
            large.Buffer.Rewrite((_, writer) => { for (int i = 0; i < 32; i++) writer.Write(chunk); });
            var paged = AddSession(large); Check(paged.IsPaged, "Large files activate windowed editing");
            long lastLine = large.Buffer.LineCount - 1; paged.LoadAt(large.Buffer.GetLineOffset(lastLine));
            Check(paged.PageStart > 0 && paged.Editor.Text.Length <= EditorSession.WindowSize, "Go to line loads a bounded window at EOF");
            long before = large.Buffer.Length; paged.ReplaceSelection("edited ");
            Check(large.Buffer.Length == before + 7, "Editing a distant window updates the full document");
            paged.Undo(); Check(large.Buffer.Length == before, "Undo works across paging");
            paged.LoadAt(large.Buffer.GetLineOffset(40000));
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Render(this, Path.Combine(output, "large-file.png"));

            // Force recycling deep into a large, disk-spooled diff collection.
            using var reader = large.Buffer.CreateReader();
            var leftLarge = new DiskTextBuffer(); leftLarge.Rewrite((_, writer) => { char[] chars = new char[65536]; int n; while ((n = reader.Read(chars, 0, chars.Length)) > 0) writer.Write(chars.AsSpan(0, n)); });
            var rightLarge = TextFileDocument.FromText("extra line\n");
            rightLarge.Buffer.Rewrite((_, writer) => { writer.Write("extra line\n"); using var r = large.Buffer.CreateReader(); char[] chars = new char[65536]; int n; while ((n = r.Read(chars, 0, chars.Length)) > 0) writer.Write(chars.AsSpan(0, n)); });
            var bigResult = await Task.Run(() => DiffEngine.Compare(leftLarge, rightLarge.Buffer));
            var bigDiff = new DiffWindow(new Comparison(leftLarge, rightLarge, bigResult, "large-left.log", "large-right.log", false)) { ShowInTaskbar = false, Left = -16000, Top = 0 };
            bigDiff.Show();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bigDiff.VerifyVirtualization(); log.Add("PASS WPF diff virtualization across " + bigResult.Count.ToString("N0") + " rows"); bigDiff.Close();
            System.IO.File.WriteAllLines(Path.Combine(output, "ui-tests.txt"), log);
            Closed += (_, _) => System.IO.File.AppendAllText(Path.Combine(output, "ui-tests.txt"), "PASS Normal clean-window close lifecycle\n");
            Environment.ExitCode = 0;
        }
        catch (Exception ex)
        { log.Add("FAIL " + ex); System.IO.File.WriteAllLines(Path.Combine(output, "ui-tests.txt"), log); Environment.ExitCode = 1; }
        finally { foreach (var session in sessions) session.File.Buffer.MarkSaved(); Close(); }
        void Check(bool condition, string label) { if (!condition) throw new InvalidOperationException(label); log.Add("PASS " + label); }
    }
    private static void Render(Window window, string path)
    {
        window.UpdateLayout();
        var visual = (FrameworkElement)window.Content;
        int width = (int)Math.Ceiling(visual.ActualWidth), height = (int)Math.Ceiling(visual.ActualHeight);
        var drawing = new DrawingVisual(); using (var context = drawing.RenderOpen()) context.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = System.IO.File.Create(path); encoder.Save(file);
    }
}
public partial class DiffWindow
{
    internal void VerifyVirtualization()
    {
        int target = Math.Max(0, comparison.Result.Count - 20); Rows.SelectedIndex = target; Rows.ScrollIntoView(rows[target]); Rows.UpdateLayout();
        int realized = 0;
        for (int i = 0; i < Rows.Items.Count; i++) if (Rows.ItemContainerGenerator.ContainerFromIndex(i) is not null) realized++;
        if (realized > 150) throw new InvalidOperationException($"Diff virtualization created {realized} row containers.");
        if (Rows.SelectedIndex != target) throw new InvalidOperationException("Diff navigation did not reach the target row.");
    }
}
