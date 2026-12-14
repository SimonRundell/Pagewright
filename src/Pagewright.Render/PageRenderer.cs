using Pagewright.Core.Model;
using Pagewright.Layout;
using SkiaSharp;

namespace Pagewright.Render;

/// <summary>
/// Draws a <see cref="Page"/> onto any <see cref="SKCanvas"/> — screen, PDF page or print bitmap all go
/// through this one path so output matches across the three (DESIGN.md section 7).
/// </summary>
public sealed class PageRenderer
{
    private readonly FrameLayoutEngine _layoutEngine = new();
    private readonly List<Frame> _lastOverflowedFrames = [];

    /// <summary>
    /// Which text frames didn't fit all their text at the font scale actually used, from the most
    /// recent <see cref="Render"/> call — for a permanent "this frame is cut off" indicator, since
    /// frames don't auto-grow on their own (Publisher's own default behaviour too; only the actively-
    /// edited frame in <c>MainWindow</c> grows live while typing). Valid only until the next
    /// <see cref="Render"/> call.
    /// </summary>
    public IReadOnlyList<Frame> LastOverflowedFrames => _lastOverflowedFrames;

    /// <summary>
    /// Lays out every text frame once, purely to collect which requested font names got substituted
    /// (DESIGN.md section 8's "missing fonts" panel) — the layout engine already computes this as
    /// part of normal rendering, but discards it per paint call since rendering has to stay a
    /// side-effect-free pass over the page (section 7: one drawing path, repeated every frame).
    /// Call once after import, not from inside a render loop.
    /// </summary>
    public Dictionary<string, string> CollectFontSubstitutions(Publication publication)
    {
        var substitutions = new Dictionary<string, string>();

        foreach (var page in publication.Pages)
        {
            foreach (var frame in page.Frames)
            {
                if (frame is not TextFrame text || !publication.Stories.TryGetValue(text.StoryId, out var story))
                {
                    continue;
                }

                var layout = _layoutEngine.Layout(story, text, publication.Styles, publication.FontScheme);
                foreach (var sub in layout.FontSubstitutions)
                {
                    substitutions[sub.Requested] = sub.Resolved;
                }
            }
        }

        return substitutions;
    }

    /// <summary>Draws the page's master background (if any) followed by its own frames, in z-order.</summary>
    public void Render(SKCanvas canvas, Publication publication, Page page)
    {
        canvas.Clear(SKColors.White);
        _lastOverflowedFrames.Clear();
        var pageNumber = publication.Pages.IndexOf(page) + 1;

        if (page.MasterPageId is Guid masterId)
        {
            var master = publication.MasterPages.FirstOrDefault(m => m.Id == masterId);
            if (master is not null)
            {
                RenderFrames(canvas, publication, master.Frames, pageNumber);
            }
        }

        RenderFrames(canvas, publication, page.Frames, pageNumber);
    }

    /// <summary>
    /// Draws a master page's own frames in isolation, for the "edit this master" surface — there's no
    /// real page behind it, so any page-number field shows a placeholder page 1.
    /// </summary>
    public void RenderMasterPage(SKCanvas canvas, Publication publication, MasterPage master)
    {
        canvas.Clear(SKColors.White);
        _lastOverflowedFrames.Clear();
        RenderFrames(canvas, publication, master.Frames, pageNumber: 1);
    }

    private void RenderFrames(SKCanvas canvas, Publication publication, IReadOnlyList<Frame> frames, int pageNumber)
    {
        foreach (var frame in frames.OrderBy(f => f.ZOrder))
        {
            RenderFrame(canvas, publication, frame, pageNumber);
        }
    }

    private void RenderFrame(SKCanvas canvas, Publication publication, Frame frame, int pageNumber)
    {
        canvas.Save();

        var centerX = (float)(frame.X + frame.Width / 2);
        var centerY = (float)(frame.Y + frame.Height / 2);
        canvas.RotateDegrees((float)frame.RotationDegrees, centerX, centerY);

        switch (frame)
        {
            case ShapeFrame shape:
                RenderShape(canvas, shape);
                break;
            case LineFrame line:
                RenderLine(canvas, line);
                break;
            case PictureFrame picture:
                RenderPicture(canvas, publication, picture);
                break;
            case TextFrame text:
                RenderText(canvas, publication, text, pageNumber);
                break;
            case TableFrame table:
                RenderTablePlaceholder(canvas, table);
                break;
        }

        canvas.Restore();
    }

