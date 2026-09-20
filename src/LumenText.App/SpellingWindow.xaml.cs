using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using LumenText.Core;

namespace LumenText.App;
public partial class SpellingWindow : Window
{
    private readonly EditorSession session;
    private readonly UserSettings settings;
    private readonly bool persist;
    private readonly long rangeStart;
    private long rangeEnd, cursor;
    private string language = "";
    private string[] languages = [];
    private readonly HashSet<string> ignored = new(StringComparer.OrdinalIgnoreCase);
    private SpellingResult? current;
    private CancellationTokenSource? cancellation;
    private bool checking, closeRequested, initialized;
    private int changes;
    internal Task LastCheck { get; private set; } = Task.CompletedTask;
    internal SpellingResult? CurrentResult => current;

    internal SpellingWindow(EditorSession session, UserSettings settings, bool selection, bool persist = true)
    {
        this.session = session; this.settings = settings; this.persist = persist;
        rangeStart = selection ? session.PageStart + session.Editor.SelectionStart : 0;
        rangeEnd = selection ? rangeStart + session.Editor.SelectionLength : session.File.Buffer.Length; cursor = rangeStart;
        InitializeComponent(); ScopeLabel.Text = (selection ? "Selected text · " : "Whole document · ") + session.DisplayName;
        IgnoreUpper.IsChecked = settings.SpellingIgnoreUppercase; IgnoreDigits.IsChecked = settings.SpellingIgnoreNumbers; IgnoreCode.IsChecked = settings.SpellingIgnoreCode;
        SetActions(false); RestartButton.IsEnabled = DictionaryButton.IsEnabled = OptionsPanel.IsEnabled = false;
        Loaded += (_, _) => LastCheck = InitializeAsync();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
    }
    private async Task InitializeAsync()
    {
        checking = true; cancellation = new CancellationTokenSource();
        try
        {
            languages = await WindowsSpelling.LanguagesAsync(cancellation.Token);
            if (languages.Length == 0) throw new InvalidOperationException("No Windows spelling dictionaries are installed. Add Basic typing for a language in Windows Settings → Time & language.");
            language = languages.FirstOrDefault(l => l.Equals(settings.SpellingLanguage, StringComparison.OrdinalIgnoreCase))
                ?? languages.FirstOrDefault(l => l.Equals(CultureInfo.CurrentCulture.Name, StringComparison.OrdinalIgnoreCase))
                ?? languages.FirstOrDefault(l => l.Equals("en-US", StringComparison.OrdinalIgnoreCase)) ?? languages[0];
            initialized = true; LanguageButton.Content = LanguageName(language) + " ▾"; settings.SpellingLanguage = language;
            if (persist) settings.Save();
        }
        catch (OperationCanceledException) { Status.Text = "Check cancelled."; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { Status.Text = ex.Message; }
        finally { checking = false; cancellation.Dispose(); cancellation = null; ScanProgress.IsIndeterminate = false; }
        if (closeRequested) { Close(); return; }
        if (initialized) await ScanAsync();
    }
    private async Task ScanAsync()
    {
        if (!initialized || checking) return;
        current = null; checking = true; cancellation = new CancellationTokenSource();
        SetActions(false); LanguageButton.IsEnabled = OptionsPanel.IsEnabled = DictionaryButton.IsEnabled = RestartButton.IsEnabled = false;
        WordLabel.Text = "Checking…"; Status.Text = "Scanning the " + (rangeStart == 0 && rangeEnd == session.File.Buffer.Length ? "whole file" : "selected range") + "…";
        Suggestions.ItemsSource = null; Replacement.Text = ""; ContextText.Inlines.Clear(); ScanProgress.IsIndeterminate = true; CloseButton.Content = "Cancel";
        var options = new SpellingOptions(IgnoreUpper.IsChecked == true, IgnoreDigits.IsChecked == true, IgnoreCode.IsChecked == true);
        var exclusions = new HashSet<string>(ignored, StringComparer.OrdinalIgnoreCase);
        if (settings.SpellingDictionary.TryGetValue(language, out var words)) exclusions.UnionWith(words);
        long scanStart = cursor;
        var progress = new Progress<double>(value => { if (!checking) return; ScanProgress.IsIndeterminate = false; ScanProgress.Value = value * 100; Status.Text = $"Checking… {value:P0}"; });
        try
        {
            current = await WindowsSpelling.FindNextAsync(session.File.Buffer, cursor, rangeEnd, language, options, exclusions, cancellation.Token, progress);
            if (closeRequested) return;
            if (current is null)
            {
                cursor = rangeEnd; WordLabel.Text = "Check complete"; Status.Text = $"No more spelling issues. {changes:N0} correction{(changes == 1 ? "" : "s")} made."; ScanProgress.Value = 100;
                ContextText.Text = "Ignored words and your personal dictionary are excluded from this check.";
            }
            else
            {
                var hit = current.Hit; WordLabel.Text = hit.Word;
                Status.Text = $"Line {session.File.Buffer.GetLineNumber(hit.Offset):N0} · " + (hit.Action == SpellingAction.Delete ? "Suggested deletion" : "Not in dictionary");
                long start = Math.Max(rangeStart, hit.Offset - 65), end = Math.Min(rangeEnd, hit.Offset + hit.Length + 85);
                string before = session.File.Buffer.Read(start, (int)(hit.Offset - start)).Replace('\n', ' ');
                string after = session.File.Buffer.Read(hit.Offset + hit.Length, (int)(end - hit.Offset - hit.Length)).Replace('\n', ' ');
                ContextText.Inlines.Add(new Run((start > rangeStart ? "…" : "") + before));
                ContextText.Inlines.Add(new Run(hit.Word) { FontWeight = FontWeights.Bold, TextDecorations = TextDecorations.Underline });
                ContextText.Inlines.Add(new Run(after + (end < rangeEnd ? "…" : "")));
                Suggestions.ItemsSource = hit.Action == SpellingAction.Delete ? new[] { "(Remove repeated word)" } : current.Suggestions;
                Suggestions.SelectedIndex = Suggestions.Items.Count > 0 ? 0 : -1;
                Replacement.Text = hit.Action == SpellingAction.Delete ? "" : current.Suggestions.FirstOrDefault() ?? hit.Replacement ?? hit.Word;
                session.ShowHit(new SearchHit(hit.Offset, hit.Length));
                ScanProgress.Value = rangeEnd == rangeStart ? 100 : (double)(hit.Offset - rangeStart) / (rangeEnd - rangeStart) * 100;
            }
        }
        catch (OperationCanceledException) { cursor = scanStart; WordLabel.Text = "Check cancelled"; Status.Text = "Corrections already made remain in the editor."; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or System.IO.IOException or ArgumentException)
        { WordLabel.Text = "Could not complete check"; Status.Text = ex.Message; }
        finally
        {
            checking = false; cancellation.Dispose(); cancellation = null; ScanProgress.IsIndeterminate = false; CloseButton.Content = "Close";
            LanguageButton.IsEnabled = OptionsPanel.IsEnabled = DictionaryButton.IsEnabled = RestartButton.IsEnabled = initialized;
            SetActions(current is not null);
            if (closeRequested) _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }
    private void SetActions(bool enabled)
    {
        ChangeButton.IsEnabled = IgnoreButton.IsEnabled = IgnoreAllButton.IsEnabled = Suggestions.IsEnabled = Replacement.IsEnabled = enabled;
        AddButton.IsEnabled = enabled && current is not null && CanAdd(current.Hit.Word);
    }
    internal async Task CorrectCurrentAsync(string replacement)
    {
        if (checking || current is null) return;
        var hit = current.Hit; replacement = TextFileDocument.Normalize(replacement);
        long delta;
        try { delta = SpellingScanner.Correct(session.File.Buffer, hit, replacement); }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; current = null; SetActions(false); return; }
        rangeEnd += delta; if (hit.Word != replacement) changes++;
        cursor = hit.Offset + replacement.Length;
        session.LoadAt(hit.Offset, replacement.Length); await ScanAsync();
    }
    private async void ChangeClick(object sender, RoutedEventArgs e) { LastCheck = CorrectCurrentAsync(Replacement.Text); await LastCheck; }
    private void SuggestionChanged(object sender, SelectionChangedEventArgs e)
    { if (current is not null && Suggestions.SelectedItem is string value) Replacement.Text = current.Hit.Action == SpellingAction.Delete ? "" : value; }
    private async void SuggestionDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    { if (current is not null && Suggestions.SelectedItem is not null) { LastCheck = CorrectCurrentAsync(Replacement.Text); await LastCheck; } }
    internal async Task IgnoreCurrentAsync(bool all)
    {
        if (checking || current is null) return;
        if (all) ignored.Add(current.Hit.Word); cursor = current.Hit.Offset + current.Hit.Length; await ScanAsync();
    }
    private async void IgnoreOnceClick(object sender, RoutedEventArgs e) { LastCheck = IgnoreCurrentAsync(false); await LastCheck; }
    private async void IgnoreAllClick(object sender, RoutedEventArgs e) { LastCheck = IgnoreCurrentAsync(true); await LastCheck; }
    internal async Task AddCurrentAsync()
    {
        if (checking || current is null || !CanAdd(current.Hit.Word)) return;
        settings.SpellingDictionary.TryGetValue(language, out var old);
        var updated = new List<string>(old ?? []);
        if (updated.Count >= 10000) { Status.Text = "The personal dictionary is limited to 10,000 words per language."; return; }
        if (!updated.Contains(current.Hit.Word, StringComparer.OrdinalIgnoreCase)) updated.Add(current.Hit.Word);
        settings.SpellingDictionary[language] = updated;
        if (persist && !settings.TrySave()) { if (old is null) settings.SpellingDictionary.Remove(language); else settings.SpellingDictionary[language] = old; Status.Text = "The personal dictionary could not be saved."; return; }
        await IgnoreCurrentAsync(true);
    }
    private async void AddClick(object sender, RoutedEventArgs e) { LastCheck = AddCurrentAsync(); await LastCheck; }
    private static bool CanAdd(string word) => word.Length is > 0 and <= SpellingScanner.MaximumWordLength && word.Any(char.IsLetter) && !word.Any(char.IsWhiteSpace);
    private void LanguageClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (string tag in languages.OrderBy(LanguageName))
        {
            var item = new MenuItem { Header = LanguageName(tag), IsChecked = tag == language };
            item.Click += async (_, _) => { language = tag; LanguageButton.Content = LanguageName(tag) + " ▾"; settings.SpellingLanguage = tag; if (persist) settings.Save(); cursor = rangeStart; ignored.Clear(); LastCheck = ScanAsync(); await LastCheck; };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = LanguageButton; menu.IsOpen = true;
    }
    private static string LanguageName(string tag) { try { return CultureInfo.GetCultureInfo(tag).DisplayName; } catch (CultureNotFoundException) { return tag; } }
    private async void OptionsClick(object sender, RoutedEventArgs e)
    {
        settings.SpellingIgnoreUppercase = IgnoreUpper.IsChecked == true; settings.SpellingIgnoreNumbers = IgnoreDigits.IsChecked == true; settings.SpellingIgnoreCode = IgnoreCode.IsChecked == true;
        if (persist) settings.Save(); cursor = current?.Hit.Offset ?? cursor; LastCheck = ScanAsync(); await LastCheck;
    }
    private async void RestartClick(object sender, RoutedEventArgs e) { cursor = rangeStart; ignored.Clear(); LastCheck = ScanAsync(); await LastCheck; }
    private async void DictionaryClick(object sender, RoutedEventArgs e)
    {
        var dialog = new PersonalDictionaryWindow(settings, language, persist) { Owner = this };
        if (dialog.ShowDialog() == true) { cursor = current?.Hit.Offset ?? cursor; ignored.Clear(); LastCheck = ScanAsync(); await LastCheck; }
    }
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (checking) { e.Cancel = true; closeRequested = true; cancellation?.Cancel(); Status.Text = "Cancelling…"; }
    }
}

