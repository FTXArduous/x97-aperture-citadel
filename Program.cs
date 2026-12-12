using System.Diagnostics;
using System.Runtime.InteropServices;
using Woee;

// Usage:
//   Woee [rateHz=4800] [seconds=5]   timing benchmark (does not touch other processes)
//   Woee layer [seconds]              desktop layer over Explorer (0 or omitted = until Ctrl+L+K)
//   Woee timing                       prints the layer's shared timing block (layer must be running)
//   Woee verify [folder ...]          runs the file verifier in the foreground and prints completed files

if (args.Length > 0 && args[0].Equals("layer", StringComparison.OrdinalIgnoreCase))
{
    DesktopLayer.Run(args.Skip(1).ToArray());
    return;
}

[DllImport("kernel32.dll")] static extern bool AttachConsole(int processId);
[DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
[DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);

// The app is a GUI executable, so attach to the launching terminal to print benchmark output.
const int AttachParentProcess = -1;
AttachConsole(AttachParentProcess);

if (args.Length > 0 && args[0].Equals("timing", StringComparison.OrdinalIgnoreCase))
{
    if (!ShellTiming.TryRead(out var block))
    {
        Console.WriteLine("Shell timing is not running. Start the layer first.");
        return;
    }
    Console.WriteLine($"Target rate:      {block.TargetHz} Hz");
    Console.WriteLine($"Tick:             {block.Tick}  (virtual slot {block.VirtualSlot} of {block.VirtualSlots})");
    Console.WriteLine($"Measured rate:    {block.MeasuredHz:F1} Hz (last second)");
    Console.WriteLine($"Update lateness:  {block.MeanJitterUs:F1} us mean, {block.MaxLateUs:F1} us max");
    Console.WriteLine($"Ticks skipped:    {block.MissedTicks} (passed between updates)");
    Console.WriteLine($"Layer CPU:        {block.CpuPercent:F1}% of one core");
    return;
}

if (args.Length > 0 && args[0].Equals("verify", StringComparison.OrdinalIgnoreCase))
{
    var folders = args.Length > 1 ? args[1..] : FileVerifier.DefaultRoots();
    using var verifier = new FileVerifier(folders, FileVerifier.DefaultRecordPath);
    verifier.FileVerified += (path, hash) => Console.WriteLine($"verified  {hash[..16]}...  {path}");
    verifier.Start();
    Console.WriteLine($"Watching {string.Join(", ", folders)} (Ctrl+C to stop).");
    Thread.Sleep(Timeout.Infinite);
    return;
}

int rateHz = args.Length > 0 && int.TryParse(args[0], out var r) ? r : 4800;
double seconds = args.Length > 1 && double.TryParse(args[1], out var s) ? s : 5.0;

const uint TimerResolutionMs = 1;
timeBeginPeriod(TimerResolutionMs);
try
{
    Thread.CurrentThread.Priority = ThreadPriority.Highest;

    double freq = Stopwatch.Frequency;
    double periodTicks = freq / rateHz;
    long start = Stopwatch.GetTimestamp();
    long end = start + (long)(seconds * freq);
    double deadline = start;
    long last = start;
    long missed = 0;
    var intervalsUs = new List<double>((int)(rateHz * seconds) + 16);
    var lateUs = new List<double>((int)(rateHz * seconds) + 16);

    var cpuStart = Process.GetCurrentProcess().TotalProcessorTime;

    while (true)
    {
        while (true)
        {
            double remainingMs = (deadline - Stopwatch.GetTimestamp()) * 1000.0 / freq;
            if (remainingMs <= 0) break;
            if (remainingMs > 2.0) Thread.Sleep(1);
            else Thread.SpinWait(20);
        }

        long tick = Stopwatch.GetTimestamp();
        if (tick >= end) break;

        lateUs.Add((tick - deadline) * 1e6 / freq);
        intervalsUs.Add((tick - last) * 1e6 / freq);
        last = tick;

        deadline += periodTicks;
        while (deadline < tick)
        {
            deadline += periodTicks;
            missed++;
        }
    }

    var cpuUsed = (Process.GetCurrentProcess().TotalProcessorTime - cpuStart).TotalSeconds;
    double wall = (Stopwatch.GetTimestamp() - start) / freq;

    if (intervalsUs.Count < 2)
    {
        Console.WriteLine("Not enough ticks collected.");
        return;
    }

    var sorted = intervalsUs.Skip(1).OrderBy(x => x).ToArray();
    double mean = sorted.Average();
    double stddev = Math.Sqrt(sorted.Sum(x => (x - mean) * (x - mean)) / sorted.Length);
    double Pct(double p) => sorted[(int)Math.Min(sorted.Length - 1, p * sorted.Length)];
    double maxLate = lateUs.Max();
    double meanLate = lateUs.Average();
    double targetUs = 1e6 / rateHz;

    Console.WriteLine($"Target rate:        {rateHz} Hz ({targetUs:F3} us period)");
    Console.WriteLine($"Timer resolution:   {TimerResolutionMs} ms (timeBeginPeriod)");
    Console.WriteLine($"Ticks:              {intervalsUs.Count}  (missed deadlines: {missed})");
    Console.WriteLine($"Interval mean:      {mean:F3} us  (stddev {stddev:F3} us)");
    Console.WriteLine($"Interval min/max:   {sorted[0]:F3} / {sorted[^1]:F3} us");
    Console.WriteLine($"Interval p50/p99/p99.9: {Pct(0.50):F3} / {Pct(0.99):F3} / {Pct(0.999):F3} us");
    Console.WriteLine($"Lateness mean/max:  {meanLate:F3} / {maxLate:F3} us");
    Console.WriteLine($"CPU usage:          {cpuUsed / wall * 100:F1}% of one core over {wall:F2} s");
}
finally
{
    timeEndPeriod(TimerResolutionMs);
}

