using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pagewright.Core.Model;
using Pagewright.Import.Pub;
using Pagewright.Render;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace Pagewright.App;

/// <summary>
/// Phase 0 spike host (DESIGN.md section 9, spike 3), now also the first place real .pub files can
/// be opened (section 6.2's PubImporter, wired up here rather than in a proper editor shell since
/// that's phase 2). Starts showing the 200-object perf-spike page; "Open .pub..." replaces it with
/// an imported Publication and lets you page through it.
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

        _pageIndex = 0;
        UpdatePageIndicator();

        var report = _publication.ImportReport;
        if (report is not null && report.HasIssues)
        {
            StatusText.Text = $"Opened {Path.GetFileName(dialog.FileName)} — {report.Warnings.Count} note(s), see below";
            var summary = string.Join("\n", report.Warnings.Take(10).Select(w => $"[{w.Level}] page {w.PageIndex + 1}: {w.Message}"));
            if (report.Warnings.Count > 10)
            {
                summary += $"\n...and {report.Warnings.Count - 10} more.";
            }
            MessageBox.Show(this, summary, "Import report", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            StatusText.Text = $"Opened {Path.GetFileName(dialog.FileName)} — no issues reported";
        }
    }

    private void PrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pageIndex > 0)
        {
            _pageIndex--;
            UpdatePageIndicator();
        }
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pageIndex < _publication.Pages.Count - 1)
        {
            _pageIndex++;
            UpdatePageIndicator();
        }
    }

    private void UpdatePageIndicator() => PageIndicatorText.Text = $"page {_pageIndex + 1} / {_publication.Pages.Count}";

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
