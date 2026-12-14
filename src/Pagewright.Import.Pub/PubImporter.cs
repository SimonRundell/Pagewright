using System.Globalization;
using System.Text.Json;
using Pagewright.Core.Model;

namespace Pagewright.Import.Pub;

/// <summary>
/// Maps the native bridge's JSON command stream onto a <see cref="Publication"/> (DESIGN.md
/// section 6.2). libmspub/librevenge give us a flattened "draw this" stream, not a semantic
/// model, so this reconstructs frames and stories from call sequence and state (the current
/// "pen" set by the last <c>setStyle</c>, the paragraph/span currently open), the same way any
/// consumer of a librevenge painter interface has to. Known fidelity risks (section 6.3) and
/// anything this mapper doesn't recognise go into the returned <see cref="ImportReport"/> rather
/// than being dropped silently.
/// </summary>
public static class PubImporter
{
    public static Publication Import(byte[] data)
    {
        var result = MspubBridge.Import(data);
        if (!result.Succeeded)
        {
            throw new PubImportException(result.Status, result.Error ?? $"mspub_import failed with status {result.Status}");
        }

        using var doc = JsonDocument.Parse(result.Json!);
        return new ImportSession().Run(doc.RootElement.GetProperty("calls"));
    }

    /// <summary>Per-import mutable state. A new instance per call to <see cref="Import"/> so nothing is shared across calls.</summary>
    private sealed class ImportSession
    {
        private readonly Publication _publication = new();
        private readonly ImportReport _report = new();

        private Dictionary<string, string?> _currentStyle = new();
        private Page? _currentPage;
        private int _pageIndex = -1;
        private int _nextZOrder;

        private Story? _currentStory;
        private Paragraph? _currentParagraph;
        private Run? _currentRun;
        private bool _loggedLayerNote;

        public Publication Run(JsonElement calls)
        {
            _publication.Metadata.ImportedFrom = "Microsoft Publisher (.pub)";

            foreach (var call in calls.EnumerateArray())
            {
                var op = call.GetProperty("op").GetString() ?? "";
                var props = call.TryGetProperty("props", out var p) ? p : (JsonElement?)null;

                switch (op)
                {
                    case "setDocumentMetaData":
                        ApplyMetadata(props);
                        break;
                    case "startPage":
                        StartPage(props);
                        break;
                    case "endPage":
                        EndPage();
                        break;
                    case "setStyle":
                        _currentStyle = ToStringDictionary(props);
                        break;
                    case "drawPolygon":
                        DrawPolygon(props);
                        break;
                    case "drawPath":
                        DrawPath(props);
                        break;
                    case "startTextObject":
                        StartTextObject(props);
                        break;
                    case "endTextObject":
                        EndTextObject();
                        break;
                    case "openParagraph":
                        _currentParagraph = new Paragraph { Overrides = BuildParagraphOverrides(props) };
                        break;
                    case "closeParagraph":
                        if (_currentParagraph is not null)
                        {
                            _currentStory?.Paragraphs.Add(_currentParagraph);
                        }
                        _currentParagraph = null;
                        break;
                    case "openSpan":
                        _currentRun = new Run { Overrides = BuildCharacterOverrides(props) };
                        break;
                    case "closeSpan":
                        if (_currentRun is not null)
                        {
                            _currentParagraph?.Runs.Add(_currentRun);
                        }
                        _currentRun = null;
                        break;
                    case "insertText":
                        AppendText(call.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "");
                        break;
                    case "insertSpace":
                        AppendText(" ");
                        break;
                    case "insertTab":
                        AppendText("\t");
                        break;
                    case "insertLineBreak":
                        AppendText("\n");
                        break;
                    case "startLayer":
                    case "endLayer":
                        NoteLayersCollapsed();
                        break;
                    case "startDocument":
                    case "endDocument":
                        // Bookend calls; nothing to map.
                        break;
                    default:
                        _report.Warnings.Add(new ImportWarning(
                            ImportWarningLevel.Unsupported,
                            $"'{op}' is not mapped yet and was skipped.",
                            _pageIndex >= 0 ? _pageIndex : null));
                        break;
                }
            }

            _publication.ImportReport = _report;
            return _publication;
        }

