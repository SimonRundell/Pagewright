// Phase 0 spike 1, and now DESIGN.md section 9's real phase-1 fidelity tool. Three passes over the
// corpus:
//   1. Raw bridge call: every .pub through mspub_import, reporting call counts. This is what
//      spike 1 itself asks for and needs nothing beyond the native bridge.
//   2. Full pipeline: every .pub through PubImporter + PageRenderer, rendering each page to a PNG
//      and the whole thing to a PDF.
//   3. Fidelity score: each rendered page vs. the matching page of TestDocuments/<name>.pdf — the
//      reference exported from real Publisher — rasterised via PDFtoImage (PDFium-backed, no system
//      toolchain needed) and compared with a simplified SSIM (SsimScorer.cs). Written to the CSV and
//      to an HTML contact sheet with both images side by side, per page. This is "the fidelity
//      yardstick for the whole project" DESIGN.md section 9 asks phase 1 for.
using System.Text;
using System.Text.Json;
using CorpusRunner;
using Pagewright.Import.Pub;
using Pagewright.Render;
using PDFtoImage;
using SkiaSharp;

const int RenderDpi = 150;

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

var csvLines = new List<string> { "File,BridgeStatus,CallCount,JsonBytes,OpCountsSummary,ImportWarnings,RenderedPages,AvgSsim,MinSsim,FidelityNote,Error" };
var bridgeOkCount = 0;
var contactSheetRows = new List<ContactSheetRow>();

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
        csvLines.Add($"\"{name}\",{bridgeResult.Status},,,,,,,,,\"{bridgeResult.Error?.Replace("\"", "'")}\"");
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
    var pageScores = new List<double>();
    string? fidelityNote = null;

    var stem = Path.GetFileNameWithoutExtension(path);
    var referencePdfPath = Path.Combine(corpusDir, stem + ".pdf");
    byte[]? referencePdfBytes = File.Exists(referencePdfPath) ? File.ReadAllBytes(referencePdfPath) : null;
    var referencePageCount = referencePdfBytes is not null ? Conversion.GetPageCount(referencePdfBytes) : 0;

    try
    {
        var publication = PubImporter.Import(bytes);
        warningCount = publication.ImportReport?.Warnings.Count ?? 0;

        for (var i = 0; i < publication.Pages.Count; i++)
        {
            using var bitmap = BitmapRenderer.RenderPage(publication, publication.Pages[i], dpi: RenderDpi);
            using var image = SKImage.FromBitmap(bitmap);
            using var pngData = image.Encode(SKEncodedImageFormat.Png, 90);
            var renderedPngName = $"{stem}-page{i + 1}.png";
            using (var stream = File.OpenWrite(Path.Combine(outputDir, renderedPngName)))
            {
                pngData.SaveTo(stream);
            }
            renderedPages++;

            // --- pass 3: fidelity score against the reference PDF page, if there is one ----------
            if (referencePdfBytes is not null && i < referencePageCount)
            {
                using var refBitmap = Conversion.ToImage(referencePdfBytes, page: i, options: new RenderOptions(Dpi: RenderDpi));
                var ssim = SsimScorer.Compare(refBitmap, bitmap);
                pageScores.Add(ssim.Score);

                using var refImage = SKImage.FromBitmap(refBitmap);
                using var refPngData = refImage.Encode(SKEncodedImageFormat.Png, 90);
                var refPngName = $"{stem}-page{i + 1}-reference.png";
                using (var refStream = File.OpenWrite(Path.Combine(outputDir, refPngName)))
                {
                    refPngData.SaveTo(refStream);
                }

                contactSheetRows.Add(new ContactSheetRow(name, i + 1, refPngName, renderedPngName, ssim.Score,
                    ssim.SizesMatch ? null : $"size mismatch: reference {ssim.RefWidth}x{ssim.RefHeight}px vs rendered {ssim.RenderedWidth}x{ssim.RenderedHeight}px, compared overlapping region only"));
            }
        }

        if (referencePdfBytes is null)
        {
            fidelityNote = "no reference PDF found";
        }
        else if (referencePageCount != publication.Pages.Count)
        {
            fidelityNote = $"page count mismatch: reference has {referencePageCount}, rendered {publication.Pages.Count}";
        }

        PdfExporter.Export(publication, Path.Combine(outputDir, $"{stem}.pdf"));

        var scoreSummary = pageScores.Count > 0 ? $", SSIM avg={pageScores.Average():F3} min={pageScores.Min():F3}" : "";
        Console.WriteLine($"                      rendered {renderedPages} page(s), {warningCount} import warning(s){scoreSummary}");
        if (fidelityNote is not null)
        {
            Console.WriteLine($"                      fidelity note: {fidelityNote}");
        }
    }
    catch (Exception ex)
    {
        pipelineError = ex.Message;
        Console.WriteLine($"                      pipeline FAILED: {ex.Message}");
    }

    var avgSsimCsv = pageScores.Count > 0 ? pageScores.Average().ToString("F4") : "";
    var minSsimCsv = pageScores.Count > 0 ? pageScores.Min().ToString("F4") : "";
    csvLines.Add($"\"{name}\",{bridgeResult.Status},{callCount},{bridgeResult.Json.Length},\"{topOps.Replace("\"", "'")}\",{warningCount},{renderedPages},{avgSsimCsv},{minSsimCsv},\"{fidelityNote?.Replace("\"", "'")}\",\"{pipelineError?.Replace("\"", "'")}\"");
}

