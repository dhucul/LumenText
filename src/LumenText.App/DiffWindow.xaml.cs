using System.Collections;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using LumenText.Core;
using Microsoft.Win32;

namespace LumenText.App;

public sealed record Comparison(DiskTextBuffer Left, TextFileDocument Right, DiffResult Result, string LeftName, string RightName, bool IgnoreWhitespace) : IDisposable
{
    public void Dispose() { Result.Dispose(); Left.Dispose(); Right.Dispose(); }
}
public sealed record DisplayRow(int Index, DiffRow Row, string LeftText, string RightText)
{
    public string LeftNumber => Row.LeftLine == 0 ? "" : Row.LeftLine.ToString();
    public string RightNumber => Row.RightLine == 0 ? "" : Row.RightLine.ToString();
    public DiffKind Kind => Row.Kind;
    public string Marker => Kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", DiffKind.Modified => "~", _ => "" };
}
public sealed class DiffRows(Comparison source) : IList
{
    private readonly Dictionary<int, DisplayRow> cache = [];
    public int Count => source.Result.Count;
    public object? this[int index]
    {
        get
        {
            if (cache.TryGetValue(index, out var value)) return value;
            var row = source.Result[index];
            string Preview(DiskTextBuffer b, long offset, long length) => b.Read(offset, (int)Math.Min(length, 4096)) + (length > 4096 ? " …" : "");
            value = new DisplayRow(index, row, row.LeftLine == 0 ? "" : Preview(source.Left, row.LeftOffset, row.LeftLength), row.RightLine == 0 ? "" : Preview(source.Right.Buffer, row.RightOffset, row.RightLength));
            if (cache.Count >= 256) cache.Clear(); cache[index] = value; return value;
        }
        set => throw new NotSupportedException();
    }
    public bool IsFixedSize => true; public bool IsReadOnly => true; public bool IsSynchronized => false; public object SyncRoot => this;
    public int IndexOf(object? value) => value is DisplayRow row ? row.Index : -1;
    public bool Contains(object? value) => value is DisplayRow row && row.Index >= 0 && row.Index < Count;
    public IEnumerator GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
    public void CopyTo(Array array, int index) { for (int i = 0; i < Count; i++) array.SetValue(this[i], index + i); }
    public int Add(object? value) => throw new NotSupportedException(); public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException(); public void Remove(object? value) => throw new NotSupportedException(); public void RemoveAt(int index) => throw new NotSupportedException();
}

