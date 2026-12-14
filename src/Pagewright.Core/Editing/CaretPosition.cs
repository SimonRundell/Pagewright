namespace Pagewright.Core.Editing;

/// <summary>A caret's position within a story: a paragraph index plus a character offset into that paragraph's plain text (the concatenation of its runs), not into any one run.</summary>
public readonly record struct CaretPosition(int ParagraphIndex, int CharOffset);
