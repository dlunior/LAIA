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
    /// <summary>The real-data cone (arrivals): where real traffic to the runway regularly flies.</summary>
    public ArrivalCone? Cone { get; init; }
    private readonly Dictionary<(int, int), int> _cells = new();
    private const double Cell = 0.5 * Geo2.MPerNm;
    private static (int, int) Key(V2 p) => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell));

    /// <summary>From real tracks (points in the airport's frame, whole tracks); null with fewer than 12 usable ones.</summary>
    public static TrackReference? Build(string kind, string runway, IEnumerable<IReadOnlyList<V2>> real0, V2 centre)
    {
        var real = real0.ToList();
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
        var r = new TrackReference { Kind = kind, Runway = runway, N = turns.Count, TurnP98 = turns[Math.Min(turns.Count - 1, (int)(turns.Count * 0.98))],
                                     Cone = ArrivalCone.Build(real, centre) };   // departures too (7 Dec: their vectors are chosen against it)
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
        if (N >= 30 && Cone is { } cone)
        {
            // Outside the real-data cone for 1.5 nm or more (user, 6 Dec: the cone, not a fixed 3-nm tube, is the yardstick).
            var (inside, outNm, firstOut) = cone.Score(ins, TrackShape.RadiusNm);
            if (outNm >= 1.5)
            {
                // Where it left the cone and how far off it went (user, 15 Dec: "log where cone exits happen", so the next
                // fix starts from what the real data shows): the first point outside, as distance and bearing from the
                // runway, and the furthest it strayed from where real traffic flies.
                var where = "";
                var rs2 = TrackShape.Resample(ins, 0.5);
                for (var i = 1; i < rs2.Count; i++)
                {
                    var dir = (rs2[i] - rs2[i - 1]).Bearing;
                    if (cone.Inside(rs2[i], dir)) continue;
                    var worst = 0.0;
                    for (var k = i; k < rs2.Count; k++) worst = Math.Max(worst, StrayNm(rs2[k]));
                    var rel = rs2[i] - centre;
                    where = $"; left it {rel.Length / Geo2.MPerNm:0} nm out, {Geo2.Norm(rel.Bearing):000}° from the runway, heading {Geo2.Norm(dir):000}, up to {worst:0.0} nm from where {who} fly";
                    break;
                }
                res.Add($"outside the real cone for {outNm:0.0} nm (from {firstOut:0} nm out; {inside:0%} of its way {(arrival ? "in" : "out")} is in the lanes {who} fly{where})");
            }
        }
        else if (N >= 30)
        {
            var rs = TrackShape.Resample(ins, 0.5);
            var worst = 0.0;
            foreach (var p in rs) worst = Math.Max(worst, StrayNm(p));
            if (worst > 3)   // where real traffic went needs enough of it to say
                res.Add($"strayed {worst:0.0} nm from anywhere {who} flew (within {TrackShape.RadiusNm:0} nm)");
        }
        return res;
    }
}

/// <summary>
/// The real-data cone to (or from) one runway (user, 6 Dec: "the ADSB data should be the main source of truth, and it
/// doesn't have to be a specific track, just within its cone"): where real aircraft to that runway regularly flew —
/// a point is inside where enough different real aircraft passed near it going the same way. "Near" grows with the
/// distance from the runway (real traffic is tight on the final and spread out 30 nm away): 0.5 nm plus 6% of the
/// distance (1.1 nm at 10 nm, 2.3 nm at 30 nm). "Enough" is 2% of the real tracks, and at least three — so one
/// aircraft's hold, 360 or odd vector doesn't make the cone. No track is copied: a path anywhere inside is as good.
/// </summary>
public sealed class ArrivalCone
{
    private const double Nm = Geo2.MPerNm;
    private const double CellNm = 0.5;
    private const int Buckets = 12;   // 30° each
    public int N { get; }
    public int MinSupport { get; }
    private readonly V2 _thr;
    private readonly int _words;
    private readonly Dictionary<(int x, int y, int b), ulong[]> _cells = new();

