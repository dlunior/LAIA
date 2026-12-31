namespace Laia.Server.TrafficCore;

/// <summary>
/// No full circles (user, 24 Nov: "even one loop is a failure"; 31 Dec, KDEN 16L: two arrivals copied the one real 737 that was turned
/// through a 360 there on 1 December). Real flights that went round — a circle, a hold, a go-around — aren't ways in, and no way
/// given to an aircraft may turn it through a full circle, at any distance, counting what it has just flown.
/// </summary>
internal static class LoopGuard
{
    /// <summary>The most turning one way along a line (degrees; left and right cancel), its points thinned to 0.8 nm.</summary>
    public static double Turning(IEnumerable<V2> pts, double startDir = double.NaN)
    {
        var step = 0.8 * Geo2.MPerNm;
        V2? last = null; var dir = startDir; double sum = 0, lo = 0, hi = 0;
        foreach (var p in pts)
        {
            if (last is not { } l) { last = p; continue; }
            var v = p - l;
            if (v.Length < step) continue;
            var b = v.Bearing;
            if (!double.IsNaN(dir)) { sum += Geo2.Diff(dir, b); lo = Math.Min(lo, sum); hi = Math.Max(hi, sum); }
            dir = b; last = p;
        }
        return hi - lo;
    }

    /// <summary>More than this one way is a circle: a real way in from the far side turns 270–300°.</summary>
    public const double Circle = 325;

    /// <summary>
    /// A small circle taken out of a line: where it crosses itself within 30 nm of flying, having turned 250° or more in between, and all of
    /// that more than 15 nm from the runway, the part between is left out. Returns the indexes kept.
    /// </summary>
    public static List<int> WithoutLoops(IReadOnlyList<V2> p, V2 threshold)
    {
        var keep = Enumerable.Range(0, p.Count).ToList();
        for (var guard = 0; guard < 5; guard++)
        {
            var cut = false;
            for (var i = 0; i + 1 < keep.Count && !cut; i++)
            {
                double run = 0;
                for (var j = i + 2; j + 1 < keep.Count; j++)
                {
                    run += (p[keep[j]] - p[keep[j - 1]]).Length;
                    if (run > 30 * Geo2.MPerNm) break;
                    if ((p[keep[j]] - threshold).Length < 15 * Geo2.MPerNm) break;
                    if (!Cross(p[keep[i]], p[keep[i + 1]], p[keep[j]], p[keep[j + 1]])) continue;
                    if (Turning(keep.Skip(i).Take(j - i + 2).Select(k => p[k])) < 250) continue;
                    keep.RemoveRange(i + 1, j - i); cut = true; break;
                }
            }
            if (!cut) break;
        }
        return keep;
    }

    private static bool Cross(V2 a, V2 b, V2 c, V2 d)
    {
        double S(V2 p, V2 q, V2 r) => V2.Cross(q - p, r - p);
        return S(a, b, c) * S(a, b, d) < 0 && S(c, d, a) * S(c, d, b) < 0;
    }
}

public sealed partial class TrafficWorld
{
    /// <summary>Whether a new way would take it through a full circle, with the last 12 minutes it has flown.</summary>
    private bool WouldCircle(Flight f, IEnumerable<V2> way) =>
        LoopGuard.Turning(way) >= LoopGuard.Circle
        || (f.Flown.Count > 3 && LoopGuard.Turning(f.Flown.Where(q => Time - q.t < 720).Select(q => q.p).Concat(way)) >= LoopGuard.Circle);
}
