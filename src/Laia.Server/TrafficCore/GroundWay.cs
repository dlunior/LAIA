namespace Laia.Server.TrafficCore;

/// <summary>
/// The ground, seen ahead (agreed with the user, 1 Jan 2027: "LAIA knew my taxi route… should be monitoring my position, and yet still had an
/// aircraft push back and want to taxi nose to nose with me"). Every airport:
/// - before a push, its whole way out — the push, the engine start, the taxi until it's clear of the lane — is held against every
///   aircraft taxiing and the pilot (his route and where he is now). Where it would meet one head-on: out by a parallel real traffic
///   uses, else it waits at the gate;
/// - one already taxiing that would meet another (or the pilot) head-on goes round by a real parallel, decided early, and only when
///   that really clears the other; else it waits before the stretch. For the pilot it's always LAIA's aircraft that moves or waits.
/// </summary>
public sealed partial class TrafficWorld
{
    private readonly record struct Taxier(string Name, List<int> Route, V2 Pos, double Hdg, double Gs, Flight? F);

    /// <summary>Lines taken by at least this many real aircraft, that way: a side-step real traffic makes too.</summary>
    private const int SideStepReal = 20;

    /// <summary>For the tests: the pilot taxiing along these points.</summary>
    internal void UserTaxiForTest(List<int> route)
    {
        _userTaxiRoute = route; _userPushed = true;
        UserTaxi = (route.Select(n => Apt.Map.ToLatLon(Apt.Nodes[n])).Select(q => new[] { q.lat, q.lon }).ToList(), "test");
    }

    /// <summary>The pilot as one of the aircraft taxiing: on the route he was given, moving or about to (not parked on a stand).</summary>
    private Taxier? UserTaxier()
    {
        if (!UserOnGround || UserPos is not { } u || _userTaxiRoute is not { Count: > 1 } r || UserTaxi is null) return null;
        if (!_userLandedHere && !_userPushed) return null;
        if (UserGs < 2 && Apt.Spots.Any(sp => (sp.P - u).Length < sp.RadiusM + 5)) return null;
        return new Taxier($"{UserCallsign} (you)", r, u, UserTrack, UserGs, null);
    }

    private IEnumerable<Taxier> OtherTaxiers(Flight? f)
    {
        foreach (var o in Flights)
        {
            if (o == f || o.Done || !o.OnGround) continue;
            if (o.Phase is "taxi" or "taxi in" or "landing roll" && o.TaxiRoute is { Count: > 1 } r) yield return new Taxier(o.Callsign, r, o.Pos, o.Heading, o.Gs, o);
            else if (o.Phase is "pushback" or "engine start" && o.PushWay is { Count: > 1 } w) yield return new Taxier(o.Callsign, w, o.Pos, double.NaN, 0, o);
        }
        if (UserTaxier() is { } me) yield return me;
    }

    /// <summary>Which line of a route something is on, and how far into it; not on one yet: its start (or nearest point), 0 m in.</summary>
    private int OnRoute(List<int> r, V2 p, double hdg, out double into)
    {
        into = 0; var best = -1; var bd = 40.0;
        for (var i = 0; i + 1 < r.Count; i++)
        {
            var a = Apt.Nodes[r[i]]; var ab = Apt.Nodes[r[i + 1]] - a; var len = ab.Length;
            if (len < 1) continue;
            var t = Math.Clamp(V2.Dot(p - a, ab) / (len * len), 0, 1); var off = (p - (a + ab * t)).Length;
            if (off < bd && (double.IsNaN(hdg) || V2.Dot(ab.Unit, V2.FromBearing(hdg)) > 0.3)) { bd = off; best = i; into = t * len; }
        }
        if (best >= 0) return best;
        var k = 0; var kd = double.MaxValue;
        for (var i = 0; i + 1 < r.Count; i++) { var d = (Apt.Nodes[r[i]] - p).Length; if (d < kd) { kd = d; k = i; } }
        return k;
    }

