using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LumenText.Core;

namespace LumenText.App;

public partial class MainWindow
{
    private async Task VerifyAuditFixes(string output, List<string> log)
    {
        using (var session = new EditorSession(TextFileDocument.FromText("abc"), "I/O regression", new()))
        {
            var field = typeof(DiskTextBuffer).GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var original = (FileStream)field.GetValue(session.File.Buffer)!;
            string path = Path.Combine(output, "readonly-backing-store.bin"); System.IO.File.WriteAllBytes(path, Encoding.Unicode.GetBytes("abc"));
            using var readOnly = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            field.SetValue(session.File.Buffer, readOnly); bool rejected = false;
            try { session.Editor.Document.Insert(1, "X"); } catch (UnauthorizedAccessException) { rejected = true; }
            finally { field.SetValue(session.File.Buffer, original); }
            Require(rejected && session.Editor.Text == "abc" && session.File.Buffer.Read(0, 10) == "abc" && !session.File.IsModified, "Rejected I/O leaves view, buffer and saved state consistent");
            session.Editor.Document.Insert(1, "X"); session.Undo(); Require(session.Editor.Text == "abc", "Editing and undo work after the rejected write");
        }
        log.Add("PASS Backing-store write failure rejects the visible edit; subsequent editing and undo recover");

        using (var session = new EditorSession(TextFileDocument.FromText(string.Concat(Enumerable.Repeat("line data\n", 210000))), "Paging regression", new()))
        {
            session.LoadAt(session.File.Buffer.Length - 20000); long start = session.PageStart;
            session.Editor.Select(0, 10000); session.ReplaceSelection(""); await Idle();
            Require(!session.IsPaged && session.PageStart == 0 && session.Editor.Document.TextLength == session.File.Buffer.Length, "Shrinking loads the complete file");
            Require(session.AbsoluteCaret == start, "Paging transition preserves the logical edit position");
        }
        using (var session = new EditorSession(TextFileDocument.FromText(new string('a', 32767) + "😀" + new string('b', 50000)), "Unicode regression", new()))
        {
            long previousEnd = session.PageEnd; session.NextPage();
            Require(session.PageStart >= previousEnd && session.PageEnd > previousEnd && session.Editor.Text.StartsWith("😀"), "Next page progresses past the surrogate boundary without splitting it");
        }
        log.Add("PASS Paging threshold transition preserves content/caret and Unicode boundary navigation advances");

        const string sortSelection = "Banana\napple\nAPPLE\n";
        string sortInput = sortSelection + "carrot\n";
        var sortSession = AddSession(TextFileDocument.FromText(sortInput)); sortSession.Editor.Select(0, sortSelection.Length); SortClick(this, new());
        Require(sortSession.File.Buffer.Read(0, 100) == "apple\nAPPLE\nBanana\ncarrot\n", "Alphabetical sorting ignores case, preserves spelling/tie order and leaves the unselected next line intact");
        sortSession.Undo(); Require(sortSession.Editor.Text == sortInput, "Sort is undoable"); RemoveSession(sortSession);

        foreach (var sample in new[]
        {
            (Input: "bbb\nAAA", Start: 1, Length: 5, Expected: "AAA\nbbb"),
            (Input: "lead\nbbb\nAAA\ntail\n", Start: 6, Length: 5, Expected: "lead\nAAA\nbbb\ntail\n"),
            (Input: "bbb\nAAA\naaa\n", Start: 1, Length: 7, Expected: "AAA\nbbb\naaa\n"),
            (Input: "b\n\nA\n", Start: 1, Length: 3, Expected: "\nA\nb\n")
        })
        {
            var wholeLines = AddSession(TextFileDocument.FromText(sample.Input)); wholeLines.Editor.Select(sample.Start, sample.Length); SortClick(this, new());
            Require(wholeLines.File.Buffer.Read(0, 200) == sample.Expected && wholeLines.Editor.Text == sample.Expected, "Partial selections sort only the touched complete lines");
            wholeLines.Undo(); Require(wholeLines.Editor.Text == sample.Input && !wholeLines.File.Buffer.CanUndo, "Complete-line sort is one undoable edit"); RemoveSession(wholeLines);
        }
        foreach (var selection in new[] { (Start: 0, Length: 13), (Start: 1, Length: 2), (Start: 0, Length: 0) })
        {
            const string input = "apple\nBanana\n";
            var unchanged = AddSession(TextFileDocument.FromText(input)); unchanged.Editor.Document.Insert(0, "x"); unchanged.Undo();
            unchanged.Editor.Select(selection.Start, selection.Length); long sortRevision = unchanged.File.Buffer.Revision;
            int caret = unchanged.Editor.CaretOffset; SortClick(this, new());
            Require(unchanged.Editor.Text == input && unchanged.File.Buffer.Revision == sortRevision && !unchanged.File.IsModified && unchanged.File.Buffer.CanRedo && !unchanged.File.Buffer.CanUndo, "Unchanged sorting preserves clean state and undo/redo history");
            Require(unchanged.Editor.SelectionStart == selection.Start && unchanged.Editor.SelectionLength == selection.Length && unchanged.Editor.CaretOffset == caret, "Unchanged sorting preserves selection and caret");
            unchanged.Redo(); Require(unchanged.Editor.Text == "x" + input, "The prior redo still works after sorting"); RemoveSession(unchanged);
        }
        string longLine = new('z', 40000), pagedInput = longLine + "\nAAA\noutside\n";
        var pagedSort = AddSession(TextFileDocument.FromText(pagedInput)); pagedSort.LoadAt(39000);
        Require(pagedSort.PageStart > 0, "Sort fixture starts partway through a global line");
        pagedSort.Editor.Select((int)(39000 - pagedSort.PageStart), 1003); SortClick(this, new());
        Require(pagedSort.File.Buffer.Read(0, (int)pagedSort.File.Buffer.Length) == "AAA\n" + longLine + "\noutside\n", "Sorting expands beyond the visible window without mixing line fragments");
        pagedSort.Undo(); Require(pagedSort.File.Buffer.Read(0, (int)pagedSort.File.Buffer.Length) == pagedInput, "Paged complete-line sort supports undo"); RemoveSession(pagedSort);
        log.Add("PASS Sort expands partial selections to complete global lines, excludes the next unselected line, and preserves caret/selection/redo when unchanged");

        string encodingPath = Path.Combine(output, "reopen-encoding.txt"); System.IO.File.WriteAllText(encodingPath, "café", new UTF8Encoding(false));
        await OpenFile(encodingPath); var old = Active!; await OpenFile(encodingPath, TextEncodingKind.Windows1252);
        Require(Active != old && !sessions.Contains(old) && Active!.File.EncodingKind == TextEncodingKind.Windows1252 && Active.Editor.Text == "cafÃ©", "Forced encoding reloads an existing tab");
        RemoveSession(Active!); log.Add("PASS Alphabetical sorting ignores case, preserves capitalization/line boundaries and supports undo; explicit encoding reopens existing files");

        var replacementSession = AddSession(TextFileDocument.FromText("a a"));
        FindText.Text = "(?=a)"; ReplaceText.Text = "x"; UseRegex.IsChecked = true;
        ReplaceOneClick(this, new()); await OperationFinished(); ReplaceOneClick(this, new()); await OperationFinished();
        ReplaceOneClick(this, new()); await OperationFinished();
        Require(replacementSession.Editor.Text == "xa xa" && SearchMessage.Text.Contains("No match"), "UI zero-width replacement progresses and stops");
        RemoveSession(replacementSession); UseRegex.IsChecked = false;

        var cancelSession = AddSession(TextFileDocument.FromText(new string('x', 1000000)));
        cancelSession.Editor.Document.Insert(0, "z"); cancelSession.Editor.Select(12, 0); long revision = cancelSession.File.Buffer.Revision;
        FindText.Text = "x"; ReplaceText.Text = "y"; ReplaceAllClick(this, new()); operation!.Cancel(); await OperationFinished();
        Require(cancelSession.AbsoluteCaret == 12 && cancelSession.File.Buffer.Revision == revision && SearchMessage.Text.Contains("cancelled") && !SearchMessage.Text.Contains("Ctrl+Z"), "Cancellation keeps position and reports a distinct outcome");
        cancelSession.Undo(); Require(cancelSession.File.Buffer.Length == 1000000, "Cancellation did not consume or add an undo record"); RemoveSession(cancelSession);
        FindText.Text = ""; ReplaceText.Text = "";
        log.Add("PASS Zero-width replacement and cancelled replacement preserve progression, position and undo history");

        string preferences = Path.Combine(output, "merged-preferences.json");
        var seed = new UserSettings { Recent = ["older.txt"] }; Require(seed.TrySave(preferences), "Preference seed saved");
        var first = UserSettings.Load(preferences); var second = UserSettings.Load(preferences);
        first.SpellingDictionary["en-US"] = ["Lumenword"]; Require(first.TrySave(preferences), "First window saves a word");
        Require(first.ClearRecent(preferences), "First window clears history"); second.FontSize = 23; Require(second.TrySave(preferences), "Second window saves its changed font");
        var merged = UserSettings.Load(preferences);
        Require(merged.SpellingDictionary["en-US"].Contains("Lumenword") && merged.Recent.Count == 0 && merged.FontSize == 23, "Stale save preserves dictionary, cleared history and font change");
        var snapshots = Enumerable.Range(0, 6).Select(_ => UserSettings.Load(preferences)).ToArray();
        await Task.WhenAll(snapshots.Select((snapshot, index) => Task.Run(() =>
        {
            snapshot.SpellingDictionary["en-US"].Add("Parallelword" + index); Require(snapshot.TrySave(preferences), "Concurrent preference write succeeds");
        })));
        merged = UserSettings.Load(preferences); Require(merged.SpellingDictionary["en-US"].Count == 7, "Concurrent dictionary additions merge");
        merged.SpellingDictionary["en-US"].Remove("Lumenword"); Require(merged.TrySave(preferences) && !UserSettings.Load(preferences).SpellingDictionary["en-US"].Contains("Lumenword"), "Explicit dictionary deletion persists");
        log.Add("PASS Stale and concurrent preference saves preserve independent changes, cleared history and dictionary edits");

        var owner = new MainWindow([]) { IsDiagnostic = true, Left = -16000, Top = 0, ShowInTaskbar = false }; owner.Show(); await Idle();
        var left = DiskTextBuffer.FromText(string.Concat(Enumerable.Repeat("left\n", 20000)));
        var right = TextFileDocument.FromText(string.Concat(Enumerable.Repeat("right\n", 20000)));
        var comparison = new Comparison(left, right, DiffEngine.Compare(left, right.Buffer), "left", "right", false);
        var diff = new DiffWindow(comparison, new UserSettings()) { Owner = owner, Left = -16000, Top = 0, ShowInTaskbar = false }; diff.Show();
        string report = Path.Combine(output, "cancelled-comparison-report.txt"); System.IO.File.WriteAllText(report, "original report");
        Task export = diff.ExportToAsync(report); bool ownerClosed = false, childClosed = false;
        owner.Closed += (_, _) => ownerClosed = true; diff.Closed += (_, _) => childClosed = true;
        owner.Close(); await export; await Idle();
        Require(ownerClosed && childClosed && export.IsCompletedSuccessfully, "Owner shutdown waits for export cancellation and closes cleanly");
        Require(System.IO.File.ReadAllText(report) == "original report" && !Directory.GetFiles(output, "cancelled-comparison-report.txt.*.tmp").Any(), "Cancelled export preserves existing report and cleans temporary output");
        log.Add("PASS Main-window shutdown cancels/awaits owned diff export before disposing its inputs");

        async Task OperationFinished() { while (operation is not null) await Task.Delay(5); await Idle(); }
        Task Idle() => Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
        static void Require(bool condition, string label) { if (!condition) throw new InvalidOperationException(label); }
    }
}
