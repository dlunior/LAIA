using Laia.Common.Airports;

namespace Laia.Server.TrafficCore;

/// <summary>
/// The pilot as a radar target with his chart as the expected path (user, 31 Dec: "its like it guess or predicts where a user is,
/// instead of just knowing"; "my route into DEN last night should have been very predictable, I went from STAR to APPR just like the
/// chart"). Measured on his recorded arrivals: from joining the STAR to landing he was within a tenth of a mile of the charted line,
/// while the average of real flights nearby, used until now, was 5–7 nm short of it (real traffic gets shortcuts). So: on the charted
/// line, the miles are the chart's; heading for one of its fixes, direct to it and on; only off it, the final, the real flights nearby
/// or the shape of the turn in. The minutes are at the speeds he flies (his recorded arrivals), the published limits and the wind.
/// </summary>
public sealed partial class TrafficWorld
{
    /// <summary>The pilot's charted way in to a runway: points, published speeds at them, miles to go from each.</summary>
    internal sealed record ChartLine(List<V2> P, List<string> Fix, List<double> Kt, double[] Go, string What, bool Vectors);
    private readonly Dictionary<RunwayEnd, (string key, ChartLine? line)> _chart = new();
    private string _chartSaid = "";
    private double _chartAgainAt = double.MaxValue;

    /// <summary>His filed STAR (from its transition) to the runway, then the approach: the published transition from the STAR's fix when
    /// there is one, otherwise the turn onto a final of 10.5 nm or more, as he flies it.</summary>
    internal ChartLine? UserChartLine(RunwayEnd r)
    {
        if (UserStar is not { Length: > 0 } sn) return null;
        var appNow = ApproachFor(r);
        var key = $"{sn}|{UserStarFrom}|{(appNow is null ? "" : ApproachLabel(appNow))}";
        if (Time >= _chartAgainAt) { _chartAgainAt = double.MaxValue; _chart.Remove(r); }
        if (_chart.TryGetValue(r, out var c) && c.key == key) return c.line;
        ChartLine? line = null;
        try { line = MakeChart(r, sn, appNow); } catch (Exception ex) { Log($"Your chart to {r.Ident} couldn't be laid out ({ex.Message})"); }
        _chart[r] = (key, line);
        if (line is not null && _chartSaid != line.What + r.Ident && (_chartSaid = line.What + r.Ident).Length > 0) Log($"Your chart to {r.Ident}: {line.What} — {string.Join(" ", line.Fix.Where(x => x.Length > 0))}, {line.Go[0]:0} nm");
        return line;
    }