    /// <summary>The stretch both will use, opposite ways: how far on it starts for the first, how far for the other, and how long it is (m).</summary>
    private (double meS, double itS, double shared, int node)? HeadOn(List<int> mine, int i0, double into, double maxRun, Taxier o)
    {
        var ahead = new Dictionary<(int, int), double>(); var run = -into;
        for (var i = i0; i + 1 < mine.Count && run < maxRun; i++)
        {
            ahead[(mine[i], mine[i + 1])] = Math.Max(0, run);
            run += (Apt.Nodes[mine[i + 1]] - Apt.Nodes[mine[i]]).Length;
        }
        var q = o.Route; var j0 = OnRoute(q, o.Pos, o.Hdg, out var ointo);
        double meS = double.MaxValue, itS = double.MaxValue, shared = 0, go = -ointo; var node = -1;
        for (var j = j0; j + 1 < q.Count && go < 2500; j++)
        {
            var len = (Apt.Nodes[q[j + 1]] - Apt.Nodes[q[j]]).Length;
            if (ahead.TryGetValue((q[j + 1], q[j]), out var at))
            {
                if (at < meS) { meS = at; node = q[j + 1]; }
                itS = Math.Min(itS, Math.Max(0, go)); shared += len;
            }
            go += len;
        }
        return shared < 40 ? null : (meS, itS, shared, node);   // under 40 m: a junction, not a lane
    }

    /// <summary>Its way from the end of its push to the runway, as the taxi-out will plan it.</summary>
    private List<int>? WayOut(Flight f, PushPlan plan, int hold, Func<int, int, double, double> cost)
    {
        if (hold < 0) return null;
        var from = TaxiStartNode(plan.End, plan.EndHeading, plan.EndNode);
        if (from < 0) return null;
        var nose = V2.FromBearing(plan.EndHeading); var behind = new HashSet<int>();
        for (var i = 0; i < Apt.TaxiPointCount; i++) { var v = Apt.Nodes[i] - plan.End; if (v.Length < 40 && V2.Dot(v, nose) < -2 && i != from) behind.Add(i); }
        foreach (var e in Apt.Adj[from])
            if (e.B != hold && V2.Dot((Apt.Nodes[e.B] - Apt.Nodes[from]).Unit, nose) < ((Apt.Nodes[from] - plan.End).Length < 60 ? 0.0 : -0.5)) behind.Add(e.B);
        return Apt.Route(from, hold, ActiveRunways(), behind, cost) ?? Apt.Route(from, hold, ActiveRunways(), null, cost);
    }

    /// <summary>Who it would meet head-on on its way out if it pushed now, and where; null when nobody.</summary>
    private (Taxier o, string on)? MeetsOnWayOut(List<int> way, double pushM)
    {
        var start = pushM / 1.5 + 45;                       // the push at walking pace, then the engines
        foreach (var o in OtherTaxiers(null))
        {
            if (HeadOn(way, 0, 0, 1500, o) is not { } h) continue;
            double a0 = start + h.meS / 7, a1 = a0 + h.shared / 7;
            var v = Math.Max(o.Gs, 12) * Kt;
            var wait = o.F?.Phase is "pushback" or "engine start" ? 60 : 0;
            double b0 = wait + h.itS / v, b1 = b0 + h.shared / v;
            if (a0 - 30 < b1 && b0 - 30 < a1)
                return (o, h.node >= 0 && TaxiwayAt(Apt.Nodes[h.node], o.Hdg) is { } tw ? $" on {tw}" : "");
        }
        return null;
    }

