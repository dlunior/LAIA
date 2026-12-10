namespace Laia.Server.TrafficCore;

/// <summary>
/// Keeps a line logged again and again from filling the log (user, 9 Dec: "departing runway …" written about four
/// times a second — 54% of a day's server log; "SKW4042: descending early …" eight times in two minutes): the same line
/// again within 5 minutes is left out, and when it next comes through it says how many times it was left out.
/// </summary>
public sealed class LogRepeatGuard
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (double at, int skipped)> _seen = new();
    private readonly Func<double> _now;
    public double WindowSec { get; init; } = 300;
    public int Skipped { get; private set; }

    public LogRepeatGuard(Func<double>? now = null) => _now = now ?? (() => Environment.TickCount64 / 1000.0);

    /// <summary>The line to write (with how often it was left out, if it was), or null to leave it out.</summary>
    public string? Pass(string line)
    {
        var now = _now();
        lock (_gate)
        {
            if (_seen.Count > 20000) foreach (var k in _seen.Where(kv => now - kv.Value.at > WindowSec).Select(kv => kv.Key).ToList()) _seen.Remove(k);
            if (_seen.TryGetValue(line, out var s) && now - s.at < WindowSec)
            {
                _seen[line] = (s.at, s.skipped + 1);
                Skipped++;
                return null;
            }
            _seen[line] = (now, 0);
            return s.skipped > 0 ? $"{line} (also {s.skipped} more time{(s.skipped == 1 ? "" : "s")} in the {WindowSec / 60:0} minutes before, not logged)" : line;
        }
    }
}
