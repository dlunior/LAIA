namespace Laia.Server.TrafficCore;

/// <summary>
/// The shape of a flown track judged against real traffic (user, 30 Nov: "track recording need to be part of evals
/// always going forward" — the crooked WYNDE3 tracks were only seen by plotting the recording; the in-flight watch
/// compares an aircraft with its own path, so a crooked path flown faithfully passed). Inside 30 nm of the runway:
/// how much it turned in all (a zigzag or a balloon out and back turns far more than real traffic does), and how far
/// it went from anywhere real traffic to that runway flew. The yardstick is the real tracks themselves — whatever the
/// airport, never a number tuned to one field.
/// </summary>
public static class TrackShape
{
    public const double RadiusNm = 30;
    private const double Nm = Geo2.MPerNm;

    /// <summary>Points every <paramref name="stepNm"/> along the track.</summary>
    public static List<V2> Resample(IReadOnlyList<V2> pts, double stepNm = 1.0)
    {
        var res = new List<V2>();
        if (pts.Count == 0) return res;
        var step = stepNm * Nm;
        res.Add(pts[0]);
        var carry = 0.0;
        for (var i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1]; var b = pts[i];
            var len = (b - a).Length;
            if (len < 1) continue;
            var d = step - carry;
            while (d <= len) { res.Add(a + (b - a) * (d / len)); d += step; }
            carry = len - (d - step);
        }
        return res;
    }

    /// <summary>The part of a track inside the radius around <paramref name="centre"/>: for an arrival the last time
    /// in (to the runway), for a departure the first time out (from the runway).</summary>
    public static List<V2> Inside(IReadOnlyList<V2> pts, V2 centre, bool arrival, double radiusNm = RadiusNm)
    {
        var r = radiusNm * Nm;
        var res = new List<V2>();
        if (arrival)
        {
            for (var i = pts.Count - 1; i >= 0 && (pts[i] - centre).Length <= r; i--) res.Add(pts[i]);
            res.Reverse();
        }
        else
            for (var i = 0; i < pts.Count && (pts[i] - centre).Length <= r; i++) res.Add(pts[i]);
        return res;
    }

    /// <summary>All the turning along a resampled track, in degrees (left and right both counted).</summary>
    public static double Turning(IReadOnlyList<V2> rs)
    {
        var sum = 0.0;
        for (var i = 1; i + 1 < rs.Count; i++)
        {
            var d = Math.Abs(Geo2.Diff((rs[i] - rs[i - 1]).Bearing, (rs[i + 1] - rs[i]).Bearing));
            if (d > 1) sum += d;
        }
        return sum;
    }

    /// <summary>How far along the track inside the radius (nm).</summary>
    public static double LengthNm(IReadOnlyList<V2> pts)
    {
        var s = 0.0;
        for (var i = 1; i < pts.Count; i++) s += (pts[i] - pts[i - 1]).Length;
        return s / Nm;
    }
}

/// <summary>Real traffic to (or from) one runway: how much it turns inside 30 nm and where it flies.</summary>
public sealed class TrackReference
{
    public required string Kind { get; init; }
    public required string Runway { get; init; }
    public int N { get; init; }
    public double TurnP98 { get; init; }
    private readonly Dictionary<(int, int), int> _cells = new();
    private const double Cell = 0.5 * Geo2.MPerNm;
    private static (int, int) Key(V2 p) => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell));

    /// <summary>From real tracks (points in the airport's frame, whole tracks); null with fewer than 12 usable ones.</summary>
    public static TrackReference? Build(string kind, string runway, IEnumerable<IReadOnlyList<V2>> real, V2 centre)
    {
        var arrival = kind == "arrival";
        var turns = new List<double>();
        var cells = new Dictionary<(int, int), int>();
        foreach (var t in real)
        {
            var ins = TrackShape.Inside(t, centre, arrival);
            if (TrackShape.LengthNm(ins) < 15) continue;   // seen only near the field: says nothing of the way in
            var rs = TrackShape.Resample(ins, 0.25);
            turns.Add(TrackShape.Turning(TrackShape.Resample(ins)));
            foreach (var k in rs.Select(Key).Distinct()) cells[k] = cells.GetValueOrDefault(k) + 1;
        }
        if (turns.Count < 12) return null;
        turns.Sort();
        var r = new TrackReference { Kind = kind, Runway = runway, N = turns.Count, TurnP98 = turns[Math.Min(turns.Count - 1, (int)(turns.Count * 0.98))] };
        foreach (var (k, n) in cells) if (n >= 2) r._cells[k] = n;   // flown by two or more real aircraft
        return r;
    }

    /// <summary>How far (nm) the point is from anywhere two or more real aircraft flew (up to 10 nm).</summary>
    public double StrayNm(V2 p)
    {
        var (cx, cy) = Key(p);
        for (var ring = 0; ring <= 20; ring++)
        {
            var best = double.MaxValue;
            for (var dx = -ring; dx <= ring; dx++)
                for (var dy = -ring; dy <= ring; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring || !_cells.ContainsKey((cx + dx, cy + dy))) continue;
                    var c = new V2((cx + dx + 0.5) * Cell, (cy + dy + 0.5) * Cell);
                    best = Math.Min(best, (c - p).Length);
                }
            if (best < double.MaxValue) return Math.Max(0, best - Cell * 0.7) / Geo2.MPerNm;
        }
        return 10;
    }

    /// <summary>The track's faults against real traffic (none: an empty list). <paramref name="track"/> is the whole
    /// flown track in the airport's frame.</summary>
    public List<string> Judge(IReadOnlyList<V2> track, V2 centre)
    {
        var res = new List<string>();
        var arrival = Kind == "arrival";
        var ins = TrackShape.Inside(track, centre, arrival);
        if (TrackShape.LengthNm(ins) < 12) return res;   // not seen far enough out to judge
        var who = arrival ? $"real arrivals to {Runway}" : $"real departures off {Runway}";
        var turn = TrackShape.Turning(TrackShape.Resample(ins));
        if (turn > TurnP98 + 45)
            res.Add($"crooked: turned {turn:0}° in all within {TrackShape.RadiusNm:0} nm of the runway — {who} turn {TurnP98:0}° or less (98 in 100 of {N})");
        var rs = TrackShape.Resample(ins, 0.5);
        var worst = 0.0;
        foreach (var p in rs) worst = Math.Max(worst, StrayNm(p));
        if (worst > 3 && N >= 30)   // where real traffic went needs enough of it to say
            res.Add($"strayed {worst:0.0} nm from anywhere {who} flew (within {TrackShape.RadiusNm:0} nm)");
        return res;
    }
}
