using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Woee;

// Low-resolution flame drawn behind the bar layers. It is a 4 px block grid of rising value noise,
// hottest at the bottom edge. The output depends only on time, so it needs no per-frame state.
internal static class Flame
{
    private const int Cell = 4;

    public static void Draw(Graphics g, int width, int height, int amount)
    {
        if (amount <= 0 || width <= 0 || height <= 0)
        {
            return;
        }

        int cols = (width + Cell - 1) / Cell;
        int rows = (height + Cell - 1) / Cell;
        double seconds = Environment.TickCount64 / 1000.0;
        double strength = amount / 100.0;
        using var small = new Bitmap(cols, rows, PixelFormat.Format32bppArgb);
        for (int cy = 0; cy < rows; cy++)
        {
            double rise = cy / (double)Math.Max(1, rows - 1);
            for (int cx = 0; cx < cols; cx++)
            {
                // Two noise octaves scrolled upward at different speeds give flickering tongues.
                double tongue = 0.6 * Noise(cx * 0.45, cy * 0.35 - seconds * 2.2)
                    + 0.4 * Noise(cx * 0.9 + 7.3, cy * 0.6 - seconds * 3.7);
                double heat = Math.Clamp(rise * 0.95 + (tongue - 0.5) * 0.9 - 0.25, 0, 1);
                if (heat > 0)
                {
                    small.SetPixel(cx, cy, HeatColor(heat, strength));
                }
            }
        }

        var previous = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(small, 0, 0, width, height);
        g.InterpolationMode = previous;
    }

    private static Color HeatColor(double heat, double strength)
    {
        int alpha = (int)Math.Round(heat * strength * 160);
        Color color = heat < 0.5
            ? Lerp(Color.FromArgb(120, 20, 0), Color.FromArgb(255, 60, 0), heat * 2)
            : Lerp(Color.FromArgb(255, 110, 0), Color.FromArgb(255, 230, 80), (heat - 0.5) * 2);
        return Color.FromArgb(Math.Clamp(alpha, 0, 255), color);
    }

    private static Color Lerp(Color a, Color b, double t) =>
        Color.FromArgb(
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));

    private static double Noise(double x, double y)
    {
        int x0 = (int)Math.Floor(x);
        int y0 = (int)Math.Floor(y);
        double fx = x - x0;
        double fy = y - y0;
        double sx = fx * fx * (3 - 2 * fx);
        double sy = fy * fy * (3 - 2 * fy);
        double top = Hash(x0, y0) + (Hash(x0 + 1, y0) - Hash(x0, y0)) * sx;
        double bottom = Hash(x0, y0 + 1) + (Hash(x0 + 1, y0 + 1) - Hash(x0, y0 + 1)) * sx;
        return top + (bottom - top) * sy;
    }

    private static double Hash(int x, int y)
    {
        double s = Math.Sin(x * 127.1 + y * 311.7) * 43758.5453;
        return s - Math.Floor(s);
    }
}