    private ChartLine? MakeChart(RunwayEnd r, string sn, Approach? appNow)
    {
        var star = Apt.Data.Arrivals.FirstOrDefault(a => a.Name.Equals(sn, StringComparison.OrdinalIgnoreCase))
            ?? Apt.Data.Arrivals.FirstOrDefault(a => AirportRules.Base(a.Name) == AirportRules.Base(sn));
        if (star is null) return null;
        var nm = Geo2.MPerNm;
        var legs = new List<ProcedureLeg>();
        var tr = UserStarFrom is { Length: > 0 } fr ? star.EnrouteTransitions.FirstOrDefault(t => t.Name.Equals(fr, StringComparison.OrdinalIgnoreCase)) : null;
        // Not known (an older recording, a plan that doesn't say): the one whose fixes he's nearest, when he's near one.
        if (tr is null && UserPos is { } up)
        {
            double Near(Transition t) => t.Legs.Where(l => Math.Abs(l.Lat) > 0.0001).Select(l => (Apt.Map.ToXY(l.Lat, l.Lon) - up).Length).DefaultIfEmpty(double.MaxValue).Min();
            tr = star.EnrouteTransitions.OrderBy(Near).ThenBy(t => t.Legs.Count).FirstOrDefault();
            if (tr is not null && Near(tr) > 40 * nm) { tr = null; _chartAgainAt = Time + 60; }
        }
        if (tr is not null) legs.AddRange(tr.Legs);
        legs.AddRange(star.Legs);
        var rt = star.RunwayTransitions.FirstOrDefault(t => t.Name.Equals(r.Ident, StringComparison.OrdinalIgnoreCase));
        if (rt is not null) legs.AddRange(rt.Legs);
        else if (star.RunwayTransitions.Count > 0 && star.Legs.Count == 0) return null;   // not for this runway
        var first = legs.FirstOrDefault(l => Math.Abs(l.Lat) > 0.0001);
        if (first is null) return null;
        var pts = Apt.LegsToPoints(legs, Apt.Map.ToXY(first.Lat, first.Lon), 11000, out var ended);
        if (ended && pts.Count > 0 && pts[^1].Fix.Length == 0) pts.RemoveAt(pts.Count - 1);   // the "expect vectors" heading
        // The same fix twice (the transition's last and the STAR's first).
        for (var i = pts.Count - 1; i > 0; i--) if ((pts[i].P - pts[i - 1].P).Length < 0.1 * nm) pts.RemoveAt(i);
        if (pts.Count < 2) return null;
        var what = star.Name + (tr is null ? "" : $" from {tr.Name}");
        // The approach from a fix of the STAR: any approach's own transition for the one in use or an ILS; another (RNAV) only from the
        // STAR's last fix — CYVR's GRIZZ1 goes on down the downwind past NOTOK, where only the RNAV turns in.
        List<AirPoint>? app = null; var cutAt = pts.Count;
        foreach (var a in new[] { appNow }.Where(a => a is not null).Select(a => a!).Concat(Apt.Data.Approaches.Where(a => a.Runway == r.Ident && a.Type == 4))
                     .Concat(Apt.Data.Approaches.Where(a => a.Runway == r.Ident && a.Type == 10)))
        {
            if (a.FinalLegs.Count == 0) continue;
            var lastOnly = a.Type != 4;
            var best = -1; List<ProcedureLeg>? way = null; string? name = null;
            void Try(List<ProcedureLeg> l, string n)
            {
                for (var i = 0; i < l.Count; i++)
                {
                    if (l[i].Fix.Length == 0) continue;
                    var k = pts.FindLastIndex(q => q.Fix == l[i].Fix);
                    if (k < 0 || k < pts.Count - (lastOnly ? 1 : 4)) continue;
                    if (k > best) { best = k; way = l.Skip(i + 1).ToList(); name = n; }
                    return;
                }
            }
            foreach (var t in a.Transitions) Try(t.Legs.Concat(a.FinalLegs).ToList(), $"the {t.Name} transition, ");
            Try(a.FinalLegs, "");
            if (best < 0 || way is null) continue;
            app = Apt.LegsToPoints(way, pts[best].P, 6000, out _);
            TrimAtRunway(app, r);
            if (app.Count == 0) { app = null; continue; }
            cutAt = best + 1; what += $", {name}{ApproachLabel(a)}"; break;
        }
        var P = pts.Take(cutAt).Select(q => q.P).ToList(); var F = pts.Take(cutAt).Select(q => q.Fix).ToList(); var K = pts.Take(cutAt).Select(q => q.SpeedKt).ToList();
        if (app is not null) foreach (var q in app) { if ((q.P - P[^1]).Length < 0.05 * nm) continue; P.Add(q.P); F.Add(q.Fix); K.Add(q.SpeedKt); }
        else
        {
            what += ", then the turn onto the final";
            foreach (var q in TurnIn(P[^1], r)) { P.Add(q); F.Add(""); K.Add(0); }
        }
        P.Add(r.Threshold); F.Add(""); K.Add(0);
        var go = new double[P.Count];
        for (var i = P.Count - 2; i >= 0; i--) go[i] = go[i + 1] + (P[i + 1] - P[i]).Length / nm;
        return new ChartLine(P, F, K, go, what, app is null);
    }

