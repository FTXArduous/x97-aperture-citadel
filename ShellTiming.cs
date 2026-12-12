using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace Woee;

// Shell timing service. The layer runs a 4800 Hz tick and publishes its state to the shared-memory
// mapping "Local\WoeeTiming". Cooperating apps opt in by reading it with this seqlock protocol:
//   read Seq; if odd, retry; read the fields; read Seq again; if it changed, retry.
// VirtualSlot is tick % 16 (a simulated schedule, not hardware). Other processes are never modified.
internal sealed class ShellTiming : IDisposable
{
    public const string MappingName = @"Local\WoeeTiming";
    public const int TargetHz = 4800;
    public const int VirtualSlots = 16;
    public const int Magic = 0x574F4545; // "WOEE"
    public const int Version = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct Block
    {
        public int Magic;
        public int Version;
        public int Seq;
        public int TargetHz;
        public long Tick;
        public int VirtualSlots;
        public int VirtualSlot;
        public long QpcFrequency;
        public long QpcOrigin;
        public double MeasuredHz;
        public double MeanJitterUs;
        public double MaxLateUs;
        public long MissedTicks;
        public double CpuPercent;
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
    [DllImport("kernel32.dll")] private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr apc, IntPtr apcArg, bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    private const uint CreateWaitableTimerHighResolution = 0x2;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint WaitInfinite = 0xFFFFFFFF;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    // The tick is derived from the QPC clock at TargetHz, so it is exact. The publisher wakes at WakeHz
    // (the rate the Windows timer can hold) and writes the current tick. Readers can compute the exact
    // tick at any moment from QpcOrigin, QpcFrequency, and TargetHz.
    private const int WakeHz = 2000;

    private readonly Thread _thread;
    private readonly object _sync = new();
    private volatile bool _stop;
    private long _origin;
    private long _statStart;
    private long _statStartTick;
    private long _statWakes;
    private double _statLateSumUs;
    private double _statLateMaxUs;
    private TimeSpan _statCpu;
    private Block _block;

    public ShellTiming()
    {
        _file = MemoryMappedFile.CreateOrOpen(MappingName, 256);
        _view = _file.CreateViewAccessor(0, 256);
        _block = new Block
        {
            Magic = Magic,
            Version = Version,
            TargetHz = TargetHz,
            VirtualSlots = VirtualSlots,
            QpcFrequency = Stopwatch.Frequency,
        };
        _thread = new Thread(Run) { IsBackground = true, Name = "WoeeTiming", Priority = ThreadPriority.Highest };
    }

    public void Start()
    {
        _origin = Stopwatch.GetTimestamp();
        _block.QpcOrigin = _origin;
        _statStart = _origin;
        _statCpu = Process.GetCurrentProcess().TotalProcessorTime;
        _thread.Start();
    }

    public void Dispose()
    {
        _stop = true;
        if (_thread.IsAlive) _thread.Join(500);
        _view.Dispose();
        _file.Dispose();
    }

    // Reads the latest published block. Returns false if the layer is not running.
    public static bool TryRead(out Block block)
    {
        block = default;
        try
        {
            using var file = MemoryMappedFile.OpenExisting(MappingName);
            using var view = file.CreateViewAccessor(0, 256, MemoryMappedFileAccess.Read);
            while (true)
            {
                view.Read(0, out block);
                if (block.Magic != Magic) return false;
                if (block.Seq % 2 != 0) continue;
                view.Read(0, out Block again);
                if (again.Seq == block.Seq) return true;
            }
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private void Run()
    {
        timeBeginPeriod(1);
        IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, CreateWaitableTimerHighResolution, TimerAllAccess);
        try
        {
            double freq = Stopwatch.Frequency;
            double wakeTicks = freq / WakeHz;
            double deadline = _origin + wakeTicks;

            while (!_stop)
            {
                WaitUntil(timer, deadline);

                long now = Stopwatch.GetTimestamp();
                double lateUs = Math.Max(0, (now - deadline) * 1e6 / freq);
                deadline += wakeTicks;
                while (deadline < now) deadline += wakeTicks;

                long tick = (long)((now - _origin) * (double)TargetHz / freq);
                lock (_sync)
                {
                    _statWakes++;
                    _statLateSumUs += lateUs;
                    _statLateMaxUs = Math.Max(_statLateMaxUs, lateUs);

                    if (tick > _block.Tick)
                    {
                        _block.MissedTicks += Math.Max(0, tick - _block.Tick - 1);
                        _block.Tick = tick;
                        _block.VirtualSlot = (int)(tick % VirtualSlots);
                        Publish();
                    }

                    PublishStatsIfDue(now, freq);
                }
            }
        }
        finally
        {
            if (timer != IntPtr.Zero) CloseHandle(timer);
            timeEndPeriod(1);
        }
    }

    private static void WaitUntil(IntPtr timer, double deadline)
    {
        double remainingTicks = deadline - Stopwatch.GetTimestamp();
        if (remainingTicks <= 0) return;
        if (timer == IntPtr.Zero)
        {
            Thread.Sleep(1);
            return;
        }
        // Negative due time means relative, in 100 ns units.
        long due = -Math.Max(1, (long)(remainingTicks * 1e7 / Stopwatch.Frequency));
        SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
        WaitForSingleObject(timer, WaitInfinite);
    }

    // Called under _sync. Publishes measured rate, wake lateness, and CPU once per second.
    private void PublishStatsIfDue(long now, double freq)
    {
        double elapsed = (now - _statStart) / freq;
        if (elapsed < 1.0) return;

        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        _block.MeasuredHz = (_block.Tick - _statStartTick) / elapsed;
        _block.MeanJitterUs = _statWakes > 0 ? _statLateSumUs / _statWakes : 0;
        _block.MaxLateUs = _statLateMaxUs;
        _block.CpuPercent = (cpu - _statCpu).TotalSeconds / elapsed * 100.0;
        _statStart = now;
        _statStartTick = _block.Tick;
        _statCpu = cpu;
        _statWakes = 0;
        _statLateSumUs = 0;
        _statLateMaxUs = 0;
        Publish();
    }

    // Seqlock write: Seq is odd while the block is being updated, then even when it is consistent.
    private void Publish()
    {
        _block.Seq++;
        _view.Write(0, ref _block);
        Thread.MemoryBarrier();
        _block.Seq++;
        _view.Write(0, ref _block);
    }
}
