using System.Text;

namespace Laia.Server.TrafficCore;

/// <summary>
/// Step 7, stage 1: the moments a real controller's instruction shows in real tracks, each with the situation then
/// (see LearningService.MineTechniques).
/// </summary>
public static class TechniqueMiner
{
    public const int Cols = 21;
    // Row: kind, label (1 the instruction, 0 nothing), held back, then the situation (16), then two extras for the
    // instruction (descent/climb stopped: seconds held, height held over the field; speed: kt taken off, kt before;
    // turn: degrees turned, new track against the runway's).
    public enum TechKind { DescentStop = 1, ClimbStop = 2, SpeedCut = 3, Turn = 4, InterceptLevel = 5, ProcedureTurn = 6 }

    private sealed record Tp(double T, V2 P, double Alt, double Trk, double Gs, double Vs);

    /// <summary>For the tests: one day's tracks mined, the summary back.</summary>
    public static List<string> MineForTest(AirportModel apt, List<List<double[]>> tracks)
    {
        var stats = new Stats();
        using var ms = new MemoryStream();
        MineDay(apt, tracks, false, new BinaryWriter(ms), stats);
        return stats.Report().ToList();
    }

    /// <summary>One day at one airport: every flight's moments, with the traffic around it at each.</summary>
    public static void MineDay(AirportModel apt, List<List<double[]>> tracks, bool heldBack, BinaryWriter w, Stats stats)
    {
        var nm = Geo2.MPerNm;
        var elev = apt.ElevationFt;
        // Every track as points with ground speed, vertical speed (over 30 s) — split where unseen for 5 minutes.
        var flights = new List<List<Tp>>();
        foreach (var raw in tracks)
        {
            var cur = new List<double[]>();
            void Flush()
            {
                if (cur.Count >= 12) flights.Add(Build(cur));
                cur = new List<double[]>();
            }
            foreach (var q in raw)
            {
                if (cur.Count > 0 && q[0] - cur[^1][0] > 300) Flush();
                cur.Add(q);
            }
            Flush();
        }
        List<Tp> Build(List<double[]> pts)
        {
            var res = new List<Tp>();
            var xy = pts.Select(q => apt.Map.ToXY(q[1], q[2])).ToList();
            var alt = new double[pts.Count];
            for (var i = 0; i < pts.Count; i++) alt[i] = pts[i][3] > -9000 ? pts[i][3] : i > 0 ? alt[i - 1] : double.NaN;
            for (var i = 0; i < pts.Count; i++)
            {
                var a = Math.Max(0, i - 1); var b = Math.Min(pts.Count - 1, i + 1);
                var dt = pts[b][0] - pts[a][0];
                var gs = dt > 1 ? (xy[b] - xy[a]).Length / dt / 0.514444 : double.NaN;
                var j = i; while (j > 0 && pts[i][0] - pts[j][0] < 30) j--;
                var dtv = pts[i][0] - pts[j][0];
                var vs = dtv >= 20 && !double.IsNaN(alt[i]) && !double.IsNaN(alt[j]) ? (alt[i] - alt[j]) / dtv * 60 : double.NaN;
                res.Add(new Tp(pts[i][0], xy[i], alt[i], pts[i][4], gs, vs));
            }
            return res;
        }
        if (flights.Count == 0) return;
        // Every published fix of the airport's procedures (to tell a procedure's turn from a vector).
        var fixes = apt.Data.Departures.Concat(apt.Data.Arrivals)
            .SelectMany(pr => pr.Legs.Concat(pr.RunwayTransitions.SelectMany(t => t.Legs)).Concat(pr.EnrouteTransitions.SelectMany(t => t.Legs)))
            .Concat(apt.Data.Approaches.SelectMany(a => a.FinalLegs.Concat(a.Transitions.SelectMany(t => t.Legs))))
            .Where(l => Math.Abs(l.Lat) > 0.0001 || Math.Abs(l.Lon) > 0.0001)
            .Select(l => apt.Map.ToXY(l.Lat, l.Lon)).Where(q => q.Length < 60 * nm).Distinct().ToList();
        // Who's where, every 10 s.
        var byTime = new Dictionary<long, List<(int id, Tp p)>>();
        for (var id = 0; id < flights.Count; id++)
            foreach (var p in flights[id])
            {
                var k = (long)Math.Round(p.T / 10);
                if (!byTime.TryGetValue(k, out var l)) byTime[k] = l = new();
                l.Add((id, p));
            }
        // Arrival (ends low on a runway's final) or departure (starts low off a runway's far end), and that runway.
        var kind = new string[flights.Count]; var rwyOf = new RunwayEnd?[flights.Count];
        for (var id = 0; id < flights.Count; id++)
        {
            var fl = flights[id];
            var last = fl[^1];
            // A departure's first point in the air (its track often starts at the gate or on the taxiway).
            var fa = fl.FindIndex(q => !double.IsNaN(q.Alt) && q.Alt - elev > 300);
            if (fa > 0) { fl = fl.Skip(fa).ToList(); flights[id] = fl; if (fl.Count < 8) { kind[id] = "other"; continue; } }
            var first = fl[0];
            var arr = apt.Ends.Where(e => (last.P - e.Threshold).Length < 3 * nm && last.Alt - e.ElevationFt < 1500 && Math.Abs(Geo2.Diff(e.Heading, last.Trk)) < 35)
                .OrderBy(e => (last.P - e.Threshold).Length).FirstOrDefault();
            // Departures: first seen low near the airport and climbing (ADS-B often first shows them a few miles out, already
            // turning): the runway end lined up with the first track, else the nearest far end.
            var climbing = fl.Count > 6 && !double.IsNaN(fl[6].Alt) && fl[6].Alt > first.Alt + 600;
            RunwayEnd? dep = null;
            if (climbing && first.Alt - elev < 4000 && first.P.Length < 8 * nm)
                dep = apt.Ends.Where(e => (first.P - e.FarEnd).Length < 6 * nm && Math.Abs(Geo2.Diff(e.Heading, first.Trk)) < 35).OrderBy(e => (first.P - e.FarEnd).Length).FirstOrDefault()
                      ?? apt.Ends.OrderBy(e => (first.P - e.FarEnd).Length).First();
            if (arr is not null && fl[0].Alt - elev > 3000) { kind[id] = "arrival"; rwyOf[id] = arr; }
            else if (dep is not null) { kind[id] = "departure"; rwyOf[id] = dep; }
            else kind[id] = "other";
        }
        var held = heldBack ? 1.0 : 0.0;
        double[] Situation(int id, Tp p)
        {
            var r = rwyOf[id]!;
            var dist = p.P.Length / nm;
            var agl = p.Alt - elev;
            var along = r.Along(p.P) / nm; var off = Math.Abs(r.Offset(p.P)) / nm;
            var rel = Geo2.Diff(r.Heading, p.Trk) * Math.PI / 180;
            int below = 0, above = 0, cross = 0, arrivals30 = 0;
            double dzBelow = 9999, dzAbove = 9999, ahead = 99;
            if (byTime.TryGetValue((long)Math.Round(p.T / 10), out var now))
                foreach (var (oid, o) in now)
                {
                    if (oid == id || double.IsNaN(o.Alt) || o.Alt - elev < 200) continue;   // not traffic on the ground
                    var d = (o.P - p.P).Length / nm; var dz = o.Alt - p.Alt;
                    if (kind[oid] == "arrival" && o.P.Length / nm < 30) arrivals30++;
                    if (d < 5 && dz < 0 && dz > -3000) { below++; dzBelow = Math.Min(dzBelow, -dz); }
                    if (d < 5 && dz > 0 && dz < 3000) { above++; dzAbove = Math.Min(dzAbove, dz); }
                    if (d < 8 && Math.Abs(dz) < 2000 && Math.Abs(Geo2.Diff(o.Trk, p.Trk)) > 45) cross++;
                    if (d < 15 && Math.Abs(Geo2.Diff(o.Trk, p.Trk)) < 60 && Math.Abs(Geo2.Diff(p.Trk, (o.P - p.P).Bearing)) < 30) ahead = Math.Min(ahead, d);
                }
            return new[] { dist, agl, p.Gs, p.Vs, along, off, Math.Sin(rel), Math.Cos(rel), below, above, dzBelow, dzAbove, cross, ahead, arrivals30, kind[id] == "arrival" ? 1 : 0 };
        }
        void Row(TechKind k, int label, int id, Tp p, double x1, double x2)
        {
            var s = Situation(id, p);
            w.Write((float)k); w.Write((float)label); w.Write((float)held);
            foreach (var v in s) w.Write((float)(double.IsNaN(v) ? -9999 : v));
            w.Write((float)x1); w.Write((float)x2);
            stats.Add(k, label, s, x1, x2, elev);
        }
        for (var id = 0; id < flights.Count; id++)
        {
            if (kind[id] == "other") continue;
            var fl = flights[id];
            stats.Flights(kind[id]);
            var isArr = kind[id] == "arrival";
            var eventAt = new List<double>();
            // Heights held: a descent (arrival) or climb (departure) of 800 ft or more in the minute before, then the
            // height kept within 100 ft for 45 s or more.
            for (var i = 6; i < fl.Count; i++)
            {
                var p = fl[i];
                if (double.IsNaN(p.Alt)) continue;
                var k0 = i; while (k0 > 0 && p.T - fl[k0 - 1].T <= 60) k0--;
                if (double.IsNaN(fl[k0].Alt) || p.T - fl[k0].T < 40) continue;
                var change = p.Alt - fl[k0].Alt;
                if (isArr ? change > -800 : change < 800) continue;
                var j = i; while (j + 1 < fl.Count && !double.IsNaN(fl[j + 1].Alt) && Math.Abs(fl[j + 1].Alt - p.Alt) <= 100) j++;
                var heldS = fl[j].T - p.T;
                var agl = p.Alt - elev;
                if (heldS < 45) continue;
                if (isArr && (agl < 2000 || (rwyOf[id]!.Along(p.P) > -4 * Geo2.MPerNm && Math.Abs(rwyOf[id]!.Offset(p.P)) < 0.5 * Geo2.MPerNm))) continue;   // not the final itself
                if (!isArr && agl > 17500) continue;
                // Level on the final's line before the glideslope (the approach's intercept altitude) is the procedure,
                // told apart from a controller stopping the descent elsewhere.
                var r0 = rwyOf[id]!;
                var onFinal = isArr && Math.Abs(r0.Offset(p.P)) < 1 * Geo2.MPerNm && r0.Along(p.P) is > -20 * 1852 and < -2 * 1852 && Math.Abs(Geo2.Diff(r0.Heading, p.Trk)) < 20;
                Row(!isArr ? TechKind.ClimbStop : onFinal ? TechKind.InterceptLevel : TechKind.DescentStop, 1, id, p, heldS, agl);
                eventAt.Add(p.T);
                i = j;
            }
            // Speed taken off (arrivals): estimated indicated speed down 20 kt within 60 s.
            if (isArr)
                for (var i = 0; i < fl.Count; i++)
                {
                    var p = fl[i];
                    if (double.IsNaN(p.Gs)) continue;
                    var j = i; while (j + 1 < fl.Count && fl[j + 1].T - p.T <= 60) j++;
                    if (j == i || double.IsNaN(fl[j].Gs)) continue;
                    double Ias(Tp q) => q.Gs / (1 + 0.02 * Math.Max(0, q.Alt) / 1000);
                    var cut = Ias(p) - Ias(fl[j]);
                    if (cut < 20 || p.Alt - elev < 1500) continue;
                    Row(TechKind.SpeedCut, 1, id, p, cut, Ias(p));
                    eventAt.Add(p.T);
                    i = j;
                }
            // Turns: 20° or more within 40 s, then steady (within 5°) 30 s.
            for (var i = 0; i < fl.Count; i++)
            {
                var p = fl[i];
                var j = i; while (j + 1 < fl.Count && fl[j + 1].T - p.T <= 40) j++;
                var turn = Geo2.Diff(p.Trk, fl[j].Trk);
                if (Math.Abs(turn) < 20 || p.Alt - elev < 1000) continue;
                var k2 = j; while (k2 + 1 < fl.Count && Math.Abs(Geo2.Diff(fl[j].Trk, fl[k2 + 1].Trk)) < 5) k2++;
                if (fl[k2].T - fl[j].T < 30) continue;
                var rel = Geo2.Diff(rwyOf[id]!.Heading, fl[j].Trk);
                // A turn at a published fix (a SID, STAR or approach leg) is the procedure; elsewhere it's a vector —
                // except onto the final itself (where the track ends lined up with the runway, the join).
                var atFix = fixes.Any(fx => (fx - p.P).Length < 1.5 * Geo2.MPerNm || (fx - fl[j].P).Length < 1.5 * Geo2.MPerNm);
                Row(atFix ? TechKind.ProcedureTurn : TechKind.Turn, 1, id, p, turn, rel);
                eventAt.Add(p.T);
                i = k2;
            }
            // Nothing done: every minute, away from any instruction (30 s either side).
            for (var i = 0; i < fl.Count; i += 6)
            {
                var p = fl[i];
                if (p.Alt - elev < (isArr ? 2000 : 1000) || eventAt.Any(t => Math.Abs(t - p.T) < 30)) continue;
                Row(isArr ? TechKind.DescentStop : TechKind.ClimbStop, 0, id, p, 0, p.Alt - elev);
                if (isArr) Row(TechKind.SpeedCut, 0, id, p, 0, 0);
                Row(TechKind.Turn, 0, id, p, 0, 0);
            }
        }
    }

