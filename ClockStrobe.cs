using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;

namespace Woee;

// 10x3 amber strobe beside the clock. Lit for 0.3 s, dark for 0.3 s, redrawn at 24 fps.
// Each frame's brightness is 28-37% from a 24-bit LCG seeded by the percent sequence.
internal static class ClockStrobe
{
    private const int FramesPerSecond = 24;
    private const int HalfCycleMs = 300;
    private const uint Multiplier = 0x5DEECD;
    private const uint Increment = 0xB;
    private const uint Mask24 = 0xFFFFFF;

    private static readonly int[] Sequence = { 28, 35, 33, 32, 29, 31, 30, 33, 35, 34, 37, 36, 20 };
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static uint _state = Seed(Sequence);
    private static long _lastFrame = -1;
    private static int _percent = 28;

    public static void Draw(Graphics g, Rectangle rect)
    {
        long ms = Clock.ElapsedMilliseconds;
        long frame = ms * FramesPerSecond / 1000;
        if (frame != _lastFrame)
        {
            _lastFrame = frame;
            _percent = NextPercent();
        }

        if ((ms / HalfCycleMs) % 2 != 0)
        {
            return;
        }

        int alpha = _percent * 255 / 100;
        using var brush = new SolidBrush(Color.FromArgb(alpha, 255, 176, 0));
        g.FillRectangle(brush, rect);
    }

    private static uint Seed(IEnumerable<int> values)
    {
        uint state = 0x5A5A5A;
        foreach (int value in values)
        {
            state = (state * Multiplier + (uint)value + Increment) & Mask24;
        }

        return state;
    }

    private static int NextPercent()
    {
        _state = (_state * Multiplier + Increment) & Mask24;
        return 28 + (int)((_state >> 8) % 10);
    }
}