    /// <summary>From a point off the final: along it outward to abeam a 10.5 nm final (not when already further out), then straight onto it.</summary>
    private static List<V2> TurnIn(V2 at, RunwayEnd r)
    {
        var nm = Geo2.MPerNm;
        var along = -r.Along(at) / nm; var join = Math.Max(along, 10.5);
        var on = r.Threshold - r.Dir * (join * nm);
        var res = new List<V2>();
        if (along < 10.5) res.Add(at + r.Dir * ((along - 10.5) * nm));
        res.Add(on);
        return res;
    }

    /// <summary>Miles to go by his chart, and the way there (for the map and the traffic ahead on it), or null when he's off it and
    /// not heading for any of it.</summary>
    internal (double nm, string how, List<V2> way, List<(double nm, double kt)> limits)? ChartToGo(ChartLine c, V2 u, double track)
    {
        var nm = Geo2.MPerNm;
        var bestOff = double.MaxValue; var bi = -1; var bt = 0.0;
        for (var i = 0; i + 1 < c.P.Count; i++)
        {
            var ab = c.P[i + 1] - c.P[i]; var L = ab.Length;
            if (L < 100) continue;
            var t = Math.Clamp(V2.Dot(u - c.P[i], ab) / (L * L), 0, 1);
            var off = (c.P[i] + ab * t - u).Length / nm;
            // Going its way (or turning onto it at the corner).
            if (Math.Abs(Geo2.Diff(ab.Bearing, track)) > (off < 0.5 ? 100 : 60)) continue;
            if (off < bestOff - 0.05) { bestOff = off; bi = i; bt = t; }
        }
        (double, string, List<V2>, List<(double, double)>) From(int next, double lead, string how)
        {
            var way = new List<V2> { u }; way.AddRange(c.P.Skip(next));
            var lim = new List<(double, double)>();
            for (var i = next; i < c.P.Count; i++) if (c.Kt[i] is >= 100 and < 400) lim.Add((c.Go[i], c.Kt[i]));
            // The one just passed holds until the next.
            for (var i = next - 1; i >= 0; i--) if (c.Kt[i] is >= 100 and < 400) { lim.Insert(0, (c.Go[i], c.Kt[i])); break; }
            return (c.Go[next] + lead, how, way, lim);
        }
        if (bi >= 0 && bestOff < 1.5) return From(bi + 1, (c.P[bi + 1] - (c.P[bi] + (c.P[bi + 1] - c.P[bi]) * bt)).Length / nm, "on your chart");
        // Direct to one of its fixes: pointing at it, and it leads on.
        for (var i = 0; i + 1 < c.P.Count; i++)
        {
            if (c.Fix[i].Length == 0) continue;
            var v = c.P[i] - u; var d = v.Length / nm;
            if (d is < 2 or > 250 || Math.Abs(Geo2.Diff(v.Bearing, track)) > Math.Clamp(120 / d, 3, 12)) continue;
            if (Math.Abs(Geo2.Diff(v.Bearing, (c.P[i + 1] - c.P[i]).Bearing)) > 100) continue;
            return From(i, d, $"direct {c.Fix[i]}, then your chart");
        }
        // Still short of it, coming towards its start.
        var s = c.P[0] - u; var rw = c.P[^1];
        if ((u - rw).Length > (c.P[0] - rw).Length + 5 * nm && Math.Abs(Geo2.Diff(s.Bearing, track)) < 60) return From(0, s.Length / nm, $"to {(c.Fix[0].Length > 0 ? c.Fix[0] : "the start of your STAR")}, then your chart");
        return null;
    }

