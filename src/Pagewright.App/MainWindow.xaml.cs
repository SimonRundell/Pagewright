using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pagewright.Core.Commands;
using Pagewright.Core.Editing;
using Pagewright.Core.Model;
using Pagewright.Core.Serialization;
using Pagewright.Import.Pub;
using Pagewright.Layout;
using Pagewright.Render;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using CommandManager = Pagewright.Core.Commands.CommandManager;
using ICommand = Pagewright.Core.Commands.ICommand;
using Frame = Pagewright.Core.Model.Frame;
using Page = Pagewright.Core.Model.Page;
using Orientation = Pagewright.Core.Model.Orientation;

namespace Pagewright.App;

/// <summary>
/// Phase 1/2 host (DESIGN.md section 9): open, view, convert, and the start of the core editor:
/// click to select a frame on the current page (shift/ctrl-click or marquee-drag to select several),
/// drag to move the selection, drag a handle to resize a single selected frame, Delete to remove the
/// selection, Bring to front/Send to back to reorder it, double-click a text frame to type into it
/// directly — all through the existing <see cref="CommandManager"/> with undo/redo (text editing is
/// the one exception: Ctrl+Z/Y are inert mid-edit, see <see cref="CommitTextEdit"/>). Still not a full
/// editor shell: no rotate, group, or align/distribute, and text editing has no Up/Down or Home/End
/// yet — see PROGRESS.md for what's deliberately deferred.
/// </summary>
public partial class MainWindow : Window
{
    private Publication _publication;
    private int _pageIndex;
    private readonly PageRenderer _renderer = new();
    private readonly CommandManager _commandManager = new();
    private readonly FrameLayoutEngine _layoutEngine = new();

    private readonly List<Frame> _selectedFrames = [];
    private DragMode _dragMode = DragMode.None;
    private SKPoint _dragStartPagePoint;
    private readonly Dictionary<Frame, (double Left, double Top, double Right, double Bottom)> _dragStartBoundsByFrame = [];

    /// <summary>
    /// A <see cref="LineFrame"/>'s endpoints at the start of a move/resize drag — unlike every other
    /// frame type, a line's visual extent is its own Start/End points, not just the bounding box
    /// <see cref="_dragStartBoundsByFrame"/> already tracks, so moving or resizing the box has to carry
    /// the endpoints along with it (<see cref="ApplyDrag"/>) or the box would visibly separate from the
    /// line it's supposed to represent.
    /// </summary>
    private readonly Dictionary<LineFrame, (double StartX, double StartY, double EndX, double EndY)> _dragStartLineEndpoints = [];

    private SKPoint _marqueeStart;
    private SKPoint _marqueeCurrent;

    private TextFrame? _editingFrame;
    private CaretPosition _caretPosition;
    private CaretPosition? _selectionAnchor;
    private bool _selectingByMouse;
    private List<Paragraph>? _textEditBeforeSnapshot;
    private double _textEditBeforeHeight;

    /// <summary>
    /// The X (frame-local points) a run of Up/Down presses is trying to stay on — set on the first
    /// vertical move of a run, kept across the rest of it, reset to null by any other caret move. Without
    /// this, moving up through a short line then back down would lose the original column (B3).
    /// </summary>
    private double? _desiredCaretX;

    /// <summary>
    /// Which visual line (<see cref="FrameLayoutResult.Lines"/> index) the caret is currently
    /// considered to be "on" — distinct from <see cref="_caretPosition"/> itself because a character
    /// offset sitting exactly at a wrapped-line boundary is ambiguous (it's simultaneously the end of
    /// one line and the start of the next); this disambiguates it so consecutive Down presses actually
    /// advance line by line instead of resolving back to the same line each time (B2). Reset to null by
    /// any non-vertical caret move, the same as <see cref="_desiredCaretX"/>.
    /// </summary>
    private int? _caretLineAffinity;

    private bool _cropMode;
    private DocRectangle? _cropDragStartRect;
    private DocRectangle? _cropDragBeforeRectangle;
    private bool _suppressPictureControlsEvent;

    private Guide? _draggedGuide;
    private double _draggedGuideBeforePosition;
    private const double SnapToleranceScreenPx = 6;
    private const double GuideOffPageMarginPt = 20;

    private MasterPage? _editingMaster;
    private bool _suppressMasterControlsEvent;

    private const double HandleScreenPx = 8;
    private const double MinFrameSizePt = 4;
    private const double RotateHandleScreenPx = 24;
    private double _dragStartRotationDegrees;

    private int _framesThisSecond;
    private DateTime _fpsWindowStart = DateTime.UtcNow;

    private enum DragMode
    {
        None,
        Move,
        Marquee,
        Guide,
        Rotate,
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

        CompositionTarget.Rendering += (_, _) =>
        {
            SkCanvas.InvalidateVisual();
            HorizontalRuler.InvalidateVisual();
            VerticalRuler.InvalidateVisual();
        };
        RebuildThumbnails();
        RebuildReportPanels();
        RefreshPageSizeCombo();
        RefreshPageMasterCombo();

        // Built once, not rebuilt every paint frame like RefreshShapeLineControls' other state — the
        // underlying publication's colour scheme isn't editable yet (nothing populates it), so there's
        // nothing that would need these combos' ItemsSource to change mid-session.
        FillColorCombo.ItemsSource = ColorSwatches;
        OutlineColorCombo.ItemsSource = ColorSwatches;
    }

    private Page CurrentPage => _publication.Pages[_pageIndex];

    /// <summary>
    /// The frame list every selection/drag/add/delete/z-order operation actually targets — the
    /// current page's own frames normally, or a master page's frames while <see cref="_editingMaster"/>
    /// is set, so editing a master reuses this entire machinery rather than duplicating it.
    /// </summary>
    private List<Frame> CurrentFrames => _editingMaster?.Frames ?? CurrentPage.Frames;

    private void SkCanvas_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var scale = Math.Min(e.Info.Width / (float)_publication.PageWidthPt, e.Info.Height / (float)_publication.PageHeightPt);

        RefreshPictureControls();
        RefreshTextFormattingControls();
        RefreshShapeLineControls();

        canvas.Clear(new SKColor(0x80, 0x80, 0x80));
        canvas.Save();
        canvas.Scale(scale);

        if (_editingMaster is { } master)
        {
            _renderer.RenderMasterPage(canvas, _publication, master);
        }
        else
        {
            _renderer.Render(canvas, _publication, CurrentPage);

            foreach (var overflowed in _renderer.LastOverflowedFrames)
            {
                DrawOverflowIndicator(canvas, overflowed, scale);
            }

            foreach (var guide in CurrentPage.Guides)
            {
                DrawGuide(canvas, guide, scale);
            }
        }

        var drawHandles = _selectedFrames.Count == 1;
        foreach (var frame in _selectedFrames)
        {
            if (frame != _editingFrame && CurrentFrames.Contains(frame))
            {
                DrawSelectionOverlay(canvas, frame, scale, drawHandles, _cropMode && frame is PictureFrame);
            }
        }

        if (_dragMode == DragMode.Marquee)
        {
            DrawMarqueeOverlay(canvas, scale);
        }

