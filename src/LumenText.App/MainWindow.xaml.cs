using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Highlighting;
using LumenText.Core;
using Microsoft.Win32;

namespace LumenText.App;

public partial class MainWindow : Window
{
    private readonly UserSettings settings = UserSettings.Load();
    private readonly List<EditorSession> sessions = [];
    private readonly List<PreviewSession> previews = [];
    private readonly string[] arguments;
    private CancellationTokenSource? operation;
    private int untitled;
    private bool closing, checkingExternal, closeInProgress;
    private (EditorSession Session, string Query, SearchOptions Options, long Revision, SearchHit Hit)? lastSearch;
    private (EditorSession Session, string Query, string Replacement, SearchOptions Options, long Revision, long Caret, long NextStart)? lastReplacement;
    private readonly HashSet<EditorSession> externalNotified = [];
    private EditorSession? Active => (Tabs.SelectedItem as TabItem)?.Content as EditorSession;
    private PreviewSession? ActivePreview => (Tabs.SelectedItem as TabItem)?.Content as PreviewSession;
    private SearchOptions ReadSearchOptions() => new(MatchCase.IsChecked == true, WholeWord.IsChecked == true, UseRegex.IsChecked == true);
    private bool Busy => operation is not null;
    internal bool IsDiagnostic { get; set; }

    public MainWindow(string[] args)
    {
        arguments = args;
        InitializeComponent();
        Width = Math.Clamp(settings.Width, 900, Math.Max(900, SystemParameters.WorkArea.Width));
        Height = Math.Clamp(settings.Height, 600, Math.Max(600, SystemParameters.WorkArea.Height));
        WrapMenu.IsChecked = settings.Wrap; LinesMenu.IsChecked = settings.LineNumbers;
        WhitespaceMenu.IsChecked = settings.Whitespace; DarkMenu.IsChecked = settings.Dark;
        ApplyTheme(); BuildMenus();
        SourceInitialized += (_, _) => SetTitleTheme();
        Closed += (_, _) => { foreach (var session in sessions) session.Dispose(); sessions.Clear(); foreach (var preview in previews) preview.Dispose(); previews.Clear(); };
        Loaded += async (_, _) =>
        {
            NewDocument();
            foreach (string path in arguments.Where(a => !a.StartsWith("--") && System.IO.File.Exists(a))) await OpenFile(path);
        };
    }

    private void BuildMenus()
    {
        foreach (var kind in Enum.GetValues<TextEncodingKind>())
        {
            var item = new MenuItem { Header = EncodingName(kind), Tag = kind };
            item.Click += (_, _) => { if (Active is not { } s) return; s.File.EncodingKind = kind; s.RefreshHeader(); UpdateStatus(); };
            EncodingMenu.Items.Add(item);
        }
        foreach (var kind in Enum.GetValues<LineEndingKind>())
        {
            var item = new MenuItem { Header = kind switch { LineEndingKind.CRLF => "Windows (CRLF)", LineEndingKind.LF => "Unix (LF)", _ => "Classic Mac (CR)" }, Tag = kind };
            item.Click += (_, _) => { if (Active is not { } s) return; s.File.LineEnding = kind; s.RefreshHeader(); UpdateStatus(); };
            EolMenu.Items.Add(item);
        }
        foreach (string language in new[] { "Automatic", "Plain text" }.Concat(SyntaxCatalog.Languages))
        { var item = new MenuItem { Header = language, Tag = language }; item.Click += (_, _) => Active?.UpdateSyntax(language); SyntaxMenu.Items.Add(item); }
        RefreshRecent();
    }

    private static string EncodingName(TextEncodingKind kind) => kind switch
    { TextEncodingKind.Utf8 => "UTF-8", TextEncodingKind.Utf8Bom => "UTF-8 with BOM", TextEncodingKind.Utf16LE => "UTF-16 LE", TextEncodingKind.Utf16BE => "UTF-16 BE", TextEncodingKind.Utf32LE => "UTF-32 LE", TextEncodingKind.Utf32BE => "UTF-32 BE", _ => "Windows-1252" };

