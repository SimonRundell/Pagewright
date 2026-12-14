using Pagewright.Core.Model;
using Pagewright.Import.Pub;
using Xunit;

namespace Pagewright.Tests;

public class PubImporterTests
{
    [Fact]
    public void Import_EveryFileInTestDocuments_ProducesNonEmptyPages()
    {
        var corpusDir = FindCorpusDirectory();
        if (corpusDir is null)
        {
            return; // See MspubBridgeTests for why this isn't a failure.
        }

        foreach (var path in Directory.GetFiles(corpusDir, "*.pub"))
        {
            var publication = PubImporter.Import(File.ReadAllBytes(path));

            Assert.True(publication.Pages.Count > 0, $"{Path.GetFileName(path)}: expected at least one page.");
            Assert.True(publication.Pages.Any(p => p.Frames.Count > 0), $"{Path.GetFileName(path)}: expected at least one frame somewhere.");
            Assert.NotNull(publication.ImportReport);
        }
    }

    [Fact]
    public void Import_TextWorksheet_MapsTextFramesWithRealText()
    {
        var path = FindCorpusFile("Utilities Carousel Scenarios.pub");
        if (path is null)
        {
            return;
        }

        var publication = PubImporter.Import(File.ReadAllBytes(path));

        var allText = publication.Stories.Values
            .SelectMany(s => s.Paragraphs)
            .Select(p => p.PlainText)
            .ToList();

        Assert.Contains(allText, t => t.Contains("hard drive", StringComparison.OrdinalIgnoreCase));

        var textFrame = publication.Pages[0].Frames.OfType<TextFrame>().First();
        Assert.True(textFrame.Width > 0);
        Assert.True(textFrame.Height > 0);
    }

    [Fact]
    public void Import_ImageOnlyDocument_MapsToPictureFrameWithDecodableMedia()
    {
        var path = FindCorpusFile("Grumpy Cat for Printing.pub");
        if (path is null)
        {
            return;
        }

        var publication = PubImporter.Import(File.ReadAllBytes(path));

        var pictureFrame = publication.Pages.SelectMany(p => p.Frames).OfType<PictureFrame>().FirstOrDefault();
        Assert.NotNull(pictureFrame);

        var media = publication.Media[pictureFrame!.MediaId];
        Assert.True(media.Bytes.Length > 1000);
        Assert.Equal("image/png", media.MimeType);
    }

    [Fact]
    public void Import_GarbageBytes_ThrowsPubImportException()
    {
        Assert.Throws<PubImportException>(() => PubImporter.Import(new byte[] { 1, 2, 3 }));
    }

    private static string? FindCorpusFile(string name)
    {
        var dir = FindCorpusDirectory();
        if (dir is null) return null;
        var path = Path.Combine(dir, name);
        return File.Exists(path) ? path : null;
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
