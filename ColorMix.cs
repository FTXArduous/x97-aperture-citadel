using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Woee;

// 14-color mix: the background is split into 14 bands, each a palette color with diagonal edges.
// The bands drift slowly across the bar, one full band-width every CycleMs.
internal static class ColorMix
{
    public static readonly string[] DivisionLabels =
    {
        "Vertical", "Slant /", "Slant \\", "Zigzag", "Chevron", "Diamond",
    };

    private const int Bands = 14;
    private const double CycleMs = 60000;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    internal static readonly Color[] DefaultPalette =
    {
        Color.FromArgb(200, 40, 60),
        Color.FromArgb(240, 120, 30),
        Color.FromArgb(255, 176, 0),
        Color.FromArgb(240, 220, 60),
        Color.FromArgb(120, 200, 50),
        Color.FromArgb(40, 160, 80),
        Color.FromArgb(30, 160, 160),
        Color.FromArgb(60, 200, 230),
        Color.FromArgb(50, 90, 200),
        Color.FromArgb(80, 60, 170),
        Color.FromArgb(140, 70, 190),
        Color.FromArgb(200, 60, 170),
        Color.FromArgb(240, 130, 170),
        Color.FromArgb(110, 120, 130),
    };

    public static void Draw(Graphics g, Rectangle rect, int alpha, int division)
    {
        var active = Enumerable.Range(0, DefaultPalette.Length)
            .Where(Appearance.IsMixColorOn)
            .Select(Appearance.MixColor)
            .ToArray();
        int n = active.Length;
        double ms = Clock.Elapsed.TotalMilliseconds;
        int cycles = (int)Math.Floor(ms / CycleMs);
        double frac = ms / CycleMs - cycles;
        double bandWidth = rect.Width / (double)Bands;
        double slant = rect.Height * 0.9;
        double midY = (rect.Top + rect.Bottom) / 2.0;

        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // Each band fills from its left edge to the far right, painted left to right,
        // so the next band covers the previous one's right side and no seams show.
        for (int j = -2; j <= Bands + 2; j++)
        {
            double x = rect.Left + (j + frac) * bandWidth;
            var (dTop, dMid, dBottom) = Offsets(division, j, slant);
            var color = Color.FromArgb(alpha, active[((j - cycles) % n + n) % n]);

            using var brush = new SolidBrush(color);
            g.FillPolygon(brush, new[]
            {
                new PointF((float)(x + dTop), rect.Top),
                new PointF((float)(x + dMid), (float)midY),
                new PointF((float)(x + dBottom), rect.Bottom),
                new PointF(rect.Right + (float)slant, rect.Bottom),
                new PointF(rect.Right + (float)slant, rect.Top),
            });
        }

        g.SmoothingMode = previous;
    }

    // Horizontal offsets of a band's left edge at top, middle and bottom.
    private static (double Top, double Mid, double Bottom) Offsets(int division, int j, double slant) => division switch
    {
        1 => (slant, 0, -slant),
        2 => (-slant, 0, slant),
        3 => j % 2 == 0 ? (slant, 0, -slant) : (-slant, 0, slant),
        4 => (slant, 0, slant),
        5 => (0, slant, 0),
        _ => (0, 0, 0),
    };
}