        private void ApplyMetadata(JsonElement? props)
        {
            if (props is null)
            {
                return;
            }

            if (TryGetString(props.Value, "dc:creator", out var creator))
            {
                _publication.Metadata.Author = creator;
            }

            if (TryGetString(props.Value, "meta:creation-date", out var created) &&
                DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var createdUtc))
            {
                _publication.Metadata.CreatedUtc = createdUtc;
            }
        }

        private void StartPage(JsonElement? props)
        {
            _currentPage = new Page();
            _pageIndex++;
            _nextZOrder = 0;

            var width = GetLength(props, "svg:width");
            var height = GetLength(props, "svg:height");

            if (_pageIndex == 0)
            {
                if (width is > 0) _publication.PageWidthPt = width.Value;
                if (height is > 0) _publication.PageHeightPt = height.Value;
            }
            else if (width is > 0 && height is > 0 &&
                     (Math.Abs(width.Value - _publication.PageWidthPt) > 0.5 || Math.Abs(height.Value - _publication.PageHeightPt) > 0.5))
            {
                _report.Warnings.Add(new ImportWarning(
                    ImportWarningLevel.Approximated,
                    $"Page {_pageIndex + 1} is {width:F0}x{height:F0}pt, different from the document size {_publication.PageWidthPt:F0}x{_publication.PageHeightPt:F0}pt taken from page 1. Pagewright's Publication currently has one page size for the whole document, so this page keeps the document size.",
                    _pageIndex));
            }
        }

        private void EndPage()
        {
            if (_currentPage is not null)
            {
                _publication.Pages.Add(_currentPage);
            }
            _currentPage = null;
        }

        private void DrawPolygon(JsonElement? props)
        {
            if (props is null || !props.Value.TryGetProperty("svg:points", out var pointsEl))
            {
                return;
            }

            var points = ParsePoints(pointsEl);
            if (points.Count == 0)
            {
                return;
            }

            var bounds = BoundsOf(points);

            if (IsBitmapFill(out var mediaId))
            {
                AddFrame(new PictureFrame
                {
                    MediaId = mediaId!.Value,
                    X = bounds.X,
                    Y = bounds.Y,
                    Width = bounds.Width,
                    Height = bounds.Height,
                    // Publisher already baked its own fit into these bounds when it drew the frame —
                    // stretching the whole image across them, not the model's own Fit default, is
                    // what reproduces that (DESIGN.md section 9 phase 2's picture frame editing).
                    FitMode = PictureFitMode.Stretch,
                });
                return;
            }

            var isAxisAlignedRectangle = points.Count is 4 or 5 && IsAxisAlignedRectangle(points);

            var shape = new ShapeFrame
            {
                PresetKind = isAxisAlignedRectangle ? PresetShapeKind.Rectangle : PresetShapeKind.Custom,
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                Fill = BuildFill(),
                Line = BuildLine(),
            };

            if (!isAxisAlignedRectangle)
            {
                shape.CustomPath = BuildPolygonPath(points, bounds);
            }

            AddFrame(shape);
        }

