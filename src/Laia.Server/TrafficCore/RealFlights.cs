namespace Laia.Server.TrafficCore;

/// <summary>
/// The real flights of the last 28 days (the LAIA Collector's legs: callsign, departure and arrival airports and times),
/// to tell who a learned real track was (user, 8 Dec: "Can LAIA match destinations, arrival fields and airline trends
/// for runways?"). A learned departure is the leg that took off from that airport within 5 minutes of the track's
/// take-off; an arrival, the one that landed within 5 minutes. Filled by the real timetable service.
/// </summary>
public static class RealFlights
{
    public sealed record Match(string Callsign, string Other);
    private static readonly object Gate = new();
    private static Dictionary<string, List<(double t, string cs, string other)>> _dep = new(StringComparer.OrdinalIgnoreCase),
        _arr = new(StringComparer.OrdinalIgnoreCase);
    public static int Version { get; private set; }

    public static void Set(IEnumerable<IEnumerable<TraceLegs.Leg>> days)
    {
        var dep = new Dictionary<string, List<(double, string, string)>>(StringComparer.OrdinalIgnoreCase);
        var arr = new Dictionary<string, List<(double, string, string)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var day in days)
            foreach (var l in day)
            {
                if (l.Callsign.Length == 0) continue;
                if (l.Dep.Length > 0 && !double.IsNaN(l.DepT)) (dep.TryGetValue(l.Dep, out var a) ? a : dep[l.Dep] = new()).Add((l.DepT, l.Callsign, l.Arr));
                if (l.Arr.Length > 0 && !double.IsNaN(l.ArrT)) (arr.TryGetValue(l.Arr, out var b) ? b : arr[l.Arr] = new()).Add((l.ArrT, l.Callsign, l.Dep));
            }
        foreach (var l in dep.Values) l.Sort((x, y) => x.Item1.CompareTo(y.Item1));
        foreach (var l in arr.Values) l.Sort((x, y) => x.Item1.CompareTo(y.Item1));
        lock (Gate) { _dep = dep; _arr = arr; Version++; }
    }

    /// <summary>The real flight that took off from (departure) or landed at this airport nearest this time, within 5 min.</summary>
    public static Match? Find(string icao, double t, bool departure)
    {
        List<(double t, string cs, string other)>? list;
        lock (Gate) list = (departure ? _dep : _arr).GetValueOrDefault(icao);
        if (list is null || list.Count == 0) return null;
        var lo = 0; var hi = list.Count - 1;
        while (lo < hi) { var mid = (lo + hi) / 2; if (list[mid].t < t) lo = mid + 1; else hi = mid; }
        (double t, string cs, string other)? best = null;
        for (var k = Math.Max(0, lo - 3); k <= Math.Min(list.Count - 1, lo + 3); k++)
            if (Math.Abs(list[k].t - t) <= 300 && (best is null || Math.Abs(list[k].t - t) < Math.Abs(best.Value.t - t))) best = list[k];
        return best is { } b ? new Match(b.cs, b.other) : null;
    }
}
