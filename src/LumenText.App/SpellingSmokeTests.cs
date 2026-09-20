using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LumenText.Core;

namespace LumenText.App;
public partial class MainWindow
{
    private async Task VerifySpelling(string output, List<string> log)
    {
        string[] languages = await WindowsSpelling.LanguagesAsync();
        string language = languages.FirstOrDefault(l => l.Equals("en-US", StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("English (US) spelling is unavailable for the integration test.");
        var testSettings = new UserSettings { SpellingLanguage = language };
        const string sample = "This sentence has a mispelled word. Another mispelled word.";
        var session = AddSession(TextFileDocument.FromText(sample));
        var window = new SpellingWindow(session, testSettings, false, false) { Owner = this, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = 0 };
        window.Show(); await Idle(); await window.LastCheck;
        Require(window.CurrentResult?.Hit.Word == "mispelled", "Native spelling finds a misspelling");
        Require(window.CurrentResult!.Suggestions.Contains("misspelled", StringComparer.OrdinalIgnoreCase), "Windows spelling supplies a correction");
        await Idle(); Render(window, Path.Combine(output, "spelling-dialog.png"));
        await window.CorrectCurrentAsync("misspelled");
        Require(session.File.Buffer.Read(0, 100).StartsWith("This sentence has a misspelled word."), "Spelling correction updates buffer");
        Require(window.CurrentResult?.Hit.Word == "mispelled", "Scanning continues after length-changing correction");
        await window.IgnoreCurrentAsync(true); Require(window.CurrentResult is null, "Ignore all completes the check without changing ignored words");
        window.Close(); session.Undo(); Require(session.File.Buffer.Read(0, 200) == sample, "Spelling correction can be undone"); RemoveSession(session);
        log.Add("PASS Native Windows dictionary, suggestions, correction, ignore-all and undo");

        var dictionarySession = AddSession(TextFileDocument.FromText("mispelled mispelled"));
        var dictionaryWindow = new SpellingWindow(dictionarySession, testSettings, false, false) { Owner = this, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = 0 };
        dictionaryWindow.Show(); await Idle(); await dictionaryWindow.LastCheck;
        await dictionaryWindow.AddCurrentAsync();
        Require(dictionaryWindow.CurrentResult is null && testSettings.SpellingDictionary[language].Contains("mispelled"), "Personal dictionary suppresses later occurrences");
        string prefs = Path.Combine(output, "spelling-preferences.json"); Require(testSettings.ClearRecent(prefs), "Spelling preferences persisted");
        var restored = System.Text.Json.JsonSerializer.Deserialize<UserSettings>(System.IO.File.ReadAllText(prefs))!;
        Require(restored.SpellingDictionary[language].Contains("mispelled") && restored.SpellingLanguage == language, "Spelling dictionary and language survive reloading");
        dictionaryWindow.Close(); RemoveSession(dictionarySession);
        log.Add("PASS Personal spelling dictionary and per-language preferences persist");

        using (var large = DiskTextBuffer.FromText(new string(' ', EditorSession.FullDocumentLimit + 100) + "mispelled"))
        {
            var found = await WindowsSpelling.FindNextAsync(large, 0, large.Length, language, new(), new HashSet<string>(), default);
            Require(found?.Hit.Offset == EditorSession.FullDocumentLimit + 100, "Native scan reaches a misspelling beyond the visible editing window");
        }
        using (var range = DiskTextBuffer.FromText("mispelled correct mispelled"))
        {
            var selected = await WindowsSpelling.FindNextAsync(range, 10, 17, language, new(), new HashSet<string>(), default);
            Require(selected is null, "Selected range excludes surrounding mistakes");
            bool cancelled = false;
            try { await WindowsSpelling.FindNextAsync(range, 0, range.Length, language, new(), new HashSet<string>(), new CancellationToken(true)); } catch (OperationCanceledException) { cancelled = true; }
            Require(cancelled, "Spelling scan honors cancellation");
        }
        log.Add("PASS Document-wide native spelling beyond 2 Mi characters, selection boundaries and cancellation");
        if (sessions.Count == 0) NewDocument();
        SpellingMenu.IsSubmenuOpen = true; await Idle();
        var popup = (Popup)SpellingMenu.Template.FindName("PART_Popup", SpellingMenu);
        Capture((FrameworkElement)popup.Child, Path.Combine(output, "spelling-menu.png")); SpellingMenu.IsSubmenuOpen = false;
        Require(CheckSpellingMenu.InputGestureText == "F7" && CheckSelectionSpellingMenu.InputGestureText == "Shift+F7", "Spelling menu shortcuts");
        Task Idle() => Dispatcher.InvokeAsync(() => UpdateLayout(), DispatcherPriority.ApplicationIdle).Task;
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
