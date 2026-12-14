using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pagewright.Core.Model;
using Pagewright.Render;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace Pagewright.App;

/// <summary>
/// Phase 0 spike host (DESIGN.md section 9, spike 3): a WPF window with a Skia canvas showing a
/// generated 200-object page, so screen render rate, PDF export and printing can all be exercised
/// against the same <see cref="PageRenderer"/> before the editor is built.
/// </summary>
public partial class MainWindow : Window
{
    private readonly Publication _publication;
    private readonly Page _page;
    private readonly PageRenderer _renderer = new();

    private int _framesThisSecond;
    private DateTime _fpsWindowStart = DateTime.UtcNow;

    public MainWindow()
    {
        InitializeComponent();
        (_publication, _page) = SamplePublicationFactory.CreateTwoHundredObjectPage();

        CompositionTarget.Rendering += (_, _) => SkCanvas.InvalidateVisual();
    }

    private void SkCanvas_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var scale = Math.Min(e.Info.Width / (float)_publication.PageWidthPt, e.Info.Height / (float)_publication.PageHeightPt);

        canvas.Clear(new SKColor(0x80, 0x80, 0x80));
        canvas.Save();
        canvas.Scale(scale);
        _renderer.Render(canvas, _publication, _page);
        canvas.Restore();

        TrackFps();
    }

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

        using var bitmap = BitmapRenderer.RenderPage(_publication, _page, dpi);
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