    private void RefreshRecent()
    {
        RecentMenu.Items.Clear();
        foreach (string path in settings.Recent.Take(15))
        { var item = new MenuItem { Header = path.Replace("_", "__"), ToolTip = path }; item.Click += async (_, _) => await OpenFile(path); RecentMenu.Items.Add(item); }
        bool hasHistory = RecentMenu.Items.Count > 0;
        if (!hasHistory) RecentMenu.Items.Add(new MenuItem { Header = "No recent files", IsEnabled = false });
        RecentMenu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "Clear recent files", IsEnabled = hasHistory, Tag = "clear-recent" };
        clear.Click += ClearRecentClick; RecentMenu.Items.Add(clear); RecentMenu.IsEnabled = true;
    }
    private void ClearRecentClick(object sender, RoutedEventArgs e)
    {
        if (IsDiagnostic) settings.Recent.Clear();
        else if (!settings.ClearRecent())
        { MessageBox.Show(this, "The recent-files list could not be saved. Check that the settings folder is writable.", "Clear recent files", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        RefreshRecent(); GeneralStatus.Text = "Recent file history cleared.";
    }
    private void Remember(string path)
    {
        settings.RememberFile(path, !IsDiagnostic); RefreshRecent();
    }
    private void NewDocument() => AddSession(TextFileDocument.New());
    private EditorSession AddSession(TextFileDocument document)
    {
        var session = new EditorSession(document, $"Untitled {++untitled}", settings);
        session.Updated += (_, _) => UpdateStatus();
        session.FontScaleChanged += (_, _) => ApplyTextSettings();
        session.CloseRequested += async (_, _) => await CloseSession(session);
        sessions.Add(session); Tabs.Items.Add(session.Tab); Tabs.SelectedItem = session.Tab; session.Editor.Focus(); UpdateStatus();
        return session;
    }

    private async Task OpenFile(string path, TextEncodingKind? forced = null, bool forceHex = false)
    {
        if (Busy) return;
        path = Path.GetFullPath(path);
        var existing = sessions.FirstOrDefault(s => string.Equals(s.File.FilePath ?? s.File.ImportSourcePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && !forceHex && forced is null) { Tabs.SelectedItem = existing.Tab; return; }
        if (existing is not null && forced is not null && !await ConfirmClose(existing)) return;
        var existingPreview = previews.FirstOrDefault(p => string.Equals(p.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existingPreview is not null && forced is null && (!forceHex || existingPreview.IsHex)) { Tabs.SelectedItem = existingPreview.Tab; return; }
        var result = await Run("Opening " + Path.GetFileName(path) + "…", (token, progress) =>
        {
            var inspection = forceHex ? new FileInspection(FileViewKind.Binary) : forced is not null ? new FileInspection(FileViewKind.Text, forced) : FileFormats.Inspect(path);
            if (inspection.Kind == FileViewKind.Binary) return new OpenedFile(null, null);
            if (inspection.Kind == FileViewKind.Image) return new OpenedFile(null, PreviewSession.LoadImage(path));
            try { return new OpenedFile(OpenTextDocument(path, token, progress, inspection), null); }
            catch (Exception ex) when (inspection.Kind == FileViewKind.Text && forced is null && ex is DecoderFallbackException or InvalidDataException)
            { return new OpenedFile(null, null); }
        });
        if (!result.Succeeded || result.Value is not { } opened) return;
        if (existing is not null && forced is not null) RemoveSession(existing);
        if (sessions.Count == 1 && sessions[0].File.FilePath is null && sessions[0].File.ImportSourcePath is null && sessions[0].File.Buffer.Length == 0 && !sessions[0].File.IsModified) RemoveSession(sessions[0]);
        if (opened.Document is { } doc)
        {
            AddSession(doc).ExplicitOpenEncoding = forced;
            GeneralStatus.Text = doc.ImportDescription ?? (doc.HadMixedLineEndings ? "Mixed line endings detected; saving will use " + doc.LineEnding + "." : "Opened " + Path.GetFileName(path));
        }
        else
        {
            try
            {
                var preview = new PreviewSession(path, settings, opened.Image); previews.Add(preview); Tabs.Items.Add(preview.Tab);
                preview.CloseRequested += (_, _) => ClosePreview(preview); preview.Updated += (_, _) => UpdateStatus(); Tabs.SelectedItem = preview.Tab; UpdateStatus();
            }
            catch (IOException ex) { MessageBox.Show(this, ex.Message, "Open file"); return; }
        }
        Remember(path);
    }

    private sealed record OpenedFile(TextFileDocument? Document, System.Windows.Media.Imaging.BitmapSource? Image);
    private static TextFileDocument OpenTextDocument(string path, CancellationToken token, IProgress<double>? progress = null, FileInspection? inspected = null)
    {
        var inspection = inspected ?? FileFormats.Inspect(path);
        return inspection.Kind switch
        {
            FileViewKind.Text => TextFileDocument.Open(path, token, progress, inspection.Encoding),
            FileViewKind.Rtf => RichTextImport.Open(path, token),
            FileViewKind.Binary or FileViewKind.Image => throw new IOException("This file opens in a read-only image or hex view. Comparison requires text or an extractable document."),
            _ => DocumentImport.Open(path, inspection.Kind, token, progress)
        };
    }
    private void ClosePreview(PreviewSession preview)
    { if (Busy) return; previews.Remove(preview); Tabs.Items.Remove(preview.Tab); preview.Dispose(); if (Tabs.Items.Count == 0) NewDocument(); }
    private async void OpenHexClick(object sender, RoutedEventArgs e)
    { var dialog = new OpenFileDialog { Title = "Open any file in read-only hex view", Filter = "All files (*.*)|*.*" }; if (dialog.ShowDialog(this) == true) await OpenFile(dialog.FileName, forceHex: true); }

    private enum OperationState { Succeeded, Cancelled, Failed, Busy }
    private sealed record OperationResult<T>(OperationState State, T? Value = default)
    { public bool Succeeded => State == OperationState.Succeeded; }
    private async Task<OperationResult<T>> Run<T>(string label, Func<CancellationToken, IProgress<double>, T> work)
    {
        if (Busy) return new(OperationState.Busy);
        using var source = new CancellationTokenSource(); operation = source;
        BusyLabel.Text = label; BusyProgress.IsIndeterminate = true; BusyProgress.Value = 0;
        BusyOverlay.Visibility = Visibility.Visible; MainMenu.IsEnabled = Toolbar.IsEnabled = Tabs.IsEnabled = SearchPanel.IsEnabled = false;
        var progress = new Progress<double>(p => { if (operation != source) return; BusyProgress.IsIndeterminate = false; BusyProgress.Value = p * 100; });
        try { return new(OperationState.Succeeded, await Task.Run(() => work(source.Token, progress))); }
        catch (OperationCanceledException) { GeneralStatus.Text = "Cancelled. Your document is unchanged."; return new(OperationState.Cancelled); }
        catch (DecoderFallbackException)
        { MessageBox.Show(this, "The file is not valid in the detected encoding. Use File → Open with encoding to choose Windows-1252 or the correct Unicode encoding. No text has been substituted or discarded.", "Text encoding", MessageBoxButton.OK, MessageBoxImage.Information); return new(OperationState.Failed); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Xml.XmlException or RegexMatchTimeoutException)
        { MessageBox.Show(this, ex.Message, "Lumen Text", MessageBoxButton.OK, MessageBoxImage.Warning); return new(OperationState.Failed); }
        finally
        {
            operation = null; BusyOverlay.Visibility = Visibility.Collapsed;
            MainMenu.IsEnabled = Toolbar.IsEnabled = Tabs.IsEnabled = SearchPanel.IsEnabled = true;
            UpdateStatus();
        }
    }

    private async Task<bool> SaveSession(EditorSession session, bool saveAs = false)
    {
        string? path = saveAs ? null : session.File.FilePath;
        if (path is null)
        {
            var dialog = new SaveFileDialog { Title = session.File.ImportSourcePath is null ? "Save document" : "Export extracted text", FileName = session.File.ImportSourcePath is null ? session.DisplayName : Path.GetFileNameWithoutExtension(session.File.ImportSourcePath) + ".txt", Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*", AddExtension = true, DefaultExt = ".txt" };
            if (dialog.ShowDialog(this) != true) return false; path = dialog.FileName;
        }
        var result = await Run("Saving " + Path.GetFileName(path) + "…", (token, progress) => { session.File.Save(path, cancellation: token, progress: progress); return true; });
        if (result.Succeeded) { if (session.ExplicitOpenEncoding.HasValue) session.ExplicitOpenEncoding = session.File.EncodingKind; Remember(path); externalNotified.Remove(session); session.RefreshHeader(); session.UpdateSyntax(); GeneralStatus.Text = "Saved " + Path.GetFileName(path); }
        return result.Succeeded;
    }

    private async Task<bool> ConfirmClose(EditorSession session)
    {
        if (!session.File.IsModified) return true;
        var answer = MessageBox.Show(this, $"Save changes to {session.DisplayName}?", "Unsaved changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return false;
        return answer == MessageBoxResult.No || await SaveSession(session);
    }
    private async Task CloseSession(EditorSession session)
    {
        if (Busy || !await ConfirmClose(session)) return;
        RemoveSession(session); if (Tabs.Items.Count == 0) NewDocument();
    }
    private void RemoveSession(EditorSession session)
    { sessions.Remove(session); externalNotified.Remove(session); Tabs.Items.Remove(session.Tab); session.Dispose(); }

    private void UpdateStatus()
    {
        if (ActivePreview is { } preview)
        { Title = Path.GetFileName(preview.FilePath) + " — Lumen Text"; PositionStatus.Text = "Read only"; GeneralStatus.Text = preview.FilePath; FormatStatus.Text = preview.Description; return; }
        if (Active is not { } s) return;
        long offset = s.AbsoluteCaret, line = s.File.Buffer.GetLineNumber(offset);
        long column = offset - s.File.Buffer.GetLineOffset(line) + 1;
        PositionStatus.Text = $"Ln {line:N0}, Col {column:N0}" + (s.IsBookmarked ? "   ◆" : "") + (s.Editor.SelectionLength > 0 ? $"   ·   {s.Editor.SelectionLength:N0} selected" : "");
        FormatStatus.Text = $"{s.SyntaxLanguage}   ·   {s.File.Buffer.Length:N0} chars   ·   {s.File.Buffer.LineCount:N0} lines   ·   {EncodingName(s.File.EncodingKind)}   ·   {s.File.LineEnding}   ·   {Math.Round(s.Editor.FontSize / 14 * 100)}%";
        Title = $"{s.DisplayName}{(s.File.IsModified ? " *" : "")} — Lumen Text";
        foreach (MenuItem item in EncodingMenu.Items) item.IsChecked = Equals(item.Tag, s.File.EncodingKind);
        foreach (MenuItem item in EolMenu.Items) item.IsChecked = Equals(item.Tag, s.File.LineEnding);
        foreach (MenuItem item in SyntaxMenu.Items) item.IsChecked = Equals(item.Tag, s.SyntaxMode);
    }

    private async void OpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = FileFormats.OpenFilter };
        if (dialog.ShowDialog(this) == true) foreach (string path in dialog.FileNames) await OpenFile(path);
    }
    private async void OpenEncodingClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        string? value = InputDialog.Ask(this, "Open with encoding", "Enter UTF-8, UTF-16 LE, UTF-16 BE, UTF-32 LE, UTF-32 BE or Windows-1252:", "Windows-1252");
        if (value is null) return;
        var kind = Enum.GetValues<TextEncodingKind>().Cast<TextEncodingKind?>().FirstOrDefault(k => string.Equals(EncodingName(k!.Value), value.Trim(), StringComparison.OrdinalIgnoreCase));
        if (kind is null) { MessageBox.Show(this, "Choose one of the listed encodings.", "Open with encoding"); return; }
        await OpenFile(dialog.FileName, kind);
    }
    private void NewClick(object sender, RoutedEventArgs e) { if (!Busy) NewDocument(); }
    private async void SaveClick(object sender, RoutedEventArgs e) { if (Active is { } s) await SaveSession(s); }
    private async void SaveAsClick(object sender, RoutedEventArgs e) { if (Active is { } s) await SaveSession(s, true); }
    private async void SaveAllClick(object sender, RoutedEventArgs e) { foreach (var s in sessions.Where(s => s.File.IsModified).ToArray()) if (!await SaveSession(s)) break; }
    private async void CloseClick(object sender, RoutedEventArgs e) { if (Active is { } s) await CloseSession(s); else if (ActivePreview is { } p) ClosePreview(p); }
    private void ExitClick(object sender, RoutedEventArgs e) => Close();
    private async void ReloadClick(object sender, RoutedEventArgs e) => await Reload();
    private async Task Reload()
    {
        if (Active is not { } s || (s.File.FilePath ?? s.File.ImportSourcePath) is not { } path) return;
        if (s.File.IsModified && MessageBox.Show(this, "Discard your unsaved edits and reload the file?", "Reload", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var forced = s.ExplicitOpenEncoding;
        var inspection = forced.HasValue ? new FileInspection(FileViewKind.Text, forced) : null;
        var result = await Run("Reloading…", (token, progress) => OpenTextDocument(path, token, progress, inspection));
        if (!result.Succeeded || result.Value is not { } doc) return;
        RemoveSession(s);
        AddSession(doc).ExplicitOpenEncoding = forced;
    }
    private void UndoClick(object sender, RoutedEventArgs e) => Active?.Undo();
    private void RedoClick(object sender, RoutedEventArgs e) => Active?.Redo();
    private void CutClick(object sender, RoutedEventArgs e) => Active?.Editor.Cut();
    private void CopyClick(object sender, RoutedEventArgs e) { if (Active is { } s) s.Editor.Copy(); else ActivePreview?.Copy(); }
    private void PasteClick(object sender, RoutedEventArgs e) => Active?.Editor.Paste();
    private void SelectAllClick(object sender, RoutedEventArgs e) { Active?.Editor.SelectAll(); Active?.Editor.Focus(); ActivePreview?.SelectAll(); }
    private void UppercaseClick(object sender, RoutedEventArgs e) { if (Active is { } s) s.ReplaceSelection(s.Editor.SelectedText.ToUpperInvariant(), selectInserted: true); }
    private void LowercaseClick(object sender, RoutedEventArgs e) { if (Active is { } s) s.ReplaceSelection(s.Editor.SelectedText.ToLowerInvariant(), selectInserted: true); }
    private void SortClick(object sender, RoutedEventArgs e)
    {
        if (Busy || Active is not { } s || s.Editor.SelectionLength == 0) return;
        var buffer = s.File.Buffer;
        long selectionStart = s.PageStart + s.Editor.SelectionStart;
        long selectionEnd = selectionStart + s.Editor.SelectionLength;
        long firstLine = buffer.GetLineNumber(selectionStart);
        // The exclusive endpoint can be the start of the next, unselected line.
        long lastLine = buffer.GetLineNumber(selectionEnd - 1);
        if (firstLine == lastLine) { GeneralStatus.Text = "Selected line is already in alphabetical order."; return; }
        long start = buffer.GetLineOffset(firstLine);
        long end = lastLine < buffer.LineCount ? buffer.GetLineOffset(lastLine + 1) : buffer.Length;
        long length = end - start;
        if (length > EditorSession.FullDocumentLimit)
        {
            MessageBox.Show(this, "The complete selected lines exceed the two-million-character sorting limit. Select fewer or shorter lines.", "Sort selected lines"); return;
        }
        // Read complete global lines, including any portion outside the editing window.
        string selected = buffer.Read(start, (int)length); bool terminated = selected.EndsWith('\n');
        string body = terminated ? selected[..^1] : selected;
        string sorted = string.Join("\n", body.Split('\n').Order(StringComparer.CurrentCultureIgnoreCase)) + (terminated ? "\n" : "");
        if (string.Equals(sorted, selected, StringComparison.Ordinal)) { GeneralStatus.Text = "Selected lines are already in alphabetical order."; return; }
        buffer.Replace(start, length, sorted); s.LoadAt(start, sorted.Length); s.Editor.Focus();
        GeneralStatus.Text = $"Sorted {lastLine - firstLine + 1:N0} complete lines alphabetically. Ctrl+Z to undo.";
    }
    private void DateClick(object sender, RoutedEventArgs e) => Active?.ReplaceSelection(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
    private void SpellingMenuOpened(object sender, RoutedEventArgs e)
    {
        CheckSpellingMenu.IsEnabled = !Busy && Active is not null;
        CheckSelectionSpellingMenu.IsEnabled = !Busy && Active?.Editor.SelectionLength > 0;
    }
    private void CheckSpellingClick(object sender, RoutedEventArgs e) => CheckSpelling(false);
    private void CheckSelectionSpellingClick(object sender, RoutedEventArgs e) => CheckSpelling(true);
    private void CheckSpelling(bool selection)
    {
        if (Busy) return;
        if (Active is not { } session) { GeneralStatus.Text = "Spell checking is available for editable text and extracted document text."; return; }
        if (selection && session.Editor.SelectionLength == 0) { GeneralStatus.Text = "Select the text to check first."; return; }
        new SpellingWindow(session, settings, selection, !IsDiagnostic) { Owner = this }.ShowDialog();
        session.RefreshHeader(); UpdateStatus(); session.Editor.Focus();
    }
    private void DuplicateClick(object sender, RoutedEventArgs e)
    {
        if (Active is not { } s) return;
        if (s.Editor.SelectionLength > 0) { string text = s.Editor.SelectedText; s.Editor.Select(s.Editor.SelectionStart + s.Editor.SelectionLength, 0); s.ReplaceSelection(text); }
        else
        {
            long line = s.File.Buffer.GetLineNumber(s.AbsoluteCaret), start = s.File.Buffer.GetLineOffset(line);
            long end = line < s.File.Buffer.LineCount ? s.File.Buffer.GetLineOffset(line + 1) : s.File.Buffer.Length;
            if (end - start > EditorSession.FullDocumentLimit) { MessageBox.Show(this, "Select a smaller range to duplicate. This line exceeds two million characters.", "Duplicate"); return; }
            string text = s.File.Buffer.Read(start, (int)(end - start));
            if (line == s.File.Buffer.LineCount) text = "\n" + text;
            s.File.Buffer.Replace(end, 0, text); s.LoadAt(end);
        }
    }
    private void DeleteLineClick(object sender, RoutedEventArgs e)
    {
        if (Active is not { } s) return;
        long line = s.File.Buffer.GetLineNumber(s.AbsoluteCaret), start = s.File.Buffer.GetLineOffset(line);
        long end = line < s.File.Buffer.LineCount ? s.File.Buffer.GetLineOffset(line + 1) : s.File.Buffer.Length;
        if (start == end && start > 0) start--;
        s.File.Buffer.Replace(start, end - start, ""); s.LoadAt(start);
    }
    private async void TrimClick(object sender, RoutedEventArgs e)
    {
        if (Active is not { } s) return;
        var result = await Run("Trimming trailing whitespace…", (token, _) =>
        {
            using (var scan = s.File.Buffer.CreateReader())
            {
                char[] chunk = new char[65536];
                int n;
                bool whitespace = false, found = false;
                while (!found && (n = scan.Read(chunk, 0, chunk.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    foreach (char c in chunk.AsSpan(0, n))
                    {
                        if (c == '\n' && whitespace) { found = true; break; }
                        whitespace = c is ' ' or '\t';
                    }
                }
                if (!found && !whitespace) return false;
            }
            // Keep a whitespace run on disk too: lines and whitespace runs can themselves be huge.
            s.File.Buffer.Rewrite((reader, writer) =>
            {
                char[] data = new char[65536]; long offset = 0, runStart = 0, runLength = 0; int n;
                while ((n = reader.Read(data, 0, data.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    for (int i = 0; i < n; i++, offset++)
                    {
                        char c = data[i];
                        if (c is ' ' or '\t') { if (runLength == 0) runStart = offset; runLength++; continue; }
                        if (c != '\n')
                            while (runLength > 0) { token.ThrowIfCancellationRequested(); int take = (int)Math.Min(65536, runLength); writer.Write(s.File.Buffer.Read(runStart, take)); runStart += take; runLength -= take; }
                        runLength = 0; writer.Write(c);
                    }
                }
            }); return true;
        });
        if (result.Succeeded && result.Value) { s.LoadAt(0); GeneralStatus.Text = "Trailing whitespace removed. Ctrl+Z to undo."; }
        else if (result.Succeeded) GeneralStatus.Text = "No trailing whitespace found.";
    }

    private void ShowSearch(bool replace)
    {
        SearchPanel.Visibility = Visibility.Visible; ReplaceRow.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        if (Active is { Editor.SelectionLength: > 0 and < 1000 } s) FindText.Text = s.Editor.SelectedText;
        FindText.Focus(); FindText.SelectAll();
    }
    private void FindClick(object sender, RoutedEventArgs e) => ShowSearch(false);
    private void ReplaceClick(object sender, RoutedEventArgs e) => ShowSearch(true);
    private void CloseSearchClick(object sender, RoutedEventArgs e) { SearchPanel.Visibility = Visibility.Collapsed; Active?.Editor.Focus(); }
    private async void FindNextClick(object sender, RoutedEventArgs e) => await Find(false);
    private async void FindPreviousClick(object sender, RoutedEventArgs e) => await Find(true);
    private async void FindTextKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await Find(Keyboard.Modifiers == ModifierKeys.Shift); } }
    private async Task Find(bool backwards)
    {
        if (Active is not { } s || string.IsNullOrEmpty(FindText.Text)) { ShowSearch(false); return; }
        string query = TextFileDocument.Normalize(FindText.Text); var options = ReadSearchOptions();
        long start = s.PageStart + s.Editor.SelectionStart + (backwards ? 0 : s.Editor.SelectionLength);
        if (!backwards && s.Editor.SelectionLength == 0 && lastSearch is { } last && last.Session == s && last.Query == query && last.Options == options && last.Revision == s.File.Buffer.Revision && last.Hit.Offset == start && last.Hit.Length == 0) start++;
        var result = await Run("Searching the whole file…", (token, _) => SearchEngine.FindNext(s.File.Buffer, query, options, start, backwards, token));
        if (!SearchCompleted(result)) return;
        var hit = result.Value;
        if (hit is null) { SearchMessage.Text = "No match found."; return; }
        lastSearch = (s, query, options, s.File.Buffer.Revision, hit);
        s.ShowHit(hit); SearchMessage.Text = $"Match on line {s.File.Buffer.GetLineNumber(hit.Offset):N0}. Search wraps around the file." + (hit.Length > s.Editor.SelectionLength ? " The match extends beyond this window." : "");
    }
    private async void ReplaceOneClick(object sender, RoutedEventArgs e)
    {
        if (Active is not { } s || string.IsNullOrEmpty(FindText.Text)) return;
        string query = TextFileDocument.Normalize(FindText.Text), replacement = TextFileDocument.Normalize(ReplaceText.Text); var options = ReadSearchOptions();
        long start = s.PageStart + s.Editor.SelectionStart;
        if (s.Editor.SelectionLength == 0 && lastReplacement is { } last && last.Session == s && last.Query == query && last.Replacement == replacement && last.Options == options && last.Revision == s.File.Buffer.Revision && last.Caret == start) start = last.NextStart;
        var result = await Run("Replacing next occurrence…", (token, _) => SearchEngine.ReplaceNext(s.File.Buffer, query, replacement, options, start, token));
        if (!SearchCompleted(result)) return;
        if (result.Value is not { } edit) { SearchMessage.Text = "No match found after the caret."; return; }
        long caret = edit.Hit.Offset + edit.ReplacementLength;
        s.LoadAt(caret); lastReplacement = (s, query, replacement, options, s.File.Buffer.Revision, caret, edit.NextStart);
        s.Editor.Focus(); SearchMessage.Text = "One occurrence replaced.";
    }
    private async void ReplaceAllClick(object sender, RoutedEventArgs e)
    {
        if (Active is not { } s || string.IsNullOrEmpty(FindText.Text)) return;
        string query = TextFileDocument.Normalize(FindText.Text), replacement = TextFileDocument.Normalize(ReplaceText.Text); var options = ReadSearchOptions();
        var result = await Run("Replacing throughout the file…", (token, _) => SearchEngine.ReplaceAll(s.File.Buffer, query, replacement, options, token));
        if (!SearchCompleted(result)) return;
        long count = result.Value;
        if (count > 0) { s.LoadAt(0); s.Editor.Focus(); }
        SearchMessage.Text = count > 0 ? $"{count:N0} occurrences replaced. Ctrl+Z undoes the entire operation." : "No occurrences replaced.";
    }
    private bool SearchCompleted<T>(OperationResult<T> result)
    {
        if (result.Succeeded) return true;
        SearchMessage.Text = result.State switch { OperationState.Cancelled => "Search or replacement cancelled. Your position and text are unchanged.", OperationState.Busy => "Another operation is still running.", _ => "Search or replacement failed. Your position and text are unchanged." };
        return false;
    }
    private void GoToClick(object sender, RoutedEventArgs e)
    {
        if (ActivePreview is { } preview) { preview.GoToOffset(); return; }
        if (Active is not { } s) return;
        string? value = InputDialog.Ask(this, "Go to line", $"Line number (1–{s.File.Buffer.LineCount:N0}):", s.File.Buffer.GetLineNumber(s.AbsoluteCaret).ToString());
        if (value is null) return;
        if (!long.TryParse(value, NumberStyles.AllowThousands | NumberStyles.Integer, CultureInfo.CurrentCulture, out long line) || line < 1 || line > s.File.Buffer.LineCount)
        { MessageBox.Show(this, "Enter a line number within this document.", "Go to line"); return; }
        s.LoadAt(s.File.Buffer.GetLineOffset(line)); s.Editor.Focus();
    }
    private void ToggleBookmarkClick(object sender, RoutedEventArgs e) => Active?.ToggleBookmark();
    private void NextBookmarkClick(object sender, RoutedEventArgs e) => Active?.NextBookmark(false);
    private void PreviousBookmarkClick(object sender, RoutedEventArgs e) => Active?.NextBookmark(true);

    private async void CompareClick(object sender, RoutedEventArgs e)
    {
        if (Active is not { } s) return;
        var dialog = new OpenFileDialog { Title = "Compare against " + s.DisplayName, Filter = "All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        bool ignore = IgnoreWhitespaceMenu.IsChecked == true; string rightPath = dialog.FileName;
        var outcome = await Run("Comparing files…", (token, progress) =>
        {
            DiskTextBuffer? left = null; TextFileDocument? right = null;
            try
            {
                left = new DiskTextBuffer();
                left.Rewrite((_, writer) => { using var reader = s.File.Buffer.CreateReader(); char[] data = new char[65536]; int n; while ((n = reader.Read(data, 0, data.Length)) > 0) { token.ThrowIfCancellationRequested(); writer.Write(data.AsSpan(0, n)); } });
                right = OpenTextDocument(rightPath, token);
                var result = DiffEngine.Compare(left, right.Buffer, ignore, token, progress);
                return new Comparison(left, right, result, s.DisplayName + (s.File.IsModified ? " (unsaved edits)" : ""), rightPath, ignore);
            }
            catch { left?.Dispose(); right?.Dispose(); throw; }
        });
        if (outcome.Succeeded && outcome.Value is { } comparison) new DiffWindow(comparison, settings) { Owner = this }.Show();
    }
    private async void CompareTwoClick(object sender, RoutedEventArgs e)
    {
        var a = new OpenFileDialog { Title = "Choose the left file" }; if (a.ShowDialog(this) != true) return;
        var b = new OpenFileDialog { Title = "Choose the right file" }; if (b.ShowDialog(this) != true) return;
        bool ignore = IgnoreWhitespaceMenu.IsChecked == true;
        var outcome = await Run("Comparing files…", (token, progress) =>
        {
            TextFileDocument? left = null, right = null;
            try
            {
                left = OpenTextDocument(a.FileName, token); right = OpenTextDocument(b.FileName, token);
                var result = DiffEngine.Compare(left.Buffer, right.Buffer, ignore, token, progress);
                return new Comparison(left.Buffer, right, result, a.FileName, b.FileName, ignore);
            }
            catch { left?.Dispose(); right?.Dispose(); throw; }
        });
        if (outcome.Succeeded && outcome.Value is { } comparison) new DiffWindow(comparison, settings) { Owner = this }.Show();
    }

    private void ViewOptionClick(object sender, RoutedEventArgs e)
    {
        settings.Wrap = WrapMenu.IsChecked; settings.Whitespace = WhitespaceMenu.IsChecked; settings.LineNumbers = LinesMenu.IsChecked; settings.Dark = DarkMenu.IsChecked;
        ApplyTheme(); foreach (var s in sessions) s.ApplySettings(settings); settings.Save();
    }
    private void ApplyTheme()
    {
        // GitHub Primer Primitives 11.10.0. CSS alpha-last colors are written alpha-first for WPF.
        string[] keys = ["BaseBrush", "PanelBrush", "EditorBrush", "HoverBrush", "BorderBrush", "TextBrush", "MutedBrush", "SelectionBrush", "AddedBrush", "RemovedBrush", "ModifiedBrush", "AccentBrush", "CurrentLineBrush", "AddedTextBrush", "RemovedTextBrush", "AccentButtonBrush", "AccentButtonBorderBrush", "AccentButtonTextBrush", "AccentButtonHoverBrush", "ButtonBrush", "PopupBrush", "TabAccentBrush", "MenuMutedBrush"];
        string[] dark = ["#212830", "#262C36", "#212830", "#2F3742", "#3D444D", "#D1D7E0", "#9198A1", "#2C589C", "#2646954A", "#1AE5534B", "#26AE7C14", "#478BE6", "#262C36", "#D1D7E0", "#D1D7E0", "#347D39", "#26CDD9E5", "#FFFFFF", "#3B8640", "#2A313C", "#2A313C", "#EC775C", "#9299A2"];
        string[] light = ["#F6F8FA", "#F6F8FA", "#FFFFFF", "#EFF2F5", "#D1D9E0", "#1F2328", "#59636E", "#CEE1F8", "#DAFBE1", "#FFEBE9", "#FFF8C5", "#0969DA", "#F6F8FA", "#1F2328", "#1F2328", "#1F883D", "#261F2328", "#FFFFFF", "#1C8139", "#F6F8FA", "#FFFFFF", "#FD8C73", "#59636E"];
        for (int i = 0; i < keys.Length; i++) Application.Current.Resources[keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString((settings.Dark ? dark : light)[i]));
        Application.Current.Resources[SystemColors.MenuBrushKey] = Application.Current.Resources["PopupBrush"];
        Application.Current.Resources[SystemColors.MenuTextBrushKey] = Application.Current.Resources["TextBrush"];
        Application.Current.Resources[SystemColors.ControlBrushKey] = Application.Current.Resources["PanelBrush"];
        Application.Current.Resources[SystemColors.ControlTextBrushKey] = Application.Current.Resources["TextBrush"];
        Application.Current.Resources[SystemColors.HighlightBrushKey] = Application.Current.Resources["SelectionBrush"];
        Application.Current.Resources[SystemColors.HighlightTextBrushKey] = Application.Current.Resources["TextBrush"];
        SetTitleTheme();
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    private void SetTitleTheme() { var h = new WindowInteropHelper(this).Handle; if (h != IntPtr.Zero) { int dark = settings.Dark ? 1 : 0; DwmSetWindowAttribute(h, 20, ref dark, sizeof(int)); } }
    private void FontClick(object sender, RoutedEventArgs e)
    {
        var dialog = new FontDialog(settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        settings.FontFamilyName = dialog.FamilyName; settings.FontSize = dialog.TextSize;
        settings.FontBold = dialog.IsBold; settings.FontItalic = dialog.IsItalic;
        ApplyTextSettings(); if (!IsDiagnostic) settings.Save();
    }
    internal void ApplyTextSettings()
    {
        foreach (var s in sessions) s.ApplySettings(settings);
        foreach (var preview in previews) preview.ApplySettings(settings);
        foreach (var window in Application.Current.Windows.OfType<DiffWindow>()) window.ApplyTextSettings(settings);
        UpdateStatus();
    }
    private void Zoom(double delta) { settings.FontSize = Math.Clamp(settings.FontSize + delta, 8, 96); ApplyTextSettings(); }
    private void ZoomInClick(object sender, RoutedEventArgs e) => Zoom(1);
    private void ZoomOutClick(object sender, RoutedEventArgs e) => Zoom(-1);
    private void ZoomResetClick(object sender, RoutedEventArgs e) { settings.FontSize = 14; Zoom(0); }
    private void PreviousPageClick(object sender, RoutedEventArgs e) { Active?.PreviousPage(); ActivePreview?.PreviousPage(); }
    private void NextPageClick(object sender, RoutedEventArgs e) { Active?.NextPage(); ActivePreview?.NextPage(); }
    private void TabChanged(object sender, SelectionChangedEventArgs e) { if (e.Source == Tabs) UpdateStatus(); }
    private void CancelClick(object sender, RoutedEventArgs e) => operation?.Cancel();
    private async void OnDrop(object sender, DragEventArgs e)
    { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) { e.Handled = true; foreach (string file in files.Where(System.IO.File.Exists)) await OpenFile(file); } }
    private async void OnActivated(object? sender, EventArgs e)
    {
        if (Busy || checkingExternal || Active is not { } s || externalNotified.Contains(s) || !s.File.HasExternalChanges()) return;
        checkingExternal = true; externalNotified.Add(s);
        try { if (MessageBox.Show(this, $"{s.DisplayName} changed on disk. Reload it now?\n\nChoose No to keep your current text; Save As remains available.", "File changed", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes) await Reload(); }
        finally { checkingExternal = false; }
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return; e.Cancel = true;
        if (closeInProgress) return;
        if (Busy) { operation?.Cancel(); return; }
        closeInProgress = true; IsEnabled = false;
        var comparisons = OwnedWindows.OfType<DiffWindow>().ToArray();
        try
        {
            await Task.WhenAll(comparisons.Select(window => window.StopExportAsync(forOwner: true)));
            foreach (var s in sessions.ToArray()) if (!await ConfirmClose(s)) return;
            if (!IsDiagnostic) { settings.Width = RestoreBounds.Width; settings.Height = RestoreBounds.Height; settings.Save(); }
            // Defer the second Close even if all awaits completed synchronously.
            closing = true; _ = Dispatcher.BeginInvoke(new Action(Close));
        }
        finally
        {
            closeInProgress = false; IsEnabled = true;
            if (!closing) foreach (var window in comparisons) window.ResumeAfterOwnerCloseCancelled();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Busy) { if (e.Key == Key.Escape) operation?.Cancel(); e.Handled = true; return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key; var mods = Keyboard.Modifiers;
        bool editorFocused = Active?.Editor.IsKeyboardFocusWithin == true;
        Action? action = (key, mods) switch
        {
            (Key.N, ModifierKeys.Control) => () => NewClick(this, e), (Key.O, ModifierKeys.Control) => () => OpenClick(this, e),
            (Key.S, ModifierKeys.Control) => () => SaveClick(this, e), (Key.S, ModifierKeys.Control | ModifierKeys.Shift) => () => SaveAsClick(this, e),
            (Key.S, ModifierKeys.Control | ModifierKeys.Alt) => () => SaveAllClick(this, e), (Key.W, ModifierKeys.Control) => () => CloseClick(this, e),
            (Key.F, ModifierKeys.Control) => () => ShowSearch(false), (Key.H, ModifierKeys.Control) => () => ShowSearch(true),
            (Key.G, ModifierKeys.Control) => () => GoToClick(this, e), (Key.D, ModifierKeys.Control | ModifierKeys.Shift) => () => CompareClick(this, e),
            (Key.F3, ModifierKeys.None) => () => FindNextClick(this, e), (Key.F3, ModifierKeys.Shift) => () => FindPreviousClick(this, e),
            (Key.P, ModifierKeys.Control) => () => PrintClick(this, e), (Key.F1, ModifierKeys.None) => () => HelpClick(this, e),
            (Key.F7, ModifierKeys.None) => () => CheckSpelling(false), (Key.F7, ModifierKeys.Shift) => () => CheckSpelling(true),
            (Key.Escape, ModifierKeys.None) => () => CloseSearchClick(this, e),
            (Key.Tab, ModifierKeys.Control) => () => CycleTab(1), (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift) => () => CycleTab(-1),
            (Key.Add or Key.OemPlus, ModifierKeys.Control) => () => Zoom(1), (Key.Subtract or Key.OemMinus, ModifierKeys.Control) => () => Zoom(-1),
            (Key.D0 or Key.NumPad0, ModifierKeys.Control) => () => ZoomResetClick(this, e),
            _ => null
        };
        if (action is null && editorFocused)
            action = (key, mods) switch
            {
                (Key.Z, ModifierKeys.Control) => () => Active?.Undo(), (Key.Y, ModifierKeys.Control) or (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) => () => Active?.Redo(),
                (Key.D, ModifierKeys.Control) => () => DuplicateClick(this, e), (Key.K, ModifierKeys.Control | ModifierKeys.Shift) => () => DeleteLineClick(this, e),
                (Key.F5, ModifierKeys.None) => () => DateClick(this, e), (Key.F2, ModifierKeys.Control) => () => Active?.ToggleBookmark(),
                (Key.F2, ModifierKeys.None) => () => Active?.NextBookmark(false), (Key.F2, ModifierKeys.Shift) => () => Active?.NextBookmark(true),
                (Key.PageDown, ModifierKeys.Alt) => () => Active?.NextPage(), (Key.PageUp, ModifierKeys.Alt) => () => Active?.PreviousPage(),
                (Key.Home, ModifierKeys.Control) => () => Active?.LoadAt(0), (Key.End, ModifierKeys.Control) => () => Active?.LoadAt(Active.File.Buffer.Length),
                (Key.Enter, ModifierKeys.None or ModifierKeys.Shift) => () => InsertNewline(), _ => null
            };
        if (action is not null) { e.Handled = true; action(); }
    }
    private void InsertNewline()
    {
        if (Active is not { } s) return;
        var line = s.Editor.Document.GetLineByOffset(s.Editor.CaretOffset);
        string text = s.Editor.Document.GetText(line.Offset, Math.Min(line.Length, s.Editor.CaretOffset - line.Offset));
        string indent = new(text.TakeWhile(c => c is ' ' or '\t').ToArray()); s.ReplaceSelection("\n" + indent);
    }
    private void CycleTab(int step) { if (Tabs.Items.Count > 0) Tabs.SelectedIndex = (Tabs.SelectedIndex + step + Tabs.Items.Count) % Tabs.Items.Count; Active?.Editor.Focus(); }
    private void PrintClick(object sender, RoutedEventArgs e)
    {
        if (Active is not { } s) return;
        bool selection = s.Editor.SelectionLength > 0;
        if (!selection && s.File.Buffer.Length > 500000)
        { MessageBox.Show(this, "For large files, select the text you want to print in the current window first. Printing the whole file is limited to 500,000 characters.", "Print selection"); return; }
        var dialog = new PrintDialog(); if (dialog.ShowDialog() != true) return;
        string text = selection ? s.Editor.SelectedText : s.File.Buffer.Read(0, (int)s.File.Buffer.Length);
        var flow = CreatePrintDocument(text, dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
        dialog.PrintDocument(((IDocumentPaginatorSource)flow).DocumentPaginator, s.DisplayName);
    }
    internal FlowDocument CreatePrintDocument(string text, double width, double height) => new(new Paragraph(new Run(text)))
    { FontFamily = FontDialog.ResolveFamily(settings.FontFamilyName), FontSize = settings.FontSize, FontWeight = settings.FontBold ? FontWeights.Bold : FontWeights.Normal, FontStyle = settings.FontItalic ? FontStyles.Italic : FontStyles.Normal, Foreground = Brushes.Black, Background = Brushes.White, PagePadding = new Thickness(40), ColumnWidth = double.PositiveInfinity, PageWidth = width, PageHeight = height };
    private void HelpClick(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "EDITING\nCtrl+N / O / S — new, open, save\nCtrl+Shift+S — save as · Ctrl+W — close tab\nCtrl+Z / Y — undo / redo across windows\nCtrl+D — duplicate · Ctrl+Shift+K — delete line\nTab / Shift+Tab — indent / unindent selection\nF5 — insert date and time\n\nFIND & NAVIGATE\nCtrl+F / H — find / replace in the whole file\nF3 / Shift+F3 — next / previous match\nCtrl+G — go to any line\nCtrl+Home / End — start / end of file\nAlt+Page Up / Down — previous / next editing window\nCtrl+F2 — bookmark · F2 / Shift+F2 — navigate bookmarks\n\nSPELLING\nF7 — check the whole document\nShift+F7 — check selected text\nChoose suggestions, ignore words or add personal words.\n\nCOMPARE & VIEW\nCtrl+Shift+D — compare active text with a file\nCtrl+Mouse Wheel — zoom · Ctrl+0 — reset\nCtrl+Tab — next tab · F1 — this help\n\nLarge files use editable windows. The gutter, status bar and Go to line use file-wide line numbers. Ctrl+A selects the current window. Find, Replace All, save and undo cover the whole file. Regex is limited to 8 million characters.\n\nDiff uses bounded lookahead for predictable memory use. It detects insertions, removals and changes but may group long moves as replacements. Encoding and line-ending differences are normalized for text comparison.\n\nTemporary disk space is needed for the decoded file, edits and diff results. Unsaved text is not recovered after a crash.", "Lumen Text — shortcuts and large files");
    private void AboutClick(object sender, RoutedEventArgs e) => MessageBox.Show(this, "Lumen Text 1.2.4\nA WPF editor with space for large files.\n\n.NET 11 · AvalonEdit · Inno Setup 7\n\nDisk-backed editing, whole-file search, safe saves and a streaming diff viewer.\n\nSee README.md and THIRD-PARTY-NOTICES.md in the source for build instructions and licenses.", "About Lumen Text");
}

public static class InputDialog
{
    public static string? Ask(Window owner, string title, string label, string initial)
    {
        var window = new Window { Owner = owner, Title = title, Width = 470, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var input = new TextBox { Text = initial }; panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 75 }; ok.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(ok); buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 75 }); panel.Children.Add(buttons); window.Content = panel;
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return window.ShowDialog() == true ? input.Text : null;
    }
}
