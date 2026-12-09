using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;

namespace LumenText.App;
public sealed class UserSettings
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenText");
    public double FontSize { get; set; } = 14;
    public string FontFamilyName { get; set; } = "Consolas";
    public bool FontBold { get; set; }
    public bool FontItalic { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 850;
    public bool Wrap { get; set; }
    public bool Whitespace { get; set; }
    public bool LineNumbers { get; set; } = true;
    public bool Dark { get; set; } = true;
    public List<string> Recent { get; set; } = [];
    public string SpellingLanguage { get; set; } = "";
    public bool SpellingIgnoreUppercase { get; set; } = true;
    public bool SpellingIgnoreNumbers { get; set; } = true;
    public bool SpellingIgnoreCode { get; set; } = true;
    public Dictionary<string, List<string>> SpellingDictionary { get; set; } = [];
    private JsonObject? baseline;
    private readonly List<string> recentOpened = [];
    private bool clearRecent;
    private static UserSettings ReadSettings(string path)
    {
        var settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) ?? new();
        settings.Recent = (settings.Recent ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Take(15).ToList();
        settings.SpellingDictionary = (settings.SpellingDictionary ?? [])
            .Where(pair => pair.Value is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Where(w => !string.IsNullOrWhiteSpace(w)).ToList());
        settings.SpellingLanguage ??= "";
        return settings;
    }

    public static UserSettings Load(string? destination = null)
    {
        try
        {
            var loaded = ReadSettings(destination ?? Path.Combine(Folder, "settings.json"));
            loaded.baseline = JsonSerializer.SerializeToNode(loaded)!.AsObject();
            return loaded;
        }
        catch { return new(); }
    }
    public void Save()
    {
        _ = TrySave();
    }
    public bool TrySave(string? destination = null)
    { try { WriteSettings(destination ?? Path.Combine(Folder, "settings.json")); return true; } catch { return false; } }
    public void RememberFile(string path, bool persist = true)
    {
        Recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)); Recent.Insert(0, path); Recent = Recent.Take(15).ToList();
        if (!persist) return;
        recentOpened.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)); recentOpened.Insert(0, path); Save();
    }
    public bool ClearRecent(string? destination = null)
    {
        var previous = Recent; bool wasClear = clearRecent; Recent = []; clearRecent = true;
        try { WriteSettings(destination ?? Path.Combine(Folder, "settings.json")); return true; }
        catch { Recent = previous; clearRecent = wasClear; return false; }
    }
    private void WriteSettings(string path)
    {
        path = Path.GetFullPath(path);
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var gate = new Mutex(false, @"Local\LumenText.Settings." + id); bool acquired = false;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            try { acquired = gate.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Preferences are being saved by another Lumen Text window.");
            var local = JsonSerializer.SerializeToNode(this)!.AsObject();
            var previous = baseline ?? JsonSerializer.SerializeToNode(new UserSettings())!.AsObject();
            JsonObject latest;
            try { latest = File.Exists(path) ? JsonSerializer.SerializeToNode(ReadSettings(path))!.AsObject() : JsonSerializer.SerializeToNode(new UserSettings())!.AsObject(); }
            catch (JsonException) { latest = JsonSerializer.SerializeToNode(new UserSettings())!.AsObject(); }
            foreach (var property in local)
                if (property.Key is not nameof(Recent) and not nameof(SpellingDictionary) && !JsonNode.DeepEquals(property.Value, previous[property.Key])) latest[property.Key] = property.Value?.DeepClone();

            var remote = latest.Deserialize<UserSettings>() ?? new();
            var before = previous.Deserialize<UserSettings>() ?? new();
            var mergedRecent = clearRecent ? new List<string>() : new List<string>(remote.Recent ?? []);
            if (!clearRecent)
            {
                foreach (string removed in before.Recent.Except(Recent, StringComparer.OrdinalIgnoreCase)) mergedRecent.RemoveAll(p => p.Equals(removed, StringComparison.OrdinalIgnoreCase));
                var touched = recentOpened.Concat(Recent.Except(before.Recent, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string added in touched.AsEnumerable().Reverse()) { mergedRecent.RemoveAll(p => p.Equals(added, StringComparison.OrdinalIgnoreCase)); mergedRecent.Insert(0, added); }
            }
            latest[nameof(Recent)] = JsonSerializer.SerializeToNode(mergedRecent.Take(15).ToList());

            var dictionary = new Dictionary<string, List<string>>(remote.SpellingDictionary ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (string tag in before.SpellingDictionary.Keys.Concat(SpellingDictionary.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var oldWords = before.SpellingDictionary.GetValueOrDefault(tag) ?? [];
                var newWords = SpellingDictionary.GetValueOrDefault(tag) ?? [];
                var savedWords = new HashSet<string>(dictionary.GetValueOrDefault(tag) ?? [], StringComparer.OrdinalIgnoreCase);
                savedWords.ExceptWith(oldWords.Except(newWords, StringComparer.OrdinalIgnoreCase));
                savedWords.UnionWith(newWords.Except(oldWords, StringComparer.OrdinalIgnoreCase));
                if (savedWords.Count == 0) dictionary.Remove(tag); else dictionary[tag] = savedWords.Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
            latest[nameof(SpellingDictionary)] = JsonSerializer.SerializeToNode(dictionary);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, latest.ToJsonString(new JsonSerializerOptions { WriteIndented = true })); File.Move(temp, path, true);
            var merged = latest.Deserialize<UserSettings>()!;
            // Keep this window's appearance stable; remember its unchanged scalar values
            // as the baseline so later saves cannot overwrite another window's choices.
            Recent = merged.Recent; SpellingDictionary = merged.SpellingDictionary;
            baseline = JsonSerializer.SerializeToNode(this)!.AsObject(); recentOpened.Clear(); clearRecent = false;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            finally { if (acquired) gate.ReleaseMutex(); }
        }
    }
}
