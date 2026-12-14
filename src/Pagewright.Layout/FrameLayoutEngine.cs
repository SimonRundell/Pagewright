using Pagewright.Core.Model;
using Pagewright.Layout.Fonts;
using Pagewright.Layout.LineBreaking;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Pagewright.Layout;

/// <summary>
/// Lays a <see cref="Story"/> out into a single <see cref="TextFrame"/> (DESIGN.md section 8 /
/// section 9 spike 2): line breaking, HarfBuzz shaping, paragraph alignment, line/paragraph
/// spacing, indents, multi-column flow, overflow detection, and shrink-to-fit autofit.
///
/// Each <see cref="GlyphRun"/> is stamped with the paragraph and character range it came from, so
/// <see cref="TextHitTester"/> can map a click point to a caret position and back without this
/// engine needing to know anything about editing itself.
///
/// Deliberately out of scope for this first pass (see PROGRESS.md): flowing overflow into a
/// linked next frame (the caller gets a clean "it didn't all fit" signal and could re-run this
/// for the next frame in the chain, but nothing here follows <see cref="TextFrame.NextFrameId"/>
/// itself), tabs beyond a fixed stop interval, bullets/numbering, and drop caps.
/// </summary>
public sealed class FrameLayoutEngine
{
    private const double DefaultFontSizePt = 11.0;
    private const string DefaultFontName = "Calibri";
    private const double DefaultLineSpacing = 1.0;
    private const double TabStopPt = 36.0;
    private const double MinAutofitScale = 0.5;
    private const double AutofitStep = 0.05;

    private readonly Dictionary<nint, SKShaper> _shapers = new();

    public FrameLayoutResult Layout(Story story, TextFrame frame, StyleSheet? styleSheet = null, FontScheme? fontScheme = null)
    {
        if (frame.Autofit == AutofitMode.ShrinkOnOverflow)
        {
            FrameLayoutResult? last = null;
            for (var scale = 1.0; scale >= MinAutofitScale - 1e-9; scale -= AutofitStep)
            {
                last = LayoutAtScale(story, frame, styleSheet, fontScheme, scale);
                if (!last.Overflowed)
                {
                    return last;
                }
            }
            return last!;
        }

        return LayoutAtScale(story, frame, styleSheet, fontScheme, 1.0);
    }

