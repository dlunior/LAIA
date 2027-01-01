namespace Laia.Server.TrafficCore;

/// <summary>How one of LAIA's aircraft stands to the pilot, from where both really are and where both are going.</summary>
public enum Relation { None, AheadSameWay, BehindSameWay, MergingAhead, MergingBehind, Crossing, Opposite }

/// <summary>One aircraft in the pilot's picture: its relation, how far apart now and at the closest in the next 15 minutes
/// (before either is on its final), and the closest it's predicted to get after the ways have met.</summary>
public sealed record Neighbour(Flight F, Relation Rel, double ApartNm, double VertFt, double MinNm, double MinAtSec, bool Arriving);

/// <summary>
/// The shared picture of the traffic around the pilot, in the air (continuity review P2, agreed 28 Dec after ATL–LAX:
/// "LAIA has no single idea of where you are relative to the traffic" — at least eight rules each worked "ahead of you" out
/// their own way, and SWA1399, merging onto his arrival from SEAVU2 while he flew HLYWD1, fell between all of them).
/// Every 2 s: the pilot flown forward along their predicted way in (the real lanes from their STAR, at the speeds they'll
/// fly), each of LAIA's arrivals along its own planned way, 15 minutes ahead; the relation, the gap now and the closest
/// gap. The spacing policy (P3) acts on it:
/// - hard floors (7110.65 5-5-4): 5 nm beyond 40 nm of the field or above FL180, 3 nm inside;
/// - the target: the floor plus real practice (until the real in-trail gaps are learned — step 3 — a logged rule: 3 nm
///   more), plus extra room for pilots (2 nm);
/// - the aircraft ahead of the pilot short of it: sped up first when it has room in front of it (its own leader too far
///   to matter) — this speed wins over a slow-down another rule gave it for traffic it has room behind; then the pilot is
///   told, with a realistic speed for their height (Mach at cruise) that keeps the gap; the aircraft behind the pilot is
///   slowed.
/// Inside the landing sequence the aircraft the pilot follows to the same runway is the sequence's (its speed notices);
/// the picture still covers everything else (traffic for another runway merging, crossing).
/// </summary>
public sealed partial class TrafficWorld
{
    public List<Neighbour> UserNeighbours { get; private set; } = new();
    private readonly Dictionary<string, double> _pictureLogged = new();
    private (string cs, string key, string text, double since)? _spaceAdvice;
    private double _spaceGoneAt = double.NaN, _resumeUntil = -1; private string _resumeFor = "";
    private string? _spacePendKey; private double _spacePendSince;

    /// <summary>Floor (nm) where an aircraft is: 5 beyond 40 nm of the field or above FL180, else 3 (7110.65 5-5-4).</summary>
    private double FloorNm(V2 p, double altFt) => p.Length > 40 * Geo2.MPerNm || altFt > 18000 ? 5 : 3;
    /// <summary>The gap LAIA keeps: the FAA floor, real practice (what real controllers leave in-trail at that distance from
    /// the pilot's runway — the closest tenth of real pairs, learned from ADS-B; a logged +3 nm where it isn't learned), and
    /// for a pilot +2 nm.</summary>
    private double TargetNm(V2 p, double altFt, bool pilot)
    {
        var floor = FloorNm(p, altFt);
        var learned = UserArr?.Rwy is { } r ? LearnedGapNm(r, (p - r.Threshold).Length / Geo2.MPerNm) : double.NaN;
        return (double.IsNaN(learned) ? floor + 3 : Math.Max(floor, learned)) + (pilot ? 2 : 0);
    }

    // The pilot's predicted way in, worked out once per picture: their real-lane way (from their STAR), else straight in.
    private List<V2> _pw = new(); private double[] _pwCum = Array.Empty<double>();
    private bool _targetsSaid;
    private readonly Dictionary<string, string> _sideSaid = new();
    /// <summary>The pilot's place along their way every 15 s for 15 minutes, per speed scale (worked out once per picture).</summary>
    private readonly Dictionary<double, double[]> _usCache = new();
    private double[] UserSteps(double scale)
    {
        if (_usCache.TryGetValue(scale, out var a)) return a;
        a = new double[61];
        for (var i = 0; i <= 60; i++) a[i] = UserS(i * 15, scale);
        _usCache[scale] = a;
        return a;
    }

    private bool _ptlOff; private List<V2>? _ptlWay; private double _ptlAt;

