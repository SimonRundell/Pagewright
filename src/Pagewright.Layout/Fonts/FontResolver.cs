using SkiaSharp;

namespace Pagewright.Layout.Fonts;

/// <summary>
/// The result of resolving a document font name to an actual installed typeface (DESIGN.md
/// section 8's "exact name, then substitution, then fallback" chain). <see cref="WasSubstituted"/>
/// is true whenever what's used isn't exactly what was asked for, so callers can surface it
/// rather than substituting silently.
/// </summary>
public sealed record FontResolution(SKTypeface Typeface, string RequestedName, string ResolvedFamilyName, bool WasSubstituted);

/// <summary>
/// Resolves a font name from an imported document to an <see cref="SKTypeface"/>. This is the
/// "exact name, then fallback" half of section 8; the user-editable substitution table in
/// `.config.json` and the "missing fonts" panel are phase-1 editor UI, not built yet — see
/// PROGRESS.md.
/// </summary>
public static class FontResolver
{
    private const string FallbackFamily = "Calibri";

    public static FontResolution Resolve(string? requestedName, bool bold, bool italic)
    {
        var style = new SKFontStyle(
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

        if (!string.IsNullOrWhiteSpace(requestedName))
        {
            var matched = SKFontManager.Default.MatchFamily(requestedName, style);
            if (matched is not null)
            {
                var exact = string.Equals(matched.FamilyName, requestedName, StringComparison.OrdinalIgnoreCase);
                return new FontResolution(matched, requestedName, matched.FamilyName, !exact);
            }
        }

        var fallback = SKFontManager.Default.MatchFamily(FallbackFamily, style) ?? SKTypeface.Default;
        return new FontResolution(fallback, requestedName ?? "(none)", fallback.FamilyName, true);
    }
}