    private FrameLayoutResult LayoutAtScale(Story story, TextFrame frame, StyleSheet? styleSheet, FontScheme? fontScheme, double fontScale)
    {
        var result = new FrameLayoutResult { AppliedFontScale = fontScale };
        var substitutions = new HashSet<(string, string)>();

        var contentWidth = Math.Max(0, frame.Width - frame.MarginLeftPt - frame.MarginRightPt);
        var contentHeight = Math.Max(0, frame.Height - frame.MarginTopPt - frame.MarginBottomPt);
        var columnCount = Math.Max(1, frame.ColumnCount);
        var columnWidth = Math.Max(0, (contentWidth - frame.ColumnGapPt * (columnCount - 1)) / columnCount);

        var column = 0;
        var y = 0.0;

        for (var paragraphIndex = 0; paragraphIndex < story.Paragraphs.Count; paragraphIndex++)
        {
            var paragraph = story.Paragraphs[paragraphIndex];
            var pStyle = ResolveParagraphStyle(paragraph, styleSheet);
            var tokens = Tokenize(paragraph, pStyle, fontScheme, fontScale, substitutions, paragraphIndex);

            y += pStyle.SpaceBeforePt ?? 0.0;

            var isFirstLineOfParagraph = true;
            var lineTokens = new List<Token>();
            var lineWidth = 0.0;

            void FlushLine(bool isLastLineOfParagraph)
            {
                // The last token on a line carries its word's own trailing space (every word does,
                // by construction in Tokenize) — drop just that space atom so it doesn't count
                // toward the line's visible width or get stretched by justify.
                if (lineTokens.Count > 0 && lineTokens[^1].HasTrailingSpace)
                {
                    lineTokens[^1].Atoms.RemoveAt(lineTokens[^1].Atoms.Count - 1);
                }
                lineWidth = lineTokens.Sum(t => t.Width);

                var indentLeft = pStyle.IndentLeftPt ?? 0.0;
                if (isFirstLineOfParagraph)
                {
                    indentLeft += pStyle.IndentFirstLinePt ?? 0.0;
                }
                var indentRight = pStyle.IndentRightPt ?? 0.0;
                var available = Math.Max(0, columnWidth - indentLeft - indentRight);

                var lineHeight = lineTokens.Count > 0
                    ? lineTokens.Max(t => t.LineHeight)
                    : DefaultFontSizePt * fontScale * 1.2;

                if (y + lineHeight > contentHeight)
                {
                    if (column + 1 < columnCount)
                    {
                        column++;
                        y = 0;
                    }
                    else
                    {
                        result.Overflowed = true;
                        lineTokens.Clear();
                        lineWidth = 0;
                        return;
                    }
                }

                if (lineTokens.Count > 0)
                {
                    var extraPerGap = 0.0;
                    if (pStyle.Alignment == ParagraphAlignment.Justify && !isLastLineOfParagraph)
                    {
                        var gaps = lineTokens.Count(t => t.HasTrailingSpace);
                        if (gaps > 0)
                        {
                            extraPerGap = Math.Max(0, available - lineWidth) / gaps;
                        }
                    }

                    var startX = (frame.MarginLeftPt + column * (columnWidth + frame.ColumnGapPt) + indentLeft) switch
                    {
                        var baseX when pStyle.Alignment == ParagraphAlignment.Centre => baseX + (available - lineWidth) / 2,
                        var baseX when pStyle.Alignment == ParagraphAlignment.Right => baseX + (available - lineWidth),
                        var baseX => baseX,
                    };

                    var ascent = lineTokens.Max(t => t.Ascent);
                    var line = new LaidOutLine
                    {
                        ColumnIndex = column,
                        X = frame.MarginLeftPt + column * (columnWidth + frame.ColumnGapPt),
                        Top = frame.MarginTopPt + y,
                        Height = lineHeight,
                        Baseline = frame.MarginTopPt + y + ascent,
                    };

                    var penX = (float)startX;
                    foreach (var token in lineTokens)
                    {
                        foreach (var atom in token.Atoms)
                        {
                            line.Runs.Add(atom.ToGlyphRun(penX));
                            penX += atom.Width;
                        }
                        if (token.HasTrailingSpace)
                        {
                            penX += (float)extraPerGap;
                        }
                    }

                    result.Lines.Add(line);
                    y += lineHeight;
                }

                lineTokens = new List<Token>();
                lineWidth = 0;
            }

            foreach (var token in tokens)
            {
                if (lineTokens.Count > 0 && lineWidth + token.Width > columnWidth - (pStyle.IndentLeftPt ?? 0) - (pStyle.IndentRightPt ?? 0) - (isFirstLineOfParagraph ? pStyle.IndentFirstLinePt ?? 0 : 0))
                {
                    FlushLine(false);
                    isFirstLineOfParagraph = false;
                    if (result.Overflowed)
                    {
                        return result;
                    }
                }

                lineTokens.Add(token);
                lineWidth += token.Width;

                if (token.MandatoryBreakAfter)
                {
                    FlushLine(false);
                    isFirstLineOfParagraph = false;
                    if (result.Overflowed)
                    {
                        return result;
                    }
                }
            }

            FlushLine(true);
            if (result.Overflowed)
            {
                return result;
            }

            y += pStyle.SpaceAfterPt ?? 0.0;
        }

        result.FontSubstitutions.AddRange(substitutions.Select(s => new FontSubstitution(s.Item1, s.Item2)));
        return result;
    }

    // --- tokenising: paragraph text -> line-breakable tokens, each already shaped ----------------

    private sealed class Atom
    {
        public required SKTypeface Typeface;
        public required float FontSizePt;
        public required DocColor Color;
        public required bool Underline;
        public required ushort[] GlyphIds;
        public required SKPoint[] Positions;
        public required float Width;
        public required bool IsSpace;
        public required int ParagraphIndex;
        public required int CharStart;
        public required int CharLength;

        public GlyphRun ToGlyphRun(float penX) => new()
        {
            Typeface = Typeface,
            FontSizePt = FontSizePt,
            Color = Color,
            Underline = Underline,
            GlyphIds = GlyphIds,
            Positions = Positions,
            Width = Width,
            PenX = penX,
            ParagraphIndex = ParagraphIndex,
            CharStart = CharStart,
            CharLength = CharLength,
        };
    }

