using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Laia.Server;

/// <summary>
/// How the server PC is coping (user, 16 Nov: "hows the performance of the server PC? is it handling the load
/// adequately?"): once a minute a line in the log — the whole PC's processor and memory use, LAIA's own, how long the
/// traffic updates took (they run four times a second), .NET's pauses, and the graphics card (speech) — and the same
/// on the status page. A traffic update over a second is logged at once with where the time went (16 Nov, 12:50:30:
/// one 3.8 s gap in the updates to the sim).
/// </summary>
public sealed class PerfMonitor(ILogger<PerfMonitor> log) : BackgroundService
{
    private readonly object _gate = new();
    private int _ticks, _slow, _overBudget;
    private DateTime _budgetLogged = DateTime.MinValue;
    /// <summary>The traffic update's budget (user, 10 Dec: smooth motion — 4 updates a second leave about 100 ms each).</summary>
    public const double BudgetMs = 100;
    private double _sumMs, _maxMs, _maxLockMs;
    private string _maxWhere = "";

    /// <summary>The latest minute, for the status page.</summary>
    public object? Latest { get; private set; }

    /// <summary>One minute, kept for a day for the daily performance report (Release D).</summary>
    public sealed record Minute(DateTime At, double? PcCpu, double LaiaCpu, double? MemPct, double LaiaMb, int Ticks, double AvgMs, double MaxMs,
                                int Over, int Slow, string MaxWhere, int Pilots, int Airports, int Sky);
    private readonly List<Minute> _minutes = new();
    /// <summary>What the world was doing each minute (pilots flying, airports awake, whole-sky flights), set at start.</summary>
    public static Func<(int pilots, int airports, int sky)>? WorldNow { get; set; }
    public List<Minute> Minutes(TimeSpan span)
    {
        lock (_gate) return _minutes.Where(m => DateTime.UtcNow - m.At <= span).ToList();
    }

    /// <summary>One traffic update: how long it took, how long it waited for the lock, and its parts (name → ms).</summary>
    private readonly Dictionary<string, (int n, double ms, double max, long bytes)> _fetches = new();

    /// <summary>A fetch of the traffic (LAIA Sim's positions, the live map): how long it took to put together, and its size
    /// (user, 14 Dec: "do you suspect it's the sending of models and positions to a user PC that is the culprit?" —
    /// it wasn't measured).</summary>
    public void Fetch(string what, double ms, long bytes)
    {
        lock (_gate)
        {
            var f = _fetches.GetValueOrDefault(what);
            _fetches[what] = (f.n + 1, f.ms + ms, Math.Max(f.max, ms), f.bytes + bytes);
        }
    }

