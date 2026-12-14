namespace Pagewright.Core.Model;

/// <summary>A rectangle with no dependency on a UI or graphics library, used anywhere Core needs simple bounds.</summary>
public readonly record struct DocRectangle(double X, double Y, double Width, double Height);

/// <summary>
/// A vector path expressed without any dependency on the rendering library, so Pagewright.Core
/// does not need a reference to SkiaSharp. Pagewright.Render converts this to an SKPath.
/// Coordinates are in points, relative to the owning frame's top-left corner.
/// </summary>
public sealed class PathData
{
    public List<PathSegment> Segments { get; } = new();
}

public enum PathSegmentKind
{
    MoveTo,
    LineTo,
    CubicTo,
    Close
}

/// <summary>One segment of a <see cref="PathData"/>. Control1/Control2 are only meaningful for <see cref="PathSegmentKind.CubicTo"/>.</summary>
public readonly record struct PathSegment(
    PathSegmentKind Kind,
    double X = 0,
    double Y = 0,
    double Control1X = 0,
    double Control1Y = 0,
    double Control2X = 0,
    double Control2Y = 0);
