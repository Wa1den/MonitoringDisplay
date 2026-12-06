using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace MonitoringDisplay;

/// <summary>
/// The program's mark: the ring gauge of the panel on a dark tile. The track runs three
/// quarters of a circle open at the bottom, as on the panel, and the value arc fills most of it
/// in a blue-to-aqua gradient; from 48 px on a soft glow lies under the arc, as on the panel.
///
/// One drawing serves every use: the window and title bar logo, the tray icon at the size the
/// shell asks for, and the exe's Icon.ico, written by <c>--make-icon</c> together with a
/// preview sheet (Docs/Интерфейс.md, «Рисуемый значок»). A dark tile with a bright arc reads on
/// a light and a dark taskbar alike: on the light one the tile carries it, on the dark one the arc.
/// </summary>
public static class AppIcon
{
    static readonly Color TileTop = Color.FromRgb(0x2a, 0x2c, 0x33);
    static readonly Color TileBottom = Color.FromRgb(0x12, 0x13, 0x17);
    static readonly Color ArcFrom = Color.FromRgb(0x39, 0x87, 0xe5);
    static readonly Color ArcTo = Color.FromRgb(0x3e, 0xe0, 0xc0);

    /// <summary>Share of the track the value arc takes.</summary>
    const double Fill = 0.68;

