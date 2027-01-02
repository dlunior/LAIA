using Laia.Common.Airports;

namespace Laia.Server.TrafficCore;

/// <summary>A notice for the user in Smart traffic mode: never an instruction, only something that matters now.</summary>
public sealed record Notice(string Id, string Text, bool Warning, bool Clear = false);

/// <summary>The user's place in the arrival sequence as the traffic manager plans it.</summary>
public sealed record UserSequence(string Runway, int Number, string? AheadCallsign, string? AheadType, string? AheadWhere,
    string? BehindCallsign, string? BehindType, bool Replanned, double EtaSec, string? SpeedAdvice = null, bool InSeq = true, string? AheadWake = null);

/// <summary>
/// M8 — Smart traffic mode for the user (user, 12 Nov): no directives, only notices that matter. On the ground: traffic on
/// short final or rolling on the runway the user is at, traffic crossing that runway downfield, a runway or taxiway the
/// user is about to cross that's about to be busy, and traffic waiting for the user. In the air: the user's place in the
/// arrival sequence — between which two aircraft to aim — with a generous gap planned for the human (about 10–12 nm
/// between the aircraft either side, where LAIA's own traffic uses 5–7), and a new sequence when the user is going to
/// miss the planned one.
/// </summary>
public sealed partial class TrafficWorld
{
    /// <summary>The user's aircraft (set by the server each tick).</summary>
    public double UserAltFt { get; set; }
    public double UserVs { get; set; }
    public double UserGs { get; set; }
    public double UserTrack { get; set; }
    public string UserCallsign { get; set; } = "";
    public string UserType { get; set; } = "";
    /// <summary>Where the user's flight plan goes (SimBrief), if known.</summary>
    public string? UserDestination { get; set; }
    public string? UserOrigin { get; set; }
    /// <summary>The user's filed STAR (SimBrief) and the fix their route joins it at.</summary>
    public string? UserStar { get; set; }
    public string? UserStarFrom { get; set; }
    /// <summary>The user's filed SID (SimBrief).</summary>
    public string? UserSid { get; set; }

    /// <summary>The user as a member of the arrival sequence (never drawn, never moved by LAIA), or null.</summary>
    public Flight? UserArr { get; private set; }
    private double _userSlot = double.NaN, _userOffSince = double.NaN, _userSlotAt;
    private double _userNmSm = double.NaN, _userSecSm = double.NaN, _userNmAt = double.NegativeInfinity, _userJumpLogged = double.NegativeInfinity;
    private readonly List<(double t, double eta)> _etaSamples = new();
    private bool _userReplanned;
    private double _userSlotRaw, _userResAt = double.NegativeInfinity;
    /// <summary>From the last sequencing pass: the earliest the traffic ahead lets the user land (NaN when nobody is
    /// ahead), and whether nobody is ahead of them on their runway.</summary>
    private double _userAheadSlot = double.NaN;
    private bool _userNoneAhead;
    private int _userRwyChanges;
    private string _seqSig = "";
    private double _seqSince, _seqNewUntil = double.MinValue;
    public UserSequence? Sequence { get; private set; }
    public List<Notice> Notices { get; private set; } = new();

    /// <summary>Seconds of spacing either side of the user at the threshold: about 6 nm at final approach speed, so the
    /// gap between the aircraft ahead and behind is at least 12 nm (user, 10 Dec: "that minimum 12 miles gap"; LAIA's own
    /// arrivals are spaced 5–7).</summary>
    private const double UserSideGapSec = 155;

    private string? _shortWasFor;