    private ArrivalCone(V2 thr, int n) { _thr = thr; N = n; _words = (n + 63) / 64; MinSupport = Math.Max(3, (int)Math.Ceiling(0.02 * n)); }

    /// <summary>From real tracks (the airport's frame); null with fewer than 12.</summary>
    public static ArrivalCone? Build(IEnumerable<IReadOnlyList<V2>> real, V2 threshold)
    {
        var tracks = real.Where(t => t.Count >= 4).ToList();
        if (tracks.Count < 12) return null;
        var c = new ArrivalCone(threshold, tracks.Count);
        for (var ti = 0; ti < tracks.Count; ti++)
        {
            var rs = TrackShape.Resample(tracks[ti], 0.5);
            for (var i = 0; i < rs.Count; i++)
            {
                var a = rs[Math.Max(0, i - 1)]; var b = rs[Math.Min(rs.Count - 1, i + 1)];
                if ((b - a).Length < 0.1 * Nm) continue;
                var p = rs[i] - threshold;
                var key = (Fl(p.X), Fl(p.Y), Bucket((b - a).Bearing));
                if (!c._cells.TryGetValue(key, out var bits)) c._cells[key] = bits = new ulong[c._words];
                bits[ti >> 6] |= 1UL << (ti & 63);
            }
        }
        return c;
    }

    private static int Fl(double m) => (int)Math.Floor(m / (CellNm * Nm));
    private static int Bucket(double deg) => (int)Math.Floor(Geo2.Norm(deg) / 30) % Buckets;

    /// <summary>How near (nm) counts at this distance from the runway (nm).</summary>
    public static double WidthNm(double fromRunwayNm) => 0.5 + 0.06 * fromRunwayNm;

    /// <summary>How many different real aircraft flew near the point going about the same way (within 45°).</summary>
    public int Support(V2 p, double dirDeg)
    {
        var rel = p - _thr;
        var w = WidthNm(rel.Length / Nm) * Nm;
        var acc = new ulong[_words];
        int x0 = Fl(rel.X - w), x1 = Fl(rel.X + w), y0 = Fl(rel.Y - w), y1 = Fl(rel.Y + w);
        var half = CellNm * Nm * 0.5;
        // The 30° buckets whose middle is within 45° of the way it's going.
        Span<int> bs = stackalloc int[4]; var nb = 0;
        for (var b = 0; b < Buckets; b++) if (Math.Abs(Geo2.Diff(b * 30 + 15, dirDeg)) <= 45 && nb < 4) bs[nb++] = b;
        for (var x = x0; x <= x1; x++)
            for (var y = y0; y <= y1; y++)
            {
                var cc = new V2((x + 0.5) * CellNm * Nm, (y + 0.5) * CellNm * Nm);
                if ((cc - rel).Length > w + half) continue;
                for (var k = 0; k < nb; k++)
                    if (_cells.TryGetValue((x, y, bs[k]), out var bits))
                        for (var i = 0; i < _words; i++) acc[i] |= bits[i];
            }
        var n = 0;
        foreach (var v in acc) n += System.Numerics.BitOperations.PopCount(v);
        return n;
    }

    public bool Inside(V2 p, double dirDeg) => Support(p, dirDeg) >= MinSupport;

    // ---- the travelled lanes (user, 10 Dec: "when I hear cone I think inside the horizontal and vertical extremes of the
    // ADS-B data" — the extremes are the hard boundary; inside them, fly where most real traffic flies, not along the edge).
    /// <summary>A point is in a travelled lane when at least this share of the busiest lane at the same distance from the
    /// runway passed near it going the same way (a smaller STAR's stream is still a lane; one aircraft's odd vector is not).</summary>
    public const double LaneShare = 0.15;
    private double[]? _ringMax;
    private readonly object _ringGate = new();

