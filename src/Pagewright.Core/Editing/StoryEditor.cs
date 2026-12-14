using Pagewright.Core.Model;

namespace Pagewright.Core.Editing;

/// <summary>
/// Plain text-editing operations on a <see cref="Story"/>'s paragraphs and runs, addressed by
/// <see cref="CaretPosition"/>. Mutates the story's existing <see cref="Paragraph"/>/<see cref="Run"/>
/// objects in place, for live typing feedback while a frame is being edited — the caller (MainWindow)
/// is responsible for capturing a before/after snapshot and committing the net change through one
/// undo/redo command at the end of the edit session, the same pattern already used for frame move/
/// resize (DESIGN.md section 5: every mutation ends up going through the command manager).
///
/// A typed character always inherits the character style of the run it lands in — there's no way
/// yet to start a new run with different formatting mid-paragraph by typing (DESIGN.md's character-
/// formatting UI is a separate, not-yet-built phase 2 item).
/// </summary>
public static class StoryEditor
{
    public static CaretPosition InsertText(Story story, CaretPosition caret, string text)
    {
        if (text.Length == 0)
        {
            return caret;
        }

        var paragraph = story.Paragraphs[caret.ParagraphIndex];
        var (runIndex, offsetInRun) = LocateRun(paragraph, caret.CharOffset);
        EnsureRun(paragraph, ref runIndex, ref offsetInRun);

        var run = paragraph.Runs[runIndex];
        run.Text = run.Text.Insert(offsetInRun, text);
        return caret with { CharOffset = caret.CharOffset + text.Length };
    }

    /// <summary>Deletes the character before the caret, merging into the previous paragraph if the caret is at the start of its own. Returns null if there's nothing before the very start of the story.</summary>
    public static CaretPosition? DeleteBackward(Story story, CaretPosition caret)
    {
        if (caret.CharOffset > 0)
        {
            DeleteOneChar(story.Paragraphs[caret.ParagraphIndex], caret.CharOffset - 1);
            return caret with { CharOffset = caret.CharOffset - 1 };
        }

        if (caret.ParagraphIndex == 0)
        {
            return null;
        }

        var previous = story.Paragraphs[caret.ParagraphIndex - 1];
        var current = story.Paragraphs[caret.ParagraphIndex];
        var joinOffset = previous.PlainText.Length;
        previous.Runs.AddRange(current.Runs);
        story.Paragraphs.RemoveAt(caret.ParagraphIndex);
        return new CaretPosition(caret.ParagraphIndex - 1, joinOffset);
    }

    /// <summary>Deletes the character after the caret, merging the next paragraph in if the caret is at the end of its own. A no-op at the very end of the story.</summary>
    public static void DeleteForward(Story story, CaretPosition caret)
    {
        var paragraph = story.Paragraphs[caret.ParagraphIndex];
        if (caret.CharOffset < paragraph.PlainText.Length)
        {
            DeleteOneChar(paragraph, caret.CharOffset);
            return;
        }

        if (caret.ParagraphIndex + 1 >= story.Paragraphs.Count)
        {
            return;
        }

        var next = story.Paragraphs[caret.ParagraphIndex + 1];
        paragraph.Runs.AddRange(next.Runs);
        story.Paragraphs.RemoveAt(caret.ParagraphIndex + 1);
    }

    /// <summary>Splits the paragraph at the caret into two, carrying the tail of the split run (and every run after it) into the new paragraph.</summary>
    public static CaretPosition InsertParagraphBreak(Story story, CaretPosition caret)
    {
        var paragraph = story.Paragraphs[caret.ParagraphIndex];
        var (runIndex, offsetInRun) = LocateRun(paragraph, caret.CharOffset);

        var newParagraph = new Paragraph { StyleName = paragraph.StyleName, Overrides = paragraph.Overrides };

        if (runIndex < paragraph.Runs.Count)
        {
            var splitRun = paragraph.Runs[runIndex];
            var tailText = splitRun.Text[offsetInRun..];
            splitRun.Text = splitRun.Text[..offsetInRun];

            newParagraph.Runs.Add(new Run { Text = tailText, Overrides = splitRun.Overrides });
            for (var i = runIndex + 1; i < paragraph.Runs.Count; i++)
            {
                newParagraph.Runs.Add(paragraph.Runs[i]);
            }
            paragraph.Runs.RemoveRange(runIndex + 1, paragraph.Runs.Count - runIndex - 1);
        }

        story.Paragraphs.Insert(caret.ParagraphIndex + 1, newParagraph);
        return new CaretPosition(caret.ParagraphIndex + 1, 0);
    }

    /// <summary>Deep-clones paragraphs for an undo snapshot — Run/Paragraph are mutated in place while editing, so a plain list reference wouldn't capture the "before" state.</summary>
    public static List<Paragraph> CloneParagraphs(IEnumerable<Paragraph> paragraphs)
    {
        var clones = new List<Paragraph>();
        foreach (var paragraph in paragraphs)
        {
            var clone = new Paragraph { StyleName = paragraph.StyleName, Overrides = paragraph.Overrides };
            foreach (var run in paragraph.Runs)
            {
                clone.Runs.Add(new Run { Text = run.Text, Overrides = run.Overrides });
            }
            clones.Add(clone);
        }
        return clones;
    }

    /// <summary>Finds which run a paragraph-relative character offset falls in, and the offset within that run's own text. An offset at or past the last run resolves to (Runs.Count, 0) — including for a paragraph with no runs at all.</summary>
    private static (int RunIndex, int OffsetInRun) LocateRun(Paragraph paragraph, int charOffset)
    {
        var cursor = 0;
        for (var i = 0; i < paragraph.Runs.Count; i++)
        {
            var length = paragraph.Runs[i].Text.Length;
            if (charOffset <= cursor + length)
            {
                return (i, charOffset - cursor);
            }
            cursor += length;
        }
        return (paragraph.Runs.Count, 0);
    }

    /// <summary>If the located position is past the last run (including an empty paragraph with no runs), adds a fresh run so the keystroke has somewhere to go.</summary>
    private static void EnsureRun(Paragraph paragraph, ref int runIndex, ref int offsetInRun)
    {
        if (runIndex < paragraph.Runs.Count)
        {
            return;
        }

        paragraph.Runs.Add(new Run());
        runIndex = paragraph.Runs.Count - 1;
        offsetInRun = 0;
    }

    private static void DeleteOneChar(Paragraph paragraph, int charOffset)
    {
        var (runIndex, offsetInRun) = LocateRun(paragraph, charOffset);
        var run = paragraph.Runs[runIndex];
        run.Text = run.Text.Remove(offsetInRun, 1);
        if (run.Text.Length == 0 && paragraph.Runs.Count > 1)
        {
            paragraph.Runs.RemoveAt(runIndex);
        }
    }
}
