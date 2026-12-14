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

    /// <summary>
    /// Finds the frame-local (X, Top, Height) of a caret position, for drawing it, plus the index of
    /// the line it resolved to (for vertical caret movement, which needs to know which visual line it's
    /// currently "on"). A character offset sitting exactly at a wrapped-line boundary matches two lines
    /// at once (the end of one, the start of the next) — <paramref name="preferredLineIndex"/> breaks
    /// that tie in favour of a remembered line (so Down from a wrap boundary doesn't keep resolving back
    /// to the line it just left); with no preference, or if the preferred line isn't actually a match,
    /// the first match in document order wins, same as before this parameter existed.
    /// </summary>
    public static (double X, double Top, double Height, int LineIndex) GetCaretPoint(FrameLayoutResult layout, CaretPosition caret, int? preferredLineIndex = null)
    {
        (double X, double Top, double Height, int LineIndex)? firstMatch = null;

        for (var lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
        {
            var line = layout.Lines[lineIndex];
            foreach (var run in line.Runs)
            {
                if (run.ParagraphIndex != caret.ParagraphIndex ||
                    caret.CharOffset < run.CharStart || caret.CharOffset > run.CharStart + run.CharLength)
                {
                    continue;
                }

                var match = (GlyphX(run, caret.CharOffset - run.CharStart), line.Top, line.Height, lineIndex);
                if (lineIndex == preferredLineIndex)
                {
                    return match;
                }
                firstMatch ??= match;
                break;
            }
        }

        if (firstMatch is { } found)
        {
            return found;
        }

        // No laid-out line covers this caret (e.g. an empty trailing paragraph, which produces no
        // line at all) — fall back to just under the last line, or the frame's origin if there's none.
        if (layout.Lines.Count > 0)
        {
            var last = layout.Lines[^1];
            return (last.X, last.Top + last.Height, last.Height, layout.Lines.Count - 1);
        }
        return (0, 0, 12, -1);
    }

    /// <summary>
    /// One highlight rect per visual line covered by a caret range (the two ends may be given in
    /// either order) — for drawing a selection. A line fully inside the range but holding no text
    /// (an empty paragraph) produces no rect of its own, since <see cref="FrameLayoutResult"/> never
    /// lays out an empty paragraph as a line at all.
    /// </summary>
    public static List<(double X, double Top, double Width, double Height)> GetSelectionRects(FrameLayoutResult layout, CaretPosition a, CaretPosition b)
    {
        var swap = a.ParagraphIndex != b.ParagraphIndex ? a.ParagraphIndex > b.ParagraphIndex : a.CharOffset > b.CharOffset;
        var start = swap ? b : a;
        var end = swap ? a : b;

        var rects = new List<(double, double, double, double)>();
        foreach (var line in layout.Lines)
        {
            if (line.Runs.Count == 0)
            {
                continue;
            }

            var lineParagraph = line.Runs[0].ParagraphIndex;
            if (lineParagraph < start.ParagraphIndex || lineParagraph > end.ParagraphIndex)
            {
                continue;
            }

            var selStart = lineParagraph == start.ParagraphIndex ? start.CharOffset : 0;
            var selEnd = lineParagraph == end.ParagraphIndex ? end.CharOffset : int.MaxValue;

            double? left = null;
            double? right = null;
            foreach (var run in line.Runs)
            {
                var clampedStart = Math.Max(run.CharStart, selStart);
                var clampedEnd = Math.Min(run.CharStart + run.CharLength, selEnd);
                if (clampedEnd <= clampedStart)
                {
                    continue;
                }

                var x1 = GlyphX(run, clampedStart - run.CharStart);
                var x2 = GlyphX(run, clampedEnd - run.CharStart);
                left = left is { } l ? Math.Min(l, x1) : x1;
                right = right is { } r ? Math.Max(r, x2) : x2;
            }

            if (left is { } finalLeft && right is { } finalRight && finalRight > finalLeft)
            {
                rects.Add((finalLeft, line.Top, finalRight - finalLeft, line.Height));
            }
        }
        return rects;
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
