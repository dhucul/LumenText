using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using LumenText.Core;
using System.Globalization;
using System.IO;

namespace LumenText.App;

public sealed class EditorSession : UserControl, IDisposable
{
    public const int WindowSize = 128 * 1024;
    public const int FullDocumentLimit = 2 * 1024 * 1024;
    public TextFileDocument File { get; }
    internal TextEncodingKind? ExplicitOpenEncoding { get; set; }
    public TextEditor Editor { get; } = new();
    public long PageStart { get; private set; }
    public long PageLine { get; private set; } = 1;
    public long PageEnd => PageStart + Editor.Document.TextLength;
    public bool IsPaged => File.Buffer.Length > FullDocumentLimit || longLine;
    public long AbsoluteCaret => PageStart + Editor.CaretOffset;
    public string DisplayName => File.FilePath is not null ? Path.GetFileName(File.FilePath) : File.ImportSourcePath is not null ? Path.GetFileName(File.ImportSourcePath) + " (text)" : UntitledName;
    public string UntitledName { get; }
    public TabItem Tab { get; } = new();
    public event EventHandler? Updated;
    public event EventHandler? CloseRequested;
    public event EventHandler? FontScaleChanged;
    private readonly TextBlock tabTitle = new(), pageLabel = new();
    private readonly Button previous = new() { Content = "← Previous", ToolTip = "Previous window • Alt+Page Up" };
    private readonly Button next = new() { Content = "Next →", ToolTip = "Next window • Alt+Page Down" };
    private readonly DockPanel paging = new() { LastChildFill = true };
    private bool loading, longLine, viewWasPaged, disposed, reconcilePending;
    private bool darkTheme;
    public string SyntaxMode { get; private set; } = "Automatic";
    public string SyntaxLanguage => Editor.SyntaxHighlighting?.Name ?? "Plain text";
    private readonly ThemeHighlightTransformer themeHighlighter;
    private readonly AbsoluteLineMargin lineMargin;
    private readonly SortedSet<long> bookmarks = [];

