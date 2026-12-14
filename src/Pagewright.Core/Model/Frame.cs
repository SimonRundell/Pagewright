using System.Text.Json.Serialization;

namespace Pagewright.Core.Model;

/// <summary>
/// Something positioned on a <see cref="Page"/>: text, a picture, a shape, a line, or (phase 3) a table.
/// All geometry is in points, unrotated, measured from the page's top-left corner (DESIGN.md section 5).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "frameType")]
[JsonDerivedType(typeof(TextFrame), "text")]
[JsonDerivedType(typeof(PictureFrame), "picture")]
[JsonDerivedType(typeof(ShapeFrame), "shape")]
[JsonDerivedType(typeof(LineFrame), "line")]
[JsonDerivedType(typeof(TableFrame), "table")]
public abstract class Frame
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>Clockwise rotation in degrees about the frame's centre.</summary>
    public double RotationDegrees { get; set; }

    /// <summary>Paint order among sibling frames on the same page; higher draws on top.</summary>
    public int ZOrder { get; set; }

    public bool IsLocked { get; set; }

    /// <summary>Frames sharing a non-null group id move and resize together under one user action.</summary>
    public Guid? GroupId { get; set; }

    public Fill Fill { get; set; } = new();
    public Line Line { get; set; } = new();
    public Shadow Shadow { get; set; } = new();
}

/// <summary>A frame that holds a <see cref="Story"/>, optionally linked to the next/previous frame in the chain it flows through.</summary>
public sealed class TextFrame : Frame
{
    public required Guid StoryId { get; set; }

    public int ColumnCount { get; set; } = 1;
    public double ColumnGapPt { get; set; } = 10.0;

    public double MarginLeftPt { get; set; }
    public double MarginTopPt { get; set; }
    public double MarginRightPt { get; set; }
    public double MarginBottomPt { get; set; }

    public AutofitMode Autofit { get; set; } = AutofitMode.None;

    /// <summary>Next frame the story's overflow continues into, if this frame is part of a link chain.</summary>
    public Guid? NextFrameId { get; set; }

    /// <summary>Previous frame in the link chain, if any.</summary>
    public Guid? PreviousFrameId { get; set; }
}

/// <summary>A frame that displays an image from the publication's media table.</summary>
public sealed class PictureFrame : Frame
{
    public required Guid MediaId { get; set; }

    /// <summary>Crop rectangle in the source image's own pixel space; null means uncropped.</summary>
    public DocRectangle? CropRectangle { get; set; }

    public PictureFitMode FitMode { get; set; } = PictureFitMode.Fit;
    public PictureFlip Flip { get; set; } = PictureFlip.None;

    /// <summary>Accessibility text (DESIGN.md section 9, phase 4).</summary>
    public string? AltText { get; set; }
}

/// <summary>A preset or custom vector shape, optionally carrying its own text (Publisher's "text in a shape").</summary>
public sealed class ShapeFrame : Frame
{
    public PresetShapeKind PresetKind { get; set; } = PresetShapeKind.Rectangle;

    /// <summary>Only used when <see cref="PresetKind"/> is <see cref="PresetShapeKind.Custom"/>.</summary>
    public PathData? CustomPath { get; set; }

    public Guid? StoryId { get; set; }
}

/// <summary>A straight or multi-point line with optional arrowheads, independent of <see cref="ShapeFrame"/>.</summary>
public sealed class LineFrame : Frame
{
    public double StartX { get; set; }
    public double StartY { get; set; }
    public double EndX { get; set; }
    public double EndY { get; set; }

    public bool StartArrow { get; set; }
    public bool EndArrow { get; set; }
}

/// <summary>Phase 3 stub: reserved so the frame hierarchy and serialisation shape are stable before tables are implemented.</summary>
public sealed class TableFrame : Frame
{
    public int RowCount { get; set; }
    public int ColumnCount { get; set; }
}
