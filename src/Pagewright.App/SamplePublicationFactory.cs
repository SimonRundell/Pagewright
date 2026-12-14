using Pagewright.Core.Model;

namespace Pagewright.App;

/// <summary>Builds the 200-shape test page used by the Phase 0 spike 3 host window (DESIGN.md section 9).</summary>
internal static class SamplePublicationFactory
{
    public static (Publication publication, Page page) CreateTwoHundredObjectPage()
    {
        var publication = new Publication { PageWidthPt = 612, PageHeightPt = 792 };
        var page = new Page();
        var random = new Random(1);

        var story = new Story();
        var paragraph = new Paragraph { StyleName = "Body" };
        paragraph.Runs.Add(new Run { Text = "Pagewright Phase 0 spike: WPF host, SkiaSharp canvas, PDF export, print." });
        story.Paragraphs.Add(paragraph);
        publication.Stories[story.Id] = story;

        page.Frames.Add(new TextFrame
        {
            StoryId = story.Id,
            X = 36,
            Y = 20,
            Width = 540,
            Height = 30,
            Fill = new Fill { IsVisible = false },
        });

        for (var i = 0; i < 200; i++)
        {
            var kind = i % 3 == 0 ? PresetShapeKind.Ellipse : i % 3 == 1 ? PresetShapeKind.RoundedRectangle : PresetShapeKind.Rectangle;
            page.Frames.Add(new ShapeFrame
            {
                PresetKind = kind,
                X = random.Next(10, 560),
                Y = random.Next(60, 740),
                Width = random.Next(10, 50),
                Height = random.Next(10, 50),
                RotationDegrees = random.Next(0, 360),
                ZOrder = i,
                Fill = new Fill { IsVisible = true, Color = new DocColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)) },
                Line = new Line { IsVisible = true, Color = DocColor.Black, Weight = 1 },
            });
        }

        publication.Pages.Add(page);
        return (publication, page);
    }
}
