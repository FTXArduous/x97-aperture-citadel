using System.Diagnostics;
using System.Drawing;

namespace Woee;

// Blended variant: smooth transitions between the percent sequence, modulated by two offset ripples.
// Drawn at 48 fps in the same 10x3 spot as the strobe, in muted light green.
internal static class ClockBlend
{
    private const double StepMs = 300;
    private static readonly double[] Sequence = { 28, 35, 33, 32, 29, 31, 30, 33, 35, 34, 37, 36, 20 };
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static void Draw(Graphics g, Rectangle rect)
    {
        // Brighter than the background pulse; brightest while the 14-color mix is also on.
        double boost = Appearance.MixEnabled ? 1.4 : 1.2;
        int alpha = (int)Math.Min(255, Math.Round(Alpha() * boost));
        using var brush = new SolidBrush(Color.FromArgb(alpha, 150, 200, 150));
        g.FillRectangle(brush, rect);
    }

    public static int Alpha() => (int)Math.Clamp(Math.Round(Percent() * 255 / 100), 0, 255);

    private static double Percent()
    {
        double ms = Clock.Elapsed.TotalMilliseconds;
        double position = ms / StepMs;
        int index = (int)Math.Floor(position);
        double fraction = position - index;
        double smooth = fraction * fraction * (3 - 2 * fraction);
        double from = Sequence[index % Sequence.Length];
        double to = Sequence[(index + 1) % Sequence.Length];
        double blended = from + (to - from) * smooth;

        double ripple = (Math.Sin(2 * Math.PI * ms / 1200) + Math.Sin(2 * Math.PI * ms / 1700 + 2.1) + 2) / 4;
        return blended * (0.8 + 0.2 * ripple);
    }
}
