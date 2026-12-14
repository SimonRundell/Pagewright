using Pagewright.Core.Model;
using SkiaSharp;

namespace Pagewright.Render;

/// <summary>
/// Rasterises a page to an <see cref="SKBitmap"/> at a given DPI, through the same <see cref="PageRenderer"/>
/// used for screen and PDF. Printing (DESIGN.md section 7) renders at printer DPI and hands the bitmap to
/// Pagewright.App, which owns the WPF PrintDialog call.
/// </summary>
public static class BitmapRenderer
{
    public static SKBitmap RenderPage(Publication publication, Page page, double dpi)
    {
        var scale = dpi / 72.0;
        var pixelWidth = (int)Math.Ceiling(publication.PageWidthPt * scale);
        var pixelHeight = (int)Math.Ceiling(publication.PageHeightPt * scale);

        var bitmap = new SKBitmap(pixelWidth, pixelHeight);
        using var canvas = new SKCanvas(bitmap);
        canvas.Scale((float)scale);
        new PageRenderer().Render(canvas, publication, page);
        canvas.Flush();

        return bitmap;
    }
}
