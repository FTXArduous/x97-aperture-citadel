using System.Drawing;
using System.Drawing.Drawing2D;

namespace Woee;

// Randomized gunmetal and metal plates: trapezoids and slanted rectangles with softened edges.
// Each of the 14 styles has its own base tone and a fixed seeded layout, so the bar does not shimmer.
internal static class MetalTexture
{
    public const int StyleCount = 14;

    private static readonly Color[] BaseTones =
    {
        Color.FromArgb(58, 64, 72),   // gunmetal
        Color.FromArgb(70, 76, 84),   // pewter
        Color.FromArgb(52, 60, 68),   // blued steel
        Color.FromArgb(78, 82, 86),   // graphite
        Color.FromArgb(64, 70, 66),   // olive gunmetal
        Color.FromArgb(60, 62, 74),   // slate violet
        Color.FromArgb(72, 68, 64),   // warm iron
        Color.FromArgb(56, 70, 74),   // teal steel
        Color.FromArgb(66, 66, 70),   // neutral gunmetal
        Color.FromArgb(84, 88, 94),   // silver grey
        Color.FromArgb(48, 54, 62),   // midnight steel
        Color.FromArgb(74, 66, 60),   // bronze iron
        Color.FromArgb(62, 72, 80),   // blue-grey plate
        Color.FromArgb(50, 50, 56),   // carbon
    };

    private static readonly Dictionary<int, List<Plate>> Cache = new();

    // Shape geometry in fractions of the bar: X and Width are of the bar width, Y and Height of its height.
    private readonly record struct Plate(double X, double Width, double Height, double Slant, double TopNarrow, bool Trapezoid, double Tone);

    public static void Draw(Graphics g, Rectangle rect, int alpha, int style)
    {
        style = Math.Clamp(style, 0, StyleCount - 1);
        Color baseTone = BaseTones[style];
        using (var baseBrush = new SolidBrush(Color.FromArgb(alpha, baseTone)))
        {
            g.FillRectangle(baseBrush, rect);
        }

        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var plate in Plates(style))
        {
            DrawPlate(g, rect, alpha, baseTone, plate);
        }

        g.SmoothingMode = previous;
    }

    private static List<Plate> Plates(int style)
    {
        if (Cache.TryGetValue(style, out var plates))
        {
            return plates;
        }

        var random = new Random(style * 7919 + 17);
        int count = 22 + (style % 5) * 4;
        // Lower styles lean toward trapezoids, higher styles toward slanted rectangles.
        double trapezoidShare = 0.85 - style * 0.05;
        plates = new List<Plate>(count);
        for (int i = 0; i < count; i++)
        {
            plates.Add(new Plate(
                X: random.NextDouble(),
                Width: 0.03 + random.NextDouble() * 0.12,
                Height: 0.8 + random.NextDouble() * 0.8,
                Slant: (random.NextDouble() * 2 - 1) * 0.6,
                TopNarrow: 0.45 + random.NextDouble() * 0.35,
                Trapezoid: random.NextDouble() < trapezoidShare,
                Tone: 0.7 + random.NextDouble() * 0.6));
        }

        Cache[style] = plates;
        return plates;
    }

    private static void DrawPlate(Graphics g, Rectangle rect, int alpha, Color baseTone, Plate plate)
    {
        double w = rect.Width * plate.Width;
        double h = rect.Height * plate.Height;
        double x = rect.Left + rect.Width * plate.X;
        double y = rect.Top + (rect.Height - h) / 2.0;
        double slant = w * plate.Slant;
        double topWidth = plate.Trapezoid ? w * plate.TopNarrow : w;

        Color tone = Shade(baseTone, plate.Tone);

        // Softened edge: an outer halo at lower alpha, then the core at full alpha.
        for (int ring = 3; ring >= 0; ring--)
        {
            double grow = ring * 1.5;
            int ringAlpha = ring == 0 ? alpha : (int)(alpha * 0.22);
            using var brush = new SolidBrush(Color.FromArgb(Math.Clamp(ringAlpha, 0, 255), tone));
            g.FillPolygon(brush, Outline(x, y, w, h, slant, topWidth, grow));
        }
    }

    private static PointF[] Outline(double x, double y, double w, double h, double slant, double topWidth, double grow)
    {
        double bottomLeft = x - grow;
        double bottomRight = x + w + grow;
        double topLeft = x + slant - grow;
        double topRight = x + slant + topWidth + grow;
        double top = y - grow;
        double bottom = y + h + grow;
        return new[]
        {
            new PointF((float)topLeft, (float)top),
            new PointF((float)topRight, (float)top),
            new PointF((float)bottomRight, (float)bottom),
            new PointF((float)bottomLeft, (float)bottom),
        };
    }

    private static Color Shade(Color color, double factor)
    {
        int r = Math.Clamp((int)Math.Round(color.R * factor), 0, 255);
        int gr = Math.Clamp((int)Math.Round(color.G * factor), 0, 255);
        int b = Math.Clamp((int)Math.Round(color.B * factor), 0, 255);
        return Color.FromArgb(r, gr, b);
    }
}