    /// <summary>What the miner found, summed up for the log.</summary>
    public sealed class Stats
    {
        public long Rows;
        private int _arr, _dep;
        private readonly Dictionary<TechKind, List<(double[] s, double x1, double x2, double elev)>> _ev = new();
        private readonly Dictionary<TechKind, (int n, int below, int above, int cross, double ahead)> _none = new();
        public void Flights(string kind) { if (kind == "arrival") _arr++; else _dep++; }
        public void Add(TechKind k, int label, double[] s, double x1, double x2, double elev)
        {
            Rows++;
            if (label == 1)
            {
                if (!_ev.TryGetValue(k, out var l)) _ev[k] = l = new();
                if (l.Count < 400_000) l.Add((s, x1, x2, elev));
            }
            else
            {
                var c = _none.GetValueOrDefault(k);
                _none[k] = (c.n + 1, c.below + (s[8] > 0 ? 1 : 0), c.above + (s[9] > 0 ? 1 : 0), c.cross + (s[12] > 0 ? 1 : 0), c.ahead + (s[13] < 99 ? 1 : 0));
            }
        }

        private static double Med(IEnumerable<double> v) { var a = v.Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList(); return a.Count == 0 ? double.NaN : a[a.Count / 2]; }
        private static string Pct(double part, double all) => all <= 0 ? "–" : $"{100 * part / all:0}%";

