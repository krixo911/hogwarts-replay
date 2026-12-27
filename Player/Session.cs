using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace ReplayLab;

internal sealed record Options {
    public bool Native { get; init; }
    public bool AuthorizedTesting { get; init; }
    public bool SimulateWasd { get; init; }
    public int Seed { get; init; } = 17;
    public int MinDownMs { get; init; } = 100;
    public int MaxDownMs { get; init; } = 450;
    public int MinUpMs { get; init; } = 500;
    public int MaxUpMs { get; init; } = 2500;
    public bool RecordObs { get; init; }
    public string ObsScene { get; init; } = "Hogwarts Legacy Replay";
    public string ObsSource { get; init; } = "Replay Window";
    public int ObsPort { get; init; } = 4455;

    public static Options Load() {
        var p = Path.Combine(AppContext.BaseDirectory, "replay.json");
        if (!File.Exists(p)) return new();
        if (new FileInfo(p).Length > 16384) throw new InvalidDataException("Oversized configuration");
        var o = JsonSerializer.Deserialize<Options>(File.ReadAllText(p),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidDataException();
        if (o.MinDownMs < 40 || o.MinUpMs < 40 || o.MinDownMs > o.MaxDownMs ||
            o.MinUpMs > o.MaxUpMs || o.MaxDownMs > 60000 || o.MaxUpMs > 60000 ||
            o.ObsPort is < 1024 or > 65535 || string.IsNullOrWhiteSpace(o.ObsScene) ||
            string.IsNullOrWhiteSpace(o.ObsSource)) throw new InvalidDataException("Invalid test configuration");
        return o;
    }
}

internal sealed class Session : IDisposable {
    public const string Title = "Hogwarts Legacy";
    public const string Video = "JHMHaIYK3ik";
    public const int Start = 3600;
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "ReplayLab", "HogwartsLegacy");
    public readonly Guid Id = Guid.NewGuid();
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly object sync = new();
    private StreamWriter? writer;
    public readonly string FileName;

    public Session(string kind) {
        string dir = Path.Combine(Root, "Sessions");
        Directory.CreateDirectory(dir);
        FileName = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Id:N}.jsonl");
        writer = new StreamWriter(new FileStream(FileName, FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 4096, FileOptions.SequentialScan)) { AutoFlush = true };
        Log("open", new { category = Title, source = Video, start = Start, material = "video_replay",
            interactiveGameplay = false, kind, platform = "win-x64", preferred = "1080p60", measuredFps = (int?)null });
    }
    public void Log(string evt, object? data = null) {
        lock (sync) {
            try {
                writer?.WriteLine(JsonSerializer.Serialize(new { id = Id, utc = DateTimeOffset.UtcNow,
                    ms = timer.ElapsedMilliseconds, type = evt, data }));
            } catch (IOException) { }
        }
    }
    public void Dispose() {
        lock(sync) { try { writer?.Dispose(); } catch(IOException) {} writer = null; }
    }
}

internal readonly record struct KeySample(char Key, int DownMs, int UpMs);
internal static class InputTest {
    public static IEnumerable<KeySample> Plan(Options o) {
        if (!(o.AuthorizedTesting && o.SimulateWasd)) yield break;
        var r = new Random(o.Seed);
        while(true) yield return new("WASD"[r.Next(4)], r.Next(o.MinDownMs, o.MaxDownMs+1),
            r.Next(o.MinUpMs, o.MaxUpMs+1));
    }
    public static async Task Run(Options o, Session s, CancellationToken stop) {
        try {
            foreach (var sample in Plan(o)) {
                stop.ThrowIfCancellationRequested();
                s.Log("synthetic_test", new { synthetic = true, key = sample.Key, action = "down", sample.DownMs, sample.UpMs });
                try { await Task.Delay(sample.DownMs,stop).ConfigureAwait(false); }
                finally { s.Log("synthetic_test", new { synthetic = true, key = sample.Key, action = "up" }); }
                await Task.Delay(sample.UpMs,stop).ConfigureAwait(false);
            }
        } catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
    }
}

internal sealed class SleepGuard {
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    private bool active;
    public bool Set(bool enabled) {
        if (active == enabled) return true;
        if (SetThreadExecutionState(enabled ? 0x80000003u : 0x80000000u) == 0) return false;
        active = enabled;
        return true;
    }
}

internal sealed class Recovery {
    private int failures;
    private long healthyFrom;
    public int Backoff(long now) {
        healthyFrom = now;
        return ++failures > 6 ? -1 : Math.Min(30, 1 << (failures - 1));
    }
    public void Progress(long now) { if (now - healthyFrom >= 120000) failures = 0; }
    public void Break(long now) { healthyFrom = now; }
}
