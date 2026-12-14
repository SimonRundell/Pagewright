namespace Pagewright.Import.Pub;

/// <summary>
/// Thrown when the file could not be parsed at all (unsupported format, or the native bridge
/// itself failed) — as opposed to a file that parsed but has things <see cref="Pagewright.Core.Model.ImportReport"/>
/// should warn the user about, which is a successful <see cref="PubImporter.Import"/> with a
/// non-empty report, not an exception (DESIGN.md section 6.2: "never fail silently" is about
/// surfacing problems, not about treating every imperfection as fatal).
/// </summary>
public sealed class PubImportException : Exception
{
    public MspubImportStatus Status { get; }

    public PubImportException(MspubImportStatus status, string message) : base(message)
    {
        Status = status;
    }
}