    /// <summary>True when the push must wait at the gate for its way out (looked at every 3 s).</summary>
    private bool PushWayHeld(Flight f, PushPlan plan, int hold, List<V2> pushPts, double pushM)
    {
        if (Time - f.PushWayAt < 3) return f.PushWayHeld;
        f.PushWayAt = Time; f.PushWayHeld = false;
        string? who = null, why = null; var user = false;
        // The pilot about to taxi through where it pushes: his route, a minute and a half on.
        if (UserTaxier() is { } me)
        {
            var i0 = OnRoute(me.Route, me.Pos, me.Hdg, out var into); var left = Math.Max(me.Gs, 8) * Kt * 90 + into;
            for (var i = i0; i + 1 < me.Route.Count && left > 0 && who is null; i++)
            {
                var a = Apt.Nodes[me.Route[i]]; var ab = Apt.Nodes[me.Route[i + 1]] - a; var len = ab.Length;
                if (len < 1) continue;
                for (var s = i == i0 ? into : 0; s <= Math.Min(len, left); s += 15)
                    if (pushPts.Any(pp => (pp - (a + ab * (s / len))).Length < 45)) { who = me.Name; why = "about to taxi past behind it"; user = true; break; }
                left -= len;
            }
        }
        if (who is null)
        {
            var flow = _flow; var inb = f.Kind == "arrival";
            var plain = WayOut(f, plan, hold, flow is null ? (_, _, _) => 0 : (u, v, l) => flow.Cost(u, v, l, inb));
            var way = plain;
            if (plain is not null && MeetsOnWayOut(plain, pushM) is { } m0)
            {
                // By a parallel first — only one real aircraft use, and only if it really clears them.
                var round = WayOut(f, plan, hold, TaxiCost(f)); var old = new HashSet<(int, int)>(plain.Zip(plain.Skip(1)));
                var real = round is not null && flow is { KnowsLines: true } && round.Zip(round.Skip(1)).Where(e => !old.Contains(e)).Select(e => flow.RealUse(e.First, e.Second)).DefaultIfEmpty(0).Min() >= SideStepReal;
                if (real && MeetsOnWayOut(round!, pushM) is null)
                {
                    way = round;
                    if (f.PushWayNote != "round" + m0.o.Name) { f.PushWayNote = "round" + m0.o.Name; Log($"{f.Callsign}: will taxi out {(RouteWords(round!) is { Length: > 0 } w ? "via " + w : "the other way")}, as real traffic also goes — {m0.o.Name} is coming the other way{m0.on}"); }
                }
                else { who = m0.o.Name; why = $"coming the other way{m0.on}; they'd meet nose to nose"; user = m0.o.F is null; }
            }
            f.PushWay = way;
        }
        if (who is null) { if (!double.IsNaN(f.PushWaySince)) Log($"{f.Callsign}: push no longer held ({Time - f.PushWaySince:0} s)"); f.PushWaySince = double.NaN; return false; }
        if (double.IsNaN(f.PushWaySince)) { f.PushWaySince = Time; Log($"{f.Callsign}: push held at the gate — {who} is {why}"); }
        // Not for ever: three minutes for the pilot stopped somewhere on the way, four for the others.
        var held = Time - f.PushWaySince;
        if (user ? UserGs < 1 && held > 180 : held > 240) { if (f.PushWayNote != "go") { f.PushWayNote = "go"; Log($"{f.Callsign}: held {held / 60:0} min for {who} — pushes now"); } return false; }
        return f.PushWayHeld = true;
    }

