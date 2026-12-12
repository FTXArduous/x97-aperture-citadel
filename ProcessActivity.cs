using System.Runtime.InteropServices;

namespace Woee;

// Reports the most recent child process started under an app's window process,
// so the status card can show activity such as a build or a terminal command.
internal sealed class ProcessActivityTracker
{
    private static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(4);
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "conhost", "WerFault" };

    private Dictionary<int, (int Parent, string Name)> _known = new();
    private readonly Dictionary<int, (string Name, DateTime At)> _recent = new();
    private bool _seeded;

    public void Update(HashSet<int> watched)
    {
        var snapshot = Snapshot();
        var now = DateTime.UtcNow;

        if (_seeded)
        {
            foreach (var (pid, info) in snapshot)
            {
                if (_known.ContainsKey(pid) || Ignored.Contains(info.Name))
                {
                    continue;
                }

                int ancestor = info.Parent;
                for (int depth = 0; depth < 12 && ancestor != 0; depth++)
                {
                    if (watched.Contains(ancestor))
                    {
                        _recent[ancestor] = (info.Name, now);
                        break;
                    }

                    if (!snapshot.TryGetValue(ancestor, out var parent))
                    {
                        break;
                    }

                    ancestor = parent.Parent;
                }
            }
        }

        _seeded = true;
        _known = snapshot;
    }

    public string? RecentChild(int pid)
    {
        if (_recent.TryGetValue(pid, out var entry) && DateTime.UtcNow - entry.At < IdleAfter)
        {
            return entry.Name;
        }

        return null;
    }

    private static Dictionary<int, (int Parent, string Name)> Snapshot()
    {
        var result = new Dictionary<int, (int, string)>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE)
        {
            return result;
        }

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref entry))
            {
                return result;
            }

            do
            {
                string name = entry.szExeFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? entry.szExeFile[..^4]
                    : entry.szExeFile;
                result[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, name);
            }
            while (Process32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }

        return result;
    }

    private const uint TH32CS_SNAPPROCESS = 0x2;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
