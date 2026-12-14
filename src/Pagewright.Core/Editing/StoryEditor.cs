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

            newParagraph.Runs.Add(new Run { Text = tailText, Overrides = splitRun.Overrides?.Clone() });
            for (var i = runIndex + 1; i < paragraph.Runs.Count; i++)
            {
                newParagraph.Runs.Add(paragraph.Runs[i]);
            }
            paragraph.Runs.RemoveRange(runIndex + 1, paragraph.Runs.Count - runIndex - 1);
        }

        story.Paragraphs.Insert(caret.ParagraphIndex + 1, newParagraph);
        return new CaretPosition(caret.ParagraphIndex + 1, 0);
    }

    /// <summary>Orders two caret positions so the first never comes after the second.</summary>
    public static (CaretPosition Start, CaretPosition End) Normalize(CaretPosition a, CaretPosition b)
    {
        if (a.ParagraphIndex != b.ParagraphIndex)
        {
            return a.ParagraphIndex < b.ParagraphIndex ? (a, b) : (b, a);
        }
        return a.CharOffset <= b.CharOffset ? (a, b) : (b, a);
    }

    /// <summary>The plain text between two caret positions (in either order), paragraphs joined with <c>\n</c> — for Copy/Cut.</summary>
    public static string GetPlainText(Story story, CaretPosition a, CaretPosition b)
    {
        var (start, end) = Normalize(a, b);
        if (start == end)
        {
            return string.Empty;
        }

        if (start.ParagraphIndex == end.ParagraphIndex)
        {
            return story.Paragraphs[start.ParagraphIndex].PlainText[start.CharOffset..end.CharOffset];
        }

        var sb = new System.Text.StringBuilder();
        sb.Append(story.Paragraphs[start.ParagraphIndex].PlainText[start.CharOffset..]);
        for (var i = start.ParagraphIndex + 1; i < end.ParagraphIndex; i++)
        {
            sb.Append('\n').Append(story.Paragraphs[i].PlainText);
        }
        sb.Append('\n').Append(story.Paragraphs[end.ParagraphIndex].PlainText[..end.CharOffset]);
        return sb.ToString();
    }

    /// <summary>Deletes everything between two caret positions (in either order), merging the paragraphs either end belonged to into one. Returns the (now collapsed) caret position — the range's start.</summary>
    public static CaretPosition DeleteRange(Story story, CaretPosition a, CaretPosition b)
    {
        var (start, end) = Normalize(a, b);
        if (start == end)
        {
            return start;
        }

        if (start.ParagraphIndex == end.ParagraphIndex)
        {
            RemoveRangeInParagraph(story.Paragraphs[start.ParagraphIndex], start.CharOffset, end.CharOffset);
            return start;
        }

        var startParagraph = story.Paragraphs[start.ParagraphIndex];
        var endParagraph = story.Paragraphs[end.ParagraphIndex];
        RemoveRangeInParagraph(startParagraph, start.CharOffset, startParagraph.PlainText.Length);
        RemoveRangeInParagraph(endParagraph, 0, end.CharOffset);
        startParagraph.Runs.AddRange(endParagraph.Runs);
        story.Paragraphs.RemoveRange(start.ParagraphIndex + 1, end.ParagraphIndex - start.ParagraphIndex);
        return start;
    }

    /// <summary>
    /// Applies a character-style change to everything between two caret positions (in either order),
    /// splitting runs at the range's edges first so the change never spills onto text outside it.
    /// </summary>
    public static void ApplyCharacterStyle(Story story, CaretPosition a, CaretPosition b, Action<CharacterStyle> apply)
    {
        var (start, end) = Normalize(a, b);
        if (start == end)
        {
            return;
        }

        for (var paragraphIndex = start.ParagraphIndex; paragraphIndex <= end.ParagraphIndex; paragraphIndex++)
        {
            var paragraph = story.Paragraphs[paragraphIndex];
            var from = paragraphIndex == start.ParagraphIndex ? start.CharOffset : 0;
            var to = paragraphIndex == end.ParagraphIndex ? end.CharOffset : paragraph.PlainText.Length;
            if (to <= from)
            {
                continue;
            }

            SplitRunAt(paragraph, from);
            SplitRunAt(paragraph, to);

            var fromRunIndex = LocateRunStartingAt(paragraph, from);
            var toRunIndex = to >= paragraph.PlainText.Length ? paragraph.Runs.Count : LocateRunStartingAt(paragraph, to);
            for (var runIndex = fromRunIndex; runIndex < toRunIndex; runIndex++)
            {
                var run = paragraph.Runs[runIndex];
                // Replace with a clone before mutating, even though SplitRunAt already clones on its
                // own — a run touched here might not have been split at all (already starting and
                // ending exactly on the range's edges), and could otherwise still be the same shared
                // CharacterStyle instance as a sibling run or an undo snapshot taken before this call.
                var overrides = run.Overrides?.Clone() ?? new CharacterStyle { Name = "(direct formatting)" };
                apply(overrides);
                run.Overrides = overrides;
            }
        }
    }

    /// <summary>
    /// The index of the run that starts exactly at <paramref name="charOffset"/>, assuming a run
    /// boundary already falls there (as <see cref="SplitRunAt"/> guarantees). <see cref="LocateRun"/>
    /// alone isn't enough here: at an exact boundary it resolves to the end of the *earlier* run
    /// (cref <see cref="LocateRun"/>'s own "at or past the last run" tie-break), not the start of the
    /// one after it, which is what a range's edge actually needs.
    /// </summary>
    private static int LocateRunStartingAt(Paragraph paragraph, int charOffset)
    {
        var (runIndex, offsetInRun) = LocateRun(paragraph, charOffset);
        return offsetInRun == 0 || runIndex >= paragraph.Runs.Count
            ? runIndex
            : runIndex + 1;
    }

    /// <summary>Splits the run straddling a character offset into two runs with identical overrides, so the offset falls exactly on a run boundary. A no-op if it already does.</summary>
    private static void SplitRunAt(Paragraph paragraph, int charOffset)
    {
        var (runIndex, offsetInRun) = LocateRun(paragraph, charOffset);
        if (runIndex >= paragraph.Runs.Count || offsetInRun == 0)
        {
            return;
        }

        var run = paragraph.Runs[runIndex];
        var tailText = run.Text[offsetInRun..];
        run.Text = run.Text[..offsetInRun];
        paragraph.Runs.Insert(runIndex + 1, new Run { Text = tailText, Overrides = run.Overrides?.Clone(), IsPageNumberField = run.IsPageNumberField });
    }

    private static void RemoveRangeInParagraph(Paragraph paragraph, int from, int to)
    {
        if (to <= from)
        {
            return;
        }

        // Deletes one character at a time via the existing single-char helper — simple and correct;
        // selections in an interactively-edited frame are never long enough for this to matter.
        for (var i = 0; i < to - from; i++)
        {
            DeleteOneChar(paragraph, from);
        }
    }

    /// <summary>
    /// True if two paragraph snapshots (e.g. a text-edit session's "before" and "after") have
    /// identical text <em>and</em> run-level character formatting. Comparing <see cref="Paragraph.PlainText"/>
    /// alone would miss a formatting-only edit — select a word, press Ctrl+B, change nothing else — and
    /// a caller that uses "did the text change" to decide whether to push an undo command would then
    /// silently discard that formatting.
    /// </summary>
    public static bool ParagraphsEqual(IReadOnlyList<Paragraph> a, IReadOnlyList<Paragraph> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].StyleName != b[i].StyleName || !RunsEqual(a[i].Runs, b[i].Runs))
            {
                return false;
            }
        }
        return true;
    }

    private static bool RunsEqual(IReadOnlyList<Run> a, IReadOnlyList<Run> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Text != b[i].Text ||
                a[i].IsPageNumberField != b[i].IsPageNumberField ||
                !CharacterStylesEqual(a[i].Overrides, b[i].Overrides))
            {
                return false;
            }
        }
        return true;
    }

    private static bool CharacterStylesEqual(CharacterStyle? a, CharacterStyle? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return a.Name == b.Name
            && a.BasedOn == b.BasedOn
            && a.FontName == b.FontName
            && a.FontSizePt == b.FontSizePt
            && a.Bold == b.Bold
            && a.Italic == b.Italic
            && a.Underline == b.Underline
            && a.Color == b.Color
            && a.Tracking == b.Tracking;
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
                clone.Runs.Add(new Run { Text = run.Text, Overrides = run.Overrides?.Clone(), IsPageNumberField = run.IsPageNumberField });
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
