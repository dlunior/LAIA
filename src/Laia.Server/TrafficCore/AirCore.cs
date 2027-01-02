namespace Laia.Server.TrafficCore;

/// <summary>
/// The air core's planner (step 2, agreed 29 Dec — design doc "LAIA air core — what it reads and how it reacts"): ways in
/// made from the real bands alone.
/// <list type="bullet">
/// <item><b>The median route</b>: from where the aircraft is, it follows the way real aircraft went through each spot of the
/// band (their mean direction there), kept to the busiest part of the lane, turning no faster than an airliner does, until
/// it's lined up on the final — the line most real traffic flew, not any one real flight's track (user, 28 Nov: no copied
/// routes). Altitude and speed: the real median at each spot.</item>
/// <item><b>The other real ways</b> for spacing (the final controller's tools, user 29 Dec): an earlier turn in where real
/// traffic turned in earlier (5 or more aircraft), or a longer downwind as far as real traffic went before turning in.</item>
/// <item><b>The gate</b>: every point of a way inside the band, going the way real traffic went there; a way that leaves it is
/// never given.</item>
/// </list>
/// Pure logic on a band; TrafficWorld turns a way into a path.
/// </summary>
public static class AirCore
{
    /// <summary>A way through the band: its points (the airport's frame), the real median altitude and ground speed at each,
    /// its length (nm), the fewest real aircraft at any of its spots, and how it was made.</summary>
    public sealed record Way(List<V2> Pts, List<double> Alt, List<double> Gs, double LengthNm, int MinAircraft, string How, int Join = 0)
    {
        /// <summary>Seconds to fly it at the real median ground speeds.</summary>
        public double Seconds
        {
            get
            {
                double t = 0;
                for (var i = 1; i < Pts.Count; i++)
                {
                    var gs = Math.Max(100, double.IsNaN(Gs[i]) ? 200 : Gs[i]);
                    t += (Pts[i] - Pts[i - 1]).Length / Geo2.MPerNm / gs * 3600;
                }
                return t;
            }
        }
    }

    /// <summary>Why the last <see cref="Median"/> on this thread gave up (for the log).</summary>
    [ThreadStatic] public static string? LastWhy;

    /// <summary>The most an airliner turns in one step of the way (degrees per nm flown): about a standard-rate turn at 250 kt.</summary>
    private const double MaxTurnPerNm = 45;

    /// <summary>
    /// The median real way from a point and direction to the runway: steps of 0.25–1 nm (shorter near the field), each going
    /// the real aircraft's mean direction at that spot, nudged toward the busier side of the lane, turning at most
    /// <see cref="MaxTurnPerNm"/>. Once within 0.5 nm of the final's centreline, going within 30° of the runway and less than
    /// 15 nm out, it flies the final straight to the threshold. Null when it leaves the band (outside for more than 1.5 nm in a
    /// row), turns more than 540° in all (a loop), or doesn't get there within 400 nm. A start outside the band first flies
    /// toward the threshold until it meets the band going that way (logged in How).
    /// </summary>
    public static Way? Median(RealBands.Band b, RunwayEnd rwy, V2 start, double startDir, double windKt = double.NaN, int skipSteps = 0, double forceDir = double.NaN, double forceNm = 0)
    {
        // The usual real flight's own way first (the route library, 31 Dec); the search only where the library has none to join.
        if (double.IsNaN(forceDir) && FromLibrary(b, rwy, start, startDir, windKt, 1) is { Count: > 0 } lib) return lib[0];
        if (double.IsNaN(forceDir)) return Search(b, rwy, start, startDir, windKt);
        // A branch (an earlier turn in, a longer downwind): flown that way first, then the search from there.
        {
            var p1 = start; var pts1 = new List<V2> { start }; var a1 = new List<double> { double.NaN }; var g1 = new List<double> { double.NaN };
            for (double run = 0; run < forceNm; run += 0.5)
            {
                p1 += V2.FromBearing(forceDir) * (0.5 * Geo2.MPerNm);
                var at1 = RealBands.Look(b, p1, forceDir, windKt);
                if (!at1.Inside) { LastWhy = "the branch left the band"; return null; }
                pts1.Add(p1); a1.Add(at1.AltMed); g1.Add(at1.GsMed);
            }
            var rest = Search(b, rwy, p1, forceDir, windKt);
            if (rest is null) return null;
            double l1 = forceNm;
            return new Way(pts1.Concat(rest.Pts.Skip(1)).ToList(), a1.Concat(rest.Alt.Skip(1)).ToList(), g1.Concat(rest.Gs.Skip(1)).ToList(), l1 + rest.LengthNm, rest.MinAircraft, rest.How, 1);
        }
    }

