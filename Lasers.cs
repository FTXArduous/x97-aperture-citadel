using System.Drawing;

namespace Woee;

// Low-resolution laser beams drawn on a 3 px grid. Each beam ends in a metal cap and stops before it
// reaches any other beam (a one-cell gap is kept), so beams never connect. Seven patterns.
internal static class Lasers
{
    public const int StyleCount = 7;

    private const int Cell = 3;
    private const int MinCells = 3;

    // Default laser colors. Appearance keeps an editable copy, like the mix palette.
    public static readonly Color[] DefaultPalette =
    {
        Color.FromArgb(0, 255, 255),
        Color.FromArgb(255, 0, 255),
        Color.FromArgb(170, 255, 0),
        Color.FromArgb(255, 240, 0),
        Color.FromArgb(255, 20, 147),
        Color.FromArgb(60, 140, 255),
        Color.FromArgb(255, 120, 0),
        Color.FromArgb(255, 255, 255),
    };

    private static readonly Color CapDark = Color.FromArgb(58, 64, 72);
    private static readonly Color CapLight = Color.FromArgb(160, 168, 178);

    public static void Draw(Graphics g, int width, int height, int amount, int style, IReadOnlyList<Color> palette)
    {
        if (amount <= 0 || width <= 0 || height <= 0 || palette.Count == 0)
        {
            return;
        }

        style = Math.Clamp(style, 0, StyleCount - 1);
        int cols = (width + Cell - 1) / Cell;
        int rows = (height + Cell - 1) / Cell;
        var owner = new int[cols, rows]; // 0 is empty, otherwise beam id + 1
        var random = new Random(style * 104729 + 5);
        int attempts = 8 + amount * 40 / 100;
        int id = 0;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            var cells = Trace(NextBeam(style, random, cols, rows), owner, cols, rows, ++id);
            if (cells.Count < MinCells)
            {
                continue;
            }

            Color core = palette[random.Next(palette.Count)];
            Draw(g, cells, core, amount);
        }
    }

    private readonly record struct Beam(double X, double Y, double Dx, double Dy, double Length);

    // Each style has its own start and direction rules.
    private static Beam NextBeam(int style, Random random, int cols, int rows)
    {
        switch (style)
        {
            case 0: // Rails: long horizontal runs entering from one side.
            {
                bool fromLeft = random.Next(2) == 0;
                return new Beam(fromLeft ? 0 : cols - 1, random.Next(rows), fromLeft ? 1 : -1, 0, cols);
            }
            case 1: // Drops: long vertical runs from the top or bottom edge.
            {
                bool fromTop = random.Next(2) == 0;
                return new Beam(random.Next(cols), fromTop ? 0 : rows - 1, 0, fromTop ? 1 : -1, rows);
            }
            case 2: // Diagonal: 45 degree runs from random edge points.
            {
                double dx = random.Next(2) == 0 ? 1 : -1;
                double dy = random.Next(2) == 0 ? 1 : -1;
                double norm = Math.Sqrt(2);
                return new Beam(random.Next(cols), random.Next(rows), dx / norm, dy / norm, Math.Min(cols, rows) * 1.5);
            }
            case 3: // Cross-hatch: short horizontal or vertical segments.
            {
                bool horizontal = random.Next(2) == 0;
                return new Beam(random.Next(cols), random.Next(rows), horizontal ? 1 : 0, horizontal ? 0 : 1, 4 + random.Next(7));
            }
            case 4: // Burst: short rays at random angles from random points.
            {
                double angle = random.NextDouble() * Math.PI * 2;
                return new Beam(random.Next(cols), random.Next(rows), Math.Cos(angle), Math.Sin(angle), 4 + random.Next(9));
            }
            case 5: // Zigzag: 30 degree steps.
            {
                double angle = random.Next(12) * Math.PI / 6;
                return new Beam(random.Next(cols), random.Next(rows), Math.Cos(angle), Math.Sin(angle), 4 + random.Next(5));
            }
            default: // Pips: many short axis-aligned stubs.
            {
                bool horizontal = random.Next(2) == 0;
                return new Beam(random.Next(cols), random.Next(rows), horizontal ? 1 : 0, horizontal ? 0 : 1, 3 + random.Next(2));
            }
        }
    }

    // Walks the beam in half-cell steps. The walk stops at the bar edge, or before any cell that is
    // occupied or touches another beam, so beams keep a gap. Accepted cells are claimed for this beam.
    private static List<(int X, int Y)> Trace(Beam beam, int[,] owner, int cols, int rows, int id)
    {
        var cells = new List<(int X, int Y)>();
        for (double t = 0; t <= beam.Length; t += 0.5)
        {
            int x = (int)Math.Floor(beam.X + beam.Dx * t + 0.5);
            int y = (int)Math.Floor(beam.Y + beam.Dy * t + 0.5);
            if (x < 0 || y < 0 || x >= cols || y >= rows)
            {
                break;
            }

            if (cells.Count > 0 && cells[^1] == (x, y))
            {
                continue;
            }

            if (Blocked(owner, cols, rows, x, y, id))
            {
                break;
            }

            cells.Add((x, y));
        }

        if (cells.Count >= MinCells)
        {
            foreach (var (x, y) in cells)
            {
                owner[x, y] = id;
            }
        }

        return cells;
    }

    private static bool Blocked(int[,] owner, int cols, int rows, int x, int y, int id)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx;
                int ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= cols || ny >= rows)
                {
                    continue;
                }

                int other = owner[nx, ny];
                if (other != 0 && other != id)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void Draw(Graphics g, List<(int X, int Y)> cells, Color core, int amount)
    {
        int alpha = Math.Clamp(120 + amount * 135 / 100, 0, 255);
        using var beam = new SolidBrush(Color.FromArgb(alpha, core));
        using var cap = new SolidBrush(CapDark);
        using var capEdge = new SolidBrush(CapLight);
        for (int i = 0; i < cells.Count; i++)
        {
            var (x, y) = cells[i];
            int px = x * Cell;
            int py = y * Cell;
            bool isCap = i == 0 || i == cells.Count - 1;
            if (isCap)
            {
                g.FillRectangle(cap, px, py, Cell, Cell);
                g.FillRectangle(capEdge, px, py, Cell, 1);
            }
            else
            {
                g.FillRectangle(beam, px, py, Cell, Cell);
            }
        }
    }
}
