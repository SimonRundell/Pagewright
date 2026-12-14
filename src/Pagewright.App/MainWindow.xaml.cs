using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pagewright.Core.Commands;
using Pagewright.Core.Model;
using Pagewright.Core.Serialization;
using Pagewright.Import.Pub;
using Pagewright.Render;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using CommandManager = Pagewright.Core.Commands.CommandManager;
using ICommand = Pagewright.Core.Commands.ICommand;
using Frame = Pagewright.Core.Model.Frame;
using Page = Pagewright.Core.Model.Page;

namespace Pagewright.App;

/// <summary>
/// Phase 1/2 host (DESIGN.md section 9): open, view, convert, and the start of the core editor:
/// click to select a frame on the current page (shift/ctrl-click or marquee-drag to select several),
/// drag to move the selection, drag a handle to resize a single selected frame, Delete to remove the
/// selection, Bring to front/Send to back to reorder it, all through the existing
/// <see cref="CommandManager"/> with undo/redo. Still not a full editor shell: no rotate, group, or
/// align/distribute yet (DESIGN.md section 9 phase 2's other bullets) — see PROGRESS.md for what's
/// deliberately deferred.
/// </summary>
public partial class MainWindow : Window
{
    private Publication _publication;
    private int _pageIndex;
    private readonly PageRenderer _renderer = new();
    private readonly CommandManager _commandManager = new();

    private readonly List<Frame> _selectedFrames = [];
    private DragMode _dragMode = DragMode.None;
    private SKPoint _dragStartPagePoint;
    private readonly Dictionary<Frame, (double Left, double Top, double Right, double Bottom)> _dragStartBoundsByFrame = [];
    private SKPoint _marqueeStart;
    private SKPoint _marqueeCurrent;

    private const double HandleScreenPx = 8;
    private const double MinFrameSizePt = 4;

    private int _framesThisSecond;
    private DateTime _fpsWindowStart = DateTime.UtcNow;

    private enum DragMode
    {
        None,
        Move,
        Marquee,
        ResizeTopLeft,
        ResizeTop,
        ResizeTopRight,
        ResizeRight,
        ResizeBottomRight,
        ResizeBottom,
        ResizeBottomLeft,
        ResizeLeft,
    }

    public MainWindow()
    {
        InitializeComponent();
        (_publication, _) = SamplePublicationFactory.CreateTwoHundredObjectPage();

        _commandManager.StackChanged += (_, _) => UpdateUndoRedoButtons();

        CompositionTarget.Rendering += (_, _) => SkCanvas.InvalidateVisual();
        RebuildThumbnails();
        RebuildReportPanels();
    }

    private Page CurrentPage => _publication.Pages[_pageIndex];

    private void SkCanvas_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var scale = Math.Min(e.Info.Width / (float)_publication.PageWidthPt, e.Info.Height / (float)_publication.PageHeightPt);

        canvas.Clear(new SKColor(0x80, 0x80, 0x80));
        canvas.Save();
        canvas.Scale(scale);
        _renderer.Render(canvas, _publication, CurrentPage);

        var drawHandles = _selectedFrames.Count == 1;
        foreach (var frame in _selectedFrames)
        {
            if (CurrentPage.Frames.Contains(frame))
            {
                DrawSelectionOverlay(canvas, frame, scale, drawHandles);
            }
        }

        if (_dragMode == DragMode.Marquee)
        {
            DrawMarqueeOverlay(canvas, scale);
        }

        canvas.Restore();