    /// <summary>
    /// The median real way by search (29 Dec: the step-by-step way gave up on about half the arrivals — it circled without
    /// reaching the final, or stepped out of the band): from spot to neighbouring spot of the band (each one a real aircraft's
    /// step: 5 or more flew it going that way), never turning more than 60° from one spot to the next, the busier spots
    /// cheaper, toward fewer real miles still to go (each spot's median), until a spot on the final within 12 nm, then straight
    /// down the final. Every point is a spot of the band, so the way never leaves it. Null when no way is found.
    /// </summary>
    public static Way? Search(RealBands.Band b, RunwayEnd rwy, V2 start, double startDir, double windKt = double.NaN)
    {
        LastWhy = null;
        var nm = Geo2.MPerNm;
        // Where it meets the band: its own spot, else the nearest join within 25 nm.
        var lead = new List<V2> { start };
        // Beyond the band's reach (it's built out to 200 nm): straight toward the field to 190 nm first.
        var rS = (start - rwy.Threshold).Length / nm;
        if (rS > 190) { start = rwy.Threshold + (start - rwy.Threshold) * (190 / rS); startDir = (rwy.Threshold - start).Bearing; lead.Add(start); }
        var first = RealBands.Look(b, start, startDir, windKt);
        static (int, int, double) Key(RealBands.At a) => ((int)Math.Round(a.Centre.X / 100), (int)Math.Round(a.Centre.Y / 100), Math.Round(double.IsNaN(a.Hdg) ? 0 : a.Hdg / 30));
        double H(RealBands.At a) => double.IsNaN(a.AlongNm) ? (a.Centre - rwy.Threshold).Length / nm : a.AlongNm;
        bool Goal(RealBands.At a, double dir) => (a.Centre - rwy.Threshold).Length / nm < 12 && rwy.Along(a.Centre) < 0
            && Math.Abs(rwy.Offset(a.Centre)) < 0.6 * nm && Math.Abs(Geo2.Diff(dir, rwy.Heading)) < 30;
        Dictionary<(int, int, double), (RealBands.At at, (int, int, double)? prev, double g)> came = new();
        var expanded = 0;
        (int, int, double)? Run(IEnumerable<(RealBands.At at, double dir, double g)> seeds)
        {
            came = new(); expanded = 0;
            var open = new PriorityQueue<(RealBands.At at, double dir, double g), double>();
            foreach (var sd in seeds)
            {
                var sk = Key(sd.at);
                if (came.TryGetValue(sk, out var h0) && h0.g <= sd.g) continue;
                came[sk] = (sd.at, null, sd.g);
                open.Enqueue(sd, sd.g + H(sd.at));
            }
            while (open.Count > 0 && expanded < 30000)
            {
                var (cur, dir, g) = open.Dequeue();
                var ck = Key(cur);
                if (came.TryGetValue(ck, out var rec) && rec.g < g - 1e-6) continue;
                expanded++;
                if (Goal(cur, dir)) return ck;
                var r = (cur.Centre - rwy.Threshold).Length / nm;
                var step = (r < 10 ? 0.5 : r < 30 ? 1 : r < 80 ? 2 : 4) * nm;
                foreach (var off in new[] { 0, -20, 20, -45, 45, -60, 60 })
                {
                    var d2 = Geo2.Norm(dir + off);
                    var nx = RealBands.Look(b, cur.Centre + V2.FromBearing(d2) * step, d2, windKt);
                    if (!nx.Inside) continue;
                    var nd = double.IsNaN(nx.Hdg) ? d2 : nx.Hdg;
                    // Real aircraft there were going about the way it would be going (not across or against it).
                    if (Math.Abs(Geo2.Diff(d2, nd)) > 60) continue;
                    var len = (nx.Centre - cur.Centre).Length / nm;
                    if (len < 0.1) continue;
                    // Inside too going the way the line between the spots runs (the gate judges each point by that).
                    if (!RealBands.Look(b, nx.Centre, (nx.Centre - cur.Centre).Bearing, windKt).Inside) continue;
                    // The usual way, not the shortest: a mile where 5 real aircraft went costs nearly three where hundreds did (30 Dec, KDEN 16R
                    // and 17R from the southwest and southeast: a shortcut flown by 5–6 real aircraft won over the way hundreds fly, for
                    // being shorter — up to 10 nm off it).
                    var ng = g + len * (1 + Math.Max(0, Math.Log10(300.0 / Math.Max(1, nx.Aircraft)))) + Math.Abs(off) / 60.0 * 0.3;
                    var nk = Key(nx);
                    if (came.TryGetValue(nk, out var have) && have.g <= ng) continue;
                    came[nk] = (nx, ck, ng);
                    open.Enqueue((nx, nd, ng), ng + H(nx));
                }
            }
            return null;
        }
        (int, int, double)? goal = null; var tried = 0;
        if (first.Inside) { goal = Run(new[] { (first, double.IsNaN(first.Hdg) ? startDir : first.Hdg, 0.0) }); tried = expanded; }
        // Outside the band — or its own spot leads nowhere (a stub of the band that real traffic left by another way): where
        // to join it, from every spot within 60 nm real traffic flew going about the way it would fly there, the miles to it
        // counted double (flown outside the band), the search then choosing the join with the fewest miles in all.
        if (goal is null)
        {
            // Within 60 nm four times: back to the nearest real track, not across the corner (30 Dec, KDEN 16R from the southwest: SWA3511
            // and FFT4766 cut 10–15 nm inside the real way in, 17–60% of their last 40 nm inside the real tracks).
            var outside = (start - rwy.Threshold).Length < 60 * nm ? 4.0 : 2.0;
            var seeds = JoinSeeds(b, rwy, start, windKt).Select(j => (j.at, j.at.Hdg, outside * j.dNm)).ToList();
            if (seeds.Count > 0) goal = Run(seeds); tried += expanded;
        }
        if (goal is null)
        {
            if (FlownWay(b, rwy, lead, startDir) is { } real) return real;
            LastWhy = $"no way through the real band to the final ({tried} spots tried), and no real flight's way near enough to join"; return null;
        }
        var chain = new List<RealBands.At>();
        for (var kk = goal; kk is { } kv; kk = came[kv].prev) chain.Add(came[kv].at);
        chain.Reverse();
        var joined = !first.Inside || Key(chain[0]) != Key(first);
        var pts = new List<V2>(lead); var alt = Enumerable.Repeat(double.NaN, lead.Count).ToList(); var gs = Enumerable.Repeat(double.NaN, lead.Count).ToList();
        var minN = int.MaxValue;
        var smooth = Smooth(b, chain.Select(a => a.Centre).ToList(), windKt);
        foreach (var i in Straight(b, smooth, rwy, windKt)) { var a = chain[i]; pts.Add(smooth[i]); alt.Add(a.AltMed); gs.Add(a.GsMed); minN = Math.Min(minN, a.Aircraft); }
        // Down the final to the threshold.
        var along = rwy.Along(pts[^1]);
        for (var d = -along / nm - 1; d > 0.5; d -= 1)
        {
            var q = rwy.Threshold - rwy.Dir * (d * nm);
            var a = RealBands.Look(b, q, rwy.Heading, windKt);
            pts.Add(q); alt.Add(a.AltMed); gs.Add(a.GsMed);
        }
        pts.Add(rwy.Threshold); alt.Add(rwy.ElevationFt + 50); gs.Add(gs[^1]);
        double lenNm = 0; for (var i = 1; i < pts.Count; i++) lenNm += (pts[i] - pts[i - 1]).Length / nm;
        return new Way(pts, alt, gs, lenNm, minN == int.MaxValue ? 0 : minN, joined || lead.Count > 1 ? "to the real band where real traffic joined it, then the real median way" : "the real median way", lead.Count);
    }