Console.WriteLine($"\n{bridgeOkCount}/{pubFiles.Count} parsed at the bridge level.");
Console.WriteLine($"Rendered output (PNGs per page + a PDF per file) written to {outputDir}");

var csvPath = Path.Combine(AppContext.BaseDirectory, "corpus-report.csv");
File.WriteAllLines(csvPath, csvLines);
Console.WriteLine($"Report written to {csvPath}");

var contactSheetPath = Path.Combine(outputDir, "contact-sheet.html");
WriteContactSheet(contactSheetPath, contactSheetRows);
Console.WriteLine($"Fidelity contact sheet written to {contactSheetPath}");

return 0;

static void WriteContactSheet(string path, List<ContactSheetRow> rows)
{
    var html = new StringBuilder();
    html.AppendLine("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Pagewright fidelity contact sheet</title>");
    html.AppendLine("""
        <style>
            body { font-family: sans-serif; margin: 2rem; }
            table { border-collapse: collapse; width: 100%; }
            th, td { border: 1px solid #ccc; padding: 8px; text-align: left; vertical-align: top; }
            th { background: #eee; position: sticky; top: 0; }
            img { max-width: 360px; border: 1px solid #999; }
            .score-good { color: #116611; font-weight: bold; }
            .score-ok { color: #a06a00; font-weight: bold; }
            .score-bad { color: #b00000; font-weight: bold; }
        </style>
        """);
    html.AppendLine("</head><body>");
    html.AppendLine("<h1>Pagewright fidelity contact sheet</h1>");
    html.AppendLine("<p>Reference column is TestDocuments/*.pdf rasterised via PDFtoImage. Rendered column is Pagewright's own PageRenderer output. SSIM is a simplified (non-Gaussian, 8x8 block) structural similarity score — 1.0 is pixel-identical; treat as a ranking signal, not a certified metric.</p>");
    html.AppendLine("<table><tr><th>File</th><th>Page</th><th>Reference (Publisher PDF)</th><th>Rendered (Pagewright)</th><th>SSIM</th></tr>");

    foreach (var row in rows)
    {
        var scoreClass = row.Score >= 0.9 ? "score-good" : row.Score >= 0.75 ? "score-ok" : "score-bad";
        html.AppendLine("<tr>");
        html.AppendLine($"<td>{System.Net.WebUtility.HtmlEncode(row.File)}</td>");
        html.AppendLine($"<td>{row.Page}</td>");
        html.AppendLine($"<td><img src=\"{System.Net.WebUtility.HtmlEncode(row.ReferenceImage)}\" loading=\"lazy\"></td>");
        html.AppendLine($"<td><img src=\"{System.Net.WebUtility.HtmlEncode(row.RenderedImage)}\" loading=\"lazy\"></td>");
        html.AppendLine($"<td class=\"{scoreClass}\">{row.Score:F3}{(row.Note is null ? "" : $"<br><small>{System.Net.WebUtility.HtmlEncode(row.Note)}</small>")}</td>");
        html.AppendLine("</tr>");
    }

    html.AppendLine("</table></body></html>");
    File.WriteAllText(path, html.ToString());
}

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

internal readonly record struct ContactSheetRow(string File, int Page, string ReferenceImage, string RenderedImage, double Score, string? Note);