        private void DrawPath(JsonElement? props)
        {
            if (props is null || !props.Value.TryGetProperty("svg:d", out var dEl))
            {
                return;
            }

            var segments = ParsePathActions(dEl);
            if (segments.Count == 0)
            {
                return;
            }

            // A two-point M+L path with no fill is how libmspub represents a plain line (rules,
            // dividers) — map it to LineFrame rather than a one-segment ShapeFrame.
            if (segments.Count == 2 &&
                segments[0].Kind == PathSegmentKind.MoveTo && segments[1].Kind == PathSegmentKind.LineTo &&
                !IsFillVisible())
            {
                AddFrame(new LineFrame
                {
                    StartX = segments[0].X,
                    StartY = segments[0].Y,
                    EndX = segments[1].X,
                    EndY = segments[1].Y,
                    Line = BuildLine(),
                });
                return;
            }

            var points = segments.Select(s => (s.X, s.Y)).ToList();
            var bounds = BoundsOf(points);

            AddFrame(new ShapeFrame
            {
                PresetKind = PresetShapeKind.Custom,
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                Fill = BuildFill(),
                Line = BuildLine(),
                CustomPath = OffsetPath(segments, bounds.X, bounds.Y),
            });
        }

        private void StartTextObject(JsonElement? props)
        {
            _currentStory = new Story();

            double x = 0, y = 0, width = 0, height = 0;
            double marginLeft = 0, marginTop = 0, marginRight = 0, marginBottom = 0;

            if (props is not null)
            {
                x = GetLength(props, "svg:x") ?? 0;
                y = GetLength(props, "svg:y") ?? 0;
                width = GetLength(props, "svg:width") ?? 0;
                height = GetLength(props, "svg:height") ?? 0;
                marginLeft = GetLength(props, "fo:padding-left") ?? 0;
                marginTop = GetLength(props, "fo:padding-top") ?? 0;
                marginRight = GetLength(props, "fo:padding-right") ?? 0;
                marginBottom = GetLength(props, "fo:padding-bottom") ?? 0;
            }

            var frame = new TextFrame
            {
                StoryId = _currentStory.Id,
                X = x,
                Y = y,
                Width = width,
                Height = height,
                MarginLeftPt = marginLeft,
                MarginTopPt = marginTop,
                MarginRightPt = marginRight,
                MarginBottomPt = marginBottom,
                Fill = BuildFill(),
                Line = BuildLine(),
            };

            AddFrame(frame);
        }

        private void EndTextObject()
        {
            if (_currentStory is not null)
            {
                _publication.Stories[_currentStory.Id] = _currentStory;
            }
            _currentStory = null;
        }

        private void AppendText(string text)
        {
            if (_currentRun is not null)
            {
                _currentRun.Text += text;
            }
        }

        private void NoteLayersCollapsed()
        {
            if (_loggedLayerNote)
            {
                return;
            }
            _loggedLayerNote = true;
            _report.Warnings.Add(new ImportWarning(
                ImportWarningLevel.Info,
                "This document uses Publisher layers. Pagewright doesn't model layers yet; every layer's frames were added to the page as normal, in their original stacking order.",
                _pageIndex >= 0 ? _pageIndex : null));
        }

        private void AddFrame(Frame frame)
        {
            frame.ZOrder = _nextZOrder++;
            _currentPage?.Frames.Add(frame);
        }

        // --- style helpers ------------------------------------------------

        private bool IsFillVisible() => _currentStyle.GetValueOrDefault("draw:fill") is "solid" or "bitmap" or "gradient";

        private bool IsBitmapFill(out Guid? mediaId)
        {
            mediaId = null;
            if (_currentStyle.GetValueOrDefault("draw:fill") != "bitmap")
            {
                return false;
            }

            var base64 = _currentStyle.GetValueOrDefault("draw:fill-image");
            if (string.IsNullOrEmpty(base64))
            {
                return false;
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                _report.Warnings.Add(new ImportWarning(ImportWarningLevel.Unsupported, "A fill image's data could not be decoded as base64.", _pageIndex));
                return false;
            }

            var mimeType = _currentStyle.GetValueOrDefault("librevenge:mime-type") ?? "image/png";
            var media = new MediaItem { MimeType = mimeType, Bytes = bytes };
            _publication.Media[media.Id] = media;
            mediaId = media.Id;
            return true;
        }