    /// <summary>
    /// His projected track line (user, a VATSIM controller, 31 Dec: ERAM and STARS "have PTL lines … in front of the radar target in minutes"): where the
    /// track and the turn he's in take him in the next minute. When that leaves the way in he's expected to fly by more than 1.2 nm,
    /// he's going where he's pointing: the minute is the PTL's, then back to the expected way 5 nm on. Null when they agree.
    /// </summary>
    private List<V2>? AlongPtl(V2 u, List<V2> way)
    {
        _ptlOff = false;
        if (UserOnGround || UserGs < 100) return null;
        var ptl = new List<V2> { u }; var p = u; var h = UserTrack;
        for (var t = 1; t <= 60; t++)
        {
            if (t <= 30 && Math.Abs(UserTurnRate) > 0.5) h += UserTurnRate;
            p += V2.FromBearing(h, UserGs * Kt);
            if (t % 10 == 0) ptl.Add(p);
        }
        double cum = 0, best = double.MaxValue, at = 0;
        for (var i = 1; i < way.Count; i++)
        {
            var ab = way[i] - way[i - 1]; var L = ab.Length;
            if (L < 1) continue;
            var k = Math.Clamp(V2.Dot(p - way[i - 1], ab) / (L * L), 0, 1); var d = (p - (way[i - 1] + ab * k)).Length;
            if (cum < UserGs * Kt * 60 * 1.5 + 3 * Geo2.MPerNm && d < best) { best = d; at = cum + L * k; }
            cum += L;
        }
        if (best < 1.2 * Geo2.MPerNm) return null;
        _ptlOff = true;
        var rejoin = Math.Min(cum, at + 5 * Geo2.MPerNm); cum = 0;
        for (var i = 1; i < way.Count; i++) { cum += (way[i] - way[i - 1]).Length; if (cum >= rejoin - 1) ptl.Add(way[i]); }
        if (Time - _ptlSaid > 60) { _ptlSaid = Time; Log($"{UserCallsign} (you): your track line leaves your expected way by {best / Geo2.MPerNm:0.0} nm within a minute — traffic is kept clear of where you're pointing"); }
        return ptl;
    }
    private double _ptlSaid = -1e9;

    private void BuildUserWay()
    {
        var u = UserPos!.Value;
        var way = _userWayPts.Count >= 2 && (_userWayPts[0] - u).Length < 3 * Geo2.MPerNm ? new List<V2>(_userWayPts)
            : UserArr?.Rwy is { } r ? new List<V2> { u, r.Threshold } : new List<V2> { u, u + V2.FromBearing(UserTrack, 200 * Geo2.MPerNm) };
        way[0] = u;
        way = AlongPtl(u, way) ?? way;
        _ptlWay = way.Count > 0 && _ptlOff ? way : null; _ptlAt = Time;
        _pw = way;
        _usCache.Clear();
        _pwCum = new double[way.Count];
        for (var i = 1; i < way.Count; i++) _pwCum[i] = _pwCum[i - 1] + (way[i] - way[i - 1]).Length;
    }

    /// <summary>How far along their way (m) the pilot will be in t seconds, at their speed × scale (the speeds they'll fly:
    /// as now far out, at most 300 kt inside 60 nm, 260 inside 40, 210 inside 20, 180 inside 12).</summary>
    private double UserS(double t, double scale = 1)
    {
        var total = _pwCum[^1];
        double s = 0, tt = 0;
        while (tt < t)
        {
            var left = (total - s) / Geo2.MPerNm;
            var gs = UserGs * scale;
            if (left < 60) gs = Math.Min(gs, 300); if (left < 40) gs = Math.Min(gs, 260); if (left < 20) gs = Math.Min(gs, 210); if (left < 12) gs = Math.Min(gs, 180);
            var dt = Math.Min(15, t - tt);
            s += Math.Max(60, gs) * Kt * dt; tt += dt;
            if (s >= total) return total;
        }
        return s;
    }

    /// <summary>A point projected onto the pilot's way: how far along it (m), how far off it (m), the way's direction there.</summary>
    private (double s, double off, double dir) OnUserWay(V2 p)
    {
        double bs = 0, bo = double.MaxValue, bd = UserTrack;
        for (var i = 1; i < _pw.Count; i++)
        {
            var a = _pw[i - 1]; var ab = _pw[i] - a; var L = ab.Length;
            if (L < 1) continue;
            var t = Math.Clamp(V2.Dot(p - a, ab) / (L * L), 0, 1);
            var o = (p - (a + ab * t)).Length;
            if (o < bo) { bo = o; bs = _pwCum[i - 1] + L * t; bd = ab.Bearing; }
        }
        return (bs, bo, bd);
    }

    /// <summary>An aircraft t seconds on along its planned way (at its speed × scale): where, its direction, flying nm left to its runway.</summary>
    private (V2 p, double dir, double toGoNm) FlightAhead(Flight f, double t, double scale = 1)
    {
        var s = Math.Min(f.Path!.Length, f.S + Math.Max(60, f.Gs) * scale * Kt * t);
        var at = f.Path.At(s);
        return (at.p, at.dir, f.Kind == "arrival" ? Math.Max(0, f.ThrS - s) / Geo2.MPerNm : 999);
    }