        TrackFps();
    }

    private void OpenPubButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Publisher files (*.pub)|*.pub" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _publication = PubImporter.Import(File.ReadAllBytes(dialog.FileName));
        }
        catch (PubImportException ex)
        {
            MessageBox.Show(this, ex.Message, "Couldn't open file", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Font substitutions are a normal part of rendering (FrameLayoutEngine resolves them per
        // paint call) but that happens on every repaint, not once — collect them here, once, so the
        // missing-fonts panel has something to show without re-deriving it on every frame.
        var substitutions = _renderer.CollectFontSubstitutions(_publication);
        if (_publication.ImportReport is { } report)
        {
            foreach (var (requested, resolved) in substitutions)
            {
                report.FontSubstitutions[requested] = resolved;
            }
        }

        _pageIndex = 0;
        _selectedFrames.Clear();
        _commandManager.Reset();
        UpdatePageIndicator();
        RebuildThumbnails();
        RebuildReportPanels();

        var issueCount = (_publication.ImportReport?.Warnings.Count ?? 0) + substitutions.Count;
        StatusText.Text = issueCount > 0
            ? $"Opened {Path.GetFileName(dialog.FileName)} — {issueCount} note(s), see panel"
            : $"Opened {Path.GetFileName(dialog.FileName)} — no issues reported";
    }

    private void OpenPgwButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Pagewright documents (*.pgw)|*.pgw" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _publication = PgwDocument.Load(dialog.FileName);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            MessageBox.Show(this, ex.Message, "Couldn't open file", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _pageIndex = 0;
        _selectedFrames.Clear();
        _commandManager.Reset();
        UpdatePageIndicator();
        RebuildThumbnails();
        RebuildReportPanels();
        StatusText.Text = $"Opened {Path.GetFileName(dialog.FileName)}";
    }

    private void SavePgwButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Pagewright documents (*.pgw)|*.pgw", FileName = "publication.pgw" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        PgwDocument.Save(_publication, dialog.FileName);
        StatusText.Text = $"Saved {dialog.FileName}";
    }

    private void PrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pageIndex > 0)
        {
            _pageIndex--;
            _selectedFrames.Clear();
            UpdatePageIndicator();
            HighlightSelectedThumbnail();
        }
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pageIndex < _publication.Pages.Count - 1)
        {
            _pageIndex++;
            _selectedFrames.Clear();
            UpdatePageIndicator();
            HighlightSelectedThumbnail();
        }
    }

    private void UpdatePageIndicator() => PageIndicatorText.Text = $"page {_pageIndex + 1} / {_publication.Pages.Count}";

    /// <summary>
    /// Builds one static thumbnail bitmap per page (DESIGN.md section 9's "thumbnail strip"). Static,
    /// not a live SKElement per page: a page's content doesn't change once imported, so there's no
    /// reason to keep redrawing dozens of thumbnails every frame alongside the main canvas.
    /// </summary>
    private void RebuildThumbnails()
    {
        ThumbnailPanel.Children.Clear();

        const double targetWidthPx = 130;
        var dpi = _publication.PageWidthPt > 0 ? targetWidthPx * 72.0 / _publication.PageWidthPt : 72;

        for (var i = 0; i < _publication.Pages.Count; i++)
        {
            using var bitmap = BitmapRenderer.RenderPage(_publication, _publication.Pages[i], dpi);
            var image = new Image
            {
                Source = ToBitmapSource(bitmap),
                Stretch = Stretch.Uniform,
            };

            var border = new Border
            {
                Tag = i,
                Margin = new Thickness(0, 0, 0, 8),
                BorderThickness = new Thickness(2),
                Cursor = Cursors.Hand,
                Child = image,
            };
            border.MouseLeftButtonUp += ThumbnailBorder_Click;
            ThumbnailPanel.Children.Add(border);

            var label = new TextBlock
            {
                Text = $"{i + 1}",
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, -6, 0, 8),
                Foreground = Brushes.Gray,
            };
            ThumbnailPanel.Children.Add(label);
        }

        HighlightSelectedThumbnail();
    }

    private void ThumbnailBorder_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: int index })
        {
            _pageIndex = index;
            _selectedFrames.Clear();
            UpdatePageIndicator();
            HighlightSelectedThumbnail();
        }
    }

    private void HighlightSelectedThumbnail()
    {
        foreach (var child in ThumbnailPanel.Children)
        {
            if (child is Border { Tag: int index } border)
            {
                border.BorderBrush = index == _pageIndex ? Brushes.DodgerBlue : Brushes.Transparent;
            }
        }
    }

    /// <summary>Import report panel + missing fonts panel (DESIGN.md section 9's phase 1 list).</summary>
    private void RebuildReportPanels()
    {
        ImportWarningsPanel.Children.Clear();
        FontSubstitutionsPanel.Children.Clear();

        var report = _publication.ImportReport;
        var warnings = report?.Warnings ?? new List<ImportWarning>();
        if (warnings.Count == 0)
        {
            ImportWarningsPanel.Children.Add(MakeMutedText("No issues reported."));
        }
        else
        {
            foreach (var warning in warnings)
            {
                var pageLabel = warning.PageIndex is int p ? $"Page {p + 1}: " : "";
                ImportWarningsPanel.Children.Add(new TextBlock
                {
                    Text = $"[{warning.Level}] {pageLabel}{warning.Message}",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6),
                });
            }
        }

        var fontSubstitutions = report?.FontSubstitutions ?? new Dictionary<string, string>();
        if (fontSubstitutions.Count == 0)
        {
            FontSubstitutionsPanel.Children.Add(MakeMutedText("No font substitutions."));
        }
        else
        {
            foreach (var (requested, resolved) in fontSubstitutions)
            {
                FontSubstitutionsPanel.Children.Add(new TextBlock
                {
                    Text = $"\"{requested}\" → {resolved}",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6),
                });
            }
        }
    }

    private static TextBlock MakeMutedText(string text) => new()
    {
        Text = text,
        Foreground = Brushes.Gray,
        FontStyle = FontStyles.Italic,
    };

    private void TrackFps()
    {
        _framesThisSecond++;
        var elapsed = DateTime.UtcNow - _fpsWindowStart;
        if (elapsed.TotalSeconds >= 1)
        {
            var fps = _framesThisSecond / elapsed.TotalSeconds;
            FpsText.Text = $"fps: {fps:F0}";
            _framesThisSecond = 0;
            _fpsWindowStart = DateTime.UtcNow;
        }
    }

    // --- selection, move, resize (DESIGN.md section 9 phase 2) ------------------------------------

    private void SkCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        SkCanvas.Focus();
        var point = ScreenToPagePoint(e.GetPosition(SkCanvas));
        var additive = (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0;

        // Resize handles only show, and only apply, for a single-frame selection — scaling several
        // frames together at once is a separate, harder feature (DESIGN.md phase 2's other bullets),
        // left for later rather than half-built here.
        if (!additive && _selectedFrames.Count == 1 && CurrentPage.Frames.Contains(_selectedFrames[0]))
        {
            var handle = HitTestHandle(_selectedFrames[0], point);
            if (handle != DragMode.None)
            {
                BeginDrag(handle, point);
                SkCanvas.CaptureMouse();
                return;
            }
        }

        var hit = HitTestFrame(point);

        if (additive)
        {
            // Shift/Ctrl-click toggles membership only — it never starts a drag on the same click,
            // so adding a frame to the selection doesn't also yank it sideways.
            if (hit is not null && !_selectedFrames.Remove(hit))
            {
                _selectedFrames.Add(hit);
            }
            return;
        }

        if (hit is null)
        {
            // Empty space: clear the selection and start a marquee rectangle. A negligible drag
            // (see FinishMarquee) is treated as a plain deselect click rather than a marquee.
            _selectedFrames.Clear();
            _marqueeStart = point;
            _marqueeCurrent = point;
            _dragMode = DragMode.Marquee;
            SkCanvas.CaptureMouse();
            return;
        }

        if (!_selectedFrames.Contains(hit))
        {
            _selectedFrames.Clear();
            _selectedFrames.Add(hit);
        }

        BeginDrag(DragMode.Move, point);
        SkCanvas.CaptureMouse();
    }

    private void SkCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        var point = ScreenToPagePoint(e.GetPosition(SkCanvas));

        if (_dragMode == DragMode.Marquee)
        {
            _marqueeCurrent = point;
            return;
        }

        if (_dragMode == DragMode.None)
        {
            UpdateHoverCursor(point);
            return;
        }

        ApplyDrag(point);
    }

    private void SkCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        SkCanvas.ReleaseMouseCapture();

        if (_dragMode == DragMode.Marquee)
        {
            FinishMarquee(ScreenToPagePoint(e.GetPosition(SkCanvas)));
            _dragMode = DragMode.None;
            return;
        }

        if (_dragMode == DragMode.None || _selectedFrames.Count == 0)
        {
            _dragMode = DragMode.None;
            return;
        }

        var commands = new List<ICommand>();
        var description = _dragMode == DragMode.Move ? "Move frame" : "Resize frame";

        foreach (var frame in _selectedFrames)
        {
            var finalX = frame.X;
            var finalY = frame.Y;
            var finalWidth = frame.Width;
            var finalHeight = frame.Height;

            // Revert to the pre-drag bounds so SetFrameBoundsCommand's constructor captures the
            // correct "old" state, then let the command apply the final state — every mutation ends
            // up going through the command manager (DESIGN.md section 5) even though the drag itself
            // mutated the frame live, for visual feedback, without a command per mouse-move event.
            var (startLeft, startTop, startRight, startBottom) = _dragStartBoundsByFrame[frame];
            frame.X = startLeft;
            frame.Y = startTop;
            frame.Width = startRight - startLeft;
            frame.Height = startBottom - startTop;

            var unchanged = Math.Abs(finalX - frame.X) < 0.01 && Math.Abs(finalY - frame.Y) < 0.01 &&
                             Math.Abs(finalWidth - frame.Width) < 0.01 && Math.Abs(finalHeight - frame.Height) < 0.01;
            if (!unchanged)
            {
                commands.Add(new SetFrameBoundsCommand(frame, finalX, finalY, finalWidth, finalHeight, description));
            }
        }

        ExecuteAsOne(commands, description);
        _dragMode = DragMode.None;
    }

    private void BeginDrag(DragMode mode, SKPoint startPoint)
    {
        _dragMode = mode;
        _dragStartPagePoint = startPoint;
        _dragStartBoundsByFrame.Clear();
        foreach (var frame in _selectedFrames)
        {
            _dragStartBoundsByFrame[frame] = (frame.X, frame.Y, frame.X + frame.Width, frame.Y + frame.Height);
        }
    }

    private void ApplyDrag(SKPoint current)
    {
        if (_dragMode == DragMode.Move)
        {
            var dx = current.X - _dragStartPagePoint.X;
            var dy = current.Y - _dragStartPagePoint.Y;
            foreach (var frame in _selectedFrames)
            {
                var (left, top, _, _) = _dragStartBoundsByFrame[frame];
                frame.X = left + dx;
                frame.Y = top + dy;
            }
            return;
        }

        // Resize: only ever reaches here with exactly one selected frame (enforced at mouse-down).
        var resizeFrame = _selectedFrames[0];
        var (l, t, r, b) = _dragStartBoundsByFrame[resizeFrame];

        // Anchor-based resize: the edge(s) not attached to the dragged handle stay exactly where
        // they started, and the dragged edge(s) follow the mouse directly (not a delta) — Min/Max
        // below naturally lets a handle drag past the opposite edge and "flip" the frame rather than
        // needing special-cased flip logic.
        var newLeft = MovesLeft(_dragMode) ? current.X : l;
        var newTop = MovesTop(_dragMode) ? current.Y : t;
        var newRight = MovesRight(_dragMode) ? current.X : r;
        var newBottom = MovesBottom(_dragMode) ? current.Y : b;

        resizeFrame.X = Math.Min(newLeft, newRight);
        resizeFrame.Width = Math.Max(MinFrameSizePt, Math.Abs(newRight - newLeft));
        resizeFrame.Y = Math.Min(newTop, newBottom);
        resizeFrame.Height = Math.Max(MinFrameSizePt, Math.Abs(newBottom - newTop));
    }

    /// <summary>Wraps 0, 1 or several commands as one undo/redo step — a plain command for 1, a <see cref="CompositeCommand"/> for several, nothing for 0.</summary>
    private void ExecuteAsOne(List<ICommand> commands, string description)
    {
        switch (commands.Count)
        {
            case 0:
                return;
            case 1:
                _commandManager.Execute(commands[0]);
                return;
            default:
                _commandManager.Execute(new CompositeCommand(commands, description));
                return;
        }
    }

    /// <summary>Selects every frame on the page whose bounds intersect the dragged rectangle. A negligible drag (a plain click) just leaves the selection cleared.</summary>
    private void FinishMarquee(SKPoint endPoint)
    {
        var minX = Math.Min(_marqueeStart.X, endPoint.X);
        var maxX = Math.Max(_marqueeStart.X, endPoint.X);
        var minY = Math.Min(_marqueeStart.Y, endPoint.Y);
        var maxY = Math.Max(_marqueeStart.Y, endPoint.Y);

        if (maxX - minX < 2 && maxY - minY < 2)
        {
            return;
        }

        foreach (var frame in CurrentPage.Frames)
        {
            var intersects = frame.X < maxX && frame.X + frame.Width > minX &&
                              frame.Y < maxY && frame.Y + frame.Height > minY;
            if (intersects)
            {
                _selectedFrames.Add(frame);
            }
        }
    }

    private static bool MovesLeft(DragMode m) => m is DragMode.ResizeTopLeft or DragMode.ResizeLeft or DragMode.ResizeBottomLeft;
    private static bool MovesRight(DragMode m) => m is DragMode.ResizeTopRight or DragMode.ResizeRight or DragMode.ResizeBottomRight;
    private static bool MovesTop(DragMode m) => m is DragMode.ResizeTopLeft or DragMode.ResizeTop or DragMode.ResizeTopRight;
    private static bool MovesBottom(DragMode m) => m is DragMode.ResizeBottomLeft or DragMode.ResizeBottom or DragMode.ResizeBottomRight;

    private void UpdateHoverCursor(SKPoint point)
    {
        if (_selectedFrames.Count == 1 && CurrentPage.Frames.Contains(_selectedFrames[0]))
        {
            var handle = HitTestHandle(_selectedFrames[0], point);
            if (handle != DragMode.None)
            {
                SkCanvas.Cursor = CursorForHandle(handle);
                return;
            }
        }

        if (_selectedFrames.Any(frame => IsInsideFrame(frame, point)))
        {
            SkCanvas.Cursor = Cursors.SizeAll;
            return;
        }

        SkCanvas.Cursor = HitTestFrame(point) is not null ? Cursors.Hand : Cursors.Arrow;
    }

    private static Cursor CursorForHandle(DragMode handle) => handle switch
    {
        DragMode.ResizeTopLeft or DragMode.ResizeBottomRight => Cursors.SizeNWSE,
        DragMode.ResizeTopRight or DragMode.ResizeBottomLeft => Cursors.SizeNESW,
        DragMode.ResizeLeft or DragMode.ResizeRight => Cursors.SizeWE,
        DragMode.ResizeTop or DragMode.ResizeBottom => Cursors.SizeNS,
        _ => Cursors.Arrow,
    };

    private Frame? HitTestFrame(SKPoint point)
    {
        return CurrentPage.Frames.OrderByDescending(f => f.ZOrder).FirstOrDefault(frame => IsInsideFrame(frame, point));
    }

    private static bool IsInsideFrame(Frame frame, SKPoint point) =>
        point.X >= frame.X && point.X <= frame.X + frame.Width &&
        point.Y >= frame.Y && point.Y <= frame.Y + frame.Height;

    private DragMode HitTestHandle(Frame frame, SKPoint point)
    {
        var scale = GetPageScale();
        if (scale <= 0)
        {
            return DragMode.None;
        }

        var tolerance = HandleScreenPx / scale;
        foreach (var (mode, hx, hy) in GetHandles(frame.X, frame.Y, frame.X + frame.Width, frame.Y + frame.Height))
        {
            if (Math.Abs(point.X - hx) <= tolerance && Math.Abs(point.Y - hy) <= tolerance)
            {
                return mode;
            }
        }

        return DragMode.None;
    }

    private static (DragMode Mode, double X, double Y)[] GetHandles(double left, double top, double right, double bottom)
    {
        var midX = (left + right) / 2;
        var midY = (top + bottom) / 2;
        return
        [
            (DragMode.ResizeTopLeft, left, top),
            (DragMode.ResizeTop, midX, top),
            (DragMode.ResizeTopRight, right, top),
            (DragMode.ResizeRight, right, midY),
            (DragMode.ResizeBottomRight, right, bottom),
            (DragMode.ResizeBottom, midX, bottom),
            (DragMode.ResizeBottomLeft, left, bottom),
            (DragMode.ResizeLeft, left, midY),
        ];
    }

    /// <summary>Draws the dashed selection outline, plus the 8 resize handles when <paramref name="drawHandles"/> (only for a single-frame selection), in page-point space so they stay the same screen size regardless of page size or window zoom.</summary>
    private void DrawSelectionOverlay(SKCanvas canvas, Frame frame, float scale, bool drawHandles)
    {
        var left = frame.X;
        var top = frame.Y;
        var right = frame.X + frame.Width;
        var bottom = frame.Y + frame.Height;

        using var outline = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = SKColors.DodgerBlue,
            StrokeWidth = 1.5f / scale,
            PathEffect = SKPathEffect.CreateDash(new[] { 4f / scale, 3f / scale }, 0),
            IsAntialias = true,
        };
        canvas.DrawRect(SKRect.Create((float)left, (float)top, (float)(right - left), (float)(bottom - top)), outline);

        if (!drawHandles)
        {
            return;
        }

        var handleSize = HandleScreenPx / scale;
        using var handleFill = new SKPaint { Style = SKPaintStyle.Fill, Color = SKColors.White, IsAntialias = true };
        using var handleStroke = new SKPaint { Style = SKPaintStyle.Stroke, Color = SKColors.DodgerBlue, StrokeWidth = 1f / scale, IsAntialias = true };

        foreach (var (_, hx, hy) in GetHandles(left, top, right, bottom))
        {
            var handleRect = SKRect.Create((float)(hx - handleSize / 2), (float)(hy - handleSize / 2), (float)handleSize, (float)handleSize);
            canvas.DrawRect(handleRect, handleFill);
            canvas.DrawRect(handleRect, handleStroke);
        }
    }

    /// <summary>Semi-transparent fill + dashed border for the in-progress marquee-select rectangle.</summary>
    private void DrawMarqueeOverlay(SKCanvas canvas, float scale)
    {
        var x = (float)Math.Min(_marqueeStart.X, _marqueeCurrent.X);
        var y = (float)Math.Min(_marqueeStart.Y, _marqueeCurrent.Y);
        var w = (float)Math.Abs(_marqueeCurrent.X - _marqueeStart.X);
        var h = (float)Math.Abs(_marqueeCurrent.Y - _marqueeStart.Y);
        var rect = SKRect.Create(x, y, w, h);

        using var fill = new SKPaint { Style = SKPaintStyle.Fill, Color = new SKColor(30, 144, 255, 40) };
        using var stroke = new SKPaint { Style = SKPaintStyle.Stroke, Color = SKColors.DodgerBlue, StrokeWidth = 1f / scale };
        canvas.DrawRect(rect, fill);
        canvas.DrawRect(rect, stroke);
    }

    private float GetPageScale()
    {
        var canvasSize = SkCanvas.CanvasSize;
        if (_publication.PageWidthPt <= 0 || _publication.PageHeightPt <= 0)
        {
            return 0;
        }

        return (float)Math.Min(canvasSize.Width / _publication.PageWidthPt, canvasSize.Height / _publication.PageHeightPt);
    }

    private SKPoint ScreenToPagePoint(Point wpfPoint)
    {
        var scale = GetPageScale();
        if (scale <= 0)
        {
            return default;
        }

        var canvasSize = SkCanvas.CanvasSize;
        var pixelsPerDipX = SkCanvas.ActualWidth > 0 ? canvasSize.Width / (float)SkCanvas.ActualWidth : 1f;
        var pixelsPerDipY = SkCanvas.ActualHeight > 0 ? canvasSize.Height / (float)SkCanvas.ActualHeight : 1f;

        var pixelX = (float)wpfPoint.X * pixelsPerDipX;
        var pixelY = (float)wpfPoint.Y * pixelsPerDipY;
        return new SKPoint(pixelX / scale, pixelY / scale);
    }

    // --- undo/redo ---------------------------------------------------------------------------------

    private void UndoButton_Click(object sender, RoutedEventArgs e) => _commandManager.Undo();

    private void RedoButton_Click(object sender, RoutedEventArgs e) => _commandManager.Redo();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.Z)
            {
                _commandManager.Undo();
                e.Handled = true;
            }
            else if (e.Key == Key.Y)
            {
                _commandManager.Redo();
                e.Handled = true;
            }
            return;
        }

        if ((e.Key == Key.Delete || e.Key == Key.Back) && _selectedFrames.Count > 0)
        {
            DeleteSelectedFrames();
            e.Handled = true;
        }
    }

    private void UpdateUndoRedoButtons()
    {
        UndoButton.IsEnabled = _commandManager.CanUndo;
        RedoButton.IsEnabled = _commandManager.CanRedo;
    }

    private void DeleteSelectedFrames()
    {
        var commands = _selectedFrames.Select(frame => (ICommand)new DeleteFrameCommand(CurrentPage, frame)).ToList();
        ExecuteAsOne(commands, "Delete frame");
        _selectedFrames.Clear();
    }

    private void BringToFrontButton_Click(object sender, RoutedEventArgs e) => ApplyZOrder(toFront: true);

    private void SendToBackButton_Click(object sender, RoutedEventArgs e) => ApplyZOrder(toFront: false);

    /// <summary>
    /// Moves the whole selection above (or below) every other frame on the page, preserving the
    /// selection's own relative stacking order, without renumbering frames outside the selection.
    /// </summary>
    private void ApplyZOrder(bool toFront)
    {
        if (_selectedFrames.Count == 0)
        {
            return;
        }

        var others = CurrentPage.Frames.Except(_selectedFrames).ToList();
        if (others.Count == 0)
        {
            return;
        }

        var ordered = _selectedFrames.OrderBy(f => f.ZOrder).ToList();
        var commands = new List<ICommand>();

        if (toFront)
        {
            var baseZ = others.Max(f => f.ZOrder);
            for (var i = 0; i < ordered.Count; i++)
            {
                commands.Add(new SetFrameZOrderCommand(ordered[i], baseZ + 1 + i));
            }
        }
        else
        {
            var baseZ = others.Min(f => f.ZOrder);
            for (var i = 0; i < ordered.Count; i++)
            {
                commands.Add(new SetFrameZOrderCommand(ordered[i], baseZ - ordered.Count + i));
            }
        }

        ExecuteAsOne(commands, toFront ? "Bring to front" : "Send to back");
    }

    private void ExportPdfButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PDF file (*.pdf)|*.pdf", FileName = "pagewright-spike.pdf" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        PdfExporter.Export(_publication, dialog.FileName);
        StatusText.Text = $"Exported {dialog.FileName}";
    }

    private void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        var printDialog = new System.Windows.Controls.PrintDialog();
        if (printDialog.ShowDialog() != true)
        {
            return;
        }

        var dpi = printDialog.PrintTicket.PageResolution?.X ?? 300;

        using var bitmap = BitmapRenderer.RenderPage(_publication, CurrentPage, dpi);
        var bitmapSource = ToBitmapSource(bitmap);

        var widthInches = _publication.PageWidthPt / 72.0;
        var heightInches = _publication.PageHeightPt / 72.0;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(bitmapSource, new Rect(0, 0, widthInches * 96.0, heightInches * 96.0));
        }

        printDialog.PrintVisual(visual, "Pagewright page");
        StatusText.Text = "Sent to printer";
    }

    private static BitmapSource ToBitmapSource(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new MemoryStream(data.ToArray());

        var decoded = new BitmapImage();
        decoded.BeginInit();
        decoded.CacheOption = BitmapCacheOption.OnLoad;
        decoded.StreamSource = stream;
        decoded.EndInit();
        decoded.Freeze();
        return decoded;
    }
}