    public void Tick(double ms, double lockMs, IReadOnlyList<(string part, double ms)> parts)
    {
        lock (_gate)
        {
            _ticks++; _sumMs += ms;
            if (ms > 250) _slow++;
            if (ms > BudgetMs) _overBudget++;
            _maxLockMs = Math.Max(_maxLockMs, lockMs);
            if (ms > _maxMs)
            {
                _maxMs = ms;
                _maxWhere = string.Join(", ", parts.Where(p => p.ms >= 1).OrderByDescending(p => p.ms).Take(4).Select(p => $"{p.part} {p.ms:0} ms"));
            }
        }
        // Over the budget: said with its parts (at most every 10 s, so a slow spell doesn't fill the log).
        if (ms + lockMs > BudgetMs && ms + lockMs <= 1000 && DateTime.UtcNow - _budgetLogged > TimeSpan.FromSeconds(10))
        {
            _budgetLogged = DateTime.UtcNow;
            log.LogInformation("Traffic update over its {b:0} ms budget: {ms:N0} ms{lk}: {parts}", BudgetMs, ms, lockMs > 50 ? $" (after waiting {lockMs:N0} ms for the traffic lock)" : "",
                string.Join(", ", parts.Where(p => p.ms >= 1).OrderByDescending(p => p.ms).Take(6).Select(p => $"{p.part} {p.ms:N0} ms")));
        }
        if (ms + lockMs > 1000)
            log.LogWarning("Traffic update took {ms:N0} ms{lk}: {parts}", ms, lockMs > 50 ? $" (after waiting {lockMs:N0} ms for the traffic lock)" : "",
                string.Join(", ", parts.Where(p => p.ms >= 1).OrderByDescending(p => p.ms).Select(p => $"{p.part} {p.ms:N0} ms")));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemStatus m);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    /// <summary>The whole machine's processor times, in the shape Windows gives them (kernel time includes idle). On Linux
    /// (the NAS container, LAIA World) from /proc/stat: the total of every column as "kernel", idle plus waiting on the
    /// disk as idle — the same busy share of all cores.</summary>
    private static void ReadSystemTimes(out long idle, out long kernel, out long user)
    {
        if (OperatingSystem.IsWindows()) { GetSystemTimes(out idle, out kernel, out user); return; }
        idle = kernel = user = 0;
        var first = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("cpu "));
        if (first is null) return;
        var f = first.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(x => long.TryParse(x, out var v) ? v : 0).ToArray();
        if (f.Length < 4) return;
        // user nice system idle iowait irq softirq steal (guest time is already inside user)
        kernel = f.Take(Math.Min(8, f.Length)).Sum();
        idle = f[3] + (f.Length > 4 ? f[4] : 0);
    }

    /// <summary>The whole machine's memory in use (percent) and its size (GB): Windows, or /proc/meminfo on Linux.</summary>
    private static (double? pct, double? gb) ReadMemory()
    {
        if (OperatingSystem.IsWindows())
        {
            var m = new MemStatus { Length = (uint)Marshal.SizeOf<MemStatus>() };
            if (!GlobalMemoryStatusEx(ref m)) return (null, null);
            return ((double)m.Load, m.TotalPhys / 1073741824.0);
        }
        double total = 0, avail = 0;
        foreach (var l in File.ReadLines("/proc/meminfo"))
        {
            var parts = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var kb)) continue;
            if (parts[0] == "MemTotal:") total = kb;
            else if (parts[0] == "MemAvailable:") avail = kb;
        }
        if (total <= 0) return (null, null);
        return (Math.Round(100.0 * (total - avail) / total), total / 1048576.0);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var proc = Process.GetCurrentProcess();
        long idle0 = 0, kern0 = 0, user0 = 0;
        try { ReadSystemTimes(out idle0, out kern0, out user0); } catch { }
        var cpu0 = proc.TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        var pause0 = GC.GetTotalPauseDuration();
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { break; }
            try
            {
                // The whole PC's processor: busy share of all cores since the last minute.
                double? pcCpu = null;
                try
                {
                    ReadSystemTimes(out var idle, out var kern, out var user);
                    var total = (kern - kern0) + (user - user0);   // kernel time includes idle
                    if (total > 0) pcCpu = 100.0 * (total - (idle - idle0)) / total;
                    idle0 = idle; kern0 = kern; user0 = user;
                }
                catch { }
                proc.Refresh();
                var cpu = proc.TotalProcessorTime;
                var secs = wall.Elapsed.TotalSeconds; wall.Restart();
                var laiaCpu = 100.0 * (cpu - cpu0).TotalSeconds / Math.Max(1, secs) / Environment.ProcessorCount;
                cpu0 = cpu;
                var pause = GC.GetTotalPauseDuration();
                var pauseMs = (pause - pause0).TotalMilliseconds; pause0 = pause;
                double? memPct = null, memGb = null;
                try { (memPct, memGb) = ReadMemory(); } catch { }
                var laiaMb = proc.WorkingSet64 / 1048576.0;
                var gpu = OperatingSystem.IsWindows() ? await GpuAsync(ct) : null;
                int ticks, slow, over; double avg, max, maxLock; string where; string fetches;
                lock (_gate)
                {
                    fetches = string.Join(", ", _fetches.Select(kv => $"{kv.Key} {kv.Value.n} (average {kv.Value.ms / Math.Max(1, kv.Value.n):0.0} ms, longest {kv.Value.max:0} ms, {kv.Value.bytes / Math.Max(1, kv.Value.n) / 1024.0:0} KB each)"));
                    _fetches.Clear();
                    ticks = _ticks; slow = _slow; over = _overBudget; avg = _ticks > 0 ? _sumMs / _ticks : 0; max = _maxMs; maxLock = _maxLockMs; where = _maxWhere;
                    _ticks = 0; _slow = 0; _overBudget = 0; _sumMs = 0; _maxMs = 0; _maxLockMs = 0; _maxWhere = "";
                }
                var line = $"PC processor {(pcCpu is { } pc ? $"{pc:0}%" : "?")} (LAIA {laiaCpu:0.0}%), memory {(memPct is { } mp ? $"{mp:0}% of {memGb:0} GB" : "?")} (LAIA {laiaMb:N0} MB); "
                    + $"traffic updates {ticks} (average {avg:0.0} ms, longest {max:0} ms{(where.Length > 0 && max >= 50 ? $": {where}" : "")}, {over} over the {BudgetMs:0} ms budget, {slow} over 250 ms{(maxLock > 50 ? $", longest wait for the lock {maxLock:0} ms" : "")}); "
                    + (fetches.Length > 0 ? $"fetches: {fetches}; " : "")
                    + $".NET pauses {pauseMs:0} ms" + (OperatingSystem.IsWindows() ? $"; graphics card {gpu?.text ?? "not read"}" : "");
                log.LogInformation("Performance, last minute: {line}", line);
                var wn = WorldNow?.Invoke() ?? (0, 0, 0);
                lock (_gate)
                {
                    _minutes.Add(new Minute(DateTime.UtcNow, pcCpu, laiaCpu, memPct, laiaMb, ticks, avg, max, over, slow, where, wn.pilots, wn.airports, wn.sky));
                    _minutes.RemoveAll(m => DateTime.UtcNow - m.At > TimeSpan.FromHours(26));
                }
                Latest = new
                {
                    at = DateTime.UtcNow,
                    pcCpu = pcCpu is { } p1 ? Math.Round(p1) : (double?)null,
                    laiaCpu = Math.Round(laiaCpu, 1),
                    memPct, memGb = memGb is { } g ? Math.Round(g) : (double?)null,
                    laiaMb = Math.Round(laiaMb),
                    ticks, avgMs = Math.Round(avg, 1), maxMs = Math.Round(max), slow, pauseMs = Math.Round(pauseMs),
                    gpu = gpu?.text,
                    summary = line,
                };
            }
            catch (Exception ex) { log.LogInformation("Performance reading failed: {msg}", ex.Message); }
        }
    }

    /// <summary>The NVIDIA card's use, memory and temperature (nvidia-smi, installed with its driver).</summary>
    private static async Task<(string text, double util)?> GpuAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var outText = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            var f = outText.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Split(',').Select(x => x.Trim()).ToArray();
            if (f is not { Length: >= 4 }) return null;
            double.TryParse(f[0], System.Globalization.CultureInfo.InvariantCulture, out var util);
            double.TryParse(f[1], System.Globalization.CultureInfo.InvariantCulture, out var used);
            double.TryParse(f[2], System.Globalization.CultureInfo.InvariantCulture, out var tot);
            return ($"{util:0}% busy, {used / 1024:0.0} of {tot / 1024:0} GB memory, {f[3]}°C", util);
        }
        catch { return null; }
    }
}