internal sealed class PersonalDictionaryWindow : Window
{
    public PersonalDictionaryWindow(UserSettings settings, string language, bool persist)
    {
        Title = "Personal spelling dictionary"; Width = 480; Height = 480; MinWidth = 380; MinHeight = 360; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "BaseBrush"); SetResourceReference(ForegroundProperty, "TextBrush");
        var panel = new DockPanel { Margin = new Thickness(20) }; panel.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "BaseBrush");
        var heading = new TextBlock { Text = language + " · one word per line", Margin = new Thickness(0, 0, 0, 10) }; DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var hint = new TextBlock { Text = "These words are used only by Lumen Text.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) }; DockPanel.SetDock(hint, Dock.Top); panel.Children.Add(hint);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) }; DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        var save = new Button { Content = "Save", IsDefault = true }; buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true }); buttons.Children.Add(save);
        var words = new TextBox { AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = settings.SpellingDictionary.TryGetValue(language, out var existing) ? string.Join(Environment.NewLine, existing.Order()) : "" };
        panel.Children.Add(words); Content = panel;
        save.Click += (_, _) =>
        {
            var values = words.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim()).Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (values.Count > 10000 || values.Any(w => w.Length > SpellingScanner.MaximumWordLength || w.Any(char.IsWhiteSpace) || !w.Any(char.IsLetter)))
            { hint.Text = "Use one word per line, up to 128 characters per word and 10,000 words per language."; return; }
            settings.SpellingDictionary.TryGetValue(language, out var old); settings.SpellingDictionary[language] = values;
            if (persist && !settings.TrySave()) { if (old is null) settings.SpellingDictionary.Remove(language); else settings.SpellingDictionary[language] = old; hint.Text = "The dictionary could not be saved."; return; }
            DialogResult = true;
        };
    }
}