    public static BitmapSource Render(int size)
    {
        var root = new ContainerVisual();
        double s = size;

        var tile = new DrawingVisual();
        using (var dc = tile.RenderOpen())
        {
            // на малых размерах плитка во весь значок, на больших с полем, как у значков Windows 11
            double inset = size >= 48 ? s * 0.06 : 0;
            var rect = new Rect(inset, inset, s - 2 * inset, s - 2 * inset);
            double radius = rect.Width * 0.24;
            var fill = new LinearGradientBrush(TileTop, TileBottom, 90);
            dc.DrawRoundedRectangle(fill, null, rect, radius, radius);

            // светлый кант в полточки: край плитки на тёмной панели задач
            double edge = Math.Max(1, Math.Round(s / 64));
            var inner = new Rect(rect.X + edge / 2, rect.Y + edge / 2, rect.Width - edge, rect.Height - edge);
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xff, 0xff, 0xff)), edge), inner, radius - edge / 2, radius - edge / 2);
        }
        root.Children.Add(tile);

        double inset2 = size >= 48 ? s * 0.06 : 0;
        double inner2 = s - 2 * inset2;
        var centre = new Point(s / 2, s / 2 + inner2 * 0.035);
        double r = inner2 * (size <= 20 ? 0.31 : 0.29);
        double width = inner2 * (size <= 20 ? 0.15 : 0.12);
        var gradient = new LinearGradientBrush(ArcFrom, ArcTo, new Point(0, 1), new Point(1, 0));

        if (size >= 48)
        {
            var glow = new DrawingVisual { Effect = new BlurEffect { Radius = s * 0.08, KernelType = KernelType.Gaussian } };
            using (var dc = glow.RenderOpen())
                dc.DrawGeometry(null, ArcPen(gradient, width * 1.6, 0.7), Arc(centre, r, 135, 270 * Fill));
            root.Children.Add(glow);
        }

        var arcs = new DrawingVisual();
        using (var dc = arcs.RenderOpen())
        {
            dc.DrawGeometry(null, ArcPen(new SolidColorBrush(Color.FromArgb(0x3a, 0xff, 0xff, 0xff)), width, 1), Arc(centre, r, 135, 270));
            dc.DrawGeometry(null, ArcPen(gradient, width, 1), Arc(centre, r, 135, 270 * Fill));

            // точка в центре от 32 точек: стрелка прибора без стрелки
            if (size >= 32)
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xd0, 0xf0, 0xef, 0xec)), null, centre, width * 0.42, width * 0.42);
        }
        root.Children.Add(arcs);

        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        bmp.Freeze();
        return bmp;
    }

    static Pen ArcPen(Brush brush, double width, double opacity)
    {
        if (opacity < 1) { brush = brush.Clone(); brush.Opacity = opacity; }
        return new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    }

    /// <summary>An arc from <paramref name="start"/> degrees clockwise, 0 pointing right, as SVG and WPF count.</summary>
    static Geometry Arc(Point c, double r, double start, double sweep)
    {
        Point At(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(At(start), false, false);
            ctx.ArcTo(At(start + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>The tray icon at the size the shell asks for (SM_CXSMICON).</summary>
    public static System.Drawing.Icon TrayIcon(int size, out IntPtr handle)
    {
        using var png = new MemoryStream();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(Render(size)));
        enc.Save(png);
        png.Position = 0;
        using var bmp = new System.Drawing.Bitmap(png);
        handle = bmp.GetHicon();
        return System.Drawing.Icon.FromHandle(handle);
    }

    static readonly int[] IcoSizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    /// <summary>
    /// Writes Icon.ico (PNG frames, which Windows reads since Vista) and a preview sheet: every
    /// size on a light and a dark strip, and the small ones again enlarged by whole pixels.
    /// </summary>
    public static void Write(string icoPath)
    {
        var frames = new byte[IcoSizes.Length][];
        for (int i = 0; i < IcoSizes.Length; i++)
        {
            using var ms = new MemoryStream();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(Render(IcoSizes[i])));
            enc.Save(ms);
            frames[i] = ms.ToArray();
        }

        using (var fs = File.Create(icoPath))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)IcoSizes.Length);
            int offset = 6 + 16 * IcoSizes.Length;
            for (int i = 0; i < IcoSizes.Length; i++)
            {
                int sz = IcoSizes[i];
                w.Write((byte)(sz >= 256 ? 0 : sz)); w.Write((byte)(sz >= 256 ? 0 : sz));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var f in frames) w.Write(f);
        }

        WriteSheet(Path.ChangeExtension(icoPath, ".preview.png"));
    }

    static void WriteSheet(string path)
    {
        const int pad = 16, zoom = 8;
        int width = pad, row = 0;
        foreach (int sz in IcoSizes) { width += sz + pad; row = Math.Max(row, sz); }
        int zoomRow = 24 * zoom;
        int height = 2 * (row + 2 * pad) + 2 * (zoomRow + 2 * pad);

        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            var light = new SolidColorBrush(Color.FromRgb(0xf3, 0xf3, 0xf3));
            var dark = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));
            int y = 0;
            foreach (var bg in new[] { light, dark })
            {
                dc.DrawRectangle(bg, null, new Rect(0, y, width, row + 2 * pad));
                int x = pad;
                foreach (int sz in IcoSizes) { dc.DrawImage(Render(sz), new Rect(x, y + pad + row - sz, sz, sz)); x += sz + pad; }
                y += row + 2 * pad;
            }
            foreach (var bg in new[] { light, dark })
            {
                dc.DrawRectangle(bg, null, new Rect(0, y, width, zoomRow + 2 * pad));
                int x = pad;
                foreach (int sz in new[] { 16, 20, 24 })
                {
                    // увеличение по точкам: на 16 точках иначе ничего не разглядеть
                    dc.DrawImage(Nearest(Render(sz), zoom), new Rect(x, y + pad, sz * zoom, sz * zoom));
                    x += sz * zoom + pad;
                }
                y += zoomRow + 2 * pad;
            }
        }
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        png.Save(fs);
    }

    /// <summary>Enlarges a bitmap by repeating pixels, without smoothing.</summary>
    static BitmapSource Nearest(BitmapSource src, int k)
    {
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        var big = new byte[w * k * h * k * 4];
        for (int y = 0; y < h * k; y++)
            for (int x = 0; x < w * k; x++)
                Array.Copy(px, ((y / k) * w + x / k) * 4, big, (y * w * k + x) * 4, 4);
        return BitmapSource.Create(w * k, h * k, 96, 96, PixelFormats.Pbgra32, null, big, w * k * 4);
    }
}
