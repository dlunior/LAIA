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
    public sealed record Way(List<V2> Pts, List<double> Alt, List<double> Gs, double LengthNm, int MinAircraft, string How)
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
        var pts = new List<V2> { start }; var alt = new List<double> { double.NaN }; var gs = new List<double> { double.NaN };
        var p = start; var dir = startDir;
        double flown = 0, outRun = 0; var minN = int.MaxValue;
        var how = "the real median way";
        var joined = false;
        var forced = 0.0;
        var recent = new Queue<(double nm, double turn)>(); double recentNm = 0, recentTurn = 0;
        LastWhy = null;
        for (var step = 0; step < 2000 && flown < 400; step++)
        {
            var r = (p - rwy.Threshold).Length / Geo2.MPerNm;
            // On the final: straight down it.
            var along = rwy.Along(p);
            if (r < 15 && along < 0 && Math.Abs(rwy.Offset(p)) < 0.5 * Geo2.MPerNm && Math.Abs(Geo2.Diff(dir, rwy.Heading)) < 30 && (double.IsNaN(forceDir) || forced >= forceNm))
            {
                for (var d = -along / Geo2.MPerNm - 1; d > 0.5; d -= 1)
                {
                    var q = rwy.Threshold - rwy.Dir * (d * Geo2.MPerNm);
                    var a = RealBands.Look(b, q, rwy.Heading, windKt);
                    pts.Add(q); alt.Add(a.AltMed); gs.Add(a.GsMed);
                    if (a.Inside) minN = Math.Min(minN, a.Aircraft);
                }
                pts.Add(rwy.Threshold); alt.Add(rwy.ElevationFt + 50); gs.Add(gs.Count > 0 ? gs[^1] : double.NaN);
                return new Way(pts, alt, gs, flown + Math.Abs(along) / Geo2.MPerNm, minN == int.MaxValue ? 0 : minN, how);
            }
            var stepNm = Math.Clamp(0.02 * r, 0.25, 1.0);
            var at = RealBands.Look(b, p, dir, windKt);
            double want;
            if (!at.Inside)
            {
                if (!joined)
                {
                    // Not in the band yet (taken over at its edge or beyond): toward the nearest part of the band within 25 nm
                    // where real traffic was heading for the field (within 60° of it), else toward the field.
                    want = (rwy.Threshold - p).Bearing;
                    var nearIn = JoinPoint(b, rwy, p, windKt);
                    if (nearIn is { } jp) want = (jp - p).Bearing;
                    how = "to the real band where real traffic joined it, then the real median way";
                }
                else
                {
                    outRun += stepNm;
                    // Out of the band for more than 1.5 nm (or two spots' width far out, where spots are 2–4 nm): given up.
                    if (outRun > Math.Max(1.5, 2 * (r < 30 ? 1 : r < 80 ? 2 : 4)))
                    { LastWhy = $"left the real band {r:0} nm from the runway, going {Geo2.Norm(dir):000}°, after {flown:0} nm"; return null; }
                    // Back toward the busiest spot close by.
                    var back = Busiest(b, p, dir, windKt);
                    if (back is null) { LastWhy = $"left the real band {r:0} nm from the runway, going {Geo2.Norm(dir):000}°, nothing near to go back to"; return null; }
                    want = (back.Value - p).Bearing;
                }
            }
            else
            {
                joined = true; outRun = 0;
                minN = Math.Min(minN, at.Aircraft);
                want = double.IsNaN(at.Hdg) ? dir : at.Hdg;
                // Kept to the busier part of the lane: a look half a spot either side; up to 10° toward the busier.
                var side = V2.FromBearing(dir + 90) * (0.5 * Math.Clamp(0.02 * r, 0.25, 2) * Geo2.MPerNm);
                var l = RealBands.Look(b, p - side, dir, windKt).Aircraft; var rr = RealBands.Look(b, p + side, dir, windKt).Aircraft;
                if (l > at.Aircraft * 1.2 && l > rr) want = Geo2.Norm(want - 10);
                else if (rr > at.Aircraft * 1.2 && rr > l) want = Geo2.Norm(want + 10);
            }
            var isForced = !double.IsNaN(forceDir) && forced < forceNm && step >= skipSteps;
            if (isForced) { want = forceDir; forced += stepNm; }
            var turn = Math.Clamp(Geo2.Diff(dir, want), -MaxTurnPerNm * stepNm, MaxTurnPerNm * stepNm);
            // The next point kept inside the band: the heading wanted, else the nearest to it (within the turn an airliner can
            // make) whose next point is still inside going that way.
            if (joined && !isForced)
            {
                var maxT = MaxTurnPerNm * stepNm;
                foreach (var dt in new[] { 0.0, 10, -10, 20, -20, 30, -30, 45, -45 })
                {
                    var t2 = Math.Clamp(turn + dt, -maxT, maxT);
                    var d2 = Geo2.Norm(dir + t2);
                    if (RealBands.Look(b, p + V2.FromBearing(d2) * (stepNm * Geo2.MPerNm), d2, windKt).Inside) { turn = t2; break; }
                }
            }
            dir = Geo2.Norm(dir + turn);
            // A loop: more than 330° the same way within the last 20 nm flown (small weaves don't add up).
            recent.Enqueue((stepNm, turn)); recentNm += stepNm; recentTurn += turn;
            while (recentNm > 20 && recent.Count > 0) { var (a0, t0) = recent.Dequeue(); recentNm -= a0; recentTurn -= t0; }
            if (Math.Abs(recentTurn) > 330) { LastWhy = $"would loop ({Math.Abs(recentTurn):0}° one way within 20 nm, {r:0} nm from the runway)"; return null; }
            p += V2.FromBearing(dir) * (stepNm * Geo2.MPerNm);
            flown += stepNm;
            pts.Add(p); alt.Add(at.Inside ? at.AltMed : double.NaN); gs.Add(at.Inside ? at.GsMed : double.NaN);
        }
        LastWhy = joined ? "didn't reach the final within 400 nm" : "never met the real band on the way toward the field";
        return null;
    }

    /// <summary>The nearest spot of the band within 25 nm where real aircraft were going within 60° of the way to the field (5 or
    /// more), weighted toward the busier; null when none.</summary>
    private static V2? JoinPoint(RealBands.Band b, RunwayEnd rwy, V2 p, double windKt)
    {
        V2? best = null; var bs = double.MaxValue;
        for (var d = 1.0; d <= 25; d += d < 6 ? 1 : 2)
            for (var a = 0; a < 360; a += 15)
            {
                var q = p + V2.FromBearing(a) * (d * Geo2.MPerNm);
                var toField = (rwy.Threshold - q).Bearing;
                var at = RealBands.Look(b, q, toField, windKt);
                if (!at.Inside || double.IsNaN(at.Hdg) || Math.Abs(Geo2.Diff(at.Hdg, toField)) > 60) continue;
                var score = d - Math.Log(at.Aircraft);
                if (score < bs) { bs = score; best = q; }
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

    /// <summary>
    /// The median real way out for a departure: from the runway's far end, straight on for the first nm, then at each step the
    /// way real departures went through that spot — of the directions real departures took there (5 or more aircraft), the
    /// one that best keeps toward the destination without turning harder than needed — turning at most
    /// <see cref="MaxTurnPerNm"/>, until 60 nm out or the band ends (outside for more than two spots' width). Null when it
    /// can't make 8 nm inside the band.
    /// </summary>
    public static Way? Departure(RealBands.Band b, RunwayEnd rwy, double destBearing, double windKt = double.NaN)
    {
        var p = rwy.FarEnd; var dir = rwy.Heading;
        var pts = new List<V2> { p }; var alt = new List<double> { rwy.ElevationFt }; var gs = new List<double> { double.NaN };
        double flown = 0, outRun = 0, turned = 0; var minN = int.MaxValue;
        LastWhy = null;
        for (var step = 0; step < 600; step++)
        {
            var r = (p - rwy.Threshold).Length / Geo2.MPerNm;
            if (r > 60) break;
            var stepNm = Math.Clamp(0.02 * r, 0.25, 1.0);
            double want = dir;
            RealBands.At pick = default; var bestScore = double.MaxValue;
            if (flown >= 1)
                foreach (var off in new[] { 0, -30, 30, -60, 60 })
                {
                    var at = RealBands.Look(b, p, Geo2.Norm(dir + off), windKt);
                    if (!at.Inside || double.IsNaN(at.Hdg)) continue;
                    // Toward the destination, gently: the angle off the destination, and half the turn it asks for.
                    var score = Math.Abs(Geo2.Diff(at.Hdg, destBearing)) + 0.5 * Math.Abs(Geo2.Diff(dir, at.Hdg)) - 5 * Math.Log(at.Aircraft);
                    if (score < bestScore) { bestScore = score; pick = at; }
                }
            else pick = RealBands.Look(b, p, dir, windKt);
            if (pick.Inside)
            {
                outRun = 0; minN = Math.Min(minN, pick.Aircraft);
                if (flown >= 1 && !double.IsNaN(pick.Hdg)) want = pick.Hdg;
            }
            else
            {
                outRun += stepNm;
                if (outRun > Math.Max(1.5, 2 * (r < 30 ? 1 : 2))) break;
            }
            var turn = Math.Clamp(Geo2.Diff(dir, want), -MaxTurnPerNm * stepNm, MaxTurnPerNm * stepNm);
            if (flown >= 1 && pick.Inside)
            {
                var maxT = MaxTurnPerNm * stepNm;
                foreach (var dt in new[] { 0.0, 10, -10, 20, -20, 30, -30 })
                {
                    var t2 = Math.Clamp(turn + dt, -maxT, maxT);
                    var d2 = Geo2.Norm(dir + t2);
                    if (RealBands.Look(b, p + V2.FromBearing(d2) * (stepNm * Geo2.MPerNm), d2, windKt).Inside) { turn = t2; break; }
                }
            }
            dir = Geo2.Norm(dir + turn); turned += turn;
            if (Math.Abs(turned) > 400) { LastWhy = "would loop"; return null; }
            p += V2.FromBearing(dir) * (stepNm * Geo2.MPerNm);
            flown += stepNm;
            pts.Add(p); alt.Add(pick.Inside ? pick.AltMed : double.NaN); gs.Add(pick.Inside ? pick.GsMed : double.NaN);
        }
        // Back to the last point inside.
        while (pts.Count > 2 && !RealBands.Look(b, pts[^1], (pts[^1] - pts[^2]).Bearing, windKt).Inside) { pts.RemoveAt(pts.Count - 1); alt.RemoveAt(alt.Count - 1); gs.RemoveAt(gs.Count - 1); }
        double len = 0; for (var i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length / Geo2.MPerNm;
        if (len < 8) { LastWhy = $"only {len:0.0} nm inside the real departures' band"; return null; }
        return new Way(pts, alt, gs, len, minN == int.MaxValue ? 0 : minN, "the real median way out");
    }
}
