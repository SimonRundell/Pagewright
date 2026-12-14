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
    public void RenderShape_Triangle_FillsTriangularAreaNotTheFullBoundingRect()
    {
        var publication = new Publication { PageWidthPt = 200, PageHeightPt = 200 };
        var page = new Page();
        page.Frames.Add(new ShapeFrame
        {
            PresetKind = PresetShapeKind.Triangle,
            X = 20,
            Y = 20,
            Width = 100,
            Height = 100,
            Fill = new Fill { IsVisible = true, Color = new DocColor(255, 0, 0) },
            Line = new Line { IsVisible = false },
        });
        publication.Pages.Add(page);

        using var surface = SKSurface.Create(new SKImageInfo(200, 200));
        new PageRenderer().Render(surface.Canvas, publication, page);

        using var image = surface.Snapshot();
        using var pixmap = image.PeekPixels();

        // Centre of the triangle — well inside both the triangle and the bounding rect.
        Assert.Equal(new SKColor(255, 0, 0), pixmap.GetPixelColor(70, 90));

        // Near the top-left corner of the bounding rect: inside the rect, but outside the triangle,
        // whose top edge is a single point at the rect's top-centre rather than the full top edge —
        // the case that fell through to a plain rectangle before this preset kind was wired up.
        Assert.Equal(SKColors.White, pixmap.GetPixelColor(22, 22));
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
    public void Render_MasterPageNumberField_ShowsADifferentNumberOnEachPage()
    {
        var publication = new Publication { PageWidthPt = 200, PageHeightPt = 200 };

        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { IsPageNumberField = true, Overrides = new CharacterStyle { Name = "(test)", FontSizePt = 60 } } } });
        publication.Stories[story.Id] = story;

        var master = new MasterPage();
        master.Frames.Add(new TextFrame { StoryId = story.Id, X = 0, Y = 0, Width = 200, Height = 200 });
        publication.MasterPages.Add(master);

        var pageOne = new Page { MasterPageId = master.Id };
        var pageTwo = new Page { MasterPageId = master.Id };
        publication.Pages.AddRange([pageOne, pageTwo]);

        var renderer = new PageRenderer();

        using var surfaceOne = SKSurface.Create(new SKImageInfo(200, 200));
        renderer.Render(surfaceOne.Canvas, publication, pageOne);
        using var imageOne = surfaceOne.Snapshot();

        using var surfaceTwo = SKSurface.Create(new SKImageInfo(200, 200));
        renderer.Render(surfaceTwo.Canvas, publication, pageTwo);
        using var imageTwo = surfaceTwo.Snapshot();

        // "1" and "2" occupy different pixels, so the two renders must differ somewhere — proving the
        // field actually substitutes the page it's drawn on rather than always showing the same glyph.
        using var pixmapOne = imageOne.PeekPixels();
        using var pixmapTwo = imageTwo.PeekPixels();
        var sawDifference = false;
        for (var x = 0; x < 200 && !sawDifference; x += 2)
        {
            for (var y = 0; y < 200 && !sawDifference; y += 2)
            {
                if (pixmapOne.GetPixelColor(x, y) != pixmapTwo.GetPixelColor(x, y))
                {
                    sawDifference = true;
                }
            }
        }

        Assert.True(sawDifference);

        // The master's own stored story must never be mutated by rendering either page.
        Assert.True(story.Paragraphs[0].Runs[0].IsPageNumberField);
    }

    // 40px quadrants, not 1px: RenderPicture's Mitchell cubic resampling blends several source texels
    // near any colour seam, so a 2x2px fixture would never sample pure colour anywhere once magnified —
    // 40px quadrants leave a large pure-colour interior safely away from every seam to sample.
    private const int QuadrantPx = 40;

    /// <summary>An 80x80px image, one flat colour per 40px quadrant, as PNG bytes.</summary>
    private static byte[] FourQuadrantPng()
    {
        using var bitmap = new SKBitmap(QuadrantPx * 2, QuadrantPx * 2);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            canvas.DrawRect(SKRect.Create(QuadrantPx, 0, QuadrantPx, QuadrantPx), new SKPaint { Color = SKColors.Lime });
            canvas.DrawRect(SKRect.Create(0, QuadrantPx, QuadrantPx, QuadrantPx), new SKPaint { Color = SKColors.Blue });
            canvas.DrawRect(SKRect.Create(QuadrantPx, QuadrantPx, QuadrantPx, QuadrantPx), new SKPaint { Color = SKColors.Yellow });
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static (Publication Publication, Page Page, PictureFrame Frame) MakePicturePublication(double frameWidth, double frameHeight, PictureFitMode fitMode)
    {
        var publication = new Publication { PageWidthPt = 200, PageHeightPt = 200 };
        var media = new MediaItem { MimeType = "image/png", Bytes = FourQuadrantPng(), PixelWidth = QuadrantPx * 2, PixelHeight = QuadrantPx * 2 };
        publication.Media[media.Id] = media;

        var frame = new PictureFrame { MediaId = media.Id, X = 10, Y = 10, Width = frameWidth, Height = frameHeight, FitMode = fitMode };
        var page = new Page();
        page.Frames.Add(frame);
        publication.Pages.Add(page);
        return (publication, page, frame);
    }

    [Fact]
    public void RenderPicture_FitMode_Stretch_FillsTheWholeFrameRect()
    {
        var (publication, page, _) = MakePicturePublication(frameWidth: 100, frameHeight: 50, fitMode: PictureFitMode.Stretch);

        using var surface = SKSurface.Create(new SKImageInfo(200, 200));
        new PageRenderer().Render(surface.Canvas, publication, page);
        using var pixmap = surface.Snapshot().PeekPixels();

        // Stretched across a 100x50 frame: every corner of the frame rect is covered by the image.
        Assert.Equal(SKColors.Red, pixmap.GetPixelColor(12, 12));
        Assert.Equal(SKColors.Lime, pixmap.GetPixelColor(108, 12));
        Assert.Equal(SKColors.Blue, pixmap.GetPixelColor(12, 58));
        Assert.Equal(SKColors.Yellow, pixmap.GetPixelColor(108, 58));
    }

    [Fact]
    public void RenderPicture_FitMode_Fit_LetterboxesInsteadOfFillingAWiderFrame()
    {
        // A square (1:1) image in a much wider (4:1) frame: Fit keeps it square and centred, so the
        // frame's own far-left/right columns stay background white, unlike Stretch.
        var (publication, page, _) = MakePicturePublication(frameWidth: 160, frameHeight: 40, fitMode: PictureFitMode.Fit);

        using var surface = SKSurface.Create(new SKImageInfo(200, 200));
        new PageRenderer().Render(surface.Canvas, publication, page);
        using var pixmap = surface.Snapshot().PeekPixels();

        Assert.Equal(SKColors.White, pixmap.GetPixelColor(12, 30));
        // Centre of the fitted image's red quadrant: (70,10)-(110,50) destRect, quadrant seam at (90,30).
        Assert.Equal(SKColors.Red, pixmap.GetPixelColor(80, 20));
    }

    [Fact]
    public void RenderPicture_CropRectangle_ShowsOnlyTheCroppedQuadrant()
    {
        var (publication, page, frame) = MakePicturePublication(frameWidth: 100, frameHeight: 100, fitMode: PictureFitMode.Stretch);
        frame.CropRectangle = new DocRectangle(0, 0, QuadrantPx, QuadrantPx); // top-left quadrant only: solid red, no seam in the cropped source at all.

        using var surface = SKSurface.Create(new SKImageInfo(200, 200));
        new PageRenderer().Render(surface.Canvas, publication, page);
        using var pixmap = surface.Snapshot().PeekPixels();

        Assert.Equal(SKColors.Red, pixmap.GetPixelColor(30, 30));
        Assert.Equal(SKColors.Red, pixmap.GetPixelColor(80, 80));
    }

    [Fact]
    public void RenderPicture_FlipHorizontal_MirrorsLeftAndRight()
    {
        var (publication, page, frame) = MakePicturePublication(frameWidth: 100, frameHeight: 100, fitMode: PictureFitMode.Stretch);
        frame.Flip = PictureFlip.Horizontal;

        using var surface = SKSurface.Create(new SKImageInfo(200, 200));
        new PageRenderer().Render(surface.Canvas, publication, page);
        using var pixmap = surface.Snapshot().PeekPixels();

        // Unflipped, (30,30) would be Red (top-left) and (90,30) Lime (top-right) — flipped, swapped.
        Assert.Equal(SKColors.Lime, pixmap.GetPixelColor(30, 30));
        Assert.Equal(SKColors.Red, pixmap.GetPixelColor(90, 30));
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
