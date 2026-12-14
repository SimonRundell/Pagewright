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

        var (x, top, height) = TextHitTester.GetCaretPoint(layout, new CaretPosition(0, 2));

        Assert.Equal(20, x);
        Assert.Equal(2, top);
        Assert.Equal(14, height);
    }

    [Fact]
    public void GetCaretPoint_NoMatchingLine_FallsBackToOrigin()
    {
        var layout = new FrameLayoutResult();

        var (x, top, height) = TextHitTester.GetCaretPoint(layout, new CaretPosition(0, 0));

        Assert.Equal(0, x);
        Assert.Equal(0, top);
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
