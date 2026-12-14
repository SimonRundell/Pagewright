namespace Pagewright.Core.Model;

/// <summary>
/// A horizontal or vertical alignment guide on one page (DESIGN.md section 9 phase 2's rulers/
/// guides) — a screen/editing aid only, never drawn by <c>PageRenderer</c>, so it never appears in a
/// PDF export or print. <see cref="Position"/> is points from the page's top edge when
/// <see cref="IsHorizontal"/> (the guide is a horizontal line, constraining a Y coordinate), or from
/// the page's left edge otherwise (a vertical line, constraining an X coordinate).
/// </summary>
public sealed class Guide
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public bool IsHorizontal { get; set; }
    public double Position { get; set; }
}