    /// <summary>The indicated speeds he flies by miles to go (the middle of his nine recorded arrivals, 26–31 Dec, 737s to an A350: about 270
    /// at 50 miles, 250 at 35, 215 at 20, 195 at 10, 170 at 6, then the approach speed), for an approach speed.</summary>
    internal static double PilotIas(double nm, double vapp)
    {
        ReadOnlySpan<double> d = stackalloc double[] { 0, 2, 4, 5, 6, 8, 10, 12, 14, 17, 20, 25, 30, 35, 40, 50, 60 };
        ReadOnlySpan<double> v = stackalloc double[] { 138, 138, 152, 160, 170, 188, 195, 200, 205, 210, 214, 222, 238, 250, 264, 274, 282 };
        var r = 282.0;
        for (var i = 1; i < d.Length; i++) if (nm <= d[i]) { r = v[i - 1] + (v[i] - v[i - 1]) * (nm - d[i - 1]) / (d[i] - d[i - 1]); break; }
        return r + (vapp - 142) * Math.Max(0, 1 - nm / 8);
    }

    /// <summary>Seconds from here to the threshold along a way: cruise at the speed he has, then down and slowing as he flies it, under the
    /// published limits, in the wind there along each leg. Flying slower or faster than that now is taken as going on for a
    /// while (it fades over 15 nm). The last part before the chart ("scale") is for the advice: his speed beyond 20 nm.</summary>
    internal double PilotEtaSec(double nmToGo, IReadOnlyList<V2>? way, IReadOnlyList<(double nm, double kt)>? limits, RunwayEnd? r, double scale = 1)
    {
        var elev = r?.ElevationFt ?? Apt.ElevationFt;
        var vapp = Perf.For(UserType.Length > 0 ? UserType : "A320").Vapp;
        double AltAt(double d) => elev + (d < 20 ? 318 * d : 6360 + (d - 20) * 245);
        double Ias(double d)
        {
            var v = PilotIas(d, vapp);
            if (limits is not null && d > 5) foreach (var (ln, kt) in limits) if (ln < d) v = Math.Min(v, kt + Math.Max(0, d - ln - 1) * 8);
            return v;
        }
        // The direction flown at each distance to go.
        double DirAt(double d)
        {
            if (way is null || way.Count < 2) return r is null || d > 12 ? UserTrack : r.Heading;
            var left = d * Geo2.MPerNm;
            for (var i = way.Count - 1; i > 0; i--) { var L = (way[i] - way[i - 1]).Length; if (left <= L || i == 1) return (way[i] - way[i - 1]).Bearing; left -= L; }
            return UserTrack;
        }
        var gsNow = Math.Clamp(UserGs, 90, 650);
        var hwNow = WindAt(UserAltFt).Headwind(UserTrack);
        var iasNow = Wind.Cas(Math.Max(100, gsNow + hwNow), UserAltFt);
        var cruise = AltAt(nmToGo) > UserAltFt + 1500 && UserAltFt > 15000;
        // A light aircraft never does a jet's speeds: its own all the way in.
        var light = vapp < 110 || (iasNow < 160 && nmToGo > 15);
        var ratio = cruise || UserGs < 60 ? 1 : Math.Clamp(iasNow / Ias(nmToGo), light ? 0.35 : 0.75, 1.15);
        double t = 0; const double step = 0.5;
        for (var d = nmToGo; d > 0; d -= step)
        {
            var s = Math.Min(step, d); var mid = d - s / 2;
            double gs;
            var alt = Math.Min(AltAt(mid), UserAltFt);
            var hw = WindAt(alt).Headwind(DirAt(mid));
            if (cruise && AltAt(mid) > UserAltFt) gs = gsNow + (hwNow - hw);
            else
            {
                var fade = light ? 1 : Math.Max(0, 1 - (nmToGo - mid) / 15);
                gs = Wind.Tas(Ias(mid) * (1 + (ratio - 1) * fade), alt) - hw;
            }
            if (mid > 20) gs *= scale;
            t += s / Math.Max(80, gs) * 3600;
        }
        return t;
    }

    private readonly List<(double t, V2 p)> _userSeen = new();
    /// <summary>His track over the ground and rate of turn (degrees a second, right positive) from where he has been, as a radar sees them.</summary>
    public double UserTurnRate { get; private set; }

