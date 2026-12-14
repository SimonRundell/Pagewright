using Pagewright.Core.Model;
using Pagewright.Core.Serialization;
using Xunit;

namespace Pagewright.Tests;

public class PgwDocumentTests
{
    [Fact]
    public void SaveThenLoad_RoundTripsPagesFramesStoriesAndMedia()
    {
        var publication = new Publication
        {
            PageWidthPt = 595,
            PageHeightPt = 842,
        };

        var story = new Story();
        var paragraph = new Paragraph { StyleName = "Body" };
        paragraph.Runs.Add(new Run { Text = "Hello, Pagewright." });
        story.Paragraphs.Add(paragraph);
        publication.Stories[story.Id] = story;

        var media = new MediaItem { MimeType = "image/png", Bytes = new byte[] { 1, 2, 3, 4 } };
        publication.Media[media.Id] = media;

        var page = new Page();
        page.Frames.Add(new TextFrame { StoryId = story.Id, X = 10, Y = 10, Width = 200, Height = 100 });
        page.Frames.Add(new PictureFrame { MediaId = media.Id, X = 20, Y = 220, Width = 150, Height = 150 });
        publication.Pages.Add(page);

        var path = Path.Combine(Path.GetTempPath(), $"pagewright-test-{Guid.NewGuid():N}.pgw");
        try
        {
            PgwDocument.Save(publication, path);
            var loaded = PgwDocument.Load(path);

            Assert.Equal(595, loaded.PageWidthPt);
            Assert.Single(loaded.Pages);
            Assert.Equal(2, loaded.Pages[0].Frames.Count);

            var loadedTextFrame = Assert.IsType<TextFrame>(loaded.Pages[0].Frames[0]);
            var loadedStory = loaded.Stories[loadedTextFrame.StoryId];
            Assert.Equal("Hello, Pagewright.", loadedStory.Paragraphs[0].PlainText);

            var loadedPictureFrame = Assert.IsType<PictureFrame>(loaded.Pages[0].Frames[1]);
            var loadedMedia = loaded.Media[loadedPictureFrame.MediaId];
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, loadedMedia.Bytes);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
