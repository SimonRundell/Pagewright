using SkiaSharp;

namespace CorpusRunner;

/// <summary>
/// The structural-similarity score DESIGN.md section 9 calls "the fidelity yardstick for the whole
/// project": how close a rendered page is to the reference PDF page from real Publisher. A simplified
/// SSIM (Wang et al. 2004) over non-overlapping 8x8 grayscale blocks, rather than the full
/// Gaussian-windowed version — close enough to rank "good"/"off"/"broken" without pulling in a
/// dependency for it (none of the ones on NuGet are a general-purpose fit; see PROGRESS.md).
/// </summary>
internal static class SsimScorer
{
    private const int Window = 8;
    private static readonly double C1 = Math.Pow(0.01 * 255, 2);
    private static readonly double C2 = Math.Pow(0.03 * 255, 2);

    /// <summary>
    /// Compares two renders of (nominally) the same page. If their pixel dimensions differ — seen in
    /// the corpus when a document's page sizes vary and Pagewright currently keeps one size for the
    /// whole document (see PROGRESS.md) — compares only the overlapping top-left region and says so,
    /// rather than resizing (which would silently hide a real size mismatch inside the score).
    /// </summary>
    public static SsimResult Compare(SKBitmap reference, SKBitmap rendered)
    {
        var width = Math.Min(reference.Width, rendered.Width);
        var height = Math.Min(reference.Height, rendered.Height);
        var sizesMatch = reference.Width == rendered.Width && reference.Height == rendered.Height;

        var a = ToGrayscale(reference, width, height);
        var b = ToGrayscale(rendered, width, height);

        double totalSsim = 0;
        var blockCount = 0;

        for (var y = 0; y < height; y += Window)
        {
            var blockHeight = Math.Min(Window, height - y);
            for (var x = 0; x < width; x += Window)
            {
                var blockWidth = Math.Min(Window, width - x);
                totalSsim += BlockSsim(a, b, width, x, y, blockWidth, blockHeight);
                blockCount++;
            }
        }

        var score = blockCount == 0 ? 0 : totalSsim / blockCount;
        return new SsimResult(score, sizesMatch, reference.Width, reference.Height, rendered.Width, rendered.Height);
    }

    private static double BlockSsim(byte[] a, byte[] b, int stride, int x, int y, int blockWidth, int blockHeight)
    {
        var n = blockWidth * blockHeight;
        double sumA = 0, sumB = 0;

        for (var row = 0; row < blockHeight; row++)
        {
            var rowOffset = (y + row) * stride + x;
            for (var col = 0; col < blockWidth; col++)
            {
                sumA += a[rowOffset + col];
                sumB += b[rowOffset + col];
            }
        }

        var meanA = sumA / n;
        var meanB = sumB / n;

        double varA = 0, varB = 0, covAB = 0;
        for (var row = 0; row < blockHeight; row++)
        {
            var rowOffset = (y + row) * stride + x;
            for (var col = 0; col < blockWidth; col++)
            {
                var da = a[rowOffset + col] - meanA;
                var db = b[rowOffset + col] - meanB;
                varA += da * da;
                varB += db * db;
                covAB += da * db;
            }
        }

        varA /= n;
        varB /= n;
        covAB /= n;

        var numerator = (2 * meanA * meanB + C1) * (2 * covAB + C2);
        var denominator = (meanA * meanA + meanB * meanB + C1) * (varA + varB + C2);
        return numerator / denominator;
    }

    private static byte[] ToGrayscale(SKBitmap bitmap, int width, int height)
    {
        var result = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                // Standard luma weights; a white background with black text (the common case here)
                // is insensitive to the exact weights, but this keeps colour pages meaningful too.
                result[y * width + x] = (byte)(0.299 * pixel.Red + 0.587 * pixel.Green + 0.114 * pixel.Blue);
            }
        }
        return result;
    }
}

internal readonly record struct SsimResult(double Score, bool SizesMatch, int RefWidth, int RefHeight, int RenderedWidth, int RenderedHeight);
