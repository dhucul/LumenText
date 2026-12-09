using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LumenText.Core;

int megabytes = args.Length > 0 ? int.Parse(args[0]) : 256;
if (megabytes < 1 || megabytes > 4096) throw new ArgumentOutOfRangeException(nameof(megabytes));
string output = Path.GetFullPath(args.Length > 1 ? args[1] : "artifacts/benchmarks"); Directory.CreateDirectory(output);
var scratch = Directory.CreateTempSubdirectory("LumenText-Benchmark-");
string original = Path.Combine(scratch.FullName, "benchmark-input.log");
string saved = Path.Combine(scratch.FullName, "benchmark-saved.log");
var metrics = new Dictionary<string, object> { ["fileMiB"] = megabytes, ["runtime"] = Environment.Version.ToString(), ["utc"] = DateTime.UtcNow };
try
{
    string line = "2026-09-19T12:00:00Z INFO " + new string('x', 1024 - 26) + "\n";
    byte[] block = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(line, 64)));
    long targetBytes = (long)megabytes * 1024 * 1024;
    using (var writer = new FileStream(original, FileMode.Create, FileAccess.Write, FileShare.None, 131072))
    {
        long remaining = targetBytes;
        while (remaining > 0) { int n = (int)Math.Min(block.Length, remaining); writer.Write(block, 0, n); remaining -= n; }
        writer.Write(Encoding.UTF8.GetBytes("\nUNIQUE-END-SENTINEL\n"));
    }
    var clock = Stopwatch.StartNew(); using var doc = TextFileDocument.Open(original);
    metrics["openSeconds"] = Math.Round(clock.Elapsed.TotalSeconds, 3);
    metrics["lines"] = doc.Buffer.LineCount; metrics["pieces"] = doc.Buffer.PieceCount;
    GC.Collect(); GC.WaitForPendingFinalizers(); metrics["managedMiBAfterOpen"] = Math.Round(GC.GetTotalMemory(true) / 1048576.0, 2);
    metrics["workingSetMiBAfterOpen"] = Math.Round(Process.GetCurrentProcess().WorkingSet64 / 1048576.0, 2);
    clock.Restart(); var hit = SearchEngine.FindNext(doc.Buffer, "UNIQUE-END-SENTINEL", new(), 0, false, default);
    if (hit is null || hit.Offset < targetBytes) throw new InvalidOperationException("Search missed the end sentinel.");
    metrics["searchSeconds"] = Math.Round(clock.Elapsed.TotalSeconds, 3);
    clock.Restart();
    for (int i = 0; i < 100; i++)
    { long lineNumber = 1 + (long)i * (doc.Buffer.LineCount - 1) / 100; long offset = doc.Buffer.GetLineOffset(lineNumber); if (doc.Buffer.GetLineNumber(offset) != lineNumber) throw new InvalidOperationException("Line index mismatch."); }
    metrics["hundredLineJumpsMs"] = Math.Round(clock.Elapsed.TotalMilliseconds, 2);
    clock.Restart(); doc.Buffer.Replace(targetBytes / 2, 1, "EDIT"); doc.Buffer.Undo(); doc.Buffer.Redo();
    metrics["editUndoRedoMs"] = Math.Round(clock.Elapsed.TotalMilliseconds, 2);
    clock.Restart(); doc.Save(saved); metrics["saveSeconds"] = Math.Round(clock.Elapsed.TotalSeconds, 3);
    if (new FileInfo(saved).Length != new FileInfo(original).Length + 3) throw new InvalidOperationException("Saved length is incorrect.");
    using (var verify = new FileStream(saved, FileMode.Open, FileAccess.Read))
    { verify.Position = targetBytes / 2; byte[] edited = new byte[4]; verify.ReadExactly(edited); if (Encoding.UTF8.GetString(edited) != "EDIT") throw new InvalidOperationException("Edit did not persist."); }
    clock.Restart();
    using (var reopened = TextFileDocument.Open(saved))
    using (var diff = DiffEngine.Compare(doc.Buffer, reopened.Buffer))
    {
        metrics["reopenAndDiffSeconds"] = Math.Round(clock.Elapsed.TotalSeconds, 3); metrics["diffRows"] = diff.Count;
        if (diff.Added + diff.Removed + diff.Modified != 0) throw new InvalidOperationException("Saved file differs from the edited document.");
    }
    metrics["peakWorkingSetMiB"] = Math.Round(Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0, 2);
    metrics["result"] = "PASS";
    string json = JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true });
    File.WriteAllText(Path.Combine(output, $"benchmark-{megabytes}MiB.json"), json); Console.WriteLine(json);
}
finally { File.Delete(original); File.Delete(saved); scratch.Delete(); }
