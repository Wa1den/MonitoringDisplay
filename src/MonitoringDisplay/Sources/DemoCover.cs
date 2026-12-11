using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitoringDisplay.Sources;

/// <summary>
/// The cover of the made-up track that --fake-media plays: drawn here rather than shipped as a
/// file, so the screenshots need no picture with a licence of its own.
/// </summary>
public static class DemoCover
{
    /// <summary>A 600×600 PNG; called on the UI thread, as WPF drawing needs one.</summary>
    public static byte[] Png()
    {
        const int size = 600;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var sky = new LinearGradientBrush(Color.FromRgb(0x1b, 0x10, 0x3a), Color.FromRgb(0xe0, 0x4f, 0x7a), 90);
            sky.GradientStops.Add(new GradientStop(Color.FromRgb(0xf7, 0x9d, 0x5c), 1));
            dc.DrawRectangle(sky, null, new Rect(0, 0, size, size));

            // солнце с прорезями, как на обложках синтвейва
            var sun = new LinearGradientBrush(Color.FromRgb(0xff, 0xd8, 0x6b), Color.FromRgb(0xff, 0x5f, 0x8f), 90);
            var disc = new EllipseGeometry(new Point(300, 330), 150, 150);
            var cut = new GeometryGroup();
            for (int i = 0; i < 6; i++) cut.Children.Add(new RectangleGeometry(new Rect(0, 345 + i * 22, size, 4 + i * 2)));
            dc.DrawGeometry(sun, null, Geometry.Combine(disc, cut, GeometryCombineMode.Exclude, null));

            var far = new StreamGeometry();
            using (var g = far.Open())
            {
                g.BeginFigure(new Point(0, 430), true, true);
                g.PolyLineTo([new(90, 370), new(170, 410), new(260, 350), new(350, 405), new(450, 360), new(600, 420), new(600, 600), new(0, 600)], true, true);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x3a, 0x1d, 0x5c)), null, far);

            var near = new StreamGeometry();
            using (var g = near.Open())
            {
                g.BeginFigure(new Point(0, 480), true, true);
                g.PolyLineTo([new(120, 440), new(230, 470), new(340, 430), new(470, 475), new(600, 450), new(600, 600), new(0, 600)], true, true);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x14, 0x0c, 0x2a)), null, near);
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
