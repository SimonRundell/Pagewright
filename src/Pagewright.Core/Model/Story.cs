namespace Pagewright.Core.Model;

/// <summary>A span of text sharing one set of character overrides, within a <see cref="Paragraph"/>.</summary>
public sealed class Run
{
    public string Text { get; set; } = string.Empty;

    /// <summary>Overrides on top of the paragraph's default character style. Null fields fall through.</summary>
    public CharacterStyle? Overrides { get; set; }
}

/// <summary>One paragraph: a named style plus overrides, and the runs that make up its text.</summary>
public sealed class Paragraph
{
    public string? StyleName { get; set; }
    public ParagraphStyle? Overrides { get; set; }
    public List<Run> Runs { get; } = new();

    public string PlainText => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>
/// The text content that flows through one or a chain of linked <see cref="TextFrame"/>s.
/// A story is independent of any single frame so that frame linking (DESIGN.md section 8) can move
/// its overflow from one frame to the next without copying text.
/// </summary>
public sealed class Story
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public List<Paragraph> Paragraphs { get; } = new();
}
