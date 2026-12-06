using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitoringDisplay.Sources;

/// <summary>
/// The colour of a cover for the spot behind the player: the hue that takes up the most of the
/// picture, weighted by how vivid each pixel is, so a small bright detail on a grey cover still
/// wins over the grey, and a black frame does not count at all.
/// </summary>
public static class CoverColor
{
    const int Side = 40;
    const int Bins = 24;

    /// <summary>"#rrggbb", or null for a cover with no colour to speak of (black and white, grey).</summary>
    public static string? Dominant(byte[] image)
    {
        try
        {
            using var stream = new MemoryStream(image);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var small = new TransformedBitmap(frame, new ScaleTransform((double)Side / frame.PixelWidth, (double)Side / frame.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var px = new byte[w * h * 4];
            bgra.CopyPixels(px, w * 4, 0);

            var weight = new double[Bins];
            var r = new double[Bins];
            var g = new double[Bins];
            var b = new double[Bins];
            double total = 0;

            for (int i = 0; i < px.Length; i += 4)
            {
                double bl = px[i] / 255.0, gr = px[i + 1] / 255.0, rd = px[i + 2] / 255.0;
                double max = Math.Max(rd, Math.Max(gr, bl)), min = Math.Min(rd, Math.Min(gr, bl));
                double sat = max > 0 ? (max - min) / max : 0;
                total++;
                if (max < 0.15 || sat < 0.2) continue;   // тёмное и серое цвета не задаёт

                int bin = (int)(Hue(rd, gr, bl, max, min) / 360 * Bins) % Bins;
                double k = sat * sat * max;
                weight[bin] += k;
                r[bin] += rd * k; g[bin] += gr * k; b[bin] += bl * k;
            }

            // соседние оттенки складываются: один цвет обложки часто лежит на границе двух корзин
            int best = -1;
            double bestWeight = 0;
            for (int i = 0; i < Bins; i++)
            {
                double sum = weight[i] + 0.5 * (weight[(i + 1) % Bins] + weight[(i + Bins - 1) % Bins]);
                if (sum > bestWeight) { bestWeight = sum; best = i; }
            }
            if (best < 0 || bestWeight / total < 0.01) return null;

            double wr = r[best] / weight[best], wg = g[best] / weight[best], wb = b[best] / weight[best];
            return Vivid(wr, wg, wb);
        }
        catch
        {
            return null;   // не картинка или формат, который WIC не знает
        }
    }

    static double Hue(double r, double g, double b, double max, double min)
    {
        double d = max - min;
        if (d <= 0) return 0;
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60 + 360) % 360;
    }

    /// <summary>
    /// The same hue, bright and saturated enough to glow on the dark panel: a dull brown cover
    /// would otherwise give a spot hardly seen against the background.
    /// </summary>
    static string Vivid(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = Hue(r, g, b, max, min);
        double s = Math.Clamp(max > 0 ? (max - min) / max : 0, 0.55, 0.9);
        double v = Math.Clamp(max, 0.8, 1.0);

        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (rr, gg, bb) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return $"#{(int)((rr + m) * 255):x2}{(int)((gg + m) * 255):x2}{(int)((bb + m) * 255):x2}";
    }
}