    /// <summary>Beyond 40 nm from the field, the spots a way needs: from each, straight to the furthest (60 nm at most) with the whole line where real traffic
    /// goes that way (flight tests, 1 Jan, KLAX ASA810: spot by spot it turned 360° right in 100 nm, 190 nm out).</summary>
    private static List<int> Straight(RealBands.Band b, List<V2> p, RunwayEnd rwy, double windKt)
    {
        var nm = Geo2.MPerNm; var res = new List<int>(); var i = 0;
        while (i < p.Count)
        {
            res.Add(i);
            var next = i + 1;
            if ((p[i] - rwy.Threshold).Length > 40 * nm)
                for (var j = Math.Min(p.Count - 1, i + 30); j > i + 1; j--)
                {
                    var v = p[j] - p[i]; var L = v.Length / nm;
                    if (L > 60 || L < 1 || (p[j] - rwy.Threshold).Length < 40 * nm) continue;
                    var n = (int)Math.Ceiling(L / 3); var ok = true;
                    for (var k = 1; k <= n && ok; k++) ok = RealBands.Look(b, p[i] + v * ((double)k / n), v.Bearing, windKt).Inside;
                    if (ok) { next = j; break; }
                }
            i = next;
        }
        return res;
    }

    public const string FlownHow = "a real flight's own way in";