        if (_editingFrame is not null && CurrentFrames.Contains(_editingFrame))
        {
            if (HasSelection)
            {
                DrawTextSelection(canvas, _editingFrame);
            }
            else
            {
                DrawTextCaret(canvas, _editingFrame, scale);
            }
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
        _editingFrame = null;
        _textEditBeforeSnapshot = null;
        _editingMaster = null;
        RefreshMasterEditingState();
        _commandManager.Reset();
        UpdatePageIndicator();
        RebuildThumbnails();
        RebuildReportPanels();
        RefreshPageSizeCombo();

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
        _editingFrame = null;
        _textEditBeforeSnapshot = null;
        _editingMaster = null;
        RefreshMasterEditingState();
        _commandManager.Reset();
        UpdatePageIndicator();
        RebuildThumbnails();
        RebuildReportPanels();
        RefreshPageSizeCombo();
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
            CommitTextEdit();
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
            CommitTextEdit();
            _pageIndex++;
            _selectedFrames.Clear();
            UpdatePageIndicator();
            HighlightSelectedThumbnail();
        }
    }

    private void UpdatePageIndicator()
    {
        PageIndicatorText.Text = $"page {_pageIndex + 1} / {_publication.Pages.Count}";
        RefreshPageMasterCombo();
    }

    // --- page management (DESIGN.md section 9 phase 2) ---------------------------------------------

    private void AddPageButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEdit();
        var page = new Page();
        var insertAt = _pageIndex + 1;
        _commandManager.Execute(new InsertPageCommand(_publication, insertAt, page));
        GoToPageAfterStructureChange(insertAt);
    }

    private void DuplicatePageButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEdit();
        var clone = PageCloner.Clone(CurrentPage, _publication);
        var insertAt = _pageIndex + 1;
        _commandManager.Execute(new InsertPageCommand(_publication, insertAt, clone, "Duplicate page"));
        GoToPageAfterStructureChange(insertAt);
    }

    private void DeletePageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_publication.Pages.Count <= 1)
        {
            StatusText.Text = "Can't delete the only page.";
            return;
        }

        CommitTextEdit();
        _commandManager.Execute(new RemovePageCommand(_publication, CurrentPage));
        GoToPageAfterStructureChange(Math.Min(_pageIndex, _publication.Pages.Count - 1));
    }

    private void MovePageUpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pageIndex == 0)
        {
            return;
        }

        CommitTextEdit();
        _commandManager.Execute(new MovePageCommand(_publication, _pageIndex, _pageIndex - 1));
        GoToPageAfterStructureChange(_pageIndex - 1);
    }

    private void MovePageDownButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pageIndex >= _publication.Pages.Count - 1)
        {
            return;
        }

        CommitTextEdit();
        _commandManager.Execute(new MovePageCommand(_publication, _pageIndex, _pageIndex + 1));
        GoToPageAfterStructureChange(_pageIndex + 1);
    }

    /// <summary>Common follow-up for any command that changes the page list itself (add/duplicate/delete/move) — the thumbnail strip has to be rebuilt (unlike an in-page edit, it's the page count/order on display), and the current selection no longer means anything once the page list has shifted under it.</summary>
    private void GoToPageAfterStructureChange(int newPageIndex)
    {
        _pageIndex = newPageIndex;
        _selectedFrames.Clear();
        UpdatePageIndicator();
        RebuildThumbnails();
    }

    // --- master pages (DESIGN.md section 9 phase 2) -------------------------------------------------

    /// <summary>The master page named in <see cref="PageMasterCombo"/>'s current selection (index 0 is always "None").</summary>
    private MasterPage? SelectedMasterPage() =>
        PageMasterCombo.SelectedIndex > 0 && PageMasterCombo.SelectedIndex - 1 < _publication.MasterPages.Count
            ? _publication.MasterPages[PageMasterCombo.SelectedIndex - 1]
            : null;

    /// <summary>Reflects the current page's master assignment without re-triggering <see cref="PageMasterCombo_SelectionChanged"/> — called whenever the page list, the master list, or the current page itself changes.</summary>
    private void RefreshPageMasterCombo()
    {
        _suppressMasterControlsEvent = true;
        try
        {
            PageMasterCombo.ItemsSource = new[] { "None" }.Concat(_publication.MasterPages.Select(m => m.Name)).ToList();
            var currentId = CurrentPage.MasterPageId;
            var index = currentId is Guid id ? _publication.MasterPages.FindIndex(m => m.Id == id) : -1;
            PageMasterCombo.SelectedIndex = index >= 0 ? index + 1 : 0;
        }
        finally
        {
            _suppressMasterControlsEvent = false;
        }
    }

    /// <summary>
    /// Assigning a master here also sets which master "New master"/"Edit master"/"Delete master" act
    /// on — there's no separate "just browsing" selection, which keeps this one combo doing one thing
    /// consistently rather than two different things depending on which button gets pressed next.
    /// </summary>
    private void PageMasterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressMasterControlsEvent)
        {
            return;
        }

        var before = CurrentPage.MasterPageId;
        var after = SelectedMasterPage()?.Id;
        if (before == after)
        {
            return;
        }

        CommitTextEdit();
        _commandManager.Execute(new SetPageMasterCommand(CurrentPage, before, after));
        RebuildThumbnails();
    }

    private void NewMasterButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEdit();
        var master = new MasterPage { Name = $"Master {(char)('A' + _publication.MasterPages.Count)}" };
        var before = CurrentPage.MasterPageId;
        ExecuteAsOne(
            [new AddMasterPageCommand(_publication, master), new SetPageMasterCommand(CurrentPage, before, master.Id)],
            "New master page");
        RefreshPageMasterCombo();
        RebuildThumbnails();
    }

    private void DeleteMasterButton_Click(object sender, RoutedEventArgs e)
    {
        var master = SelectedMasterPage();
        if (master is null)
        {
            StatusText.Text = "Pick a master page first.";
            return;
        }

        if (_publication.Pages.Any(p => p.MasterPageId == master.Id))
        {
            StatusText.Text = "Unassign this master from every page before deleting it.";
            return;
        }

        if (_editingMaster == master)
        {
            _editingMaster = null;
            RefreshMasterEditingState();
        }

        _commandManager.Execute(new RemoveMasterPageCommand(_publication, master));
        RefreshPageMasterCombo();
    }

    private void EditMasterPageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_editingMaster is not null)
        {
            _editingMaster = null;
        }
        else
        {
            var master = SelectedMasterPage();
            if (master is null)
            {
                EditMasterPageMenuItem.IsChecked = false;
                StatusText.Text = "Pick (or create) a master page first.";
                return;
            }

            CommitTextEdit();
            _selectedFrames.Clear();
            _editingMaster = master;
        }

        RefreshMasterEditingState();
    }

    /// <summary>
    /// While editing a master, page navigation and page-structure changes are disabled rather than
    /// silently operating on the wrong surface — a master isn't "on" any one page, so there's no
    /// sensible page to move to or delete while one is open for editing.
    /// </summary>
    private void RefreshMasterEditingState()
    {
        var editing = _editingMaster is not null;
        PrevPageButton.IsEnabled = !editing;
        NextPageButton.IsEnabled = !editing;
        ThumbnailPanel.IsEnabled = !editing;
        AddPageMenuItem.IsEnabled = !editing;
        DuplicatePageMenuItem.IsEnabled = !editing;
        DeletePageMenuItem.IsEnabled = !editing;
        MovePageEarlierMenuItem.IsEnabled = !editing;
        MovePageLaterMenuItem.IsEnabled = !editing;
        PageSizeCombo.IsEnabled = !editing;
        PageMasterCombo.IsEnabled = !editing;
        NewMasterMenuItem.IsEnabled = !editing;
        DeleteMasterMenuItem.IsEnabled = !editing;
        EditMasterPageMenuItem.IsChecked = editing;
        MasterEditingStatusText.Text = editing ? $"Editing master \"{_editingMaster!.Name}\" — frames here show on every page using it." : string.Empty;
        MasterEditingStatusText.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InsertPageNumberFieldButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editingFrame is null)
        {
            StatusText.Text = "Double-click into a text frame (usually on a master page) first.";
            return;
        }

        var story = _publication.Stories[_editingFrame.StoryId];
        var paragraph = new Paragraph();
        paragraph.Runs.Add(new Run { IsPageNumberField = true, Text = "#" });
        story.Paragraphs.Add(paragraph);
        _caretPosition = new CaretPosition(story.Paragraphs.Count - 1, 1);
        GrowFrameIfOverflowing(_editingFrame, story);
    }

    // ISO sizes first: the default page size here is A4, not Publisher's own US Letter default.
    private static readonly (string Label, double WidthPt, double HeightPt, Orientation Orientation)[] PageSizePresets =
    [
        ("A4 (Portrait)", 595, 842, Orientation.Portrait),
        ("A4 (Landscape)", 842, 595, Orientation.Landscape),
        ("A3 (Portrait)", 842, 1191, Orientation.Portrait),
        ("A3 (Landscape)", 1191, 842, Orientation.Landscape),
        ("A5 (Portrait)", 420, 595, Orientation.Portrait),
        ("A5 (Landscape)", 595, 420, Orientation.Landscape),
        ("US Letter (Portrait)", 612, 792, Orientation.Portrait),
        ("US Letter (Landscape)", 792, 612, Orientation.Landscape),
        ("Legal (Portrait)", 612, 1008, Orientation.Portrait),
        ("Legal (Landscape)", 1008, 612, Orientation.Landscape),
        ("Tabloid (Portrait)", 792, 1224, Orientation.Portrait),
        ("Tabloid (Landscape)", 1224, 792, Orientation.Landscape),
    ];

    private bool _suppressPageSizeComboEvent;

    /// <summary>Reflects the publication's current page size in the combo without re-triggering <see cref="PageSizeCombo_SelectionChanged"/> — called whenever a file is opened/replaced. Shows "Custom" (and nothing selected) for a size that doesn't match a preset, which is normal for an imported .pub.</summary>
    private void RefreshPageSizeCombo()
    {
        _suppressPageSizeComboEvent = true;
        try
        {
            PageSizeCombo.ItemsSource = PageSizePresets.Select(p => p.Label).Append("Custom").ToList();
            var matchIndex = Array.FindIndex(PageSizePresets, p =>
                Math.Abs(p.WidthPt - _publication.PageWidthPt) < 0.5 &&
                Math.Abs(p.HeightPt - _publication.PageHeightPt) < 0.5 &&
                p.Orientation == _publication.Orientation);
            PageSizeCombo.SelectedIndex = matchIndex >= 0 ? matchIndex : PageSizePresets.Length;
        }
        finally
        {
            _suppressPageSizeComboEvent = false;
        }
    }

    private void PageSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPageSizeComboEvent || PageSizeCombo.SelectedIndex < 0 || PageSizeCombo.SelectedIndex >= PageSizePresets.Length)
        {
            return;
        }

        var preset = PageSizePresets[PageSizeCombo.SelectedIndex];
        if (Math.Abs(preset.WidthPt - _publication.PageWidthPt) < 0.5 &&
            Math.Abs(preset.HeightPt - _publication.PageHeightPt) < 0.5 &&
            preset.Orientation == _publication.Orientation)
        {
            return;
        }

        _commandManager.Execute(new SetPageSizeCommand(_publication, preset.WidthPt, preset.HeightPt, preset.Orientation));
        RebuildThumbnails();
    }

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
            CommitTextEdit();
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

        if (HitTestGuide(point) is { } guide)
        {
            CommitTextEdit();
            _draggedGuide = guide;
            _draggedGuideBeforePosition = guide.Position;
            _dragMode = DragMode.Guide;
            SkCanvas.CaptureMouse();
            return;
        }

        if (_editingFrame is not null)
        {
            if (IsInsideFrame(_editingFrame, point))
            {
                // Still editing the same frame — move the caret to the click and start a possible
                // drag-to-select (SkCanvas_MouseMove extends it; a click with no drag just collapses
                // to a plain caret, same as before). Doesn't fall through to frame selection/drag at all.
                var story = _publication.Stories[_editingFrame.StoryId];
                var layout = _layoutEngine.Layout(story, _editingFrame, _publication.Styles, _publication.FontScheme);
                _caretPosition = TextHitTester.HitTest(layout, point.X - _editingFrame.X, point.Y - _editingFrame.Y);
                _selectionAnchor = _caretPosition;
                _selectingByMouse = true;
                _desiredCaretX = null;
                _caretLineAffinity = null;
                SkCanvas.CaptureMouse();
                return;
            }

            // Clicked outside the frame being edited: commit it, then handle this click normally
            // (which may itself be a double-click starting a new edit elsewhere).
            CommitTextEdit();
        }

        if (e.ClickCount == 2 && HitTestFrame(point) is TextFrame textFrame)
        {
            BeginTextEdit(textFrame, point);
            return;
        }

        var additive = (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0;

        // Resize handles only show, and only apply, for a single-frame selection — scaling several
        // frames together at once is a separate, harder feature (DESIGN.md phase 2's other bullets),
        // left for later rather than half-built here.
        if (!additive && _selectedFrames.Count == 1 && CurrentFrames.Contains(_selectedFrames[0]))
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
            // so adding a frame to the selection doesn't also yank it sideways. A grouped frame toggles
            // its whole group at once, same as a plain click does below.
            if (hit is not null)
            {
                var group = ExpandGroup(hit);
                if (group.All(_selectedFrames.Contains))
                {
                    foreach (var frame in group)
                    {
                        _selectedFrames.Remove(frame);
                    }
                }
                else
                {
                    foreach (var frame in group)
                    {
                        if (!_selectedFrames.Contains(frame))
                        {
                            _selectedFrames.Add(frame);
                        }
                    }
                }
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

        // A grouped frame selects (and later moves) as its whole group, not just the one clicked —
        // that's the entire point of grouping: you can always get the whole thing back by clicking any
        // one member of it, same as Publisher itself.
        var hitGroup = ExpandGroup(hit);
        if (!hitGroup.All(_selectedFrames.Contains) || _selectedFrames.Count != hitGroup.Count)
        {
            _selectedFrames.Clear();
            _selectedFrames.AddRange(hitGroup);
        }

        BeginDrag(DragMode.Move, point);
        SkCanvas.CaptureMouse();
    }

    /// <summary>Every frame sharing <paramref name="frame"/>'s <see cref="Frame.GroupId"/>, or just <paramref name="frame"/> itself if it isn't grouped — the unit a click, a move, or Align/Distribute should treat as one thing.</summary>
    private List<Frame> ExpandGroup(Frame frame) =>
        frame.GroupId is { } groupId ? CurrentFrames.Where(f => f.GroupId == groupId).ToList() : [frame];

    private void SkCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        var point = ScreenToPagePoint(e.GetPosition(SkCanvas));

        if (_selectingByMouse && _editingFrame is { } editingFrame)
        {
            var story = _publication.Stories[editingFrame.StoryId];
            var layout = _layoutEngine.Layout(story, editingFrame, _publication.Styles, _publication.FontScheme);
            _caretPosition = TextHitTester.HitTest(layout, point.X - editingFrame.X, point.Y - editingFrame.Y);
            _desiredCaretX = null;
            _caretLineAffinity = null;
            return;
        }

        if (_dragMode == DragMode.Guide && _draggedGuide is { } draggedGuide)
        {
            draggedGuide.Position = draggedGuide.IsHorizontal ? point.Y : point.X;
            return;
        }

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

        if (_selectingByMouse)
        {
            _selectingByMouse = false;
            return;
        }

        if (_dragMode == DragMode.Guide && _draggedGuide is { } draggedGuide)
        {
            var finalPosition = draggedGuide.Position;
            draggedGuide.Position = _draggedGuideBeforePosition;

            var pageLength = draggedGuide.IsHorizontal ? _publication.PageHeightPt : _publication.PageWidthPt;
            var draggedOffPage = finalPosition < -GuideOffPageMarginPt || finalPosition > pageLength + GuideOffPageMarginPt;

            if (draggedOffPage)
            {
                _commandManager.Execute(new RemoveGuideCommand(CurrentPage, draggedGuide));
            }
            else if (Math.Abs(finalPosition - _draggedGuideBeforePosition) > 0.01)
            {
                _commandManager.Execute(new SetGuidePositionCommand(draggedGuide, _draggedGuideBeforePosition, finalPosition));
            }

            _dragMode = DragMode.None;
            _draggedGuide = null;
            return;
        }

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

        if (_dragMode == DragMode.Rotate)
        {
            var frame = _selectedFrames[0];
            var finalDegrees = frame.RotationDegrees;
            frame.RotationDegrees = _dragStartRotationDegrees;

            if (Math.Abs(finalDegrees - _dragStartRotationDegrees) > 0.01)
            {
                _commandManager.Execute(new SetFrameRotationCommand(frame, _dragStartRotationDegrees, finalDegrees));
            }

            _dragMode = DragMode.None;
            return;
        }

        if (_cropDragStartRect is not null && _selectedFrames[0] is PictureFrame croppedPicture)
        {
            var afterCrop = croppedPicture.CropRectangle;
            var beforeCrop = _cropDragBeforeRectangle;
            croppedPicture.CropRectangle = beforeCrop;

            if (afterCrop != beforeCrop)
            {
                var before = new PictureProperties(croppedPicture.MediaId, beforeCrop, croppedPicture.FitMode, croppedPicture.Flip);
                _commandManager.Execute(new SetPicturePropertiesCommand(croppedPicture, before, before with { CropRectangle = afterCrop }, "Crop picture"));
            }

            _dragMode = DragMode.None;
            _cropDragStartRect = null;
            _cropDragBeforeRectangle = null;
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

            // A LineFrame's endpoints were live-updated alongside its bounds during the drag (see
            // ApplyDrag) — captured and reverted the same way as the bounds themselves, so the command
            // below can restore both together.
            var isLine = frame is LineFrame && _dragStartLineEndpoints.ContainsKey((LineFrame)frame);
            double finalStartX = 0, finalStartY = 0, finalEndX = 0, finalEndY = 0;
            if (isLine)
            {
                var lineFrame = (LineFrame)frame;
                finalStartX = lineFrame.StartX;
                finalStartY = lineFrame.StartY;
                finalEndX = lineFrame.EndX;
                finalEndY = lineFrame.EndY;
            }

            // Revert to the pre-drag bounds so SetFrameBoundsCommand's constructor captures the
            // correct "old" state, then let the command apply the final state — every mutation ends
            // up going through the command manager (DESIGN.md section 5) even though the drag itself
            // mutated the frame live, for visual feedback, without a command per mouse-move event.
            var (startLeft, startTop, startRight, startBottom) = _dragStartBoundsByFrame[frame];
            frame.X = startLeft;
            frame.Y = startTop;
            frame.Width = startRight - startLeft;
            frame.Height = startBottom - startTop;

            if (isLine)
            {
                var lineFrame = (LineFrame)frame;
                var startPoints = _dragStartLineEndpoints[lineFrame];
                lineFrame.StartX = startPoints.StartX;
                lineFrame.StartY = startPoints.StartY;
                lineFrame.EndX = startPoints.EndX;
                lineFrame.EndY = startPoints.EndY;
            }

            var unchanged = Math.Abs(finalX - frame.X) < 0.01 && Math.Abs(finalY - frame.Y) < 0.01 &&
                             Math.Abs(finalWidth - frame.Width) < 0.01 && Math.Abs(finalHeight - frame.Height) < 0.01;
            if (!unchanged)
            {
                commands.Add(isLine
                    ? new SetLineBoundsCommand((LineFrame)frame, finalX, finalY, finalWidth, finalHeight, finalStartX, finalStartY, finalEndX, finalEndY, description)
                    : new SetFrameBoundsCommand(frame, finalX, finalY, finalWidth, finalHeight, description));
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
        _dragStartLineEndpoints.Clear();
        foreach (var frame in _selectedFrames)
        {
            _dragStartBoundsByFrame[frame] = (frame.X, frame.Y, frame.X + frame.Width, frame.Y + frame.Height);
            if (frame is LineFrame line)
            {
                _dragStartLineEndpoints[line] = (line.StartX, line.StartY, line.EndX, line.EndY);
            }
        }

        // Rotate, like resize, only ever reaches here with exactly one selected frame — rotating a
        // whole group together is a separate, harder feature (it would need repositioning every
        // member around the group's shared centre, not just spinning each one in place), left for
        // later rather than half-built here.
        if (mode == DragMode.Rotate)
        {
            _dragStartRotationDegrees = _selectedFrames[0].RotationDegrees;
        }

        _cropDragStartRect = null;
        _cropDragBeforeRectangle = null;
        if (_cropMode && mode != DragMode.Move && _selectedFrames is [PictureFrame picture])
        {
            _cropDragBeforeRectangle = picture.CropRectangle;
            _cropDragStartRect = picture.CropRectangle ?? FullImageRect(picture);
        }
    }

    private DocRectangle FullImageRect(PictureFrame picture) =>
        _publication.Media.TryGetValue(picture.MediaId, out var media)
            ? new DocRectangle(0, 0, media.PixelWidth, media.PixelHeight)
            : new DocRectangle(0, 0, 1, 1);

    private void ApplyDrag(SKPoint current)
    {
        if (_dragMode == DragMode.Rotate)
        {
            var frame = _selectedFrames[0];
            var (rotateLeft, rotateTop, rotateRight, rotateBottom) = _dragStartBoundsByFrame[frame];
            var centerX = (rotateLeft + rotateRight) / 2;
            var centerY = (rotateTop + rotateBottom) / 2;

            // Angle of the mouse from the frame's centre, measured clockwise from "straight up" (0°)
            // to match where the rotate handle itself sits at rest.
            var angleDeg = Math.Atan2(current.X - centerX, centerY - current.Y) * 180 / Math.PI;
            if (angleDeg < 0)
            {
                angleDeg += 360;
            }

            // Hold Shift to snap to 15° increments — the common case (square up a rotated frame, or
            // land exactly on 45°/90°) is fiddly to hit by hand otherwise.
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                angleDeg = Math.Round(angleDeg / 15) * 15 % 360;
            }

            frame.RotationDegrees = angleDeg;
            return;
        }

        if (_dragMode == DragMode.Move)
        {
            var dx = current.X - _dragStartPagePoint.X;
            var dy = current.Y - _dragStartPagePoint.Y;

            // Snap the whole selection together, from its combined bounding box, so a multi-select
            // move doesn't snap each frame separately and break their relative alignment.
            var minLeft = _selectedFrames.Min(f => _dragStartBoundsByFrame[f].Left);
            var minTop = _selectedFrames.Min(f => _dragStartBoundsByFrame[f].Top);
            var maxRight = _selectedFrames.Max(f => _dragStartBoundsByFrame[f].Right);
            var maxBottom = _selectedFrames.Max(f => _dragStartBoundsByFrame[f].Bottom);

            var tolerancePt = SnapTolerancePt();
            dx += (float)(BestSnapDelta([minLeft + dx, maxRight + dx, (minLeft + maxRight) / 2 + dx], GuidePositions(horizontal: false), tolerancePt) ?? 0);
            dy += (float)(BestSnapDelta([minTop + dy, maxBottom + dy, (minTop + maxBottom) / 2 + dy], GuidePositions(horizontal: true), tolerancePt) ?? 0);

            foreach (var frame in _selectedFrames)
            {
                var (left, top, _, _) = _dragStartBoundsByFrame[frame];
                frame.X = left + dx;
                frame.Y = top + dy;

                if (frame is LineFrame lineFrame && _dragStartLineEndpoints.TryGetValue(lineFrame, out var startPoints))
                {
                    lineFrame.StartX = startPoints.StartX + dx;
                    lineFrame.StartY = startPoints.StartY + dy;
                    lineFrame.EndX = startPoints.EndX + dx;
                    lineFrame.EndY = startPoints.EndY + dy;
                }
            }
            return;
        }

        // Resize: only ever reaches here with exactly one selected frame (enforced at mouse-down).
        var resizeFrame = _selectedFrames[0];
        var (l, t, r, b) = _dragStartBoundsByFrame[resizeFrame];

        // A rotated frame's handles are rotated too (DrawSelectionOverlay draws them that way) — undo
        // that rotation on the mouse point first, about the same centre the drag started from (the
        // angle itself can't change mid-resize; Rotate and Resize are separate, mutually exclusive
        // drag modes), so the rest of this method can keep comparing against the frame's plain,
        // unrotated edges exactly as it did before rotation existed.
        if (resizeFrame.RotationDegrees != 0)
        {
            current = RotatePointAroundCenter(current, (float)((l + r) / 2), (float)((t + b) / 2), -resizeFrame.RotationDegrees);
        }

        // Anchor-based resize: the edge(s) not attached to the dragged handle stay exactly where
        // they started, and the dragged edge(s) follow the mouse directly (not a delta) — Min/Max
        // below naturally lets a handle drag past the opposite edge and "flip" the frame rather than
        // needing special-cased flip logic.
        var newLeft = MovesLeft(_dragMode) ? current.X : l;
        var newTop = MovesTop(_dragMode) ? current.Y : t;
        var newRight = MovesRight(_dragMode) ? current.X : r;
        var newBottom = MovesBottom(_dragMode) ? current.Y : b;

        if (_cropDragStartRect is { } startCrop && resizeFrame is PictureFrame picture)
        {
            ApplyCropDrag(picture, startCrop, FullImageRect(picture), l, t, r, b, newLeft, newTop, newRight, newBottom);
            return;
        }

        // Snap only the edge(s) actually being dragged — unlike Move, a resize must never shift the
        // edges that are staying put.
        var resizeTolerancePt = SnapTolerancePt();
        if (MovesLeft(_dragMode)) newLeft = SnapCoordinate(newLeft, GuidePositions(horizontal: false), resizeTolerancePt);
        if (MovesRight(_dragMode)) newRight = SnapCoordinate(newRight, GuidePositions(horizontal: false), resizeTolerancePt);
        if (MovesTop(_dragMode)) newTop = SnapCoordinate(newTop, GuidePositions(horizontal: true), resizeTolerancePt);
        if (MovesBottom(_dragMode)) newBottom = SnapCoordinate(newBottom, GuidePositions(horizontal: true), resizeTolerancePt);

        resizeFrame.X = Math.Min(newLeft, newRight);
        resizeFrame.Width = Math.Max(MinFrameSizePt, Math.Abs(newRight - newLeft));
        resizeFrame.Y = Math.Min(newTop, newBottom);
        resizeFrame.Height = Math.Max(MinFrameSizePt, Math.Abs(newBottom - newTop));

        // Remap the endpoints to the same fractional position within the new box that they held
        // within the old one — the corner handles (the common case, since the default inserted line
        // runs corner to corner) stretch both ends exactly; the edge handles move only the end(s) on
        // that axis, which isn't a dedicated "drag this one endpoint" gesture but isn't nothing either.
        if (resizeFrame is LineFrame lineResize && _dragStartLineEndpoints.TryGetValue(lineResize, out var originalPoints))
        {
            var originalWidth = r - l;
            var originalHeight = b - t;
            var startFx = originalWidth > 0 ? (originalPoints.StartX - l) / originalWidth : 0;
            var startFy = originalHeight > 0 ? (originalPoints.StartY - t) / originalHeight : 0;
            var endFx = originalWidth > 0 ? (originalPoints.EndX - l) / originalWidth : 1;
            var endFy = originalHeight > 0 ? (originalPoints.EndY - t) / originalHeight : 1;

            lineResize.StartX = lineResize.X + startFx * lineResize.Width;
            lineResize.StartY = lineResize.Y + startFy * lineResize.Height;
            lineResize.EndX = lineResize.X + endFx * lineResize.Width;
            lineResize.EndY = lineResize.Y + endFy * lineResize.Height;
        }
    }

    private double SnapTolerancePt() => SnapToleranceScreenPx / Math.Max(GetPageScale(), 0.0001);

    /// <summary>
    /// Positions of this page's guides that constrain the given axis — a horizontal guide line
    /// constrains Y, a vertical one constrains X. Empty while editing a master page: guides belong to
    /// a real page, not a master, and aren't drawn in that mode either.
    /// </summary>
    private IEnumerable<double> GuidePositions(bool horizontal) =>
        _editingMaster is not null ? [] : CurrentPage.Guides.Where(g => g.IsHorizontal == horizontal).Select(g => g.Position);

    private static double SnapCoordinate(double value, IEnumerable<double> guidePositions, double tolerancePt)
    {
        var best = value;
        var bestDistance = tolerancePt;
        foreach (var position in guidePositions)
        {
            var distance = Math.Abs(position - value);
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = position;
            }
        }
        return best;
    }

    /// <summary>The smallest adjustment, among every candidate coordinate and every guide, that would bring some candidate within tolerance of some guide — null if none are close enough to snap.</summary>
    private static double? BestSnapDelta(double[] candidates, IEnumerable<double> guidePositions, double tolerancePt)
    {
        double? bestDelta = null;
        var bestAbs = tolerancePt;
        foreach (var position in guidePositions)
        {
            foreach (var candidate in candidates)
            {
                var delta = position - candidate;
                if (Math.Abs(delta) <= bestAbs)
                {
                    bestAbs = Math.Abs(delta);
                    bestDelta = delta;
                }
            }
        }
        return bestDelta;
    }

    /// <summary>
    /// A handle drag in crop mode: the frame's own bounds never move (<paramref name="l"/>/<paramref name="t"/>/<paramref name="r"/>/<paramref name="b"/> stay put), only how much of the
    /// source image is visible changes. The drag is expressed as "fraction of the frame's own box" —
    /// independent of the picture's <see cref="PictureFitMode"/>, which only matters for how the result
    /// is displayed, not for this — then mapped onto <paramref name="startCrop"/>'s source pixels.
    /// Unlike frame resize, each dragged edge is clamped so it can't cross its own opposite edge or the
    /// source image's own bounds — expanding crop widens the visible window back towards the full image, it never invents pixels beyond it.
    /// </summary>
    private static void ApplyCropDrag(PictureFrame picture, DocRectangle startCrop, DocRectangle fullImage, double l, double t, double r, double b, double newLeft, double newTop, double newRight, double newBottom)
    {
        var frameWidth = r - l;
        var frameHeight = b - t;
        if (frameWidth <= 0 || frameHeight <= 0)
        {
            return;
        }

        var scaleX = startCrop.Width / frameWidth;
        var scaleY = startCrop.Height / frameHeight;

        var cropLeft = startCrop.X + (newLeft - l) * scaleX;
        var cropRight = startCrop.X + (newRight - l) * scaleX;
        var cropTop = startCrop.Y + (newTop - t) * scaleY;
        var cropBottom = startCrop.Y + (newBottom - t) * scaleY;

        const double minCropPx = 1;
        cropLeft = Math.Clamp(cropLeft, 0, fullImage.Width - minCropPx);
        cropTop = Math.Clamp(cropTop, 0, fullImage.Height - minCropPx);
        cropRight = Math.Clamp(cropRight, cropLeft + minCropPx, fullImage.Width);
        cropBottom = Math.Clamp(cropBottom, cropTop + minCropPx, fullImage.Height);

        picture.CropRectangle = new DocRectangle(cropLeft, cropTop, cropRight - cropLeft, cropBottom - cropTop);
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

        foreach (var frame in CurrentFrames)
        {
            var intersects = frame.X < maxX && frame.X + frame.Width > minX &&
                              frame.Y < maxY && frame.Y + frame.Height > minY;
            if (!intersects)
            {
                continue;
            }

            // Touching one member of a group through the marquee brings in the whole group, same as a
            // direct click would — a marquee that happened to clip just one member shouldn't split it
            // off from the rest.
            foreach (var frame2 in ExpandGroup(frame))
            {
                if (!_selectedFrames.Contains(frame2))
                {
                    _selectedFrames.Add(frame2);
                }
            }
        }
    }

    private static bool MovesLeft(DragMode m) => m is DragMode.ResizeTopLeft or DragMode.ResizeLeft or DragMode.ResizeBottomLeft;
    private static bool MovesRight(DragMode m) => m is DragMode.ResizeTopRight or DragMode.ResizeRight or DragMode.ResizeBottomRight;
    private static bool MovesTop(DragMode m) => m is DragMode.ResizeTopLeft or DragMode.ResizeTop or DragMode.ResizeTopRight;
    private static bool MovesBottom(DragMode m) => m is DragMode.ResizeBottomLeft or DragMode.ResizeBottom or DragMode.ResizeBottomRight;

    private void UpdateHoverCursor(SKPoint point)
    {
        if (_selectedFrames.Count == 1 && CurrentFrames.Contains(_selectedFrames[0]))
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
        return CurrentFrames.OrderByDescending(f => f.ZOrder).FirstOrDefault(frame => IsInsideFrame(frame, point));
    }

    private static bool IsInsideFrame(Frame frame, SKPoint point)
    {
        var local = ToFrameLocalPoint(frame, point);
        return local.X >= frame.X && local.X <= frame.X + frame.Width &&
               local.Y >= frame.Y && local.Y <= frame.Y + frame.Height;
    }

    /// <summary>
    /// Converts a page-space point into the frame's own unrotated space, by rotating it the opposite
    /// way around the frame's centre — lets every other piece of hit-testing/drag math (written before
    /// rotation existed, comparing against a frame's plain X/Y/Width/Height) keep working unchanged for
    /// a rotated frame too, instead of each needing to learn about <see cref="Frame.RotationDegrees"/>.
    /// </summary>
    private static SKPoint ToFrameLocalPoint(Frame frame, SKPoint point)
    {
        var centerX = (float)(frame.X + frame.Width / 2);
        var centerY = (float)(frame.Y + frame.Height / 2);
        return RotatePointAroundCenter(point, centerX, centerY, -frame.RotationDegrees);
    }

    private static SKPoint RotatePointAroundCenter(SKPoint point, float centerX, float centerY, double degrees)
    {
        if (degrees == 0)
        {
            return point;
        }

        var angleRad = degrees * Math.PI / 180;
        var cos = (float)Math.Cos(angleRad);
        var sin = (float)Math.Sin(angleRad);
        var dx = point.X - centerX;
        var dy = point.Y - centerY;
        return new SKPoint(centerX + dx * cos - dy * sin, centerY + dx * sin + dy * cos);
    }

    /// <summary>Finds a guide within a few screen pixels of the click, if any — checked before frame hit-testing, since a thin guide line is easy to miss if frames always took priority.</summary>
    private Guide? HitTestGuide(SKPoint point)
    {
        if (_editingMaster is not null)
        {
            return null;
        }

        var tolerancePt = SnapTolerancePt();
        foreach (var guide in CurrentPage.Guides)
        {
            if (guide.IsHorizontal
                ? Math.Abs(point.Y - guide.Position) <= tolerancePt && point.X >= 0 && point.X <= _publication.PageWidthPt
                : Math.Abs(point.X - guide.Position) <= tolerancePt && point.Y >= 0 && point.Y <= _publication.PageHeightPt)
            {
                return guide;
            }
        }
        return null;
    }

    private DragMode HitTestHandle(Frame frame, SKPoint point)
    {
        var scale = GetPageScale();
        if (scale <= 0)
        {
            return DragMode.None;
        }

        var local = ToFrameLocalPoint(frame, point);
        var tolerance = HandleScreenPx / scale;

        // Not while actively cropping that frame — the 8 handles are already repurposed to drag the
        // crop window there, and a rotate-while-cropping gesture isn't a thing Publisher itself does.
        if (!_cropMode)
        {
            var rotateHandleX = (frame.X + frame.X + frame.Width) / 2;
            var rotateHandleY = frame.Y - RotateHandleScreenPx / scale;
            if (Math.Abs(local.X - rotateHandleX) <= tolerance && Math.Abs(local.Y - rotateHandleY) <= tolerance)
            {
                return DragMode.Rotate;
            }
        }

        foreach (var (mode, hx, hy) in GetHandles(frame.X, frame.Y, frame.X + frame.Width, frame.Y + frame.Height))
        {
            if (Math.Abs(local.X - hx) <= tolerance && Math.Abs(local.Y - hy) <= tolerance)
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

    /// <summary>
    /// Draws the dashed selection outline, plus the 8 resize handles and a rotate handle when
    /// <paramref name="drawHandles"/> (only for a single-frame selection), in page-point space so they
    /// stay the same screen size regardless of page size or window zoom. Wrapped in the same
    /// rotate-about-centre canvas transform <see cref="Pagewright.Render.PageRenderer"/> uses to draw
    /// the frame itself, so the overlay visually tracks a rotated frame instead of sitting where the
    /// frame would be at 0°.
    /// </summary>
    private void DrawSelectionOverlay(SKCanvas canvas, Frame frame, float scale, bool drawHandles, bool cropHighlight = false)
    {
        canvas.Save();
        var centerX = (float)(frame.X + frame.Width / 2);
        var centerY = (float)(frame.Y + frame.Height / 2);
        canvas.RotateDegrees((float)frame.RotationDegrees, centerX, centerY);

        var left = frame.X;
        var top = frame.Y;
        var right = frame.X + frame.Width;
        var bottom = frame.Y + frame.Height;

        using var outline = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = cropHighlight ? SKColors.Orange : SKColors.DodgerBlue,
            StrokeWidth = 1.5f / scale,
            PathEffect = SKPathEffect.CreateDash(new[] { 4f / scale, 3f / scale }, 0),
            IsAntialias = true,
        };
        canvas.DrawRect(SKRect.Create((float)left, (float)top, (float)(right - left), (float)(bottom - top)), outline);

        if (!drawHandles)
        {
            canvas.Restore();
            return;
        }

        var handleSize = HandleScreenPx / scale;
        using var handleFill = new SKPaint { Style = SKPaintStyle.Fill, Color = SKColors.White, IsAntialias = true };
        using var handleStroke = new SKPaint { Style = SKPaintStyle.Stroke, Color = cropHighlight ? SKColors.Orange : SKColors.DodgerBlue, StrokeWidth = 1f / scale, IsAntialias = true };

        foreach (var (_, hx, hy) in GetHandles(left, top, right, bottom))
        {
            var handleRect = SKRect.Create((float)(hx - handleSize / 2), (float)(hy - handleSize / 2), (float)handleSize, (float)handleSize);
            canvas.DrawRect(handleRect, handleFill);
            canvas.DrawRect(handleRect, handleStroke);
        }

        if (!cropHighlight)
        {
            var midX = (left + right) / 2;
            var rotateHandleY = top - RotateHandleScreenPx / scale;
            var rotateRadius = handleSize / 2;
            canvas.DrawLine((float)midX, (float)top, (float)midX, (float)rotateHandleY, handleStroke);
            canvas.DrawCircle((float)midX, (float)rotateHandleY, (float)rotateRadius, handleFill);
            canvas.DrawCircle((float)midX, (float)rotateHandleY, (float)rotateRadius, handleStroke);
        }

        canvas.Restore();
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

    /// <summary>Small red corner mark on a frame whose text didn't all fit (DESIGN.md: frames don't auto-grow on their own; this is the only sign a reader gets that something's cut off).</summary>
    private static void DrawOverflowIndicator(SKCanvas canvas, Frame frame, float scale)
    {
        var size = 7f / scale;
        var x = (float)(frame.X + frame.Width);
        var y = (float)(frame.Y + frame.Height);

        using var path = new SKPath();
        path.MoveTo(x - size, y);
        path.LineTo(x, y);
        path.LineTo(x, y - size);
        path.Close();

        using var paint = new SKPaint { Style = SKPaintStyle.Fill, Color = SKColors.Red, IsAntialias = true };
        canvas.DrawPath(path, paint);
    }

    private void DrawGuide(SKCanvas canvas, Guide guide, float scale)
    {
        using var paint = new SKPaint
        {
            Color = SKColors.Magenta,
            StrokeWidth = 1f / scale,
            PathEffect = SKPathEffect.CreateDash([6f / scale, 4f / scale], 0),
        };

        if (guide.IsHorizontal)
        {
            canvas.DrawLine(0, (float)guide.Position, (float)_publication.PageWidthPt, (float)guide.Position, paint);
        }
        else
        {
            canvas.DrawLine((float)guide.Position, 0, (float)guide.Position, (float)_publication.PageHeightPt, paint);
        }
    }

    // --- rulers and guides (DESIGN.md section 9 phase 2) -------------------------------------------

    private void AddHorizontalGuideButton_Click(object sender, RoutedEventArgs e) =>
        _commandManager.Execute(new AddGuideCommand(CurrentPage, new Guide { IsHorizontal = true, Position = _publication.PageHeightPt / 2 }));

    private void AddVerticalGuideButton_Click(object sender, RoutedEventArgs e) =>
        _commandManager.Execute(new AddGuideCommand(CurrentPage, new Guide { IsHorizontal = false, Position = _publication.PageWidthPt / 2 }));

    private void HorizontalRuler_PaintSurface(object? sender, SKPaintSurfaceEventArgs e) =>
        DrawRuler(e.Surface.Canvas, e.Info.Width, e.Info.Height, horizontal: true);

    private void VerticalRuler_PaintSurface(object? sender, SKPaintSurfaceEventArgs e) =>
        DrawRuler(e.Surface.Canvas, e.Info.Width, e.Info.Height, horizontal: false);

    /// <summary>
    /// Ticks every 10pt, labelled every 50pt, in points — the unit <see cref="Frame"/> geometry
    /// already uses throughout the model, so a ruler reading matches what's stored with no
    /// conversion. Uses the same <see cref="GetPageScale"/> as the main canvas, so a position here
    /// lines up exactly with that position on the page.
    /// </summary>
    private void DrawRuler(SKCanvas canvas, int widthPx, int heightPx, bool horizontal)
    {
        canvas.Clear(new SKColor(0xE0, 0xE0, 0xE0));
        var scale = GetPageScale();
        if (scale <= 0)
        {
            return;
        }

        var pageLengthPt = horizontal ? _publication.PageWidthPt : _publication.PageHeightPt;
        using var tickPaint = new SKPaint { Color = SKColors.Gray, StrokeWidth = 1 };
        using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var font = new SKFont { Size = 9 };

        for (var pt = 0; pt <= pageLengthPt; pt += 10)
        {
            var screenPos = (float)(pt * scale);
            var isMajor = pt % 50 == 0;
            var tickLength = isMajor ? 10f : 5f;

            if (horizontal)
            {
                canvas.DrawLine(screenPos, heightPx - tickLength, screenPos, heightPx, tickPaint);
                if (isMajor)
                {
                    canvas.DrawText(pt.ToString(), screenPos + 2, 10, font, textPaint);
                }
            }
            else
            {
                canvas.DrawLine(widthPx - tickLength, screenPos, widthPx, screenPos, tickPaint);
                if (isMajor)
                {
                    canvas.Save();
                    canvas.Translate(9, screenPos - 2);
                    canvas.RotateDegrees(-90);
                    canvas.DrawText(pt.ToString(), 0, 0, font, textPaint);
                    canvas.Restore();
                }
            }
        }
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
        if (_editingFrame is not null)
        {
            // Ctrl+Z/Y are deliberately inert mid-edit rather than undoing something from before
            // typing started — see CommitTextEdit and PROGRESS.md.
            HandleTextEditKey(e);
            return;
        }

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
        UndoMenuItem.IsEnabled = _commandManager.CanUndo;
        RedoMenuItem.IsEnabled = _commandManager.CanRedo;
    }

    private void DeleteSelectedFrames()
    {
        var commands = _selectedFrames.Select(frame => (ICommand)new DeleteFrameCommand(CurrentFrames, frame)).ToList();
        ExecuteAsOne(commands, "Delete frame");
        _selectedFrames.Clear();
    }

    // --- Edit menu: thin wrappers over the same methods Ctrl+X/C/V/A and Delete already call from
    // HandleTextEditKey/Window_KeyDown, so the menu and the keyboard shortcuts can never drift apart. ---

    private void EditCutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_editingFrame is not { } frame)
        {
            StatusText.Text = "Double-click into a text frame first.";
            return;
        }
        CutSelection(frame, _publication.Stories[frame.StoryId]);
    }

    private void EditCopyMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_editingFrame is not { } frame)
        {
            StatusText.Text = "Double-click into a text frame first.";
            return;
        }
        CopySelection(_publication.Stories[frame.StoryId]);
    }

    private void EditPasteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_editingFrame is not { } frame)
        {
            StatusText.Text = "Double-click into a text frame first.";
            return;
        }
        PasteIntoStory(frame, _publication.Stories[frame.StoryId]);
    }

    private void EditSelectAllMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_editingFrame is not { } frame)
        {
            StatusText.Text = "Double-click into a text frame first.";
            return;
        }
        SelectAll(_publication.Stories[frame.StoryId]);
    }

    /// <summary>Same "what does Delete mean right now" dispatch as <see cref="Window_KeyDown"/>: inside a text edit, delete the selection (or the next character); otherwise delete the selected frame(s).</summary>
    private void EditDeleteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_editingFrame is { } frame)
        {
            DeleteSelectionOrForward(frame, _publication.Stories[frame.StoryId]);
            return;
        }
        if (_selectedFrames.Count > 0)
        {
            DeleteSelectedFrames();
            return;
        }
        StatusText.Text = "Nothing selected to delete.";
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

        var others = CurrentFrames.Except(_selectedFrames).ToList();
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

    // --- rotate, group, align, distribute (DESIGN.md section 9 phase 2's selection bullet) --------

    private void RotateClockwiseMenuItem_Click(object sender, RoutedEventArgs e) => RotateBy(90);

    private void RotateCounterclockwiseMenuItem_Click(object sender, RoutedEventArgs e) => RotateBy(-90);

    /// <summary>A quick step-rotate alternative to dragging the rotate handle — single-frame only, same as the handle itself.</summary>
    private void RotateBy(double delta)
    {
        if (_selectedFrames is not [var frame])
        {
            StatusText.Text = "Select a single frame first.";
            return;
        }

        var before = frame.RotationDegrees;
        var after = (before + delta) % 360;
        if (after < 0)
        {
            after += 360;
        }

        _commandManager.Execute(new SetFrameRotationCommand(frame, before, after));
    }

    private void GroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFrames.Count < 2)
        {
            StatusText.Text = "Select two or more frames first.";
            return;
        }

        var groupId = Guid.NewGuid();
        var commands = _selectedFrames.Select(frame => (ICommand)new SetFrameGroupCommand(frame, groupId)).ToList();
        ExecuteAsOne(commands, "Group");
    }

    private void UngroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var grouped = _selectedFrames.Where(f => f.GroupId is not null).ToList();
        if (grouped.Count == 0)
        {
            StatusText.Text = "Select a grouped frame first.";
            return;
        }

        var commands = grouped.Select(frame => (ICommand)new SetFrameGroupCommand(frame, null)).ToList();
        ExecuteAsOne(commands, "Ungroup");
    }

    private enum AlignEdge { Left, CenterHorizontal, Right, Top, CenterVertical, Bottom }

    private void AlignLeftMenuItem_Click(object sender, RoutedEventArgs e) => AlignSelection(AlignEdge.Left);
    private void AlignCenterHorizontalMenuItem_Click(object sender, RoutedEventArgs e) => AlignSelection(AlignEdge.CenterHorizontal);
    private void AlignRightMenuItem_Click(object sender, RoutedEventArgs e) => AlignSelection(AlignEdge.Right);
    private void AlignTopMenuItem_Click(object sender, RoutedEventArgs e) => AlignSelection(AlignEdge.Top);
    private void AlignMiddleMenuItem_Click(object sender, RoutedEventArgs e) => AlignSelection(AlignEdge.CenterVertical);
    private void AlignBottomMenuItem_Click(object sender, RoutedEventArgs e) => AlignSelection(AlignEdge.Bottom);

    /// <summary>
    /// Every distinct group among the selected frames, plus every ungrouped frame on its own — the set
    /// of things Align/Distribute should each treat as one unit, so aligning a selection that includes
    /// a group slides the group as a whole rather than collapsing its members on top of each other.
    /// </summary>
    private List<List<Frame>> AlignableUnits() =>
        _selectedFrames
            .GroupBy(f => f.GroupId)
            .SelectMany(g => g.Key is null ? g.Select(f => new List<Frame> { f }) : [g.ToList()])
            .ToList();

    private void AlignSelection(AlignEdge edge)
    {
        if (_selectedFrames.Count < 2)
        {
            StatusText.Text = "Select two or more frames first.";
            return;
        }

        var units = AlignableUnits();
        if (units.Count < 2)
        {
            StatusText.Text = "Select frames from more than one group.";
            return;
        }

        var overallLeft = _selectedFrames.Min(f => f.X);
        var overallTop = _selectedFrames.Min(f => f.Y);
        var overallRight = _selectedFrames.Max(f => f.X + f.Width);
        var overallBottom = _selectedFrames.Max(f => f.Y + f.Height);

        var commands = new List<ICommand>();
        foreach (var unit in units)
        {
            var unitLeft = unit.Min(f => f.X);
            var unitTop = unit.Min(f => f.Y);
            var unitRight = unit.Max(f => f.X + f.Width);
            var unitBottom = unit.Max(f => f.Y + f.Height);

            double dx = 0, dy = 0;
            switch (edge)
            {
                case AlignEdge.Left: dx = overallLeft - unitLeft; break;
                case AlignEdge.Right: dx = overallRight - unitRight; break;
                case AlignEdge.CenterHorizontal: dx = (overallLeft + overallRight) / 2 - (unitLeft + unitRight) / 2; break;
                case AlignEdge.Top: dy = overallTop - unitTop; break;
                case AlignEdge.Bottom: dy = overallBottom - unitBottom; break;
                case AlignEdge.CenterVertical: dy = (overallTop + overallBottom) / 2 - (unitTop + unitBottom) / 2; break;
            }

            if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01)
            {
                continue;
            }

            foreach (var frame in unit)
            {
                commands.Add(TranslateFrameCommand(frame, dx, dy, "Align"));
            }
        }

        ExecuteAsOne(commands, "Align");
    }

    /// <summary>
    /// A pure translation of a frame by (dx, dy) — Width/Height unchanged — as one undoable command.
    /// Carries a <see cref="LineFrame"/>'s endpoints along with it, since Align and Distribute only
    /// ever move a frame bodily, never resize it, so the endpoints just need the same (dx, dy) applied,
    /// not the fraction-remapping a resize would need.
    /// </summary>
    private static ICommand TranslateFrameCommand(Frame frame, double dx, double dy, string description) =>
        frame is LineFrame line
            ? new SetLineBoundsCommand(line, frame.X + dx, frame.Y + dy, frame.Width, frame.Height, line.StartX + dx, line.StartY + dy, line.EndX + dx, line.EndY + dy, description)
            : new SetFrameBoundsCommand(frame, frame.X + dx, frame.Y + dy, frame.Width, frame.Height, description);

    private void DistributeHorizontallyMenuItem_Click(object sender, RoutedEventArgs e) => DistributeSelection(horizontal: true);

    private void DistributeVerticallyMenuItem_Click(object sender, RoutedEventArgs e) => DistributeSelection(horizontal: false);

    /// <summary>Spaces the selected units evenly between the two extreme ones, which stay put — the common "equal gaps" meaning of distribute, not equal centre-to-centre spacing.</summary>
    private void DistributeSelection(bool horizontal)
    {
        var units = AlignableUnits();
        if (units.Count < 3)
        {
            StatusText.Text = "Select three or more frames (or groups) first.";
            return;
        }

        var ordered = units
            .Select(unit => (
                Unit: unit,
                Low: horizontal ? unit.Min(f => f.X) : unit.Min(f => f.Y),
                High: horizontal ? unit.Max(f => f.X + f.Width) : unit.Max(f => f.Y + f.Height)))
            .OrderBy(u => (u.Low + u.High) / 2)
            .ToList();

        var span = ordered[^1].High - ordered[0].Low;
        var totalSize = ordered.Sum(u => u.High - u.Low);
        var gap = (span - totalSize) / (ordered.Count - 1);

        var commands = new List<ICommand>();
        var cursor = ordered[0].Low;
        foreach (var (unit, low, high) in ordered)
        {
            var delta = cursor - low;
            if (Math.Abs(delta) > 0.01)
            {
                foreach (var frame in unit)
                {
                    commands.Add(horizontal
                        ? TranslateFrameCommand(frame, delta, 0, "Distribute")
                        : TranslateFrameCommand(frame, 0, delta, "Distribute"));
                }
            }
            cursor += (high - low) + gap;
        }

        ExecuteAsOne(commands, "Distribute");
    }

    // --- picture frame editing (DESIGN.md section 9 phase 2) --------------------------------------

    private PictureFrame? SelectedPictureFrame => _selectedFrames is [PictureFrame picture] ? picture : null;

    private const string ImageFileFilter =
        "Image files (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tiff)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tiff";

    private void InsertPictureButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = ImageFileFilter };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        MediaItem media;
        try
        {
            media = DecodeImageFile(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, "Couldn't open image", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _publication.Media[media.Id] = media;

        // Default size: fit within a reasonable on-page footprint without distorting the image's own
        // aspect ratio, rather than always inserting at its full (often far too large) pixel size.
        const double maxInsertWidthPt = 200;
        var scale = media.PixelWidth > maxInsertWidthPt ? maxInsertWidthPt / media.PixelWidth : 1;
        var width = media.PixelWidth * scale;
        var height = media.PixelHeight * scale;

        var frame = new PictureFrame
        {
            MediaId = media.Id,
            X = (_publication.PageWidthPt - width) / 2,
            Y = (_publication.PageHeightPt - height) / 2,
            Width = width,
            Height = height,
            ZOrder = CurrentFrames.Count == 0 ? 0 : CurrentFrames.Max(f => f.ZOrder) + 1,
        };

        _commandManager.Execute(new AddFrameCommand(CurrentFrames, frame));
        _selectedFrames.Clear();
        _selectedFrames.Add(frame);
        StatusText.Text = $"Inserted {Path.GetFileName(dialog.FileName)}";
    }

    private void ReplaceImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPictureFrame is not { } frame)
        {
            StatusText.Text = "Select a picture frame first.";
            return;
        }

        var dialog = new OpenFileDialog { Filter = ImageFileFilter };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        MediaItem media;
        try
        {
            media = DecodeImageFile(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, "Couldn't open image", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _publication.Media[media.Id] = media;

        var before = PictureProperties.From(frame);
        // A new image resets any crop — the old crop rectangle was in the old image's own pixel
        // space, and would frame the wrong thing (or fall outside the new image) otherwise.
        var after = before with { MediaId = media.Id, CropRectangle = null };
        _commandManager.Execute(new SetPicturePropertiesCommand(frame, before, after, "Replace image"));
        StatusText.Text = $"Replaced with {Path.GetFileName(dialog.FileName)}";
    }

    private static MediaItem DecodeImageFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var data = SKData.CreateCopy(bytes);
        using var bitmap = SKBitmap.Decode(data) ?? throw new NotSupportedException($"{Path.GetFileName(path)} isn't a supported image format.");

        var mimeType = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".tiff" => "image/tiff",
            _ => "application/octet-stream",
        };

        return new MediaItem { MimeType = mimeType, Bytes = bytes, PixelWidth = bitmap.Width, PixelHeight = bitmap.Height };
    }

    private void PictureFitModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPictureControlsEvent || SelectedPictureFrame is not { } frame || PictureFitModeCombo.SelectedIndex < 0)
        {
            return;
        }

        var fitMode = (PictureFitMode)PictureFitModeCombo.SelectedIndex;
        if (fitMode == frame.FitMode)
        {
            return;
        }

        var before = PictureProperties.From(frame);
        _commandManager.Execute(new SetPicturePropertiesCommand(frame, before, before with { FitMode = fitMode }, "Change picture fit"));
    }

    private void FlipHorizontalButton_Click(object sender, RoutedEventArgs e) => ApplyFlip(PictureFlip.Horizontal);

    private void FlipVerticalButton_Click(object sender, RoutedEventArgs e) => ApplyFlip(PictureFlip.Vertical);

    private void ApplyFlip(PictureFlip axis)
    {
        if (SelectedPictureFrame is not { } frame)
        {
            StatusText.Text = "Select a picture frame first.";
            return;
        }

        var before = PictureProperties.From(frame);
        _commandManager.Execute(new SetPicturePropertiesCommand(frame, before, before with { Flip = before.Flip ^ axis }, "Flip picture"));
    }

    private void CropToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPictureFrame is null)
        {
            CropToggleButton.IsChecked = false;
            StatusText.Text = "Select a picture frame first.";
            return;
        }

        _cropMode = CropToggleButton.IsChecked == true;
    }

    private void ResetCropButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPictureFrame is not { } frame || frame.CropRectangle is null)
        {
            return;
        }

        var before = PictureProperties.From(frame);
        _commandManager.Execute(new SetPicturePropertiesCommand(frame, before, before with { CropRectangle = null }, "Reset crop"));
    }

    /// <summary>
    /// Keeps the fit-mode combo and crop toggle in step with the current selection — called once per
    /// paint (SkCanvas_PaintSurface already runs every frame) rather than threaded through every one
    /// of the several places <see cref="_selectedFrames"/> changes, which would be easy to miss one of.
    /// </summary>
    private void RefreshPictureControls()
    {
        var frame = SelectedPictureFrame;
        var enabled = frame is not null;

        PictureToolsPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        ReplaceImageButton.IsEnabled = enabled;
        PictureFitModeCombo.IsEnabled = enabled;
        FlipHorizontalButton.IsEnabled = enabled;
        FlipVerticalButton.IsEnabled = enabled;
        CropToggleButton.IsEnabled = enabled;
        ResetCropButton.IsEnabled = enabled;

        if (frame is null)
        {
            _cropMode = false;
            CropToggleButton.IsChecked = false;
            return;
        }

        _suppressPictureControlsEvent = true;
        PictureFitModeCombo.SelectedIndex = (int)frame.FitMode;
        _suppressPictureControlsEvent = false;
    }

    /// <summary>Shows the Bold/Italic/Font/Size row only while actively editing a text frame — same per-paint-frame refresh pattern as <see cref="RefreshPictureControls"/>, for the same reason.</summary>
    private void RefreshTextFormattingControls()
    {
        TextFormattingPanel.Visibility = _editingFrame is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- in-place text editing (DESIGN.md section 9 phase 2) --------------------------------------

    private void BeginTextEdit(TextFrame frame, SKPoint clickPointPage)
    {
        _editingFrame = frame;
        _textEditBeforeHeight = frame.Height;
        var story = _publication.Stories[frame.StoryId];
        _textEditBeforeSnapshot = StoryEditor.CloneParagraphs(story.Paragraphs);

        // The frame might already be overflowing from import, before any typing — grow it now so
        // you can see the whole thing you're about to edit, not just what fit before.
        GrowFrameIfOverflowing(frame, story);

        var layout = _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);
        _caretPosition = TextHitTester.HitTest(layout, clickPointPage.X - frame.X, clickPointPage.Y - frame.Y);
        _selectionAnchor = null;
        _desiredCaretX = null;
        _caretLineAffinity = null;
    }

    /// <summary>
    /// Ends the current text-edit session, pushing the net change as one undo/redo step (not one per
    /// keystroke) — the same "revert live state, then let the command apply it" pattern as frame move/
    /// resize. Bundles any live auto-grow (<see cref="GrowFrameIfOverflowing"/>) into the same step, so
    /// undoing the edit also undoes the size change that came with it. A no-op, pushing nothing, if
    /// nothing actually changed.
    /// </summary>
    private void CommitTextEdit()
    {
        if (_editingFrame is null)
        {
            return;
        }

        var frame = _editingFrame;
        var before = _textEditBeforeSnapshot ?? [];
        var beforeHeight = _textEditBeforeHeight;
        _editingFrame = null;
        _textEditBeforeSnapshot = null;
        _selectionAnchor = null;
        _desiredCaretX = null;
        _caretLineAffinity = null;

        if (!_publication.Stories.TryGetValue(frame.StoryId, out var story))
        {
            return;
        }

        var after = StoryEditor.CloneParagraphs(story.Paragraphs);
        var afterHeight = frame.Height;

        ReplaceParagraphs(story, before);
        frame.Height = beforeHeight;

        var textChanged = !StoryEditor.ParagraphsEqual(before, after);
        var heightChanged = Math.Abs(afterHeight - beforeHeight) > 0.01;
        if (!textChanged && !heightChanged)
        {
            return;
        }

        var commands = new List<ICommand>();
        if (heightChanged)
        {
            commands.Add(new SetFrameBoundsCommand(frame, frame.X, frame.Y, frame.Width, afterHeight, "Grow text frame"));
        }
        if (textChanged)
        {
            commands.Add(new SetStoryTextCommand(story, before, after));
        }

        ExecuteAsOne(commands, "Edit text");
    }

    /// <summary>
    /// If the frame's current text doesn't all fit at its current height, grows it just enough to show
    /// all of it. Frames don't auto-grow by default in Publisher either, but leaving text invisible
    /// with no explanation while actively typing into it is worse than temporarily growing the box —
    /// the grown height is undoable together with the edit that caused it (<see cref="CommitTextEdit"/>).
    /// Width, margins and column layout are unchanged, so this doesn't re-flow line breaks, only how
    /// many of the already-broken lines are visible.
    /// </summary>
    private void GrowFrameIfOverflowing(TextFrame frame, Story story)
    {
        var layout = _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);
        if (!layout.Overflowed)
        {
            return;
        }

        var originalHeight = frame.Height;
        frame.Height = 100_000;
        var fullLayout = _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);
        frame.Height = originalHeight;

        if (fullLayout.Lines.Count == 0)
        {
            return;
        }

        var lastLine = fullLayout.Lines[^1];
        var neededHeight = lastLine.Top + lastLine.Height + frame.MarginTopPt + frame.MarginBottomPt;
        frame.Height = Math.Max(originalHeight, neededHeight);
    }

    private static void ReplaceParagraphs(Story story, List<Paragraph> snapshot)
    {
        story.Paragraphs.Clear();
        story.Paragraphs.AddRange(StoryEditor.CloneParagraphs(snapshot));
    }

    private void HandleTextEditKey(KeyEventArgs e)
    {
        var frame = _editingFrame!;
        var story = _publication.Stories[frame.StoryId];
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var previousCaret = _caretPosition;

        // Up/Down/PageUp/PageDown manage _desiredCaretX/_caretLineAffinity themselves, to keep a column
        // and a line remembered across a run of consecutive presses (B2, B3). Everything else —
        // including Home/End, which resolve the caret's *current* line fresh each time — starts from a
        // clean slate, the same as pressing any other key always has.
        if (e.Key is not (Key.Up or Key.Down or Key.PageUp or Key.PageDown))
        {
            _desiredCaretX = null;
            _caretLineAffinity = null;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            switch (e.Key)
            {
                case Key.A:
                    SelectAll(story);
                    e.Handled = true;
                    return;
                case Key.C:
                    CopySelection(story);
                    e.Handled = true;
                    return;
                case Key.X:
                    CutSelection(frame, story);
                    e.Handled = true;
                    return;
                case Key.V:
                    PasteIntoStory(frame, story);
                    e.Handled = true;
                    return;
                case Key.B:
                    ApplyCharacterFormatting(style => style.Bold = !(style.Bold ?? false));
                    e.Handled = true;
                    return;
                case Key.I:
                    ApplyCharacterFormatting(style => style.Italic = !(style.Italic ?? false));
                    e.Handled = true;
                    return;
            }
        }

        switch (e.Key)
        {
            case Key.Escape:
                CommitTextEdit();
                break;
            case Key.Back:
                DeleteSelectionOrBackward(frame, story);
                break;
            case Key.Delete:
                DeleteSelectionOrForward(frame, story);
                break;
            case Key.Enter:
                if (HasSelection)
                {
                    _caretPosition = StoryEditor.DeleteRange(story, _selectionAnchor!.Value, _caretPosition);
                    _selectionAnchor = null;
                }
                _caretPosition = StoryEditor.InsertParagraphBreak(story, _caretPosition);
                GrowFrameIfOverflowing(frame, story);
                break;
            case Key.Left:
                SetCaret(MoveCaretLeft(story, _caretPosition), shift, previousCaret);
                break;
            case Key.Right:
                SetCaret(MoveCaretRight(story, _caretPosition), shift, previousCaret);
                break;
            case Key.Up:
                SetCaret(MoveCaretVertical(frame, story, _caretPosition, up: true), shift, previousCaret);
                break;
            case Key.Down:
                SetCaret(MoveCaretVertical(frame, story, _caretPosition, up: false), shift, previousCaret);
                break;
            case Key.PageUp:
                SetCaret(MoveCaretByPage(frame, story, _caretPosition, up: true), shift, previousCaret);
                break;
            case Key.PageDown:
                SetCaret(MoveCaretByPage(frame, story, _caretPosition, up: false), shift, previousCaret);
                break;
            case Key.Home:
                SetCaret(MoveCaretToLineEdge(frame, story, _caretPosition, start: true), shift, previousCaret);
                break;
            case Key.End:
                SetCaret(MoveCaretToLineEdge(frame, story, _caretPosition, start: false), shift, previousCaret);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>A plain arrow/Home/End collapses any selection to the new caret; holding Shift extends it instead, anchoring at wherever the caret was before this keypress if nothing was already selected.</summary>
    private void SetCaret(CaretPosition newPosition, bool extendSelection, CaretPosition previousCaret)
    {
        _selectionAnchor = extendSelection ? _selectionAnchor ?? previousCaret : null;
        _caretPosition = newPosition;
    }

    private void DeleteSelectionOrBackward(TextFrame frame, Story story)
    {
        if (HasSelection)
        {
            _caretPosition = StoryEditor.DeleteRange(story, _selectionAnchor!.Value, _caretPosition);
            _selectionAnchor = null;
        }
        else if (StoryEditor.DeleteBackward(story, _caretPosition) is { } afterBackspace)
        {
            _caretPosition = afterBackspace;
        }
        GrowFrameIfOverflowing(frame, story);
    }

    private void DeleteSelectionOrForward(TextFrame frame, Story story)
    {
        if (HasSelection)
        {
            _caretPosition = StoryEditor.DeleteRange(story, _selectionAnchor!.Value, _caretPosition);
            _selectionAnchor = null;
        }
        else
        {
            StoryEditor.DeleteForward(story, _caretPosition);
        }
        GrowFrameIfOverflowing(frame, story);
    }

    private void SelectAll(Story story)
    {
        if (story.Paragraphs.Count == 0)
        {
            return;
        }

        _selectionAnchor = new CaretPosition(0, 0);
        var lastIndex = story.Paragraphs.Count - 1;
        _caretPosition = new CaretPosition(lastIndex, story.Paragraphs[lastIndex].PlainText.Length);
    }

    private void CopySelection(Story story)
    {
        if (_selectionAnchor is not { } anchor)
        {
            return;
        }

        var text = StoryEditor.GetPlainText(story, anchor, _caretPosition);
        if (text.Length > 0)
        {
            Clipboard.SetText(text);
        }
    }

    private void CutSelection(TextFrame frame, Story story)
    {
        if (_selectionAnchor is not { } anchor)
        {
            return;
        }

        var text = StoryEditor.GetPlainText(story, anchor, _caretPosition);
        if (text.Length == 0)
        {
            return;
        }

        Clipboard.SetText(text);
        _caretPosition = StoryEditor.DeleteRange(story, anchor, _caretPosition);
        _selectionAnchor = null;
        GrowFrameIfOverflowing(frame, story);
    }

    /// <summary>Plain-text paste only — a pasted run always inherits whatever's at the caret, same as typing (DESIGN.md's character-formatting UI doesn't carry formatting in from outside the document).</summary>
    private void PasteIntoStory(TextFrame frame, Story story)
    {
        if (!Clipboard.ContainsText())
        {
            return;
        }

        var text = Clipboard.GetText();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (_selectionAnchor is { } anchor)
        {
            _caretPosition = StoryEditor.DeleteRange(story, anchor, _caretPosition);
            _selectionAnchor = null;
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                _caretPosition = StoryEditor.InsertParagraphBreak(story, _caretPosition);
            }
            _caretPosition = StoryEditor.InsertText(story, _caretPosition, lines[i]);
        }

        GrowFrameIfOverflowing(frame, story);
    }

    private void BoldButton_Click(object sender, RoutedEventArgs e) => ApplyCharacterFormatting(style => style.Bold = !(style.Bold ?? false));

    private void ItalicButton_Click(object sender, RoutedEventArgs e) => ApplyCharacterFormatting(style => style.Italic = !(style.Italic ?? false));

    /// <summary>Each run in the selection toggles its own current state independently rather than all snapping to one value — simpler, and correct enough for a selection that's already uniformly bold/italic (the common case).</summary>
    private void ApplyCharacterFormatting(Action<CharacterStyle> apply)
    {
        if (_editingFrame is null || _selectionAnchor is not { } anchor)
        {
            StatusText.Text = "Select some text first.";
            return;
        }

        var story = _publication.Stories[_editingFrame.StoryId];
        StoryEditor.ApplyCharacterStyle(story, anchor, _caretPosition, apply);
    }

    private void FontNameCombo_LostFocus(object sender, RoutedEventArgs e) => ApplyFontNameFromCombo();

    private void FontNameCombo_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }
        ApplyFontNameFromCombo();
        SkCanvas.Focus();
        e.Handled = true;
    }

    private void ApplyFontNameFromCombo()
    {
        var name = FontNameCombo.Text;
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        ApplyCharacterFormatting(style => style.FontName = name);
    }

    private void FontSizeCombo_LostFocus(object sender, RoutedEventArgs e) => ApplyFontSizeFromCombo();

    private void FontSizeCombo_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }
        ApplyFontSizeFromCombo();
        SkCanvas.Focus();
        e.Handled = true;
    }

    private void ApplyFontSizeFromCombo()
    {
        if (!double.TryParse(FontSizeCombo.Text, out var sizePt) || sizePt <= 0)
        {
            return;
        }
        ApplyCharacterFormatting(style => style.FontSizePt = sizePt);
    }

    /// <summary>
    /// Inserts a new, empty text frame at a default size centred on the page (or the master being
    /// edited, via <see cref="CurrentFrames"/>, same as every other add-a-frame action) and drops
    /// straight into editing it — there was previously no way at all to create a text frame from
    /// scratch, only to edit one that came from an imported .pub, which also blocked testing the
    /// editor itself without a real document on hand.
    /// </summary>
    private void InsertTextFrameButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEdit();

        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run() } });
        _publication.Stories[story.Id] = story;

        const double width = 220;
        const double height = 120;
        var frame = new TextFrame
        {
            StoryId = story.Id,
            X = (_publication.PageWidthPt - width) / 2,
            Y = (_publication.PageHeightPt - height) / 2,
            Width = width,
            Height = height,
            ZOrder = CurrentFrames.Count == 0 ? 0 : CurrentFrames.Max(f => f.ZOrder) + 1,
        };

        _commandManager.Execute(new AddFrameCommand(CurrentFrames, frame));
        _selectedFrames.Clear();
        _selectedFrames.Add(frame);
        BeginTextEdit(frame, new SKPoint((float)frame.X, (float)frame.Y));
        StatusText.Text = "Inserted a text frame.";
    }

    // --- shapes and lines (DESIGN.md section 9 phase 2) --------------------------------------------

    private void InsertRectangleMenuItem_Click(object sender, RoutedEventArgs e) => InsertShape(PresetShapeKind.Rectangle);
    private void InsertRoundedRectangleMenuItem_Click(object sender, RoutedEventArgs e) => InsertShape(PresetShapeKind.RoundedRectangle);
    private void InsertEllipseMenuItem_Click(object sender, RoutedEventArgs e) => InsertShape(PresetShapeKind.Ellipse);
    private void InsertTriangleMenuItem_Click(object sender, RoutedEventArgs e) => InsertShape(PresetShapeKind.Triangle);

    private void InsertShape(PresetShapeKind kind)
    {
        CommitTextEdit();

        const double width = 150;
        const double height = 100;
        var frame = new ShapeFrame
        {
            PresetKind = kind,
            X = (_publication.PageWidthPt - width) / 2,
            Y = (_publication.PageHeightPt - height) / 2,
            Width = width,
            Height = height,
            ZOrder = CurrentFrames.Count == 0 ? 0 : CurrentFrames.Max(f => f.ZOrder) + 1,
            Fill = new Fill { IsVisible = true, Color = DocColor.White },
            Line = new Line { IsVisible = true, Color = DocColor.Black, Weight = 1 },
        };

        _commandManager.Execute(new AddFrameCommand(CurrentFrames, frame));
        _selectedFrames.Clear();
        _selectedFrames.Add(frame);
        StatusText.Text = $"Inserted a {kind} shape.";
    }

    private void InsertLineMenuItem_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEdit();

        const double width = 150;
        const double height = 80;
        var startX = (_publication.PageWidthPt - width) / 2;
        var startY = (_publication.PageHeightPt - height) / 2;
        var frame = new LineFrame
        {
            X = startX,
            Y = startY,
            Width = width,
            Height = height,
            StartX = startX,
            StartY = startY,
            EndX = startX + width,
            EndY = startY + height,
            ZOrder = CurrentFrames.Count == 0 ? 0 : CurrentFrames.Max(f => f.ZOrder) + 1,
            Line = new Line { IsVisible = true, Color = DocColor.Black, Weight = 1 },
        };

        _commandManager.Execute(new AddFrameCommand(CurrentFrames, frame));
        _selectedFrames.Clear();
        _selectedFrames.Add(frame);
        StatusText.Text = "Inserted a line.";
    }

    private Frame? SelectedShapeOrLineFrame => _selectedFrames is [ShapeFrame or LineFrame] ? _selectedFrames[0] : null;

    /// <summary>One swatch in the Fill/Outline colour combos. <see cref="Color"/> is null only for the trailing "More colours..." entry, which opens <see cref="PickCustomColor"/> instead of applying directly.</summary>
    private sealed record ColorSwatch(string Name, Brush Brush, DocColor? Color);

    private static readonly (string Name, DocColor Color)[] DefaultSwatchPalette =
    [
        ("Black", DocColor.Black),
        ("White", DocColor.White),
        ("Gray", new DocColor(0xC0, 0xC0, 0xC0)),
        ("Red", new DocColor(0xE0, 0x3B, 0x3B)),
        ("Orange", new DocColor(0xE0, 0x8E, 0x1F)),
        ("Yellow", new DocColor(0xE0, 0xD0, 0x1F)),
        ("Green", new DocColor(0x2E, 0x7D, 0x32)),
        ("Blue", new DocColor(0x1F, 0x5F, 0xBF)),
        ("Purple", new DocColor(0x6A, 0x1F, 0xBF)),
    ];

    private List<ColorSwatch>? _colorSwatches;

    /// <summary>
    /// The colours offered in the Fill/Outline combos: the document's own named colour-scheme roles
    /// first, if one is set (DESIGN.md's "document swatches" — nothing populates
    /// <see cref="Publication.ColorScheme"/> yet, so this is forward-compatible rather than exercised
    /// today, not a claim that it does anything live), then a small fixed default palette, then a
    /// "More colours..." entry for anything else. Built once — see the constructor — not every paint
    /// frame like the rest of this row's state, since nothing in this session can change the colour
    /// scheme after the window opens.
    /// </summary>
    private List<ColorSwatch> ColorSwatches => _colorSwatches ??= BuildSwatchPalette();

    private List<ColorSwatch> BuildSwatchPalette()
    {
        var swatches = new List<ColorSwatch>();
        if (_publication.ColorScheme is { } scheme)
        {
            foreach (var (name, color) in scheme.Roles)
            {
                swatches.Add(new ColorSwatch(name, new SolidColorBrush(ToMediaColor(color)), color));
            }
        }
        foreach (var (name, color) in DefaultSwatchPalette)
        {
            swatches.Add(new ColorSwatch(name, new SolidColorBrush(ToMediaColor(color)), color));
        }
        swatches.Add(new ColorSwatch("More colours...", Brushes.LightGray, null));
        return swatches;
    }

    private static Color ToMediaColor(DocColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    private Frame? _lastShapeLineControlsFrame;

    /// <summary>
    /// Shows the fill/outline row only while a single shape or line is selected — same per-paint-frame
    /// refresh pattern as <see cref="RefreshPictureControls"/>, for the same reason. Fill controls hide
    /// entirely for a line, which has no fill to speak of. Resets the colour combos' selection back to
    /// blank whenever the selected frame itself changes (not every frame of the render loop), so a
    /// colour picked for one frame doesn't linger on screen looking like it describes the next frame
    /// you select — this control is a one-shot command input, not a live readout of the current colour,
    /// same trade-off Bold/Italic already made for the same reason.
    /// </summary>
    private void RefreshShapeLineControls()
    {
        var frame = SelectedShapeOrLineFrame;
        ShapeToolsPanel.Visibility = frame is not null ? Visibility.Visible : Visibility.Collapsed;
        if (frame is null)
        {
            _lastShapeLineControlsFrame = null;
            return;
        }

        if (frame != _lastShapeLineControlsFrame)
        {
            _lastShapeLineControlsFrame = frame;
            FillColorCombo.SelectedIndex = -1;
            OutlineColorCombo.SelectedIndex = -1;
        }

        var isShape = frame is ShapeFrame;
        FillVisibleCheckBox.Visibility = isShape ? Visibility.Visible : Visibility.Collapsed;
        FillColorCombo.Visibility = isShape ? Visibility.Visible : Visibility.Collapsed;

        FillVisibleCheckBox.IsChecked = frame.Fill.IsVisible;
        OutlineVisibleCheckBox.IsChecked = frame.Line.IsVisible;
        OutlineWeightCombo.Text = frame.Line.Weight.ToString();
    }

    private void FillVisibleCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedShapeOrLineFrame is not { } frame)
        {
            return;
        }
        var before = FrameAppearance.From(frame);
        var after = before with { FillVisible = FillVisibleCheckBox.IsChecked == true };
        _commandManager.Execute(new SetFrameAppearanceCommand(frame, before, after, "Toggle fill"));
    }

    private void OutlineVisibleCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedShapeOrLineFrame is not { } frame)
        {
            return;
        }
        var before = FrameAppearance.From(frame);
        var after = before with { LineVisible = OutlineVisibleCheckBox.IsChecked == true };
        _commandManager.Execute(new SetFrameAppearanceCommand(frame, before, after, "Toggle outline"));
    }

    private void FillColorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FillColorCombo.SelectedItem is ColorSwatch swatch)
        {
            ApplyColorPick(fill: true, swatch);
        }
    }

    private void OutlineColorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OutlineColorCombo.SelectedItem is ColorSwatch swatch)
        {
            ApplyColorPick(fill: false, swatch);
        }
    }

    private void ApplyColorPick(bool fill, ColorSwatch swatch)
    {
        if (SelectedShapeOrLineFrame is not { } frame)
        {
            return;
        }

        var color = swatch.Color;
        if (color is null)
        {
            color = PickCustomColor(fill ? frame.Fill.Color : frame.Line.Color);
            // Reset away from the "More colours..." entry either way — it isn't itself a colour, so
            // leaving it showing as "selected" (whether the dialog was cancelled or not) would be
            // misleading either way.
            (fill ? FillColorCombo : OutlineColorCombo).SelectedIndex = -1;
            if (color is null)
            {
                return;
            }
        }

        var before = FrameAppearance.From(frame);
        var after = fill ? before with { FillColor = color.Value } : before with { LineColor = color.Value };
        _commandManager.Execute(new SetFrameAppearanceCommand(frame, before, after, fill ? "Change fill colour" : "Change outline colour"));
    }

    /// <summary>
    /// WPF has no built-in colour-picker dialog; this is the native Windows one, seeded with the
    /// document's own swatches as its "custom colors" row (up to 16, the most it supports) so picking
    /// from the same palette the quick combo offers isn't a dead end if the user reaches here first.
    /// </summary>
    private DocColor? PickCustomColor(DocColor initial)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(initial.A, initial.R, initial.G, initial.B),
            CustomColors = ColorSwatches
                .Where(s => s.Color is not null)
                .Take(16)
                .Select(s => System.Drawing.ColorTranslator.ToOle(System.Drawing.Color.FromArgb(s.Color!.Value.A, s.Color!.Value.R, s.Color!.Value.G, s.Color!.Value.B)))
                .ToArray(),
        };

        // Owner the dialog to this window's real HWND, or WinForms shows it unparented — it can then
        // appear behind the main window instead of on top of it, since the two UI frameworks don't
        // share a window stack by default.
        var owner = new Win32WindowHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        return dialog.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK
            ? new DocColor(dialog.Color.R, dialog.Color.G, dialog.Color.B, dialog.Color.A)
            : null;
    }

    private sealed class Win32WindowHandle(nint handle) : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }

    private void OutlineWeightCombo_LostFocus(object sender, RoutedEventArgs e) => ApplyOutlineWeight();

    private void OutlineWeightCombo_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }
        ApplyOutlineWeight();
        SkCanvas.Focus();
        e.Handled = true;
    }

    private void ApplyOutlineWeight()
    {
        if (SelectedShapeOrLineFrame is not { } frame)
        {
            return;
        }
        if (!double.TryParse(OutlineWeightCombo.Text, out var weight) || weight <= 0)
        {
            return;
        }

        var before = FrameAppearance.From(frame);
        if (Math.Abs(before.LineWeight - weight) < 0.001)
        {
            return;
        }

        var after = before with { LineWeight = weight };
        _commandManager.Execute(new SetFrameAppearanceCommand(frame, before, after, "Change outline weight"));
    }

    private void Window_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (_editingFrame is null || string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl))
        {
            return;
        }

        var story = _publication.Stories[_editingFrame.StoryId];
        if (_selectionAnchor is { } anchor)
        {
            _caretPosition = StoryEditor.DeleteRange(story, anchor, _caretPosition);
            _selectionAnchor = null;
        }
        _caretPosition = StoryEditor.InsertText(story, _caretPosition, e.Text);
        GrowFrameIfOverflowing(_editingFrame, story);
        e.Handled = true;
    }

    private static CaretPosition MoveCaretLeft(Story story, CaretPosition caret)
    {
        if (caret.CharOffset > 0)
        {
            return caret with { CharOffset = caret.CharOffset - 1 };
        }
        if (caret.ParagraphIndex == 0)
        {
            return caret;
        }
        var previous = story.Paragraphs[caret.ParagraphIndex - 1];
        return new CaretPosition(caret.ParagraphIndex - 1, previous.PlainText.Length);
    }

    private static CaretPosition MoveCaretRight(Story story, CaretPosition caret)
    {
        var paragraph = story.Paragraphs[caret.ParagraphIndex];
        if (caret.CharOffset < paragraph.PlainText.Length)
        {
            return caret with { CharOffset = caret.CharOffset + 1 };
        }
        if (caret.ParagraphIndex + 1 >= story.Paragraphs.Count)
        {
            return caret;
        }
        return new CaretPosition(caret.ParagraphIndex + 1, 0);
    }

    /// <summary>
    /// Moves the caret to the equivalent X position on the visual line just above/below its current
    /// one, found by the line's index rather than by probing a Y coordinate — the old probe (one point
    /// above/below the current line) could land back on the same line whenever there was any gap above
    /// or below it bigger than that, e.g. ordinary paragraph spacing (B1). Remembers the column
    /// (<see cref="_desiredCaretX"/>) and which line it resolved to (<see cref="_caretLineAffinity"/>)
    /// so a run of consecutive presses keeps its column (B3) and actually advances line by line even
    /// from a wrapped-line boundary (B2), rather than resolving back to the line it just left.
    /// Word-style, decided per the "decide, then document" note on this (B5): Up on the very first
    /// line jumps to the start of the story, Down on the very last line to its end — not "nearest X on
    /// the same line", which is what doing nothing here would look like.
    /// </summary>
    private CaretPosition MoveCaretVertical(TextFrame frame, Story story, CaretPosition caret, bool up) =>
        MoveCaretByLineCount(frame, story, caret, up ? -1 : 1, layout: null);

    /// <summary>
    /// Moves the caret up/down by roughly a frame's worth of visible lines — Page Up/Down's usual
    /// meaning in a scrolling editor, adapted to a text frame that never scrolls: "a page" here is
    /// however many lines fit in the frame's own content height, found from the lines already laid
    /// out rather than any separate "lines per page" setting.
    /// </summary>
    private CaretPosition MoveCaretByPage(TextFrame frame, Story story, CaretPosition caret, bool up)
    {
        var layout = _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);
        var pageLineCount = PageLineCount(frame, layout);
        return MoveCaretByLineCount(frame, story, caret, up ? -pageLineCount : pageLineCount, layout);
    }

    /// <summary>How many lines fit in a frame's content height, at the line spacing its own layout actually used — at least 1, so a page jump in a short frame still moves rather than doing nothing.</summary>
    private static int PageLineCount(TextFrame frame, FrameLayoutResult layout)
    {
        if (layout.Lines.Count == 0)
        {
            return 1;
        }

        var contentHeight = frame.Height - frame.MarginTopPt - frame.MarginBottomPt;
        var averageLineHeight = layout.Lines.Count > 1
            ? (layout.Lines[^1].Top - layout.Lines[0].Top) / (layout.Lines.Count - 1)
            : layout.Lines[0].Height;

        return averageLineHeight > 0 ? Math.Max(1, (int)Math.Round(contentHeight / averageLineHeight)) : 1;
    }

    /// <summary>
    /// The shared core of <see cref="MoveCaretVertical"/> and <see cref="MoveCaretByPage"/>: moves the
    /// caret to the equivalent X position <paramref name="lineDelta"/> visual lines away, found by the
    /// line's index rather than by probing a Y coordinate — the old approach could land back on the
    /// same line whenever there was any gap above/below it bigger than a point, e.g. ordinary paragraph
    /// spacing (B1). Remembers the column (<see cref="_desiredCaretX"/>) and which line it resolved to
    /// (<see cref="_caretLineAffinity"/>) so a run of consecutive presses keeps its column (B3) and
    /// actually advances line by line even from a wrapped-line boundary (B2), rather than resolving
    /// back to the line it just left. Word-style, decided per the "decide, then document" note on this
    /// (B5): moving past the first/last line jumps to the start/end of the story — not "nearest X on
    /// the same line", which is what doing nothing here would look like.
    /// </summary>
    private CaretPosition MoveCaretByLineCount(TextFrame frame, Story story, CaretPosition caret, int lineDelta, FrameLayoutResult? layout)
    {
        layout ??= _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);
        if (layout.Lines.Count == 0)
        {
            return caret;
        }

        var (caretX, _, _, lineIndex) = TextHitTester.GetCaretPoint(layout, caret, _caretLineAffinity);
        if (lineIndex < 0)
        {
            return caret;
        }

        var x = _desiredCaretX ?? caretX;
        _desiredCaretX = x;

        var targetIndex = lineIndex + lineDelta;
        if (targetIndex < 0)
        {
            _caretLineAffinity = 0;
            return new CaretPosition(0, 0);
        }
        if (targetIndex >= layout.Lines.Count)
        {
            var lastParagraphIndex = story.Paragraphs.Count - 1;
            _caretLineAffinity = layout.Lines.Count - 1;
            return new CaretPosition(lastParagraphIndex, story.Paragraphs[lastParagraphIndex].PlainText.Length);
        }

        _caretLineAffinity = targetIndex;
        var targetLine = layout.Lines[targetIndex];
        return TextHitTester.HitTest(layout, x, targetLine.Top + targetLine.Height / 2);
    }

    /// <summary>Moves the caret to the start/end of its current *visual* line, not its paragraph (B4) — the two differ whenever the paragraph wraps onto more than one line.</summary>
    private CaretPosition MoveCaretToLineEdge(TextFrame frame, Story story, CaretPosition caret, bool start)
    {
        var layout = _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);
        var (_, _, _, lineIndex) = TextHitTester.GetCaretPoint(layout, caret, _caretLineAffinity);
        if (lineIndex < 0 || layout.Lines[lineIndex].Runs.Count == 0)
        {
            return caret;
        }

        var line = layout.Lines[lineIndex];
        _caretLineAffinity = lineIndex;
        return start
            ? new CaretPosition(line.Runs[0].ParagraphIndex, line.Runs[0].CharStart)
            : new CaretPosition(line.Runs[^1].ParagraphIndex, line.Runs[^1].CharStart + line.Runs[^1].CharLength);
    }

    /// <summary>Blinking caret for the frame currently being edited, in page-point space.</summary>
    private void DrawTextCaret(SKCanvas canvas, TextFrame frame, float scale)
    {
        if ((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 500) % 2 != 0)
        {
            return;
        }

        var story = _publication.Stories[frame.StoryId];
        var layout = _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);
        var (x, top, height, _) = TextHitTester.GetCaretPoint(layout, _caretPosition, _caretLineAffinity);

        using var paint = new SKPaint { Color = SKColors.Black, StrokeWidth = 1f / scale, IsAntialias = true };
        canvas.DrawLine(
            (float)(frame.X + x), (float)(frame.Y + top),
            (float)(frame.X + x), (float)(frame.Y + top + height),
            paint);
    }

    private bool HasSelection => _selectionAnchor is { } anchor && anchor != _caretPosition;

    private void DrawTextSelection(SKCanvas canvas, TextFrame frame)
    {
        if (_selectionAnchor is not { } anchor)
        {
            return;
        }

        var story = _publication.Stories[frame.StoryId];
        var layout = _layoutEngine.Layout(story, frame, _publication.Styles, _publication.FontScheme);

        using var paint = new SKPaint { Color = new SKColor(0x3A, 0x8C, 0xE0, 0x80), Style = SKPaintStyle.Fill };
        foreach (var (x, top, width, height) in TextHitTester.GetSelectionRects(layout, anchor, _caretPosition))
        {
            canvas.DrawRect(SKRect.Create((float)(frame.X + x), (float)(frame.Y + top), (float)width, (float)height), paint);
        }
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