    /// <summary>
    /// The stretch ahead another (or the pilot) will use the other way, one already taxiing: round by a real parallel when that clears them, decided
    /// as soon as it's seen; else, at the stretch, it waits before it until they're out (4 minutes at most, then the ground rules take it).
    /// For the pilot always this one; of two of LAIA's the one further from the stretch.
    /// </summary>
    private bool LaneWait(Flight f, out Flight? by)
    {
        by = null;
        if (f.Phase is not ("taxi" or "taxi in") || f.TaxiRoute is not { Count: > 1 } r || Time < f.LaneFreeUntil) { f.LaneFor = null; f.LaneUser = false; return false; }
        if (Time - f.LaneAt < 1) { by = f.LaneFor is { Done: false } lf ? lf : null; return by is not null || f.LaneUser; }
        f.LaneAt = Time; f.LaneFor = null; f.LaneUser = false;
        var i0 = LaneIndex(f, out var into);
        if (i0 < 0) return false;
        foreach (var o in OtherTaxiers(f))
        {
            if (o.F is { } of && ((f.Ignore == of || f.IgnoreAll?.Contains(of) == true) && Time < f.IgnoreUntil || of.LaneFor == f)) continue;
            if (o.F is null && AheadOnUserRoute(f)) continue;            // going his way, in front of him: he follows it
            if ((o.Pos - f.Pos).Length > 2000 || HeadOn(r, i0, into, 1200, o) is not { } h) continue;
            if (h.meS < 15) continue;                                   // already in it
            double tm = h.meS / 7, tmEnd = tm + h.shared / 7, v = Math.Max(o.Gs, 10) * Kt, to = h.itS / v, toEnd = to + h.shared / v;
            if (tmEnd + 20 < to || toEnd + 10 < tm) continue;           // one is through before the other gets there
            // It's further from it than this one: that one waits. Never the pilot.
            if (o.F is not null && h.itS > h.meS && h.itS > 60) continue;
            // Early: the other way round, where real aircraft go, if that truly clears them.
            if (_flow is { KnowsLines: true } && (f.SideStepFor != o.Name || Time - f.SideStepAt > 90))
            {
                f.SideStepFor = o.Name; f.SideStepAt = Time;
                if (Reroute(f, o.Pos, o.Name, realOnly: true, ok: nr => HeadOn(nr, 0, 0, 1500, o) is null)) { f.LaneSaid = null; return false; }
            }
            if (h.meS > 30 + 2 * f.Gs * Kt + f.P.LengthM) continue;      // not there yet
            // Waiting here only helps when the other then goes by clear of it (KLAX, AAL979: waited right where UAL1606 had to come out, 11 minutes).
            var blocks = false; var j0 = OnRoute(o.Route, o.Pos, o.Hdg, out _);
            for (var j = j0; j + 1 < o.Route.Count && !blocks; j++) blocks = DistToSegment(f.Pos, Apt.Nodes[o.Route[j]], Apt.Nodes[o.Route[j + 1]]) < 45;
            if (blocks && o.F is not null) continue;
            if (f.LaneSaid != o.Name) { f.LaneSaid = o.Name; f.LaneSince = Time; Log($"{f.Callsign}: waits before the stretch {o.Name} is coming along"); }
            if (Time - f.LaneSince > 240) { f.LaneFreeUntil = Time + 180; f.LaneSaid = null; return false; }
            f.LaneFor = by = o.F; f.LaneUser = o.F is null;
            return true;
        }
        f.LaneSaid = null;
        return false;
    }

    /// <summary>A push already under way across the pilot's route in the next 350 m.</summary>
    private Flight? PushAheadOfUser(V2 u)
    {
        if (UserTaxier() is not { } me) return null;
        var i0 = OnRoute(me.Route, u, me.Hdg, out var into); var left = 350 + into; var pts = new List<V2>();
        for (var i = i0; i + 1 < me.Route.Count && left > 0; i++)
        {
            var a = Apt.Nodes[me.Route[i]]; var ab = Apt.Nodes[me.Route[i + 1]] - a; var len = ab.Length;
            if (len < 1) continue;
            for (var s = i == i0 ? into : 0; s <= Math.Min(len, left); s += 15) pts.Add(a + ab * (s / len));
            left -= len;
        }
        foreach (var o in Flights)
        {
            if (o.Done || !o.OnGround || o.Path is not { } path || o.Phase is not ("pushback" or "engine start") || (o.Pos - u).Length > 450) continue;
            if (pts.Any(p => (p - o.Pos).Length < 40)) return o;
            for (var s = o.S; o.Phase == "pushback" && s <= path.Length; s += 15) { var q = path.At(s).p; if (pts.Any(p => (p - q).Length < 40)) return o; }
        }
        return null;
    }
}