    private sealed class Token
    {
        public required List<Atom> Atoms;
        public required bool MandatoryBreakAfter;
        public float Width => Atoms.Sum(a => a.Width);
        public float LineHeight;
        public float Ascent;

        /// <summary>True when this token's own trailing character is a single breakable space/tab
        /// (true for almost every word in wrapped prose) — this is the "gap" justify stretches.</summary>
        public bool HasTrailingSpace => Atoms.Count > 0 && Atoms[^1].IsSpace;
    }

    private List<Token> Tokenize(Paragraph paragraph, ParagraphStyle pStyle, FontScheme? fontScheme, double fontScale, HashSet<(string, string)> substitutions, int paragraphIndex)
    {
        var tokens = new List<Token>();
        if (paragraph.Runs.Count == 0)
        {
            return tokens;
        }

        var text = paragraph.PlainText;
        var breaks = SimpleLineBreaker.FindBreaks(text);

        // Map each character index in `text` to the run it came from.
        var runBoundaries = new List<int> { 0 };
        foreach (var run in paragraph.Runs)
        {
            runBoundaries.Add(runBoundaries[^1] + run.Text.Length);
        }

        var tokenStart = 0;
        foreach (var brk in breaks)
        {
            var tokenEnd = Math.Min(brk.Index, text.Length);
            if (tokenEnd <= tokenStart)
            {
                tokenStart = tokenEnd;
                continue;
            }

            // A trailing single space/tab is always its own atom, never fused by shaping with the
            // word before it — otherwise its width can't be isolated for end-of-line trimming or
            // justify stretch (HarfBuzz would shape "word " as one glyph run with no clean seam).
            var lastChar = text[tokenEnd - 1];
            var trailingSpaceAt = (lastChar is ' ' or '\t' && tokenEnd - 1 > tokenStart) ? tokenEnd - 1 : -1;

            var atoms = new List<Atom>();
            var cursor = tokenStart;
            while (cursor < tokenEnd)
            {
                var runIndex = runBoundaries.FindLastIndex(b => b <= cursor);
                runIndex = Math.Clamp(runIndex, 0, paragraph.Runs.Count - 1);
                var runEndInText = runBoundaries[runIndex + 1];
                var sliceEnd = Math.Min(tokenEnd, runEndInText);
                if (trailingSpaceAt >= 0 && cursor < trailingSpaceAt && sliceEnd > trailingSpaceAt)
                {
                    sliceEnd = trailingSpaceAt;
                }

                var run = paragraph.Runs[runIndex];
                var sliceText = text[cursor..sliceEnd];
                if (sliceText.Length > 0)
                {
                    atoms.Add(ShapeAtom(sliceText, run, pStyle, fontScheme, fontScale, substitutions, paragraphIndex, cursor));
                }
                cursor = sliceEnd;
            }

            var lineHeight = atoms.Count > 0 ? atoms.Max(a => NaturalLineHeight(a.Typeface, a.FontSizePt)) : (float)(DefaultFontSizePt * fontScale * 1.2);
            var ascent = atoms.Count > 0 ? atoms.Max(a => Ascent(a.Typeface, a.FontSizePt)) : lineHeight * 0.8f;

            tokens.Add(new Token
            {
                Atoms = atoms,
                MandatoryBreakAfter = brk.IsMandatory,
                LineHeight = (float)(lineHeight * (pStyle.LineSpacing ?? DefaultLineSpacing)),
                Ascent = ascent,
            });

            tokenStart = tokenEnd;
        }

        return tokens;
    }

