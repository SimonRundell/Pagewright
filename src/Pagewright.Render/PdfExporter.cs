using Pagewright.Core.Model;
using SkiaSharp;

namespace Pagewright.Render;

/// <summary>Exports a <see cref="Publication"/> to PDF through <see cref="PageRenderer"/>, so screen and PDF share one drawing path.</summary>
public static class PdfExporter
{
    public static void Export(Publication publication, string path)
    {
        using var stream = new SKFileWStream(path);
        using var document = SKDocument.CreatePdf(stream);
        var renderer = new PageRenderer();

        foreach (var page in publication.Pages)
        {
            using var canvas = document.BeginPage((float)publication.PageWidthPt, (float)publication.PageHeightPt);
            renderer.Render(canvas, publication, page);
            document.EndPage();
        }

        document.Close();
    }
}
