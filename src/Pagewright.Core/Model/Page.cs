namespace Pagewright.Core.Model;

/// <summary>A background layer (Publisher's master page): frames shown behind every page that references it.</summary>
public sealed class MasterPage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "Master A";
    public List<Frame> Frames { get; } = new();
}

/// <summary>
/// One page of a publication. Two-page spreads are modelled as two adjacent <see cref="Page"/> entries
/// in <see cref="Publication.Pages"/> that share a spread; the UI decides how to display that side by side.
/// </summary>
public sealed class Page
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? MasterPageId { get; set; }
    public List<Frame> Frames { get; } = new();

    /// <summary>Non-null and shared with the facing page when this page is part of a two-page spread.</summary>
    public Guid? SpreadId { get; set; }

    /// <summary>Drag-to-position alignment guides for this page (DESIGN.md section 9 phase 2); never rendered to PDF or print.</summary>
    public List<Guide> Guides { get; } = new();
}