    private bool UserArriving()
    {
        if (UserPos is not { } u || UserOnGround) return false;
        var nm = u.Length / Geo2.MPerNm;
        // On the runway or just off it, not coming down (29 Dec flight test, KATL: the pilot rolling on 27R, read as off the
        // ground at 1,018 ft, was made an arrival to 26R — "number 0", every arrival re-ordered behind him).
        // (In the flare he's still landing: he dropped out of the order 30 ft up, 1 Jan.)
        if (nm < 3 && UserAltFt - Apt.ElevationFt < 300 && UserVs > -300 && !(Time - _userShortAt < 60 && UserVs < 500)) return false;
        // With a flight plan to here: in the sequence from 200 nm, as far out as LAIA takes its own arrivals over, so
        // the arrival manager slows the traffic behind in good time (user, 16 Nov, KGPI: "LAIA should be able to read
        // my groundspeed and slow the other plane in time without having it to do a loop or hold" — the user joined
        // the sequence at 80 nm, 45 s ahead of AAL1842's slot, which then got a loop and a hold).
        if (UserDestination is { Length: > 0 } d)
            // From as soon as he's flying here (user, 31 Dec: a place before anyone else is given a time; KDEN, 30 Dec: 11 minutes of
        // traffic lined up without him, until 200 nm).
            return (nm <= 200 || UserGs > 150) && d.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase);
        if (nm > 80 || UserGs < 60) return false;   // not moving (paused or slewing): not in the sequence
        // No plan: within 40 nm, below 15,000 ft above the field and coming closer.
        var toApt = (new V2(0, 0) - u).Bearing;
        return nm < 40 && UserAltFt < Apt.ElevationFt + 15000 && Math.Abs(Geo2.Diff(UserTrack, toApt)) < 100;
    }

    /// <summary>Track miles still to fly to the threshold, roughly: straight in when on the final, otherwise to a point
    /// about 9 nm out on the final and then down it.</summary>
    private double UserTrackNm(RunwayEnd r, V2 u)
    {
        var along = r.Along(u); var off = Math.Abs(r.Offset(u));
        // On the final at any distance (21 Nov, KATL: the user established 20+ nm out on 08L's final was counted along
        // CHPPR1 and a real track — "number 13, between DAL348 and SAS929", DAL348 64 nm behind).
        if (along < 0 && along > -40 * Geo2.MPerNm && off < 1.0 * Geo2.MPerNm && Math.Abs(Geo2.Diff(UserTrack, r.Heading)) < 30)
        { UserNmHow = "on the final"; return -along / Geo2.MPerNm; }
        // Over the runway, landing: there (27 Nov, KSFO: 10 s before touchdown the user's estimate went round a whole
        // new way in — "you're 8.6 min later than it would land").
        if (along >= 0 && along < r.LengthM && off < 0.5 * Geo2.MPerNm && Math.Abs(Geo2.Diff(UserTrack, r.Heading)) < 30)
        { UserNmHow = "over the runway"; return 0; }
        // As real traffic flies (user, 10 Dec, BGR–ORD: "LAIA should at least assume I'm going to stay within the ADS-B
        // cone" — counted along the filed STAR's legs and a guessed downwind, the user ~70 nm out was taken for ~165 nm and
        // put in line with RPA5611 160 nm out): the travelled lanes from where they are to the runway — the same real-data
        // path LAIA's arrivals fly — and, beyond 40 nm, straight to where those lanes begin on their side of the field.
        // (Since 13 Dec these are fallbacks behind the real average: the filed STAR into the real way off it first, as
        // agreed — "your SimBrief route and STAR into the real arrival routes" — then the real lanes.)
        // Worked out every 3 s, not every quarter second (user, 15 Dec, KLAX: "your arrival" took 49 ms of every update —
        // the STAR and lane fallbacks walked every update); in between, the miles flown since are taken off.
        if (_userTrackNm is { } c && c.r == r && Time - c.at < 3)
        { UserNmHow = c.how; return Math.Max(0, c.nm - Math.Max(0, UserGs) * (Time - c.at) / 3600); }
        double res;
        // His chart first (user, 31 Dec, KDEN: "just like the chart" — within 0.12 nm of it for 30 minutes, while the average of real
        // flights was up to 7 nm short).
        if (UserChartLine(r) is { } ch && ChartToGo(ch, u, UserTrack) is { } cg)
        {
            UserNmHow = cg.how; _userWayPts = cg.way; _userLimits[r] = cg.limits;
            _userTrackNm = (r, Time, cg.nm, UserNmHow);
            return cg.nm;
        }
        var routed = UserRouteNm(r, u);
        if (!double.IsNaN(routed)) { UserNmHow = "fallback: your filed STAR into the real way off it (too few real flights near you)"; res = routed; }
        else
        {
            var lane = UserLaneNm(r, u);
            if (!double.IsNaN(lane)) { UserNmHow = "fallback: the real lanes from where you are (too few real flights near you, no STAR)"; res = lane; }
            else
            {
                UserNmHow = "last resort: straight to an 11-nm final (no real flights, lanes or STAR)";
                var join = r.Threshold - r.Dir * (11 * Geo2.MPerNm);
                res = (u - join).Length / Geo2.MPerNm + 11;
            }
        }
        _userTrackNm = (r, Time, res, UserNmHow);
        return res;
    }
    private (RunwayEnd r, double at, double nm, string how)? _userTrackNm;

    /// <summary>
    /// The user's miles and minutes to go from the real average (user, 13 Dec, KORD–KSEA: "wouldn't ADS-B data give an
    /// avg to go by?" — the user flies the live map's real tracks and STARs, so where real flights went from here is the
    /// best guess of where they will): the median remaining flying miles and minutes to landing of the real flights that
    /// passed near the user going the same way. Within 45 nm, the real arrivals to this runway (each one's nearest point
    /// within 3 nm, heading within 60°; eight or more needed). Further out, the real routes into this airport that pass
    /// within 15 nm going the same way (weighted by how many flew each): along the route to where it crosses 45 nm out,
    /// then the real arrivals from there. Minutes at the real speeds, except at cruise, where the user's own groundspeed
    /// counts. Null when there aren't enough.
    /// </summary>
    private (double nm, double sec, int n, string how)? UserRealToGo(RunwayEnd r, V2 u)
    {
        if (_userReal is { } c0 && c0.r == r && Time - c0.at < 5) return c0.v is null ? null : c0.v.Value with { sec = c0.v.Value.sec - (Time - c0.at), nm = Math.Max(0, c0.v.Value.nm - UserGs * (Time - c0.at) / 3600) };
        var v = UserRealToGoNow(r, u);
        _userReal = (r, Time, v);
        return v;
    }
    private (RunwayEnd r, double at, (double nm, double sec, int n, string how)? v)? _userReal;

    private (double nm, double sec, int n, string how)? UserRealToGoNow(RunwayEnd r, V2 u)
    {
        var nmM = Geo2.MPerNm;
        var dNow = (u - r.Threshold).Length / nmM;
        if (dNow <= 44)
        {
            if (NearRealArrivals(r, u, UserTrack) is { } near)
            {
                // Clearly slower than they were here (more than 10%), inside 40 nm: your own speed counts too (13 Dec).
                var sec = near.sec;
                if (dNow < 40 && !double.IsNaN(near.kt) && UserGs > 60 && UserGs < 0.9 * near.kt) sec *= Math.Min(1.5, near.kt / UserGs);
                return (near.nm, sec, near.n, $"the real average of {near.n} {(near.fam.Length > 0 ? near.fam + " " : "")}arrivals to {r.Ident} from near you{(sec > near.sec + 1 ? $", slower than them ({UserGs:0} kt against {near.kt:0})" : "")}");
            }
            return null;
        }
        // Beyond 45 nm: the real routes into this airport near the user, going the same way. What doesn't depend on where
        // the user is — each route's points on the map, its legs, where it first comes within 45 nm and the real arrivals'
        // miles and seconds from there — is worked out once per route and runway and kept (user, 15 Dec, KEWR on the NAS:
        // "your arrival" took ~128 ms every 5 s — every route's points converted and the real arrivals searched each time).
        var cands = new List<(double nm, double sec, double w)>();
        var flights = 0;
        var wantDir = UserTrack;
        foreach (var rt in PairRoutes.Into(Apt.Icao))
        {
            var rc = RouteToGo(rt, r);
            if (rc is null) continue;
            // Quick reject: the user more than 15 nm outside the route's box.
            if (u.X < rc.MinX - 15 * nmM || u.X > rc.MaxX + 15 * nmM || u.Y < rc.MinY - 15 * nmM || u.Y > rc.MaxY + 15 * nmM) continue;
            var pts = rc.Pts;
            var bestD = double.MaxValue; var bi = -1; var bt = 0.0;
            for (var i = 0; i + 1 < pts.Length && i < rc.Entry; i++)
            {
                var a = pts[i]; var ab = pts[i + 1] - a; var len2 = V2.Dot(ab, ab);
                if (len2 < 1) continue;
                if (Math.Abs(Geo2.Diff(rc.LegDir[i], wantDir)) > 45) continue;
                var t = Math.Clamp(V2.Dot(u - a, ab) / len2, 0, 1);
                var dd = (a + ab * t - u).Length;
                if (dd < bestD) { bestD = dd; bi = i; bt = t; }
            }
            if (bi < 0 || bestD > 15 * nmM) continue;
            // Along the route from there to where it first comes within 45 nm of the runway (legs kept with their length).
            double nmTo = 0, sec = 0;
            for (var i = bi; i < rc.Entry; i++)
            {
                var segNm = rc.LegNm[i] * (i == bi ? 1 - bt : 1);
                var gs = rc.LegGs[i];
                // At cruise, the user's own groundspeed (theirs differs from the real median in the wind they have).
                if (rc.LegAlt[i] > 25000 && UserAltFt > 25000 && UserGs > 200) gs = UserGs;
                nmTo += segNm; sec += segNm / gs * 3600;
            }
            cands.Add((bestD / nmM + nmTo + rc.RestNm, sec + rc.RestSec, Math.Max(1, rt.Flights)));
            flights += Math.Max(1, rt.Flights);
        }
        if (cands.Count == 0 || flights < 5) return null;
        double WMedian(Func<(double nm, double sec, double w), double> sel)
        {
            var l = cands.OrderBy(sel).ToList(); var half = l.Sum(c => c.w) / 2; var acc = 0.0;
            foreach (var c in l) { acc += c.w; if (acc >= half) return sel(c); }
            return sel(l[^1]);
        }
        return (WMedian(c => c.nm), WMedian(c => c.sec), flights, $"the real average of {flights} flights on {cands.Count} real route(s) into {Apt.Icao} near you");
    }

    /// <summary>A real route into this airport, ready for working out the user's miles to go: its points on this airport's
    /// map, each leg's direction, length, height and real ground speed, up to where it first comes within 45 nm of the
    /// runway (the last leg cut there), and the real arrivals' median miles and seconds from that point. Null when the
    /// route never comes within 45 nm or too few real arrivals passed there.</summary>
    private sealed record RouteCache(V2[] Pts, double[] LegDir, double[] LegNm, double[] LegAlt, double[] LegGs, int Entry,
        double RestNm, double RestSec, double MinX, double MaxX, double MinY, double MaxY);
    private readonly Dictionary<(PairRoutes.Route rt, string rwy), RouteCache?> _routeToGo = new();
    private object? _routeToGoFor;

    private RouteCache? RouteToGo(PairRoutes.Route rt, RunwayEnd r)
    {
        if (!ReferenceEquals(_routeToGoFor, Learned)) { _routeToGo.Clear(); _routeToGoFor = Learned; }
        if (_routeToGo.TryGetValue((rt, r.Ident), out var have)) return have;
        RouteCache? res = null;
        var n = rt.Lat.Length;
        if (n >= 3)
        {
            var nmM = Geo2.MPerNm;
            var pts = new List<V2>(n);
            for (var i = 0; i < n; i++) pts.Add(Apt.Map.ToXY(rt.Lat[i], rt.Lon[i]));
            var entry = -1;
            for (var i = 1; i < n; i++)
            {
                if ((pts[i] - r.Threshold).Length / nmM > 45) continue;
                // Cut the leg where it crosses 45 nm.
                var a = pts[i - 1]; var b = pts[i]; var lo = 0.0; var hi = 1.0;
                for (var k = 0; k < 20; k++) { var mid = (lo + hi) / 2; if (((a + (b - a) * mid) - r.Threshold).Length / nmM > 45) lo = mid; else hi = mid; }
                pts[i] = a + (b - a) * hi; entry = i; break;
            }
            if (entry > 0 && NearRealArrivals(r, pts[entry], (r.Threshold - pts[entry]).Bearing) is { } rest)
            {
                var dir = new double[entry]; var len = new double[entry]; var alt = new double[entry]; var gs = new double[entry];
                for (var i = 0; i < entry; i++)
                {
                    var ab = pts[i + 1] - pts[i];
                    dir[i] = ab.Bearing; len[i] = ab.Length / nmM;
                    alt[i] = rt.Alt[Math.Min(i + 1, n - 1)];
                    gs[i] = rt.Gs[Math.Min(i + 1, n - 1)] > 100 ? rt.Gs[Math.Min(i + 1, n - 1)] : 300;
                }
                var used = pts.Take(entry + 1).ToArray();
                res = new RouteCache(used, dir, len, alt, gs, entry, rest.nm, rest.sec,
                    used.Min(p => p.X), used.Max(p => p.X), used.Min(p => p.Y), used.Max(p => p.Y));
            }
        }
        _routeToGo[(rt, r.Ident)] = res;
        return res;
    }

    private readonly Dictionary<string, List<(double[][] pts, double[] cumNm, string fam)>> _realArrPts = new();
    /// <summary>Real arrivals to this runway that passed within 3 nm of a point heading within 60° of a direction: the
    /// median of their flying miles and seconds left to landing from there, and their median speed over the ground there
    /// (eight or more needed). Of the user's aircraft family first (user, 13 Dec: "different aircraft have different
    /// landing speeds" — a 737 measured against 737s and A320s, not a mix with regional jets and widebodies) when eight or
    /// more of that family passed there; otherwise all of them.</summary>
    private (double nm, double sec, int n, double kt, string fam)? NearRealArrivals(RunwayEnd r, V2 at, double dir)
    {
        if (Learned is not { Samples.Count: > 0 } prof) return null;
        var key = r.Ident;
        if (!_realArrPts.TryGetValue(key, out var list) || !ReferenceEquals(_realArrFor, prof))
        {
            if (!ReferenceEquals(_realArrFor, prof)) { _realArrPts.Clear(); _realArrFor = prof; }
            list = new();
            foreach (var smp in prof.Samples)
            {
                if (smp.Kind != "arrival" || smp.Runway != r.Ident || smp.Points.Count < 5 || smp.Points[0].Length < 4) continue;
                var pts = smp.Points.ToArray();
                var cum = new double[pts.Length];
                for (var i = pts.Length - 2; i >= 0; i--) cum[i] = cum[i + 1] + Geo2.DistanceNm(pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1]);
                list.Add((pts, cum, AirportProfile.ApproachFamily(smp.Type)));
            }
            _realArrPts[key] = list;
        }
        var myFam = AirportProfile.ApproachFamily(UserType);
        var (la, lo) = Apt.Map.ToLatLon(at);
        var hits = new List<(double nm, double sec, double kt, string fam)>();
        foreach (var (pts, cum, fam) in list)
        {
            var best = double.MaxValue; var bi = -1;
            for (var i = 0; i + 1 < pts.Length; i++)
            {
                var d = Geo2.DistanceNm(la, lo, pts[i][0], pts[i][1]);
                if (d >= best) continue;
                var brg = Geo2.BearingDeg(pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1]);
                if (Math.Abs(Geo2.Diff(brg, dir)) > 60) continue;
                best = d; bi = i;
            }
            if (bi < 0 || best > 3 || pts[bi][3] <= 0) continue;
            // Its speed there: the next couple of points.
            var j = Math.Min(pts.Length - 1, bi + 2);
            var dtS = pts[bi][3] - pts[j][3];
            var kt = dtS > 5 ? (cum[bi] - cum[j]) / dtS * 3600 : double.NaN;
            hits.Add((cum[bi] + best * 0.5, pts[bi][3], kt, fam));
        }
        var mine = myFam.Length > 0 ? hits.Where(h => h.fam == myFam).ToList() : new();
        var use = mine.Count >= 8 ? mine : hits;
        if (use.Count < 8) return null;
        double Med(IEnumerable<double> xs) { var l = xs.Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList(); return l.Count == 0 ? double.NaN : l[l.Count / 2]; }
        return (Med(use.Select(h => h.nm)), Med(use.Select(h => h.sec)), use.Count, Med(use.Select(h => h.kt)), mine.Count >= 8 ? myFam : "");
    }
    private object? _realArrFor;

    /// <summary>How the user's flying miles were worked out last (for the 30-second log line).</summary>
    public string UserNmHow = "";
    private readonly Dictionary<RunwayEnd, (double at, V2 u, double nm)> _userLane = new();

    /// <summary>
    /// The user's flying miles along the travelled lanes of real arrivals to this runway (NaN where there aren't enough
    /// real arrivals, or none fly from where they are): within 40 nm of the runway, the real-data path from where they
    /// are on the heading they're flying (or, if that leads nowhere, turned toward the field); further out, straight to
    /// the busiest lane's start 40 nm out on their side of the field (within 30° of their bearing), then that path.
    /// Worked out every 5 s.
    /// </summary>
    private double UserLaneNm(RunwayEnd r, V2 u)
    {
        if (_userLane.TryGetValue(r, out var c) && Time - c.at < 5) return c.nm;
        var res = double.NaN;
        try
        {
            if (ConeFor(r) is { } cone)
            {
                var nm = Geo2.MPerNm;
                var thr = r.Threshold;
                var d = (u - thr).Length / nm;
                var pre = 0.0; V2 from = u; double hdg = UserTrack;
                if (d > 40)
                {
                    var b0 = (u - thr).Bearing; var bestS = -1; V2 best = u;
                    foreach (var db in new[] { 0, -5, 5, -10, 10, -15, 15, -20, 20, -25, 25, -30, 30 })
                    {
                        var e = thr + V2.FromBearing(Geo2.Norm(b0 + db), 40 * nm);
                        var sup = cone.Support(e, (thr - e).Bearing);
                        if (sup > bestS) { bestS = sup; best = e; }
                    }
                    from = bestS >= cone.MinSupport ? best : thr + V2.FromBearing(b0, 40 * nm);
                    pre = (from - u).Length; hdg = (thr - from).Bearing;
                }
                var way = ConeFollowIn(cone, r, from, hdg) ?? (d <= 40 ? ConeFollowIn(cone, r, from, (thr - from).Bearing) : null);
                if (way is { Count: > 0 })
                {
                    var len = pre + (way[0] - from).Length;
                    for (var i = 1; i < way.Count; i++) len += (way[i] - way[i - 1]).Length;
                    len += (way[^1] - thr).Length;
                    res = len / nm;
                    var wpts = new List<V2> { u };
                    if (pre > 0) wpts.Add(from);
                    wpts.AddRange(way); wpts.Add(thr);
                    _userWayPts = wpts;
                }
            }
        }
        catch { res = double.NaN; }
        _userLane[r] = (Time, u, res);
        return res;
    }

    private readonly Dictionary<RunwayEnd, (double at, double nm)> _userRoute = new();
    /// <summary>The published speed limits on the user's way in: (flying miles to go at the fix, knots), farthest first.</summary>
    private readonly Dictionary<RunwayEnd, List<(double nm, double kt)>> _userLimits = new();
    private List<(double nm, double kt)> _routeLimits = new();
    private List<AirPoint> _lastUserStarPts = new();
    private bool _userInSeq;

    /// <summary>The speed limits along a route the user flies (points with a published speed), as miles to go.</summary>
    private static List<(double nm, double kt)> LimitsAlong(List<V2> pts, List<AirPoint> star, V2 thr)
    {
        var res = new List<(double nm, double kt)>();
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).Length;
        var total = pts.Count == 0 ? 0 : cum[^1] + (pts[^1] - thr).Length;
        foreach (var a in star)
        {
            if (a.SpeedKt < 100 || a.SpeedKt >= 400) continue;
            var k = pts.FindIndex(q => (q - a.P).Length < 5);
            if (k > 0) res.Add(((total - cum[k]) / Geo2.MPerNm, a.SpeedKt));
        }
        return res.OrderByDescending(x => x.nm).ToList();
    }

    /// <summary>
    /// The user's flying miles to the runway (user, 17 Nov: "Can LAIA calculate flying miles rather than distance
    /// plane to plane?"): along the rest of their filed STAR from where they are (to about 8 nm from the airport, where
    /// controllers turn traffic off it), then the airport's own downwind and base onto a 10–12 mile final (11 nm) and
    /// down the final — not a straight line to the final. Worked out every 10 s. NaN when it can't be.
    /// </summary>
    private double UserRouteNm(RunwayEnd r, V2 u)
    {
        if (_userRoute.TryGetValue(r, out var c) && Time - c.at < 10) return c.nm;
        double nmOut;
        _routeLimits = new();
        try { nmOut = RouteNm(r, u); } catch { nmOut = double.NaN; }
        _userRoute[r] = (Time, nmOut);
        _userLimits[r] = double.IsNaN(nmOut) ? new() : _routeLimits;
        return nmOut;
    }

    private double RouteNm(RunwayEnd r, V2 u)
    {
        var nm = Geo2.MPerNm;
        var pts = new List<V2> { u };
        var sn = UserStar ?? "";
        var star = sn.Length == 0 ? null : Apt.Data.Arrivals.FirstOrDefault(a => a.Name.Equals(sn, StringComparison.OrdinalIgnoreCase))
            ?? Apt.Data.Arrivals.FirstOrDefault(a => AirportRules.Base(a.Name) == AirportRules.Base(sn));
        if (star is not null)
        {
            var legs = new List<ProcedureLeg>();
            if (UserStarFrom is { Length: > 0 } fr && star.EnrouteTransitions.FirstOrDefault(t => t.Name.Equals(fr, StringComparison.OrdinalIgnoreCase)) is { } tr) legs.AddRange(tr.Legs);
            legs.AddRange(star.Legs);
            if (star.RunwayTransitions.FirstOrDefault(t => t.Name == r.Ident) is { } rt) legs.AddRange(rt.Legs);
            var spA = Apt.LegsToPoints(legs, u, Math.Max(UserAltFt, 3000), out _);
            _lastUserStarPts = spA;
            var sp = spA.Select(p => p.P).ToList();
            // Off the STAR (more than 3 nm from any of its legs): it no longer says where the user goes — direct to the
            // final instead (the caller's fallback).
            {
                var dmin = double.MaxValue;
                for (var i = 1; i < sp.Count; i++) dmin = Math.Min(dmin, DistToSegment(u, sp[i - 1], sp[i]));
                // Still short of the STAR, heading for its start (user, 13 Dec, KORD–KSEA: GLASR3 counted only once within
                // 3 nm of it): straight to its first fix, then along it — the filed route from the start.
                var shortOfIt = sp.Count >= 2 && (u - r.Threshold).Length > (sp[0] - r.Threshold).Length + 5 * nm
                    && Math.Abs(Geo2.Diff(UserTrack, (sp[0] - u).Bearing)) < 60;
                if (sp.Count >= 2 && dmin > 3 * nm && !shortOfIt) return double.NaN;
            }
            // Where real traffic leaves this STAR, and the way it flies on from there (21 Nov, KORD: the user on WYNDE3
            // counted along its legs past PAPPI that real arrivals never fly — "vectors after PAPPI", real tracks off it
            // at WYNDE — put number 2 behind AMZ3838 150 nm out while the user was 40 nm out).
            if (RealWayForUser(r, sn, spA) is { } rw)
            {
                var (cut, way) = rw;
                var tail = new List<V2>();
                var k0r = Enumerable.Range(0, Math.Min(cut + 1, sp.Count)).FirstOrDefault(Ahead, -1);
                if (k0r >= 0) { tail.AddRange(sp.Skip(k0r).Take(cut - k0r + 1)); tail.AddRange(way); }
                else
                {
                    // Already past where real traffic turns off: from the nearest point of the real way on.
                    var j = 0; var bd = double.MaxValue;
                    for (var q = 0; q < way.Count; q++) { var d = (way[q] - u).Length; if (d < bd) { bd = d; j = q; } }
                    tail.AddRange(way.Skip(j + 1));
                }
                if (tail.Count > 0)
                {
                    pts.AddRange(tail);
                    _routeLimits = LimitsAlong(pts, spA, r.Threshold);
                    double l2 = 0;
                    for (var i = 1; i < pts.Count; i++) l2 += (pts[i] - pts[i - 1]).Length;
                    return (l2 + (pts[^1] - r.Threshold).Length) / nm;
                }
            }
            // From the first fix still ahead of the user (not behind them on the way in, nor one to turn back to).
            bool Ahead(int k)
            {
                var p = sp[k];
                if (p.Length > u.Length + 5 * nm) return false;
                var to = p - u;
                if (to.Length < 2 * nm) return k + 1 >= sp.Count;
                if (Math.Abs(Geo2.Diff(to.Bearing, (new V2(0, 0) - u).Bearing)) > 90) return false;
                if (k + 1 >= sp.Count) return true;
                var outb = sp[k + 1] - p;
                return outb.Length < 1 || Math.Abs(Geo2.Diff(to.Bearing, outb.Bearing)) <= 90;
            }
            var k0 = Enumerable.Range(0, sp.Count).FirstOrDefault(Ahead, -1);
            if (k0 >= 0)
            {
                sp = sp.Skip(k0).ToList();
                var near = sp.FindIndex(p => p.Length < 8 * nm);
                if (near >= 0) sp = sp.Take(near).ToList();
                pts.AddRange(sp);
            }
        }
        pts.AddRange(Vectors(pts[^1], r, ShapeFor(r, fixedJoin: 11)));
        if (star is not null) _routeLimits = LimitsAlong(pts, _lastUserStarPts, r.Threshold);
        double len = 0;
        for (var i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length;
        len += (pts[^1] - r.Threshold).Length;
        _userWayPts = pts.Concat(new[] { r.Threshold }).ToList();
        return len / nm;
    }

    /// <summary>The user's predicted way in as points from where they are (the last one worked out).</summary>
    private List<V2> _userWayPts = new();

    /// <summary>
    /// The aircraft the user is really following before the landing sequence (user, 10 Dec: "should always reference
    /// the traffic I'm following before my sequence — just because he's not landing my runway doesn't mean I can't crash
    /// into him on the STAR"; the notice had named DAL2513 100 nm ahead while UAL2426 was 6 nm away): the nearest aircraft
    /// ahead of the user along their predicted way — on it now (within 3 nm of it, going the same way), or one of LAIA's
    /// whose own way joins it ahead (a merge) — whatever runway or airport it's going to, and how far ahead along the
    /// way it is (at a merge: how much sooner it gets there, in nm at the user's speed). Null if nobody within 80 nm.
    /// </summary>
    private (string cs, string type, double nm, bool merging, double vert)? RouteLeader()
    {
        if (UserPos is not { } u || _userWayPts.Count < 2) return null;
        var nm = Geo2.MPerNm;
        var way = _userWayPts;
        var cum = new double[way.Count];
        for (var i = 1; i < way.Count; i++) cum[i] = cum[i - 1] + (way[i] - way[i - 1]).Length;
        (double s, double off, double dir) Project(V2 p)
        {
            var bs = double.NaN; var bo = double.MaxValue; var bd = 0.0;
            for (var i = 1; i < way.Count; i++)
            {
                var a = way[i - 1]; var b = way[i]; var ab = b - a; var L = ab.Length;
                if (L < 1) continue;
                var t = Math.Clamp(((p - a).X * ab.X + (p - a).Y * ab.Y) / (L * L), 0, 1);
                var q = a + ab * t; var o = (p - q).Length;
                if (o < bo) { bo = o; bs = cum[i - 1] + L * t; bd = ab.Bearing; }
            }
            return (bs, bo, bd);
        }
        var all = new List<(string cs, string type, double nm, bool merging, double vert, V2 p)>();
        void Consider(string cs, string type, V2 p, double alt, double track, IReadOnlyList<V2>? theirWay, double theirS)
        {
            if ((p - u).Length > 80 * nm) return;
            var (sp, off, dir) = Project(p);
            if (off < 3 * nm && sp > 0.5 * nm && Math.Abs(Geo2.Diff(dir, track)) < 60)
            {
                all.Add((cs, type, sp / nm, false, alt - UserAltFt, p));
                return;
            }
            // A merge: their own way comes within 2 nm of the user's ahead — how much sooner they're there.
            if (theirWay is null) return;
            var run = 0.0;
            for (var i = 1; i < theirWay.Count; i++)
            {
                run += (theirWay[i] - theirWay[i - 1]).Length;
                if (run < theirS) continue;
                var (sm, om, dm) = Project(theirWay[i]);
                if (om < 2 * nm && sm > 1 * nm && Math.Abs(Geo2.Diff(dm, (theirWay[i] - theirWay[i - 1]).Bearing)) < 60)
                {
                    var lead = (sm - (run - theirS)) / nm;   // > 0: they're there first by that many nm of the user's way
                    all.Add((cs, type, lead, true, alt - UserAltFt, p));
                    return;
                }
                if (run - theirS > 120 * nm) return;
            }
        }
        var behindYou = new HashSet<string>();
        foreach (var o in Flights)
        {
            if (o == UserArr || o.Done || o.OnGround || o.Kind != "arrival" || o.Path is null) continue;
            if (o.BehindUser) behindYou.Add(o.Callsign);
            Consider(o.Callsign, o.Type, o.Pos, o.AltFt, o.Heading, o.Path.Points, o.S);
        }
        foreach (var o in Others)
            if (o.Phase is not ("parked" or "taxi" or "ground") && o.AltFt > 500) Consider(o.Callsign, o.Airport, o.Pos, o.AltFt, o.Track, null, 0);
        // Matching the landing order and steady (user, 13 Dec, KORD–KSEA: the notice swapped between ASA1593 and QXE2016
        // every few seconds — QXE2016 "merging about 0 nm ahead of you", level with the user — and named QXE2016 the same
        // second it was put behind the user): never one the order puts behind the user; only one clearly ahead (more than
        // 5 nm — level with the user is merging traffic, given one traffic call instead); and once named, kept until it
        // lands, leaves the user's way or the order changes.
        const double TieNm = 5;
        var ok = all.Where(c => !behindYou.Contains(c.cs) && c.nm > TieNm).ToList();
        // Traffic joining the user's arrival from another way, close at the merge (user, 24 Dec: "I don't need those notices
        // unless my STAR merges with another STAR, and if the merge is going to be spaced more than 10 miles apart... I don't
        // think the user will care"): within 10 nm of the user where the ways meet, ahead or behind.
        _closeMerging = all.Where(c => c.merging && Math.Abs(c.nm) <= MergeCallNm).Select(c => (c.cs, c.type, c.vert, c.p, c.nm)).ToList();
        (string cs, string type, double nm, bool merging, double vert, V2 p)? pick = null;
        if (_leaderCs is { } prev && ok.FirstOrDefault(c => c.cs == prev) is { cs: not null } keep) pick = keep;
        else if (ok.Count > 0) pick = ok.MinBy(c => c.nm);
        if (pick is not { } b) { _leaderCs = null; return null; }
        _leaderCs = b.cs;
        return (b.cs, b.type, b.nm, b.merging, b.vert);
    }
    private string? _leaderCs;
    private const double MergeCallNm = 10;
    private List<(string cs, string type, double vert, V2 p, double lead)> _closeMerging = new();
    private readonly Dictionary<string, (double at, string text, bool ahead)> _mergeCalled = new();

    private readonly Dictionary<string, (double at, (V2 at, List<V2> way)? res)> _userWay = new();

    /// <summary>The real way in off the user's STAR for this runway (cached 10 minutes): the quiet fan track (as an
    /// arrival with nothing to lose gets), else from the first point back from the STAR's end that real arrivals passed.</summary>
    private (int cut, List<V2> way)? RealWayForUser(RunwayEnd r, string star, List<AirPoint> spA)
    {
        var key = r.Ident + "|" + star;
        // The turn-off kept as a point and found again in this STAR's points (their number changes with where the user is).
        (int cut, List<V2> way)? Here((V2 at, List<V2> way)? x)
        {
            if (x is not { } v) return null;
            var k = 0; var bd = double.MaxValue;
            for (var i = 0; i < spA.Count; i++) { var d = (spA[i].P - v.at).Length; if (d < bd) { bd = d; k = i; } }
            return bd < 500 ? (k, v.way) : null;
        }
        if (_userWay.TryGetValue(key, out var c) && Time - c.at < 600) return Here(c.res);
        (int cut, List<V2> way)? res = null;
        if (spA.Count >= 2 && RealFan(r, spA) is { Count: >= 3 } fan)
        {
            var t = fan[Math.Clamp(_fanQuiet, 0, fan.Count - 1)];
            res = (t.cut, t.pts);
        }
        else
            for (var k = spA.Count - 1; k >= 0 && res is null; k--)
            {
                var dir = k == spA.Count - 1 ? double.NaN : k > 0 ? (spA[k].P - spA[k - 1].P).Bearing : (spA[1].P - spA[0].P).Bearing;
                if (DirectionTrack(r, spA[k].P, dir) is { } dt) res = (k, dt);
            }
        _userWay[key] = (Time, res is { } rr ? (spA[rr.cut].P, rr.way) : null);
        return res;
    }

    /// <summary>
    /// Seconds to the threshold at about the speeds the user will fly, from their groundspeed now: that speed beyond
    /// 100 nm (cruise), at most 330 kt from 100 to 40 nm (the descent), 260 from 40 to 20 (250 below 10,000 ft), 210
    /// inside 20 nm, 180 inside 12, the approach speed inside 6. (Until 16 Nov far out was capped at 320 kt, which put
    /// a user cruising at 480 kt minutes later than they'd be.)
    /// </summary>
    private double UserEtaSec(double nm) => UserEtaSec(nm, 1.0);

    /// <summary>
    /// The same, with the user's speed beyond 20 nm scaled (a speed to suggest: 0.95 is 5 % slower), and the published
    /// speed limits on their way in flown where they are lower (user, 24 Nov: "see if the restrictions on the STAR are
    /// enough" — the STAR's "max 250" or "at 230" spaces arrivals by itself, so it's counted before any advice).
    /// </summary>
    private double UserEtaSec(double nm, double scale)
    {
        // At the speeds he flies, under the published limits still ahead on his way, in the wind (UserChart.cs, 31 Dec).
        var rwy = UserArr?.Rwy ?? _expected;
        var limits = rwy is not null && _userLimits.TryGetValue(rwy, out var ul) ? ul : null;
        return PilotEtaSec(nm, _userWayPts, limits, rwy, scale);
    }

    /// <summary>
    /// The runway and approach the user can expect here, from as soon as this destination is prepared ahead (300 nm;
    /// user, 16 Nov: "to allow the user to configure arriving runway and approach sooner"): the landing runway on their
    /// side of the field, kept while it's in use, and its approach. The runway they're given at 80 nm is this one if
    /// it's still in use.
    /// </summary>
    public string? ExpectedRunway { get; private set; }
    public string? ExpectedApproach { get; private set; }
    private RunwayEnd? _expected;
    private string _expectedFor = ""; private double _expectedAt = -1e9;
    /// <summary>The user's landing runway is given this far out, before they start down (user, 1 Jan: it was set at take-off, 1,225 nm out). Further out it's only
    /// what to expect: it follows the ATIS, their STAR and the traffic, and none of that is their one change.</summary>
    private const double UserRwyGivenNm = 150;
    private bool _userRwyGiven; private RunwayEnd? _userOther; private double _userOtherAt;
    internal bool UserRunwayGiven => _userRwyGiven;

    /// <summary>
    /// The user's landing runway, chosen as an AI arrival's is (user, 5 Dec, KMSP: "why was i assigned 12R instead of 12L
    /// as my STAR goes right into 12L?" — real BAINY4 arrivals: 12L 42%, 12R 12%; the user's had been the shortest flying
    /// distance from where they were): the runways their STAR serves, the airport's published rule for it, then the one
    /// real arrivals on that STAR (or from that direction) land on most; the shortest flying distance only to break a tie
    /// or with nothing learned. No queue balancing: the user gets no priority, and none against them either.
    /// </summary>
    private RunwayEnd UserRunwayChoice(List<RunwayEnd> arrs, V2 u)
    {
        if (arrs.Count == 1) return arrs[0];
        var serving = arrs;
        var star = UserStar is { Length: > 0 } sn ? Apt.Data.Arrivals.FirstOrDefault(a => a.Name.Equals(sn, StringComparison.OrdinalIgnoreCase)) : null;
        if (star is not null && arrs.Where(r => ServesStar(star, r)).ToList() is { Count: > 0 } s2) serving = s2;
        if (star is not null && Rules?.ForStar(star.Name, LocalMinuteNow) is { } rule && serving.Where(r => rule.Runways.Contains(r.Ident)).ToList() is { Count: > 0 } ruled) serving = ruled;
        if (serving.Count == 1) return serving[0];
        double? brg = star is not null && EntryFix(star, null) is { } ef ? Apt.Map.ToXY(ef.Lat, ef.Lon).Bearing : u.Bearing;
        if (RealWeights(serving, star?.Name, brg, UserCallsign.Length >= 4 ? UserCallsign : null) is { } w && w.Values.Sum() > 0)
        {
            var main = serving.OrderByDescending(r => w.GetValueOrDefault(r)).ThenBy(r => UserTrackNm(r, u)).First();
            // The line for each counts too (user, 1 Jan): those landing in the 10 minutes before him. Another runway real flights on his way use
            // (one in ten or more) when its line is 3 or more shorter; kept until the lines are level again.
            if (UserArr is { EtaSec: > 0 } me)
            {
                int Line(RunwayEnd r) => Flights.Count(o => o.Kind == "arrival" && !o.Done && !o.OnGround && o.Rwy?.Runway == r.Runway && o.EtaSec > 0 && o.EtaSec < me.EtaSec && o.EtaSec > me.EtaSec - 600);
                var tot = w.Values.Sum();
                var alt = serving.Where(r => r != main && w.GetValueOrDefault(r) >= 0.1 * tot).OrderBy(Line).ThenByDescending(r => w.GetValueOrDefault(r)).FirstOrDefault();
                if (alt is not null && Line(main) - Line(alt) >= (_expected == alt ? 1 : 3)) return alt;
            }
            return main;
        }
        return serving.OrderBy(r => UserTrackNm(r, u)).First();
    }

    private void UpdateExpected()
    {
        if (UserPos is not { } u || UserOnGround || UserDestination is not { Length: > 0 } d || !d.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase))
        { _expected = null; ExpectedRunway = ExpectedApproach = null; return; }
        var arrs = ArrRwys.Count > 0 ? ArrRwys : ArrRwy is null ? new List<RunwayEnd>() : new() { ArrRwy };
        // Chosen again whenever the runways in use change, until the user is given one (5 Dec, KMSP: picked 2 s before
        // the ATIS came in, when 12R alone was in use by the wind, and kept once the ATIS said 12R and 12L).
        var inUse = string.Join(",", arrs.Select(r => r.Ident));
        if (_userRwyGiven && UserArr?.Rwy is { } given) _expected = given;
        // Until then looked at again every 5 minutes.
        else if (_expected is null || !arrs.Contains(_expected) || inUse != _expectedFor || Time - _expectedAt > 300) { _expectedAt = Time; _expected = arrs.Count == 0 ? null : UserRunwayChoice(arrs, u); }
        _expectedFor = inUse;
        ExpectedRunway = _expected?.Ident;
        ExpectedApproach = _expected is null ? null : ApproachFor(_expected) is { } a ? ApproachLabel(a) : "vectors to final";
    }

    /// <summary>Called every step before the sequencing: keeps the user's place in the arrival sequence.</summary>
    private double _userEtaAbs = double.NaN, _userEtaJumpAt = double.NaN, _userEtaSeen;

    private void UpdateUserArrival()
    {
        UpdateExpected();
        // The user's landing, logged like LAIA's own (user, 10 Dec: so every review can check the user's spacing too).
        if (UserOnGround && UserArr is { Rwy: { } lr } la && UserPos is { } lu && Math.Abs(lr.Offset(lu)) < lr.WidthM && lr.Along(lu) is > -100 && lr.Along(lu) < lr.LengthM)
        {
            var before = RecentLandings.Where(x => x.rwy == lr.Runway && x.f != la).LastOrDefault();
            var next = Flights.Where(o => o.Kind == "arrival" && !o.Done && !o.OnGround && o.Rwy?.Runway == lr.Runway && o.Path is not null)
                .OrderBy(o => o.ThrS - o.S).FirstOrDefault();
            var gapTxt = before.cs is null ? "nobody landed on it before you here" :
                $"{Time - before.t:0} s behind {before.cs} (needed {ThresholdGapNeeded(before.f, la, forDepartures: false):0})";
            Log($"{la.Callsign} (you): landed runway {lr.Ident} — {gapTxt}; next behind you: {(next is null ? "nobody" : $"{next.Callsign} ({(next.ThrS - next.S) / Geo2.MPerNm:0.0} nm out)")}");
        }
        if (!UserArriving() || UserPos is not { } u)
        {
            if (UserArr is not null) foreach (var o in Flights) { o.BehindUser = false; o.UserSideKnown = false; o.UserSwapSince = double.NaN; }
            _userInSeq = false;
            UserArr = null; Sequence = null; _userSlot = double.NaN; _userEtaAbs = double.NaN; _userNmSm = double.NaN; _etaSamples.Clear(); _seqSig = ""; _userRwyChanges = 0; _userRwyGiven = false; _userHoldLogged = false; return;
        }
        var arrs = ArrRwys.Count > 0 ? ArrRwys : ArrRwy is null ? new List<RunwayEnd>() : new() { ArrRwy };
        if (arrs.Count == 0) return;
        var f = UserArr ??= new Flight
        {
            Id = "user", Callsign = UserCallsign.Length > 0 ? UserCallsign : "you", Airline = "", Type = UserType.Length > 0 ? UserType : "A320",
            Kind = "arrival", P = Perf.For(UserType.Length > 0 ? UserType : "A320"),
        };
        // The runway: given once, on the user's side of the field. Changed at most once, and never below 10,000 ft
        // (user, 13 Nov: changed "at the last moment … no more than one runway change and never below 10000ft"):
        // otherwise the user keeps it even if the airport has stopped landing there, and LAIA's traffic works around them.
        if (!_userRwyGiven || f.Rwy is null)
        {
            var exp = _expected is { } ex && arrs.Contains(ex) ? ex : UserRunwayChoice(arrs, u);
            if (f.Rwy is { } had && had != exp)
            {
                Log($"{f.Callsign} (you): expect {exp.Ident} now, not {had.Ident} ({u.Length / Geo2.MPerNm:0} nm out; not given yet)");
                _userSlot = double.NaN; _userNmSm = double.NaN;
            }
            f.Rwy = exp;
            if (u.Length < UserRwyGivenNm * Geo2.MPerNm) { _userRwyGiven = true; Log($"{f.Callsign} (you): runway {exp.Ident} given, {u.Length / Geo2.MPerNm:0} nm out"); }
        }
        else if (!arrs.Contains(f.Rwy) && UserAltFt >= 10000 && _userRwyChanges < 1)
        {
            var old = f.Rwy;
            f.Rwy = UserRunwayChoice(arrs, u);
            _userRwyChanges++;
            _userSlot = double.NaN;
            Log($"{f.Callsign} (you): runway changed from {old.Ident} to {f.Rwy.Ident} (the only change; none below 10,000 ft)");
        }
        // Plainly on another runway's final (20 s on its line): that's where he's landing, and the traffic there and behind him goes by it (1 Jan replay, KLAX:
        // given 24R, flew the 25s, and the 25L traffic was spaced as if he weren't there).
        {
            var on = Apt.Ends.Where(r => r.Along(u) is var al && al < -0.5 * Geo2.MPerNm && al > -12 * Geo2.MPerNm && Math.Abs(r.Offset(u)) < 0.12 * Geo2.MPerNm && Math.Abs(Geo2.Diff(UserTrack, r.Heading)) < 8)
                .OrderBy(r => Math.Abs(r.Offset(u))).FirstOrDefault();
            if (on is null || on.Runway == f.Rwy!.Runway) _userOther = null;
            else if (_userOther != on) { _userOther = on; _userOtherAt = Time; }
            else if (Time - _userOtherAt >= 20)
            {
                Log($"{f.Callsign} (you): on the final to {on.Ident}, not {f.Rwy.Ident} — landing {on.Ident} from here");
                f.Rwy = on; _userOther = null; _userSlot = double.NaN; _userNmSm = double.NaN;
                foreach (var o in Flights) { o.BehindUser = false; o.UserSideKnown = false; o.UserSwapSince = double.NaN; }
            }
        }
        f.OnGround = false; f.Gear = false;
        f.Pos = u; f.AltFt = UserAltFt; f.Gs = UserGs; f.Ias = Math.Min(UserGs, 250); f.Heading = UserTrack;
        f.SetPhase("arriving", Time);
        // Miles and minutes to go from the real average (13 Dec, KORD–KSEA: switching between the real lanes and "straight to
        // an 11-nm final" moved the user's miles to go by ~30 nm at a time; a "learn how you fly" multiplier, fed by those
        // jumps, hit its 1.4 limit and made 36.5 minutes 47.5 at the same 204 nm — it's gone). On the final, the
        // straight measure; otherwise the real flights near the user; the old measures as logged fallbacks.
        var nmTrack = UserTrackNm(f.Rwy, u);
        double nmRaw = nmTrack, raw;
        if (UserNmHow == "over the runway") raw = UserEtaSec(nmTrack);
        else if (UserNmHow == "on the final")
        {
            // On the final the miles are exact; the minutes at the speeds he flies it.
            _userWayPts = new List<V2> { u, f.Rwy.Threshold };
            raw = UserEtaSec(nmTrack);
        }
        else if (UserNmHow.EndsWith("your chart")) raw = UserEtaSec(nmTrack);
        else if (UserRealToGo(f.Rwy, u) is not { } real) raw = UserEtaSec(nmTrack);
        else { nmRaw = real.nm; raw = real.sec; UserNmHow = real.how; }
        // No jumps: a reading can move the miles only by about what could be flown since the last; more than 2 nm (or
        // 30 s) off that is eased in over a minute (and a near-zero drop or a big leap never lands at once).
        var nm = nmRaw;
        if (!double.IsNaN(_userNmSm) && Time - _userNmAt < 30)
        {
            var dt = Math.Max(0, Time - _userNmAt);
            var expect = Math.Max(0, _userNmSm - Math.Max(UserGs, 0) * dt / 3600);
            var dev = nmRaw - expect;
            nm = Math.Abs(dev) <= 2 ? nmRaw : expect + dev * Math.Min(1, dt / 60);
            var expSec = _userSecSm - dt;
            var devS = raw - expSec;
            raw = Math.Abs(devS) <= 30 ? raw : expSec + devS * Math.Min(1, dt / 60);
            if (Math.Abs(dev) > 5 && Time - _userJumpLogged > 60)
            {
                _userJumpLogged = Time;
                Log($"{f.Callsign} (you): a reading of {nmRaw:0} flying nm ({UserNmHow}) against {expect:0} expected — eased in over a minute, not taken at once");
            }
        }
        nm = Math.Max(0, nm); raw = Math.Max(0, raw);
        _userNmSm = nm; _userSecSm = raw; _userNmAt = Time;
        f.ThrS = nm * Geo2.MPerNm; f.S = 0;
        f.EtaAt = Time;
        f.EtaSec = raw;
        // A jump of more than 30 s in the user's landing time counts only once it has held for 10 s (22 Nov, KMSP: on
        // final, one reading put the user minutes later — behind SWA4367 — and its downwind was stretched 12 nm for it).
        var etaAbs = Time + f.EtaSec;
        if (double.IsNaN(_userEtaAbs) || Math.Abs(etaAbs - _userEtaAbs) <= 30 + (Time - _userEtaSeen)) { _userEtaAbs = etaAbs; _userEtaJumpAt = double.NaN; }
        else if (double.IsNaN(_userEtaJumpAt)) _userEtaJumpAt = Time;
        else if (Time - _userEtaJumpAt >= 10) { _userEtaAbs = etaAbs; _userEtaJumpAt = double.NaN; }
        _userEtaSeen = Time;
        f.EtaSec = _userEtaAbs - Time;
        // Behind another and still to turn in: no sooner than the room behind that one lets them (1 Jan, KRSW: turned in 14 nm out behind DAL1225 where the
        // chart's 10.5 was counted on, 81 s later than said).
        if (nm < 45 && UserNmHow != "on the final" && f.LeaderCs is { Length: > 0 } lcs && Flights.FirstOrDefault(o => o.Callsign == lcs && o.Kind == "arrival" && !o.Done && !o.OnGround && !o.BehindUser && !o.Rejoin && !o.WentAround && o.Rwy?.Runway == f.Rwy.Runway) is { EtaSec: > 0 } ldr)
            f.EtaSec = Math.Max(f.EtaSec, ldr.EtaSec + ThresholdGapNeeded(ldr, f, forDepartures: false));
        if (f.EtaSec < 60 && f.Rwy is { } sr && Math.Abs(sr.Offset(u)) < 0.3 * Geo2.MPerNm && sr.Along(u) < sr.LengthM && Math.Abs(Geo2.Diff(UserTrack, sr.Heading)) < 25) _userShortAt = Time;
        // The planned slot follows the user smoothly (closing any difference over 15 s with a time constant of about
        // 45 s), so the aircraft around them adjust with speed while there's time — instead of the slot holding still
        // until the user was 90 s off it and then jumping (the old way).
        var eta = Time + f.EtaSec;
        var rawAbs = Time + raw;
        if (double.IsNaN(_userSlot)) { _userSlot = eta; _userSlotRaw = rawAbs; _userReplanned = false; _userSlotAt = Time; _userOffSince = double.NaN; }
        // Held like LAIA's own arrivals (user, 10 Dec, BGR–ORD: held from 150 nm on a wrong estimate, moved only when 2+
        // minutes off for a whole minute — at 21:37, 30 nm out): the place follows the user's predicted time until 60
        // flying miles or the landing sequence; then it's kept, and moved as soon as they clearly can't make it.
        else if (nm > 60 && !_userInSeq)
        {
            var diff = eta - _userSlot;
            var step = Math.Min(1, (Time - _userSlotAt) / 45);
            if (Math.Abs(diff) > 15) _userSlot += diff * step;
            _userSlotRaw = rawAbs;
            _userReplanned = false; _userOffSince = double.NaN;
        }
        else
        {
            // Within 150 nm the user's place holds while they fly it (user, 23 Nov, KBOS: "I did try to keep the
            // sequence, slowing myself to keep adequate spacing behind the JBU. But when I slowed down it changed my
            // sequence to the SWA behind me and the SWA sped up super fast"): slowing or speeding up to keep spacing
            // is the user flying their slot, so nobody is re-sequenced for it. Only when the user is clearly off it —
            // more than 2 minutes (3 inside 30 nm: a 360, a wide turn) for over a minute — does the place move, once,
            // with a notice.
            // Off by both the learned estimate and the plain one (the learned one scales a single slow-down up to 40 %
            // more as if it were how they always fly: 3.4 min "late" for a 1-minute slow-down in the test).
            var dScaled = eta - _userSlot; var dRaw = rawAbs - _userSlotRaw;
            var diff = Math.Sign(dScaled) == Math.Sign(dRaw) ? Math.Sign(dScaled) * Math.Min(Math.Abs(dScaled), Math.Abs(dRaw)) : 0;
            var limit = 90.0;
            // Nobody ahead and running early: the held place follows the user smoothly (nothing to keep it for, and the
            // traffic behind should plan on when the user will really land).
            if (_userNoneAhead && diff < -15)
            {
                var step = Math.Min(1, (Time - _userSlotAt) / 45);
                _userSlot += (eta - _userSlot) * step; _userSlotRaw = rawAbs; _userOffSince = double.NaN;
            }
            else if (Math.Abs(diff) <= limit) _userOffSince = double.NaN;
            else if (double.IsNaN(_userOffSince)) _userOffSince = Time;
            else if (Time - _userOffSince >= 30)
            {
                Log($"{f.Callsign} (you): {Math.Abs(diff) / 60:0.0} min {(diff > 0 ? "later" : "earlier")} than your place in the sequence for 30 s — re-sequenced ({nm:0} flying nm to go, {UserNmHow})");
                _userSlot = eta; _userSlotRaw = rawAbs; _userReplanned = true; _userOffSince = double.NaN; _userResAt = Time;
            }
        }
        _userSlotAt = Time;
        f.EtaNominal = _userSlot;
        f.Frozen = true; f.FrozenSlot = _userSlot;
        // Every 30 s (user, 10 Dec: so every review can check how LAIA saw the user): flying miles to go and how they were
        // worked out, the landing estimate, the place held, and the number and who's ahead.
        if (Time - _userLogAt >= 30)
        {
            _userLogAt = Time;
            Log($"{f.Callsign} (you): {nm:0} flying nm to {f.Rwy.Ident} ({UserNmHow}); lands in {f.EtaSec / 60:0.0} min by your speed, place held for {(_userSlot - Time) / 60:0.0} min; " +
                $"number {f.Seq}{(f.LeaderCs is { Length: > 0 } ld ? $" behind {ld}" : "")}; {(u - f.Rwy.Threshold).Length / Geo2.MPerNm:0} nm from the runway at {UserAltFt:0} ft, {UserGs:0} kt");
        }
    }
    private double _userLogAt = -1e9;

    /// <summary>In the last minute and a quarter: an aircraft on the runway he's landing on that won't be off it (or away) as he gets there; null when clear.</summary>
    internal string? UserRunwayOccupied(V2 u)
    {
        if (UserOnGround || UserArr is not { Rwy: { } r } me || double.IsNaN(me.EtaSec) || me.EtaSec > 75 || !UserLandingNow(u) || r.Along(u) > 0) return null;
        foreach (var o in Flights)
        {
            if (o.Done || !o.OnGround || !(o.OnRunway == r.Runway || (o.Rwy?.Runway == r.Runway && o.Phase is "lining up" or "lined up" or "takeoff roll"))) continue;
            var (sec, what) = o.Phase switch
            {
                "lining up" => (LineUpSec(o) * 0.5 + TimeToClearForArrival(o), "lining up on it"),
                "lined up" => (TimeToClearForArrival(o) + 3, "lined up on it"),
                "takeoff roll" => (o.Gs > 70 ? 0 : TimeToClearForArrival(o), "starting its take-off"),
                "landing roll" => (TimeToClear(o), "still on it after landing"),
                _ => (o.Gs < 2 ? 30.0 : 12, "crossing it"),
            };
            if (sec + 5 < me.EtaSec) continue;
            return $"Runway {r.Ident} occupied: {o.Callsign} ({o.Type}) is {what} — {(me.EtaSec < 35 ? "go around if it isn't clear" : "be ready to go around")}";
        }
        return null;
    }

    /// <summary>After the sequencing: the user's number and who's either side, for the notice.</summary>
    private void DescribeUserSequence(List<Flight> ordered)
    {
        if (UserArr is not { } me || UserPos is not { } u) return;
        var i = ordered.IndexOf(me);
        if (i < 0) return;
        var ahead = i > 0 ? ordered[i - 1] : null;
        var behind = i + 1 < ordered.Count ? ordered[i + 1] : null;
        // Never told to follow one that isn't in front of him (user, 31 Dec): near the field, one behind his wings is skipped for the
        // next one that is in front, or nobody; the order itself catches up within seconds (UserAmongArrivals).
        if (me.ThrS / Geo2.MPerNm < 45)
            for (var k = i - 1; ahead is not null; k--)
            {
                var v0 = ahead.Pos - u;
                var onFinalAhead = ahead.Rwy is { } afr && Math.Abs(afr.Offset(ahead.Pos)) < 0.6 * Geo2.MPerNm && afr.Along(ahead.Pos) > afr.Along(u) && Math.Abs(Geo2.Diff(ahead.Heading, afr.Heading)) < 30;
                if (onFinalAhead || Math.Abs(Geo2.Diff(v0.Bearing, UserTrack)) < 95 || v0.Length < 0.1 * Geo2.MPerNm) break;
                ahead = k > 0 ? ordered[k - 1] : null;
            }
        string? Where(Flight o)
        {
            var v = o.Pos - u;
            var clock = (int)Math.Round(Geo2.Norm(v.Bearing - UserTrack) / 30) % 12;
            return $"{(clock == 0 ? 12 : clock)} o'clock, {v.Length / Geo2.MPerNm:0} nm, {Math.Round(o.AltFt / 100) * 100:N0} ft{(clock is >= 4 and <= 8 && LinedUp(o) ? ", already on the final while you're still to turn in" : "")}";
        }
        // A new sequence when the plan was re-made for the user, or their number or neighbours changed (once settled:
        // the first 10 s after they join are the sequence taking shape).
        // Moving up because the aircraft ahead landed isn't a new sequence (user, 13 Nov: "re-sequenced me several
        // times" — it was mostly 5, 4, 3, 2, 1 as the ones ahead landed): only a different runway, or someone put in
        // ahead of or behind the user while the one before is still coming in.
        var parts = _seqSig.Split('|');
        // Only a change of runway or neighbours (21 Nov: "number 1 for 28C, between nobody and nobody" ten times in 15
        // minutes as the user's estimate drifted from the slot with no one around).
        var changed = false;
        var rwyChanged = false;
        if (_seqSig.Length > 0 && Time - _seqSince > 10)
        {
            bool StillThere(string id) => id.Length > 0 && ordered.Any(o => o.Id == id);
            if (parts[0] != me.Rwy!.Ident) { changed = true; rwyChanged = true; }
            // Someone put in ahead (the one that was ahead is still coming in, or the user was number 1), or behind.
            if (parts[1] != (ahead?.Id ?? "") && (StillThere(parts[1]) || (parts[1].Length == 0 && ahead is not null))) changed = true;
            if (parts[2] != (behind?.Id ?? "") && StillThere(parts[2])) changed = true;
        }
        if (_seqSig.Length == 0) _seqSince = Time;
        _seqSig = $"{me.Rwy!.Ident}|{ahead?.Id}|{behind?.Id}";
        // New neighbours are announced once they've held for 45 s (21 Nov, KATL: "new sequence" 15 times in 34 minutes as
        // the user's estimate swung and the neighbours either side changed every minute or two); a new runway at once.
        if (changed && !rwyChanged) { _pendSig = _seqSig; _pendSince = Time; changed = false; }
        else if (_pendSig.Length > 0)
        {
            if (_pendSig != _seqSig) _pendSig = "";
            else if (Time - _pendSince >= 45) { changed = true; _pendSig = ""; }
        }
        _userReplanned = false;
        var logNow = changed && Time >= _seqNewUntil;
        if (changed) _seqNewUntil = Time + 30;
        changed |= Time < _seqNewUntil;
        // Something to fly to, worked out rather than guessed (user, 24 Nov: "LAIA is literally a computer... can't it
        // calculate based on the speeds and distances of the aircraft and see if speeds are even needed"): both aircraft
        // predicted to the threshold along their flying miles at the speeds each will fly — the published limits on the
        // way in, 250 kt below 10,000 ft, the approach, the winds — and the gap that gives compared with the gap needed.
        // Enough already (or more than enough: the traffic behind adjusts, not the user): no speed. Too close: the
        // smallest change beyond 20 nm that makes it, and only when it's 10 kt or more — as a Mach number at cruise (above
        // about FL280), with the speed to fly in the descent after it.
        string? advice = null; string? advKey = null; _userSlowSlack = 0;
        var toGoNm = me.ThrS / Geo2.MPerNm;
        // Before the arrival — beyond 150 flying miles, above FL240 and not yet descending — the landing order is only
        // shown, not flown (user, 25 Nov: "separation should be between me and the aircraft around me before my sequence
        // to the runway"): the aircraft around the user are kept apart en route (and the user asked in the notices when one
        // catches them up); any delay for the runway is said once as minutes to expect, absorbed later.
        // The same point LAIA's own arrivals join the landing sequence (user, 26 Nov): within 40 nm of the runway's
        // approach end and at or below 8,000 ft above the field — kept once reached.
        var dThr = me.Rwy is { } mr ? (u - mr.Threshold).Length / Geo2.MPerNm : double.PositiveInfinity;
        if (dThr <= 40 && UserAltFt <= Apt.ElevationFt + 8050) _userInSeq = true;
        var onArrival = _userInSeq;
        // The aircraft ahead of the pilot in the landing order already short of the gap at the runway (the shared picture,
        // 28 Dec, ATL–LAX: at 17:15, 200 nm out, LAIA knew he'd be 89 s behind SWA1399 against 155 needed and said nothing
        // until 40 nm): the speed is worked out and given from then — naming the one he really follows, as asked on 2 Dec.
        // Steady (29 Dec flight test, CYVR: the speed and "Follow ACA297" took turns every 10 s as the one ahead was sped up
        // and the shortfall crossed 20 s and back): once given, the speed stays until the gap is met; given again only past 20 s.
        var shortSec = ahead is not null && !double.IsNaN(ahead.EtaSec) && !double.IsNaN(me.EtaSec) && ahead.Rwy?.Runway == me.Rwy?.Runway
            ? Math.Max(ThresholdGapNeeded(ahead, me, forDepartures: false), UserSideGapSec) - (me.EtaSec - ahead.EtaSec) : double.NegativeInfinity;
        // Only in the landing sequence (user, 29 Dec: "separation noticed is only for traffic directly ahead or behind me until we are
        // closer to the approach"; "trying to plan landing orders that far out doesnt really happen irl"): further out the shared
        // picture's notice about the traffic really ahead on his way is the only speed he's given.
        var shortNow = onArrival && shortSec > (_shortWasFor == ahead?.Callsign ? 0 : 20);
        _shortWasFor = shortNow ? ahead?.Callsign : null;
        if (!onArrival && !shortNow)
        {
            // Spacing before the arrival (user, 2 Dec: "Spacing should also be considered for the aircraft in front of me
            // or at a merge, my sequence for the arrival shouldnt be considered that far out" — the notice had said "106 nm
            // behind JBU1578 on JFUND2; expect about 2 min of delay", JBU1578 the nearest on the user's own STAR, landing 17
            // min before them, while DAL626 merging from ROBUC3 landed 102 s ahead): the aircraft just ahead of the user in
            // the stream to this runway, whatever its arrival — the difference in flying miles to go is the spacing they'll
            // have where their ways meet. No runway delay until the landing sequence.
            // No "traffic you follow" before the landing sequence (user, 24 Dec: named every 2 minutes from 249 nm out, and
            // not the one he'd follow): only traffic joining his arrival within 10 nm at the merge is called (below), once.
            var bits = new List<string>();
            RouteLeader();   // works out the merging traffic
            var mit = me.Rwy is { } rr && _mit.TryGetValue(rr.Runway, out var mt) && mt.nm > 0 ? mt.nm : 0;
            if (mit > 0) bits.Add($"{mit:0} nm in trail asked into {Apt.Icao}");
            advice = bits.Count == 0 ? null : string.Join("; ", bits);
        }
        // Clearly predicted first (30 s or more; CYVR, 29 Dec: at "0 min ahead" the estimate crossed zero every 10 s and the
        // notice took turns between this and the speed).
        else if (ahead is not null && !double.IsNaN(ahead.EtaSec) && !double.IsNaN(me.EtaSec) && me.EtaSec - ahead.EtaSec < -30)
        {
            // Predicted to land before the one it's sequenced behind: the notice still follows the sequence the traffic is
            // flying (user, 10 Dec: told twice "you'll reach the runway before …" while sequenced behind RPA3662, which then
            // merged 0.7 nm from him) — the one ahead is being kept ahead (or moved behind you); you follow it.
            advice = $"follow {ahead.Callsign} — it's kept ahead of you; you're catching it, so don't speed up";
        }
        else if (ahead is not null && !double.IsNaN(ahead.EtaSec) && !double.IsNaN(me.EtaSec) && toGoNm > 8 && me.EtaSec > 120)
        {
            var need = ThresholdGapNeeded(ahead, me, forDepartures: false);
            var gapNow = me.EtaSec - ahead.EtaSec;
            var err = need - gapNow;          // > 0: too close by that many seconds
            var aheadNm = (ahead.Pos - u).Length / Geo2.MPerNm;
            if (err <= 15)
                { advKey = "good"; advice = $"your spacing behind {ahead.Callsign} is good — about {Math.Round(gapNow / 60 * 2) / 2:0.#} min behind it at the runway at the published speeds ({need / 60:0.#} needed); keep your speed"; }
            else if (UserAltFt >= 28000 && toGoNm > 25)
            {
                // At cruise, as a Mach number (found by halving the scale on their speed beyond 20 nm that loses err
                // seconds; never more than about Mach .04 below what they fly — 25 Nov: Mach .64 was asked at FL320).
                var baseT = UserEtaSec(toGoNm, 1.0);
                double lo = 0.92, hi = 1.0;
                for (var k = 0; k < 14; k++) { var mid = (lo + hi) / 2; if (UserEtaSec(toGoNm, mid) - baseT >= err) lo = mid; else hi = mid; }
                var scale = lo;
                var enough = UserEtaSec(toGoNm, scale) - baseT >= err - 5;
                var tasNow = Math.Max(150, UserGs + WindAt(UserAltFt).Headwind(UserTrack));
                var tK = Math.Max(216.65, 288.15 - 0.0019812 * UserAltFt);
                var a = 38.967854 * Math.Sqrt(tK);
                var mNow = tasNow / a; var mNew = Math.Max(Math.Round(mNow * scale, 2), Math.Min(Math.Round(mNow, 2), 0.74));
                var desc = StdSpeedAtOrBelow(Math.Max(250, 280 * scale));
                if (mNow - mNew >= 0.015) _userSlowSlack = Math.Clamp(UserEtaSec(toGoNm, scale) - baseT, 0, 120);
                if (mNow - mNew >= 0.015 && Track(mNew, true, ahead.Callsign) && (advKey = $"m:{mNew:0.00}") is { })
                    advice = Escalate(ahead, gapNow, $"reduce to Mach {mNew:.00}, then {desc:0} knots in the descent, for spacing behind {ahead.Callsign} ({aheadNm:0} nm, {gapNow / 60:0.#} min ahead at the runway, {need / 60:0.#} needed)" + (enough ? "" : " — as slow as it's worth going; LAIA keeps it from slowing early (at least 170 kt to a 5-mile final)"),
                        $"Mach {mNew:.00}");
                else { advKey = "good"; advice = $"your spacing behind {ahead.Callsign} is good — about {gapNow / 60:0.#} min ahead of you at the runway ({need / 60:0.#} needed); keep your speed"; }
            }
            else
            {
                // Realistic (user, 10 Dec: "the speed reductions have to be realistic and know that aircraft don't exactly
                // slow down on a dime"): a standard ATC speed (250, 230, 210, 190, 180, 170), never below what the aircraft
                // can fly clean there (250 above 10,000 ft; 210 beyond 20 nm, 180 beyond 12, 170 closer — the approach
                // speed only on the final), and what it gains worked out with the time it takes to slow: about 1 kt a
                // second level, half that descending. The largest one that keeps the spacing; else the slowest that's
                // realistic ("as slow as it's worth going").
                var iasNow = Wind.Cas(Math.Max(120, UserGs + WindAt(UserAltFt).Headwind(UserTrack)), UserAltFt);
                double floor = UserAltFt > 10500 ? 250 : toGoNm > 20 ? 210 : toGoNm > 12 ? 180 : 170;
                floor = Math.Max(floor, Math.Round((me.P.Vapp + 25) / 10) * 10);
                var rate = UserVs < -500 ? 0.5 : 1.0;
                var slowNm = Math.Max(0, toGoNm - 8);   // inside 8 nm the approach speeds are flown anyway
                double Gain(double kt)
                {
                    var tas0 = Wind.Tas(iasNow, UserAltFt); var tas1 = Wind.Tas(kt, UserAltFt);
                    var decT = Math.Max(0, iasNow - kt) / rate;
                    var decNm = (tas0 + tas1) / 2 * decT / 3600;
                    var flatNm = Math.Max(0, slowNm - decNm);
                    var tDec = decNm / Math.Max(60, (tas0 + tas1) / 2) * 3600;
                    var tNew = flatNm / Math.Max(60, tas1) * 3600 + tDec;
                    var tOld = slowNm / Math.Max(60, tas0) * 3600;
                    return tNew - tOld;
                }
                double? pick = null; var enough = false;
                foreach (var kt in new double[] { 280, 250, 230, 210, 190, 180, 170 })
                {
                    if (kt > iasNow - 8 || kt < floor) continue;
                    pick = kt;
                    if (Gain(kt) >= err) { enough = true; break; }
                }
                // The traffic behind is planned on the speed the user is asked to fly (user, 24 Dec, KLGA: told 180, then 170,
                // while AAL1329 behind was still timed on his faster speed — it closed to 3 nm and was sent round).
                if (pick is { } kS && iasNow > kS + 5) _userSlowSlack = Math.Clamp(Gain(kS), 0, 120);
                if (pick is { } k2 && Track(k2, false, ahead.Callsign) && (advKey = $"k:{k2:0}") is { })
                    advice = Escalate(ahead, gapNow, $"reduce speed to {k2:0} knots{(k2 <= 170 && toGoNm < 15 ? " until a 5-mile final" : "")} for spacing behind {ahead.Callsign} ({aheadNm:0} nm, {gapNow / 60:0.#} min ahead at the runway, {need / 60:0.#} needed)" + (enough ? "" : " — as slow as it's worth going here; LAIA keeps it from slowing early (at least 170 kt to a 5-mile final)"),
                        $"{k2:0} kt");
                else if (pick is null && iasNow - floor < 8 && (advKey = $"k:{floor:0}") is { })
                    advice = Escalate(ahead, gapNow, $"you're as slow as is realistic here — {gapNow / 60:0.#} min behind {ahead.Callsign} at the runway, {need / 60:0.#} needed; LAIA keeps it from slowing early (at least 170 kt to a 5-mile final)", $"{floor:0} kt");
                else { advKey = "good"; advice = $"your spacing behind {ahead.Callsign} is good — about {gapNow / 60:0.#} min ahead of you at the runway ({need / 60:0.#} needed); keep your speed"; }
            }
        }
        // One speed at a time (user, 24 Dec, KLGA: 10 notices in under a minute — "reduce speed to 180", "170 until a 5-mile
        // final", "as slow as is realistic", back and forth, as the gap sat on the line between them): a new speed (or
        // "spacing is good") replaces the one given only when it's 10 kt (Mach .02) or more different and has held 30 s;
        // a new aircraft to follow starts afresh.
        if (advice is not null && advKey is not null && ahead is not null) advice = SteadyAdvice(advKey, advice, ahead.Callsign);
        else if (ahead is null) _stKey = null;
        // Slower than real traffic flies there with one catching up behind: asked to speed up first (user, 31 Dec); the traffic is moved
        // for him after a minute without it, or at once when it's already close (_userFasterSlack: the time the traffic is still
        // planned on, below).
        _userFasterSlack = 0;
        {
            var room = ahead is null || ahead.Rwy?.Runway != me.Rwy?.Runway || double.IsNaN(ahead.EtaSec) || me.EtaSec - ahead.EtaSec > ThresholdGapNeeded(ahead, me, forDepartures: false) + 30;
            var iasMe = Wind.Cas(Math.Max(120, UserGs + WindAt(UserAltFt).Headwind(UserTrack)), UserAltFt);
            var usual = toGoNm > 30 ? 250.0 : toGoNm > 18 ? 220 : toGoNm > 10 ? 180 : 0;
            var short1 = behind is not null && behind.Rwy?.Runway == me.Rwy?.Runway && !double.IsNaN(behind.EtaSec) ? me.EtaSec + ThresholdGapNeeded(me, behind, forDepartures: false) - behind.EtaSec : 0;
            var apart = behind is null ? 99 : (behind.Pos - u).Length / Geo2.MPerNm;
            var slow = onArrival && usual > 0 && room && iasMe < usual - 20 && short1 > 15 && apart < 15;
            if (!slow) _userSlowSince = double.NaN;
            else
            {
                if (double.IsNaN(_userSlowSince)) { _userSlowSince = Time; Log($"{me.Callsign} (you): {iasMe:0} kt where {usual:0} is usual, {behind!.Callsign} {short1:0} s too close behind — asked to speed up first"); }
                if (Time - _userSlowSince < 90) advice = $"increase speed to {usual:0} knots if able — {behind!.Callsign} is catching you, {apart:0} nm behind; otherwise LAIA slows it";
                if (Time - _userSlowSince < 60 && apart > 5) _userFasterSlack = Math.Min(short1, 60);
            }
        }
        // Tight on the final (user, 10 Dec): the aircraft ahead under 4 nm away on the same runway, inside 15 nm and the
        // distance shrinking — slow to the approach speed now, and go around if it gets under 3 nm.
        if (onArrival && ahead is not null && ahead.Rwy?.Runway == me.Rwy?.Runway && toGoNm < 15)
        {
            var apart = (ahead.Pos - u).Length / Geo2.MPerNm;
            var closing = !double.IsNaN(_tightWas) && apart < _tightWas - 0.02;
            _tightWas = apart;
            // Once given, the warning stays (agreed 27 Dec, KATL: it and "reduce speed to 180" swapped every second for 13 s
            // as "closing" flickered update to update): until it's 4.5 nm or more behind, or 20 s without closing.
            if (apart < 4 && closing) _tightUntil = Time + 20;
            if (apart >= 4.5 || _tightFor != ahead.Callsign) _tightUntil = double.NaN;
            _tightFor = ahead.Callsign;
            if (!double.IsNaN(_tightUntil) && Time < _tightUntil)
                advice = $"{apart:0.0} nm behind {ahead.Callsign} and closing — slow to your approach speed now; if it gets under 3 nm, go around";
        }
        else { _tightWas = double.NaN; _tightUntil = double.NaN; }
        WatchAdvice(me);
        Sequence = new UserSequence(me.Rwy!.Ident, me.Seq, ahead?.Callsign, ahead?.Type, ahead is null || !onArrival ? null : Where(ahead),
            behind?.Callsign, behind?.Type, changed && onArrival, me.EtaSec, advice, onArrival, ahead is null ? null : WakeNote(ahead, me));
        if (logNow && onArrival) Log($"{me.Callsign} (you): new sequence — number {me.Seq} for {me.Rwy.Ident}, between {ahead?.Callsign ?? "nobody"} and {behind?.Callsign ?? "nobody"}");
    }

    /// <summary>
    /// Behind a heavy or a super (CWT A–D), what a controller says (user, 15 Dec: "I didn't realize it was a heavy, all I
    /// see is the blinking white lights ahead of me"): "a heavy Boeing 787 — caution wake turbulence, keep about 5 nm
    /// behind it" (the distance for your aircraft behind that one, 7110.65 TBL 5-5-3).
    /// </summary>
    private static string? WakeNote(Flight ahead, Flight me)
    {
        if (ahead.Wake is not ('A' or 'B' or 'C' or 'D')) return null;
        var miles = Cwt.MilesBehind(ahead.Wake, me.Wake);
        return $"{(ahead.Wake == 'A' ? "a super" : "a heavy")} {TypeWords(ahead.Type)} — caution wake turbulence, keep about {miles:0.#} nm behind it";
    }

    /// <summary>A type code in words for the notices (B788 → Boeing 787); the code itself when not known.</summary>
    internal static string TypeWords(string? t)
    {
        t = (t ?? "").ToUpperInvariant();
        string? w = t switch
        {
            _ when t.StartsWith("B78") => "Boeing 787", _ when t.StartsWith("B77") => "Boeing 777", _ when t.StartsWith("B74") => "Boeing 747",
            _ when t.StartsWith("B76") => "Boeing 767", _ when t.StartsWith("B75") => "Boeing 757", _ when t.StartsWith("A38") => "Airbus A380",
            _ when t.StartsWith("A35") => "Airbus A350", _ when t.StartsWith("A34") => "Airbus A340", _ when t.StartsWith("A33") => "Airbus A330",
            _ when t.StartsWith("A30") || t == "A310" => "Airbus A300", "MD11" => "MD-11", "DC10" => "DC-10", _ => null,
        };
        return w ?? (t.Length > 0 ? t : "aircraft");
    }

    private double _tightWas = double.NaN;
    /// <summary>Seconds the user will lose flying the speed just asked of them (until they're flying it): the traffic behind
    /// them is given that much more room.</summary>
    private double _userSlowSlack;
    /// <summary>Seconds he'd gain at the speed just asked of him: the traffic behind isn't moved for them yet (a minute).</summary>
    private double _userFasterSlack;
    private double _userSlowSince = double.NaN;

    private string? _stKey, _stText, _stFor, _stPendKey; private double _stPendSince;
    private string SteadyAdvice(string key, string text, string ahead)
    {
        static double? Num(string k) => k.StartsWith("k:") ? double.Parse(k[2..], System.Globalization.CultureInfo.InvariantCulture)
            : k.StartsWith("m:") ? double.Parse(k[2..], System.Globalization.CultureInfo.InvariantCulture) * 500 : null;   // Mach .02 ≈ 10 "kt"
        if (_stKey is null || _stFor != ahead) { _stKey = key; _stText = text; _stFor = ahead; _stPendKey = null; return text; }
        if (key == _stKey) { _stText = text; _stPendKey = null; return text; }
        if (Num(key) is { } a && Num(_stKey) is { } b && Math.Abs(a - b) < 10) { _stPendKey = null; return _stText!; }
        if (_stPendKey != key) { _stPendKey = key; _stPendSince = Time; return _stText!; }
        if (Time - _stPendSince < 30) return _stText!;
        _stKey = key; _stText = text; _stPendKey = null;
        return text;
    }
    private static double StdSpeedAtOrBelow(double kt) => new double[] { 300, 280, 250, 230, 210, 190, 180, 170 }.FirstOrDefault(x => x <= kt + 0.5, 170);

    // Stepped up (user, 10 Dec): the first notice as advice; a minute later, if the gap at the runway is still shrinking,
    // "still closing on …".
    private string _escFor = ""; private double _escAt = -1e9, _escGap = double.NaN;
    private string Escalate(Flight ahead, double gapNow, string first, string speed)
    {
        if (_escFor != ahead.Callsign) { _escFor = ahead.Callsign; _escAt = Time; _escGap = gapNow; _escSticky = false; return first; }
        // Once "still closing" is said it stays until the gap stops shrinking for a minute (28 Dec, KLAX: it and "you're as
        // slow as is realistic" took turns every half minute).
        if (Time - _escAt >= 60)
        {
            _escSticky = gapNow < _escGap - 5;
            _escAt = Time; _escGap = gapNow;
        }
        return _escSticky ? $"still closing on {ahead.Callsign} ({gapNow / 60:0.#} min ahead at the runway) — reduce to {speed} now" : first;
    }
    private bool _escSticky;

    // Speed advice watched (user, 10 Dec, option B: advice worded as a notice, one at a time; LAIA watches whether it's
    // followed and spaces around the user either way — logged, never nagging).
    private double _advVal = double.NaN, _advAt = -1e9; private bool _advMach, _advChecked = true; private string _advFor = "";
    private bool Track(double val, bool mach, string ahead)
    {
        if (double.IsNaN(_advVal) || Math.Abs(_advVal - val) > (mach ? 0.005 : 4) || _advFor != ahead)
        { _advVal = val; _advMach = mach; _advAt = Time; _advChecked = false; _advFor = ahead; }
        return true;
    }
    private void WatchAdvice(Flight me)
    {
        if (_advChecked || double.IsNaN(_advVal) || Time - _advAt < 90) return;
        _advChecked = true;
        double now;
        if (_advMach)
        {
            var tK = Math.Max(216.65, 288.15 - 0.0019812 * UserAltFt);
            var tas = Math.Max(150, UserGs + WindAt(UserAltFt).Headwind(UserTrack));
            now = tas / (38.967854 * Math.Sqrt(tK));
        }
        else now = Wind.Cas(Math.Max(150, UserGs + WindAt(UserAltFt).Headwind(UserTrack)), UserAltFt);
        var ok = _advMach ? now <= _advVal + 0.01 : now <= _advVal + 10;
        Log($"{me.Callsign} (you): speed advice {(_advMach ? $"Mach {_advVal:.00}" : $"{_advVal:0} kt")} behind {_advFor} — {(ok ? "followed" : $"not followed (about {(_advMach ? $"Mach {now:.00}" : $"{now:0} kt")} after 90 s); the traffic is spaced around you as you fly")}");
    }

    /// <summary>
    /// The user's place in the departure queue (user, 20 Nov, KLAS: "I don't see where I am in the queue for takeoff"):
    /// the runway of LAIA's departures queuing near the user (else the nearest departure runway in use within 3 km), and
    /// how many are ahead — lined up, holding short, or taxiing and nearer its start than the user.
    /// </summary>
    private string _pendSig = ""; private double _pendSince;
    private bool _userWasAirborne, _userLandedHere;
    /// <summary>Where the user was first seen on the ground, and whether they've moved off it (pushed back or taxied).</summary>
    private V2? _parkedAt; private bool _userPushed;
    /// <summary>On the ground on the way out to depart: not landed here this flight (taxiing in is an arrival's).</summary>
    internal bool UserDeparting => UserOnGround && !_userLandedHere;

    private void DepartureQueue(V2 u, List<Notice> list)
    {
        if (UserArr is { Done: false }) return;
        // Only where the user departs from (21 Nov, KATL: "Number 2 for departure, runway 08R" while taxiing in after
        // landing): the plan's origin, or with no plan an airport the user hasn't just landed at.
        if (_userLandedHere) return;
        if (UserOrigin is { Length: > 0 } org && !org.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase)) return;
        var deps = Flights.Where(o => o.Kind == "departure" && !o.Done && o.OnGround && o.Rwy is not null
            && o.Phase is "taxi" or "holding short" or "lining up" or "lined up").ToList();
        // The user's departure runway, given once (user, 13 Dec, KSEA: it was guessed from whichever LAIA departure taxied
        // nearest and flipped 16C → 16L → 16C → 16L; "SimBrief is often wrong … ADS-B data"): of the runways in use for
        // departures, the one most real departures from here to the user's destination used — else those going the same
        // way 100 nm out — else the nearest in use. It changes only when the airport changes its runways.
        var rwy = UserDepartureRunway(u);
        if (rwy is null) return;
        // Waiting at its hold line (stopped within 150 m of the runway, near its start): first come, first served with
        // LAIA's own departures (13 Dec).
        var atHold = UserGs < 3 && Math.Abs(rwy.Offset(u)) is > 0 and < 150 && rwy.Along(u) is > -200 and < 900 && Math.Abs(rwy.Offset(u)) > rwy.WidthM / 2 + 5;
        if (atHold) { if (double.IsNaN(_userHoldSince) || _userHoldRwy != rwy.Runway) { _userHoldSince = Time; _userHoldRwy = rwy.Runway; } }
        else if (UserGs > 5) _userHoldSince = double.NaN;
        if (_userDepNotice.Length > 0 && Time - _userDepNoticeAt < 90) list.Add(new Notice("depr", _userDepNotice, false));
        // On the runway already (lined up): nothing to number.
        if (Math.Abs(rwy.Offset(u)) < rwy.WidthM / 2 + 10 && rwy.Along(u) > -10 && rwy.Along(u) < rwy.LengthM) return;
        var mine = (rwy.Threshold - u).Length;
        // Ahead: those for this runway at the runway or nearer its start than the user, and anything physically ahead of the
        // user on the taxiway (whatever its runway — it can't be passed; 13 Dec: SKW3052, for 16C, between him and
        // QXE2065, never mentioned).
        var fwd = V2.FromBearing(UserTrack);
        bool OnMyWay(Flight o) { var v = o.Pos - u; var al = V2.Dot(v, fwd); return al > 15 && al < 500 && Math.Abs(v.X * fwd.Y - v.Y * fwd.X) < 30; }
        var forMine = deps.Where(o => o.Rwy!.Runway == rwy.Runway &&
                (o.Phase is "holding short" or "lining up" or "lined up" || (o.Pos - rwy.Threshold).Length < mine - 20)).ToList();
        var inTheWay = deps.Where(o => o.Rwy!.Runway != rwy.Runway && OnMyWay(o)).ToList();
        var ahead = forMine.OrderBy(o => o.Phase is "lined up" or "lining up" ? 0 : o.Phase == "holding short" ? 1 : 2).ThenBy(o => (o.Pos - rwy.Threshold).Length).ToList();
        var last = ahead.LastOrDefault();
        var follow = inTheWay.OrderBy(o => (o.Pos - u).Length).FirstOrDefault();
        // Not at the gate (user, 15 Dec: "Dont need takeoff sequence info until after pushback" — parked at KLAX the number
        // changed hundreds of times): from the moment the user has moved off their stand.
        if (!_userPushed) return;
        list.Add(new Notice("depq", $"Number {ahead.Count + 1} for departure, runway {rwy.Ident}" +
            (last is null ? " — nobody ahead" : $", behind {last.Callsign} ({last.Type})") +
            (follow is not null ? $"; following {follow.Callsign} (to {follow.Rwy!.Ident}) on the taxiway" : ""), false));
    }

    private double _userHoldSince = double.NaN; private int _userHoldRwy = -1;
    /// <summary>The user holding short of this runway since before this time (first in line), for LAIA's departures.</summary>
    internal bool UserFirstAt(int runway, double since) => !double.IsNaN(_userHoldSince) && _userHoldRwy == runway && _userHoldSince < since - 0.5 && UserOnGround;
    private RunwayEnd? _userDepRwy; private string _userDepSet = "", _userDepNotice = ""; private double _userDepNoticeAt = -1e9;
    private bool _userDepOn;
    /// <summary>
    /// The runway end the user is on, pointing down it, or — unless <paramref name="onRunwayOnly"/> — is about to take: on the
    /// ground at their departure airport, within 100 m of the runway near its start. Null otherwise, and after landing here.
    /// </summary>
    internal RunwayEnd? UserLiningUpOn(V2 u, bool onRunwayOnly)
    {
        if (!UserOnGround || _userLandedHere || !string.Equals(UserOrigin, Apt.Icao, StringComparison.OrdinalIgnoreCase)) return null;
        var on = Apt.Ends.FirstOrDefault(e => Math.Abs(e.Offset(u)) < e.WidthM / 2 + 5 && e.Along(u) > -50 && e.Along(u) < e.LengthM * (UserGs > 40 ? 1 : 0.6)
            && Math.Abs(Geo2.Diff(e.Heading, UserTrack)) < 20);
        if (on is not null || onRunwayOnly) return on;
        return Apt.Ends.Where(e => Math.Abs(e.Offset(u)) < 100 && e.Along(u) > -150 && e.Along(u) < 700).OrderBy(e => Math.Abs(e.Offset(u))).FirstOrDefault();
    }
    /// <summary>The user's departure runway (see <see cref="DepartureQueue"/>), chosen once per runway set-up.</summary>
    internal RunwayEnd? UserDepartureRunway(V2 u)
    {
        var inUse = DepRwys.Count > 0 ? DepRwys : DepRwy is { } d1 ? new List<RunwayEnd> { d1 } : new List<RunwayEnd>();
        // The runway the user is really on wins over the guess (30 Dec, the recorded flights: he took off from 17 at KMSP while
        // LAIA expected 12L, and from 26L at KATL while it expected 27R — a new taxi route every second or two while he rolled,
        // and its own departures released as if he were elsewhere).
        if (UserLiningUpOn(u, onRunwayOnly: true) is { } on)
        {
            if (_userDepRwy?.Ident != on.Ident)
            {
                Log($"{UserCallsign} (you): departing {on.Ident} — you're lined up on it (expected {_userDepRwy?.Ident ?? "none"})");
                _userDepNotice = ""; _userTaxiRoute = null; UserTaxi = null;
            }
            _userDepRwy = on; _userDepOn = true;
            return on;
        }
        // Off it again on the ground without taking off: back to the airport's own runways.
        if (_userDepOn && UserOnGround && UserGs < 30 && _userDepRwy is { } was && Math.Abs(was.Offset(u)) > 150) { _userDepOn = false; _userDepRwy = null; }
        if (_userDepOn) return _userDepRwy;
        if (inUse.Count == 0) return null;
        var set = string.Join("/", inUse.Select(e => e.Ident));
        if (_userDepRwy is not null && set == _userDepSet) return _userDepRwy;
        var changed = _userDepRwy is not null;
        RunwayEnd pick = inUse.OrderBy(e => (e.Threshold - u).Length).First();
        var why = "the nearest in use (too few real departures to tell)";
        // His SID first (user, 1 Jan): the runways in use it's published for, the airport's own rule for it, then those real departures on it use.
        var sidWhy = "";
        if (inUse.Count > 1 && UserSid is { Length: > 2 } usn && (Apt.Data.Departures.FirstOrDefault(d => d.Name.Equals(usn, StringComparison.OrdinalIgnoreCase))
                ?? Apt.Data.Departures.FirstOrDefault(d => AirportRules.Base(d.Name) == AirportRules.Base(usn))) is { } sidP)
        {
            var can = inUse.Where(e => Serves(sidP, e)).ToList();
            if (can.Count > 0 && Rules?.ForSid(sidP.Name, LocalMinuteNow) is { } sru && can.Where(e => sru.Runways.Contains(e.Ident)).ToList() is { Count: > 0 } ruled) can = ruled;
            if (can.Count > 1 && can.Where(e => SidTracks(e.Ident, sidP.Name).Count >= 3).ToList() is { Count: > 0 } flown) can = flown;
            if (can.Count > 0 && can.Count < inUse.Count)
            {
                sidWhy = $"{sidP.Name} goes off {string.Join(", ", can.Select(e => e.Ident))}";
                inUse = can; pick = inUse.OrderBy(e => (e.Threshold - u).Length).First(); why = sidWhy;
            }
        }
        if (inUse.Count > 1 && Learned is { Departures100.Count: > 0 } lp)
        {
            var dest = UserDestination ?? "";
            var off = lp.Departures100.Where(dd => inUse.Any(e => e.Ident == dd.Runway)).ToList();
            var to = dest.Length > 0 ? off.Where(dd => dd.To.Equals(dest, StringComparison.OrdinalIgnoreCase)).ToList() : new();
            var how = to.Count >= 8 ? $"real departures to {dest}" : "";
            if (to.Count < 8 && dest.Length > 0 && Locate?.Invoke(dest) is { } dl)
            {
                var brg = Geo2.BearingDeg(Apt.Data.Lat, Apt.Data.Lon, dl.lat, dl.lon);
                to = off.Where(dd => Math.Abs(Geo2.Diff(dd.EndBearing, brg)) <= 20).ToList();
                how = to.Count >= 8 ? $"real departures going your way ({brg:000}°)" : "";
            }
            if (how.Length > 0)
            {
                var shares = to.GroupBy(dd => dd.Runway).Select(g => (r: g.Key, n: g.Count())).OrderByDescending(x => x.n).ToList();
                pick = inUse.First(e => e.Ident == shares[0].r);
                why = $"{(sidWhy.Length > 0 ? sidWhy + "; " : "")}{how}: {string.Join(", ", shares.Select(x => $"{x.r} {100.0 * x.n / to.Count:0}%"))}";
            }
        }
        _userDepRwy = pick; _userDepSet = set;
        _userDepNotice = $"{(changed ? "Runway change — " : "")}Expect runway {pick.Ident} for departure ({why})";
        _userDepNoticeAt = Time;
        Log($"{UserCallsign} (you): departure runway {pick.Ident} of {set} — {why}");
        return pick;
    }

    // ------------------------------------------------------------------ the user's gates and expected taxi routes

    /// <summary>The user's gates (control page, user, 14 Dec: "put it near the import SimBrief area, departing and arriving
    /// gate"): the stand labels at the origin and destination.</summary>
    public string? UserDepGate { get; set; }
    public string? UserArrGate { get; set; }
    /// <summary>Release D2b: the other pilots' gates here (parked on, or their arrival gate) — kept free of LAIA's aircraft too.</summary>
    public HashSet<string> OtherPilotGates { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    internal AirportModel.ParkingSpot? SpotLabelled(string? label) =>
        string.IsNullOrWhiteSpace(label) ? null : Apt.Spots.FirstOrDefault(x => string.Equals(x.Label, label.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The user's arrival gate here, kept free of LAIA's aircraft (null when this isn't the destination).</summary>
    internal AirportModel.ParkingSpot? ProtectedSpot =>
        _userGateReleased || UserDestination is not { Length: > 0 } d || !d.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase) ? null : SpotLabelled(UserArrGate);
    private bool _userGateReleased;
    private readonly HashSet<string> _gateClearedLogged = new();

    /// <summary>
    /// The protected gate kept clear: an aircraft of LAIA's parked there that won't have pushed back before the user gets
    /// here goes — while the user is still beyond drawing range (60 nm), so nothing vanishes in view. Released once the
    /// user has stopped at it (or another gate is chosen).
    /// </summary>
    private void KeepUserGateClear()
    {
        if (ProtectedSpot is not { } ps) return;
        if (UserOnGround && UserPos is { } up && (up - ps.P).Length < ps.RadiusM + 15 && UserGs < 1) { _userGateReleased = true; Log($"{UserCallsign} (you): at your gate {ps.Label} — released"); return; }
        var far = UserPos is not { } u || u.Length > 60 * Geo2.MPerNm;
        var eta = UserArr is { } ua && !double.IsNaN(ua.EtaSec) ? ua.EtaSec : double.PositiveInfinity;
        foreach (var f in Flights)
        {
            if (f.Done || f.Spot is not { } sp || (sp != ps && !sp.Overlaps.Contains(ps) && !ps.Overlaps.Contains(sp))) continue;
            if (f.Kind == "arrival")
            {
                // Still to come: another stand.
                if (FindGate(f.P, f.Airline, f.Brand, f.Callsign) is { } other) { if (_gateClearedLogged.Add(f.Callsign + sp.Label)) Log($"{f.Callsign}: gate {other.Label} instead of {sp.Label} — {sp.Label} is your arrival gate"); f.Spot = other; }
                continue;
            }
            var leavesInTime = f.Kind == "departure" && (f.Phase is not ("boarding" or "parked") || (!double.IsNaN(f.PushAt) && f.PushAt - Time < eta - 300));
            if (leavesInTime || !far) continue;
            f.Done = true;
            if (_gateClearedLogged.Add(f.Callsign + sp.Label)) Log($"{f.Callsign}: taken off {sp.Label} — it's your arrival gate (it wouldn't have left before you get here)");
        }
    }

    /// <summary>For the map: the user's expected taxi route (points) and its words.</summary>
    public (List<double[]> pts, string text)? UserTaxi { get; private set; }
    private double _userTaxiAt = -99;
    private List<int>? _userTaxiRoute;

    /// <summary>An aircraft taxiing towards the user on the stretch of their route just ahead (within 600 m along it,
    /// within 40 m of it, heading the other way); its callsign, or null.</summary>
    private string? OncomingOn(List<int> route, int at, V2 u)
    {
        var pts = new List<V2> { u };
        double run = 0;
        for (var i = at + 1; i < route.Count && run < 600; i++) { var q = Apt.Nodes[route[i]]; run += (q - pts[^1]).Length; pts.Add(q); }
        if (pts.Count < 2) return null;
        foreach (var o in Flights)
        {
            if (o.Done || !o.OnGround || o.Gs < 3 || AheadOnUserRoute(o)) continue;
            for (var i = 0; i + 1 < pts.Count; i++)
            {
                var a = pts[i]; var ab = pts[i + 1] - a; var len2 = V2.Dot(ab, ab);
                if (len2 < 1) continue;
                var t = Math.Clamp(V2.Dot(o.Pos - a, ab) / len2, 0, 1);
                if ((a + ab * t - o.Pos).Length > 40) continue;
                if (Math.Abs(Geo2.Diff(o.Heading, ab.Bearing)) > 135) return o.Callsign;
                break;
            }
        }
        return null;
    }
    private string _userTaxiFor = ""; private double _oncomingTriedAt = -1e9;

    /// <summary>The taxiways and runway crossings along a ground route, as said: "SC, M, cross 27L at SC, A".</summary>
    private string RouteWords(List<int> route)
    {
        var words = new List<string>();
        string? last = null;
        var crossed = new HashSet<int>();
        for (var i = 0; i + 1 < route.Count; i++)
        {
            var a = route[i]; var b = route[i + 1];
            var e = Apt.Adj[a].FirstOrDefault(x => x.B == b);
            var mid = (Apt.Nodes[a] + Apt.Nodes[b]) * 0.5;
            var rw = Apt.Ends.FirstOrDefault(x => x.Contains(mid, 3));
            if (rw is not null && e?.Type != 2)
            {
                if (crossed.Add(rw.Runway)) words.Add($"cross {Apt.Ends.Where(x => x.Runway == rw.Runway).Select(x => x.Ident).OrderBy(x => x).First()}{(last is { Length: > 0 } ? " at " + last : "")}");
                continue;
            }
            var name = e?.Name ?? "";
            if (name.Length == 0 || name == last) continue;
            // Two taxiways that only meet where they each touch a third aren't joined: name the third between them
            // (user, 26 Dec, KLAX: "via D, D7, E7, E6" — "E6 and E7 dont even connect"; they each meet E at one point).
            if (last is { Length: > 0 } && AirportModel.IsTaxiway(last))
            {
                var on = Apt.Adj[a].Where(x => AirportModel.IsTaxiway(x.Name) && x.Name != last && x.Name != name).GroupBy(x => x.Name).FirstOrDefault(g => g.Count() >= 2);
                if (on is not null) words.Add(on.Key);
            }
            words.Add(name); last = name;
        }
        return string.Join(", ", words);
    }

    /// <summary>
    /// Expected taxi routes (user, 14 Dec: "since we have ADS-B data, would it make it easier if LAIA gave the user taxi
    /// instructions so it knows what to expect?"): the way LAIA's own aircraft would go — over the stretches and in the
    /// directions real traffic uses — worded "expect" (notices only in smart traffic mode). Arriving: drawn on the map
    /// from landing, said once as the user slows on the rollout ("Expect gate E12 via SC, M, cross 27L at SC"); departing:
    /// to the departure runway from the gate, said once when ready to push. Worked out again from where the user is if
    /// they go another way.
    /// </summary>
    private void ExpectedTaxi(V2 u, List<Notice> list)
    {
        if (!UserOnGround) { UserTaxi = null; return; }
        // Not at this airport (user, 24 Dec: with the sim still at its loading spot at KBFI, the last flight's "Expect gate
        // Gate 11 via R, cross 06R…" at CYUL came up twice): no taxi notices; far away, the last landing here is forgotten.
        if (u.Length > 8000) { UserTaxi = null; _userTaxiRoute = null; if (u.Length > 20000) _userLandedHere = false; return; }
        var arriving = _userLandedHere;
        int to; string head, key;
        if (arriving)
        {
            if (ProtectedSpot is not { } g && SpotLabelled(UserArrGate) is not { } g2) { UserTaxi = null; return; }
            var gate = ProtectedSpot ?? SpotLabelled(UserArrGate)!;
            if ((u - gate.P).Length < gate.RadiusM + 20) { UserTaxi = null; return; }
            to = gate.Access; head = $"Expect gate {(gate.Label.StartsWith("Gate ", StringComparison.OrdinalIgnoreCase) ? gate.Label[5..] : gate.Label)}"; key = "arr" + gate.Label;
            // Still on the runway: the exit isn't known yet (user, 16 Dec, KEWR: "via J", then "P3, P, M", then "K" as
            // each exit went by) — the route comes once the user has turned off.
            if (Apt.Ends.Any(e => Math.Abs(e.Offset(u)) < e.WidthM / 2 + 5 && e.Along(u) > -30 && e.Along(u) < e.LengthM + 30)) { UserTaxi = null; _userTaxiRoute = null; return; }
        }
        else
        {
            if (UserOrigin is { Length: > 0 } org && !org.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase)) { UserTaxi = null; return; }
            if (UserDepartureRunway(u) is not { } dr) { UserTaxi = null; return; }
            // On the runway: the taxi is over.
            if (Math.Abs(dr.Offset(u)) < dr.WidthM / 2 + 10 && dr.Along(u) > -30 && dr.Along(u) < dr.LengthM) { UserTaxi = null; return; }
            to = PickRunwayEntry(dr, out _, u); head = $"Expect runway {dr.Ident}"; key = "dep" + dr.Ident;
        }
        if (to < 0) { UserTaxi = null; return; }
        // A given route sticks (user, 16 Dec: "if im on a real world taxi, it shouldn't change unless im about to be in a
        // nose to nose situation" — it was worked out again every 30 s and the traffic changed its pick): as the user
        // follows it only the part behind them drops off; it's worked out again only when they leave it (more than 60 m
        // off — another way) or an aircraft is coming at them on the stretch ahead.
        // (To its lines, not its points, and 40 m: on the next taxiway he's off it, and LAIA goes by the way he took at once.)
        var off = double.MaxValue;
        if (UserTaxi is { } ut && ut.pts.Count > 1)
        {
            var q0 = ut.pts.Select(q => Apt.Map.ToXY(q[0], q[1])).ToList();
            for (var i = 1; i < q0.Count; i++) off = Math.Min(off, DistToSegment(u, q0[i - 1], q0[i]));
        }
        string? oncoming = null;
        if (key == _userTaxiFor && off < 40 && _userTaxiRoute is { Count: > 1 } kept)
        {
            // Where the user is along it: the nearest of its points; everything before that is behind them.
            var at = 0; var best = double.MaxValue;
            for (var i = 0; i < kept.Count; i++) { var d = (Apt.Nodes[kept[i]] - u).Length; if (d < best) { best = d; at = i; } }
            oncoming = Time - _oncomingTriedAt > 15 ? OncomingOn(kept, at, u) : null;
            if (oncoming is null)
            {
                var rest = kept.Skip(at).ToList();
                if (rest.Count >= 2 && Time - _userTaxiAt >= 3)
                {
                    _userTaxiAt = Time;
                    // The words stay as given (user, 26 Dec, KBOS: the same route was announced 6 times in 4 minutes as each
                    // part went by, twice jumbled — "via cross 15R, N, cross 15L at N"): only the drawn route loses the part
                    // behind the user; the text changes only with a real re-route.
                    var t2 = UserTaxi?.text ?? $"{head}{(RouteWords(rest) is { Length: > 0 } w2 ? " via " + w2 : "")}{(_flow?.KnowsLines == true ? " (the way real traffic goes)" : "")}";
                    var p2 = new List<double[]> { Apt.Map.ToLatLon(u) is var q0 ? new[] { q0.lat, q0.lon } : new double[2] };
                    p2.AddRange(rest.Select(n => Apt.Map.ToLatLon(Apt.Nodes[n])).Select(q => new[] { Math.Round(q.lat, 6), Math.Round(q.lon, 6) }));
                    UserTaxi = (p2, t2);
                }
                AddTaxiNotice(arriving, list);
                return;
            }
        }
        _userTaxiAt = Time;
        var fwd = V2.FromBearing(UserTrack);
        var from = Apt.NearestNode(UserGs > 5 ? u + fwd * Math.Min(250, UserGs * 0.5144 * 15) : u, offRunway: true);
        if (from < 0) return;
        var me = new Flight { Id = "user", Callsign = UserCallsign, Airline = "", Type = UserType.Length > 0 ? UserType : "A320", Kind = arriving ? "arrival" : "departure", P = Perf.For(UserType.Length > 0 ? UserType : "A320"), Pos = u };
        var route = Apt.Route(from, to, arriving ? ActiveRunways() : null, null, TaxiCost(me));
        // No route from here this time (a moment between taxiway lines): the last one stays shown.
        if (route is null || route.Count < 2) { AddTaxiNotice(arriving, list); return; }
        // Somebody coming at him and no other way: the route stands, and nothing is called a re-route (1 Jan, KMSP: "Re-routed" over the taxiway he was already on).
        if (oncoming is not null && _userTaxiRoute is { Count: > 1 } had)
        {
            _oncomingTriedAt = Time;
            var at = OnRoute(had, u, UserTrack, out _);
            if (RouteWords(route) == RouteWords(had.Skip(at).ToList())) { AddTaxiNotice(arriving, list); return; }
        }
        var words = RouteWords(route);
        var text = $"{head}{(words.Length > 0 ? " via " + words : "")}{(_flow?.KnowsLines == true ? " (the way real traffic goes)" : "")}";
        if (oncoming is not null) { text = $"Re-routed — {oncoming} coming at you ahead. " + text; Log($"{UserCallsign} (you): taxi route worked out again — {oncoming} coming at you on the way ahead"); }
        _userTaxiRoute = route;
        var pts = new List<double[]> { Apt.Map.ToLatLon(u) is var p0 ? new[] { p0.lat, p0.lon } : new double[2] };
        pts.AddRange(route.Select(n => Apt.Map.ToLatLon(Apt.Nodes[n])).Select(q => new[] { Math.Round(q.lat, 6), Math.Round(q.lon, 6) }));
        var changed = key != _userTaxiFor || UserTaxi?.text != text;
        UserTaxi = (pts, text);
        if (changed) { Log($"{UserCallsign} (you): {text}"); }
        _userTaxiFor = key;
        AddTaxiNotice(arriving, list);
    }

    /// <summary>
    /// Shown from when it's due — arriving, as the user slows on the rollout (below 60 kt); departing, at the gate —
    /// until the taxi is over (user, 15 Dec: "Taxi instructions shouldn't disappear until takeoff or arrival at a gate";
    /// it was shown for a minute): on the departure runway, or at the gate. A re-worked route replaces it in place.
    /// </summary>
    private void AddTaxiNotice(bool arriving, List<Notice> list)
    {
        if (UserTaxi is not { } t) return;
        var started = (arriving ? "arr" : "dep") + _userParkedKey;
        if (_taxiStartedFor != started)
        {
            var due = arriving ? UserGs < 60 : UserGs <= 3 || _userPushed;
            if (!due) return;
            _taxiStartedFor = started;
        }
        list.Add(new Notice("taxi-expect", t.text, false));
    }
    private string? _taxiStartedFor;
    private string _userParkedKey => _userLandedHere ? "landed" : "out";

    /// <summary>The notices that matter now (rebuilt every step, shown while true).</summary>
    private void UpdateNotices()
    {
        var list = new List<Notice>();
        if (UserPos is not { } u) { Notices = list; return; }
        // Landed here this flight: from then on the user is an arrival taxiing in (crossing and exit notices, no take-off ones).
        if (!UserOnGround) { _userWasAirborne = true; _parkedAt = null; _userPushed = false; _taxiStartedFor = null; }
        else if (_parkedAt is null) _parkedAt = u;
        else if (!_userPushed && (u - _parkedAt.Value).Length > 30) _userPushed = true;
        else if (_userWasAirborne && u.Length < 6000) _userLandedHere = true;
        // A runway change, for 10 minutes (plan, Phase 4: notes with lead time): which way the airport is turning and
        // where that leaves the user — after the change (their new runway and approach) or before it (keeping theirs).
        // Only the user's own airports (user, 15 Dec: "Dont need neighboring airport ops updates" — KSNA's and KSAN's runway
        // changes were shown, KSNA's with "expect runway 20R for departure now" to a pilot parked at KLAX): the airport
        // they're landing at, or the one they're on the ground at.
        if (_changeNote is { } cn && Time - cn.at < 600 && (UserArr is not null || UserOnGround && u.Length < 6000))
        {
            var head = $"{Apt.Icao} is changing to land {cn.land} / depart {cn.dep}";
            string tail;
            if (!UserOnGround && UserArr?.Rwy is { } ur)
                tail = ArrRwys.Contains(ur)
                    ? $" — you're after the change: expect the {(ApproachFor(ur) is { } ap ? ApproachLabel(ap) : $"vectors to {ur.Ident}")}"
                    : $" — you're before it: you keep runway {ur.Ident}{(cn.lastOld is null ? "" : $"; the last one that way is {cn.lastOld}")}";
            else if (UserOnGround && DepRwys.Count > 0)
                tail = $" — expect runway {DepRwys.OrderBy(r => (r.Threshold - u).Length).First().Ident} for departure now";
            else tail = "";
            list.Add(new Notice("rwychg", head + tail, false));
        }
        if (!UserOnGround)
        {
            if (Sequence is { InSeq: false } sq0)
                list.Add(!_userRwyGiven ? new Notice("seq", $"Expect {sq0.Runway} at {Apt.Icao} for now — your runway is given about {UserRwyGivenNm:0} nm out", false)
                    : new Notice("seq", $"Landing {sq0.Runway} — the landing sequence starts within 40 nm and 8,000 ft of the field" +
                    (sq0.SpeedAdvice is null ? "" : $". {char.ToUpper(sq0.SpeedAdvice[0])}{sq0.SpeedAdvice[1..]}"), false));
            else if (Sequence is { } sq)
            {
                var between = sq.AheadCallsign is null && sq.BehindCallsign is null ? "nobody behind you either"
                    : $"between {sq.AheadCallsign ?? "—"}{(sq.AheadType is null ? "" : " (" + sq.AheadType + ")")} and {sq.BehindCallsign ?? "—"}{(sq.BehindType is null ? "" : " (" + sq.BehindType + ")")}";
                var why = !sq.Replanned ? "" : sq.AheadCallsign is null ? " (nobody ahead of you now)" : $" ({sq.AheadCallsign} reaches the runway before you)";
                list.Add(new Notice("seq", $"{(sq.Replanned ? "New sequence" + why + ": " : "")}Number {sq.Number} for {sq.Runway}, {(sq.AheadCallsign is null ? "nobody ahead of you" : $"follow {sq.AheadCallsign}{(sq.AheadWake is null ? "" : ", " + sq.AheadWake)}")}; {between}" +
                    (sq.AheadWhere is null ? "" : $" — {sq.AheadCallsign} is at your {sq.AheadWhere}") +
                    (sq.SpeedAdvice is null ? "" : $". {char.ToUpper(sq.SpeedAdvice[0])}{sq.SpeedAdvice[1..]}"), sq.Replanned));
            }
            // His runway won't be clear in time: said before he's there (1 Jan, KRSW: SWA1283 stood on 06 and the first word of it came after touchdown).
            if (UserRunwayOccupied(u) is { } occ) list.Add(new Notice("rwyocc", occ, true));
            // Closing on traffic ahead on the way in, whatever its STAR or runway (the shared picture, 28 Dec).
            if (_spaceAdvice is { } spa) list.Add(new Notice("space-" + spa.cs, spa.text, true));
            // The restriction taken away is said (user, 29 Dec: "that stays in the notice untill its removed, and if its remove, a
            // resume normal speed is shown").
            else if (Time < _resumeUntil && Sequence?.InSeq != true) list.Add(new Notice("space-resume", $"Resume normal speed — clear of {_resumeFor}", false));
            // A departure ahead on the same way out that the user is catching (agreed 27 Dec, KSJC: SWA4387): it's speeding up.
            foreach (var o in Flights.Where(o => !o.Done && !o.OnGround && o.Kind == "departure" && !double.IsNaN(o.UserCatchIas)))
            {
                var dnm = (o.Pos - u).Length / Geo2.MPerNm; var dv = Math.Round((o.AltFt - UserAltFt) / 100) * 100;
                list.Add(new Notice("depahead-" + o.Id, $"Traffic ahead on the same departure: {o.Callsign} ({o.Type}), {dnm:0.0} nm, {(Math.Abs(dv) < 100 ? "at your level" : $"{Math.Abs(dv):N0} ft {(dv > 0 ? "above" : "below")}")} — it's speeding up; don't close on it", true));
            }
            // Traffic joining the user's arrival from another way within 10 nm at the merge: one call, shown a minute; said
            // again only if it changes from ahead of the user to behind or back (user, 24 Dec).
            foreach (var m in _closeMerging)
            {
                var aheadAtMerge = m.lead > 0;
                // Ahead or behind changes only when it's clearly the other side (2 nm), not on the estimate's wobble (28 Dec,
                // SWA756: "1 nm ahead", "1 nm behind" nine times in a minute).
                if (_mergeCalled.TryGetValue(m.cs, out var mc0) && mc0.ahead != aheadAtMerge && Math.Abs(m.lead) < 2) aheadAtMerge = mc0.ahead;
                if (!_mergeCalled.TryGetValue(m.cs, out var mc) || mc.ahead != aheadAtMerge)
                {
                    var side = Geo2.Diff(UserTrack, (m.p - u).Bearing) >= 0 ? "right" : "left";
                    var lead = Math.Max(1, Math.Round(Math.Abs(m.lead)));
                    var v = Math.Round(m.vert / 100) * 100;
                    mc = (Time, $"Traffic: {m.cs} ({m.type}) joining your arrival from the {side}, about {lead:0} nm {(aheadAtMerge ? "ahead of" : "behind")} you where your ways meet, " +
                        (Math.Abs(v) < 100 ? "at your level" : $"{Math.Abs(v):N0} ft {(v > 0 ? "above" : "below")}") + (aheadAtMerge ? " — expect to follow" : ""), aheadAtMerge);
                    _mergeCalled[m.cs] = mc;
                }
                if (Time - mc.at < 60) list.Add(new Notice("tfc-" + m.cs, mc.text, false));
            }
            Notices = list.Select(Steady).ToList(); LogNotices(); return;
        }
        var nm = Geo2.MPerNm;
        // The runway the user is on or holding short of (within 90 m of its centreline, beside it or on it).
        foreach (var r in Apt.Ends)
        {
            var along = r.Along(u); var off = Math.Abs(r.Offset(u));
            if (along < -150 || along > r.LengthM + 150 || off > 90) continue;
            var onIt = off < 30 && Math.Abs(Geo2.Diff(UserTrack, r.Heading)) < 30;
            // Only the end the user would depart from (facing the runway's direction, or holding short near this end).
            if (onIt is false && along > r.LengthM / 2) continue;
            foreach (var o in Flights)
            {
                if (o.Done || o.Rwy is null) continue;
                var same = o.Rwy.Runway == r.Runway;
                // Notices that fit what the user is doing (user, 14 Dec, KATL taxi-in: "don't line up or take off" on his
                // rollout and at a crossing, "safe to line up and take off" at 27R — departure wording for an arrival).
                if (o.Kind == "arrival" && !o.OnGround && same && o.Phase is "final" or "approach" or "flare" && (o.ThrS - o.S) / nm < 4)
                {
                    if (!UserDeparting)
                    {
                        if (onIt) list.Add(new Notice("final-" + o.Id, $"{o.Callsign} ({o.Type}) on {(o.ThrS - o.S) / nm:0.0} nm final for {o.Rwy.Ident} behind you — vacate the runway when able", true));
                    }
                    else list.Add(new Notice("final-" + o.Id, $"Traffic on {(o.ThrS - o.S) / nm:0.0} nm final for {o.Rwy.Ident}: {o.Callsign} ({o.Type}) — don't line up or take off", true));
                }
                else if (o.OnGround && same && o.Phase is "landing roll" or "takeoff roll" or "lined up" && UserGs > 5)   // stopped at it: UserRunway says what to do
                    list.Add(new Notice("rwy-" + o.Id, $"Traffic {(o.Phase == "lined up" ? "lined up" : "rolling")} on {o.Rwy.Ident}: {o.Callsign} ({o.Type})", true));
            }
            // Ground traffic crossing this runway further down (on the strip, not aligned with it, beyond the user).
            foreach (var o in Flights)
            {
                if (o.Done || !o.OnGround || o.Phase is "landing roll" or "takeoff roll" or "lined up") continue;
                var oa = r.Along(o.Pos); var oo = Math.Abs(r.Offset(o.Pos));
                if (oo < 35 && oa > along + 150 && oa < r.LengthM && Math.Abs(Math.Sin((o.Heading - r.Heading) * Math.PI / 180)) > 0.5)
                    list.Add(new Notice("cross-" + o.Id, $"Traffic crossing {r.Ident} downfield: {o.Callsign} ({o.Type})", true));
            }
        }
        // Taxiing towards a runway about to be busy — or stopped at its hold line — or a taxiway with crossing traffic.
        // Stopped at the line it's still worked out (2 Dec, KBOS: stopping at 22R's hold line ended the "Hold short" —
        // it was only worked out while moving — and "Clear — continue taxi (JBU391 has passed)" came up as JBU391 lifted
        // off 0.3 nm away, 5 s before it passed).
        {
            var fwd = V2.FromBearing(UserTrack);
            // The scenery's hold-short points on the user's route (agreed 26 Dec, KLAX: "Hold short of 07L/25R" came well
            // before the line on L, from a 200 m distance rule, and a taxiway between two close runways is inside both
            // runways' windows): the notice comes about 150 m before the hold point, names where, and the user is a
            // crosser in the runway's sequence when stopped within 30 m of it. The distance rule stays as the backup —
            // off the route, or no hold point there in the scenery.
            var holds = HoldPointsAhead(u);
            var crossNow = -1;
            foreach (var r in Apt.Ends.GroupBy(e => e.Runway).Select(g => g.First()))
            {
                var off = r.Offset(u); var along = r.Along(u);
                string? atName = null;
                if (holds.TryGetValue(r.Runway, out var hp))
                {
                    if (hp.distM > 150) continue;
                    // A hold point near a runway's end on the way out is the user's departure runway (UserRunway advises
                    // on that: line up, wait, take off) — not a crossing.
                    var ha = r.Along(Apt.Nodes[hp.node]);
                    if (!_userLandedHere && (ha < r.LengthM / 3 || ha > r.LengthM * 2 / 3)) continue;
                    atName = TaxiwayAt(Apt.Nodes[hp.node], UserTrack);
                    if (UserGs <= 3 && hp.distM <= 30 && !UserDeparting) crossNow = r.Runway;
                }
                else
                {
                if (Math.Abs(off) < 40 || Math.Abs(off) > (UserGs > 3 ? 200 : 120) || along < -100 || along > r.LengthM + 100) continue;
                // Heading towards the centreline (moving), or facing it within 100° (stopped at the line).
                var toward = new V2(-r.Dir.Y, r.Dir.X) * -Math.Sign(off);
                if (UserGs > 3 ? V2.Dot(fwd, toward) <= 0 : V2.Dot(fwd, toward) < -0.17) continue;
                // Stopped near a runway's end on the way out: that's the user's departure runway, which UserRunway
                // advises on (line up, wait, take off) — not a crossing.
                if (UserGs <= 3 && !_userLandedHere && (along < r.LengthM / 3 || along > r.LengthM * 2 / 3)) continue;
                // Only a runway the user's taxi route crosses (user, 24 Dec, KLGA: "Hold short of 13/31" twice while taxiing
                // B, N, A, 16 alongside it — "it's not like I was going to cross it given the taxi instructions I got").
                // Off the route (60 m+) or with no route, the distance check alone, as before.
                if (RouteCrossesAhead(r, u) is false) continue;
                if (UserGs <= 3 && !UserDeparting) crossNow = r.Runway;
                }
                var where = atName is not null ? $" at {atName}" : TaxiwayAt(u, UserTrack) is { } onTw ? $" on {onTw}" : "";
                // A departure lined up and holding in position for the user isn't in the way: the user crosses now.
                var holding = Flights.FirstOrDefault(o => !o.Done && o.Rwy?.Runway == r.Runway && o.Phase == "lined up");
                var ready = UserCrossRunway == r.Runway && UserCrossReady(r.Runway);
                var busy = Flights.FirstOrDefault(o => !o.Done && o.Rwy?.Runway == r.Runway && RunwayTrafficNotPast(o, u) && !(ready && o == holding));
                if (busy is not null)
                    list.Add(new Notice("hs-" + r.Runway, $"Hold short of {r.Ident}{RunwayPair(r)}{where}: {busy.Callsign} ({busy.Type}) {(busy.Kind == "arrival" && !busy.OnGround ? $"landing ({(busy.ThrS - busy.S) / nm:0.0} nm final) — cross behind it" : busy.Phase == "lined up" ? "lined up to depart" : busy.Phase == "takeoff roll" ? "departing" : busy.Kind == "departure" && !busy.OnGround ? "taking off" : "on the runway")}", true));
                else if (!UserDeparting && UserGs <= 3)
                    list.Add(new Notice("hs-" + r.Runway, ready && holding is not null
                        ? $"Cross {r.Ident}{RunwayPair(r)}{where} now — {holding.Callsign} ({holding.Type}) holding in position"
                        : $"{r.Ident}{RunwayPair(r)} clear — cross{where} when ready", false, true));
            }
            if (crossNow >= 0)
            {
                if (UserCrossRunway != crossNow) { UserCrossRunway = crossNow; UserCrossSince = Time; Log($"{(UserCallsign.Length > 0 ? UserCallsign : "your aircraft")} (you): waiting to cross runway {Apt.Ends.First(e => e.Runway == crossNow).Ident} — in its sequence as a crosser"); }
            }
            else if (UserCrossRunway >= 0 && !UserOnRunway(UserCrossRunway)) { UserCrossRunway = -1; UserCrossSince = double.NaN; }
        }
        try { ExpectedTaxi(u, list); } catch (Exception ex) { Log($"Expected taxi route failed: {ex.Message}"); UserTaxi = null; }
        if (UserGs > 3) GiveWay(u, list);
        else PushNearby(u, list);
        DepartureQueue(u, list);
        // Traffic waiting for the user.
        foreach (var o in Flights.Where(o => !o.Done && o.OnGround && o.BlockedByUser && o.BlockedFor > 5))
            list.Add(new Notice("wait-" + o.Id, $"{o.Callsign} ({o.Type}) is {(o.Phase == "boarding" || o.Phase == "pushback" ? "waiting to push back" : "holding")} for you", false));
        AllClear(u, list);
        // The same rule as in the air (user, 13 Dec, KSEA: "pushing back on your right, 49 m … 50 m …" 32 times; "Give
        // way … 129 m … in 0 s" 10 times): a notice changes only when something in it matters.
        // The taxi route always stays among them (it's what the user is following).
        var kept = list.GroupBy(n => n.Id).Select(g => g.First()).OrderBy(n => n.Clear).ToList();
        var taxiN = kept.FirstOrDefault(n => n.Id == "taxi-expect");
        var shown = kept.Where(n => n != taxiN).Take(taxiN is null ? 4 : 3).ToList();
        if (taxiN is not null) shown.Insert(Math.Min(shown.Count, shown.Count(n => n.Warning)), taxiN);
        Notices = shown.Select(Steady).ToList();
        LogNotices();
    }

    /// <summary>
    /// A notice changes only when something in it matters (user, 13 Dec, KORD–KSEA: 19 notices in 33 s, each only 100 ft
    /// different — about 350 in 40 minutes): who to follow, the runway, the number, the speed to fly. Distances, heights,
    /// minutes and clock positions alone don't make a new one; with nothing else changed the same notice stands for two
    /// minutes before its numbers are brought up to date (the live map shows them as they change).
    /// </summary>
    private double _tightUntil = double.NaN; private string? _tightFor;

    private Notice Steady(Notice n)
    {
        var sig = System.Text.RegularExpressions.Regex.Replace(n.Text, @"\d[\d,]*(\.\d+)?\s*(nm|min|ft|o'clock|m\b|s\b)", "#");
        if (_steady.TryGetValue(n.Id, out var was) && was.sig == sig && Time - was.at < 120) return n with { Text = was.text };
        // A different message for the same notice: not more often than every 10 s, unless it's become a warning (agreed 27 Dec).
        // (The landing-order notices: on the ground "hold short" → "cross now" must come at once.)
        if (n.Id is "seq" or "stream" && was.text is not null && was.sig != sig && Time - was.at < 10 && !(n.Warning && !was.warn)) return n with { Text = was.text, Warning = was.warn };
        _steady[n.Id] = (sig, n.Text, Time, n.Warning);
        return n;
    }
    private readonly Dictionary<string, (string sig, string text, double at, bool warn)> _steady = new();

    /// <summary>Every notice shown to the user, word for word, when it appears or its wording changes (user, 10 Dec:
    /// the notices weren't in the logs, so a review couldn't compare what he was told with what the traffic did).</summary>
    private void LogNotices()
    {
        foreach (var n in Notices)
        {
            if (_noticeSaid.TryGetValue(n.Id, out var was) && was == n.Text) continue;
            _noticeSaid[n.Id] = n.Text;
            Log($"Notice to you: {n.Text}");
        }
        foreach (var id in _noticeSaid.Keys.Where(k => Notices.All(n => n.Id != k)).ToList()) _noticeSaid.Remove(id);
    }
    private readonly Dictionary<string, string> _noticeSaid = new();

    /// <summary>
    /// Give way on the taxiways (user, 16 Nov: "does LAIA notify the user if they need to give way to another aircraft
    /// on a taxiway?"). For each of LAIA's aircraft moving on the ground within 600 m: where its own route ahead crosses
    /// the user's way (straight on at their speed), and who gets there first. If it does — or they'd get there within
    /// 15 s of each other and it's already the closer — the user is told to give way ("Give way: DAL123 (A321) crossing
    /// ahead from the right, about 120 m, in 12 s"); if the user is first, that it's giving way to them. Traffic coming
    /// the other way on the user's taxiway, and an aircraft pushing back across the user's way, are called out too.
    /// </summary>
    private void GiveWay(V2 u, List<Notice> list)
    {
        var fwd = V2.FromBearing(UserTrack);
        var ums = Math.Max(UserGs, 5) * 0.5144;
        // One notice per aircraft per hold (user, 26 Dec, KBOS: JBU1922 holding once gave four — "from the left is holding
        // for you", "from the left gives way", "from the right gives way", "from the right is holding" — the side worked
        // out again from his heading as he turned, and two wordings for the same hold): the side is decided at the first
        // notice and kept; one wording; it stays shown 10 s past a flicker; a new one only after a minute without it.
        var shown = new HashSet<string>();
        var pushing = PushAheadOfUser(u);
        string On() => TaxiwayAt(u, UserTrack) is { } tw ? $" on {tw}" : "";
        if (pushing is not null) list.Add(new Notice("gw-" + pushing.Id, $"Hold{On()}, {pushing.Callsign} ({pushing.Type}) is pushing back ahead", true));
        void Holding(Flight o, string side)
        {
            if (!_gwKept.TryGetValue(o.Id, out var k) || Time - k.last > 60) k = (side, Time);
            _gwKept[o.Id] = (k.side, Time);
            if (shown.Add(o.Id)) list.Add(new Notice("gwy-" + o.Id, $"{o.Callsign} ({o.Type}), from your {k.side}, is holding for you — continue", false));
        }
        foreach (var o in Flights)
        {
            if (o == pushing || o.Done || !o.OnGround || o.Path is null || o.Phase is "landing roll" or "takeoff roll" or "lined up" or "lining up" or "parked" or "boarding" or "at gate") continue;
            var v = o.Pos - u;
            if (v.Length > 600 || v.Length < 20) continue;
            var side = Geo2.Diff(v.Bearing, UserTrack) < 0 ? "left" : "right";
            // One decision for both (user, 24 Dec, CYUL: TSC45 was holding for him while he was told to give way to it):
            // when LAIA's aircraft is holding for the user, the user is told so — never to give way to it as well.
            if ((o.HeadOnHold || o.LaneUser) && !AheadOnUserRoute(o))
            {
                Holding(o, side);
                continue;
            }
            if (AheadOnUserRoute(o)) continue;   // traffic the pilot follows (the shared picture, 28 Dec)
            // Coming the other way on the user's taxiway: ahead, nearly on the user's line, heading back at them.
            var ahead = V2.Dot(v, fwd); var lateral = Math.Abs(v.X * fwd.Y - v.Y * fwd.X);
            if (ahead > 0 && ahead < 400 && lateral < 30 && Math.Abs(Geo2.Diff(o.Heading, UserTrack)) > 150 && o.Phase != "pushback")
            {
                list.Add(new Notice("headon-" + o.Id, $"Hold{On()}, {o.Callsign} ({o.Type}) is coming the other way ahead", true));
                continue;
            }
            // Where its route ahead first comes within 30 m of the user's way ahead.
            var oms = Math.Max(o.Gs, o.Phase == "pushback" ? 1.5 : 6) * 0.5144;
            var dir = o.Reverse ? -1 : 1;
            double sA = double.NaN, sU = 0;
            for (var d = 0.0; d <= 400; d += 6)
            {
                var sAt = o.S + dir * d;
                if (sAt < 0 || sAt > o.Path.Length) break;
                var q = o.Path.At(sAt).p - u;
                var al = V2.Dot(q, fwd);
                if (al < 10 || al > 450) continue;
                if (Math.Abs(q.X * fwd.Y - q.Y * fwd.X) < 30) { sA = d; sU = al; break; }
            }
            if (double.IsNaN(sA)) continue;
            double tA = sA / oms, tU = sU / ums;
            if (Math.Min(tA, tU) > 45 || Math.Abs(tA - tU) > 20) continue;
            var what = o.Phase == "pushback" ? "pushing back" : "crossing";
            // Where, by name, as ground would say it (user, 21 Nov: "Hold short of B on E for AAL123 (B738)"): the
            // taxiway the user is on, and the one the other aircraft crosses on where they'd meet.
            var meet = o.Path.At(o.S + dir * sA);
            var mine = TaxiwayAt(u, UserTrack);
            var theirs = TaxiwayAt(meet.p, (o.Path.At(Math.Min(o.Path.Length, o.S + dir * sA + 10)).p - meet.p).Bearing);
            if (tA <= tU || (Math.Abs(tA - tU) < 15 && sA < sU))
                list.Add(new Notice("gw-" + o.Id, theirs is not null && theirs != mine && o.Phase != "pushback"
                    ? $"Hold short of {theirs}{(mine is not null ? $" on {mine}" : "")} for {o.Callsign} ({o.Type}) crossing from the {side}"
                    : o.Phase == "pushback" ? $"Hold{On()}, {o.Callsign} ({o.Type}) is pushing back ahead" : $"Give way: {o.Callsign} ({o.Type}) {what} ahead from the {side}", true));
            else if (o.Phase != "pushback")
                Holding(o, side);
        }
        foreach (var (id, k) in _gwKept.ToList())
        {
            if (Time - k.last > 60) { _gwKept.Remove(id); continue; }
            if (shown.Contains(id) || Time - k.last > 10) continue;
            if (Flights.FirstOrDefault(f => f.Id == id) is { Done: false, OnGround: true } o && (o.Pos - u).Length <= 600)
                list.Add(new Notice("gwy-" + o.Id, $"{o.Callsign} ({o.Type}), from your {k.side}, is holding for you — continue", false));
        }
    }
    private readonly Dictionary<string, (string side, double last)> _gwKept = new();

    /// <summary>The named taxiway at a point (nearest named taxi line within 40 m, preferring one going this way), or null.</summary>
    private string? TaxiwayAt(V2 p, double brg)
    {
        string? best = null; var bd = 40.0;
        for (var i = 0; i < Apt.TaxiPointCount; i++)
        {
            if ((Apt.Nodes[i] - p).Length > 400) continue;
            foreach (var e in Apt.Adj[i])
            {
                if (e.Type != 1 || e.Name.Length == 0 || !AirportModel.IsTaxiway(e.Name) || e.B >= Apt.TaxiPointCount) continue;
                var a = Apt.Nodes[e.A]; var b = Apt.Nodes[e.B];
                var d = DistToSegment(p, a, b);
                var along = Math.Abs(Geo2.Diff((b - a).Bearing, brg)); along = Math.Min(along, 180 - along);
                d += along > 45 ? 15 : 0;
                if (d < bd) { bd = d; best = e.Name; }
            }
        }
        return best;
    }

    /// <summary>
    /// The all-clear, in green (user, 16 Nov: "when the user is given a notice for traffic, a continue taxi or safe to
    /// take off in green"). On the ground, once the taxiway traffic the user was told about has gone (give way, hold
    /// short for a taxiing aircraft, traffic coming the other way, a pushback): "Clear — continue taxi (DAL123 has
    /// passed)" for 12 s. Lined up on a runway, or stopped holding short near its end: when nothing is on it, nothing
    /// within 6 nm on final and nothing crossing it — "Runway 27C clear — safe to take off" / "— safe to line up".
    /// Advice from what LAIA's traffic is doing, not a clearance.
    /// </summary>
    /// <summary>Traffic on a runway the user would cross that hasn't yet gone by the crossing point: an arrival within 3 nm
    /// or rolling out, a departure lined up or rolling — or just airborne, low over the runway — still short of where the
    /// user crosses (going its own way along the runway).</summary>
    /// <summary>Whether the user's expected taxi route crosses this runway ahead of them: null when there's no route or the
    /// user is 60 m or more off it.</summary>
    /// <summary>The first hold-short point (from the scenery's taxi network) ahead on the user's route before each runway
    /// the route crosses, with the distance to it along the route. Empty off the route (60 m+) or with no route.</summary>
    private Dictionary<int, (int node, double distM)> HoldPointsAhead(V2 u)
    {
        var res = new Dictionary<int, (int, double)>();
        if (_userTaxiRoute is not { Count: > 1 } rt) return res;
        var at = 0; var best = double.MaxValue;
        for (var i = 0; i < rt.Count; i++) { var d = (Apt.Nodes[rt[i]] - u).Length; if (d < best) { best = d; at = i; } }
        if (best > 60) return res;
        // Distance along the route from the user to each point ahead (the user may be just past the nearest point).
        var dist = new double[rt.Count];
        var nearIsAhead = at + 1 < rt.Count && V2.Dot(Apt.Nodes[rt[at + 1]] - Apt.Nodes[rt[at]], u - Apt.Nodes[rt[at]]) > 0 ? at + 1 : at;
        double acc = (Apt.Nodes[rt[nearIsAhead]] - u).Length;
        for (var i = nearIsAhead; i < rt.Count; i++) { if (i > nearIsAhead) acc += (Apt.Nodes[rt[i]] - Apt.Nodes[rt[i - 1]]).Length; dist[i] = acc; }
        for (var i = nearIsAhead; i < rt.Count; i++)
        {
            var n = rt[i];
            if (n >= Apt.NodeHoldShort.Length || !Apt.NodeHoldShort[n] || Apt.NodeRunway[n] >= 0) continue;
            // The runway this hold point guards: the one the route reaches within 300 m after it.
            double run = 0;
            for (var j = i; j + 1 < rt.Count && run < 300; j++)
            {
                var a = Apt.Nodes[rt[j]]; var b = Apt.Nodes[rt[j + 1]];
                run += (b - a).Length;
                var e = Apt.Ends.FirstOrDefault(r => Math.Abs(r.Offset(b)) < r.WidthM / 2 + 10 && r.Along(b) > -60 && r.Along(b) < r.LengthM + 60);
                if (e is not null) { if (!res.ContainsKey(e.Runway)) res[e.Runway] = (n, dist[i]); break; }
            }
        }
        return res;
    }

    private bool? RouteCrossesAhead(RunwayEnd r, V2 u)
    {
        if (_userTaxiRoute is not { Count: > 1 } rt) return null;
        var at = 0; var best = double.MaxValue;
        for (var i = 0; i < rt.Count; i++) { var d = (Apt.Nodes[rt[i]] - u).Length; if (d < best) { best = d; at = i; } }
        if (best > 60) return null;
        for (var i = Math.Max(0, at - 1); i < rt.Count; i++)
        {
            var a = Apt.Nodes[rt[i]];
            if (Math.Abs(r.Offset(a)) < r.WidthM / 2 + 10 && r.Along(a) > -60 && r.Along(a) < r.LengthM + 60) return true;
            if (i + 1 < rt.Count)
            {
                var b = Apt.Nodes[rt[i + 1]];
                var oa = r.Offset(a); var ob = r.Offset(b);
                if (Math.Sign(oa) != Math.Sign(ob))
                {
                    var t = oa / (oa - ob); var c = a + (b - a) * t;
                    if (r.Along(c) > -60 && r.Along(c) < r.LengthM + 60) return true;
                }
            }
        }
        return false;
    }

    private bool RunwayTrafficNotPast(Flight o, V2 u)
    {
        if (o.Rwy is not { } orw) return false;
        var nm = Geo2.MPerNm;
        var passed = orw.Along(o.Pos) > orw.Along(u) + 150;
        if (o.Kind == "arrival" && !o.OnGround) return (o.ThrS - o.S) / nm < 3;
        if (o.OnGround && o.Phase is "takeoff roll" or "landing roll") return !passed;
        if (o.OnGround && o.Phase is "lined up" or "lining up") return !passed;
        if (o.Kind == "departure" && !o.OnGround && o.AglFt(Apt.ElevationFt) < 1500 && Math.Abs(orw.Offset(o.Pos)) < 300) return !passed;
        return false;
    }

    private void AllClear(V2 u, List<Notice> list)
    {
        static bool Taxiway(Notice n) => n.Id.StartsWith("gw-") || n.Id.StartsWith("headon-") || n.Id.StartsWith("tw-") || n.Id.StartsWith("push-") || n.Id.StartsWith("hs-");
        var warns = list.Where(n => n.Warning && Taxiway(n)).ToList();
        if (warns.Count > 0) { _clearUntil = 0; _lastWarn = warns.Select(n => n.Text.Split(' ').FirstOrDefault(w => System.Text.RegularExpressions.Regex.IsMatch(w, @"^[A-Z]{3}\d+[A-Z]?$")) ?? "").Where(c => c.Length > 0).Distinct().ToList(); }
        else if (_lastWarn is not null)
        {
            // "Has passed" only once it has (user, 24 Dec, CYUL: "Clear — TSC45 has passed" while TSC45 sat stopped in front of
            // him, waiting for him): one still stopped close by hasn't — if it's holding for the user, they're told so; if
            // not, no all-clear yet.
            // A runway's traffic counts as gone only once it's airborne past the crossing or off the runway (user, 24 Dec,
            // KLGA: "RPA5662 has passed", then "Hold short of 13/31: RPA5662 taking off" 21 s later — it was lining up).
            var waiting = _lastWarn.Select(cs => Flights.FirstOrDefault(f => !f.Done && f.Callsign == cs))
                .Where(f => f is not null && ((f.OnGround && (f.Pos - u).Length < 250 && f.Gs < 2) || RunwayTrafficNotPast(f, u))).Select(f => f!).ToList();
            if (waiting.Count == 0)
            {
                _clearUntil = Time + 12;
                _clearText = "Clear — continue taxi" + (_lastWarn.Count == 1 ? $" ({_lastWarn[0]} has passed)" : "");
                _lastWarn = null;
            }
            else if (waiting.All(f => f.HeadOnHold))
            {
                _clearUntil = Time + 12;
                _clearText = $"Clear — continue taxi ({waiting[0].Callsign} is holding for you)";
                _lastWarn = null;
            }
        }
        if (Time < _clearUntil && warns.Count == 0) list.Add(new Notice("clear-taxi", _clearText, false, true));
        // The runway: lined up on it, or stopped holding short near its end — only on the way out to depart (an arrival
        // taxiing in gets the crossing notices instead).
        if (UserGs > 5 || !UserDeparting) return;
        foreach (var r in Apt.Ends)
        {
            var along = r.Along(u); var off = Math.Abs(r.Offset(u));
            var lined = off < r.WidthM / 2 + 10 && along > -60 && along < r.LengthM / 2 && Math.Abs(Geo2.Diff(UserTrack, r.Heading)) < 30;
            var holding = !lined && off >= r.WidthM / 2 + 10 && off < 110 && along > -150 && along < r.LengthM / 3;
            if (!lined && !holding) continue;
            // Holding short: the end nearer to the user is the one they'd depart from.
            if (holding && Apt.Ends.Any(e => e.Runway == r.Runway && e != r && e.Along(u) > -150 && e.Along(u) < along)) continue;
            if (UserRunway(r, u, lined) is { } n)
            {
                list.Add(n);
                // In the log, each time the advice changes (so a departure's waits can be gone through afterwards).
                if (n.Text != _lastRunwayAdvice) { _lastRunwayAdvice = n.Text; Log($"Advice to you at {r.Ident}: {n.Text}"); }
            }
            return;
        }
    }

    /// <summary>
    /// The user at a runway to depart (user, 26 Nov: "it seems to think traffic has cleared when it hasn't, and never asks
    /// the user to line up and wait after a departure, only hold short"): judged by the same rules as LAIA's own
    /// departures — an aircraft on the runway, the wake and 6,000 ft behind the departure ahead (3-9-6), the next arrival
    /// (airborne and 6,000 ft down before it crosses the threshold, 3-10-3), a go-around over the runway, arrivals to a
    /// crossing runway (3-9-8) — and line up and wait behind a departure on its roll, or a landing rolling out with safety
    /// logic in fair weather (3-9-4), when the user is first in line. Advice from LAIA's traffic, not a clearance.
    /// </summary>
    private Notice? UserRunway(RunwayEnd r, V2 u, bool lined)
    {
        var type = UserType.Length > 0 ? UserType : "A320";
        var me = new Flight
        {
            Id = "user", Callsign = (UserCallsign.Length > 0 ? UserCallsign : "you") + " (you)", Airline = "", Type = type, Kind = "departure", P = Perf.For(type),
            Rwy = r, Pos = u, Phase = lined ? "lined up" : "holding short", DepCourse = r.Heading, DepPlanRwy = r,
        };
        var mineAlong = r.Along(u);
        // First in line: none of LAIA's departures for this runway lined up, lining up, or holding short before the user.
        if (!lined && Flights.FirstOrDefault(o => o.Kind == "departure" && !o.Done && o.Rwy?.Runway == r.Runway && o.Phase is "lined up" or "lining up") is { } lu)
            return new Notice("rwy-user", $"Hold short of {r.Ident}: {lu.Callsign} ({lu.Type}) {(lu.Phase == "lined up" ? "lined up" : "lining up")} ahead of you", true);
        // Whoever is on the runway, and whether the user could line up behind them.
        Flight? blocker = null, rolling = null;
        foreach (var o in Flights)
        {
            if (o.Done || o == me) continue;
            var onIt = o.OnRunway == r.Runway || o.Reserve == r.Runway;
            if (!onIt || (o.Kind == "departure" && !o.OnGround)) continue;
            var ahead = r.Along(o.Pos) > mineAlong + 300 && Math.Abs(Geo2.Diff(o.Rwy?.Heading ?? o.Heading, r.Heading)) < 90;
            var canBehind = ahead && ((o.Kind == "departure" && o.Phase == "takeoff roll") || (o.Kind == "arrival" && o.Phase == "landing roll" && SafetyLogic && !LowWeather));
            if (canBehind) rolling ??= o; else blocker ??= o;
        }
        var nm = Geo2.MPerNm;
        var eta = ArrivalEta(r.Runway);
        string etaTxt() => double.IsInfinity(eta) ? "no arrival due" : $"next arrival {eta:0} s out";
        if (blocker is not null)
            return new Notice("rwy-user", $"{(lined ? "Wait on the runway" : $"Hold short of {r.Ident}")}: {blocker.Callsign} ({blocker.Type}) {(blocker.Kind == "arrival" ? (blocker.OnGround ? "on the runway" : "landing") : "on the runway")}", true);
        if (GoAroundAhead(me) is { } ga)
            return new Notice("rwy-user", $"{(lined ? "Wait on the runway" : $"Hold short of {r.Ident}")}: {ga.Callsign} going around over the runway", true);
        var clearFor = TimeToClearForArrival(me);
        var wake = rolling is not null ? double.PositiveInfinity : WakeRemaining(me, plan: false);
        me.CrossBlock = null;
        var crossingOk = CrossingRunwayClearForTakeoff(me);
        var xb = me.CrossBlock;
        // Held by the crossing runway: the arrival manager plans a gap for the user after a minute (as for its own).
        if (!crossingOk) { if (_userXWait is null || _userXWait.Value.rwy != r) _userXWait = (Time, r); _userXWaitSeen = Time; }
        var lineUpSec = lined ? 0 : Math.Max(15, (off(u) / 4.0) + 7);
        // Take-off now: nobody on it, the wake and 6,000 ft done, the next arrival far enough, the crossing runway clear.
        if (rolling is null && wake <= 0 && eta >= clearFor + lineUpSec + 5 && crossingOk)
            return new Notice("rwy-user", lined
                ? $"Runway {r.Ident} clear — safe to take off ({etaTxt()})"
                : $"Runway {r.Ident}{RunwayPair(r)} clear — safe to line up and take off ({etaTxt()})", false, true);
        // Line up and wait: behind a departure on its roll (or a landing rolling out), or while the wake time runs —
        // with room before the next arrival for the line-up, the wait and the take-off.
        var wait = rolling is not null ? Math.Max(30, WakeAfterRoll(rolling, me)) : Math.Max(0, wake);
        if (!lined && eta >= Math.Max(lineUpSec, wait) + clearFor + 10 && CrossingRunwayClearForTakeoff(me, extraSec: 30))
        {
            var who = rolling ?? Flights.Where(o => o.Kind == "departure" && !o.Done && o.Rwy?.Runway == r.Runway && !o.OnGround).OrderByDescending(o => o.LiftoffTime).FirstOrDefault();
            return new Notice("rwy-user", $"Line up and wait on {r.Ident}{(who is null ? "" : $" behind {who.Callsign} ({who.Type}) {(who.Kind == "arrival" ? "rolling out" : who.OnGround ? "departing" : "just airborne")}")} — take-off in about {Math.Ceiling(wait / 10) * 10:0} s", false, true);
        }
        // Not yet: why — by name, with the crossing runway's traffic and about when it will be past (user, 30 Nov:
        // "definately should have been told to wait till passing traffic cleared on a intersecting runway").
        string Xing() => xb is { } b
            ? $"{b.who.Callsign} ({b.who.Type}) {(b.who.Kind == "arrival" ? (b.who.OnGround ? "landing on" : "landing") : "departing")} {b.who.Rwy?.Ident ?? b.rwy.Ident}, across your runway — wait until it's past (about {Math.Ceiling(Math.Max(10, b.sec) / 10) * 10:0} s)"
            : "traffic landing on the crossing runway";
        string why = eta < clearFor + lineUpSec + 5 ? $"arrival {eta:0} s out" : !crossingOk ? Xing() : wait > 0 ? $"wake and spacing behind the departure ahead, about {Math.Ceiling(wait / 10) * 10:0} s" : "traffic";
        var gap = _xWin.TryGetValue("you", out var gw) && gw.depRwy?.Runway == r.Runway && gw.t0 > Time ? $"; a gap for you is planned in about {Math.Ceiling((gw.t0 - Time) / 10) * 10:0} s" : "";
        return new Notice("rwy-user", $"{(lined ? "Wait on the runway" : $"Hold short of {r.Ident}")}: {why}{gap}", true);

        double off(V2 p) => Math.Abs(r.Offset(p));
    }

    /// <summary>Seconds until the user could roll behind a departure still on its roll: its lift-off, then the wake time.</summary>
    private double WakeAfterRoll(Flight l, Flight me)
    {
        if (l.Kind != "departure") return 30;
        var acc = Math.Max(0.5, l.P.RollAccel * 0.5144);
        var toLift = Math.Max(0, ((l.P.Vr + 7) * 0.5144 - l.Gs * 0.5144) / acc);
        return toLift + Cwt.DepartureSeconds(l.Wake, me.Wake);
    }
    private string _lastRunwayAdvice = "";
    private double _clearUntil;
    private string _clearText = "";
    private List<string>? _lastWarn;

    /// <summary>Stopped on the ground: an aircraft pushing back within 80 m of the user (behind or beside them).</summary>
    private void PushNearby(V2 u, List<Notice> list)
    {
        foreach (var o in Flights)
        {
            if (o.Done || o.Phase != "pushback") continue;
            var d = (o.Pos - u).Length;
            if (d > 80) continue;
            var side = Geo2.Diff((o.Pos - u).Bearing, UserTrack);
            var where = Math.Abs(side) < 45 ? "ahead" : Math.Abs(side) > 135 ? "behind you" : side < 0 ? "on your left" : "on your right";
            list.Add(new Notice("push-" + o.Id, $"{o.Callsign} ({o.Type}) pushing back {where}", true));
        }
    }

    private string RunwayPair(RunwayEnd r)
    {
        var other = Apt.Ends.FirstOrDefault(e => e.Runway == r.Runway && e != r);
        return other is null ? "" : $"/{other.Ident}";
    }
}
