using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LumenText.Core;
using LumenText.Diagnostics;

namespace LumenText.App;
public partial class MainWindow
{
    private async Task VerifyFontsAndFormats(string output, List<string> log)
    {
        var original = (settings.FontFamilyName, settings.FontSize, settings.FontBold, settings.FontItalic);
        settings.FontFamilyName = "Georgia"; settings.FontSize = 24; settings.FontBold = true; settings.FontItalic = true;
        ApplyTextSettings();
        Require(Active!.Editor.FontFamily.Source == "Georgia" && Active.Editor.FontSize == 24 && Active.Editor.FontWeight == FontWeights.Bold && Active.Editor.FontStyle == FontStyles.Italic, "Font settings reach editor");
        var print = CreatePrintDocument("Font output test", 700, 1000);
        Require(print.FontFamily.Source == "Georgia" && print.FontSize == 24 && print.FontStyle == FontStyles.Italic, "Print output uses selected font");
        string serialized = System.Text.Json.JsonSerializer.Serialize(settings);
        var restored = System.Text.Json.JsonSerializer.Deserialize<UserSettings>(serialized)!;
        Require(restored.FontFamilyName == "Georgia" && restored.FontSize == 24 && restored.FontBold && restored.FontItalic, "Font settings survive serialization");
        var fontDialog = new FontDialog(settings) { Owner = this, WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = 0 };
        fontDialog.Show(); await Idle(); Render(fontDialog, Path.Combine(output, "font-picker.png"));
        Require(Math.Abs(fontDialog.TextSize - 24) < .001 && fontDialog.FamilyName == "Georgia", "Font dialog honors selection and point conversion"); fontDialog.Close();

        var left = DiskTextBuffer.FromText("Font output\nBefore"); var right = TextFileDocument.FromText("Font output\nAfter");
        var diff = new DiffWindow(new Comparison(left, right, DiffEngine.Compare(left, right.Buffer), "Before", "After", false), settings) { Owner = this, Left = -16000, Top = 0, ShowInTaskbar = false };
        diff.Show(); await Idle(); diff.VerifySelectedFont(settings); Render(diff, Path.Combine(output, "font-diff.png")); diff.Close();
        log.Add("PASS Installed font family, size, bold/italic, persistence, editor, print document and diff row sizing");
        settings.FontFamilyName = "Segoe UI"; settings.FontSize = 16; settings.FontBold = settings.FontItalic = false; ApplyTextSettings();

        var documents = TestDocuments.Create(Path.Combine(output, "format-samples"));
        foreach (string name in new[] { "sample.pdf", "sample.docx", "sample.xlsx", "sample.pptx", "sample.odt", "sample.epub", "sample.rtf", "sample.zip" })
        {
            byte[] before = System.IO.File.ReadAllBytes(documents[name]);
            await OpenFile(documents[name]);
            Require(Active is { } session && session.File.ImportSourcePath == documents[name] && session.File.Buffer.Length > 0, "Open document: " + name);
            if (name is "sample.pdf" or "sample.docx" or "sample.xlsx") { await Idle(); Render(this, Path.Combine(output, name + "-preview.png")); }
            var imported = Active!; imported.ReplaceSelection("Edited copy\n");
            string export = Path.Combine(output, name + "-export.txt"); imported.File.Save(export);
            Require(System.IO.File.ReadAllText(export).Contains("Edited copy"), "Export imported text");
            Require(before.SequenceEqual(System.IO.File.ReadAllBytes(documents[name])), "Original is preserved: " + name);
            RemoveSession(imported);
        }
        log.Add("PASS Main-window opening and separate text export for PDF, DOCX, XLSX, PPTX, ODT, EPUB, RTF and ZIP directory");
        await OpenFile(documents["sample.bin"]);
        Require(ActivePreview is not null && Active is null, "Binary input opens read-only preview");
        ActivePreview!.NextPage(); await Idle(); Render(this, Path.Combine(output, "hex-preview.png"));
        CloseClick(this, new RoutedEventArgs()); Require(ActivePreview is null, "Binary preview closes through standard Close command");

        string picture = Path.Combine(output, "format-samples", "sample.png");
        using (var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/LumenText.png")).Stream)
        using (var destination = System.IO.File.Create(picture)) resource.CopyTo(destination);
        await OpenFile(picture); Require(ActivePreview is { } image && image.Description.StartsWith("Image preview"), "Image opens in preview");
        await Idle(); Render(this, Path.Combine(output, "image-preview.png")); CloseClick(this, new RoutedEventArgs());
        log.Add("PASS Read-only image and bounded hex preview tabs, paging and standard close behavior");
        settings.FontFamilyName = original.FontFamilyName; settings.FontSize = original.FontSize; settings.FontBold = original.FontBold; settings.FontItalic = original.FontItalic; ApplyTextSettings();
        var menu = (MenuItem)MainMenu.Items[0]; menu.IsSubmenuOpen = true; await Idle();
        var item = (MenuItem)menu.Items[0]; Require(item.ActualHeight <= 28, "Compact menu row height"); menu.IsSubmenuOpen = false;
        log.Add("PASS Compact menu rows remain readable at no more than 28 DIPs per item");
        await Idle();
        Task Idle() => Dispatcher.InvokeAsync(() => UpdateLayout(), DispatcherPriority.ApplicationIdle).Task;
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
public partial class DiffWindow
{
    internal void VerifySelectedFont(UserSettings settings)
    {
        if (Rows.FontFamily.Source != settings.FontFamilyName || Rows.FontSize != settings.FontSize || Rows.RowHeight < settings.FontSize + 6)
            throw new InvalidOperationException("Diff text font or row height was not updated.");
    }
}