        private Fill BuildFill()
        {
            var mode = _currentStyle.GetValueOrDefault("draw:fill");
            if (mode is null or "none")
            {
                return new Fill { IsVisible = false };
            }

            if (mode == "solid" && TryParseColor(_currentStyle.GetValueOrDefault("draw:fill-color"), out var color))
            {
                return new Fill { IsVisible = true, Color = color };
            }

            if (mode != "solid")
            {
                _report.Warnings.Add(new ImportWarning(ImportWarningLevel.Approximated, $"Fill mode '{mode}' is not fully supported yet; approximated as a plain white fill.", _pageIndex));
            }

            return new Fill { IsVisible = true, Color = DocColor.White };
        }

        private Line BuildLine()
        {
            var mode = _currentStyle.GetValueOrDefault("draw:stroke");
            if (mode is null or "none")
            {
                return new Line { IsVisible = false };
            }

            var line = new Line { IsVisible = true, Weight = GetLengthFromStyle("svg:stroke-width") ?? 1.0 };
            if (TryParseColor(_currentStyle.GetValueOrDefault("svg:stroke-color"), out var color))
            {
                line.Color = color;
            }

            return line;
        }

        private double? GetLengthFromStyle(string key) => LengthParsing.ToPoints(_currentStyle.GetValueOrDefault(key));

        private ParagraphStyle? BuildParagraphOverrides(JsonElement? props)
        {
            if (props is null || !TryGetString(props.Value, "fo:text-align", out var align))
            {
                return null;
            }

            return new ParagraphStyle
            {
                Name = "(import override)",
                Alignment = align switch
                {
                    "left" => ParagraphAlignment.Left,
                    "center" => ParagraphAlignment.Centre,
                    "end" or "right" => ParagraphAlignment.Right,
                    "full" or "justify" => ParagraphAlignment.Justify,
                    _ => null,
                },
            };
        }

        private CharacterStyle? BuildCharacterOverrides(JsonElement? props)
        {
            if (props is null)
            {
                return null;
            }

            var style = new CharacterStyle { Name = "(import override)" };
            var any = false;

            if (TryGetString(props.Value, "style:font-name", out var font))
            {
                style.FontName = font;
                any = true;
            }

            if (TryGetString(props.Value, "fo:font-size", out var sizeStr) && LengthParsing.ToPoints(sizeStr) is { } size)
            {
                style.FontSizePt = size;
                any = true;
            }

            if (TryGetString(props.Value, "fo:color", out var colorStr) && TryParseColor(colorStr, out var color))
            {
                style.Color = color;
                any = true;
            }

            return any ? style : null;
        }

        // --- geometry helpers -----------------------------------------------

        private double? GetLength(JsonElement? props, string key) =>
            props is not null && TryGetString(props.Value, key, out var s) ? LengthParsing.ToPoints(s) : null;

        private List<(double X, double Y)> ParsePoints(JsonElement pointsArray)
        {
            var result = new List<(double, double)>();
            foreach (var point in pointsArray.EnumerateArray())
            {
                var x = TryGetString(point, "svg:x", out var xs) ? LengthParsing.ToPoints(xs) : null;
                var y = TryGetString(point, "svg:y", out var ys) ? LengthParsing.ToPoints(ys) : null;
                if (x is not null && y is not null)
                {
                    result.Add((x.Value, y.Value));
                }
            }
            return result;
        }