    /// <summary>
    /// Ways in from the route library (agreed 31 Dec: fly routes real flights flew, change as often as the flow needs but only where
    /// real flights split): the real flights that came by here going this way — or, from outside them all, those that can be
    /// joined with the fewest miles off their tracks — the usual one first (the middle length, counting how many flew each),
    /// then one for each other length, the nearest first: an earlier turn in, a longer downwind, another transition. Heights
    /// and speeds are the real middle ones at each point.
    /// </summary>
    public static List<Way> FromLibrary(RealBands.Band b, RunwayEnd rwy, V2 start, double startDir, double windKt, int max)
    {
        var res = new List<Way>();
        var lib = b.Lib();
        if (lib.Count == 0) return res;
        var nm = Geo2.MPerNm;
        var r0 = (start - rwy.Threshold).Length / nm;
        if (r0 < 3) return res;
        var on = r0 < 12 ? 0.5 : r0 < 40 ? 1.2 : 3.0;      // on a real flight's track
        var reach = r0 > 120 ? 120 : r0 > 40 ? 50 : 20;    // how far to one, from outside them
        var hits = new List<(RealBands.LibTrack t, int i, double d, double len)>();
        for (var pass = 0; pass < 2 && hits.Count == 0; pass++)
        {
            foreach (var t in lib)
            {
                // Only one that came in to this end of the runway (31 Dec flight test, KDEN 17R: a real flight that landed the other way was
                // among them; SWA1491, UAL338 and SWA541 flew 35L's final and went around).
                var wrong = false;
                for (var i = t.P.Count - 1; i >= 0 && t.Go[i] < 5; i--)
                    if (t.Go[i] > 1.5 && (rwy.Along(t.P[i].p) > 0 || (t.Go[i] < 3 && i + 1 < t.P.Count && Math.Abs(Geo2.Diff((t.P[i + 1].p - t.P[i].p).Bearing, rwy.Heading)) > 60))) { wrong = true; break; }
                if (wrong) continue;
                var bi = -1; var bd = double.MaxValue; var bc = double.MaxValue;
                for (var i = 0; i < t.P.Count - 3; i++)
                {
                    var v = t.P[i].p - start; var d = v.Length / nm;
                    if (d > (pass == 0 ? on : reach) || t.Go[i] < 4 || t.Go[i] > r0 * 1.5 + 40) continue;
                    var dir = (t.P[i + 1].p - t.P[i].p).Bearing;
                    if (pass == 0) { if (Math.Abs(Geo2.Diff(dir, startDir)) > 35) continue; }
                    else
                    {
                        if (d >= 2 && (Math.Abs(Geo2.Diff(dir, v.Bearing)) > 60 || (r0 < 100 && Math.Abs(Geo2.Diff(startDir, v.Bearing)) > 100))) continue;
                        if (d < 2 && Math.Abs(Geo2.Diff(dir, startDir)) > 60) continue;
                    }
                    var c = d * 4 + (pass == 0 ? 0 : t.Go[i] * 0.25);
                    if (c < bc) { bc = c; bd = d; bi = i; }
                }
                if (bi >= 0) hits.Add((t, bi, bd, bd + t.Go[bi]));
            }
            if (pass == 1 && hits.Count > 0)
            {
                // Only those about as near as the nearest.
                var dm = hits.Min(h => h.d);
                hits = hits.Where(h => h.d <= dm + Math.Max(2, dm * 0.2)).ToList();
            }
        }
        if (hits.Count == 0) return res;
        // The usual length, counting how many flew each.
        var byLen = hits.OrderBy(h => h.len).ToList();
        var half = byLen.Sum(h => h.t.N) / 2; double cum = 0; var usual = byLen[^1].len;
        foreach (var h in byLen) { cum += h.t.N; if (cum >= half) { usual = h.len; break; } }
        var total = byLen.Sum(h => h.t.N);
        Way? Make((RealBands.LibTrack t, int i, double d, double len) h, string how)
        {
            // Onto its track at a shallow angle: the first point three times as far along as it is to the side.
            var k = h.i;
            while (k < h.t.P.Count - 4 && h.t.Go[h.i] - h.t.Go[k] < Math.Min(8, Math.Max(0.5, h.d * 3))) k++;
            var pts = new List<V2> { start }; var alt = new List<double> { double.NaN }; var gs = new List<double> { double.NaN };
            for (; k < h.t.P.Count; k++)
            {
                var q = h.t.P[k];
                if (rwy.Along(q.p) > -0.5 * nm && (q.p - rwy.Threshold).Length < 3 * nm) break;
                if ((q.p - pts[^1]).Length < 0.2 * nm) continue;
                var at = RealBands.Look(b, q.p, (q.p - pts[^1]).Bearing, windKt);
                pts.Add(q.p); alt.Add(at.Inside && !double.IsNaN(at.AltMed) ? at.AltMed : q.alt); gs.Add(at.Inside && !double.IsNaN(at.GsMed) ? at.GsMed : q.gs);
            }
            if (pts.Count < 4 || Math.Abs(rwy.Offset(pts[^1])) > 0.8 * nm || LoopGuard.Turning(pts, startDir) >= LoopGuard.Circle) return null;
            // Along the last miles on the runway's own centreline.
            for (var j = pts.Count - 1; j > 1 && (pts[j] - rwy.Threshold).Length < 6 * nm && Math.Abs(rwy.Offset(pts[j])) < 0.3 * nm; j--) pts[j] = rwy.Threshold + rwy.Dir * rwy.Along(pts[j]);
            pts.Add(rwy.Threshold); alt.Add(rwy.ElevationFt + 50); gs.Add(gs[^1]);
            double len = 0; for (var j = 1; j < pts.Count; j++) len += (pts[j] - pts[j - 1]).Length / nm;
            var share = byLen.Where(x => Math.Abs(x.len - h.len) < 1.5).Sum(x => x.t.N);
            return new Way(pts, alt, gs, len, Math.Max(1, (int)Math.Round(share)), how, 1);
        }
        foreach (var h in hits.OrderBy(h => Math.Abs(h.len - usual) + h.d * 3).Take(25)) if (Make(h, FlownHow) is { } w) { res.Add(w); break; }
        if (res.Count == 0 || max <= 1) return res;
        var had = new HashSet<int> { 0 };
        foreach (var h in hits.OrderBy(h => Math.Abs(h.len - usual)).ThenBy(h => h.d))
        {
            if (res.Count >= max) break;
            var bin = (int)Math.Round((h.len - usual) / 1.5);
            if (Math.Abs(h.len - usual) < 1 || h.len > usual + 25 || had.Contains(bin)) continue;
            if (Make(h, h.len < usual ? $"an earlier turn in real flights flew, {usual - h.len:0} nm shorter" : $"the downwind or way in {h.len - usual:0} nm longer, as real flights flew") is { } w) { had.Add(bin); res.Add(w); }
        }
        return res;
    }

