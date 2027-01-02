namespace Laia.Server.TrafficCore;

/// <summary>
/// The air core in the traffic (step 2, agreed 29 Dec): where a runway has a real band, its arrivals fly the real median way
/// (AirCore), their speed is kept inside the band (the real slowest − 15 kt to the fastest + 15, from real flights with about
/// today's wind), their height aimed at the real median and kept inside the band, the published restrictions first — met at
/// the point of the way abeam each fix. The old rescue tools (vectors off the way, the trombone, fans and cone picks, the
/// re-plan "from where it is", the longer way to get down) are not used for them: spacing comes from speed inside the band
/// and the other real ways (an earlier turn in, a longer downwind). A runway with no band keeps LAIA's own rules (logged).
/// Off unless <see cref="UseAirCore"/> is set — the flight tests run both, side by side, until the new core beats the old.
/// </summary>
public sealed partial class TrafficWorld
{
    /// <summary>The real bands for this airport (RealBands), when known.</summary>
    public RealBands? Bands { get; set; }
    /// <summary>Fly arrivals with the air core where there's a band.</summary>
    public bool UseAirCore { get; set; }
    /// <summary>Flying live (not a replay, whose result mustn't depend on how fast the machine is).</summary>
    public bool LivePlanning { get; set; }
    private int _acPlans; private double _acMs, _acMax, _acSaidAt = double.NaN;
    /// <summary>What the air core is doing here now, for the admin page and the log.</summary>
    public string AirCoreSummary { get; private set; } = "";

    /// <summary>Switched on or off while running (the live test). Off: everything flying keeps the way it has and the current
    /// rules take it over from there.</summary>
    public void SetAirCore(bool on, RealBands? bands)
    {
        if (bands is not null) Bands = bands;
        LivePlanning = true;
        var use = on && Bands is not null;
        if (use == UseAirCore)
        {
            if (on && !use && AirCoreSummary.Length == 0)
            {
                AirCoreSummary = $"{Apt.Icao}: no real tracks here yet — the old rules fly it";
                Log($"New air core — {AirCoreSummary}");
            }
            return;
        }
        UseAirCore = use;
        AirCoreSummary = use ? $"{Apt.Icao}: on" : "";
        if (!use) foreach (var f in Flights.ToList()) f.AirCore = false;
        Log($"{Apt.Icao}: the new air core is {(use ? "ON" : "off — the old rules fly everything")}");
    }

    /// <summary>An arrival just made that has no real way in although its runway has real tracks: not flown (user, 30 Dec).</summary>
    internal bool NoRealWayIn(Flight f) => UseAirCore && !f.AirCore && !f.Test && f.Kind == "arrival" && f.Rwy is { } r && Bands?.For(r.Ident, true) is not null;
    private readonly Dictionary<Flight, double> _acTried = new();
    private readonly Dictionary<string, int> _acOld = new();
    /// <summary>Counts what still used LAIA's old rules, or was put off, while the air core is on.</summary>
    private void AirCoreOld(string what) { if (UseAirCore) lock (_acOld) _acOld[what] = _acOld.GetValueOrDefault(what) + 1; }

    /// <summary>
    /// A go-around as real ones off this final were flown (agreed 10 Dec, built 30 Dec): from the real go-arounds learned for the
    /// runway, the first clear of everyone for the next 4 minutes, from where the aircraft is round to the landing, at their
    /// heights. False when none are known here.
    /// </summary>
    private bool FlyRealGoAround(Flight f, RunwayEnd rwy)
    {
        if (!UseAirCore || f.Test || f.Path is null) return false;
        if (Bands?.For(rwy.Ident, true)?.GoArounds is not { Count: > 0 } list) { AirCoreOld("go-arounds (no real one known for the runway)"); return false; }
        var nm = Geo2.MPerNm; var p = f.Pos; var dirNow = f.Path.At(Math.Clamp(f.S, 0, f.Path.Length)).dir;
        (List<V2> pts, List<double> alt, List<double> gs)? pick = null; string? meets = null;
        foreach (var raw in list)
        {
            var t = RealBands.Unpack(raw);
            var i0 = t.FindIndex(q => rwy.Along(q.p) > rwy.Along(p) + 0.8 * nm || Math.Abs(rwy.Offset(q.p)) > 0.8 * nm);
            if (i0 < 0) continue;
            var use = t.Skip(i0).ToList();
            while (use.Count > 3 && rwy.Along(use[^1].p) > -0.5 * nm) use.RemoveAt(use.Count - 1);
            if (use.Count < 6 || rwy.Along(use[^1].p) > 0) continue;
            var c = (new[] { p }.Concat(use.Select(q => q.p)).ToList(), new[] { f.AltFt }.Concat(use.Select(q => q.alt)).ToList(), new[] { f.Gs }.Concat(use.Select(q => q.gs)).ToList());
            pick ??= c;
            if (PlannedMeet(f, c.Item1) is { } m) { meets ??= m; continue; }
            pick = c; meets = null; break;
        }
        if (pick is not { } w) { AirCoreOld("go-arounds (no real one usable from there)"); return false; }
        var pts = w.pts.ToList(); var thr = pts.Count; pts.Add(rwy.Threshold); pts.Add(rwy.FarEnd);
        f.Path = AirPath(pts, i => i >= thr ? 1 : i < w.gs.Count && !double.IsNaN(w.gs[i]) ? Math.Clamp(w.gs[i], 160, 250) : 190, 4000, from: f, fromDir: dirNow);
        f.ThrS = f.Path.PointS[thr]; f.S = 0;
        f.AirCore = false; f.AirCoreWay = null; f.RealGoAround = true;
        f.LandingChecked = false; f.StableChecked = false;
        f.SpeedLimits.Clear(); f.AltLimits.Clear(); f.Checks.Clear(); f.Fixes.Clear(); f.FixEtas.Clear();
        // Their heights only from where they'd climbed away (30 Dec, KATL DAL2979: the low part they were taken from, "800–1,600 ft",
        // became ceilings, it came round at 500 ft 12 nm out and went around again, and again), and never under 1,500 ft above
        // the field before its last 6 nm.
        var up = w.alt.FindIndex(1, a => a > rwy.ElevationFt + 2000);
        if (up < 0) up = w.pts.Count;
        for (var i = up; i < w.pts.Count; i++)
        {
            var s = f.Path.PointS[i];
            if (s < 5 * nm || s > f.ThrS - 6 * nm || f.AltLimits.Count > 0 && s - f.AltLimits[^1].S < 2 * nm) continue;
            var a0 = Math.Max(w.alt[i], rwy.ElevationFt + 1900);
            f.AltLimits.Add((s, Math.Round((a0 - 400) / 100) * 100, Math.Round((a0 + 400) / 100) * 100));
        }
        f.Route = $"a real go-around off {rwy.Ident}";
        RefreshEta(f);
        Log($"{f.Callsign}: flies a real go-around off {rwy.Ident}, {f.ThrS / nm:0} nm round to land{(meets is null ? "" : $" — each known one would come near {meets}; the separation watch has it")}");
        return true;
    }

    /// <summary>
    /// Out of room behind the one ahead, on the air core: on the final a real go-around; before it, a longer real way in that finds
    /// most of the time. (Never for the pilot's separation: that turns off at once, as before.) False when neither fits.
    /// </summary>
    private bool RealBreakOff(Flight f, RunwayEnd rwy, string why)
    {
        if (!UseAirCore || f.Test || Bands?.For(rwy.Ident, true) is not { } band) return false;
        if (UserCallsign.Length > 0 && why.Contains(UserCallsign)) { AirCoreOld("turned off for the pilot"); return false; }
        var dth = (f.ThrS - f.S) / Geo2.MPerNm;
        if (dth < 10 && band.GoArounds.Count > 0) { _breakoffs++; f.BreakOffs++; GoAround(f, why); return true; }
        if (f.AirCore && !double.IsNaN(f.EtaSec))
        {
            var need = Math.Max(30, EarliestSlot(rwy.Runway, Time + f.EtaSec, f) - (Time + f.EtaSec));
            f.AirCoreRetimeAt = -1e9;
            f.BreakingOff = true; double left;
            try { left = AirCoreRetime(f, need, why); } finally { f.BreakingOff = false; }
            if (!double.IsNaN(left) && left < need * 0.6) { f.LastVector = Time; f.LastTrombone = Time; return true; }
        }
        // A real flight's longer way in from about here, the one nearest the time to lose that's clear of everyone.
        {
            var needS = Math.Max(60, EarliestSlot(rwy.Runway, Time + f.EtaSec, f) - (Time + f.EtaSec));
            foreach (var w in AirCore.FlownOptions(band, rwy, f.Pos, f.Heading).Where(w => !double.IsNaN(f.EtaSec) && w.Seconds - f.EtaSec > needS * 0.6 && w.Seconds - f.EtaSec < needS * 2 + 90)
                         .OrderBy(w => Math.Abs(w.Seconds - f.EtaSec - needS)).Take(8))
            {
                if (PlannedMeet(f, w.Pts) is not null) continue;
                var more = w.Seconds - f.EtaSec;
                SetAirCoreWay(f, rwy, band, w.Pts, w.Alt, w.Gs, w.How, w.MinAircraft);
                f.S = 0; f.Frozen = false; f.Rejoin = true; f.AirCoreHow = w.How; f.AirCorePlannedAt = Time; f.LastVector = Time; f.LastTrombone = Time; f.BreakOffs++; _breakoffs++;
                if (f.Phase is "final" or "approach") f.SetPhase(w.LengthNm > 12 ? "arriving" : "approach", Time);
                RefreshEta(f);
                Log($"{f.Callsign}: {w.How} — {more:+0} s ({why}; {needS:0} s wanted), {w.LengthNm:0} nm to land");
                return true;
            }
        }
        AirCoreOld("break-offs (no real way that long)");
        return false;
    }

