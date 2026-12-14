using Pagewright.Core.Model;
using Pagewright.Import.Pub;
using Pagewright.Layout;
using Xunit;

namespace Pagewright.Tests;

public class FrameLayoutEngineTests
{
    [Fact]
    public void Layout_JustifiedTwoColumnMixedFonts_FillsBothColumnsAndJustifiesNonLastLines()
    {
        // DESIGN.md section 9 spike 2: "render a justified two-column text frame with a mix of fonts."
        var story = new Story();
        var paragraph = new Paragraph
        {
            Overrides = new ParagraphStyle { Name = "(test)", Alignment = ParagraphAlignment.Justify },
        };
        paragraph.Runs.Add(new Run
        {
            Text = "The quick brown fox jumps over the lazy dog while the committee reviews the quarterly budget report before lunch. ",
            Overrides = new CharacterStyle { Name = "(test)", FontName = "Calibri", FontSizePt = 12 },
        });
        paragraph.Runs.Add(new Run
        {
            Text = "This second run is bold Arial to force a font change mid-paragraph and more text follows to wrap onto further lines across both columns of this frame.",
            Overrides = new CharacterStyle { Name = "(test)", FontName = "Arial", FontSizePt = 12, Bold = true },
        });
        story.Paragraphs.Add(paragraph);

        var frame = new TextFrame
        {
            StoryId = story.Id,
            X = 0,
            Y = 0,
            Width = 400,
            Height = 80,
            ColumnCount = 2,
            ColumnGapPt = 12,
        };

        var result = new FrameLayoutEngine().Layout(story, frame);

        Assert.True(result.Lines.Count > 1, "Expected multiple lines.");
        Assert.Contains(result.Lines, l => l.ColumnIndex == 1);

        var columnWidth = (frame.Width - frame.ColumnGapPt) / 2;

        // Every non-final line of the justified paragraph should stretch close to the full column
        // width; the very last line of the paragraph (wherever it falls) should not be forced to.
        var linesExceptLast = result.Lines.Take(result.Lines.Count - 1);
        foreach (var line in linesExceptLast)
        {
            var lineWidth = line.Runs.Count > 0 ? line.Runs[^1].PenX + line.Runs[^1].Width - line.Runs[0].PenX : 0;
            Assert.True(lineWidth > columnWidth * 0.9, $"Justified line only reached {lineWidth:F1} of {columnWidth:F1}pt column width.");
        }

        foreach (var line in result.Lines)
        {
            Assert.True(line.Top >= 0 && line.Top + line.Height <= frame.Height + 0.01, "Line fell outside the frame's vertical bounds.");
        }
    }

    [Fact]
    public void Layout_UnknownFontName_RecordsSubstitutionRatherThanFailingSilently()
    {
        var story = new Story();
        var paragraph = new Paragraph();
        paragraph.Runs.Add(new Run
        {
            Text = "Some text in a font that does not exist on this machine.",
            Overrides = new CharacterStyle { Name = "(test)", FontName = "ThisFontDoesNotExist12345" },
        });
        story.Paragraphs.Add(paragraph);

        var frame = new TextFrame { StoryId = story.Id, Width = 300, Height = 100 };

        var result = new FrameLayoutEngine().Layout(story, frame);

        Assert.Contains(result.FontSubstitutions, s => s.Requested == "ThisFontDoesNotExist12345");
    }

    [Fact]
    public void Layout_ShrinkOnOverflow_ReducesFontScaleOrReportsOverflowAtFloor()
    {
        var story = new Story();
        var paragraph = new Paragraph();
        paragraph.Runs.Add(new Run
        {
            Text = string.Join(" ", Enumerable.Repeat("word", 80)),
            Overrides = new CharacterStyle { Name = "(test)", FontSizePt = 24 },
        });
        story.Paragraphs.Add(paragraph);

        // Deliberately too small at full size, but plausibly fits once shrunk.
        var frame = new TextFrame { StoryId = story.Id, Width = 150, Height = 60, Autofit = AutofitMode.ShrinkOnOverflow };

        var result = new FrameLayoutEngine().Layout(story, frame);

        Assert.True(result.AppliedFontScale < 1.0 || result.Overflowed);
    }

    [Fact]
    public void Layout_RealCorpusTextFrame_ProducesNonEmptyLinesWithoutThrowing()
    {
        var corpusDir = FindCorpusDirectory();
        var path = corpusDir is null ? null : Path.Combine(corpusDir, "Packets and Rules.pub");
        if (path is null || !File.Exists(path))
        {
            return;
        }

        var publication = PubImporter.Import(File.ReadAllBytes(path));
        var textFrame = publication.Pages.SelectMany(p => p.Frames).OfType<TextFrame>().First(f => publication.Stories[f.StoryId].Paragraphs.Count > 0);
        var story = publication.Stories[textFrame.StoryId];

        var result = new FrameLayoutEngine().Layout(story, textFrame, publication.Styles, publication.FontScheme);

        Assert.True(result.Lines.Count > 0);
    }

    private static string? FindCorpusDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "TestDocuments");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }
}