    /// <summary>
    /// Spacing in flying miles along the pilot's way (user, 17 Nov: "spacing judged by flying miles, not plane to plane"):
    /// over the next 15 minutes, while the aircraft is on the pilot's way (within 2 nm of it, going its way) and both are
    /// more than 12 nm from their runways (the landing sequence's from there), how far ahead of the pilot (+) or behind (−)
    /// it is along the way. Returns the smallest gap in size (0 if they'd swap places), whether it's on the way now,
    /// whether it joins it, and the gap when it first does.
    /// </summary>
    private (double minNm, bool onNow, bool joins, double joinGapNm, double straightMinNm) Closest(Flight f, double uScale = 1, double fScale = 1)
    {
        double min = double.MaxValue, joinGap = double.NaN, straight = double.MaxValue; bool onNow = false, joins = false; double? lastSign = null;
        var total = _pwCum[^1];
        var steps = UserSteps(uScale);
        var inside = false;
        for (var i = 0; i <= 60; i++)
        {
            var t = i * 15.0;
            var su = steps[i];
            var b = FlightAhead(f, t, fScale);
            // Inside 12 nm to go the order is the runway's; crossing is still watched, for 5 minutes, until either is down to
            // 2 nm (KLAX, 29 Dec: UAL1221 turning in for 24R across the pilot's 25L final at 3,000 ft was unseen inside 12 nm).
            if (t > 0 && ((total - su) / Geo2.MPerNm < 12 || b.toGoNm < 12)) inside = true;
            if (inside && (t > 300 || (total - su) / Geo2.MPerNm < 2 || b.toGoNm < 2)) break;
            var pu = PointOnUserWay(su);
            straight = Math.Min(straight, (pu - b.p).Length / Geo2.MPerNm);
            if (inside) continue;
            var (sf, off, dir) = OnUserWay(b.p);
            var on = off < 2 * Geo2.MPerNm && Math.Abs(Geo2.Diff(dir, b.dir)) < 60 && sf > 0 && sf < total;
            if (!on) continue;
            var gap = (sf - su) / Geo2.MPerNm;
            if (t == 0) onNow = true;
            if (!joins) { joins = true; joinGap = gap; }
            if (lastSign is { } ls && Math.Sign(gap) != Math.Sign(ls) && Math.Abs(gap) > 0.01) { min = 0; break; }
            lastSign = gap;
            min = Math.Min(min, Math.Abs(gap));
        }
        return (joins ? min : double.MaxValue, onNow, joins, joinGap, straight);
    }

    private V2 PointOnUserWay(double s)
    {
        for (var i = 1; i < _pw.Count; i++)
            if (_pwCum[i] >= s || i == _pw.Count - 1)
            {
                var L = _pwCum[i] - _pwCum[i - 1];
                var k = L < 1 ? 0 : Math.Clamp((s - _pwCum[i - 1]) / L, 0, 1);
                return _pw[i - 1] + (_pw[i] - _pw[i - 1]) * k;
            }
        return _pw[^1];
    }