        public IEnumerable<string> Report()
        {
            yield return $"{_arr:N0} real arrivals and {_dep:N0} departures read at the hubs; {Rows:N0} moments written for the learning";
            foreach (var (k, l) in _ev.OrderBy(x => x.Key))
            {
                var none = _none.GetValueOrDefault(k switch { TechKind.InterceptLevel => TechKind.DescentStop, TechKind.ProcedureTurn => TechKind.Turn, _ => k });
                var flights = k == TechKind.ClimbStop ? _dep : k is TechKind.Turn or TechKind.ProcedureTurn ? _arr + _dep : _arr;
                var sb = new StringBuilder();
                sb.Append(k switch
                {
                    TechKind.DescentStop => "Descents stopped",
                    TechKind.ClimbStop => "Climbs stopped",
                    TechKind.SpeedCut => "Speed taken off",
                    TechKind.InterceptLevel => "Level on the final's line before the glideslope (procedure)",
                    TechKind.ProcedureTurn => "Turns at published fixes (procedure)",
                    _ => "Vectors (turns away from any published fix)",
                });
                sb.Append($": {l.Count:N0} ({(double)l.Count / Math.Max(1, flights):0.0} a flight) — median {Med(l.Select(e => e.s[0])):0} nm out at {Med(l.Select(e => e.s[1])):N0} ft over the field");
                if (k is TechKind.DescentStop or TechKind.ClimbStop or TechKind.InterceptLevel)
                {
                    var levels = l.GroupBy(e => (int)(Math.Round((e.x2 + e.elev) / 1000) * 1000)).OrderByDescending(g => g.Count()).Take(6)
                        .Select(g => $"{g.Key:N0} ft {Pct(g.Count(), l.Count)}");
                    sb.Append($", held {Med(l.Select(e => e.x1)):0} s; heights held (above sea level): {string.Join(", ", levels)}");
                }
                if (k == TechKind.SpeedCut) sb.Append($", {Med(l.Select(e => e.x1)):0} kt off from {Med(l.Select(e => e.x2)):0}");
                if (k is TechKind.Turn or TechKind.ProcedureTurn) sb.Append($", {Med(l.Select(e => Math.Abs(e.x1))):0}° turns");
                // Why: the traffic around at those moments, against every minute when nothing was done.
                sb.Append($"; with traffic within 5 nm and 3,000 ft below {Pct(l.Count(e => e.s[8] > 0), l.Count)} (when nothing was done {Pct(none.below, none.n)})");
                sb.Append($", above {Pct(l.Count(e => e.s[9] > 0), l.Count)} ({Pct(none.above, none.n)})");
                sb.Append($", crossing within 8 nm {Pct(l.Count(e => e.s[12] > 0), l.Count)} ({Pct(none.cross, none.n)})");
                sb.Append($", another going its way within 15 nm ahead {Pct(l.Count(e => e.s[13] < 99), l.Count)} ({Pct(none.ahead, none.n)})");
                yield return sb.ToString();
            }
        }
    }
}