public partial class DiffWindow : Window
{
    private readonly Comparison comparison;
    private readonly DiffRows rows;
    private bool exporting, closed, closeRequested, ownerClosing;
    private CancellationTokenSource? exportCancellation;
    private Task? exportWorker;
    private Task exportTask = Task.CompletedTask;
    private UserSettings textSettings = new();
    public DiffWindow(Comparison comparison, UserSettings? settings = null)
    {
        this.comparison = comparison; InitializeComponent();
        LeftTitle.Text = comparison.LeftName; LeftTitle.ToolTip = comparison.LeftName; RightTitle.Text = comparison.RightName; RightTitle.ToolTip = comparison.RightName;
        var r = comparison.Result;
        Summary.Text = $"{r.Added:N0} added   ·   {r.Removed:N0} removed   ·   {r.Modified:N0} changed   ·   {r.Count:N0} aligned rows" + (comparison.IgnoreWhitespace ? "   ·   Ignoring whitespace" : "");
        if (r.Added + r.Removed + r.Modified == 0) Summary.Text = "The text is identical" + (comparison.IgnoreWhitespace ? " when whitespace is ignored." : ".") + " Encoding and line endings are normalized.";
        if (r.NavigationTruncated) Footnote.Text += " Navigation is limited to the first 100,000 change groups; all rows remain available.";
        rows = new DiffRows(comparison); Rows.ItemsSource = rows;
        ApplyTextSettings(settings ?? UserSettings.Load());
        Closed += (_, _) =>
        {
            closed = true; exportCancellation?.Cancel();
            // Even if an external owner forces closure, keep inputs alive until the reader stops.
            if (exportWorker is { IsCompleted: false } worker) _ = worker.ContinueWith(_ => comparison.Dispose(), TaskScheduler.Default);
            else comparison.Dispose();
        };
        Closing += async (_, e) =>
        {
            if (!exporting) return;
            e.Cancel = true; if (closeRequested) return; closeRequested = true;
            await StopExportAsync(); _ = Dispatcher.BeginInvoke(new Action(() => { if (!closed) Close(); }));
        };
        Loaded += (_, _) => Navigate(false);
    }
    public void ApplyTextSettings(UserSettings settings)
    {
        textSettings = settings;
        Rows.FontFamily = FontDialog.ResolveFamily(settings.FontFamilyName); Rows.FontSize = Math.Clamp(settings.FontSize, 8, 96);
        Rows.FontWeight = settings.FontBold ? FontWeights.Bold : FontWeights.Normal; Rows.FontStyle = settings.FontItalic ? FontStyles.Italic : FontStyles.Normal;
        Rows.RowHeight = Math.Ceiling(Rows.FontSize * 1.5 + 8);
        double numberWidth = Math.Max(70, comparison.Result.Count.ToString().Length * Rows.FontSize * .7 + 18);
        Rows.Columns[0].Width = Rows.Columns[3].Width = new System.Windows.Controls.DataGridLength(numberWidth);
    }
    private void FontClick(object sender, RoutedEventArgs e)
    {
        var dialog = new FontDialog(textSettings) { Owner = this }; if (dialog.ShowDialog() != true) return;
        textSettings.FontFamilyName = dialog.FamilyName; textSettings.FontSize = dialog.TextSize; textSettings.FontBold = dialog.IsBold; textSettings.FontItalic = dialog.IsItalic;
        ApplyTextSettings(textSettings);
        if (Owner is MainWindow main) { main.ApplyTextSettings(); if (!main.IsDiagnostic) textSettings.Save(); }
        else textSettings.Save();
    }
    private void Navigate(bool previous)
    {
        var changes = comparison.Result.Changes; if (changes.Count == 0) return;
        int current = Rows.SelectedIndex;
        int next = previous ? changes.Where(i => i < current).DefaultIfEmpty(changes[^1]).Last() : changes.FirstOrDefault(i => i > current, changes[0]);
        Rows.SelectedIndex = next; Rows.ScrollIntoView(rows[next]);
    }
    private void PreviousClick(object sender, RoutedEventArgs e) => Navigate(true);
    private void NextClick(object sender, RoutedEventArgs e) => Navigate(false);
    private void OnKeyDown(object sender, KeyEventArgs e)
    { if (e.Key == Key.F7) { e.Handled = true; Navigate(Keyboard.Modifiers == ModifierKeys.Shift); } }
    private void Copy(bool left)
    {
        if (Rows.SelectedItem is not DisplayRow selected) return;
        long length = left ? selected.Row.LeftLength : selected.Row.RightLength;
        if (length > 1024 * 1024) { MessageBox.Show(this, "This line exceeds the one-million-character clipboard limit. Open the source in the editor to copy a smaller range.", "Copy line"); return; }
        long offset = left ? selected.Row.LeftOffset : selected.Row.RightOffset;
        Clipboard.SetText((left ? comparison.Left : comparison.Right.Buffer).Read(offset, (int)length));
    }
    private void CopyLeftClick(object sender, RoutedEventArgs e) => Copy(true);
    private void CopyRightClick(object sender, RoutedEventArgs e) => Copy(false);
    private async void ExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "comparison-report.txt", Filter = "Text report|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        await ExportToAsync(dialog.FileName);
    }
    internal Task StopExportAsync(bool forOwner = false)
    {
        if (forOwner) { ownerClosing = true; IsEnabled = false; }
        exportCancellation?.Cancel(); return exportTask;
    }
    internal void ResumeAfterOwnerCloseCancelled() { ownerClosing = false; if (!closed) IsEnabled = !exporting; }
    internal Task ExportToAsync(string path)
    {
        if (exporting || closed || ownerClosing) return exportTask;
        exporting = true; IsEnabled = false; exportCancellation = new CancellationTokenSource();
        return exportTask = ExportCoreAsync(path, exportCancellation.Token);
    }
    private async Task ExportCoreAsync(string path, CancellationToken token)
    {
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            exportWorker = Task.Run(() =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
                    {
                        writer.WriteLine("Lumen Text comparison report"); writer.WriteLine("Left: " + comparison.LeftName); writer.WriteLine("Right: " + comparison.RightName);
                        writer.WriteLine("Whitespace ignored: " + comparison.IgnoreWhitespace); writer.WriteLine("This is a change report, not an applicable patch. Line previews are limited to 4,096 characters.\n");
                        for (int i = 0; i < comparison.Result.Count; i++)
                        {
                            token.ThrowIfCancellationRequested(); var row = comparison.Result[i]; if (row.Kind == DiffKind.Equal) continue;
                            writer.WriteLine($"[{row.Kind}] Left line {row.LeftLine} / Right line {row.RightLine}");
                            if (row.LeftLine > 0) writer.WriteLine("− " + comparison.Left.Read(row.LeftOffset, (int)Math.Min(4096, row.LeftLength)) + (row.LeftLength > 4096 ? " [truncated]" : ""));
                            if (row.RightLine > 0) writer.WriteLine("+ " + comparison.Right.Buffer.Read(row.RightOffset, (int)Math.Min(4096, row.RightLength)) + (row.RightLength > 4096 ? " [truncated]" : ""));
                        }
                    }
                    token.ThrowIfCancellationRequested(); System.IO.File.Move(temp, path, true);
                }
                finally { if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp); }
            });
            await exportWorker;
            if (!closed) Footnote.Text = "Report saved to " + path;
        }
        catch (OperationCanceledException) { if (!closed) Footnote.Text = "Report export cancelled."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (!closed && !ownerClosing && !closeRequested) MessageBox.Show(this, ex.Message, "Export report"); }
        finally
        {
            exporting = false; exportCancellation?.Dispose(); exportCancellation = null;
            if (!closed) IsEnabled = !ownerClosing && !closeRequested;
        }
    }
}
