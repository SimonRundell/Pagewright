namespace Pagewright.Core.Model;

/// <summary>Metadata that describes a publication without affecting layout.</summary>
public sealed class DocumentMetadata
{
    public string? Title { get; set; }
    public string? Author { get; set; }
    public DateTimeOffset? CreatedUtc { get; set; }
    public DateTimeOffset? ModifiedUtc { get; set; }

    /// <summary>Set when the publication was imported, naming the source format and its path/name, for the UI title bar and import report.</summary>
    public string? ImportedFrom { get; set; }
}

/// <summary>
/// The root of the document model (DESIGN.md section 5). Everything a user opens, edits and saves as
/// a .pgw file is reachable from here. All sizes are in points.
/// </summary>
public sealed class Publication
{
    public double PageWidthPt { get; set; } = 595;   // A4 Portrait default; callers apply a page-size preset.
    public double PageHeightPt { get; set; } = 842;
    public Orientation Orientation { get; set; } = Orientation.Portrait;

    public List<Page> Pages { get; } = new();
    public List<MasterPage> MasterPages { get; } = new();
    public Dictionary<Guid, Story> Stories { get; } = new();
    public Dictionary<Guid, MediaItem> Media { get; } = new();

    public StyleSheet Styles { get; set; } = new();
    public ColorScheme? ColorScheme { get; set; }
    public FontScheme? FontScheme { get; set; }

    public DocumentMetadata Metadata { get; set; } = new();

    /// <summary>Non-null when this publication was produced by <c>PubImporter</c>; null for a publication created from scratch.</summary>
    public ImportReport? ImportReport { get; set; }
}
