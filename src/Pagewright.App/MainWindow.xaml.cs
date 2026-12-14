using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pagewright.Core.Model;
using Pagewright.Core.Serialization;
using Pagewright.Import.Pub;
using Pagewright.Render;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace Pagewright.App;

/// <summary>
/// Phase 1 host (DESIGN.md section 9): open, view and convert. Started as the phase 0 spike 3 host;
/// now also where real .pub files are opened (section 6.2's PubImporter) and the first editor-shaped
/// UI lives — thumbnail strip, import report panel, missing fonts panel, save/open as .pgw. Still not
/// a real editor shell (that's phase 2): no selection, no editing, just open/view/convert.
/// </summary>
public partial class MainWindow : Window
{
    private Publication _publication;
    private int _pageIndex;
    private readonly PageRenderer _renderer = new();

    private int _framesThisSecond;
    private DateTime _fpsWindowStart = DateTime.UtcNow;

    public MainWindow()
    {
        InitializeComponent();
        (_publication, _) = SamplePublicationFactory.CreateTwoHundredObjectPage();

        CompositionTarget.Rendering += (_, _) => SkCanvas.InvalidateVisual();
        RebuildThumbnails();
        RebuildReportPanels();
    }

    private Pagewright.Core.Model.Page CurrentPage => _publication.Pages[_pageIndex];

    private void SkCanvas_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var scale = Math.Min(e.Info.Width / (float)_publication.PageWidthPt, e.Info.Height / (float)_publication.PageHeightPt);

        canvas.Clear(new SKColor(0x80, 0x80, 0x80));
        canvas.Save();
        canvas.Scale(scale);
        _renderer.Render(canvas, _publication, CurrentPage);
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
            UpdatePageIndicator();
            HighlightSelectedThumbnail();
        }
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pageIndex < _publication.Pages.Count - 1)
        {
            _pageIndex++;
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
