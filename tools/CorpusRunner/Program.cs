// Phase 0 spike 1 + a first step toward phase 1's fidelity tool (DESIGN.md section 9).
// Two passes over the corpus:
//   1. Raw bridge call: every .pub through mspub_import, reporting call counts. This is what
//      spike 1 itself asks for and needs nothing beyond the native bridge.
//   2. Full pipeline: every .pub through PubImporter + PageRenderer, rendering each page to a PNG
//      and the whole thing to a PDF, so the output can be eyeballed next to TestDocuments/'s
//      reference PDFs. This is NOT yet the real phase-1 CorpusRunner (no structural-similarity
//      scoring against the reference PDF, no HTML contact sheet) — just the rendering half of it.
using System.Text.Json;
using Pagewright.Import.Pub;
using Pagewright.Render;
using SkiaSharp;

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
Console.WriteLine("--- Pass 1: raw bridge call ---\n");

var csvLines = new List<string> { "File,BridgeStatus,CallCount,JsonBytes,OpCountsSummary,ImportWarnings,RenderedPages,Error" };
var bridgeOkCount = 0;

var outputDir = Path.Combine(AppContext.BaseDirectory, "corpus-render");
Directory.CreateDirectory(outputDir);

foreach (var path in pubFiles)
{
    var name = Path.GetFileName(path);
    var bytes = File.ReadAllBytes(path);
    var bridgeResult = MspubBridge.Import(bytes);

    if (!bridgeResult.Succeeded)
    {
        Console.WriteLine($"[{bridgeResult.Status,-18}] {name} — {bridgeResult.Error}");
        csvLines.Add($"\"{name}\",{bridgeResult.Status},,,,,,\"{bridgeResult.Error?.Replace("\"", "'")}\"");
        continue;
    }

    bridgeOkCount++;
    using var doc = JsonDocument.Parse(bridgeResult.Json!);
    var calls = doc.RootElement.GetProperty("calls");
    var callCount = calls.GetArrayLength();

    var opCounts = new Dictionary<string, int>();
    foreach (var call in calls.EnumerateArray())
    {
        var op = call.GetProperty("op").GetString() ?? "?";
        opCounts[op] = opCounts.GetValueOrDefault(op) + 1;
    }

    var topOps = string.Join("; ", opCounts.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key}={kv.Value}"));
    Console.WriteLine($"[{bridgeResult.Status,-18}] {name} — {callCount} calls, {bridgeResult.Json!.Length:N0} JSON bytes");
    Console.WriteLine($"                      top ops: {topOps}");

    // --- pass 2: full pipeline, for this same file -------------------------------------------
    var renderedPages = 0;
    var warningCount = 0;
    string? pipelineError = null;

    try
    {
        var publication = PubImporter.Import(bytes);
        warningCount = publication.ImportReport?.Warnings.Count ?? 0;

        var stem = Path.GetFileNameWithoutExtension(path);
        var renderer = new PageRenderer();
        for (var i = 0; i < publication.Pages.Count; i++)
        {
            using var bitmap = BitmapRenderer.RenderPage(publication, publication.Pages[i], dpi: 150);
            using var image = SKImage.FromBitmap(bitmap);
            using var pngData = image.Encode(SKEncodedImageFormat.Png, 90);
            using var stream = File.OpenWrite(Path.Combine(outputDir, $"{stem}-page{i + 1}.png"));
            pngData.SaveTo(stream);
            renderedPages++;
        }

        PdfExporter.Export(publication, Path.Combine(outputDir, $"{stem}.pdf"));
        Console.WriteLine($"                      rendered {renderedPages} page(s), {warningCount} import warning(s)");
    }
    catch (Exception ex)
    {
        pipelineError = ex.Message;
        Console.WriteLine($"                      pipeline FAILED: {ex.Message}");
    }

    csvLines.Add($"\"{name}\",{bridgeResult.Status},{callCount},{bridgeResult.Json.Length},\"{topOps.Replace("\"", "'")}\",{warningCount},{renderedPages},\"{pipelineError?.Replace("\"", "'")}\"");
}

Console.WriteLine($"\n{bridgeOkCount}/{pubFiles.Count} parsed at the bridge level.");
Console.WriteLine($"Rendered output (PNGs per page + a PDF per file) written to {outputDir}");
Console.WriteLine("Compare those against TestDocuments/'s reference PDFs by eye — there's no automated");
Console.WriteLine("similarity score yet (DESIGN.md section 9's full phase-1 CorpusRunner is bigger than this).");

var csvPath = Path.Combine(AppContext.BaseDirectory, "corpus-report.csv");
File.WriteAllLines(csvPath, csvLines);
Console.WriteLine($"\nReport written to {csvPath}");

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
