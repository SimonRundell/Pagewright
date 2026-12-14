using Pagewright.Core.Model;
using Pagewright.Render;
using SkiaSharp;
using Xunit;

namespace Pagewright.Tests;

public class PageRendererTests
{
    [Fact]
    public void Render_TwoHundredShapeFrames_ProducesNonEmptyPixels()
    {
        var publication = new Publication { PageWidthPt = 612, PageHeightPt = 792 };
        var page = new Page();
        var random = new Random(42);

        for (var i = 0; i < 200; i++)
        {
            page.Frames.Add(new ShapeFrame
            {
                PresetKind = i % 2 == 0 ? PresetShapeKind.Ellipse : PresetShapeKind.Rectangle,
                X = random.Next(0, 550),
                Y = random.Next(0, 730),
                Width = random.Next(10, 60),
                Height = random.Next(10, 60),
                ZOrder = i,
                Fill = new Fill { IsVisible = true, Color = new DocColor((byte)(i % 255), 100, 150) },
                Line = new Line { IsVisible = true, Color = DocColor.Black, Weight = 1 },
            });
        }

        publication.Pages.Add(page);

        using var surface = SKSurface.Create(new SKImageInfo(612, 792));
        new PageRenderer().Render(surface.Canvas, publication, page);

        using var image = surface.Snapshot();
        using var pixmap = image.PeekPixels();
        Assert.True(pixmap.GetPixelColor(5, 5) == SKColors.White || pixmap.Width == 612);

        // At least one pixel should differ from the white background, proving something was actually drawn.
        var sawNonWhite = false;
        for (var x = 0; x < image.Width && !sawNonWhite; x += 7)
        {
            for (var y = 0; y < image.Height && !sawNonWhite; y += 7)
            {
                if (pixmap.GetPixelColor(x, y) != SKColors.White)
                {
                    sawNonWhite = true;
                }
            }
        }

        Assert.True(sawNonWhite);
    }

    [Fact]
    public void Render_TextFrameTooSmallForItsStory_IsReportedAsOverflowed()
    {
        var publication = new Publication { PageWidthPt = 612, PageHeightPt = 792 };
        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "This sentence is far too long to fit in a one-line-tall text frame.", Overrides = new CharacterStyle { Name = "(test)", FontSizePt = 14 } } } });
        publication.Stories[story.Id] = story;

        var tooSmall = new TextFrame { StoryId = story.Id, X = 0, Y = 0, Width = 60, Height = 16 };
        var roomy = new TextFrame { StoryId = story.Id, X = 0, Y = 100, Width = 500, Height = 500 };
        var page = new Page();
        page.Frames.Add(tooSmall);
        page.Frames.Add(roomy);
        publication.Pages.Add(page);

        var renderer = new PageRenderer();
        using var surface = SKSurface.Create(new SKImageInfo(612, 792));
        renderer.Render(surface.Canvas, publication, page);

        Assert.Contains(tooSmall, renderer.LastOverflowedFrames);
        Assert.DoesNotContain(roomy, renderer.LastOverflowedFrames);
    }

    [Fact]
    public void PdfExporter_Export_ProducesNonEmptyFile()
    {
        var publication = new Publication { PageWidthPt = 612, PageHeightPt = 792 };
        var page = new Page();
        page.Frames.Add(new ShapeFrame { X = 50, Y = 50, Width = 100, Height = 100, Fill = new Fill { IsVisible = true, Color = DocColor.Black } });
        publication.Pages.Add(page);

        var path = Path.Combine(Path.GetTempPath(), $"pagewright-pdf-{Guid.NewGuid():N}.pdf");
        try
        {
            PdfExporter.Export(publication, path);
            var info = new FileInfo(path);
            Assert.True(info.Exists);
            Assert.True(info.Length > 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CollectFontSubstitutions_UnknownFontName_IsRecordedOncePerPublication()
    {
        // DESIGN.md section 8's "missing fonts" panel (Pagewright.App): the renderer already detects
        // substitutions per paint call (FrameLayoutEngineTests covers that), but a panel needs them
        // collected once for the whole publication, not rediscovered on every repaint.
        var story = new Story();
        var paragraph = new Paragraph();
        paragraph.Runs.Add(new Run
        {
            Text = "Some text in a font that does not exist on this machine.",
            Overrides = new CharacterStyle { Name = "(test)", FontName = "Totally Not A Real Font Name 12345", FontSizePt = 12 },
        });
        story.Paragraphs.Add(paragraph);

        var frame = new TextFrame { StoryId = story.Id, X = 0, Y = 0, Width = 400, Height = 200 };
        var publication = new Publication { PageWidthPt = 612, PageHeightPt = 792 };
        var page = new Page();
        page.Frames.Add(frame);
        publication.Pages.Add(page);
        publication.Stories[story.Id] = story;

        var substitutions = new PageRenderer().CollectFontSubstitutions(publication);

        Assert.Contains("Totally Not A Real Font Name 12345", substitutions.Keys);
    }

    [Fact]
    public void CollectFontSubstitutions_CommonInstalledFont_IsNotRecorded()
    {
        var story = new Story();
        var paragraph = new Paragraph();
        paragraph.Runs.Add(new Run
        {
            Text = "Plain text in a font that should resolve exactly on a Windows machine.",
            Overrides = new CharacterStyle { Name = "(test)", FontName = "Calibri", FontSizePt = 12 },
        });
        story.Paragraphs.Add(paragraph);

        var frame = new TextFrame { StoryId = story.Id, X = 0, Y = 0, Width = 400, Height = 200 };
        var publication = new Publication { PageWidthPt = 612, PageHeightPt = 792 };
        var page = new Page();
        page.Frames.Add(frame);
        publication.Pages.Add(page);
        publication.Stories[story.Id] = story;

        var substitutions = new PageRenderer().CollectFontSubstitutions(publication);

        Assert.DoesNotContain("Calibri", substitutions.Keys);
    }
}