        private List<PathSegment> ParsePathActions(JsonElement actionsArray)
        {
            var result = new List<PathSegment>();
            foreach (var action in actionsArray.EnumerateArray())
            {
                var kind = TryGetString(action, "librevenge:path-action", out var a) ? a : null;
                var x = TryGetString(action, "svg:x", out var xs) ? LengthParsing.ToPoints(xs) ?? 0 : 0;
                var y = TryGetString(action, "svg:y", out var ys) ? LengthParsing.ToPoints(ys) ?? 0 : 0;

                switch (kind)
                {
                    case "M":
                        result.Add(new PathSegment(PathSegmentKind.MoveTo, x, y));
                        break;
                    case "L":
                        result.Add(new PathSegment(PathSegmentKind.LineTo, x, y));
                        break;
                    case "C":
                        var x1 = TryGetString(action, "svg:x1", out var x1s) ? LengthParsing.ToPoints(x1s) ?? x : x;
                        var y1 = TryGetString(action, "svg:y1", out var y1s) ? LengthParsing.ToPoints(y1s) ?? y : y;
                        var x2 = TryGetString(action, "svg:x2", out var x2s) ? LengthParsing.ToPoints(x2s) ?? x : x;
                        var y2 = TryGetString(action, "svg:y2", out var y2s) ? LengthParsing.ToPoints(y2s) ?? y : y;
                        result.Add(new PathSegment(PathSegmentKind.CubicTo, x, y, x1, y1, x2, y2));
                        break;
                    case "Z":
                        result.Add(new PathSegment(PathSegmentKind.Close));
                        break;
                    default:
                        _report.Warnings.Add(new ImportWarning(ImportWarningLevel.Unsupported, $"Path action '{kind}' is not supported; that segment was skipped.", _pageIndex));
                        break;
                }
            }
            return result;
        }

        private static PathData BuildPolygonPath(List<(double X, double Y)> points, DocRectangle bounds)
        {
            var path = new PathData();
            for (var i = 0; i < points.Count; i++)
            {
                var (x, y) = (points[i].X - bounds.X, points[i].Y - bounds.Y);
                path.Segments.Add(new PathSegment(i == 0 ? PathSegmentKind.MoveTo : PathSegmentKind.LineTo, x, y));
            }
            path.Segments.Add(new PathSegment(PathSegmentKind.Close));
            return path;
        }

        private static PathData OffsetPath(List<PathSegment> segments, double originX, double originY)
        {
            var path = new PathData();
            foreach (var s in segments)
            {
                path.Segments.Add(s with
                {
                    X = s.X - originX,
                    Y = s.Y - originY,
                    Control1X = s.Control1X - originX,
                    Control1Y = s.Control1Y - originY,
                    Control2X = s.Control2X - originX,
                    Control2Y = s.Control2Y - originY,
                });
            }
            return path;
        }

        private static DocRectangle BoundsOf(List<(double X, double Y)> points)
        {
            var minX = points.Min(p => p.X);
            var minY = points.Min(p => p.Y);
            var maxX = points.Max(p => p.X);
            var maxY = points.Max(p => p.Y);
            return new DocRectangle(minX, minY, maxX - minX, maxY - minY);
        }

        private static bool IsAxisAlignedRectangle(List<(double X, double Y)> points)
        {
            // Accept a closed 4-point ring (first == last, 5 entries) or an open 4-point ring.
            var corners = points.Count == 5 ? points.Take(4).ToList() : points;
            if (corners.Count != 4)
            {
                return false;
            }

            var xs = corners.Select(p => p.X).Distinct().Count();
            var ys = corners.Select(p => p.Y).Distinct().Count();
            return xs == 2 && ys == 2;
        }

        private static bool TryParseColor(string? hex, out DocColor color)
        {
            color = DocColor.Black;
            if (string.IsNullOrEmpty(hex) || hex[0] != '#' || hex.Length != 7)
            {
                return false;
            }

            if (byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
                byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
                byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                color = new DocColor(r, g, b);
                return true;
            }

            return false;
        }

        private static Dictionary<string, string?> ToStringDictionary(JsonElement? props)
        {
            var dict = new Dictionary<string, string?>();
            if (props is null)
            {
                return dict;
            }

            foreach (var member in props.Value.EnumerateObject())
            {
                dict[member.Name] = member.Value.ValueKind == JsonValueKind.String ? member.Value.GetString() : null;
            }
            return dict;
        }

        private static bool TryGetString(JsonElement obj, string name, out string? value)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
            {
                value = v.GetString();
                return value is not null;
            }

            value = null;
            return false;
        }
    }
}
