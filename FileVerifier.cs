using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Woee;

public sealed record VerifiedFile(string Sha256, long Size, DateTime VerifiedUtc);

// Background verifier for new or changed files in the shell's folders. A file is marked complete only
// after RequiredChecks SHA-256 hashes, taken at cascading intervals (1, 2, 4 ... 64 s), all agree.
// Any change restarts the cascade. Files are opened with shared access so other apps are never blocked.
internal sealed class FileVerifier : IDisposable
{
    public const int RequiredChecks = 7;
    private static readonly int[] DelaysSeconds = { 1, 2, 4, 8, 16, 32, 64 };
    private static readonly string[] IgnoredSuffixes = { ".crdownload", ".part", ".tmp", ".download" };
    private static readonly string[] IgnoredNames = { "desktop.ini", "thumbs.db" };
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string[] _roots;
    private readonly string _recordPath;
    private readonly ConcurrentQueue<string> _incoming = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VerifiedFile> _records;
    private Thread? _worker;
    private volatile bool _disposed;

    // Raised on the worker thread when a file completes all checks.
    public event Action<string, string>? FileVerified;

    public FileVerifier(IEnumerable<string> roots, string recordPath)
    {
        _roots = roots.Where(Directory.Exists).ToArray();
        _recordPath = recordPath;
        _records = LoadRecords(recordPath);
    }

    public static string[] DefaultRoots() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
    ];

    public static string DefaultRecordPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Woee", "verified.json");

    public void Start()
    {
        _worker = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Woee file verifier" };
        _worker.Start();

        foreach (var root in _roots)
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += (_, e) => Enqueue(e.FullPath);
            watcher.Changed += (_, e) => Enqueue(e.FullPath);
            watcher.Renamed += (_, e) => Enqueue(e.FullPath);
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
    }

    private void Enqueue(string path)
    {
        if (_disposed || IsIgnored(path) || Directory.Exists(path))
        {
            return;
        }
        _incoming.Enqueue(path);
        _wake.Set();
    }

    private static bool IsIgnored(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("~$", StringComparison.Ordinal)
            || IgnoredNames.Contains(name, StringComparer.OrdinalIgnoreCase)
            || IgnoredSuffixes.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    private void Run()
    {
        long freq = Stopwatch.Frequency;
        while (!_disposed)
        {
            while (_incoming.TryDequeue(out var path))
            {
                Track(path);
            }

            long now = Stopwatch.GetTimestamp();
            long nextDue = long.MaxValue;
            foreach (var path in _pending.Keys.ToArray())
            {
                if (_pending.TryGetValue(path, out var item) && item.DueTick <= now)
                {
                    Check(path, item, now);
                }
                if (_pending.TryGetValue(path, out item))
                {
                    nextDue = Math.Min(nextDue, item.DueTick);
                }
            }

            long waitMs = nextDue == long.MaxValue ? 1000 : Math.Clamp((nextDue - now) * 1000 / freq, 1, 1000);
            _wake.WaitOne((int)waitMs);
        }
    }

    private void Track(string path)
    {
        long now = Stopwatch.GetTimestamp();
        if (_pending.TryGetValue(path, out var item))
        {
            Restart(item, now);
        }
        else
        {
            item = new Pending();
            _pending[path] = item;
            Restart(item, now);
        }
    }

    private static void Restart(Pending item, long now)
    {
        item.Checks = 0;
        item.LastHash = null;
        item.DueTick = now + DelayTicks(0);
    }

    private void Check(string path, Pending item, long now)
    {
        if (!File.Exists(path))
        {
            _pending.Remove(path);
            return;
        }

        var hash = TryHash(path, out long size);
        if (hash is null)
        {
            // Still locked or being written; retry in one second.
            item.DueTick = now + Stopwatch.Frequency;
            return;
        }

        if (item.LastHash is not null && hash != item.LastHash)
        {
            Restart(item, now);
            return;
        }

        item.LastHash = hash;
        item.Checks++;
        if (item.Checks == RequiredChecks)
        {
            _pending.Remove(path);
            Complete(path, hash, size);
            return;
        }
        item.DueTick = now + DelayTicks(item.Checks);
    }

    private void Complete(string path, string hash, long size)
    {
        _records[path] = new VerifiedFile(hash, size, DateTime.UtcNow);
        SaveRecords();
        FileVerified?.Invoke(path, hash);
    }

    private static string? TryHash(string path, out long size)
    {
        size = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            size = stream.Length;
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long DelayTicks(int checksDone) => DelaysSeconds[checksDone] * Stopwatch.Frequency;

    private static Dictionary<string, VerifiedFile> LoadRecords(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<Dictionary<string, VerifiedFile>>(File.ReadAllText(path))
                    ?? new Dictionary<string, VerifiedFile>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
            // A damaged record file is rebuilt as files are verified.
        }
        catch (IOException)
        {
        }
        return new Dictionary<string, VerifiedFile>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveRecords()
    {
        var dir = Path.GetDirectoryName(_recordPath)!;
        Directory.CreateDirectory(dir);
        var tmp = _recordPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_records, JsonOptions));
        File.Move(tmp, _recordPath, overwrite: true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }
        _watchers.Clear();
        _wake.Set();
        _worker?.Join(2000);
        _wake.Dispose();
    }

    private sealed class Pending
    {
        public int Checks;
        public string? LastHash;
        public long DueTick;
    }
}
