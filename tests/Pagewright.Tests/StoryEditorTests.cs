using System.Linq;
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

    [Fact]
    public void GetPlainText_WithinOneParagraph_ReturnsSubstring()
    {
        var story = OneParagraphStory("Hello world");

        Assert.Equal("lo wo", StoryEditor.GetPlainText(story, new CaretPosition(0, 3), new CaretPosition(0, 8)));

        // Order-independent: the two ends can be given either way round.
        Assert.Equal("lo wo", StoryEditor.GetPlainText(story, new CaretPosition(0, 8), new CaretPosition(0, 3)));
    }

    [Fact]
    public void GetPlainText_AcrossParagraphs_JoinsWithNewline()
    {
        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "First" } } });
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "Second" } } });

        var text = StoryEditor.GetPlainText(story, new CaretPosition(0, 2), new CaretPosition(1, 3));

        Assert.Equal("rst\nSec", text);
    }

    [Fact]
    public void DeleteRange_WithinOneParagraph_RemovesOnlyThatSpan()
    {
        var story = OneParagraphStory("Hello world");

        var caret = StoryEditor.DeleteRange(story, new CaretPosition(0, 5), new CaretPosition(0, 11));

        Assert.Equal("Hello", story.Paragraphs[0].PlainText);
        Assert.Equal(new CaretPosition(0, 5), caret);
    }

    [Fact]
    public void DeleteRange_AcrossParagraphs_MergesTheRemainingHalves()
    {
        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "First" } } });
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "Middle" } } });
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "Last" } } });

        // Deletes from "Fir|st" through "La|st", given end-before-start to prove order doesn't matter.
        var caret = StoryEditor.DeleteRange(story, new CaretPosition(2, 2), new CaretPosition(0, 3));

        Assert.Single(story.Paragraphs);
        Assert.Equal("First", story.Paragraphs[0].PlainText);
        Assert.Equal(new CaretPosition(0, 3), caret);
    }

    [Fact]
    public void ApplyCharacterStyle_SplitsRunsAtSelectionEdgesAndLeavesTextOutsideUntouched()
    {
        var story = OneParagraphStory("Hello world");

        StoryEditor.ApplyCharacterStyle(story, new CaretPosition(0, 2), new CaretPosition(0, 7), style => style.Bold = true);

        Assert.Equal("Hello world", story.Paragraphs[0].PlainText);
        var runs = story.Paragraphs[0].Runs;
        Assert.Equal(["He", "llo w", "orld"], runs.Select(r => r.Text));
        Assert.Null(runs[0].Overrides);
        Assert.True(runs[1].Overrides!.Bold);
        Assert.Null(runs[2].Overrides);
    }

    // A2: a run that already carries direct formatting (e.g. imported .pub text with its own font
    // size) must not have that CharacterStyle instance shared between the split pieces, or between
    // the live run and an undo snapshot taken before the edit — otherwise applying Bold to part of it
    // mutates the whole original run (and the "before" snapshot) in place.
    [Fact]
    public void ApplyCharacterStyle_OnRunWithExistingOverrides_DoesNotSpillToSplitSiblingOrBeforeSnapshot()
    {
        var story = OneParagraphStory("Hello world");
        story.Paragraphs[0].Runs[0].Overrides = new CharacterStyle { Name = "(direct formatting)", FontSizePt = 24 };
        var before = StoryEditor.CloneParagraphs(story.Paragraphs);

        StoryEditor.ApplyCharacterStyle(story, new CaretPosition(0, 0), new CaretPosition(0, 5), style => style.Bold = true);

        var runs = story.Paragraphs[0].Runs;
        Assert.Equal(["Hello", " world"], runs.Select(r => r.Text));
        Assert.True(runs[0].Overrides!.Bold);
        Assert.Equal(24, runs[0].Overrides!.FontSizePt);

        // The sibling split off from the same original run keeps the original formatting, untouched.
        Assert.Null(runs[1].Overrides!.Bold);
        Assert.Equal(24, runs[1].Overrides!.FontSizePt);

        // And the snapshot taken before the edit is still exactly as it was — not a reference to the
        // same CharacterStyle instance that just got mutated.
        Assert.Null(before[0].Runs[0].Overrides!.Bold);
        Assert.Equal(24, before[0].Runs[0].Overrides!.FontSizePt);
    }

    // A1: comparing only PlainText (the bug this replaces) would say nothing changed here, and a
    // caller using that to decide whether to push an undo command would silently discard the Bold.
    [Fact]
    public void ParagraphsEqual_FormattingOnlyChange_ReturnsFalseEvenThoughPlainTextIsIdentical()
    {
        var story = OneParagraphStory("Hello world");
        var before = StoryEditor.CloneParagraphs(story.Paragraphs);

        StoryEditor.ApplyCharacterStyle(story, new CaretPosition(0, 0), new CaretPosition(0, 5), style => style.Bold = true);

        Assert.Equal("Hello world", story.Paragraphs[0].PlainText);
        Assert.Equal(before[0].PlainText, story.Paragraphs[0].PlainText);
        Assert.False(StoryEditor.ParagraphsEqual(before, story.Paragraphs));
    }

    [Fact]
    public void ParagraphsEqual_NoChange_ReturnsTrue()
    {
        var story = OneParagraphStory("Hello world");
        var before = StoryEditor.CloneParagraphs(story.Paragraphs);

        Assert.True(StoryEditor.ParagraphsEqual(before, story.Paragraphs));
    }
}
