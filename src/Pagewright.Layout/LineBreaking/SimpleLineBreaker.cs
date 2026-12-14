namespace Pagewright.Layout.LineBreaking;

/// <summary>A point in a string after which a line may (or must) break.</summary>
public readonly record struct BreakOpportunity(int Index, bool IsMandatory);

/// <summary>
/// "UAX 14 basics" (DESIGN.md section 8), not the full Unicode Line Breaking Algorithm: break after
/// a space or tab (consumed, not rendered at line end), break after a hyphen between two letters or
/// digits (retained), and a mandatory break at a line feed. No evaluated MIT-licensed .NET library
/// covered this cleanly — the one close match (Uax14Net) only targets net10.0 and its linked
/// repository 404s, so its licensing can't be verified from source; written directly instead, and
/// scoped to what this corpus needs. Scripts with no spaces (CJK, Thai, ...) are out of scope: every
/// character in an unbroken run with no space/hyphen is treated as one unbreakable word, which is
/// wrong for those scripts but matches nothing worse than "doesn't wrap" for text this corpus doesn't
/// contain.
/// </summary>
public static class SimpleLineBreaker
{
    public static List<BreakOpportunity> FindBreaks(string text)
    {
        var result = new List<BreakOpportunity>();

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (c == '\n')
            {
                result.Add(new BreakOpportunity(i + 1, true));
            }
            else if (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))
            {
                result.Add(new BreakOpportunity(i + 1, true));
            }
            else if (c is ' ' or '\t')
            {
                result.Add(new BreakOpportunity(i + 1, false));
            }
            else if (c == '-' && i > 0 && i + 1 < text.Length &&
                     char.IsLetterOrDigit(text[i - 1]) && char.IsLetterOrDigit(text[i + 1]))
            {
                result.Add(new BreakOpportunity(i + 1, false));
            }
        }

        if (result.Count == 0 || result[^1].Index != text.Length)
        {
            result.Add(new BreakOpportunity(text.Length, false));
        }

        return result;
    }
}
