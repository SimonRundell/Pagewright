using Pagewright.Core.Model;
using SkiaSharp;

namespace Pagewright.Layout;

/// <summary>
/// One shaped run of glyphs within a <see cref="LaidOutLine"/>: everything a renderer needs to
/// build an <c>SKTextBlob</c> and draw it, with no further shaping or measurement required.
/// </summary>
public sealed class GlyphRun
{
    public required SKTypeface Typeface { get; init; }
    public required float FontSizePt { get; init; }
    public required DocColor Color { get; init; }
    public required bool Underline { get; init; }

    /// <summary>Glyph ids, as produced by HarfBuzz shaping — not Unicode codepoints.</summary>
    public required ushort[] GlyphIds { get; init; }

    /// <summary>Per-glyph position, relative to this run's own origin (0,0), in points.</summary>
    public required SKPoint[] Positions { get; init; }

    /// <summary>This run's horizontal advance, before any justify stretch is applied by the caller.</summary>
    public required float Width { get; init; }

    /// <summary>X offset of this run's origin from the line's left edge, in points.</summary>
    public required float PenX { get; init; }

    /// <summary>
    /// Which paragraph this glyph run's text came from, and its character range within that
    /// paragraph's <see cref="Core.Model.Paragraph.PlainText"/> — not stamped for rendering, only for
    /// caret placement and hit-testing (<see cref="TextHitTester"/>). Assumes one glyph per character
    /// (true for ordinary Latin text; diverges only for true multi-character ligatures, which this
    /// app's default fonts and HarfBuzz feature set don't normally produce).
    /// </summary>
    public required int ParagraphIndex { get; init; }

    public required int CharStart { get; init; }
    public required int CharLength { get; init; }
}

/// <summary>One laid-out line, in frame-local points (origin at the frame's own top-left corner).</summary>
public sealed class LaidOutLine
{
    public int ColumnIndex { get; init; }
    public double X { get; init; }
    public double Top { get; init; }
    public double Height { get; init; }
    public double Baseline { get; init; }
    public List<GlyphRun> Runs { get; } = new();
}

/// <summary>A font substitution made while laying out a frame (DESIGN.md section 8 — never silent).</summary>
public sealed record FontSubstitution(string Requested, string Resolved);

/// <summary>The result of laying out one <see cref="Core.Model.TextFrame"/>'s story.</summary>
public sealed class FrameLayoutResult
{
    public List<LaidOutLine> Lines { get; } = new();

    /// <summary>True if the story didn't all fit in this frame at the font scale actually used.</summary>
    public bool Overflowed { get; set; }

    /// <summary>1.0 unless <see cref="AutofitMode.ShrinkOnOverflow"/> kicked in.</summary>
    public double AppliedFontScale { get; set; } = 1.0;

    public List<FontSubstitution> FontSubstitutions { get; } = new();
}
