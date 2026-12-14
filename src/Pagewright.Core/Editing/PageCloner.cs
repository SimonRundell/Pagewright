using System.Text.Json;
using System.Text.Json.Serialization;
using Pagewright.Core.Model;

namespace Pagewright.Core.Editing;

/// <summary>Deep-clones a page for "Duplicate page" (DESIGN.md section 9 phase 2's page management).</summary>
public static class PageCloner
{
    // Same shape as PgwDocument's own options: Page's collections (Frames) are get-only, so
    // deserialization must populate the existing instance rather than try to replace it.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
    };

    /// <summary>
    /// Clones every frame on the page (via a JSON round-trip — <see cref="Frame"/>'s polymorphic
    /// subtypes already serialize cleanly for .pgw save/load, so this reuses that rather than hand-
    /// writing a clone for each frame type) and gives the clone its own Story for any text frame, so
    /// editing the duplicate's text never touches the original's. The clone is a free-standing
    /// <see cref="Page"/> with a new id and no spread — the caller inserts it wherever it belongs.
    /// </summary>
    public static Page Clone(Page source, Publication publication)
    {
        var json = JsonSerializer.Serialize(source, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<Page>(json, JsonOptions)
            ?? throw new InvalidOperationException("Page failed to round-trip through JSON while duplicating.");

        var clone = new Page { MasterPageId = deserialized.MasterPageId };
        clone.Frames.AddRange(deserialized.Frames);

        foreach (var frame in clone.Frames)
        {
            var originalStoryId = frame switch
            {
                TextFrame text => (Guid?)text.StoryId,
                ShapeFrame { StoryId: { } shapeStoryId } => shapeStoryId,
                _ => null,
            };

            if (originalStoryId is not { } storyId || !publication.Stories.TryGetValue(storyId, out var originalStory))
            {
                continue;
            }

            var clonedStory = new Story();
            clonedStory.Paragraphs.AddRange(StoryEditor.CloneParagraphs(originalStory.Paragraphs));
            publication.Stories[clonedStory.Id] = clonedStory;

            switch (frame)
            {
                case TextFrame text:
                    text.StoryId = clonedStory.Id;
                    break;
                case ShapeFrame shape:
                    shape.StoryId = clonedStory.Id;
                    break;
            }
        }

        return clone;
    }
}