    /// <summary>Each step: the direction he's moving from his last few positions, not where the nose points (they differ by the drift in a
    /// crosswind), and whether he's turning.</summary>
    private void SeeUser()
    {
        if (UserPos is not { } u || UserOnGround || UserGs < 60) { _userSeen.Clear(); UserTurnRate = 0; return; }
        if (_userSeen.Count > 0 && ((u - _userSeen[^1].p).Length > 3000 || Time < _userSeen[^1].t)) _userSeen.Clear();
        if (_userSeen.Count == 0 || (u - _userSeen[^1].p).Length > 40) _userSeen.Add((Time, u));
        while (_userSeen.Count > 2 && Time - _userSeen[0].t > 12) _userSeen.RemoveAt(0);
        if (_userSeen.Count < 3) return;
        V2? Leg(double from, double to)
        {
            var a = _userSeen.FindLastIndex(q => Time - q.t >= from); var b = _userSeen.FindLastIndex(q => Time - q.t >= to);
            if (a < 0) a = 0;
            if (b < 0) b = _userSeen.Count - 1;
            var v = _userSeen[b].p - _userSeen[a].p;
            return b > a && v.Length > 80 ? v : null;
        }
        var now = Leg(4, 0); var was = Leg(10, 6);
        if (now is not { } n) return;
        // Not a wild reading (a slew, a jump).
        if (Math.Abs(Geo2.Diff(UserTrack, n.Bearing)) > 45) return;
        UserTurnRate = was is { } w ? Math.Clamp(Geo2.Diff(w.Bearing, n.Bearing) / 6, -6, 6) : 0;
        UserTrack = Geo2.Norm(n.Bearing + UserTurnRate * 2);   // the leg's middle is 2 s ago
    }
}

public sealed partial class TrafficWorld
{
    /// <summary>The pilot's radar tag for the live map (31 Dec): his track over the ground, where he'll be in 1, 2 and 3 minutes if nothing
    /// changes (the turn he's in goes on for up to half a minute), the way LAIA expects him to fly, how it knows, and the one he
    /// follows: miles behind it and how fast that's closing.</summary>
    public (double track, List<V2> trend, List<V2> way, string how, double miles, double etaSec, string? follow, double followNm, double closingKt)? UserTag()
    {
        if (UserPos is not { } u || UserOnGround || UserGs < 60) return null;
        var trend = new List<V2>(); var p = u; var h = UserTrack;
        for (var t = 1; t <= 180; t++)
        {
            if (t <= 30) h += Math.Abs(UserTurnRate) > 0.5 ? UserTurnRate : 0;
            p += V2.FromBearing(h, UserGs * Kt);
            if (t % 60 == 0) trend.Add(p);
        }
        if (UserArr is not { Rwy: { } r } me) return (UserTrack, trend, new(), "", double.NaN, double.NaN, null, double.NaN, double.NaN);
        var lead = me.LeaderCs is { Length: > 0 } cs ? Flights.FirstOrDefault(o => o.Callsign == cs && !o.Done && !o.OnGround && o.Path is not null) : null;
        var nm = me.ThrS / Geo2.MPerNm;
        // Both on the final: the miles between them along it; otherwise as they are apart.
        var gap = lead is null ? double.NaN : LinedUp(lead) && UserNmHow == "on the final" ? nm - (lead.ThrS - lead.S) / Geo2.MPerNm : (lead.Pos - u).Length / Geo2.MPerNm;
        var closing = double.NaN;
        if (lead is not null) { var v = lead.Pos - u; var d = V2.FromBearing(v.Bearing); closing = UserGs * V2.Dot(V2.FromBearing(UserTrack), d) - lead.Gs * V2.Dot(V2.FromBearing(lead.Heading), d); }
        return (UserTrack, trend, _userWayPts.ToList(), UserNmHow, nm, me.EtaSec, lead?.Callsign, gap, closing);
    }
}