    /// <summary>Every 5 minutes: how much of the traffic flies on it and what its planning costs this machine.</summary>
    private void AirCoreReport()
    {
        if (double.IsNaN(_acSaidAt)) _acSaidAt = Time;
        if (Time - _acSaidAt < 300) return;
        _acSaidAt = Time;
        var air = Flights.Where(f => !f.Done && !f.OnGround).ToList();
        AirCoreSummary = $"{Apt.Icao}: {air.Count(f => f.AirCore || f.RealGoAround)} of {air.Count} in the air on it{(_acOld.Count == 0 ? "" : "; not on it so far: " + string.Join(", ", _acOld.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}")))}; planning {_acPlans} times in 5 min, {(_acPlans > 0 ? _acMs / _acPlans : 0):0} ms on average, {_acMax:0} ms at most";
        Log("New air core — " + AirCoreSummary);
        _acPlans = 0; _acMs = 0; _acMax = 0;
    }
    private readonly HashSet<string> _airCoreNoted = new();

    private double TailwindKt(double altFt, double dirDeg) => -WindAt(altFt).Headwind(dirDeg);

    /// <summary>
    /// The arrival's way in from the band: from where it starts (after any en-route points still ahead of it that are outside
    /// the band — its real route between the airports), the real median way to its runway. False when there's no band for
    /// the runway or no median way could be made (LAIA's own rules then, logged once per runway).
    /// </summary>
    private bool TryAirCorePath(Flight f, RunwayEnd rwy, V2 start)
    {
        if (UseAirCore && Bands?.For(rwy.Ident, true) is null) AirCoreOld($"arrivals to {rwy.Ident} (under 30 real ones)");
        if (!UseAirCore || Bands?.For(rwy.Ident, true) is not { } band) return false;
        var nm = Geo2.MPerNm;
        var lead = new List<V2>();
        var p0 = start;
        // The real route between the airports first, until it meets the band.
        // Only what's still ahead of it, and only far out (30 Dec, KDEN: FFT4766, given a new way 39 nm out, got its whole route from
        // the other airport put in front of it — 662 nm to land; UAL1435 387 nm).
        if (f.Via is { Count: > 0 } via && (start - rwy.Threshold).Length > 60 * nm)
            foreach (var v in via)
            {
                if ((v - rwy.Threshold).Length > (p0 - rwy.Threshold).Length - nm) continue;
                var dirV = (v - p0).Bearing;
                if (RealBands.Look(band, p0, dirV).Inside) break;
                lead.Add(v); p0 = v;
            }
        var dir0 = lead.Count > 0 ? (lead[^1] - (lead.Count > 1 ? lead[^2] : start)).Bearing
                 : f.Path is not null && (f.Pos - start).Length < nm ? f.Heading : (rwy.Threshold - start).Bearing;
        var way = AirCore.Median(band, rwy, p0, dir0, TailwindKt(Math.Max(f.AltFt, 3000), dir0));
        if (way is null)
        {
            if (_airCoreNoted.Add("nomed" + f.Callsign)) Log($"{f.Callsign}: no real way to {rwy.Ident} from {(p0 - rwy.Threshold).Length / nm:0} nm out ({AirCore.LastWhy})");
            return false;
        }
        // On its own STAR far out (ProcedureCone.cs): another real flight's way that is, when this one isn't.
        if (OffItsStar(f, lead.Prepend(start).Concat(way.Pts).ToList()) > 4
            && AirCore.FromLibrary(band, rwy, p0, dir0, TailwindKt(Math.Max(f.AltFt, 3000), dir0), 24).Where(o => OffItsStar(f, lead.Prepend(start).Concat(o.Pts).ToList()) <= 4)
                .OrderBy(o => Math.Abs(o.LengthNm - way.LengthNm)).FirstOrDefault() is { } onStar) way = onStar;
        // The gate, from where it has joined the band: never a way that leaves it.
        // (From the spot where it joins — the way's own join, not the first point that happens to look inside toward the field.)
        if (way.How != AirCore.FlownHow && AirCore.Gate(band, way.Pts.Skip(Math.Max(0, way.Join)).ToList()) is { } outAt)
        {
            if (_airCoreNoted.Add("gate" + f.Callsign)) Log($"{f.Callsign}: its median way to {rwy.Ident} leaves the real band {outAt:0} nm after joining it — not given; LAIA's own rules for it");
            return false;
        }
        // One already near the field: not a way that loops, or leaves the final it's on.
        if (f.Path is not null && (f.Pos - start).Length < nm && (start - rwy.Threshold).Length < 60 * nm && WayProblem(f, rwy, way.Pts) is { } wp)
        {
            if (_airCoreNoted.Add("loop" + f.Callsign + rwy.Ident)) Log($"{f.Callsign}: the real way to {rwy.Ident} from here isn't given — {wp}");
            return false;
        }
        SetAirCoreWay(f, rwy, band, lead.Prepend(start).Concat(way.Pts.Skip(1)).ToList(),
            Enumerable.Repeat(double.NaN, lead.Count + 1).Concat(way.Alt.Skip(1)).ToList(),
            Enumerable.Repeat(double.NaN, lead.Count + 1).Concat(way.Gs.Skip(1)).ToList(), way.How, way.MinAircraft);
        f.AirCoreHow = way.How; f.AirCoreUrgent = true;   // planned clear at the next pass, with everyone in place
        return true;
    }

    /// <summary>
    /// Why a new way isn't given to an aircraft in the air, or null (30 Dec, KDEN, the first live arrival: UAL566 established 14 nm out
    /// was sent back round a "longer downwind" of 614° of turning; the new core was inside the real tracks 85% of the time against
    /// 95% for the old): one lined up on its final stays on it; no turning straight back; and with what it has flown, no
    /// more turning within 30 nm than 98 in 100 real arrivals to the runway do.
    /// </summary>
    private string? WayProblem(Flight f, RunwayEnd rwy, List<V2> pts)
    {
        var nm = Geo2.MPerNm;
        if (LinedUp(f) && pts.Any(p => Math.Abs(rwy.Offset(p)) > 0.8 * nm)) return "it's lined up on its final and would leave it";
        // Sooner in, but too high to get down by there (KDEN UAL338, 31 Dec: turned in 5 nm sooner, 900 ft above the glidepath at the runway).
        var len = 0.0; for (var i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length / nm;
        // Well ahead of the pilot and sent so far round that it lands in his place (KSJC ASA839, 31 Dec: 22 nm longer, from four minutes ahead of him to one,
        // 1.6 nm from him at the merge).
        if (f.Path is not null && UserArr is { } me && me.EtaSec > 0 && me.Rwy?.Runway == rwy.Runway && f.UserSideKnown && !f.BehindUser && !double.IsNaN(f.EtaSec) && f.EtaSec < me.EtaSec - 90
            && len > (f.ThrS - f.S) / nm + 1 && f.EtaSec + (len - (f.ThrS - f.S) / nm) / 230 * 3600 > me.EtaSec - Math.Min(150, me.EtaSec - f.EtaSec - 10)) return "it would land in the pilot's place";
        if (len < 40 && f.Path is not null && len < (f.ThrS - f.S) / nm - 0.5 && TooHigh(f, rwy, len)) return "it's too high to be in that soon";
        var run = 0.0;
        for (var i = 1; i < pts.Count && run < 3 * nm; i++)
        {
            var seg = pts[i] - pts[i - 1];
            if (seg.Length < 0.2 * nm) continue;
            run += seg.Length;
            if (Math.Abs(Geo2.Diff(f.Heading, seg.Bearing)) > 110) return "it would turn straight back";
        }
        var most = ShapeReference("arrival", rwy) is { N: >= 30 } tref ? tref.TurnP98 : 330;
        double Turning(IEnumerable<V2> q) { var w = q.ToList(); return w.Count >= 3 ? TrackShape.Turning(TrackShape.Resample(TrackShape.Inside(w, rwy.Threshold, true))) : 0; }
        var flown = f.Flown.Where(q => (q.p - rwy.Threshold).Length < TrackShape.RadiusNm * nm).Select(q => q.p).ToList();
        var turn = Turning(flown.Concat(pts));
        // One that has already turned that much (moved runways, held): judged on the new way alone.
        if (turn > most && Turning(flown) > most * 0.6) turn = Turning(pts) + 60;
        return turn > most ? $"it would turn {turn:0}° in all, more than real arrivals do ({most:0}° at most)" : null;
    }

    /// <summary>
    /// Puts an air-core way on the flight: its path (to the threshold, then the runway), the published restrictions of its
    /// STAR met at the point of the way abeam each fix (within 5 nm), and its height kept near the real median (no more than
    /// 300 ft above it nor 500 ft below it, never outside the band) where no published restriction applies within 2 nm.
    /// </summary>
    private void SetAirCoreWay(Flight f, RunwayEnd rwy, RealBands.Band band, List<V2> pts, List<double> alt, List<double> gs, string how, int minN)
    {
        var nm = Geo2.MPerNm;
        // A small circle in it (two real ways joined, a real flight's hold) is left out.
        var kept = LoopGuard.WithoutLoops(pts, rwy.Threshold);
        if (kept.Count < pts.Count)
        {
            Log($"{f.Callsign}: a circle left out of its way to {rwy.Ident} ({how})");
            pts = kept.Select(i => pts[i]).ToList(); alt = kept.Select(i => alt[i]).ToList(); gs = kept.Select(i => gs[i]).ToList();
        }
        f.AirCoreWay = new AirCore.Way(pts.ToList(), alt.ToList(), gs.ToList(), Enumerable.Range(1, pts.Count - 1).Sum(i => (pts[i] - pts[i - 1]).Length) / nm, minN, how);   // read by the landing-time estimate
        f.VectorRejoinS = double.NegativeInfinity; f.DetourSec = 0;
        var route = pts.ToList();
        // The threshold is the way's last point: route ends threshold, far end.
        if ((route[^1] - rwy.Threshold).Length < 50) route.RemoveAt(route.Count - 1);
        var thrIndex = route.Count;
        route.Add(rwy.Threshold); route.Add(rwy.FarEnd);
        double AltAt(int i) => i >= thrIndex ? 0 : i < alt.Count && !double.IsNaN(alt[i]) ? alt[i] : Math.Max(rwy.ElevationFt + 3000, f.AltFt);
        var temp = AirPath(route, _ => 250, 6000);
        var thrS0 = temp.PointS[thrIndex];
        f.Path = AirPath(route, i =>
        {
            if (i >= thrIndex) return 1;
            var g = i < gs.Count && !double.IsNaN(gs[i]) ? gs[i] : 250;
            return Math.Clamp(g, 140, 320) * 1.05;
        }, 6000, from: f, altAt: i => Math.Clamp(AltAt(i), rwy.ElevationFt + 1000, Math.Max(24000, f.CruiseFt > 0 ? f.CruiseFt : f.AltFt)));
        f.ThrS = f.Path.PointS[thrIndex];
        f.AppNm = f.ThrS / nm; f.StarNm = f.AppNm;
        f.LandingChecked = false; f.StableChecked = false;
        // The STAR's restrictions, at the point of the way abeam each fix.
        var star = PickStar(f, rwy, out var legs);
        var starPts = star is null ? new List<AirPoint>() : Apt.LegsToPoints(legs, route[0], 11000, out _);
        f.SpeedLimits.Clear(); f.AltLimits.Clear(); f.Fixes.Clear(); f.FixEtas.Clear(); f.FixPred10.Clear();
        var onRoute = new List<(double, AirPoint)>();
        foreach (var c in starPts)
        {
            if (c.Fix.Length == 0) continue;
            var best = -1; var bd = 5 * nm;
            for (var i = 0; i < thrIndex; i++) { var d = (route[i] - c.P).Length; if (d < bd) { bd = d; best = i; } }
            if (best < 0) continue;
            var s = f.Path.PointS[best];
            if (c.AltMinFt > 0 || c.AltMaxFt > 0) f.AltLimits.Add((s, c.AltMinFt, c.AltMaxFt));
            if (c.SpeedKt is >= 100 and < 400) f.SpeedLimits.Add((s, c.SpeedKt));
            if (!onRoute.Any(x => x.Item2.Fix == c.Fix)) onRoute.Add((s, c));
            if (!f.Fixes.Any(x => x.Fix == c.Fix)) f.Fixes.Add((s, c.Fix));
        }
        f.Fixes.Sort((a, b) => a.S.CompareTo(b.S));
        var published = f.AltLimits.ToList();
        // The real band's heights every 2 nm, aimed at the median, where no published restriction is within 2 nm.
        var bandLimits = 0;
        for (var s = f.S; s < f.ThrS - 4 * nm; s += 2 * nm)
        {
            if (published.Any(c => Math.Abs(c.S - s) < 2 * nm)) continue;
            var at = f.Path.At(s);
            var b = RealBands.Look(band, at.p, at.dir);
            if (!b.Inside || double.IsNaN(b.AltMed)) continue;
            var hi = double.IsNaN(b.AltHi) ? b.AltMed + 300 : Math.Min(b.AltHi, b.AltMed + 300);
            var lo = double.IsNaN(b.AltLo) ? b.AltMed - 500 : Math.Max(b.AltLo, b.AltMed - 500);
            if (hi > lo) { f.AltLimits.Add((s, Math.Round(lo / 100) * 100, Math.Round(hi / 100) * 100)); bandLimits++; }
        }
        f.AltLimits.Sort((a, b) => a.S.CompareTo(b.S));
        SetChecks(f, onRoute);
        f.Route = $"{(star is null ? "" : star.Name + " → ")}{how} to {rwy.Ident} (every spot flown by {minN}+ real aircraft)";
        f.AirCore = true;
        CheckLoops(f, "arrival route");
        if (_airCoreNoted.Add("way" + f.Callsign))
            Log($"{f.Callsign}: air core — {how} to {rwy.Ident}, {f.ThrS / nm:0} nm; {published.Count} published restriction(s) met abeam their fixes, {bandLimits} real-band height limits aimed at the median");
    }

    /// <summary>
    /// Speed inside the band for an air-core arrival: the planned speed held between the real slowest − 15 kt and the
    /// fastest + 15 kt there (real flights with about today's wind), as airspeed for its height and today's wind; never below
    /// its approach speed + 10 inside 12 nm. Logged when the band cut a speed by 10 kt or more.
    /// </summary>
    /// <summary>The band's slowest ground speed (real slowest − 15) at each point of a way; 0 where there's none.</summary>
    private static double[] AirCoreSlowest(RealBands.Band band, IReadOnlyList<V2> pts, double tail)
    {
        var lo = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++)
        {
            var at = RealBands.Look(band, pts[i], (pts[i] - pts[i - 1]).Bearing, tail);
            if (at.Inside && !double.IsNaN(at.GsLo)) lo[i] = at.GsMin;
        }
        return lo;
    }

    /// <summary>The ground speeds an air-core arrival really flies along its way, by nm to the threshold (30 Dec, KLAX FFT3308: its
    /// landing time was worked out at LAIA's old speeds, it flew the real ones and landed 135 s sooner than planned): the
    /// real median × its scale, no slower than the band. Null when it isn't on the air core.</summary>
    private Func<double, (double gs, double lo)>? AirCoreEtaSpeeds(Flight f, bool nominal = false)
    {
        if (!f.AirCore || f.Kind != "arrival" || f.AirCoreWay is not { } w || f.Rwy is not { } r || Bands?.For(r.Ident, true) is not { } band || w.Pts.Count < 2) return null;
        if (f.AirCoreLoFor != w)
        {
            f.AirCoreLo = AirCoreSlowest(band, w.Pts, TailwindKt(f.AltFt, f.Heading));
            var go = new double[w.Pts.Count];
            for (var i = w.Pts.Count - 2; i >= 0; i--) go[i] = go[i + 1] + (w.Pts[i + 1] - w.Pts[i]).Length / Geo2.MPerNm;
            f.AirCoreGo = go; f.AirCoreLoFor = w;
        }
        var togo = f.AirCoreGo; var lo = f.AirCoreLo; var k = 1;
        return d =>
        {
            while (k < togo.Length - 1 && togo[k] > d) k++;   // asked from far to near
            return double.IsNaN(w.Gs[k]) ? (double.NaN, 0) : (Math.Max(lo[k], w.Gs[k] * (nominal ? 1 : AirScale(f, togo[k]))), lo[k]);
        };
    }

    /// <summary>The share of the real speeds it flies: its planner's, or what the slot's speed reduction (of about 280 kt) asks for.</summary>
    private static double AirScale(Flight f, double dNm) => f.SlowDv > 0 && dNm > LiveNm ?   // its slot is made by the time approach takes over (31 Dec: counted on to 20 nm, and approach at 45 dropped it: 15% too close at 40)
        Math.Min(f.AirCoreScale, 1 - f.SlowDv / 280) : f.AirCoreScale;

    private double AirCoreSpeed(Flight f, double targetIas, double dth)
    {
        if (!f.AirCore || Bands?.For(f.Rwy?.Ident ?? "", f.Kind != "departure") is not { } band || (f.Kind != "departure" && dth < 4)) return targetIas;
        var tail = TailwindKt(f.AltFt, f.Heading);
        var at = RealBands.Look(band, f.Pos, f.Heading, tail);
        if (!at.Inside || double.IsNaN(at.GsLo) || double.IsNaN(at.GsHi)) return targetIas;
        var loIas = Wind.Cas(Math.Max(100, at.GsMin - tail), f.AltFt);
        var hiIas = Wind.Cas(Math.Max(110, at.GsMax - tail), f.AltFt);
        var floor = f.Kind == "departure" ? f.P.V2 + 10 : dth < 12 ? f.P.Vapp + 10 : f.P.Vapp + 30;
        // Normally the real median (× the planned scale for spacing), never faster than the limits already applied.
        // (Not while it's being sped up to stay ahead of the pilot catching it — 30 Dec, KLAX SWA1399: told 258 kt, held at 75%.)
        if (!double.IsNaN(at.GsMed) && dth > 8 && !(Time < f.UserBoostUntil)) targetIas = Math.Min(targetIas, Wind.Cas(Math.Max(110, at.GsMed * AirScale(f, dth) - tail), f.AltFt));
        // A departure flies the real departures' median speed there (29 Dec flight test, KEWR 22R: RPA3607 held at its initial
        // climb speed, the band's slowest, with the pilot taking off behind it on the same departure — 1.3 nm, 1,000 ft): no
        // slower than the median (91.117's 250 kt below 10,000 ft still holds).
        if (f.Kind == "departure" && !double.IsNaN(at.GsMed))
        {
            targetIas = Math.Max(targetIas, Math.Min(f.AltFt < 10000 ? 250 : 999, Wind.Cas(Math.Max(110, at.GsMed - tail), f.AltFt)));
            // A pilot climbing out (or rolling) behind it within 10 nm (30 Dec flight tests, KEWR/MSP/LAX: the pilot, faster, closed to 2–2.6 nm
            // on LAIA's departure ahead): it uses the band's room — the real fastest + 15 there (250 kt below 10,000 ft).
            if (UserPos is { } up && (!UserOnGround || UserGs > 40) && (up - f.Pos).Length < 10 * Geo2.MPerNm && V2.Dot(f.Pos - up, V2.FromBearing(f.Heading)) > 0 && UserAltFt < f.AltFt + 1500)
                targetIas = Math.Max(targetIas, Math.Min(f.AltFt < 10000 ? 250 : 999, hiIas));
        }
        var res = Math.Clamp(targetIas, Math.Max(floor, loIas), Math.Max(Math.Max(floor, loIas), hiIas));
        if (Math.Abs(res - targetIas) >= 10 && _airCoreNoted.Add($"spd{f.Callsign}{(res > targetIas ? "+" : "-")}"))
            Log($"{f.Callsign}: speed kept inside the real band — {targetIas:0} kt asked, {res:0} kt flown ({at.GsMin:0}–{at.GsMax:0} kt over the ground allowed there{(at.FromSimilarWind ? ", from real flights with about today's wind" : "")})");
        return res;
    }

    /// <summary>
    /// The final controller's tools for an air-core arrival (in place of the trombone, fans and cone picks): of the other real
    /// ways from where it is — an earlier turn in, a longer downwind — the one whose time best gives the seconds wanted
    /// (+ later, − sooner). Returns the seconds still to find (NaN when nothing fits), as the trombone does. At most every 20 s.
    /// </summary>
    private double AirCoreRetime(Flight f, double addSec, string why)
    {
        if (f.Rwy is not { } rwy || Bands?.For(rwy.Ident, true) is not { } band) return double.NaN;
        if (Math.Abs(addSec) < 10) return 0;
        if (LiveApproach(f) && !f.BreakingOff && !why.StartsWith("landing after")) return addSec;   // approach moves the turn itself (ApproachControl.cs)
        if (Time - f.AirCoreRetimeAt < 20) return f.AirCoreLeft;
        // Another way only for what speed can't do, and not again straight after the last (31 Dec flight test, CYVR: WJA119 changed its
        // way 15 times): 30 s or more to lose, a minute to make up.
        if (addSec < 30 && addSec > -60 || Time - f.RouteChangedAt < 120) { f.AirCoreLeft = addSec; return addSec; }
        f.AirCoreRetimeAt = Time;
        // Turned in: speed only from here (agreed 31 Dec).
        if (TurnedIn(f, (f.ThrS - f.S) / Geo2.MPerNm)) { f.AirCoreLeft = addSec; return addSec; }
        var tail = TailwindKt(f.AltFt, f.Heading);
        var opts = AirCore.Options(band, rwy, f.Pos, f.Heading, tail, 16);
        if (opts.Count < 2) { f.AirCoreLeft = addSec; return addSec; }
        var nowSec = (opts.FirstOrDefault(o => !o.How.StartsWith("an earlier") && !o.How.StartsWith("the downwind")) ?? opts[0]).Seconds;
        opts = opts.Where(o => WayProblem(f, rwy, o.Pts) is null && !WouldCircle(f, o.Pts)).ToList();
        if (f.Rejoin || Time - f.LastOrbit < 300) opts = opts.Where(o => o.LengthNm > (f.ThrS - f.S) / Geo2.MPerNm - 1).ToList();
        if (opts.Count == 0) { f.AirCoreLeft = addSec; return addSec; }
        var pick = opts.OrderBy(o => Math.Abs(o.Seconds - nowSec - addSec)).First();
        var got = pick.Seconds - nowSec;
        if (Math.Abs(got) < 10 || Math.Abs(addSec - got) >= Math.Abs(addSec) - 15 - 5 * f.RouteChanges) { f.AirCoreLeft = addSec; return addSec; }
        var wasS = f.S; f.RouteChanges++; f.RouteChangedAt = Time;
        SetAirCoreWay(f, rwy, band, pick.Pts, pick.Alt, pick.Gs, pick.How, pick.MinAircraft);
        f.S = 0; f.Frozen = false; f.EtaAt = -99;
        RefreshEta(f);
        Log($"{f.Callsign}: {pick.How} — {got:+0;-0} s ({why}; {addSec:+0;-0} s wanted)");
        _ = wasS;
        f.AirCoreLeft = addSec - got;
        return f.AirCoreLeft;
    }

    /// <summary>
    /// The injection rule (user, 29 Dec): no aircraft brought into the airport's traffic closer than 10 nm to another in the air,
    /// or 7 nm to one on the same STAR; it's brought in later instead, however late. The other aircraft's callsign and the
    /// distance kept, else null.
    /// </summary>
    private string? InjectionClash(V2 p, string? star)
    {
        var nm = Geo2.MPerNm;
        foreach (var x in Flights)
        {
            if (x.Done || x.OnGround) continue;
            var need = star is { Length: > 0 } st && x.Route.Contains(st, StringComparison.OrdinalIgnoreCase) ? 7 : 10;
            if ((x.Pos - p).Length < need * nm) return $"{need} nm of {x.Callsign}";
        }
        if (UserPos is { } u && !UserOnGround && (u - p).Length < 10 * nm) return $"10 nm of {UserCallsign} (you)";
        foreach (var o in Others)
            if (o.AltFt > 500 && (o.Pos - p).Length < 10 * nm) return $"10 nm of {o.Callsign} ({o.Airport})";
        return null;
    }

    private (string key, List<V2>? pts) _userWayOut = ("", null);
    /// <summary>The pilot's way out as real departures off his runway toward his destination fly it: where he'd be so many metres
    /// on from here. Null without a band there, or when he's more than 1.5 nm off it.</summary>
    private Func<double, V2>? UserWayOut(RunwayEnd rwy, V2 u)
    {
        if (!UseAirCore || Bands?.For(rwy.Ident, false) is not { } band || UserDestination is not { Length: > 0 } dest || BearingTo(dest) is not { } brg) return null;
        var key = rwy.Ident + ">" + dest;
        if (_userWayOut.key != key)
            _userWayOut = (key, AirCore.Departure(band, rwy, brg, TailwindKt(3000, rwy.Heading)) is { } w ? new[] { rwy.Threshold }.Concat(w.Pts).ToList() : null);
        if (_userWayOut.pts is not { Count: > 2 } pts) return null;
        double best = double.MaxValue, s0 = 0, cum = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var ab = pts[i] - pts[i - 1]; var len = ab.Length;
            if (len < 1) continue;
            var t = Math.Clamp(V2.Dot(u - pts[i - 1], ab) / (len * len), 0, 1);
            var d = (pts[i - 1] + ab * t - u).Length;
            if (d < best) { best = d; s0 = cum + t * len; }
            cum += len;
        }
        if (best > 1.5 * Geo2.MPerNm) return null;
        return m =>
        {
            var left = s0 + m;
            for (var i = 1; i < pts.Count; i++)
            {
                var len = (pts[i] - pts[i - 1]).Length;
                if (left <= len || i == pts.Count - 1) return pts[i - 1] + (pts[i] - pts[i - 1]) * (len < 1 ? 0 : left / len);
                left -= len;
            }
            return pts[^1];
        };
    }

    /// <summary>
    /// A departure's way out from the band (air core): the real median way out toward its destination from the runway's end,
    /// gated, its heights kept near the real median (published SID limits first). Points after the take-off point, or null when
    /// there's no band or no way (LAIA's own rules then, logged once per runway).
    /// </summary>
    private List<AirPoint>? AirCoreDeparture(Flight f, RunwayEnd rwy)
    {
        if (!UseAirCore || f.Test || Bands?.For(rwy.Ident, false) is not { } band) return null;
        var dest = BearingTo(f.Other) ?? rwy.Heading;
        var way = AirCore.Departure(band, rwy, dest, TailwindKt(3000, rwy.Heading));
        var gateOut = way is null || way.How == AirCore.FlownOutHow ? null : AirCore.Gate(band, way.Pts.Skip(way.Join).ToList());
        if (way is null || gateOut is not null)
        {
            var why = way is null ? AirCore.LastWhy ?? "no way found" : $"it left the band {gateOut:0.0} nm out";
            if (_airCoreNoted.Add("nodep" + rwy.Ident)) Log($"{f.Callsign}: no real median way out from {rwy.Ident} toward {f.Other} ({why}) — LAIA's own rules for it");
            return null;
        }
        f.AirCoreWay = way;
        return way.Pts.Select(q => new AirPoint(q, "")).ToList();
    }

    /// <summary>The real band's heights for an air-core departure every 2 nm, aimed at the median (no more than 500 ft below it nor
    /// 300 ft above it, never outside the band), where no published limit is within 2 nm.</summary>
    private void AirCoreClimbLimits(Flight f, RunwayEnd rwy)
    {
        if (f.Path is not { } path || Bands?.For(rwy.Ident, false) is not { } band) return;
        var nm = Geo2.MPerNm;
        var published = f.AltLimits.ToList();
        var s0 = path.Project(rwy.FarEnd);
        var n = 0;
        for (var sR = s0 + 3 * nm; sR < path.Length - 31 * nm; sR += 2 * nm)
        {
            if (published.Any(c => Math.Abs(c.S - sR) < 2 * nm)) continue;
            var at = path.At(sR);
            var b = RealBands.Look(band, at.p, at.dir);
            if (!b.Inside || double.IsNaN(b.AltMed)) continue;
            var hi = double.IsNaN(b.AltHi) ? b.AltMed + 300 : Math.Min(b.AltHi, b.AltMed + 300);
            var lo = double.IsNaN(b.AltLo) ? b.AltMed - 500 : Math.Max(b.AltLo, b.AltMed - 500);
            if (hi > lo) { f.AltLimits.Add((sR, Math.Round(lo / 100) * 100, Math.Round(hi / 100) * 100)); n++; }
        }
        f.AltLimits.Sort((x, y) => x.S.CompareTo(y.S));
        f.RealBandNote = $"air core: {n} real-band height limits aimed at the median";
    }

    /// <summary>
    /// The height an air-core arrival aims for, kept inside the real band where it is now (29 Dec flight tests, CYVR: the band's
    /// heights were set on the way only when it was given, and lost when anything rebuilt the way — DAL3184 aimed for its old
    /// descent profile 270 ft above every real arrival there and came down at 400 ft/min; ACA1049 aimed 900 ft under the lowest):
    /// no more than 500 ft below the real median nor 300 ft above it (never outside the band), the ceiling 1–3 nm ahead brought
    /// back at 300 ft per nm so it starts down in time. A published floor still ahead wins.
    /// </summary>
    private double AirCoreHeight(Flight f, double want, double floorAhead) => AirCoreHeight(f, want, floorAhead, out _);

    /// <summary>As above; <paramref name="slopeFpm"/> is the real median's own descent 2 nm ahead at the speed it's flying (NaN
    /// when level or none) — the rate it follows, so it comes down with the real traffic and doesn't lag 300–500 ft above
    /// at 1,500 ft/min (29 Dec flight test, KSJC).</summary>
    private double AirCoreHeight(Flight f, double want, double floorAhead, out double slopeFpm)
    {
        slopeFpm = double.NaN;
        if (!f.AirCore || f.Path is not { } path || f.Rwy is not { } rwy || Bands?.For(rwy.Ident, true) is not { } band) return want;
        var now = RealBands.Look(band, f.Pos, f.Heading);
        if (!now.Inside || double.IsNaN(now.AltMed)) return want;
        double Lo(RealBands.At a) => double.IsNaN(a.AltLo) ? a.AltMed - 500 : Math.Max(a.AltLo, a.AltMed - 500);
        double Hi(RealBands.At a) => double.IsNaN(a.AltHi) ? a.AltMed + 300 : Math.Min(a.AltHi, a.AltMed + 300);
        var lo = Lo(now); var hi = Hi(now);
        for (var k = 1; k <= 3; k++)
        {
            var sA = f.S + k * Geo2.MPerNm;
            if (sA >= f.ThrS) break;
            var pa = path.At(sA);
            var ah = RealBands.Look(band, pa.p, pa.dir);
            if (ah.Inside && !double.IsNaN(ah.AltMed)) hi = Math.Min(hi, Hi(ah) + k * 300);
        }
        if (hi < lo) hi = lo;
        var s2 = f.S + 2 * Geo2.MPerNm;
        if (s2 < f.ThrS)
        {
            var p2 = path.At(s2);
            var a2 = RealBands.Look(band, p2.p, p2.dir);
            if (a2.Inside && !double.IsNaN(a2.AltMed) && a2.AltMed < now.AltMed - 100)
                slopeFpm = (a2.AltMed - now.AltMed) / 2 * Math.Max(120, f.Gs) / 60;
        }
        var res = Math.Clamp(want, lo, hi);
        // Close in, not under its glidepath by the miles it still has to fly while the real heights there allow it (31 Dec flight test,
        // KDEN 17R: SWA1491 and UAL338 turning a short base came down to the middle of real aircraft on a shorter one, 550 ft low).
        var dNm = (f.ThrS - f.S) / Geo2.MPerNm;
        if (dNm < 9) res = Math.Max(res, Math.Min(double.IsNaN(now.AltHi) ? double.MaxValue : now.AltHi, Profile(rwy, dNm) - 150));
        if (!double.IsNaN(floorAhead)) res = Math.Max(res, floorAhead);
        return res;
    }

    /// <summary>An air-core departure's climb: the rate that puts it at the real departures' median height 2 nm ahead, at the speed
    /// it's flying; its best rate while it's under the lowest real departure where it is. (The old core's mile-by-mile reference
    /// isn't there for air-core departures — they climbed at 70% of the table while speeding up, 114 ft under the band at CYVR.)</summary>
    private void AirCoreClimbRate(Flight f, ref double targetVs)
    {
        if (!f.AirCore || f.Path is not { } path || f.Rwy is not { } rwy || Bands?.For(rwy.Ident, false) is not { } band) return;
        var pa = path.At(Math.Min(path.Length, f.S + 2 * Geo2.MPerNm));
        var ah = RealBands.Look(band, pa.p, pa.dir);
        if (!ah.Inside || double.IsNaN(ah.AltMed)) return;
        var minutes = 2 / Math.Max(120, f.Gs) * 60;
        targetVs = Math.Clamp((ah.AltMed - f.AltFt) / minutes, 500, MaxClimbFpm(f));
        var now = RealBands.Look(band, f.Pos, f.Heading);
        if (now.Inside && !double.IsNaN(now.AltLo) && f.AltFt < now.AltLo + 100) targetVs = MaxClimbFpm(f);
        f.RealClimbFollowed = true;
    }

    /// <summary>
    /// Planned clear to the runway (user, 29 Dec: "LAIA needs to scan ahead and make sure this doesn't happen to begin with"):
    /// of the real ways from where the arrival is (the median way, earlier turns in, longer downwinds) and its speeds inside the
    /// band (the real median, 5–15% slower, 5% faster), the one that keeps clear of every other aircraft's planned way and the
    /// pilot's predicted way all the way to the runway — the FAA minimum plus room (2 nm; 4 nm from a pilot) — preferring the
    /// median way at the median speed. Each aircraft t seconds on, every 15 s for up to 20 minutes.
    /// </summary>
    private void AirCorePlan(Flight f, string why)
    {
        if (!f.AirCore || f.Done || f.OnGround || f.Phase == "go-around" || f.WentAround || f.Rwy is not { } rwy || Bands?.For(rwy.Ident, true) is not { } band) return;
        f.AirCorePlannedAt = Time; f.AirCoreUrgent = false;
        // The pilot as they're really flying: their way at their speed now when they're slower than the usual speeds there.
        var uScale = 1.0;
        if (UserArr is not null && _pwCum.Length > 1) { var model = UserS(15) / 15; if (model > 1) uScale = Math.Clamp(UserGs * Kt / model, 0.6, 1.0); }
        var nm = Geo2.MPerNm;
        var tail = TailwindKt(f.AltFt, f.Heading);
        // More of the longer real ways when it has time to lose behind the one ahead (30 Dec: six were tried, the longer downwinds
        // often not among them, and the spacing ran out on the final — 24 go-arounds in 232 landings against 8 in 230).
        var far = !f.InSeq && (f.ThrS - f.S) / nm > 40;
        // Its speed is the slot's (AssignSequenceSpeed) to 22 nm and ATPA's from 25; here only the way — but near the pilot, speed too.
        var userClose = Time < f.UserCloseUntil;   // heading under the minimum beside the pilot: speed and all the longer ways, from as far out as it's seen
        var slotSpeed = !userClose && far || !(UserArr is not null && UserPos is { } upp && !UserOnGround && (upp - f.Pos).Length < (userClose ? 60 : 25) * nm);
        if (slotSpeed) f.AirCoreScale = 1;
        var ahead0 = far ? AheadByTime(f, rwy) : f.Seq > 1 ? Flights.FirstOrDefault(o => o != f && !o.Done && !o.OnGround && o.Kind == "arrival" && o.Rwy?.Runway == rwy.Runway && o.Seq == f.Seq - 1) : null;
        var short0 = far && f.FrozenSlot > Time ? f.FrozenSlot - Time - f.EtaSec : ahead0 is not null && ahead0.EtaSec > 0 && f.EtaSec > 0 ? ahead0.EtaSec + ThresholdGapNeeded(ahead0, f, forDepartures: false) + 10 - f.EtaSec : 0;
        var opts = AirCore.Options(band, rwy, f.Pos, f.Heading, tail, short0 > 30 || userClose ? 16 : 6);
        if (opts.Count == 0) return;
        var median = opts.FirstOrDefault(o => !o.How.StartsWith("an earlier") && !o.How.StartsWith("the downwind")) ?? opts[0];
        // The way it's flying now is one of the choices, and the one kept unless another is clearly better (30 Dec: picked afresh every
        // minute, aircraft flipped between the median, a longer downwind and an earlier turn, and their landing times with them).
        AirCore.Way? current = null;
        if (f.AirCoreWay is { } cw && cw.Pts.Count > 3)
        {
            var rem = (f.ThrS - f.S) / nm; var go = 0.0; var from = cw.Pts.Count - 1;
            for (var i = cw.Pts.Count - 2; i >= 0; i--) { go += (cw.Pts[i + 1] - cw.Pts[i]).Length / nm; if (go > rem - 0.3) break; from = i; }
            if (cw.Pts.Count - from >= 3 && ((cw.Pts[from] - f.Pos).Length < 8 * nm || Math.Abs(Geo2.Diff((cw.Pts[from] - f.Pos).Bearing, f.Heading)) < 60))
                current = new AirCore.Way(new[] { f.Pos }.Concat(cw.Pts.Skip(from)).ToList(), new[] { double.NaN }.Concat(cw.Alt.Skip(from)).ToList(),
                    new[] { cw.Gs[from] }.Concat(cw.Gs.Skip(from)).ToList(), rem, cw.MinAircraft, cw.How);
        }
        opts = opts.Where(o => !WouldCircle(f, o.Pts) && ((f.Pos - rwy.Threshold).Length >= 60 * nm || WayProblem(f, rwy, o.Pts) is null)).ToList();
        // One already on a real way isn't sent straight across to another (30 Dec, KDEN replays: SWA3511 and SWA2354, on a real flight's
        // own way in, were taken off it for a straight line to the final, up to 10 nm from where anyone flies).
        if (current is not null) opts = opts.Where(o => !o.How.StartsWith("to the real band")).ToList();
        // Broken off or coming back round: never the short way straight back in (31 Dec flight test, KDEN: SKW5849, turned off for the
        // pilot, was given a way 28 nm shorter 22 s later and rolled onto the final 1 nm in front of him).
        if (current is not null && (f.Rejoin || Time - f.LastOrbit < 300)) opts = opts.Where(o => o.LengthNm > current.LengthNm - 1).ToList();
        if (current is not null) opts = new[] { current }.Concat(opts).ToList();
        if (current is not null) { var offNow = OffItsStar(f, current.Pts); opts = opts.Where(o => ReferenceEquals(o, current) || OffItsStar(f, o.Pts) <= Math.Max(4, offNow + 0.5)).ToList(); }
        if (current is not null && TurnedIn(f, (f.ThrS - f.S) / nm)) opts = new List<AirCore.Way> { current };   // turned in: speed only
        if (opts.Count == 0) return;   // it keeps the way it has
        // Behind another for the runway, in the last 45 flying miles: each way and speed judged by its J-ring too.
        var ringLead = median.LengthNm < 45 ? FinalLead(f) : null; var compNm = band.CompressionNm;
        var others = Flights.Where(o => o != f && !o.Done && !o.OnGround && o.Path is not null && (o.Pos - f.Pos).Length < 80 * nm && Math.Abs(o.AltFt - f.AltFt) < 6000).ToList();
        var userOn = UserArr is not null && UserPos is { } up0 && !UserOnGround && (up0 - f.Pos).Length < 80 * nm && Math.Abs(UserAltFt - f.AltFt) < 12000 && _pwCum.Length > 1;
        // The one it follows to the runway, the pilot included (30 Dec, KLAX FFT3308: behind the pilot for 25L, yet sped up to 105%
        // by a look that counted only the crossing distances — 1.8 nm behind him on the final): each way and speed is also
        // judged by when it gets to the runway, and one that gets there too soon behind the one ahead costs by the second.
        var lead = f.Seq > 1 ? (UserArr is { } ua && ua.Rwy?.Runway == rwy.Runway && ua.Seq == f.Seq - 1 ? ua
            : Flights.FirstOrDefault(o => o != f && !o.Done && !o.OnGround && o.Kind == "arrival" && o.Rwy?.Runway == rwy.Runway && o.Seq == f.Seq - 1)) : null;
        // Only near the field (user, 29 Dec: an en route or feeder controller doesn't care about landing order, the final controller does;
        // KLAX SWA1399 was slowed to 70% right ahead of the pilot 80 nm out for it): the last 40 flying miles.
        // Further out it's spacing, not landing order (user, 30 Dec: "why wasnt the spacing provided prior to reaching the approach
        // airspace?"): behind whoever gets there just before it to the same runway, the pilot included, with the gap wanted at
        // the runway — and in front of a pilot behind it, not slowed into them.
        if (far) lead = AheadByTime(f, rwy);
        var landNoSooner = lead is not null && (far || median.LengthNm < 40) && !double.IsNaN(lead.EtaSec) && lead.EtaSec > 0 ? lead.EtaSec + ThresholdGapNeeded(lead, f, forDepartures: false) + (far ? 20 : 10) : double.NaN;
        var landNoLater = far && UserArr is { } ub && ub != lead && ub.Rwy?.Runway == rwy.Runway && !f.BehindUser && (ub.EtaSec > f.EtaSec || f.UserSideKnown) ? ub.EtaSec - ThresholdGapNeeded(f, ub, forDepartures: false) - 10 : double.NaN;
        // Planned behind the pilot: never landing sooner than the room behind him, whoever would get there first as things stand.
        if (f.BehindUser && UserArr is { } uf && uf.Rwy?.Runway == rwy.Runway && uf.EtaSec > 0)
        {
            var after = uf.EtaSec + ThresholdGapNeeded(uf, f, forDepartures: false) + (far ? 20 : 10);
            landNoSooner = double.IsNaN(landNoSooner) ? after : Math.Max(landNoSooner, after); landNoLater = double.NaN;
        }
        // Far out: its own place on the runway's one landing timeline, the pilot's included — not whoever happens to be just ahead at this
        // moment (31 Dec flight test, KDEN: UAL566, 136 s clear at 200 nm, was slowed to 80% behind one and then level with the next;
        // 27% too close at 100 nm against 9% on the old core, which has always flown to these times).
        if (far && f.FrozenSlot > Time) { landNoSooner = f.FrozenSlot - Time; landNoLater = double.NaN; }
        // With time still to lose for its slot, never a shorter way (31 Dec flight test, KDEN: SKW5430, 4 minutes to lose behind the pilot, was
        // turned in 4 nm earlier to pass him wider, and was beside him at the merge).
        if (current is not null && !double.IsNaN(landNoSooner) && landNoSooner - f.EtaSec > 45) opts = opts.Where(o => ReferenceEquals(o, current) || o.LengthNm > current.LengthNm + 0.5).ToList();
        // Far out, never a shorter way that puts it closer behind (or in front of) another than the runway takes when it isn't now: shortcuts of 8–17 nm were
        // given to catch up with a slot, and it came to 40 nm 45–60 s behind someone (31 Dec flight tests).
        if (far && current is not null && f.EtaSec > 0)
        {
            var land = Flights.Where(o => o != f && !o.Done && !o.OnGround && o.Kind == "arrival" && o.Rwy?.Runway == rwy.Runway && o.EtaSec > 0 && o.Phase != "go-around").Select(o => (eta: o.EtaSec + o.AtpaLate, o)).ToList();
            if (UserArr is { } ulnd && ulnd.Rwy?.Runway == rwy.Runway && ulnd.EtaSec > 0) land.Add((ulnd.EtaSec, ulnd));
            double Short(double at) { var w = 0.0; foreach (var (e, o) in land) w = Math.Max(w, (e < at ? ThresholdGapNeeded(o, f, forDepartures: false) : ThresholdGapNeeded(f, o, forDepartures: false)) - Math.Abs(at - e)); return w; }
            var now0 = Short(f.EtaSec);
            opts = opts.Where(o => ReferenceEquals(o, current) || o.LengthNm > current.LengthNm - 1 || Short(f.EtaSec - (current.LengthNm - o.LengthNm) / 250 * 3600) <= Math.Max(5, now0 - 10)).ToList();
        }
        double bestScore = double.MaxValue, bestMin = double.NaN, bestUser = double.MaxValue, bestUserT = double.NaN, bestUserNeed = 0; V2 bestUserP = default; double bestUserDir = 0; AirCore.Way? best = null; var bestSc = 1.0;
        // What's wrong with carrying on as planned (first in the loop): another plan has to be clearly better than that, as a controller
        // leaves an instruction alone once it's given (30 Dec: replanned from scratch each minute, the new core missed its landing
        // times by 32 s ten minutes out against 6 for the old — no spacing by time can work on that).
        var asPlanned = double.NaN;
        // Its landing time as it's really flown (procedure limits, slowing down) against the plain medians used here.
        var bias = 0.0;
        // Like a controller (31 Dec flight test, CYVR: routes changed up to 15 times, the planner starting over each minute): as it is when
        // that works; then speed; another real way only when speed can't do it, not within 3 minutes of the last one (one to
        // turn in later, by its J-ring, after 45 s), and each change needing a better reason than the one before.
        var curBest = double.MaxValue; var keep = false;
        var ringBad = !double.IsNaN(f.JRingNm) && f.JRingShortNm > 0.3;
        if (current is not null && Time - f.RouteChangedAt < (ringBad ? 45 : userClose ? 90 : 180)) opts = new List<AirCore.Way> { current };
        foreach (var w in opts)
        {
            if (keep || (current is not null && !ReferenceEquals(w, current) && curBest < 30)) break;
            var cum = new double[w.Pts.Count];
            for (var i = 1; i < w.Pts.Count; i++) cum[i] = cum[i - 1] + (w.Pts[i] - w.Pts[i - 1]).Length;
            // The slowest it may fly at each point (the band's), so a speed it can't fly isn't counted as time lost.
            var lo = AirCoreSlowest(band, w.Pts, tail);
            var scales = slotSpeed ? new[] { 1.0 } : new[] { 1.0, 0.95, 0.9, 1.05, 0.85, 0.8, 0.75, 0.7 };
            foreach (var sc in ReferenceEquals(w, current) ? scales.OrderBy(x => Math.Abs(x - f.AirCoreScale) < 0.001 ? 0 : 1).ToArray() : scales)
            {
                var same = ReferenceEquals(w, current) && Math.Abs(sc - f.AirCoreScale) < 0.001;
                if (sc < 1 && Time < f.UserBoostUntil) continue;   // the pilot is catching it: not slowed
                double score = (ReferenceEquals(w, current) ? -25 : 0) + Math.Abs(w.LengthNm - median.LengthNm) * 0.3 + Math.Abs(1 - sc) * 40
                    + (current is null ? 0 : Math.Abs(sc - f.AirCoreScale) * 60),   // steady: speeds went 70% → 105% → 80% minute by minute (KDEN)
                    minSep = double.MaxValue, minUser = double.MaxValue, minUserT = double.NaN, minUserNeed = 0; V2 minUserP = default; double minUserDir = 0;
                double lands = 0;
                for (var i = 1; i < w.Pts.Count; i++) lands += (cum[i] - cum[i - 1]) / nm / Math.Max(Math.Max(100, lo[i]), (double.IsNaN(w.Gs[i]) ? 200 : w.Gs[i]) * sc) * 3600;
                if (same && f.EtaSec > 0) bias = Math.Clamp(f.EtaSec - lands, far ? -400 : -120, far ? 400 : 120);
                lands += bias;
                var plain = score;
                if (!double.IsNaN(landNoLater)) score += Math.Min(400, Math.Max(0, lands - landNoLater)) * 1.5;
                if (!double.IsNaN(landNoSooner)) score += Math.Min(400, Math.Max(0, landNoSooner - lands)) * 1.5;
                var sAlong = 0.0; var ringed = ringLead is null; var k = 1; var tEnd = Math.Min(1200, lands);
                for (var t = 15.0; t <= tEnd; t += 15)
                {
                    // Along the candidate at its real median speeds × sc.
                    while (k < w.Pts.Count - 1 && cum[k] < sAlong) k++;
                    var g = Math.Max(Math.Max(110, lo[k]), (double.IsNaN(w.Gs[k]) ? Math.Max(150, f.Gs) : w.Gs[k]) * sc);
                    sAlong += g * Kt * 15;
                    while (k < w.Pts.Count - 1 && cum[k] < sAlong) k++;
                    var seg = cum[k] - cum[k - 1];
                    var p = seg < 1 ? w.Pts[k] : w.Pts[k - 1] + (w.Pts[k] - w.Pts[k - 1]) * Math.Clamp((sAlong - cum[k - 1]) / seg, 0, 1);
                    if (sAlong >= cum[^1]) break;
                    var floor = FloorNm(p, f.AltFt);
                    var toGo = (cum[^1] - sAlong) / nm;
                    if (!ringed && toGo < 30 && rwy.Along(p) < 0 && Math.Abs(rwy.Offset(p)) < 0.6 * nm)
                    {
                        ringed = true;
                        score += Math.Min(10, JRingShort(f, ringLead!, t - bias, toGo, compNm)) * 40;
                    }
                    foreach (var o in others)
                    {
                        var oa = FlightAhead(o, t);
                        // Down by then: it's off the runway, not in the way (30 Dec, KLAX FFT3308 and KEWR ASA288: whoever was ahead
                        // stood "at the threshold" for the rest of the look, so the sooner one got there behind it the better it
                        // scored — both were sped up to 105% behind the pilot).
                        var sameRwy = o.Kind == "arrival" && o.Rwy?.Runway == rwy.Runway;
                        if (o.Kind == "arrival" && oa.toGoNm < 0.5) continue;
                        var q = oa.p;
                        var d = (p - q).Length / nm;
                        // Same runway, one behind the other on the final: the landing sequence's spacing, not a conflict here.
                        if (d < minSep) minSep = d;
                        var need = sameRwy && toGo < 20 && oa.toGoNm < 20 ? floor : floor + 2;   // in trail to the same runway: the landing time looks after the rest
                        if (d < need) score += (need - d) * 25;
                    }
                    var us = userOn ? UserS(t, uScale) : 0;
                    var uToGo = userOn ? (_pwCum[^1] - us) / nm : 0;
                    if (userOn && uToGo > 0.5)
                    {
                        var q = PointOnUserWay(us);
                        var d = (p - q).Length / nm;
                        if (d < minSep) minSep = d;
                        if (d < minUser) { minUser = d; minUserT = t; minUserNeed = floor; minUserP = p; minUserDir = (w.Pts[k] - w.Pts[k - 1]).Bearing; }
                        var need = UserArr?.Rwy?.Runway == rwy.Runway && toGo < 20 && uToGo < 20 ? floor + 1 : floor + 4;
                        if (d < need) score += (need - d) * 40;
                    }
                }
                if (ReferenceEquals(w, current)) curBest = Math.Min(curBest, score - plain);
                else if (current is not null) score += 25 + 20 * Math.Min(6, f.RouteChanges);
                if (same) { asPlanned = score - plain; keep = asPlanned < 10 && (sc is 1.0 || Time - f.ScaleAt < 180); }
                else if (!double.IsNaN(asPlanned)) score += 15 + 0.25 * asPlanned;
                if (score < bestScore) { bestScore = score; best = w; bestSc = sc; bestMin = minSep; bestUser = minUser; bestUserT = minUserT; bestUserNeed = minUserNeed; bestUserP = minUserP; bestUserDir = minUserDir; }
                if (keep) break;
            }
        }
        if (best is null) return;
        var change = !ReferenceEquals(best, current) && (Math.Abs(best.LengthNm - (f.ThrS - f.S) / nm) > 0.8 || best.How != f.AirCoreHow);
        if (Math.Abs(f.AirCoreScale - bestSc) > 0.001) f.ScaleAt = Time;
        f.AirCoreScale = bestSc;
        if (change)
        {
            f.RouteChanges++; f.RouteChangedAt = Time;
            if (f.RouteChanges > 1) Log($"{f.Callsign}: route change {f.RouteChanges} — {best.How}, {best.LengthNm - (f.ThrS - f.S) / nm:+0.0;-0.0} nm ({why}{(f.JRingShortNm > 0.3 && !double.IsNaN(f.JRingNm) ? $"; J-ring {f.JRingShortNm:0.0} nm short" : "")})");
            SetAirCoreWay(f, rwy, band, best.Pts, best.Alt, best.Gs, best.How, best.MinAircraft);
            f.S = 0; f.Frozen = false; f.EtaAt = -99;
            RefreshEta(f);
        }
        f.AirCoreHow = best.How;
        // No real way and speed keeps it the minimum clear of the pilot laterally (29 Dec flight test, KEWR: UAL1079 planned
        // "closest 0.4 nm" crossing the pilot for a minute, then 0.7 nm / 975 ft): 1,000 ft from the pilot instead, planned
        // before they meet — below them when it's below, above when above — and only where real traffic flew that height
        // (inside the band at this spot); the separation watch's later steps stay as the last net.
        // (Not where they'd each be on their own parallel final: nothing is held there.)
        var onOwn = userOn && UserArr?.Rwy is { } uor && uor.Runway != rwy.Runway && Math.Abs(Geo2.Diff(uor.Heading, rwy.Heading)) < 10 && rwy.Along(bestUserP) < 0
            && Math.Abs(rwy.Offset(bestUserP)) < 0.35 * nm && Math.Abs(Geo2.Diff(bestUserDir, rwy.Heading)) < 15 && bestUserT < 9000
            && PointOnUserWay(UserS(bestUserT, uScale)) is var uAt && uor.Along(uAt) < 0 && Math.Abs(uor.Offset(uAt)) < 0.35 * nm && ParallelFinalsAllowed(rwy, uor);
        if (userOn && !onOwn && bestUser < bestUserNeed + 1 && bestUserT <= 480 && Time >= f.UserSepUntil)
        {
            // The real heights where they'd meet (where it is now, when it's not yet inside the band).
            var lk = RealBands.Look(band, bestUserP, bestUserDir, tail);
            if (!lk.Inside) lk = RealBands.Look(band, f.Pos, f.Heading, tail);
            string? what = null;
            if (f.AltFt <= UserAltFt)
            {
                var c = Math.Floor((UserAltFt - 1000) / 100) * 100;
                if (lk.Inside && !double.IsNaN(lk.AltLo) && c >= lk.AltLo && c >= Apt.ElevationFt + 1500) { f.UserSepCeil = c; f.UserSepFloor = double.NaN; what = $"descend to {c:N0} ft, 1,000 ft below you"; }
            }
            else
            {
                var fl = Math.Max(f.AltFt, Math.Ceiling((UserAltFt + 1000) / 100) * 100);
                if (lk.Inside && !double.IsNaN(lk.AltHi) && fl <= lk.AltHi) { f.UserSepFloor = fl; f.UserSepCeil = double.NaN; what = fl > f.AltFt + 50 ? $"climb to {fl:N0} ft, 1,000 ft above you" : $"level at {f.AltFt:N0} ft, 1,000 ft or more above you"; }
            }
            if (what is not null)
            {
                f.UserSepUntil = Time + bestUserT + 90;
                Log($"{f.Callsign}: planned clear of {UserCallsign} (you) by height — {what} (they'd be {bestUser:0.0} nm apart in {bestUserT / 60:0.0} min on the best real way; inside the real heights here, {lk.AltLo:N0}–{lk.AltHi:N0} ft)");
            }
            else if (_airCoreNoted.Add("novert" + f.Callsign))
                Log($"{f.Callsign}: would pass {bestUser:0.0} nm from {UserCallsign} (you) in {bestUserT / 60:0.0} min and 1,000 ft from you is outside the real heights here ({lk.AltLo:N0}–{lk.AltHi:N0} ft) — the separation watch acts if it gets closer");
        }
        var key = $"{best.How}|{bestSc:0.00}";
        if (key != f.AirCorePlanNote)
        {
            f.AirCorePlanNote = key;
            Log($"{f.Callsign}: planned clear to the runway ({why}) — {best.How}, at {bestSc:0%} of the real median speeds; closest planned {(double.IsNaN(bestMin) || bestMin > 900 ? "—" : bestMin.ToString("0.0") + " nm")}{(bestScore > 50 ? " (the best of the real ways; still short of the room wanted)" : "")}");
        }
    }

    /// <summary>True until the shared arrival plan has been made for this airport once.</summary>
    public bool PlanFirst = true;
    /// <summary>A whole-sky arrival this airport has already taken over (or landed): no longer the plan's to place.</summary>
    public bool HasTaken(NetLeg l) => _done.Contains($"A|{l.Reg}|{l.Flight}|{l.DepMin}");
    /// <summary>Who gets to this runway just before it as things stand (LAIA's arrivals and the pilot), or null.</summary>
    private Flight? AheadByTime(Flight f, RunwayEnd rwy)
    {
        Flight? best = null;
        foreach (var o in Flights)
            if (o != f && !o.Done && !o.OnGround && o.Kind == "arrival" && o.Phase != "go-around" && o.Rwy?.Runway == rwy.Runway && o.EtaSec > 0
                && (o.EtaSec < f.EtaSec || (o.EtaSec == f.EtaSec && string.CompareOrdinal(o.Callsign, f.Callsign) < 0)) && (best is null || o.EtaSec > best.EtaSec)) best = o;
        if (UserArr is { } u && u != f && u.Rwy?.Runway == rwy.Runway && u.EtaSec > 0 && u.EtaSec < f.EtaSec && (best is null || u.EtaSec > best.EtaSec)) best = u;
        return best;
    }

    /// <summary>Being held back behind another for the runway by the planner: not told to speed up for the pilot at the same time (30 Dec,
    /// KDEN SKW5430: "reduce speed 40 kt" and "increase speed to 377 knots" seconds apart; it went from 113 s to 223 s to lose).</summary>
    private bool AlreadySpaced(Flight f) => UseAirCore && f.AirCore && f.Rwy is { } r && AheadByTime(f, r) is { } a && a != UserArr
        && f.EtaSec - a.EtaSec < ThresholdGapNeeded(a, f, forDepartures: false) + 20;

    private readonly Dictionary<Flight, double> _gateAt = new();
    private readonly Dictionary<int, List<double>> _gateGaps = new();
    /// <summary>The gap between arrivals for the same runway as they pass 200, 100 and 40 nm from the field (agreed 30 Dec), logged for the
    /// flight tests and the reviews, on either core.</summary>
    private void WatchGates()
    {
        void One(Flight f, string who)
        {
            if (f.Rwy is not { } r) return;
            // By miles to fly and landing times (the straight 40 nm first used said "8 s apart" for one coming straight in and one still
            // to go round the downwind).
            if (f == UserArr || f.Path is null) return;
            var d = (f.ThrS - f.S) / Geo2.MPerNm;
            if (_gateAt.TryGetValue(f, out var was))
                foreach (var g in new[] { 200, 100, 40 })
                    if (was > g && d <= g)
                    {
                        if (AheadByTime(f, r) is { } last)
                        {
                            var gap = f.EtaSec + f.AtpaLate - last.EtaSec - (last == UserArr ? 0 : last.AtpaLate);
                            if (!_gateGaps.TryGetValue(g, out var l)) _gateGaps[g] = l = new();
                            l.Add(gap);
                            Log($"{who}: passes {g} nm to fly for {r.Ident}, planned to land {gap:0} s after {last.Callsign}{(gap < ThresholdGapNeeded(last, f, forDepartures: false) - 5 ? " — closer than the runway takes" : "")}");
                        }
                    }
            _gateAt[f] = d;
        }
        foreach (var f in Flights) if (f.Kind == "arrival" && !f.Done && !f.OnGround && f.Phase != "go-around" && !f.WentAround) One(f, f.Callsign);
        if (UserArr is { } u) One(u, u.Callsign + " (you)");
        if (_gateAt.Count > 400) foreach (var gone in _gateAt.Keys.Where(x => x.Done).ToList()) _gateAt.Remove(gone);
    }

    /// <summary>Every 2 s: the air-core arrivals planned clear again — at once when flagged (a conflict seen), else each every
    /// 60 s, at most three a pass.</summary>
    private void AirCoreReplan()
    {
        WatchGates();
        if (!UseAirCore) return;
        AirCoreReport();
        ApproachLive();
        var n = 0; var spent = 0.0;
        // Those already on the way in when it came on (30 Dec, KDEN: 16 of 64 on it five minutes after its bands arrived): two a pass,
        // each tried again after 5 minutes when no real way fitted.
        foreach (var f in Flights.Where(x => !x.AirCore && !x.Test && x.Kind == "arrival" && !x.Done && !x.OnGround && x.Path is not null && x.Rwy is not null && x.Phase != "go-around" && !x.WentAround
                     && !x.RealGoAround && (x.ThrS - x.S) / Geo2.MPerNm > 12 && (!_acTried.TryGetValue(x, out var at) || Time - at > ((x.ThrS - x.S) / Geo2.MPerNm > 30 ? 300 : 20))).OrderBy(x => x.ThrS - x.S).Take(2).ToList())
        {
            _acTried[f] = Time;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { if (TryAirCorePath(f, f.Rwy!, f.Pos)) { f.S = 0; f.Frozen = false; f.EtaAt = -99; RefreshEta(f); } } catch (Exception ex) { Log($"{f.Callsign}: not moved to the air core: {ex.Message}"); }
            spent += sw.Elapsed.TotalMilliseconds;
            if (spent > 40 && LivePlanning) return;
        }
        if (_acTried.Count > 200) foreach (var gone in _acTried.Keys.Where(x => x.Done).ToList()) _acTried.Remove(gone);
        foreach (var f in Flights.Where(x => x.AirCore && x.Kind == "arrival" && !x.Done && !x.OnGround && x.Path is not null && x.Phase != "go-around" && !x.WentAround && (x.ThrS - x.S) / Geo2.MPerNm > 6)
                     .OrderByDescending(x => x.AirCoreUrgent).ThenBy(x => x.AirCorePlannedAt).ToList())
        {
            if (n >= 3) break;
            // Near in, only for a conflict coming: approach works the rest live.
            if (!f.AirCoreUrgent && (Time - f.AirCorePlannedAt < 60 || LiveApproach(f))) continue;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { AirCorePlan(f, f.AirCoreUrgent ? "traffic predicted too close" : "the minute's look ahead"); } catch (Exception ex) { Log($"{f.Callsign}: planning clear failed: {ex.Message}"); }
            var ms = sw.Elapsed.TotalMilliseconds; _acPlans++; _acMs += ms; _acMax = Math.Max(_acMax, ms);
            // One plan at least, and no more once this update has spent 40 ms on it: the rest go next time, 2 s on.
            spent += ms; if (spent > 40 && LivePlanning) { break; }
            n++;
        }
    }
}
