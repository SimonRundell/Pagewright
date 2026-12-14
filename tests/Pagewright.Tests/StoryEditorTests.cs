using Pagewright.Core.Editing;
using Pagewright.Core.Model;
using Xunit;

namespace Pagewright.Tests;

public class StoryEditorTests
{
    private static Story OneParagraphStory(string text)
    {
        var story = new Story();
        var paragraph = new Paragraph();
        paragraph.Runs.Add(new Run { Text = text });
        story.Paragraphs.Add(paragraph);
        return story;
    }

    [Fact]
    public void InsertText_MidRun_SplitsTextAtOffsetAndAdvancesCaret()
    {
        var story = OneParagraphStory("Hello world");

        var caret = StoryEditor.InsertText(story, new CaretPosition(0, 5), ", there");

        Assert.Equal("Hello, there world", story.Paragraphs[0].PlainText);
        Assert.Equal(new CaretPosition(0, 12), caret);
    }

    [Fact]
    public void InsertText_EmptyParagraphWithNoRuns_CreatesARun()
    {
        var story = new Story();
        story.Paragraphs.Add(new Paragraph());

        var caret = StoryEditor.InsertText(story, new CaretPosition(0, 0), "Hi");

        Assert.Single(story.Paragraphs[0].Runs);
        Assert.Equal("Hi", story.Paragraphs[0].PlainText);
        Assert.Equal(new CaretPosition(0, 2), caret);
    }

    [Fact]
    public void DeleteBackward_WithinText_RemovesPrecedingCharacter()
    {
        var story = OneParagraphStory("Hello");

        var caret = StoryEditor.DeleteBackward(story, new CaretPosition(0, 5));

        Assert.Equal("Hell", story.Paragraphs[0].PlainText);
        Assert.Equal(new CaretPosition(0, 4), caret);
    }

    [Fact]
    public void DeleteBackward_AtVeryStartOfStory_ReturnsNull()
    {
        var story = OneParagraphStory("Hello");

        var caret = StoryEditor.DeleteBackward(story, new CaretPosition(0, 0));

        Assert.Null(caret);
        Assert.Equal("Hello", story.Paragraphs[0].PlainText);
    }

    [Fact]
    public void DeleteBackward_AtParagraphStart_MergesIntoPreviousParagraph()
    {
        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "First" } } });
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "Second" } } });

        var caret = StoryEditor.DeleteBackward(story, new CaretPosition(1, 0));

        Assert.Single(story.Paragraphs);
        Assert.Equal("FirstSecond", story.Paragraphs[0].PlainText);
        Assert.Equal(new CaretPosition(0, 5), caret);
    }

    [Fact]
    public void DeleteForward_AtParagraphEnd_MergesNextParagraphIn()
    {
        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "First" } } });
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "Second" } } });

        StoryEditor.DeleteForward(story, new CaretPosition(0, 5));

        Assert.Single(story.Paragraphs);
        Assert.Equal("FirstSecond", story.Paragraphs[0].PlainText);
    }

    [Fact]
    public void InsertParagraphBreak_MidRun_SplitsIntoTwoParagraphsCarryingTheTail()
    {
        var story = OneParagraphStory("Hello world");

        var caret = StoryEditor.InsertParagraphBreak(story, new CaretPosition(0, 5));

        Assert.Equal(2, story.Paragraphs.Count);
        Assert.Equal("Hello", story.Paragraphs[0].PlainText);
        Assert.Equal(" world", story.Paragraphs[1].PlainText);
        Assert.Equal(new CaretPosition(1, 0), caret);
    }

    [Fact]
    public void CloneParagraphs_ProducesIndependentCopy()
    {
        var story = OneParagraphStory("Original");
        var clone = StoryEditor.CloneParagraphs(story.Paragraphs);

        story.Paragraphs[0].Runs[0].Text = "Changed";

        Assert.Equal("Original", clone[0].PlainText);
    }
}
