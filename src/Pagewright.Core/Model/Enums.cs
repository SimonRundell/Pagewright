namespace Pagewright.Core.Model;

/// <summary>Page orientation.</summary>
public enum Orientation
{
    Portrait,
    Landscape
}

/// <summary>How a text frame behaves when its story overflows the frame.</summary>
public enum AutofitMode
{
    None,
    ShrinkOnOverflow
}

/// <summary>How a picture is fitted within its frame's bounds.</summary>
public enum PictureFitMode
{
    None,
    Fill,
    Fit,
    Stretch,
    Tile
}

/// <summary>Flip applied to a picture independent of rotation.</summary>
[Flags]
public enum PictureFlip
{
    None = 0,
    Horizontal = 1,
    Vertical = 2
}

/// <summary>Paragraph horizontal alignment.</summary>
public enum ParagraphAlignment
{
    Left,
    Centre,
    Right,
    Justify
}

/// <summary>Preset vector shapes a <see cref="ShapeFrame"/> can hold without custom path data.</summary>
public enum PresetShapeKind
{
    Custom,
    Rectangle,
    RoundedRectangle,
    Ellipse,
    Triangle,
    Line,
    Arrow
}

/// <summary>Severity of an entry recorded while importing a foreign document.</summary>
public enum ImportWarningLevel
{
    Info,
    Approximated,
    Unsupported
}
