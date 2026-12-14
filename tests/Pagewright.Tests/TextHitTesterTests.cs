using Pagewright.Core.Editing;
using Pagewright.Core.Model;
using Pagewright.Layout;
using SkiaSharp;
using Xunit;

namespace Pagewright.Tests;

public class TextHitTesterTests
{
    // A single line, single run, 5 glyphs assumed one-per-character for "Hello" at x = 0,10,20,30,40,
    // laid out starting at PenX 0 with a total advance (Width) of 50 — a stand-in for what
    // FrameLayoutEngine would actually produce, exercising just the hit-testing math.
    private static FrameLayoutResult OneLineHelloLayout()
    {
        var run = new GlyphRun
        {
            Typeface = SKTypeface.FromFamilyName(null),
            FontSizePt = 12,
            Color = DocColor.Black,
            Underline = false,
            GlyphIds = [1, 2, 3, 4, 5],
            Positions = [new SKPoint(0, 0), new SKPoint(10, 0), new SKPoint(20, 0), new SKPoint(30, 0), new SKPoint(40, 0)],
            Width = 50,
            PenX = 0,
            ParagraphIndex = 0,
            CharStart = 0,
            CharLength = 5,
        };

        var line = new LaidOutLine { Top = 2, Height = 14, Baseline = 12 };
        line.Runs.Add(run);

        var result = new FrameLayoutResult();
        result.Lines.Add(line);
        return result;
    }

    [Fact]
    public void HitTest_ClickNearThirdGlyph_ReturnsCaretAtThatCharacterOffset()
    {
        var layout = OneLineHelloLayout();

        var caret = TextHitTester.HitTest(layout, x: 24, y: 5);

        Assert.Equal(new CaretPosition(0, 2), caret);
    }

    [Fact]
    public void HitTest_ClickPastLastGlyph_ReturnsCaretAtEndOfRun()
    {
        var layout = OneLineHelloLayout();

        var caret = TextHitTester.HitTest(layout, x: 1000, y: 5);

        Assert.Equal(new CaretPosition(0, 5), caret);
    }

    [Fact]
    public void GetCaretPoint_MidRunOffset_ReturnsThatGlyphsPosition()
    {
        var layout = OneLineHelloLayout();

        var (x, top, height, lineIndex) = TextHitTester.GetCaretPoint(layout, new CaretPosition(0, 2));

        Assert.Equal(20, x);
        Assert.Equal(2, top);
        Assert.Equal(14, height);
        Assert.Equal(0, lineIndex);
    }

    [Fact]
    public void GetCaretPoint_NoMatchingLine_FallsBackToOrigin()
    {
        var layout = new FrameLayoutResult();

        var (x, top, height, lineIndex) = TextHitTester.GetCaretPoint(layout, new CaretPosition(0, 0));

        Assert.Equal(0, x);
        Assert.Equal(0, top);
        Assert.Equal(-1, lineIndex);
    }

    // Two wrapped lines of the same paragraph, continuous text ("Hello" then "World" starting right
    // where "Hello" left off) — offset 5 sits exactly on the boundary: the end of line 0 and the start
    // of line 1 at once, the exact ambiguity GetCaretPoint's preferredLineIndex exists to break.
    private static FrameLayoutResult TwoWrappedLinesLayout()
    {
        GlyphRun MakeRun(int charStart) => new()
        {
            Typeface = SKTypeface.FromFamilyName(null),
            FontSizePt = 12,
            Color = DocColor.Black,
            Underline = false,
            GlyphIds = [1, 2, 3, 4, 5],
            Positions = [new SKPoint(0, 0), new SKPoint(10, 0), new SKPoint(20, 0), new SKPoint(30, 0), new SKPoint(40, 0)],
            Width = 50,
            PenX = 0,
            ParagraphIndex = 0,
            CharStart = charStart,
            CharLength = 5,
        };

        var line0 = new LaidOutLine { Top = 0, Height = 14, Baseline = 12 };
        line0.Runs.Add(MakeRun(0));
        var line1 = new LaidOutLine { Top = 14, Height = 14, Baseline = 12 };
        line1.Runs.Add(MakeRun(5));

        var result = new FrameLayoutResult();
        result.Lines.Add(line0);
        result.Lines.Add(line1);
        return result;
    }

    [Fact]
    public void GetCaretPoint_BoundaryOffsetWithNoPreference_ResolvesToEarlierLine()
    {
        var layout = TwoWrappedLinesLayout();

        var (_, top, _, lineIndex) = TextHitTester.GetCaretPoint(layout, new CaretPosition(0, 5));

        Assert.Equal(0, lineIndex);
        Assert.Equal(0, top);
    }

    [Fact]
    public void GetCaretPoint_BoundaryOffsetWithPreferenceForLaterLine_ResolvesToThatLineInstead()
    {
        var layout = TwoWrappedLinesLayout();

        var (_, top, _, lineIndex) = TextHitTester.GetCaretPoint(layout, new CaretPosition(0, 5), preferredLineIndex: 1);

        Assert.Equal(1, lineIndex);
        Assert.Equal(14, top);
    }

    [Fact]
    public void GetSelectionRects_WithinOneLine_ReturnsOneRectSpanningTheSelectedGlyphs()
    {
        var layout = OneLineHelloLayout();

        var rects = TextHitTester.GetSelectionRects(layout, new CaretPosition(0, 1), new CaretPosition(0, 4));

        var rect = Assert.Single(rects);
        Assert.Equal((10d, 2d, 30d, 14d), rect);
    }

    [Fact]
    public void GetSelectionRects_EndGivenBeforeStart_StillReturnsTheSameRect()
    {
        var layout = OneLineHelloLayout();

        var rects = TextHitTester.GetSelectionRects(layout, new CaretPosition(0, 4), new CaretPosition(0, 1));

        var rect = Assert.Single(rects);
        Assert.Equal((10d, 2d, 30d, 14d), rect);
    }

    [Fact]
    public void GetSelectionRects_CollapsedSelection_ReturnsNoRects()
    {
        var layout = OneLineHelloLayout();

        var rects = TextHitTester.GetSelectionRects(layout, new CaretPosition(0, 2), new CaretPosition(0, 2));

        Assert.Empty(rects);
    }
}