    private static SKRect FrameRect(Frame frame) =>
        new((float)frame.X, (float)frame.Y, (float)(frame.X + frame.Width), (float)(frame.Y + frame.Height));

    private static void RenderShape(SKCanvas canvas, ShapeFrame shape)
    {
        var rect = FrameRect(shape);

        using var path = shape.PresetKind switch
        {
            PresetShapeKind.Ellipse => EllipsePath(rect),
            PresetShapeKind.RoundedRectangle => RoundedRectPath(rect),
            PresetShapeKind.Triangle => TrianglePath(rect),
            PresetShapeKind.Custom when shape.CustomPath is not null => CustomPath(shape.CustomPath, shape.X, shape.Y),
            _ => RectPath(rect),
        };

        if (shape.Shadow.IsVisible)
        {
            using var shadowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ToSkColor(shape.Shadow.Color),
                ImageFilter = shape.Shadow.Blur > 0
                    ? SKImageFilter.CreateBlur((float)shape.Shadow.Blur, (float)shape.Shadow.Blur)
                    : null,
            };
            canvas.Save();
            canvas.Translate((float)shape.Shadow.OffsetX, (float)shape.Shadow.OffsetY);
            canvas.DrawPath(path, shadowPaint);
            canvas.Restore();
        }

        if (shape.Fill.IsVisible)
        {
            using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = ToSkColor(shape.Fill.Color) };
            canvas.DrawPath(path, fillPaint);
        }

        if (shape.Line.IsVisible)
        {
            using var strokePaint = BuildStrokePaint(shape.Line);
            canvas.DrawPath(path, strokePaint);
        }
    }

    private static void RenderLine(SKCanvas canvas, LineFrame line)
    {
        using var paint = BuildStrokePaint(line.Line);
        canvas.DrawLine((float)line.StartX, (float)line.StartY, (float)line.EndX, (float)line.EndY, paint);
    }

    /// <summary>
    /// Draws a picture frame's image respecting its fit mode, crop rectangle and flip (DESIGN.md
    /// section 9 phase 2's picture frame editing). Every imported .pub frame is stamped Stretch by
    /// PubImporter — its bounds already encode exactly where Publisher placed the image, so Fit/Fill/
    /// None/crop only matter for images the user inserts or replaces directly; changing this renderer
    /// to honour them doesn't change how any imported document looks.
    /// </summary>
    private static void RenderPicture(SKCanvas canvas, Publication publication, PictureFrame picture)
    {
        var rect = FrameRect(picture);

        if (!publication.Media.TryGetValue(picture.MediaId, out var media) || media.Bytes.Length == 0)
        {
            DrawPicturePlaceholder(canvas, rect);
            return;
        }

        using var data = SKData.CreateCopy(media.Bytes);
        using var bitmap = SKBitmap.Decode(data);
        if (bitmap is null)
        {
            DrawPicturePlaceholder(canvas, rect);
            return;
        }

        var sourceRect = picture.CropRectangle is { } crop
            ? SKRect.Create((float)crop.X, (float)crop.Y, (float)crop.Width, (float)crop.Height)
            : SKRect.Create(0, 0, bitmap.Width, bitmap.Height);

        var destRect = FitRect(rect, sourceRect, picture.FitMode);

        canvas.Save();
        canvas.ClipRect(rect);

        if (picture.Flip != PictureFlip.None)
        {
            canvas.Translate(destRect.MidX, destRect.MidY);
            canvas.Scale(
                (picture.Flip & PictureFlip.Horizontal) != 0 ? -1f : 1f,
                (picture.Flip & PictureFlip.Vertical) != 0 ? -1f : 1f);
            canvas.Translate(-destRect.MidX, -destRect.MidY);
        }

        // Mitchell cubic resampling, not the default nearest/bilinear: most embedded media is
        // downscaled a lot (a full-resolution photo or screenshot into a page-sized frame), and
        // the fidelity tool (tools/CorpusRunner) showed the default sampling visibly softer/
        // noisier than Publisher's own PDF output on fine detail (small table text, thin grid
        // lines) at matching DPI.
        canvas.DrawBitmap(bitmap, sourceRect, destRect, new SKSamplingOptions(SKCubicResampler.Mitchell));
        canvas.Restore();
    }

    /// <summary>Where the (possibly cropped) source rect lands inside the frame, for each <see cref="PictureFitMode"/>.</summary>
    private static SKRect FitRect(SKRect frameRect, SKRect sourceRect, PictureFitMode fitMode)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            return frameRect;
        }

        switch (fitMode)
        {
            case PictureFitMode.None:
                return SKRect.Create(frameRect.Left, frameRect.Top, sourceRect.Width, sourceRect.Height);

            case PictureFitMode.Fill:
            {
                var scale = Math.Max(frameRect.Width / sourceRect.Width, frameRect.Height / sourceRect.Height);
                return CenteredRect(frameRect, sourceRect.Width * scale, sourceRect.Height * scale);
            }

            case PictureFitMode.Fit:
            {
                var scale = Math.Min(frameRect.Width / sourceRect.Width, frameRect.Height / sourceRect.Height);
                return CenteredRect(frameRect, sourceRect.Width * scale, sourceRect.Height * scale);
            }

            case PictureFitMode.Stretch:
            default:
                return frameRect;
        }
    }

    private static SKRect CenteredRect(SKRect frameRect, float width, float height) =>
        SKRect.Create(frameRect.MidX - width / 2, frameRect.MidY - height / 2, width, height);

    private static void DrawPicturePlaceholder(SKCanvas canvas, SKRect rect)
    {
        using var placeholderPaint = new SKPaint { Style = SKPaintStyle.Stroke, Color = SKColors.Gray, StrokeWidth = 1 };
        canvas.DrawRect(rect, placeholderPaint);
        canvas.DrawLine(rect.Left, rect.Top, rect.Right, rect.Bottom, placeholderPaint);
        canvas.DrawLine(rect.Right, rect.Top, rect.Left, rect.Bottom, placeholderPaint);
    }

    /// <summary>Real shaped layout via <see cref="FrameLayoutEngine"/> (DESIGN.md section 8).</summary>
    private void RenderText(SKCanvas canvas, Publication publication, TextFrame frame, int pageNumber)
    {
        var rect = FrameRect(frame);

        if (frame.Fill.IsVisible)
        {
            using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = ToSkColor(frame.Fill.Color) };
            canvas.DrawRect(rect, fillPaint);
        }

        if (publication.Stories.TryGetValue(frame.StoryId, out var story))
        {
            var layout = _layoutEngine.Layout(WithPageNumberSubstituted(story, pageNumber), frame, publication.Styles, publication.FontScheme);
            if (layout.Overflowed)
            {
                _lastOverflowedFrames.Add(frame);
            }

            canvas.Save();
            canvas.Translate((float)frame.X, (float)frame.Y);
            foreach (var line in layout.Lines)
            {
                foreach (var run in line.Runs)
                {
                    DrawGlyphRun(canvas, run, (float)line.Baseline);
                }
            }
            canvas.Restore();
        }

        if (frame.Line.IsVisible)
        {
            using var strokePaint = BuildStrokePaint(frame.Line);
            canvas.DrawRect(rect, strokePaint);
        }
    }

    /// <summary>
    /// Returns <paramref name="story"/> unchanged unless it contains a page-number field, in which
    /// case it returns a transient clone with that run's text set to <paramref name="pageNumber"/> —
    /// the stored story is never mutated, since the very same master story is rendered again with a
    /// different number for every other page that uses it.
    /// </summary>
    private static Story WithPageNumberSubstituted(Story story, int pageNumber)
    {
        if (!story.Paragraphs.Any(p => p.Runs.Any(r => r.IsPageNumberField)))
        {
            return story;
        }

        var clone = new Story();
        foreach (var paragraph in story.Paragraphs)
        {
            var clonedParagraph = new Paragraph { StyleName = paragraph.StyleName, Overrides = paragraph.Overrides };
            foreach (var run in paragraph.Runs)
            {
                clonedParagraph.Runs.Add(new Run
                {
                    Text = run.IsPageNumberField ? pageNumber.ToString() : run.Text,
                    Overrides = run.Overrides,
                });
            }
            clone.Paragraphs.Add(clonedParagraph);
        }
        return clone;
    }

    private static void DrawGlyphRun(SKCanvas canvas, GlyphRun run, float baseline)
    {
        if (run.GlyphIds.Length == 0)
        {
            return;
        }

        using var font = new SKFont(run.Typeface, run.FontSizePt);
        using var paint = new SKPaint { IsAntialias = true, Color = ToSkColor(run.Color) };

        var builder = new SKTextBlobBuilder();
        builder.AddPositionedRun(run.GlyphIds, font, run.Positions);

        using var blob = builder.Build();
        canvas.DrawText(blob, run.PenX, baseline, paint);

        if (run.Underline)
        {
            using var underlinePaint = new SKPaint { IsAntialias = true, Color = ToSkColor(run.Color), StrokeWidth = Math.Max(1f, run.FontSizePt / 14f) };
            var underlineY = baseline + run.FontSizePt * 0.1f;
            canvas.DrawLine(run.PenX, underlineY, run.PenX + run.Width, underlineY, underlinePaint);
        }
    }

    private static void RenderTablePlaceholder(SKCanvas canvas, TableFrame table)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, Color = SKColors.DarkGray, StrokeWidth = 1 };
        canvas.DrawRect(FrameRect(table), paint);
    }

    private static SKPaint BuildStrokePaint(Line line)
    {
        var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            Color = ToSkColor(line.Color),
            StrokeWidth = (float)line.Weight,
        };

        if (line.DashPattern.Count > 0)
        {
            var intervals = line.DashPattern.Select(d => (float)d).ToArray();
            if (intervals.Length % 2 != 0)
            {
                intervals = intervals.Concat(intervals).ToArray();
            }

            paint.PathEffect = SKPathEffect.CreateDash(intervals, 0);
        }

        return paint;
    }

    private static SKColor ToSkColor(DocColor c) => new(c.R, c.G, c.B, c.A);

    private static SKPath RectPath(SKRect rect)
    {
        var path = new SKPath();
        path.AddRect(rect);
        return path;
    }

    private static SKPath EllipsePath(SKRect rect)
    {
        var path = new SKPath();
        path.AddOval(rect);
        return path;
    }

    private static SKPath RoundedRectPath(SKRect rect)
    {
        var path = new SKPath();
        var radius = Math.Min(rect.Width, rect.Height) * 0.12f;
        path.AddRoundRect(rect, radius, radius);
        return path;
    }

    /// <summary>Isoceles triangle inscribed in the frame's bounding rect — apex at top-centre, base along the bottom edge.</summary>
    private static SKPath TrianglePath(SKRect rect)
    {
        var path = new SKPath();
        path.MoveTo(rect.MidX, rect.Top);
        path.LineTo(rect.Right, rect.Bottom);
        path.LineTo(rect.Left, rect.Bottom);
        path.Close();
        return path;
    }

    private static SKPath CustomPath(PathData data, double offsetX, double offsetY)
    {
        var path = new SKPath();
        foreach (var segment in data.Segments)
        {
            switch (segment.Kind)
            {
                case PathSegmentKind.MoveTo:
                    path.MoveTo((float)(offsetX + segment.X), (float)(offsetY + segment.Y));
                    break;
                case PathSegmentKind.LineTo:
                    path.LineTo((float)(offsetX + segment.X), (float)(offsetY + segment.Y));
                    break;
                case PathSegmentKind.CubicTo:
                    path.CubicTo(
                        (float)(offsetX + segment.Control1X), (float)(offsetY + segment.Control1Y),
                        (float)(offsetX + segment.Control2X), (float)(offsetY + segment.Control2Y),
                        (float)(offsetX + segment.X), (float)(offsetY + segment.Y));
                    break;
                case PathSegmentKind.Close:
                    path.Close();
                    break;
            }
        }

        return path;
    }
}