    /// <summary>The picture and the spacing it calls for (every 2 s, with the other spacing work).</summary>
    private void UserSpacing()
    {
        if (UserPos is not { } u || UserOnGround || UserArr is null ) { UserNeighbours = new(); _spaceAdvice = null; return; }
        var list = new List<Neighbour>();
        var nm = Geo2.MPerNm;
        BuildUserWay();
        if (!_targetsSaid && UserArr.Rwy is { } trw)
        {
            _targetsSaid = true;
            var g40 = LearnedGapNm(trw, 40); var g20 = LearnedGapNm(trw, 20); var g10 = LearnedGapNm(trw, 10);
            Log(double.IsNaN(g40) && double.IsNaN(g20)
                ? $"{UserCallsign} (you): spacing around you — no real streams learned for {trw.Ident}; the FAA floor + 3 nm (a logged rule) + 2 nm for you"
                : $"{UserCallsign} (you): spacing around you for {trw.Ident} from real controllers (ADS-B, closest tenth of real pairs) + 2 nm for you: {g40 + 2:0.0} nm at 40 nm out, {g20 + 2:0.0} at 20, {g10 + 2:0.0} at 10 — never under the FAA floor");
        }
        foreach (var o in Flights)
        {
            if (o.Done || o.OnGround || o.Path is null || o == UserArr || o.Kind != "arrival" || o.Phase is "go-around" || o.WentAround) continue;
            if ((o.Pos - u).Length > 120 * nm) continue;
            var c = Closest(o);
            Relation rel;
            if (c.joins)
            {
                var ahead = c.joinGapNm > 0;
                // Its place in the plan decides, not who'd get to the merge first (31 Dec flight test, KEWR: UAL1079, planned behind the pilot,
                // was sped up "merging ahead of" him and flew the final 0.3 nm from him): planned behind him, it's slowed.
                if (ahead && o.BehindUser && o.Rwy?.Runway == UserArr.Rwy?.Runway) { ahead = false; o.UserBoostUntil = Math.Min(o.UserBoostUntil, Time); }
                if (ahead && Time < o.LetPassUntil) ahead = false;   // let him go by (below)
                rel = c.onNow ? (ahead ? Relation.AheadSameWay : Relation.BehindSameWay) : (ahead ? Relation.MergingAhead : Relation.MergingBehind);
            }
            // Crossing judged on both ways as they'll be flown, not only straight on (29 Dec flight test, KLAX: UAL1221 turning
            // in for 24R across the pilot's 25L final was first seen at 3.5 nm — straight on, it missed him by more than 5).
            else if (Math.Min(c.straightMinNm, c.minNm) < 5 && Math.Abs(o.AltFt - UserAltFt) < 3000) rel = Relation.Crossing;
            else continue;
            list.Add(new Neighbour(o, rel, (o.Pos - u).Length / nm, o.AltFt - UserAltFt, c.joins ? c.minNm : Math.Min(c.straightMinNm, c.minNm), 0, true));
        }
        UserNeighbours = list;
        // Before it's a loss (29 Dec flight test, KBOS: the pilot flew out to 21 nm and back level at 2,840 ft across the
        // arrivals at 3,000–3,500 ft; each was only acted on once already 2.9 nm away): a controller gives the altitude
        // first. One crossing the pilot or joining their way that will pass inside the minimum, within 1,000 ft now and
        // within 8 nm, is given 1,000 ft (more while following the pilot) or a turn now — the same steps as for a loss.
        foreach (var n0 in list)
        {
            var o = n0.F;
            if (Math.Abs(n0.VertFt) >= 1000 || n0.ApartNm > 12 || n0.MinNm >= FloorNm(o.Pos, Math.Max(o.AltFt, UserAltFt)) + 1) continue;
            if (n0.Rel is Relation.AheadSameWay or Relation.BehindSameWay && o.InSeq && o.Rwy?.Runway == UserArr.Rwy?.Runway) continue;   // in trail to the same runway: the sequence's
            if (!double.IsNaN(o.UserSepActAt) && Time - o.UserSepActAt < 240) continue;
            // Side by side on its own parallel final, or a pair the runway rules allow: not a conflict.
            if (LegalBesideUser(o, u) || (LinedUp(o) && o.Rwy is { } orw && UserArr.Rwy is { } urw && orw.Runway != urw.Runway && Math.Abs(Geo2.Diff(orw.Heading, urw.Heading)) < 10)) continue;
            ActOnUserLoss(o, u, $"{RelWords(n0.Rel)} you, {n0.ApartNm:0.0} nm and {Math.Abs(n0.VertFt):0} ft now, {n0.MinNm:0.0} nm at the closest");
        }
        if (list.Count == 0 && Logged("picture"))
        {
            var near = Flights.Where(x => !x.Done && !x.OnGround && x.Kind == "arrival" && x != UserArr).Select(x => (x.Pos - u).Length / nm).DefaultIfEmpty(999).Min();
            Log($"{UserCallsign} (you): traffic picture — nobody on or joining your way in, nobody crossing it (your way {_pw.Count} points, {_pwCum[^1] / nm:0} nm; nearest arrival {near:0.0} nm)");
        }
        else if (list.Count > 0 && Logged("picture"))
            Log($"{UserCallsign} (you): traffic picture — " + string.Join("; ", list.OrderBy(x => x.ApartNm).Take(6).Select(x => $"{x.F.Callsign} {RelWords(x.Rel)} you, {x.ApartNm:0.0} nm now, {(x.MinNm > 900 ? "—" : x.MinNm.ToString("0.0"))} nm at the closest")));
        // The aircraft the pilot follows to the same runway inside the landing sequence is the sequence's.
        var seqAhead = _userInSeq ? Flights.FirstOrDefault(x => !x.Done && x.Callsign == Sequence?.AheadCallsign) : null;
        string? advice = null; string? adviceKey = null; string? adviceFor = null;
        foreach (var n in list.OrderBy(n => n.ApartNm))
        {
            var o = n.F;
            var target = TargetNm(o.Pos, Math.Max(o.AltFt, UserAltFt), pilot: true);
            if (n.MinNm >= target) continue;
            if (n.Rel is Relation.AheadSameWay or Relation.MergingAhead)
            {
                if (o == seqAhead && o.Rwy?.Runway == UserArr.Rwy?.Runway) continue;
                // 1. The one ahead sped up, when it has room in front of it (its own leader well ahead).
                var max = o.AltFt < 11500 ? 250.0 : IasCap(o, max: true);
                var faster = Math.Min(o.Ias + 30, max);
                if (!o.InSeq && !AlreadySpaced(o) && faster > o.Ias + 5 && RoomAhead(o, faster / Math.Max(1, o.Ias)))
                {
                    var k = faster / Math.Max(1, o.Ias);
                    var c2 = Closest(o, 1, k);
                    o.UserBoostKt = faster; o.UserBoostUntil = Time + 30;
                    if (Logged(o.Callsign + ">boost"))
                        Log($"{o.Callsign}: increase speed to {faster:0} knots — {RelWords(n.Rel)} {UserCallsign} (you), {n.ApartNm:0.0} nm apart, would close to {n.MinNm:0.0} nm ({target:0} kept for you){(c2.minNm >= target ? "" : $"; still {c2.minNm:0.0} nm at its best — you're told too")}");
                    if (c2.minNm >= target) continue;
                }
                // For another runway, slower than him and no room to keep it ahead: it's slowed and he goes by, well before they come together (KLAX SWA1399 for
                // 24R, the pilot for 25L, 31 Dec: 33 nm ahead and slower, kept "ahead" until he'd caught it, then ten minutes side by side).
                if (o.Rwy?.Runway != UserArr.Rwy?.Runway && n.MinNm < FloorNm(o.Pos, Math.Max(o.AltFt, UserAltFt)) + 1 && n.ApartNm < 35 && UserGs > o.Gs + 15 && (o.ThrS - o.S) / nm > 50)
                {
                    o.LetPassUntil = Time + 1200; o.UserBoostUntil = Math.Min(o.UserBoostUntil, Time);
                    Log($"{o.Callsign}: slower than {UserCallsign} (you) ({o.Gs:0} against {UserGs:0} kt) and for another runway, {n.ApartNm:0.0} nm apart, would close to {n.MinNm:0.0} nm — slowed, you go by");
                    continue;
                }
                // 2. The pilot told, with a realistic speed that keeps the gap.
                if (advice is null && SpeedFor(o, target) is { } sp)
                {
                    // The side said once per aircraft (KBOS, 29 Dec: "from the right" / "from the left" took turns as it came
                    // nearly dead ahead).
                    if (!_sideSaid.TryGetValue(o.Callsign, out var sideW)) _sideSaid[o.Callsign] = sideW = Geo2.Diff(UserTrack, (o.Pos - u).Bearing) >= 0 ? "right" : "left";
                    var side = n.Rel == Relation.MergingAhead ? $", joining your way in from the {sideW}" : "";
                    var v = Math.Round(n.VertFt / 100) * 100;
                    var lvl = Math.Abs(v) < 100 ? "at your level" : $"{Math.Abs(v):N0} ft {(v > 0 ? "above" : "below")}";
                    advice = sp.enough
                        ? $"Traffic ahead: {o.Callsign} ({UserAdvisorTypeWords(o.Type)}), {n.ApartNm:0} nm{side}, {lvl}, slower than you — {sp.words} keeps about {target:0} nm behind it"
                        : $"Traffic ahead: {o.Callsign} ({UserAdvisorTypeWords(o.Type)}), {n.ApartNm:0} nm{side}, {lvl}, slower than you — {sp.words}, the slowest that's realistic here; LAIA can't make more room in front of it";
                    adviceKey = sp.key + (sp.enough ? "+" : "-"); adviceFor = o.Callsign;   // a change of wording waits 30 s like a change of speed (KBOS RPA4708 took turns)
                    if (Logged(o.Callsign + ">advice:" + sp.key))
                        Log($"{UserCallsign} (you): closing on {o.Callsign} ({RelWords(n.Rel)}, {n.ApartNm:0.0} nm, would be {n.MinNm:0.0} nm, {target:0} kept for you) — advised {sp.words}");
                }
            }
            else if (n.Rel is Relation.BehindSameWay or Relation.MergingBehind)
            {
                // Heading under the minimum, minutes ahead: planned clear now, not once it's there (KEWR ASA288, 31 Dec: "would pass 1.9 nm from you in 8 min",
                // only slowed, its longer way in given ten minutes later 2.2 nm from him).
                if (o.AirCore && n.MinNm < FloorNm(o.Pos, Math.Max(o.AltFt, UserAltFt)) + 1.5 && (o.ThrS - o.S) / nm > 12)
                {
                    o.UserCloseUntil = Time + 40;
                    if (Time - o.UserCloseAskedAt > 30) { o.UserCloseAskedAt = Time; o.AirCoreUrgent = true; }
                }
                // 3. The one behind the pilot slowed.
                var floor = o.P.Family == "turboprop" ? 180 : o.AltFt < 11500 ? 210 : 250;
                var slower = Math.Max(floor, o.Ias - 20);
                if (slower < o.Ias - 3)
                {
                    o.TrailKt = slower; o.TrailUntil = Time + 30;
                    if (Logged(o.Callsign + ">slow"))
                        Log($"{o.Callsign}: reduce speed to {slower:0} knots — {RelWords(n.Rel)} {UserCallsign} (you), {n.ApartNm:0.0} nm apart, would close to {n.MinNm:0.0} nm ({target:0} kept for you)");
                }
                else
                {
                    // 4. Already as slow as it goes and still heading under the minimum behind the pilot (28 Dec flight test,
                    // KLAX: DAL508 at its slowest, 2 nm behind for ten minutes, then 0.8 nm): turned off its way for spacing,
                    // as a controller would ("turn 30 right for spacing"), to the side away from the pilot.
                    var minNm = FloorNm(o.Pos, Math.Max(o.AltFt, UserAltFt));
                    var toGo = (o.ThrS - o.S) / nm;
                    o.TrailKt = floor; o.TrailUntil = Time + 30;
                    if (o.AirCore && n.MinNm < minNm + 1 && toGo > 8) { o.AirCoreUrgent = true; continue; }   // the air core plans it clear (a real way, inside the band)
                    if (o.Rwy is not null && n.MinNm < minNm + 1 && toGo > 12 && Time - o.LastVector > 60 && o.Phase is not ("final" or "approach" or "go-around"))
                    {
                        var turned = Vector(o, 60, $"spacing behind {UserCallsign} (you), at its slowest", rejoinNm: 15, maxOffDeg: 40, forUser: true);
                        if (!turned && Logged(o.Callsign + ">novec"))
                            Log($"{o.Callsign}: at its slowest {RelWords(n.Rel)} {UserCallsign} (you), {n.ApartNm:0.0} nm apart, would close to {n.MinNm:0.0} nm — no vector fits ({toGo:0} nm to fly); the separation watch acts if it gets closer");
                    }
                }
            }
        }
        // The one ahead in the landing order, short of the gap at the runway already: moved up when it has room in front of it
        // (its speed beats a slow-down for traffic it has room behind); the pilot's speed for the rest is the sequence's notice.
        if (Sequence?.AheadCallsign is { } acs && Flights.FirstOrDefault(x => !x.Done && x.Callsign == acs) is { OnGround: false, Path: not null } la
            && la.Rwy?.Runway == UserArr.Rwy?.Runway && !la.InSeq && !double.IsNaN(la.EtaSec) && !double.IsNaN(UserArr.EtaSec))
        {
            var need = Math.Max(ThresholdGapNeeded(la, UserArr, forDepartures: false), UserSideGapSec);
            var shortSec = need - (UserArr.EtaSec - la.EtaSec);
            var max = la.AltFt < 11500 ? 250.0 : IasCap(la, max: true);
            var faster = Math.Min(la.Ias + 30, max);
            if (shortSec > 20 && !AlreadySpaced(la) && faster > la.Ias + 5 && RoomAhead(la, faster / Math.Max(1, la.Ias)))
            {
                la.UserBoostKt = faster; la.UserBoostUntil = Time + 30;
                if (Logged(la.Callsign + ">boostrwy"))
                    Log($"{la.Callsign}: increase speed to {faster:0} knots — ahead of {UserCallsign} (you) for {la.Rwy?.Ident}, {UserArr.EtaSec - la.EtaSec:0} s ahead at the runway, {need:0} wanted; room in front of it");
            }
        }
        // One speed at a time, steady: a new one replaces the one given only when it's a different speed held 30 s.
        // Only traffic near enough to matter to him now (30 Dec, KLAX: SAS931, 99 nm away, "ahead" for minutes): within 40 nm.
        if (adviceFor is not null && !list.Any(x => x.F.Callsign == adviceFor && x.ApartNm <= 40)) advice = null;
        // It stays until it's really over (20 s with nothing to slow for), then "resume normal speed" for a minute.
        if (advice is null)
        {
            _spacePendKey = null;
            if (_spaceAdvice is { } old)
            {
                // Still ahead of him on his way and would come within 10 nm: not over, whatever this moment's estimate says (30 Dec,
                // KMSP: "clear of SCX408" with it 17 nm ahead, 3 nm apart four minutes later). The landing sequence takes over inside.
                if (!_userInSeq && list.Any(x => x.F.Callsign == old.cs && x.Rel is Relation.AheadSameWay or Relation.MergingAhead && x.F.Callsign == old.cs && x.MinNm < 10)) { _spaceGoneAt = double.NaN; return; }
                if (_userInSeq) { _spaceAdvice = null; _spaceGoneAt = double.NaN; return; }
                if (double.IsNaN(_spaceGoneAt)) _spaceGoneAt = Time;
                else if (Time - _spaceGoneAt >= 20)
                {
                    _spaceAdvice = null; _spaceGoneAt = double.NaN; _resumeFor = old.cs; _resumeUntil = Time + 60;
                    Log($"{UserCallsign} (you): resume normal speed — clear of {old.cs}");
                }
            }
            return;
        }
        _spaceGoneAt = double.NaN;
        if (_spaceAdvice is not { } sa || sa.cs != adviceFor) { _spaceAdvice = (adviceFor!, adviceKey!, advice, Time); _spacePendKey = null; }
        else if (sa.key == adviceKey) _spaceAdvice = (sa.cs, sa.key, advice, sa.since);
        else if (_spacePendKey != adviceKey) { _spacePendKey = adviceKey; _spacePendSince = Time; }
        else if (Time - _spacePendSince >= 30) { _spaceAdvice = (adviceFor!, adviceKey!, advice, Time); _spacePendKey = null; }
    }

    /// <summary>
    /// The pilot climbing out (no arrival of theirs, so no picture of their way in): LAIA's arrivals near their climb are
    /// looked at two minutes ahead, both flown straight on at their speeds and vertical speeds (29 Dec flight tests: KATL
    /// DAL3193 2.9 nm / 829 ft and KLAX SKW3846 2.6 nm / 509 ft from the pilot climbing through 3,400–3,800 ft — nothing
    /// looked ahead for a departing pilot). One that would come inside 3 nm and 1,000 ft is given its altitude or a turn
    /// now (the same steps as for a loss), before it's a loss.
    /// </summary>
    private void DepartingUserLookAhead()
    {
        if (UserPos is not { } u || UserOnGround || UserArr is not null || UserAltFt - Apt.ElevationFt < 300 || UserAltFt > 18000) return;
        var nm = Geo2.MPerNm;
        var uv = V2.FromBearing(UserTrack) * (Math.Max(UserGs, 120) * Kt);
        // LAIA's departures too (1 Jan; KLAX KAI97 and DAL858, 31 Dec replays: off the parallel a minute before him, 1.8 nm and level with him at 4,400 ft):
        // one he'd be beside within a minute and a half stays 1,000 ft under him — it's the one told to level off, he climbs on.
        foreach (var o in Flights)
        {
            if (o.Done || o.OnGround || o.Kind != "departure" || o.Path is null || o.Test || o.AltFt > UserAltFt + 2500) continue;
            if ((o.Pos - u).Length > 8 * nm || o.AltFt < Apt.ElevationFt + 1500) continue;
            var close = double.MaxValue;
            for (var t = 0.0; t <= 90; t += 10)
            {
                var op = o.Path.At(Math.Min(o.Path.Length, o.S + Math.Max(o.Gs, 150) * Kt * t)).p;
                if (Math.Abs(o.AltFt + o.Vs * t / 60 - (UserAltFt + Math.Clamp(UserVs, 0, 5000) * t / 60)) < 1100) close = Math.Min(close, (op - (u + uv * t)).Length / nm);
            }
            if (close >= 3.3) continue;
            if (o.AltFt > UserAltFt + 500)
            {
                if (Time > o.UserClimbUntil) Log($"{o.Callsign}: best rate of climb for {UserCallsign} (you) climbing out {(o.Pos - u).Length / nm:0.0} nm from it, {o.AltFt - UserAltFt:0} ft below");
                o.UserClimbUntil = Time + 20; continue;
            }
            var capFt = Math.Max(Apt.ElevationFt + 3000, Math.Floor((UserAltFt - 1000) / 100) * 100);
            if (Time > o.UserCapUntil) Log($"{o.Callsign}: level at {Math.Max(capFt, o.AltFt):N0} ft for {UserCallsign} (you) climbing out {(o.Pos - u).Length / nm:0.0} nm from it — would be {close:0.0} nm apart near your height");
            o.UserCapFt = capFt; o.UserCapUntil = Time + 20;
        }
        foreach (var o in Flights)
        {
            if (o.Done || o.OnGround || o.Kind != "arrival" || o.Path is null || o.Test) continue;
            if ((o.Pos - u).Length > 12 * nm || Math.Abs(o.AltFt - UserAltFt) > 4000) continue;
            if (!double.IsNaN(o.UserSepActAt) && Time - o.UserSepActAt < 240) continue;
            if (LegalBesideUser(o, u)) continue;
            double best = double.MaxValue, bestT = 0, bestV = 0;
            for (var t = 0.0; t <= 120; t += 10)
            {
                var op = o.Path.At(Math.Min(o.Path.Length, o.S + Math.Max(o.Gs, 120) * Kt * t)).p;
                var up = u + uv * t;
                var d = (op - up).Length / nm;
                var v = Math.Abs(o.AltFt + o.Vs * t / 60 - (UserAltFt + Math.Clamp(UserVs, -3000, 4000) * t / 60));
                if (v < 1000 && d < best) { best = d; bestT = t; bestV = v; }
            }
            if (best >= 3.5) continue;
            ActOnUserLoss(o, u, $"near your climb-out, {(o.Pos - u).Length / nm:0.0} nm and {Math.Abs(o.AltFt - UserAltFt):0} ft now, {best:0.0} nm and {bestV:0} ft in {bestT:0} s");
        }
    }

    private static string RelWords(Relation r) => r switch
    {
        Relation.AheadSameWay => "ahead of", Relation.BehindSameWay => "behind", Relation.MergingAhead => "merging ahead of",
        Relation.MergingBehind => "merging behind", Relation.Crossing => "crossing", Relation.Opposite => "opposite", _ => "near",
    };
    private static string UserAdvisorTypeWords(string? t) => (t ?? "").Length > 0 ? t! : "aircraft";

    private bool Logged(string key)
    {
        if (_pictureLogged.TryGetValue(key, out var at) && Time - at < (key == "picture" ? 60 : 120)) return false;
        _pictureLogged[key] = Time;
        return true;
    }

    /// <summary>Room in front of an aircraft to fly faster: nobody ahead of it on its way (another of LAIA's aircraft whose
    /// predicted place comes within the floor plus 3 nm of it in the next 10 minutes at the faster speed).</summary>
    private bool RoomAhead(Flight f, double k)
    {
        foreach (var x in Flights)
        {
            if (x == f || x.Done || x.OnGround || x.Path is null || x.Kind != "arrival" || x == UserArr) continue;
            if ((x.Pos - f.Pos).Length > 60 * Geo2.MPerNm) continue;
            if (V2.Dot(x.Pos - f.Pos, V2.FromBearing(f.Heading)) < 0) continue;   // behind it
            for (var t = 0.0; t <= 600; t += 20)
            {
                var a = FlightAhead(f, t, k); var b = FlightAhead(x, t);
                if (t > 0 && (a.toGoNm < 12 || b.toGoNm < 12)) break;
                if ((a.p - b.p).Length / Geo2.MPerNm < TargetNm(a.p, f.AltFt, false)) return false;
            }
        }
        return true;
    }

    /// <summary>The largest realistic speed for the pilot that keeps the gap behind it — a standard ATC speed, never below
    /// what the aircraft can fly there (250 above 10,000 ft; Mach .74 at cruise) — or the slowest when none does.</summary>
    private (string words, string key, bool enough)? SpeedFor(Flight o, double target)
    {
        var iasNow = Wind.Cas(Math.Max(120, UserGs + WindAt(UserAltFt).Headwind(UserTrack)), UserAltFt);
        if (UserAltFt >= 28000)
        {
            var mNow = Wind.MachFromCas(iasNow, UserAltFt);
            for (var m = Math.Round(mNow - 0.02, 2); m >= 0.739; m = Math.Round(m - 0.02, 2))
            {
                var k = Wind.CasFromMach(m, UserAltFt) / iasNow;
                var desc = Math.Max(250, Math.Round(Math.Min(300, 300 * k) / 10) * 10);
                if (Closest(o, k).minNm >= target) return ($"reduce to Mach {m:.00}, then {desc:0} kt in the descent,", $"m:{m:0.00}", true);
                if (m - 0.02 < 0.739) return ($"reduce to Mach {m:.00}, then 250 kt in the descent", $"m:{m:0.00}", false);
            }
            return null;
        }
        var floor = UserAltFt > 10500 ? 250.0 : 210.0;
        double? last = null;
        foreach (var kt in new double[] { 300, 280, 250, 230, 210 })
        {
            if (kt > iasNow - 8 || kt < floor) continue;
            last = kt;
            if (Closest(o, kt / iasNow).minNm >= target) return ($"reduce to {kt:0} kt", $"k:{kt:0}", true);
        }
        return last is { } l ? ($"reduce to {l:0} kt", $"k:{l:0}", false) : null;
    }
}

/// <summary>
/// The shared picture on the ground (continuity review P4, agreed 28 Dec after KLAX: AAL274, a 777 600 m ahead of the pilot
/// on his route and going his way, was stopped "for your aircraft — its way ahead joins yours" because it had started its
/// turn onto L and its direction no longer matched a straight line off his nose within 60°; both stopped, it then turned in
/// place to "go round another way", and his own route check saw it facing him and re-routed him). Who is ahead of the
/// pilot is decided along the pilot's taxi route — not a line off their nose — and an aircraft ahead of them on it, going
/// their way, is traffic they follow: it never holds for them, never makes them re-route, and isn't called "coming at you".
/// </summary>
public sealed partial class TrafficWorld
{
    /// <summary>Ahead of the pilot on their taxi route and going their way: on the route (within 40 m) further along than
    /// them, and moving along it (its heading, or the way its own route goes over the next 150 m, within 90° of the route
    /// there). Without a route: ahead within 35 m of their line and going within 90° of their way (over the next 100 m of
    /// its own route, not just its nose right now).</summary>
    internal bool AheadOnUserRoute(Flight f)
    {
        if (UserPos is not { } u || !f.OnGround) return false;
        var route = _userTaxiRoute;
        if (route is { Count: >= 2 })
        {
            var pts = new List<V2> { u };
            pts.AddRange(route.Select(n => Apt.Nodes[n]));
            (double s, double off, double dir) Proj(V2 p)
            {
                double bs = double.NaN, bo = double.MaxValue, bd = 0, run = 0;
                for (var i = 1; i < pts.Count; i++)
                {
                    var a = pts[i - 1]; var ab = pts[i] - a; var L = ab.Length;
                    if (L < 1) continue;
                    var t = Math.Clamp(V2.Dot(p - a, ab) / (L * L), 0, 1);
                    var o = (p - (a + ab * t)).Length;
                    if (o < bo) { bo = o; bs = run + L * t; bd = ab.Bearing; }
                    run += L;
                }
                return (bs, bo, bd);
            }
            var (sf, off, dir) = Proj(f.Pos);
            if (off <= 40 && sf > 10)
            {
                if (Math.Abs(Geo2.Diff(f.Heading, dir)) < 90) return true;
                if (f.Path is { } path)
                {
                    var ahead = path.At(Math.Min(path.Length, f.S + 150)).p;
                    var (sa, oa, _) = Proj(ahead);
                    if (oa <= 40 && sa > sf + 30) return true;   // its own way runs along the pilot's route, further on
                }
            }
            return false;
        }
        var fwd = V2.FromBearing(UserTrack);
        var rel = f.Pos - u;
        if (V2.Dot(rel, fwd) <= 0 || Math.Abs(rel.X * fwd.Y - rel.Y * fwd.X) > 35) return false;
        var goes = f.Path is { } p2 ? (p2.At(Math.Min(p2.Length, f.S + 100)).p - f.Pos).Bearing : f.Heading;
        return Math.Abs(Geo2.Diff(goes, UserTrack)) < 90 || Math.Abs(Geo2.Diff(f.Heading, UserTrack)) < 90;
    }
}
