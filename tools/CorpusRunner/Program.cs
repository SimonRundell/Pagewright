// Phase 0 spike 1 (DESIGN.md section 9): import every corpus file through the native bridge and
// report how many parse. This is deliberately just the bridge call plus a JSON shape summary —
// mapping the command stream to a Publication (section 6.2) is a separate, larger piece of work
// that only makes sense once this spike shows the bridge is worth building on.
using System.Text.Json;
using Pagewright.Import.Pub;

var corpusDir = args.Length > 0 ? args[0] : FindDefaultCorpusDirectory();
if (corpusDir is null || !Directory.Exists(corpusDir))
{
    Console.Error.WriteLine("No corpus directory found. Pass one as an argument, or run from inside the repo with TestDocuments/ populated.");
    return 1;
}

var pubFiles = Directory.GetFiles(corpusDir, "*.pub", SearchOption.TopDirectoryOnly).OrderBy(f => f).ToList();
if (pubFiles.Count == 0)
{
    Console.Error.WriteLine($"No .pub files found in {corpusDir}");
    return 1;
}

Console.WriteLine($"Corpus: {corpusDir}");
Console.WriteLine($"Found {pubFiles.Count} .pub file(s)\n");

var csvLines = new List<string> { "File,Status,CallCount,JsonBytes,OpCountsSummary,Error" };
var okCount = 0;

foreach (var path in pubFiles)
{
    var name = Path.GetFileName(path);
    var bytes = File.ReadAllBytes(path);
    var result = MspubBridge.Import(bytes);

    if (!result.Succeeded)
    {
        Console.WriteLine($"[{result.Status,-18}] {name} — {result.Error}");
        csvLines.Add($"\"{name}\",{result.Status},,,,\"{result.Error?.Replace("\"", "'")}\"");
        continue;
    }

    okCount++;
    using var doc = JsonDocument.Parse(result.Json!);
    var calls = doc.RootElement.GetProperty("calls");
    var callCount = calls.GetArrayLength();

    var opCounts = new Dictionary<string, int>();
    foreach (var call in calls.EnumerateArray())
    {
        var op = call.GetProperty("op").GetString() ?? "?";
        opCounts[op] = opCounts.GetValueOrDefault(op) + 1;
    }

    var topOps = string.Join("; ", opCounts.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key}={kv.Value}"));
    Console.WriteLine($"[{result.Status,-18}] {name} — {callCount} calls, {result.Json!.Length:N0} JSON bytes");
    Console.WriteLine($"                      top ops: {topOps}");
    csvLines.Add($"\"{name}\",{result.Status},{callCount},{result.Json.Length},\"{topOps.Replace("\"", "'")}\",");
}

Console.WriteLine($"\n{okCount}/{pubFiles.Count} parsed successfully.");

var csvPath = Path.Combine(AppContext.BaseDirectory, "corpus-report.csv");
File.WriteAllLines(csvPath, csvLines);
Console.WriteLine($"Report written to {csvPath}");

return 0;

static string? FindDefaultCorpusDirectory()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
        var candidate = Path.Combine(dir.FullName, "TestDocuments");
        if (Directory.Exists(candidate))
        {
            return candidate;
        }
    }

    return null;
}
