using Pagewright.Core.Editing;

namespace Pagewright.Layout;

/// <summary>
/// Maps between a frame-local point and a <see cref="CaretPosition"/>, using the paragraph/
/// character-range stamp <see cref="FrameLayoutEngine"/> already puts on every <see cref="GlyphRun"/>.
/// Assumes one glyph per character within a run (true for ordinary Latin text; a true ligature would
/// throw off the X position slightly — a known, accepted limit, not a silent bug).
/// </summary>
public static class TextHitTester
{
    /// <summary>Finds the caret position closest to a frame-local (x, y) point — nearest line by Y, then nearest glyph gap by X within it.</summary>
    public static CaretPosition HitTest(FrameLayoutResult layout, double x, double y)
    {
        if (layout.Lines.Count == 0)
        {
            return new CaretPosition(0, 0);
        }

        var line = layout.Lines.FirstOrDefault(l => y < l.Top + l.Height) ?? layout.Lines[^1];

        GlyphRun? bestRun = null;
        var bestGapOffset = 0;
        var bestDistance = double.MaxValue;

        foreach (var run in line.Runs)
        {
            for (var offset = 0; offset <= run.CharLength; offset++)
            {
                var distance = Math.Abs(GlyphX(run, offset) - x);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestRun = run;
                    bestGapOffset = offset;
                }
            }
        }

        return bestRun is null
            ? new CaretPosition(0, 0)
            : new CaretPosition(bestRun.ParagraphIndex, bestRun.CharStart + bestGapOffset);
    }

    /// <summary>Finds the frame-local (X, Top, Height) of a caret position, for drawing it.</summary>
    public static (double X, double Top, double Height) GetCaretPoint(FrameLayoutResult layout, CaretPosition caret)
    {
        foreach (var line in layout.Lines)
        {
            foreach (var run in line.Runs)
            {
                if (run.ParagraphIndex != caret.ParagraphIndex ||
                    caret.CharOffset < run.CharStart || caret.CharOffset > run.CharStart + run.CharLength)
                {
                    continue;
                }

                return (GlyphX(run, caret.CharOffset - run.CharStart), line.Top, line.Height);
            }
        }

        // No laid-out line covers this caret (e.g. an empty trailing paragraph, which produces no
        // line at all) — fall back to just under the last line, or the frame's origin if there's none.
        if (layout.Lines.Count > 0)
        {
            var last = layout.Lines[^1];
            return (last.X, last.Top + last.Height, last.Height);
        }
        return (0, 0, 12);
    }

    private static double GlyphX(GlyphRun run, int glyphOffset)
    {
        if (run.GlyphIds.Length == 0)
        {
            return glyphOffset <= 0 ? run.PenX : run.PenX + run.Width;
        }

        if (glyphOffset >= run.GlyphIds.Length)
        {
            return run.PenX + run.Width;
        }

        return run.PenX + run.Positions[glyphOffset].X;
    }
}