    /// <summary>
    /// A real flight's own way in, when no way through the spots is found (user, 30 Dec: no old rules where there's ADS-B data): of
    /// the airport's typical real flights to this runway, the one and the point on it with the fewest miles in all — to the point
    /// (counted double), then as it flew — that can be joined turning no more than 75°.
    /// </summary>
    private static Way? FlownWay(RealBands.Band b, RunwayEnd rwy, List<V2> lead, double startDir)
    {
        var nm = Geo2.MPerNm; var start = lead[^1];
        var r0 = (start - rwy.Threshold).Length / nm; var reach = r0 > 120 ? 120 : r0 > 40 ? 60 : 25;
        List<(V2 p, double alt, double gs)>? best = null; var bi = 0; var bs = double.MaxValue;
        foreach (var raw in b.Flown)
        {
            var t = RealBands.Unpack(raw);
            var go = 0.0;
            for (var i = t.Count - 2; i >= 1; i--)
            {
                go += (t[i + 1].p - t[i].p).Length / nm;
                var d = (t[i].p - start).Length / nm;
                var cost = (r0 < 60 ? 4 : 2) * d + go;
                if (d > reach || go < 6 || go > r0 * 1.5 + 40 || cost >= bs) continue;
                var dir = (t[i + 1].p - t[i].p).Bearing;
                if (Math.Abs(Geo2.Diff(dir, d < 2 ? startDir : (t[i].p - start).Bearing)) > 75) continue;
                if (d >= 2 && r0 < 100 && Math.Abs(Geo2.Diff(startDir, (t[i].p - start).Bearing)) > 120) continue;   // not straight back
                bs = cost; best = t; bi = i;
            }
        }
        if (best is null) return null;
        var pts = new List<V2>(lead); var alt = Enumerable.Repeat(double.NaN, lead.Count).ToList(); var gs = Enumerable.Repeat(double.NaN, lead.Count).ToList();
        foreach (var q in best.Skip(bi))
        {
            if (rwy.Along(q.p) > -0.5 * nm && (q.p - rwy.Threshold).Length < 2 * nm) break;
            if ((q.p - pts[^1]).Length < 0.2 * nm) continue;
            pts.Add(q.p); alt.Add(q.alt); gs.Add(q.gs);
        }
        if (pts.Count < lead.Count + 2) return null;
        pts.Add(rwy.Threshold); alt.Add(rwy.ElevationFt + 50); gs.Add(gs[^1]);
        double len = 0; for (var i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length / nm;
        return new Way(pts, alt, gs, len, 1, FlownHow, lead.Count);
    }

    /// <summary>
    /// Longer ways in that real flights flew from about here: joined within 12 nm turning no more than 90°, one for each 3 nm of
    /// length, shortest first (for an aircraft with more time to lose than speed and a longer downwind find).
    /// </summary>
    public static List<Way> FlownOptions(RealBands.Band b, RunwayEnd rwy, V2 start, double startDir)
    {
        var nm = Geo2.MPerNm; var byLen = new SortedDictionary<int, Way>();
        foreach (var (raw, around) in b.Flown.Select(x => (x, false)).Concat(b.GoArounds.Select(x => (x, true))))
        {
            var t = RealBands.Unpack(raw);
            // A go-around's track starts at its lowest: only from where it had climbed away (30 Dec, KATL EDV5039: joined at 1,000 ft
            // above the field, 35 nm to fly).
            var i0 = around ? t.FindIndex(q => q.alt > rwy.ElevationFt + 2500) : 1;
            if (i0 < 1) continue;
            for (var i = i0; i < t.Count - 6; i++)
            {
                var d = (t[i].p - start).Length / nm;
                if (d > 12) continue;
                var dir = (t[i + 1].p - t[i].p).Bearing; var to = d < 1 ? startDir : (t[i].p - start).Bearing;
                if (Math.Abs(Geo2.Diff(startDir, to)) > 90 || Math.Abs(Geo2.Diff(to, dir)) > 60 || d is >= 1 and < 2) continue;
                var pts = new List<V2> { start }; var alt = new List<double> { double.NaN }; var gs = new List<double> { t[i].gs };
                foreach (var q in t.Skip(i)) { if ((q.p - pts[^1]).Length < 0.2 * nm) continue; pts.Add(q.p); alt.Add(q.alt); gs.Add(q.gs); }
                while (pts.Count > 3 && rwy.Along(pts[^1]) > -0.5 * nm) { pts.RemoveAt(pts.Count - 1); alt.RemoveAt(alt.Count - 1); gs.RemoveAt(gs.Count - 1); }
                if (pts.Count < 6 || Math.Abs(rwy.Offset(pts[^1])) > 0.8 * nm) break;
                pts.Add(rwy.Threshold); alt.Add(rwy.ElevationFt + 50); gs.Add(gs[^1]);
                double len = 0; for (var k = 1; k < pts.Count; k++) len += (pts[k] - pts[k - 1]).Length / nm;
                byLen.TryAdd((int)(len / 3), new Way(pts, alt, gs, len, 1, "a real flight's longer way in", 1));
                break;
            }
        }
        return byLen.Values.ToList();
    }

    public const string FlownOutHow = "a real departure's own way out";
    /// <summary>The same for a departure: the real one off this runway that left nearest the way to its destination.</summary>
    private static Way? FlownOut(RealBands.Band b, RunwayEnd rwy, double destBearing)
    {
        var nm = Geo2.MPerNm;
        var most = MostTurn(b);
        var t = b.Flown.Select(RealBands.Unpack).Where(x => x.Count > 5 && Turned(x.Select(q => q.p)) <= most).OrderBy(x => Math.Round(Math.Abs(Geo2.Diff(x[^1].p.Bearing, destBearing)) / 10)).ThenByDescending(x => x[^1].p.Length).FirstOrDefault();
        if (t is null) return null;
        var pts = new List<V2> { rwy.FarEnd }; var alt = new List<double> { rwy.ElevationFt }; var gs = new List<double> { double.NaN };
        foreach (var q in t)
        {
            if (rwy.Along(q.p) < rwy.LengthM + 0.5 * nm && q.p.Length < 6 * nm && pts.Count == 1) continue;   // still on or beside the runway
            if ((q.p - pts[^1]).Length < 0.3 * nm) continue;
            pts.Add(q.p); alt.Add(q.alt); gs.Add(q.gs);
            if ((q.p - rwy.Threshold).Length > 60 * nm) break;
        }
        if (pts.Count < 4) return null;
        double len = 0; for (var i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length / nm;
        return new Way(pts, alt, gs, len, 1, FlownOutHow, pts.Count);
    }

    /// <summary>
    /// The spot-to-spot way with its zig-zag taken out (30 Dec: ways through neighbouring spots' centres turned 400–900° in their
    /// first 25 nm; the aircraft flew wide of the corners and no landing time held): each point moved toward the middle of
    /// its neighbours, a few times over, only where it stays inside the band; the ends stay put.
    /// </summary>
    private static List<V2> Smooth(RealBands.Band b, List<V2> p, double windKt)
    {
        if (p.Count < 4) return p;
        var q = p.ToList();
        for (var pass = 0; pass < 4; pass++)
            for (var i = 1; i < q.Count - 1; i++)
            {
                var m = q[i - 1] * 0.25 + q[i] * 0.5 + q[i + 1] * 0.25;
                if (RealBands.Look(b, m, (q[i + 1] - q[i - 1]).Bearing, windKt).Inside) q[i] = m;
            }
        return Gate(b, q) is null ? q : p;
    }

    /// <summary>The spots within 60 nm an aircraft at <paramref name="p"/> could join the band at: 5 or more real aircraft there
    /// going within 75° of the way it would fly to get there, not back the way it came (no more than 30 nm further to go).</summary>
    private static List<(RealBands.At at, double dNm)> JoinSeeds(RealBands.Band b, RunwayEnd rwy, V2 p, double windKt)
    {
        var res = new Dictionary<(int, int, double), (RealBands.At, double)>();
        var r0 = (p - rwy.Threshold).Length / Geo2.MPerNm;
        for (var d = 1.0; d <= 60; d += d < 6 ? 1 : d < 20 ? 2 : 4)
            for (var a = 0; a < 360; a += d < 20 ? 10 : 5)
            {
                var q = p + V2.FromBearing(a) * (d * Geo2.MPerNm);
                var at = RealBands.Look(b, q, a, windKt);
                if (!at.Inside || double.IsNaN(at.Hdg) || Math.Abs(Geo2.Diff(at.Hdg, a)) > 75) continue;
                var toGo = double.IsNaN(at.AlongNm) ? (q - rwy.Threshold).Length / Geo2.MPerNm : at.AlongNm;
                if (toGo > r0 + 30) continue;
                var dd = (at.Centre - p).Length / Geo2.MPerNm;
                var k = ((int)Math.Round(at.Centre.X / 100), (int)Math.Round(at.Centre.Y / 100), Math.Round(at.Hdg / 30));
                if (!res.TryGetValue(k, out var have) || have.Item2 > dd) res[k] = (at, dd);
            }
        return res.Values.ToList();
    }

    /// <summary>The nearest spot of the band within 25 nm where real aircraft were going within 60° of the way to the field (5 or
    /// more), weighted toward the busier; null when none.</summary>
    private static V2? JoinPoint(RealBands.Band b, RunwayEnd rwy, V2 p, double windKt) => JoinPoint(b, rwy, p, windKt, out _);

    /// <summary>
    /// Where an aircraft outside the band joins it (29 Dec: the 25 nm look, "going toward the field", found nothing for about
    /// half the arrivals): a spot within 60 nm where 5 or more real aircraft flew going within 75° of the way it would fly to
    /// get there, the one with the fewest miles in all — to the spot, then the real miles still to go from it.
    /// </summary>
    private static V2? JoinPoint(RealBands.Band b, RunwayEnd rwy, V2 p, double windKt, out double joinDir)
    {
        V2? best = null; var bs = double.MaxValue; joinDir = double.NaN;
        var r0 = (p - rwy.Threshold).Length / Geo2.MPerNm;
        for (var d = 1.0; d <= 60; d += d < 6 ? 1 : d < 20 ? 2 : 4)
            for (var a = 0; a < 360; a += d < 20 ? 10 : 5)
            {
                var q = p + V2.FromBearing(a) * (d * Geo2.MPerNm);
                var at = RealBands.Look(b, q, a, windKt);
                if (!at.Inside || double.IsNaN(at.Hdg) || Math.Abs(Geo2.Diff(at.Hdg, a)) > 75) continue;
                var toGo = double.IsNaN(at.AlongNm) ? (q - rwy.Threshold).Length / Geo2.MPerNm : at.AlongNm;
                if (toGo > r0 + 30) continue;   // not back the way it came
                var score = d + toGo - 2 * Math.Log(at.Aircraft);
                if (score < bs) { bs = score; best = q; joinDir = a; }
            }
        return best;
    }

    /// <summary>The busiest spot in the band within about 2 nm of a point going about this way, or null.</summary>
    private static V2? Busiest(RealBands.Band b, V2 p, double dir, double windKt)
    {
        V2? best = null; var bn = 0;
        for (var a = 0; a < 360; a += 30)
            for (var d = 0.5; d <= 2; d += 0.5)
            {
                var q = p + V2.FromBearing(a) * (d * Geo2.MPerNm);
                var at = RealBands.Look(b, q, dir, windKt);
                if (at.Inside && at.Aircraft > bn) { bn = at.Aircraft; best = q; }
            }
        return best;
    }

    /// <summary>
    /// The gate: every point of a way (from its second) inside the band going the way it goes there. Returns null when it
    /// passes, else where it left the band (nm along the way).
    /// </summary>
    public static double? Gate(RealBands.Band b, IReadOnlyList<V2> pts, double windKt = double.NaN, int upTo = int.MaxValue)
    {
        double s = 0;
        for (var i = 1; i < pts.Count && i <= upTo; i++)
        {
            var seg = pts[i] - pts[i - 1];
            s += seg.Length / Geo2.MPerNm;
            if (seg.Length < 1) continue;
            if (!RealBands.Look(b, pts[i], seg.Bearing, windKt).Inside) return s;
        }
        return null;
    }

    /// <summary>
    /// The other real ways from where an aircraft is (for spacing): an earlier turn in — at each point of its median way
    /// where real aircraft (5 or more) turned off 30–90° toward the runway, that turn and the median way from there — and a
    /// longer downwind — where the median way turns in, straight on 1, 2, 3… nm as far as real aircraft went that way, then
    /// the median way from there. Every one passes the gate. Sorted shortest first; the median way itself is among them.
    /// </summary>
    public static List<Way> Options(RealBands.Band b, RunwayEnd rwy, V2 start, double startDir, double windKt = double.NaN, int max = 12)
    {
        // On a real flight's track: the other real flights that went on from here — changing only where they split.
        if (FromLibrary(b, rwy, start, startDir, windKt, max) is { Count: > 1 } lib) return lib.OrderBy(w => w.LengthNm).ToList();
        var res = new List<Way>();
        var med = Median(b, rwy, start, startDir, windKt);
        if (med is null) return res;
        res.Add(med);
        // Along the median way, out to 40 nm from the field and before the final.
        var s = 0.0;
        for (var i = 1; i < med.Pts.Count - 2 && res.Count < max; i++)
        {
            s += (med.Pts[i] - med.Pts[i - 1]).Length / Geo2.MPerNm;
            var p = med.Pts[i]; var dir = (med.Pts[i] - med.Pts[i - 1]).Bearing;
            var r = (p - rwy.Threshold).Length / Geo2.MPerNm;
            if (r > 40 || (rwy.Along(p) < 0 && Math.Abs(rwy.Offset(p)) < 0.5 * Geo2.MPerNm)) continue;
            // Earlier turn in: a direction 30–90° toward the runway side that real aircraft took here.
            var toRwy = Geo2.Diff(dir, (rwy.Threshold - p).Bearing) >= 0 ? 1 : -1;
            foreach (var off in new[] { 45, 75 })
            {
                var d2 = Geo2.Norm(dir + toRwy * off);
                var at = RealBands.Look(b, p, d2, windKt);
                if (!at.Inside || double.IsNaN(at.Hdg) || Math.Abs(Geo2.Diff(dir, at.Hdg)) < 30) continue;
                var w = Median(b, rwy, p, at.Hdg, windKt, 0, at.Hdg, 1.0);
                if (w is null || Gate(b, w.Pts, windKt) is not null) continue;
                var joinedPts = med.Pts.Take(i).Concat(w.Pts).ToList();
                var joinedAlt = med.Alt.Take(i).Concat(w.Alt).ToList(); var joinedGs = med.Gs.Take(i).Concat(w.Gs).ToList();
                if (Math.Abs(s + w.LengthNm - med.LengthNm) < 1) continue;
                res.Add(new Way(joinedPts, joinedAlt, joinedGs, s + w.LengthNm, Math.Min(med.MinAircraft, w.MinAircraft), $"an earlier turn in where real traffic turned, {r:0} nm out"));
                break;
            }
        }
        // Longer downwind: where the median way turns in by 60° or more within 3 nm (the base turn), straight on further.
        var s2 = 0.0;
        for (var i = 2; i < med.Pts.Count - 2 && res.Count < max; i++)
        {
            s2 += (med.Pts[i - 1] - med.Pts[i - 2]).Length / Geo2.MPerNm;
            var d0 = (med.Pts[i - 1] - med.Pts[i - 2]).Bearing;
            var j = i; double ahead = 0;
            while (j + 1 < med.Pts.Count && ahead < 3) { ahead += (med.Pts[j + 1] - med.Pts[j]).Length / Geo2.MPerNm; j++; }
            var d1 = (med.Pts[j] - med.Pts[j - 1]).Bearing;
            if (Math.Abs(Geo2.Diff(d0, d1)) < 60 || (med.Pts[i] - rwy.Threshold).Length / Geo2.MPerNm > 40) continue;
            for (var ext = 1.0; ext <= 12 && res.Count < max; ext += 1)
            {
                var w = Median(b, rwy, med.Pts[i - 1], d0, windKt, 0, d0, ext);
                if (w is null) break;
                if (Gate(b, w.Pts, windKt) is not null) break;
                var joinedPts = med.Pts.Take(i - 1).Concat(w.Pts).ToList();
                var joinedAlt = med.Alt.Take(i - 1).Concat(w.Alt).ToList(); var joinedGs = med.Gs.Take(i - 1).Concat(w.Gs).ToList();
                res.Add(new Way(joinedPts, joinedAlt, joinedGs, s2 + w.LengthNm, Math.Min(med.MinAircraft, w.MinAircraft), $"the downwind {ext:0} nm longer, as far as real traffic went"));
            }
            break;   // one base turn
        }
        return res.OrderBy(w => w.LengthNm).ToList();
    }

    /// <summary>The way out for a departure flown on vectors: runway heading, one or two turns on course, all of it where real departures go; else one real
    /// departure's own track. Null when neither is there.</summary>
    public static Way? Departure(RealBands.Band b, RunwayEnd rwy, double destBearing, double windKt = double.NaN)
    {
        // Vectors, as a controller gives them (user, 1 Jan: SKW3790 "flew like a drunk sailor" — the spot-by-spot search zigzagged 400° in its first 25 nm):
        // off the runway heading, then one turn or two on course, every part where real departures go. None that stays inside: one real departure's own track.
        return VectorsOut(b, rwy, destBearing, windKt) ?? FlownOut(b, rwy, destBearing);
    }

    /// <summary>All the turning along a way (degrees, every turn counted), a point each nautical mile, within 60 nm.</summary>
    public static double Turned(IEnumerable<V2> way)
    {
        V2? last = null; var dir = double.NaN; double sum = 0, run = 0;
        foreach (var p in way)
        {
            if (last is not { } l) { last = p; continue; }
            var v = p - l; var len = v.Length / Geo2.MPerNm;
            if (len < 1) continue;
            run += len; if (run > 60) break;
            var b = v.Bearing;
            if (!double.IsNaN(dir) && Math.Abs(Geo2.Diff(dir, b)) is > 3 and var d) sum += d;
            dir = b; last = p;
        }
        return sum;
    }

    /// <summary>The most real departures in this band turn in all: 19 in 20 of them (and 10° for the way it's measured), 90° at least.</summary>
    public static double MostTurn(RealBands.Band b)
    {
        var t = b.Flown.Select(RealBands.Unpack).Where(x => x.Count > 5).Select(x => Turned(x.Select(q => q.p))).OrderBy(x => x).ToList();
        return t.Count < 10 ? 200 : Math.Max(90, t[(int)(t.Count * 0.95)] + 10);
    }

    public const string VectorsHow = "runway heading, then vectors where real departures go";

    private static Way? VectorsOut(RealBands.Band b, RunwayEnd rwy, double destBearing, double windKt)
    {
        LastWhy = null;
        var nm = Geo2.MPerNm; var most = MostTurn(b);
        // A mile at a time along a heading, and a turn about as an airliner makes it (1.7 nm radius below 10,000 ft).
        static void Turn(List<V2> pts, ref V2 p, ref double h, double to)
        {
            var left = Geo2.Diff(h, to); var step = Math.Sign(left) * 30.0;
            while (Math.Abs(left) > 1)
            {
                var d = Math.Abs(left) < 30 ? left : step;
                p += V2.FromBearing(Geo2.Norm(h + d / 2)) * (2 * 1.7 * Geo2.MPerNm * Math.Sin(Math.Abs(d) * Math.PI / 360));
                h = Geo2.Norm(h + d); left -= d; pts.Add(p);
            }
        }
        bool In(V2 q, double h) => RealBands.Look(b, q, h, windKt).Inside;
        bool Fits(List<V2> pts, int from) { for (var i = Math.Max(1, from); i < pts.Count; i++) if (!In(pts[i], (pts[i] - pts[i - 1]).Bearing)) return false; return true; }
        List<V2>? best = null; var bestCost = double.MaxValue;
        void OnCourse(List<V2> start, V2 p0, double h0, double turned, int legs)
        {
            for (var k = -12; k <= 12; k++)
            {
                var to = Geo2.Norm(rwy.Heading + k * 15);
                var dt = Math.Abs(Geo2.Diff(h0, to));
                if (dt > 150 || turned + dt > most || (legs > 0 && dt < 10)) continue;
                var cost0 = (turned + dt) * 0.12 + Math.Abs(Geo2.Diff(to, destBearing)) * 0.6 + legs * 6;
                if (cost0 >= bestCost) continue;
                var pts = start.ToList(); var p = p0; var h = h0; var n0 = pts.Count;
                Turn(pts, ref p, ref h, to);
                if (!Fits(pts, n0)) continue;
                while (true)
                {
                    var q = p + V2.FromBearing(h) * nm;
                    if ((q - rwy.Threshold).Length > 60 * nm || !In(q, h)) break;
                    p = q; pts.Add(q);
                }
                var r = (p - rwy.Threshold).Length / nm;
                if (r < 20) continue;
                var cost = cost0 + (60 - Math.Min(60, r)) * 0.6;
                if (cost < bestCost) { bestCost = cost; best = pts; }
            }
        }
        var s = new List<V2> { rwy.FarEnd }; var at = rwy.FarEnd;
        for (var out1 = 1; out1 <= 12; out1++)
        {
            at += rwy.Dir * nm;
            if (out1 > 1 && !In(at, rwy.Heading)) break;
            s.Add(at);
            OnCourse(s, at, rwy.Heading, 0, 0);
            // Two: a heading first, held a few miles, then on course.
            for (var k = -8; k <= 8; k++)
            {
                if (k == 0) continue;
                var h1 = Geo2.Norm(rwy.Heading + k * 15); if (Math.Abs(k * 15) > most) continue;
                var pts = s.ToList(); var p = at; var h = rwy.Heading; var n0 = pts.Count;
                Turn(pts, ref p, ref h, h1);
                if (!Fits(pts, n0)) continue;
                for (var leg = 1; leg <= 20; leg++)
                {
                    p += V2.FromBearing(h) * nm;
                    if (!In(p, h)) break;
                    pts.Add(p);
                    if (leg is 3 or 6 or 9 or 12 or 16 or 20) OnCourse(pts, p, h, Math.Abs(k * 15), 1);
                }
            }
        }
        if (best is null) { LastWhy = "no heading off the runway with one or two turns stays where real departures go"; return null; }
        var alt = new List<double> { rwy.ElevationFt }; var gs = new List<double> { double.NaN }; var minN = int.MaxValue; double len = 0;
        for (var i = 1; i < best.Count; i++)
        {
            var seg = best[i] - best[i - 1]; len += seg.Length / nm;
            var a = RealBands.Look(b, best[i], seg.Bearing, windKt);
            alt.Add(a.Inside ? a.AltMed : double.NaN); gs.Add(a.Inside ? a.GsMed : double.NaN);
            if (a.Inside) minN = Math.Min(minN, a.Aircraft);
        }
        return new Way(best, alt, gs, len, minN == int.MaxValue ? 0 : minN, VectorsHow, 2);
    }
}
