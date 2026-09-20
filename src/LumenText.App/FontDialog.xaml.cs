using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LumenText.App;
public partial class FontDialog : Window
{
    private readonly string[] names = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    public string FamilyName { get; private set; }
    public double TextSize { get; private set; }
    public bool IsBold => BoldChoice.IsChecked == true;
    public bool IsItalic => ItalicChoice.IsChecked == true;
    public FontDialog(UserSettings settings)
    {
        FamilyName = settings.FontFamilyName; TextSize = settings.FontSize;
        InitializeComponent(); Families.ItemsSource = names;
        Families.SelectedItem = names.FirstOrDefault(n => n.Equals(FamilyName, StringComparison.OrdinalIgnoreCase)) ?? "Consolas";
        SizeInput.Text = (TextSize * 72 / 96).ToString("0.#", CultureInfo.CurrentCulture);
        BoldChoice.IsChecked = settings.FontBold; ItalicChoice.IsChecked = settings.FontItalic;
        UpdatePreview(); Loaded += (_, _) => Families.ScrollIntoView(Families.SelectedItem);
    }
    public static FontFamily ResolveFamily(string name)
    { try { return new FontFamily(string.IsNullOrWhiteSpace(name) ? "Consolas" : name); } catch { return new FontFamily("Consolas"); } }
    private void FilterChanged(object sender, TextChangedEventArgs e)
    { if (Families is null) return; string? selected = Families.SelectedItem as string; Families.ItemsSource = names.Where(n => n.Contains(Filter.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray(); Families.SelectedItem = selected; }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();
    private void PreviewChanged(object sender, RoutedEventArgs e) => UpdatePreview();
    private void UpdatePreview()
    {
        if (Sample is null) return;
        if (Families.SelectedItem is string name) FamilyName = name;
        Sample.FontFamily = ResolveFamily(FamilyName);
        if (double.TryParse(SizeInput.Text, out double points) && double.IsFinite(points) && points >= 6 && points <= 72) TextSize = points * 96 / 72;
        Sample.FontSize = TextSize; Sample.FontWeight = IsBold ? FontWeights.Bold : FontWeights.Normal; Sample.FontStyle = IsItalic ? FontStyles.Italic : FontStyles.Normal;
    }
    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(SizeInput.Text, out double points) || !double.IsFinite(points) || points < 6 || points > 72)
        { Hint.Text = "Choose a font size from 6 to 72 points."; return; }
        UpdatePreview(); DialogResult = true;
    }
    private void Adjust(double amount) { double points = TextSize * 72 / 96; SizeInput.Text = Math.Clamp(points + amount, 6, 72).ToString("0.#", CultureInfo.CurrentCulture); }
    private void SmallerClick(object sender, RoutedEventArgs e) => Adjust(-1);
    private void LargerClick(object sender, RoutedEventArgs e) => Adjust(1);
    private void ResetClick(object sender, RoutedEventArgs e) { Filter.Text = ""; Families.SelectedItem = "Consolas"; SizeInput.Text = "10.5"; BoldChoice.IsChecked = ItalicChoice.IsChecked = false; UpdatePreview(); }
}