    public EditorSession(TextFileDocument file, string name, UserSettings settings)
    {
        File = file; UntitledName = name;
        if (file.ImportSourcePath is not null) SyntaxMode = "Plain text";
        // Avoid asking the WPF formatter to shape a multi-megabyte single line.
        string probe = file.Buffer.Read(0, (int)Math.Min(FullDocumentLimit, file.Buffer.Length));
        longLine = probe.Split('\n').Any(line => line.Length > 16000);
        var root = new DockPanel();
        var bar = new Border { Padding = new Thickness(12, 7, 12, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
        bar.SetResourceReference(Border.BackgroundProperty, "PanelBrush"); bar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        pageLabel.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); pageLabel.VerticalAlignment = VerticalAlignment.Center;
        pageLabel.Margin = new Thickness(12, 0, 12, 0);
        paging.Children.Add(previous); paging.Children.Add(next); paging.Children.Add(pageLabel); bar.Child = paging;
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        Editor.FontFamily = new FontFamily("Cascadia Mono, Consolas"); Editor.Padding = new Thickness(5, 12, 12, 12);
        Editor.SetResourceReference(BackgroundProperty, "EditorBrush"); Editor.SetResourceReference(ForegroundProperty, "TextBrush");
        Editor.SetResourceReference(TextEditor.LineNumbersForegroundProperty, "MutedBrush");
        Editor.TextArea.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionBrushProperty, "SelectionBrush");
        Editor.TextArea.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionForegroundProperty, "TextBrush");
        Editor.Options.IndentationSize = 4; Editor.Options.ConvertTabsToSpaces = true; Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false; Editor.Options.HighlightCurrentLine = true;
        Editor.TextArea.TextView.SetResourceReference(TextView.CurrentLineBackgroundProperty, "CurrentLineBrush");
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        Editor.Document.UndoStack.SizeLimit = 0;
        // A single document-wide history remains valid when crossing page boundaries.
        Editor.Document.Changing += DocumentChanging;
        Editor.Document.Changed += DocumentChanged;
        Editor.Document.UpdateFinished += (_, _) =>
        {
            if (loading || viewWasPaged == IsPaged || reconcilePending) return;
            reconcilePending = true;
            _ = Dispatcher.BeginInvoke(new Action(() => { reconcilePending = false; ReconcileView(); }));
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) => Updated?.Invoke(this, EventArgs.Empty);
        var context = new ContextMenu();
        void AddAction(string label, string shortcut, Action action)
        { var item = new MenuItem { Header = label, InputGestureText = shortcut }; item.Click += (_, _) => action(); context.Items.Add(item); }
        AddAction("Undo", "Ctrl+Z", Undo); AddAction("Redo", "Ctrl+Y", Redo); context.Items.Add(new Separator());
        AddAction("Cut", "Ctrl+X", Editor.Cut); AddAction("Copy", "Ctrl+C", Editor.Copy); AddAction("Paste", "Ctrl+V", Editor.Paste);
        AddAction("Select window", "Ctrl+A", Editor.SelectAll); Editor.ContextMenu = context;
        Editor.PreviewTextInput += (_, e) => { if (e.Text.Contains('\r')) { e.Handled = true; ReplaceSelection(TextFileDocument.Normalize(e.Text)); } };
        DataObject.AddPastingHandler(Editor, (_, e) =>
        {
            if (e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText))
            {
                var text = e.SourceDataObject.GetData(DataFormats.UnicodeText) as string ?? "";
                e.CancelCommand(); ReplaceSelection(TextFileDocument.Normalize(text));
            }
        });
        themeHighlighter = new ThemeHighlightTransformer(() => settings.Dark);
        lineMargin = new AbsoluteLineMargin(this) { Margin = new Thickness(0, 0, 7, 0) };
        Editor.TextArea.LeftMargins.Insert(0, lineMargin);
        Editor.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            { settings.FontSize = Math.Clamp(settings.FontSize + (e.Delta > 0 ? 1 : -1), 8, 96); Editor.FontSize = settings.FontSize; e.Handled = true; FontScaleChanged?.Invoke(this, EventArgs.Empty); Updated?.Invoke(this, EventArgs.Empty); }
        };
        previous.Click += (_, _) => PreviousPage(); next.Click += (_, _) => NextPage();
        root.Children.Add(Editor); Content = root;
        var header = new StackPanel { Orientation = Orientation.Horizontal }; tabTitle.VerticalAlignment = VerticalAlignment.Center; header.Children.Add(tabTitle);
        tabTitle.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = Tab });
        tabTitle.SetBinding(TextBlock.FontWeightProperty, new System.Windows.Data.Binding("FontWeight") { Source = Tab });
        var close = new Button { Content = "×", Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(12, 0, 0, 0), BorderThickness = new Thickness(0), ToolTip = "Close tab • Ctrl+W" };
        close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty); header.Children.Add(close);
        Tab.Header = header; Tab.Content = this;
        ApplySettings(settings); UpdateSyntax(); LoadAt(0);
    }

    public void ApplySettings(UserSettings s)
    {
        darkTheme = s.Dark;
        Editor.FontFamily = FontDialog.ResolveFamily(s.FontFamilyName);
        Editor.FontSize = Math.Clamp(s.FontSize, 8, 96);
        Editor.FontWeight = s.FontBold ? FontWeights.Bold : FontWeights.Normal;
        Editor.FontStyle = s.FontItalic ? FontStyles.Italic : FontStyles.Normal;
        Editor.WordWrap = s.Wrap; Editor.ShowLineNumbers = false;
        lineMargin.Visibility = s.LineNumbers ? Visibility.Visible : Visibility.Collapsed;
        lineMargin.InvalidateMeasure(); lineMargin.InvalidateVisual();
        Editor.Options.ShowSpaces = s.Whitespace; Editor.Options.ShowTabs = s.Whitespace;
        UpdateSyntax();
        Editor.TextArea.TextView.Redraw();
    }

    public void UpdateSyntax(string? language = null)
    {
        if (language is not null) SyntaxMode = language;
        Editor.SyntaxHighlighting = SyntaxCatalog.Resolve(File.FilePath, SyntaxMode, darkTheme);
        Editor.TextArea.TextView.LineTransformers.Remove(themeHighlighter);
        Editor.TextArea.TextView.LineTransformers.Add(themeHighlighter);
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void DocumentChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (loading) return;
        // AvalonEdit has not mutated yet: an I/O failure rejects the visible edit too.
        File.Buffer.Replace(PageStart + e.Offset, e.RemovalLength, e.InsertedText.Text);
    }
    private void DocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (loading) return;
        if (e.InsertionLength > 16000 && e.InsertedText.Text.Split('\n').Any(l => l.Length > 16000)) longLine = true;
        RefreshHeader(); Updated?.Invoke(this, EventArgs.Empty);
        lineMargin.InvalidateMeasure(); lineMargin.InvalidateVisual();
    }

    private void ReconcileView()
    {
        if (loading || disposed || viewWasPaged == IsPaged) return;
        // Let the editing command finish its caret/selection changes before replacing the view.
        long selectionStart = PageStart + Editor.SelectionStart;
        int selectionLength = Editor.SelectionLength;
        LoadAt(selectionStart, selectionLength);
    }

    public void LoadAt(long target, int selectionLength = 0, bool forceStart = false)
    {
        target = Math.Clamp(target, 0, File.Buffer.Length);
        long start = 0;
        if (IsPaged)
        {
            start = forceStart ? target : Math.Max(0, target - WindowSize / 4);
            if (start > 0 && !forceStart)
            {
                long lineStart = File.Buffer.GetLineOffset(File.Buffer.GetLineNumber(start));
                if (start - lineStart < WindowSize / 4) start = lineStart;
            }
            // Do not split a UTF-16 surrogate pair between editable windows.
            if (start > 0 && start < File.Buffer.Length && char.IsLowSurrogate(File.Buffer.Read(start, 1)[0])) start--;
        }
        int max = IsPaged ? (longLine ? 32768 : WindowSize) : FullDocumentLimit;
        if (target - start >= max) start = Math.Max(0, target - max / 2);
        if (start > 0 && start < File.Buffer.Length && char.IsLowSurrogate(File.Buffer.Read(start, 1)[0])) start--;
        string text = File.Buffer.Read(start, (int)Math.Min(max, File.Buffer.Length - start));
        if (IsPaged && start + text.Length < File.Buffer.Length)
        {
            int lastBreak = text.LastIndexOf('\n');
            if (lastBreak > max / 2 && start + lastBreak + 1 > target + selectionLength) text = text[..(lastBreak + 1)];
            if (text.Length > 0 && char.IsHighSurrogate(text[^1])) text = text[..^1];
        }
        loading = true;
        try { PageStart = start; PageLine = File.Buffer.GetLineNumber(start); viewWasPaged = IsPaged; Editor.Text = text; Editor.Document.UndoStack.ClearAll(); }
        finally { loading = false; }
        int caret = (int)Math.Clamp(target - start, 0, text.Length);
        Editor.Select(caret, Math.Min(selectionLength, text.Length - caret));
        Editor.ScrollTo(Editor.TextArea.Caret.Line, Editor.TextArea.Caret.Column);
        RefreshHeader(); Updated?.Invoke(this, EventArgs.Empty);
        lineMargin.InvalidateMeasure(); lineMargin.InvalidateVisual();
    }

    public void ShowHit(SearchHit hit)
    {
        if (hit.Offset < PageStart || hit.Offset + hit.Length > PageEnd) LoadAt(hit.Offset, hit.Length);
        else { Editor.Select((int)(hit.Offset - PageStart), hit.Length); Editor.ScrollTo(Editor.TextArea.Caret.Line, Editor.TextArea.Caret.Column); }
        Editor.Focus();
    }
    public void NextPage() { if (PageEnd < File.Buffer.Length) LoadAt(PageEnd, forceStart: true); Editor.Focus(); }
    public void PreviousPage() { if (PageStart > 0) LoadAt(Math.Max(0, PageStart - (longLine ? 16384 : WindowSize / 2)), forceStart: true); Editor.Focus(); }
    public void Undo() { if (File.Buffer.CanUndo) { LoadAt(File.Buffer.Undo()); Editor.Focus(); } }
    public void Redo() { if (File.Buffer.CanRedo) { LoadAt(File.Buffer.Redo()); Editor.Focus(); } }
    public void ReplaceSelection(string text, bool selectInserted = false)
    {
        text = TextFileDocument.Normalize(text);
        if (text.Length < WindowSize && Editor.Document.TextLength + text.Length < FullDocumentLimit)
        {
            int caret = Editor.SelectionStart + text.Length;
            Editor.SelectedText = text;
            if (!selectInserted) Editor.Select(caret, 0);
            return;
        }
        long start = PageStart + Editor.SelectionStart;
        File.Buffer.Replace(start, Editor.SelectionLength, text);
        if (selectInserted) LoadAt(start, text.Length);
        else LoadAt(start + text.Length);
    }
    public void RefreshHeader()
    {
        tabTitle.Text = DisplayName + (File.IsModified ? "  ●" : ""); Tab.ToolTip = File.FilePath ?? File.ImportSourcePath ?? "Unsaved document";
        previous.IsEnabled = PageStart > 0; next.IsEnabled = PageEnd < File.Buffer.Length;
        previous.Visibility = next.Visibility = IsPaged || PageStart != 0 || PageEnd < File.Buffer.Length ? Visibility.Visible : Visibility.Collapsed;
        pageLabel.Text = IsPaged ? $"LARGE FILE   •   Lines {PageLine:N0}–{File.Buffer.GetLineNumber(PageEnd):N0} of {File.Buffer.LineCount:N0}   •   Ctrl+G to jump" : File.ImportDescription is not null ? File.ImportDescription + " • Save exports text" : File.FilePath ?? "New document   •   Ctrl+S to save";
        pageLabel.TextTrimming = TextTrimming.CharacterEllipsis; pageLabel.ToolTip = pageLabel.Text;
    }
    public void ToggleBookmark()
    {
        long line = File.Buffer.GetLineNumber(AbsoluteCaret);
        if (!bookmarks.Remove(line)) bookmarks.Add(line); Updated?.Invoke(this, EventArgs.Empty);
    }
    public bool IsBookmarked => bookmarks.Contains(File.Buffer.GetLineNumber(AbsoluteCaret));
    public void NextBookmark(bool backwards)
    {
        if (bookmarks.Count == 0) return;
        long line = File.Buffer.GetLineNumber(AbsoluteCaret);
        long nextLine = backwards ? bookmarks.Where(l => l < line).DefaultIfEmpty(bookmarks.Max).Max() : bookmarks.Where(l => l > line).DefaultIfEmpty(bookmarks.Min).Min();
        LoadAt(File.Buffer.GetLineOffset(nextLine)); Editor.Focus();
    }
    public void Dispose() { disposed = true; File.Dispose(); }

    // Adapt built-in definitions to GitHub Dark dimmed's syntax palette.
    private sealed class ThemeHighlightTransformer(Func<bool> dark) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            if (!dark()) return;
            ChangeLinePart(line.Offset, line.EndOffset, element =>
            {
                if (element.TextRunProperties.ForegroundBrush is SolidColorBrush brush)
                {
                    var c = brush.Color;
                    if (Math.Min(c.R, Math.Min(c.G, c.B)) >= 210 && Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 30)
                    {
                        element.TextRunProperties.SetForegroundBrush((Brush)Application.Current.Resources["TextBrush"]);
                    }
                    else if (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B < 135)
                    {
                        Color color = c.B > c.R * 1.4 && c.B > c.G * 1.4 ? Color.FromRgb(244, 112, 103)
                            : c.R > c.G * 1.4 && c.R > c.B * 1.4 ? Color.FromRgb(244, 112, 103)
                            : c.G > c.R * 1.3 && c.G > c.B * 1.3 ? Color.FromRgb(145, 152, 161)
                            : c.G > c.R * 1.2 && c.B > c.R * 1.2 ? Color.FromRgb(108, 182, 255)
                            : c.R > c.G * 1.2 && c.B > c.G * 1.2 ? Color.FromRgb(220, 189, 251)
                            : c.R > c.B * 1.3 && c.G > c.B * 1.3 ? Color.FromRgb(150, 208, 255)
                            : Color.FromRgb(209, 215, 224);
                        var adjusted = new SolidColorBrush(color); adjusted.Freeze();
                        element.TextRunProperties.SetForegroundBrush(adjusted);
                    }
                }
            });
        }
    }

    private sealed class AbsoluteLineMargin(EditorSession session) : AbstractMargin
    {
        protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
        {
            if (oldTextView is not null) oldTextView.VisualLinesChanged -= LinesChanged;
            base.OnTextViewChanged(oldTextView, newTextView);
            if (newTextView is not null) newTextView.VisualLinesChanged += LinesChanged;
        }
        private void LinesChanged(object? sender, EventArgs e) => InvalidateVisual();
        private FormattedText Format(string text) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(session.Editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), session.Editor.FontSize,
            session.Editor.LineNumbersForeground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        protected override Size MeasureOverride(Size availableSize) => new(Format(Math.Max(99, session.File.Buffer.LineCount).ToString()).Width + 8, 0);
        protected override void OnRender(DrawingContext drawingContext)
        {
            if (TextView is null || !TextView.VisualLinesValid) return;
            foreach (var line in TextView.VisualLines)
            {
                var label = Format((session.PageLine + line.FirstDocumentLine.LineNumber - 1).ToString());
                double top = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.TextTop) - TextView.VerticalOffset;
                drawingContext.DrawText(label, new Point(ActualWidth - label.Width - 3, top));
            }
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (TextView is null || !TextView.VisualLinesValid) return;
            double y = e.GetPosition(TextView).Y + TextView.VerticalOffset;
            var line = TextView.VisualLines.FirstOrDefault(l => y >= l.VisualTop && y < l.VisualTop + l.Height);
            if (line is null) return;
            var docLine = line.FirstDocumentLine;
            session.Editor.Select(docLine.Offset, docLine.TotalLength); session.Editor.Focus(); e.Handled = true;
        }
    }
}
