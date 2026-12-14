using System.Globalization;

namespace Pagewright.Import.Pub;

/// <summary>
/// Converts the unit-suffixed strings librevenge's <c>RVNGProperty::getStr()</c> produces (e.g.
/// "8.2677in", "39.0000pt", "0.0278in") into points, the unit Pagewright.Core stores everything
/// in (DESIGN.md section 5). Observed in the real corpus: geometry always comes as "in", font
/// sizes always as "pt" — but this handles every unit librevenge::RVNGUnit defines, since nothing
/// guarantees that holds for every Publisher file.
/// </summary>
internal static class LengthParsing
{
    private const double PointsPerInch = 72.0;
    private const double PointsPerCentimetre = PointsPerInch / 2.54;
    private const double PointsPerTwip = PointsPerInch / 1440.0;

    public static double? ToPoints(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var span = value.AsSpan().Trim();

        foreach (var (suffix, pointsPerUnit) in Units)
        {
            if (span.EndsWith(suffix, StringComparison.Ordinal))
            {
                var numberPart = span[..^suffix.Length];
                return double.TryParse(numberPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    ? n * pointsPerUnit
                    : null;
            }
        }

        // No recognised unit suffix: assume the value is already a plain number (e.g. a percentage
        // or an already-unitless property) and parse it as-is rather than guessing a unit.
        return double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : null;
    }

    private static readonly (string Suffix, double PointsPerUnit)[] Units =
    [
        ("in", PointsPerInch),
        ("pt", 1.0),
        ("cm", PointsPerCentimetre),
        ("twip", PointsPerTwip),
    ];
}
