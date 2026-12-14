namespace Pagewright.Core.Model;

/// <summary>
/// One thing the importer could not map faithfully. Shown to the user after opening a foreign file
/// (DESIGN.md section 6.2, step 4) — imports never fail silently.
/// </summary>
public sealed record ImportWarning(
    ImportWarningLevel Level,
    string Message,
    int? PageIndex = null,
    string? ObjectDescription = null);

/// <summary>The full set of warnings produced while importing one document, plus which known risk areas (section 6.3) were hit.</summary>
public sealed class ImportReport
{
    public List<ImportWarning> Warnings { get; } = new();

    /// <summary>Font names found in the source that had no exact match on this machine, mapped to the substitute chosen.</summary>
    public Dictionary<string, string> FontSubstitutions { get; } = new();

    public bool HasIssues => Warnings.Count > 0 || FontSubstitutions.Count > 0;
}
