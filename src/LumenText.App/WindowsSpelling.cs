using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using LumenText.Core;

namespace LumenText.App;

internal sealed record SpellingResult(SpellingHit Hit, IReadOnlyList<string> Suggestions);

/// <summary>Uses the local Windows spelling provider. All COM objects stay on their creating STA thread.</summary>
internal static class WindowsSpelling
{
    public static Task<string[]> LanguagesAsync(CancellationToken token = default) => RunSta(() =>
    {
        var factory = CreateFactory();
        try
        {
            CheckResult(factory.GetSupportedLanguages(out var values));
            return Strings(values, 200).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
        }
        finally { Release(factory); }
    }, token);

    public static Task<SpellingResult?> FindNextAsync(DiskTextBuffer buffer, long start, long end, string language,
        SpellingOptions options, IReadOnlySet<string> ignored, CancellationToken token, IProgress<double>? progress = null) => RunSta(() =>
    {
        var factory = CreateFactory(); ISpellChecker? checker = null;
        try
        {
            CheckResult(factory.IsSupported(language, out bool supported));
            if (!supported) throw new InvalidOperationException("That spelling language is not installed in Windows. Choose another installed language.");
            CheckResult(factory.CreateSpellChecker(language, out checker));
            var hit = SpellingScanner.FindNext(buffer, start, end, CheckText, options, ignored, token, progress);
            if (hit is null) return null;
            token.ThrowIfCancellationRequested();
            var suggestions = new List<string>();
            if (hit.Action == SpellingAction.Replace && hit.Replacement is { } replacement) suggestions.Add(replacement);
            if (hit.Action == SpellingAction.Suggestions)
            { CheckResult(checker.Suggest(hit.Word, out var choices)); suggestions.AddRange(Strings(choices, 30)); }
            return new SpellingResult(hit, suggestions.Distinct(StringComparer.Ordinal).ToArray());

            IReadOnlyList<SpellingCandidate> CheckText(string text)
            {
                token.ThrowIfCancellationRequested(); CheckResult(checker.Check(text, out var errors));
                var result = new List<SpellingCandidate>();
                try
                {
                    if (errors is null) return result;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested(); int status = errors.Next(out var error); CheckResult(status);
                        if (status == 1 || error is null) break;
                        try
                        {
                            CheckResult(error.GetStartIndex(out uint offset)); CheckResult(error.GetLength(out uint length)); CheckResult(error.GetCorrectiveAction(out SpellingAction action));
                            string? replacement = null; if (action == SpellingAction.Replace) CheckResult(error.GetReplacement(out replacement));
                            if (offset <= int.MaxValue && length <= int.MaxValue) result.Add(new((int)offset, (int)length, action, replacement));
                        }
                        finally { Release(error); }
                        if (result.Count >= text.Length) break;
                    }
                    return result;
                }
                finally { Release(errors); }
            }
        }
        finally { Release(checker); Release(factory); }
    }, token);

    private static ISpellCheckerFactory CreateFactory()
    {
        try { return (ISpellCheckerFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"), true)!)!; }
        catch (COMException ex) { throw new InvalidOperationException("Windows spelling dictionaries are unavailable. Install a language's Basic typing feature in Windows Settings → Time & language.", ex); }
    }
    private static void CheckResult(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }
    private static List<string> Strings(IEnumString? strings, int limit)
    {
        var values = new List<string>(); if (strings is null) return values;
        try { var item = new string[1]; while (values.Count < limit) { int result = strings.Next(1, item, IntPtr.Zero); CheckResult(result); if (result == 1) break; values.Add(item[0]); } return values; }
        finally { Release(strings); }
    }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    private static Task<T> RunSta<T>(Func<T> action, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { token.ThrowIfCancellationRequested(); T result = action(); token.ThrowIfCancellationRequested(); completion.TrySetResult(result); }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }) { IsBackground = true, Name = "Lumen local spell checker" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        [PreserveSig] int GetSupportedLanguages(out IEnumString values);
        [PreserveSig] int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language, [MarshalAs(UnmanagedType.Bool)] out bool supported);
        [PreserveSig] int CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language, out ISpellChecker checker);
    }
    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [PreserveSig] int GetLanguageTag([MarshalAs(UnmanagedType.LPWStr)] out string value);
        [PreserveSig] int Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError? errors);
        [PreserveSig] int Suggest([MarshalAs(UnmanagedType.LPWStr)] string word, out IEnumString? suggestions);
    }
    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    { [PreserveSig] int Next(out ISpellingError? error); }
    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        [PreserveSig] int GetStartIndex(out uint value);
        [PreserveSig] int GetLength(out uint value);
        [PreserveSig] int GetCorrectiveAction(out SpellingAction value);
        [PreserveSig] int GetReplacement([MarshalAs(UnmanagedType.LPWStr)] out string? value);
    }
}
