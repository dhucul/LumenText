using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using LumenText.Core;
using Path = System.IO.Path;

namespace LumenText.App;

public partial class MainWindow
{
    private async Task VerifyMenusAndSyntax(string output, List<string> log)
    {
        var recentBefore = settings.Recent.ToList();
        settings.Recent = [Path.Combine(output, "example-one.txt"), Path.Combine(output, "example-two.txt")];
        RefreshRecent();
        int sessionCount = sessions.Count;
        var clearHistory = RecentMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, "clear-recent"));
        if (!clearHistory.IsEnabled) throw new InvalidOperationException("Clear recent files was not enabled.");
        clearHistory.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (settings.Recent.Count != 0 || sessions.Count != sessionCount || RecentMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, "clear-recent")).IsEnabled)
            throw new InvalidOperationException("Clear recent files did not clear only the history.");
        var storedPreferences = new UserSettings { FontFamilyName = "Georgia", FontSize = 21, Dark = false, Recent = ["old-file.txt"] };
        string preferencePath = Path.Combine(output, "cleared-preferences.json");
        if (!storedPreferences.ClearRecent(preferencePath)) throw new InvalidOperationException("Could not persist cleared history.");
        var savedPreferences = System.Text.Json.JsonSerializer.Deserialize<UserSettings>(System.IO.File.ReadAllText(preferencePath))!;
        if (savedPreferences.Recent.Count != 0 || savedPreferences.FontFamilyName != "Georgia" || savedPreferences.FontSize != 21 || savedPreferences.Dark)
            throw new InvalidOperationException("Clearing history changed unrelated preferences.");
        log.Add("PASS Clear recent files empties the menu and saved history while preserving open tabs and other preferences");
        settings.Recent = recentBefore; RefreshRecent();
        foreach (bool dark in new[] { true, false })
        {
            settings.Dark = dark; ApplyTheme(); foreach (var session in sessions) session.ApplySettings(settings);
            string theme = dark ? "dark" : "light";
            var file = (MenuItem)MainMenu.Items[0];
            file.IsSubmenuOpen = true;
            await Idle();
            var filePopup = GetPopup(file);
            ValidateMenuItem((MenuItem)file.Items[0], filePopup);
            // Exercise a real disabled entry without changing the user's recent files.
            bool recentEnabled = RecentMenu.IsEnabled; RecentMenu.IsEnabled = false;
            ValidateMenuItem(RecentMenu, filePopup); RecentMenu.IsEnabled = recentEnabled;
            Capture(filePopup, Path.Combine(output, $"menu-file-{theme}.png"));
            file.IsSubmenuOpen = false;

            var format = (MenuItem)MainMenu.Items[4]; format.IsSubmenuOpen = true;
            await Idle(); EncodingMenu.IsSubmenuOpen = true; await Idle();
            var nested = GetPopup(EncodingMenu);
            ValidateMenuItem((MenuItem)EncodingMenu.Items[0], nested);
            var checkedItem = EncodingMenu.Items.Cast<MenuItem>().First(i => i.IsChecked);
            var check = (System.Windows.Shapes.Path)checkedItem.Template.FindName("CheckMark", checkedItem);
            Require(check.Visibility == Visibility.Visible, "Checked encoding glyph is visible");
            Capture(nested, Path.Combine(output, $"menu-encoding-{theme}.png"));
            EncodingMenu.IsSubmenuOpen = false; format.IsSubmenuOpen = false;

            var view = (MenuItem)MainMenu.Items[3]; view.IsSubmenuOpen = true; await Idle();
            SyntaxMenu.IsSubmenuOpen = true; await Idle();
            var languagePopup = GetPopup(SyntaxMenu);
            foreach (string language in new[] { "C", "C++", "Assembly" })
                ValidateMenuItem(SyntaxMenu.Items.Cast<MenuItem>().Single(i => Equals(i.Tag, language)), languagePopup);
            Capture(languagePopup, Path.Combine(output, $"menu-languages-{theme}.png"));
            SyntaxMenu.IsSubmenuOpen = false; view.IsSubmenuOpen = false;

            var context = Active!.Editor.ContextMenu; context.PlacementTarget = Active.Editor; context.IsOpen = true; await Idle();
            var contextSurface = (Border)context.Template.FindName("PopupSurface", context);
            ValidateMenuItem((MenuItem)context.Items[0], contextSurface);
            Capture(contextSurface, Path.Combine(output, $"menu-context-{theme}.png")); context.IsOpen = false;
            Require(Contrast((SolidColorBrush)FindResource("TextBrush"), (SolidColorBrush)FindResource("HoverBrush")) >= 4.5, "Highlighted menu contrast");
            log.Add($"PASS {theme} dropdown, nested, checked, disabled, shortcut and context-menu contrast (at least 4.5:1)");

            VerifyDefinition("example.c", "C", "#include <stdio.h>\nint main(void) {\n  // readable comment\n  printf(\"hello\\\"world\");\n  return 42;\n}", dark, ["Directive", "Type", "Comment", "Function", "String", "Control", "Number"]);
            VerifyDefinition("example.hpp", "C++", "template<typename T>\nclass Widget {\npublic:\n  constexpr int size() { return 42; }\n};", dark, ["Keyword", "Type", "Function", "Control", "Number"]);
            VerifyDefinition("example.asm", "Assembly", "; x64 sample\nsection .text\nglobal _start\n_start:\n  MOV rax, 0x2A\n  lea rcx, [message]\n  call print\n  ret\nmessage: db \"hello\", 0", dark, ["Comment", "Directive", "Label", "Keyword", "Register", "Number", "Control", "String"]);
            foreach (string extension in new[] { ".asm", ".s", ".S", ".inc", ".nasm", ".masm", ".gas", ".arm" })
                Require(SyntaxCatalog.Resolve("file" + extension, "Automatic", dark)?.Name == "Assembly", "Assembly extension " + extension);
            foreach (string extension in new[] { ".cpp", ".cc", ".cxx", ".hpp", ".h", ".hh", ".hxx", ".ipp", ".ixx", ".cppm", ".C" })
                Require(SyntaxCatalog.Resolve("file" + extension, "Automatic", dark)?.Name == "C++", "C++ extension " + extension);
            foreach (string extension in new[] { ".cs", ".py", ".js", ".json", ".xml", ".html", ".css", ".sql" })
                Require(SyntaxCatalog.Resolve("file" + extension, "Automatic", dark) is not null, "Built-in language " + extension);
            Require(SyntaxCatalog.Resolve("file.cpp", "Plain text", dark) is null, "Plain text disables highlighting");
            log.Add($"PASS {theme} C, C++, assembly token coloring and automatic extension detection; common built-in languages retained");

            // Exercise actual editor opening and render the resulting token colors.
            foreach (var sample in new[]
            {
                (Name: "syntax-example.cpp", Text: "// C++ · automatic syntax coloring\n#include <iostream>\n#include <vector>\n\ntemplate<typename T>\nclass Buffer {\npublic:\n    constexpr int capacity() const { return 4096; }\n\n    void write(const T& value) {\n        std::cout << \"Stored value: \" << value << '\\n';\n    }\n};\n\nint main() {\n    Buffer<int> buffer;\n    buffer.write(0x2A);\n    return 0;\n}\n"),
                (Name: "syntax-example.asm", Text: "; Assembly · instructions, registers, labels and data\nbits 64\nsection .text\nglobal _start\n\n_start:\n    push rbp\n    mov rbp, rsp\n    mov rax, 0x2A\n    lea rcx, [message]\n    call print_message\n    cmp eax, 0\n    jne .done\n    xor eax, eax\n.done:\n    pop rbp\n    ret\n\nsection .data\nmessage: db \"Hello from assembly\", 0\n")
            })
            {
                string path = Path.Combine(output, sample.Name); System.IO.File.WriteAllText(path, sample.Text);
                var preview = AddSession(TextFileDocument.Open(path)); await Idle();
                string expected = sample.Name.EndsWith(".cpp") ? "C++" : "Assembly";
                Require(preview.SyntaxLanguage == expected, "Open automatically selects " + expected);
                Render(this, Path.Combine(output, $"syntax-{(expected == "C++" ? "cpp" : "asm")}-{theme}.png"));
                preview.UpdateSyntax("C"); preview.ApplySettings(settings); preview.File.Save(path); preview.UpdateSyntax();
                Require(preview.SyntaxLanguage == "C", "Manual language survives theme updates and saving");
                preview.UpdateSyntax("Automatic"); Require(preview.SyntaxLanguage == expected, "Automatic mode restores extension detection");
                RemoveSession(preview);
            }
        }
        settings.Dark = true; ApplyTheme(); foreach (var session in sessions) session.ApplySettings(settings);
        await Idle();

        Task Idle() => Dispatcher.InvokeAsync(() => { UpdateLayout(); }, DispatcherPriority.ApplicationIdle).Task;
        Border GetPopup(MenuItem item)
        {
            item.ApplyTemplate(); var popup = (Popup)item.Template.FindName("PART_Popup", item);
            Require(popup.IsOpen && popup.Child is Border, "Menu popup opened");
            return (Border)popup.Child;
        }
        void ValidateMenuItem(MenuItem item, Border popup)
        {
            item.ApplyTemplate(); var header = (AccessText)item.Template.FindName("HeaderText", item);
            Require(Contrast((SolidColorBrush)header.Foreground, (SolidColorBrush)popup.Background) >= 4.5, "Readable menu label: " + item.Header);
            if (item.Template.FindName("ShortcutText", item) is TextBlock shortcut && !string.IsNullOrEmpty(shortcut.Text))
                Require(Contrast((SolidColorBrush)shortcut.Foreground, (SolidColorBrush)popup.Background) >= 4.5, "Readable keyboard shortcut");
            Require(item.FontSize >= 13, "Menu type size");
        }
        static void Require(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    }

    private static void VerifyDefinition(string fileName, string language, string text, bool dark, string[] categories)
    {
        var definition = SyntaxCatalog.Resolve(fileName, "Automatic", dark) ?? throw new InvalidOperationException("Missing language: " + fileName);
        if (definition.Name != language) throw new InvalidOperationException("Incorrect language: " + fileName);
        var document = new TextDocument(text); using var highlighter = new DocumentHighlighter(document, definition);
        var found = new HashSet<string>();
        for (int i = 1; i <= document.LineCount; i++)
            foreach (var section in highlighter.HighlightLine(i).Sections)
                if (section.Length > 0 && section.Color.Name is { } name) found.Add(name);
        foreach (string category in categories)
            if (!found.Contains(category)) throw new InvalidOperationException($"{language} did not color {category} tokens. Found: {string.Join(", ", found)}");
    }

    private static double Contrast(SolidColorBrush foreground, SolidColorBrush background)
    {
        static double Luminance(Color c)
        {
            static double Channel(byte channel) { double value = channel / 255.0; return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4); }
            return .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
        }
        double a = Luminance(foreground.Color), b = Luminance(background.Color);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }
    private static void Capture(FrameworkElement element, string path)
    {
        element.UpdateLayout(); int width = (int)Math.Ceiling(element.ActualWidth), height = (int)Math.Ceiling(element.ActualHeight);
        if (width < 10 || height < 10) throw new InvalidOperationException("Popup did not render.");
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen()) context.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = System.IO.File.Create(path); encoder.Save(file);
    }
}
