namespace Pagewright.Core.Model;

/// <summary>An RGBA colour stored as 0-255 components. Documents have no ICC/CMYK handling (out of scope).</summary>
public readonly record struct DocColor(byte R, byte G, byte B, byte A = 255)
{
    public static readonly DocColor Black = new(0, 0, 0);
    public static readonly DocColor White = new(255, 255, 255);
    public static readonly DocColor Transparent = new(0, 0, 0, 0);
}

/// <summary>Fill applied to a frame or shape. Phase 1/2 supports solid only; gradients are a later addition.</summary>
public sealed class Fill
{
    public bool IsVisible { get; set; } = true;
    public DocColor Color { get; set; } = DocColor.White;
}

/// <summary>Outline/stroke applied to a frame, shape or line.</summary>
public sealed class Line
{
    public bool IsVisible { get; set; }
    public DocColor Color { get; set; } = DocColor.Black;

    /// <summary>Stroke weight in points.</summary>
    public double Weight { get; set; } = 1.0;

    /// <summary>Dash pattern lengths in points; empty means a solid line.</summary>
    public IReadOnlyList<double> DashPattern { get; set; } = Array.Empty<double>();
}

/// <summary>A simple drop shadow, matching Publisher's basic (non-perspective) shadow.</summary>
public sealed class Shadow
{
    public bool IsVisible { get; set; }
    public DocColor Color { get; set; } = new DocColor(0, 0, 0, 128);
    public double OffsetX { get; set; } = 3.0;
    public double OffsetY { get; set; } = 3.0;
    public double Blur { get; set; }
}

/// <summary>Named character-level formatting, inherited through <see cref="BasedOn"/>.</summary>
public sealed class CharacterStyle
{
    public required string Name { get; set; }
    public string? BasedOn { get; set; }

    /// <summary>Font name as written in the source document; resolved later (see DESIGN.md section 8).</summary>
    public string? FontName { get; set; }

    public double? FontSizePt { get; set; }
    public bool? Bold { get; set; }
    public bool? Italic { get; set; }
    public bool? Underline { get; set; }
    public DocColor? Color { get; set; }

    /// <summary>Extra space between characters, in points.</summary>
    public double? Tracking { get; set; }

    /// <summary>
    /// A shallow copy, independent of this instance — every field here is a value type or an
    /// immutable string, so this is enough to stop a run's overrides being shared by reference with
    /// another run (e.g. after <see cref="Pagewright.Core.Editing.StoryEditor"/> splits a run, or takes an undo
    /// snapshot), which would otherwise let a later in-place edit to one run's overrides silently
    /// change the other's too.
    /// </summary>
    public CharacterStyle Clone() => new()
    {
        Name = Name,
        BasedOn = BasedOn,
        FontName = FontName,
        FontSizePt = FontSizePt,
        Bold = Bold,
        Italic = Italic,
        Underline = Underline,
        Color = Color,
        Tracking = Tracking,
    };
}

/// <summary>Named paragraph-level formatting, inherited through <see cref="BasedOn"/>.</summary>
public sealed class ParagraphStyle
{
    public required string Name { get; set; }
    public string? BasedOn { get; set; }

    public ParagraphAlignment? Alignment { get; set; }

    /// <summary>Line spacing as a multiple of the font's natural line height. Null means "use font default".</summary>
    public double? LineSpacing { get; set; }

    public double? SpaceBeforePt { get; set; }
    public double? SpaceAfterPt { get; set; }
    public double? IndentLeftPt { get; set; }
    public double? IndentRightPt { get; set; }
    public double? IndentFirstLinePt { get; set; }

    /// <summary>Default run formatting for text in a paragraph of this style.</summary>
    public CharacterStyle? DefaultCharacterStyle { get; set; }
}

/// <summary>The named paragraph and character styles defined in a publication, plus Publisher-style colour and font schemes.</summary>
public sealed class StyleSheet
{
    public List<ParagraphStyle> ParagraphStyles { get; } = new();
    public List<CharacterStyle> CharacterStyles { get; } = new();
}

/// <summary>A Publisher-style named colour scheme: a handful of roles mapped to colours, applied document-wide.</summary>
public sealed class ColorScheme
{
    public required string Name { get; set; }
    public Dictionary<string, DocColor> Roles { get; } = new();
}

/// <summary>A Publisher-style named font scheme: heading and body fonts applied document-wide.</summary>
public sealed class FontScheme
{
    public required string Name { get; set; }
    public string HeadingFont { get; set; } = "Calibri";
    public string BodyFont { get; set; } = "Calibri";
}