    /// <summary>The busiest lane's support at each whole nm from the runway (from the most-flown cells of that ring).</summary>
    private double[] RingMax()
    {
        lock (_ringGate)
        {
            if (_ringMax is not null) return _ringMax;
            var byRing = new Dictionary<int, List<((int x, int y, int b) k, int n)>>();
            foreach (var (k, bits) in _cells)
            {
                var c = new V2((k.x + 0.5) * CellNm * Nm, (k.y + 0.5) * CellNm * Nm);
                var r = (int)(c.Length / Nm);
                var n = 0; foreach (var v in bits) n += System.Numerics.BitOperations.PopCount(v);
                if (!byRing.TryGetValue(r, out var l)) byRing[r] = l = new();
                l.Add((k, n));
            }
            var max = new double[byRing.Count == 0 ? 1 : byRing.Keys.Max() + 2];
            foreach (var (r, l) in byRing)
                foreach (var (k, _) in l.OrderByDescending(x => x.n).Take(8))
                {
                    var c = new V2((k.x + 0.5) * CellNm * Nm, (k.y + 0.5) * CellNm * Nm) + _thr;
                    max[r] = Math.Max(max[r], Support(c, k.b * 30 + 15));
                }
            // Smoothed over the neighbouring rings (a ring with few cells isn't the measure on its own).
            var sm = new double[max.Length];
            for (var r = 0; r < max.Length; r++) sm[r] = Math.Max(max[r], Math.Max(r > 0 ? max[r - 1] : 0, r + 1 < max.Length ? max[r + 1] : 0));
            return _ringMax = sm;
        }
    }

    /// <summary>How travelled the place is: the real aircraft near it going this way, as a share of the busiest lane at
    /// the same distance from the runway (0 off the data, about 1 in the busiest lane).</summary>
    public double Lane(V2 p, double dirDeg)
    {
        var sup = Support(p, dirDeg);
        if (sup < MinSupport) return 0;
        var rm = RingMax();
        var r = Math.Min(rm.Length - 1, (int)((p - _thr).Length / Nm));
        return rm[r] <= 0 ? 1 : Math.Min(1.5, sup / rm[r]);
    }

    /// <summary>In a travelled lane (see <see cref="LaneShare"/>), and of course inside the extremes.</summary>
    public bool Typical(V2 p, double dirDeg) => Lane(p, dirDeg) >= LaneShare;

    /// <summary>
    /// How much of a path (points to the runway, the airport's frame) is inside the cone, from <paramref name="maxNm"/>
    /// to 1 nm from the runway: the share inside (1 = all), the nm outside, and the furthest-out place it's outside
    /// (nm from the runway; NaN when it isn't).
    /// </summary>
    public (double inside, double outsideNm, double firstOutNm) Score(IReadOnlyList<V2> path, double maxNm = 40)
    {
        var f = ScoreFull(path, maxNm);
        return (f.typical, f.outsideNm, f.firstOutNm);
    }

    /// <summary>
    /// A path against the real data (user, 10 Dec): how much of it is in the travelled lanes (<c>typical</c> — what "inside"
    /// means everywhere a way is chosen or judged), how much is merely within the extremes (<c>inside</c>), the nm outside
    /// the extremes and where that starts. <see cref="Score"/> gives the typical share as its "inside".
    /// </summary>
    public (double typical, double inside, double outsideNm, double firstOutNm) ScoreFull(IReadOnlyList<V2> path, double maxNm = 40)
    {
        var rs = TrackShape.Resample(path, 0.5);
        int tot = 0, inn = 0, typ = 0; var firstOut = double.NaN;
        for (var i = 0; i < rs.Count; i++)
        {
            var r = (rs[i] - _thr).Length / Nm;
            if (r > maxNm || r < 1) continue;
            var a = rs[Math.Max(0, i - 1)]; var b = rs[Math.Min(rs.Count - 1, i + 1)];
            if ((b - a).Length < 0.1 * Nm) continue;
            tot++;
            var lane = Lane(rs[i], (b - a).Bearing);
            if (lane > 0) { inn++; if (lane >= LaneShare) typ++; }
            else if (double.IsNaN(firstOut)) firstOut = r;
        }
        return (tot == 0 ? 1 : typ / (double)tot, tot == 0 ? 1 : inn / (double)tot, (tot - inn) * 0.5, firstOut);
    }
}