    private Atom ShapeAtom(string text, Run run, ParagraphStyle pStyle, FontScheme? fontScheme, double fontScale, HashSet<(string, string)> substitutions, int paragraphIndex, int charStart)
    {
        var defaults = pStyle.DefaultCharacterStyle;
        var overrides = run.Overrides;

        var fontName = overrides?.FontName ?? defaults?.FontName ?? fontScheme?.BodyFont ?? DefaultFontName;
        var fontSizePt = (overrides?.FontSizePt ?? defaults?.FontSizePt ?? DefaultFontSizePt) * fontScale;
        var bold = overrides?.Bold ?? defaults?.Bold ?? false;
        var italic = overrides?.Italic ?? defaults?.Italic ?? false;
        var underline = overrides?.Underline ?? defaults?.Underline ?? false;
        var color = overrides?.Color ?? defaults?.Color ?? DocColor.Black;

        var resolution = FontResolver.Resolve(fontName, bold, italic);
        if (resolution.WasSubstituted)
        {
            substitutions.Add((resolution.RequestedName, resolution.ResolvedFamilyName));
        }

        // Tabs, and the bare CR Publisher writes as its own insertText call to mark a paragraph/
        // line break, don't shape meaningfully — HarfBuzz happily shapes a control character
        // through whatever .notdef glyph the font has for it, which Skia draws as a visible
        // "tofu" box. Give them a fixed advance (zero for CR/LF; one stop for tab) and no glyphs,
        // and mark them IsSpace so a trailing one is dropped by the same end-of-line trim that
        // handles an ordinary trailing space.
        if (text is "\t" or "\r" or "\n")
        {
            return new Atom
            {
                Typeface = resolution.Typeface,
                FontSizePt = (float)fontSizePt,
                Color = color,
                Underline = underline,
                GlyphIds = Array.Empty<ushort>(),
                Positions = Array.Empty<SKPoint>(),
                Width = text == "\t" ? (float)TabStopPt : 0f,
                IsSpace = true,
                ParagraphIndex = paragraphIndex,
                CharStart = charStart,
                CharLength = text.Length,
            };
        }

        using var font = new SKFont(resolution.Typeface, (float)fontSizePt);
        var shaper = GetShaper(resolution.Typeface);
        var shaped = shaper.Shape(text, font);

        return new Atom
        {
            Typeface = resolution.Typeface,
            FontSizePt = (float)fontSizePt,
            Color = color,
            Underline = underline,
            GlyphIds = shaped.Codepoints.Select(c => (ushort)c).ToArray(),
            Positions = shaped.Points,
            Width = shaped.Width,
            IsSpace = text == " ",
            ParagraphIndex = paragraphIndex,
            CharStart = charStart,
            CharLength = text.Length,
        };
    }

    private SKShaper GetShaper(SKTypeface typeface)
    {
        var handle = typeface.Handle;
        if (!_shapers.TryGetValue(handle, out var shaper))
        {
            shaper = new SKShaper(typeface);
            _shapers[handle] = shaper;
        }
        return shaper;
    }

    private static float NaturalLineHeight(SKTypeface typeface, float fontSizePt)
    {
        using var font = new SKFont(typeface, fontSizePt);
        var metrics = font.Metrics;
        return -metrics.Ascent + metrics.Descent + metrics.Leading;
    }

    private static float Ascent(SKTypeface typeface, float fontSizePt)
    {
        using var font = new SKFont(typeface, fontSizePt);
        return -font.Metrics.Ascent;
    }

    private static ParagraphStyle ResolveParagraphStyle(Paragraph paragraph, StyleSheet? styleSheet)
    {
        var named = !string.IsNullOrEmpty(paragraph.StyleName)
            ? styleSheet?.ParagraphStyles.FirstOrDefault(s => s.Name == paragraph.StyleName)
            : null;

        return new ParagraphStyle
        {
            Name = "(effective)",
            Alignment = paragraph.Overrides?.Alignment ?? named?.Alignment ?? ParagraphAlignment.Left,
            LineSpacing = paragraph.Overrides?.LineSpacing ?? named?.LineSpacing,
            SpaceBeforePt = paragraph.Overrides?.SpaceBeforePt ?? named?.SpaceBeforePt,
            SpaceAfterPt = paragraph.Overrides?.SpaceAfterPt ?? named?.SpaceAfterPt,
            IndentLeftPt = paragraph.Overrides?.IndentLeftPt ?? named?.IndentLeftPt,
            IndentRightPt = paragraph.Overrides?.IndentRightPt ?? named?.IndentRightPt,
            IndentFirstLinePt = paragraph.Overrides?.IndentFirstLinePt ?? named?.IndentFirstLinePt,
            DefaultCharacterStyle = paragraph.Overrides?.DefaultCharacterStyle ?? named?.DefaultCharacterStyle,
        };
    }
}
