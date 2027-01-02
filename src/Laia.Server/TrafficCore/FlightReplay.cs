using Laia.Common.Airports;

namespace Laia.Server.TrafficCore;

/// <summary>A check a flight test failed: when (seconds into the case and UTC), which check, and what happened.</summary>
public sealed record FlightFailure(double T, string Utc, string Check, string Text);

/// <summary>A flight test's result: the failures, what was replayed, and the airport's own log of the replay.</summary>
public sealed class FlightResult
{
    public string Case { get; set; } = "";
    public string Version { get; set; } = "";
    public List<FlightFailure> Failures { get; } = new();
    public int Brought { get; set; }
    public int Skipped { get; set; }
    public List<string> SkippedWhy { get; } = new();
    public double Minutes { get; set; }
    public List<string> Log { get; } = new();
    public List<string> NoticesShown { get; } = new();
    /// <summary>Every arrival within 60 nm and the pilot, every 10 s: seconds, callsign, runway, core, nm east, nm north, feet (for the pictures).</summary>
    public List<string> Tracks { get; } = new();
    /// <summary>What was noted but not failed (e.g. too close at the start as the recording had it).</summary>
    public List<string> Notes { get; } = new();
    public bool Passed => Failures.Count == 0;
    /// <summary>Step 1 of the air core (29 Dec): every LAIA aircraft checked against the real bands every 10 s — measured, not
    /// failed yet. Null when the airport has no bands here.</summary>
    public Dictionary<string, RealBands.FlightTally>? Bands { get; set; }
    /// <summary>Points judged and points outside side to side, by kind, air core or not, and distance from the field.</summary>
    public Dictionary<string, (int pts, int side, int vert)> BandBins { get; } = new();
    /// <summary>One line: how much of LAIA's flying was outside the real bands.</summary>
    public string BandLine()
    {
        if (Bands is null) return $"{Case}: real bands — none for this airport here";
        var all = Bands.Values.ToList();
        int pts = all.Sum(t => t.Points), nob = all.Sum(t => t.NoBand), outL = all.Sum(t => t.Outside), low = all.Sum(t => t.Low), high = all.Sum(t => t.High), slow = all.Sum(t => t.Slow), fast = all.Sum(t => t.Fast);
        var judged = pts - nob;
        var bad = all.Count(t => t.Outside + t.Low + t.High + t.Slow + t.Fast > 0);
        string P(int n) => judged == 0 ? "0%" : $"{100.0 * n / judged:0.#}%";
        int np = all.Sum(t => t.NearPoints), nO = all.Sum(t => t.NearOutside), nL = all.Sum(t => t.NearLow), nH = all.Sum(t => t.NearHigh), nS = all.Sum(t => t.NearSlow), nF = all.Sum(t => t.NearFast);
        string Q(int n) => np == 0 ? "0%" : $"{100.0 * n / np:0.#}%";
        var bins = string.Join("; ", BandBins.OrderBy(b => b.Key).Select(b => $"{b.Key} nm: {b.Value.pts} pts, side {100.0 * b.Value.side / Math.Max(1, b.Value.pts):0}%, height {100.0 * b.Value.vert / Math.Max(1, b.Value.pts):0}%"));
        return $"{Case}: real bands [{bins}] — {all.Count} of LAIA's aircraft, {judged:N0} points judged every 10 s ({nob:N0} with no band: LAIA's own rules); outside: side to side {outL:N0} ({P(outL)}), below {low:N0} ({P(low)}), above {high:N0} ({P(high)}), slower {slow:N0} ({P(slow)}), faster {fast:N0} ({P(fast)}); {bad} aircraft left the bands at some point. Within 45 nm ({np:N0} points): side to side {Q(nO)}, below {Q(nL)}, above {Q(nH)}, slower {Q(nS)}, faster {Q(nF)}";
    }
    public string Line() => $"{Case}: {(Passed ? "PASS" : $"FAIL ({Failures.Count}: {string.Join(", ", Failures.GroupBy(f => f.Check).Select(g => $"{g.Key} {g.Count()}"))})")} — {Minutes:0} min replayed, {Brought} of LAIA's aircraft brought in{(Skipped > 0 ? $", {Skipped} not ({string.Join("; ", SkippedWhy.Take(3))})" : "")}{(Notes.Count > 0 ? $"; noted: {string.Join("; ", Notes.Take(3))}" : "")}";
}

/// <summary>
/// Flies a <see cref="FlightCase"/> again offline (agreed 28 Dec: "flight tests"): the airport as LAIA runs it, its traffic
/// brought in where and when each was first recorded (arrivals in the air where they were taken over, departures at their
/// stand pushing back when they really did), the pilot moved along their recorded track — so LAIA decides everything
/// afresh, as it would live — and <see cref="FlightChecks"/> watching every half second.
/// What a replay can't do: the pilot flies exactly as they did that day, so a speed LAIA asks for isn't flown — the checks
/// judge what LAIA decides and tells the pilot, not how they'd have reacted. Parked aircraft that never moved aren't in the
/// recording, so stands look emptier than they were.
/// </summary>
public static class FlightReplay
{
    private sealed class Source : IFlightSource
    {
        public AircraftIdentity NewAircraft(string airport, int maxGateSize, Random rng, IReadOnlyCollection<string>? airlines = null) => new("DAL", "B738", "DAL" + rng.Next(100, 3000), "KXXX");
        public (string callsign, string other) NewFlight(string airport, string airline, bool departure, Random rng, string type = "") => (airline + rng.Next(100, 3000), "KXXX");
    }

    private static ScheduleLeg Leg(string cs, string type, string dep, string arr)
    {
        var op = new string(cs.TakeWhile(char.IsLetter).ToArray());
        return new ScheduleLeg { Operator = op, Airline = op, Flight = cs[op.Length..], Type = type, Dep = dep, Arr = arr };
    }

    /// <summary>Minutes into the week (Monday 00:00 UTC = 0) at a unix time.</summary>
    private static double WeekMinute(double unix)
    {
        var d = DateTimeOffset.FromUnixTimeSeconds((long)unix).UtcDateTime;
        var dow = ((int)d.DayOfWeek + 6) % 7;
        return dow * 1440 + d.Hour * 60 + d.Minute + d.Second / 60.0;
    }

    public static FlightResult Run(AirportModel apt, AirportProfile? learned, FlightCase c, string version = "",
        RouteModel? routes = null, AtcModel? atc = null, TechniqueModel? tech = null, Func<bool>? keepGoing = null, StreamMiner.AirportStreams? streams = null, RealBands? bands = null, PastWinds? winds = null, bool airCore = false)
    {
        var res = new FlightResult { Case = c.Name, Version = version, Minutes = c.Minutes };
        if (c.User.Count < 2) { res.Failures.Add(new(0, "", "case", "no track for the pilot")); return res; }
        TrafficWorld? w = null;
        w = new TrafficWorld(apt, new Source(), seed: 11)
        {
            Automatic = false, GenericTraffic = false, HoldRunways = false, WaitForTaxiFlow = true,
            Wind = new Wind(c.WindFrom, c.WindKt), Learned = learned, LearnedRoutes = routes, Tech = tech,
            Atc = atc, AtcAirport = atc is not null && atc.KnowsAirport(apt.Icao) ? apt.Icao : "general", Streams = streams,
            Log = l => { if (res.Log.Count < 60000) res.Log.Add($"{w!.Time,6:0} {l}"); },
            Bands = bands, UseAirCore = airCore,
        };
        if (airCore) res.Case += " [air core]";
        var arr = c.ArrRunways.Where(r => apt.Ends.Any(e => e.Ident == r)).ToList();
        var dep = c.DepRunways.Where(r => apt.Ends.Any(e => e.Ident == r)).ToList();
        if (arr.Count == 0 && dep.Count > 0) arr = dep.ToList();
        if (dep.Count == 0 && arr.Count > 0) dep = arr.ToList();
        if (arr.Count > 0) w.AtisText = $"REPLAY INFO A. ILS RWY {string.Join(" AND RWY ", arr)} APCHS IN USE. DEPG RWY {string.Join(" AND RWY ", dep)}.";
        w.WeekMinute = WeekMinute(c.StartT);
        w.SelectRunways(true);
        // The pilot.
        w.UserCallsign = c.UserCallsign; w.UserType = c.UserType;
        if (c.Outbound) { w.UserOrigin = apt.Icao; w.UserDepGate = c.UserGate; }
        else { w.UserDestination = apt.Icao; w.UserStar = c.UserStar; w.UserArrGate = c.UserGate; }

        var checks = new FlightChecks(w, c, res);
        var pending = new Queue<CaseAircraft>(c.Traffic.OrderBy(a => a.FirstT));
        var ui = 0;
        var end = c.EndT - c.StartT;
        var lastShown = new Dictionary<string, string>();
        while (w.Time < end)
        {
            var now = c.StartT + w.Time;
            // LAIA's aircraft, each when first recorded.
            while (pending.Count > 0 && pending.Peek().FirstT <= now + 0.01)
            {
                var a = pending.Dequeue();
                try { if (Bring(w, apt, c, a, now, out var why)) res.Brought++; else { res.Skipped++; if (res.SkippedWhy.Count < 20) res.SkippedWhy.Add($"{a.Callsign} {why}"); } }
                catch (Exception ex) { res.Skipped++; if (res.SkippedWhy.Count < 20) res.SkippedWhy.Add($"{a.Callsign} couldn't be brought in ({ex.Message})"); }
            }
            // The pilot, along their track.
            while (ui + 1 < c.User.Count && c.User[ui + 1].T <= now) ui++;
            var p0 = c.User[ui]; var p1 = c.User[Math.Min(ui + 1, c.User.Count - 1)];
            var k = p1.T > p0.T ? Math.Clamp((now - p0.T) / (p1.T - p0.T), 0, 1) : 0;
            w.UserPos = apt.Map.ToXY(p0.Lat + (p1.Lat - p0.Lat) * k, p0.Lon + (p1.Lon - p0.Lon) * k);
            w.UserAltFt = p0.AltFt + (p1.AltFt - p0.AltFt) * k;
            w.UserVs = p1.T > p0.T ? (p1.AltFt - p0.AltFt) / (p1.T - p0.T) * 60 : 0;
            w.UserGs = p0.Gs + (p1.Gs - p0.Gs) * k;
            w.UserTrack = Geo2.Norm(p0.Track + Geo2.Diff(p1.Track, p0.Track) * k);
            w.UserOnGround = k < 0.5 ? p0.OnGround : p1.OnGround;
            w.WeekMinute = WeekMinute(now);
            // The winds aloft of the day flown (the Open-Meteo archive), every 10 minutes: LAIA's aircraft fly in the same air
            // the real ones did (29 Dec: with the surface wind at every height, they flew 60 kt faster over the ground than
            // real traffic into a westbound headwind).
            if (winds is not null && (w.Aloft is null || (int)Math.Round(w.Time * 2) % 1200 == 0))
            {
                var prof = new Wind[WindsAloft.ProfileSteps];
                var ok = true;
                for (var lv = 0; lv < prof.Length && ok; lv++)
                {
                    if (winds.At(now, lv * WindsAloft.ProfileStepFt) is not { } uv) { ok = false; break; }
                    var kt = Math.Sqrt(uv.u * uv.u + uv.v * uv.v);
                    prof[lv] = new Wind(Geo2.Norm(Math.Atan2(-uv.u, -uv.v) * 180 / Math.PI), kt);
                }
                if (ok) { prof[0] = w.Wind; w.Aloft = prof; }
            }
            w.Step(0.5);
            checks.Step(now);
            // Against the real bands every 10 s (step 1: measuring only).
            if ((int)Math.Round(w.Time * 2) % 20 == 0 && res.Tracks.Count < 60000)
            {
                foreach (var f in w.Flights)
                    if (f.Kind == "arrival" && !f.Done && !f.OnGround && f.Pos.Length < 60 * Geo2.MPerNm)
                        res.Tracks.Add(FormattableString.Invariant($"{w.Time:0},{f.Callsign},{f.Rwy?.Ident},{(f.AirCore || f.RealGoAround ? "new" : "old")},{f.Pos.X / Geo2.MPerNm:0.00},{f.Pos.Y / Geo2.MPerNm:0.00},{f.AltFt:0}"));
                if (w.UserPos is { } tup && !w.UserOnGround && tup.Length < 60 * Geo2.MPerNm)
                    res.Tracks.Add(FormattableString.Invariant($"{w.Time:0},{c.UserCallsign},,you,{tup.X / Geo2.MPerNm:0.00},{tup.Y / Geo2.MPerNm:0.00},{w.UserAltFt:0}"));
            }
            if (bands is not null && (int)Math.Round(w.Time * 2) % 20 == 0) BandStep(w, bands, res, now, winds);
            // What the pilot was shown, as it changed (for the review).
            foreach (var n in w.Notices)
                if (!lastShown.TryGetValue(n.Id, out var was) || was != n.Text) { lastShown[n.Id] = n.Text; if (res.NoticesShown.Count < 3000) res.NoticesShown.Add($"{w.Time,6:0} {n.Text}"); }
            if (keepGoing is not null && (int)(w.Time * 2) % 200 == 0 && !keepGoing()) { res.Failures.Add(new(w.Time, "", "case", "stopped before the end")); break; }
        }
        checks.Finish();
        return res;
    }

    /// <summary>Each of LAIA's aircraft in the air checked against the band for its runway and kind (step 1 of the air core).</summary>
    private static void BandStep(TrafficWorld w, RealBands bands, FlightResult res, double now, PastWinds? winds)
    {
        res.Bands ??= new();
        foreach (var f in w.Flights)
        {
            if (f.Done || f.OnGround || f.Rwy is null || f.Kind is not ("arrival" or "departure")) continue;
            if (!res.Bands.TryGetValue(f.Callsign, out var t)) res.Bands[f.Callsign] = t = new RealBands.FlightTally { Callsign = f.Callsign, Kind = f.Kind, Runway = f.Rwy.Ident };
            t.Points++;
            var j = bands.Judge(f.Rwy.Ident, f.Kind == "arrival", f.Pos, f.Heading, f.AltFt, f.Gs, winds?.Along(now, f.AltFt, f.Heading) ?? double.NaN);
            if (j is not { } v) { t.NoBand++; continue; }
            var near = f.Pos.Length < 45 * Geo2.MPerNm;
            var dnm = f.Pos.Length / Geo2.MPerNm;
            var bin = $"{(f.Kind == "arrival" ? "arr" : "dep")}{(f.AirCore ? "+core" : "")} {(dnm < 10 ? "0-10" : dnm < 25 ? "10-25" : dnm < 45 ? "25-45" : dnm < 100 ? "45-100" : "100-200")}";
            var bb = res.BandBins.GetValueOrDefault(bin);
            res.BandBins[bin] = (bb.pts + 1, bb.side + (v.lateral ? 1 : 0), bb.vert + (!v.lateral && (v.belowFt > 0 || v.aboveFt > 0) ? 1 : 0));
            if (near) { t.NearPoints++; if (v.lateral) t.NearOutside++; else { if (v.belowFt > 0) t.NearLow++; if (v.aboveFt > 0) t.NearHigh++; if (v.slowKt > 0) t.NearSlow++; if (v.fastKt > 0) t.NearFast++; } }
            var when = DateTimeOffset.FromUnixTimeSeconds((long)now).UtcDateTime.ToString("HH:mm:ss");
            var where = $"{f.Pos.Length / Geo2.MPerNm:0} nm {Geo2.Norm(f.Pos.Bearing):000}° from the field, {f.AltFt:0} ft, {f.Gs:0} kt, heading {Geo2.Norm(f.Heading):000}";
            if (v.lateral && near && t.FirstSideNear.Length == 0) t.FirstSideNear = $"{when} {where}; {(f.AirCore ? "air core" : "own rules")}, {f.Phase}, {(f.Path is { } fp0 ? $"{(fp0.At(Math.Clamp(f.S, 0, fp0.Length)).p - f.Pos).Length:0} m off its path" : "")}; {f.Route}";
            if (v.lateral) { t.Outside++; if (t.FirstOut.Length == 0) t.FirstOut = $"{when} outside side to side, {where}"; continue; }
            if ((v.belowFt > 0 || v.aboveFt > 0) && t.FirstVert.Length == 0 && bands.For(f.Rwy.Ident, f.Kind == "arrival") is { } bnd)
            {
                var lk = RealBands.Look(bnd, f.Pos, f.Heading);
                var ahead = f.AltLimits.Where(c => c.S >= f.S).Take(2).Select(c => $"{(c.S - f.S) / Geo2.MPerNm:0.0} nm on {c.Min:0}–{c.Max:0}");
                t.FirstVert = $"{when} {(v.belowFt > 0 ? $"{v.belowFt:0} ft below" : $"{v.aboveFt:0} ft above")}, {where}; real there {lk.AltLo:0}/{lk.AltMed:0}/{lk.AltHi:0} ft; aiming {f.DbgWant:0} (plan {f.DbgPlan:0}, floor {f.DbgFloor:0}), {f.Vs:0} ft/min, {f.Ias:0} kt IAS; limits ahead: {string.Join(", ", ahead)}; {f.Route}";
            }
            if (v.belowFt > 0) { t.Low++; t.WorstAltFt = Math.Max(t.WorstAltFt, v.belowFt); if (t.FirstOut.Length == 0) t.FirstOut = $"{when} {v.belowFt:0} ft below the lowest real, {where}"; }
            if (v.aboveFt > 0) { t.High++; t.WorstAltFt = Math.Max(t.WorstAltFt, v.aboveFt); if (t.FirstOut.Length == 0) t.FirstOut = $"{when} {v.aboveFt:0} ft above the highest real, {where}"; }
            if (v.slowKt > 0) { t.Slow++; t.WorstKt = Math.Max(t.WorstKt, v.slowKt); if (t.FirstOut.Length == 0) t.FirstOut = $"{when} {v.slowKt:0} kt slower than the real slowest − 15, {where}"; }
            if (v.fastKt > 0) { t.Fast++; t.WorstKt = Math.Max(t.WorstKt, v.fastKt); if (t.FirstOut.Length == 0) t.FirstOut = $"{when} {v.fastKt:0} kt faster than the real fastest + 15, {where}"; }
        }
    }

    /// <summary>One of LAIA's aircraft into the replay as first recorded: an arrival in the air where it was taken over, a
    /// departure at the stand it pushed back from (pushing back now). Anything else (already rolling out, already airborne
    /// as a departure, or a departure first seen away from any stand) is left out and said so.</summary>
    private static bool Bring(TrafficWorld w, AirportModel apt, FlightCase c, CaseAircraft a, double now, out string why)
    {
        why = "";
        var p = apt.Map.ToXY(a.Lat, a.Lon);
        if (a.Kind == "arrival")
        {
            if (a.Phase is "taxi in" or "landing roll" or "parked" or "at gate" || a.AltFt - apt.ElevationFt < 200) { why = "already on the ground"; return false; }
            // There from the first minute within 10 nm of him: the injection rule wouldn't have put it there (KATL, 28 Dec, the day before the rule:
            // LAIA started 14 nm out, two arrivals set down beside him, three go-arounds in every flight test since).
            if (w.UseAirCore && a.FirstT - c.StartT <= 60 && c.User.Count > 0 && !c.User[0].OnGround && (apt.Map.ToXY(c.User[0].Lat, c.User[0].Lon) - p).Length < 10 * Geo2.MPerNm)
            { why = "within 10 nm of you as the recording starts (the injection rule keeps it out now)"; return false; }
            var e = apt.Ends.FirstOrDefault(x => x.Ident == a.Runway) ?? w.ArrRwy;
            if (e is null) { why = "no runway"; return false; }
            var f = w.SpawnArrival(0, false, Leg(a.Callsign, a.Type, "", apt.Icao), (e, null), entry: (p, a.AltFt, Math.Max(a.AltFt, 10000)));
            if (f is null) { why = "its way in couldn't be built"; return false; }
            if (w.NoRealWayIn(f)) { w.Flights.Remove(f); why = $"no real way in to {e.Ident} from there (live: brought in later)"; return false; }
            return true;
        }
        if (a.Kind == "departure")
        {
            if (a.Phase is "climbing" or "takeoff roll" or "departing" or "airborne" || a.AltFt - apt.ElevationFt > 200) { why = "already airborne"; return false; }
            var spot = apt.Spots.Where(s => (s.P - p).Length < s.RadiusM + 80).OrderBy(s => (s.P - p).Length).FirstOrDefault();
            if (spot is null) { why = $"first recorded {a.Phase} away from any stand"; return false; }
            var leg = Leg(a.Callsign, a.Type, apt.Icao, "");
            var parked = w.SpawnParked(spot, leg);
            var d = w.StartDeparture(parked, 1, leg);
            if (d is null) { why = "couldn't start as a departure"; return false; }
            // Off the runway it was recorded on, unless real departures on the SID it has now don't use that one and do use the one chosen for it
            // (1 Jan: ASA675, ORCKA5, chosen for 24L, was put back on 25R and turned the other way).
            if (apt.Ends.FirstOrDefault(x => x.Ident == a.Runway) is { } r && !(d.Rwy is { } own && w.SidUse(d, own) >= 3 && w.SidUse(d, r) < 3)) d.Rwy = r;
            return true;
        }
        why = $"recorded as {a.Kind}";
        return false;
    }
}

/// <summary>
/// What a flight test checks, every half second (agreed 28 Dec), each failure said once per aircraft and episode:
/// <list type="bullet">
/// <item>separation: any of LAIA's aircraft within 3 nm and 1,000 ft of the pilot in the air (both lined up on
/// different parallel finals excepted);</item>
/// <item>unwarned closure: the pilot closing on an aircraft ahead, going their way, to under 5 nm and within 2,000 ft,
/// with no warning naming it (a speed, slowing, catching or closing) in the 10 minutes before;</item>
/// <item>holding for you while ahead: one of LAIA's aircraft on the ground stopped "for your aircraft" while it is ahead of
/// the pilot, going their way;</item>
/// <item>turning in place: an aircraft on the ground (not pushing back) turning more than 60° in 10 s while moving less
/// than 15 m;</item>
/// <item>notice flipping: a notice changing back to what it said before three times within two minutes (numbers aside);</item>
/// <item>needless re-route: the pilot's taxi route changed for an aircraft "coming at you" that was going their way.</item>
/// </list>
/// </summary>
public sealed class FlightChecks
{
    private readonly TrafficWorld _w; private readonly FlightCase _c; private readonly FlightResult _r;
    private readonly HashSet<string> _said = new();
    private readonly Dictionary<string, double> _lossFrom = new(), _lossMin = new();
    private readonly Dictionary<string, List<(double t, double hdg, V2 p)>> _ground = new();
    private readonly Dictionary<string, List<(double t, string sig)>> _noticeSigs = new();
    private readonly List<(double t, string text)> _noticeLog = new();
    private readonly Dictionary<string, (double t, double apart)> _closing = new();
    private readonly HashSet<string> _reroutes = new();

    private readonly HashSet<string> _atStart, _inheritedSaid = new();
    public FlightChecks(TrafficWorld w, FlightCase c, FlightResult r) { _w = w; _c = c; _r = r; _atStart = c.Traffic.Where(a => a.AtStart || a.FirstT - c.StartT <= 60).Select(a => a.Callsign).ToHashSet(); }   // in the recording's first minute: LAIA's live start-up placed it (KATL-in: SWA483 1.2 nm from the pilot 48 s in)

    private void Fail(double now, string check, string key, string text)
    {
        if (!_said.Add(check + "|" + key)) return;
        _r.Failures.Add(new FlightFailure(_w.Time, DateTimeOffset.FromUnixTimeSeconds((long)now).UtcDateTime.ToString("HH:mm:ss") + "Z", check, text));
    }

    public void Step(double now)
    {
        if (_w.UserPos is not { } u) return;
        var nm = Geo2.MPerNm;
        // Notices shown now (kept 10 minutes for the closure check; signatures for the flip check).
        foreach (var n in _w.Notices)
        {
            _noticeLog.Add((now, n.Text));
            var sig = System.Text.RegularExpressions.Regex.Replace(n.Text, @"\d[\d,]*(\.\d+)?", "#");
            var l = _noticeSigs.TryGetValue(n.Id, out var x) ? x : _noticeSigs[n.Id] = new();
            if (l.Count == 0 || l[^1].sig != sig) l.Add((now, sig));
            l.RemoveAll(e => now - e.t > 120);
            var backs = 0;
            for (var i = 2; i < l.Count; i++) if (l[i].sig == l[i - 2].sig && l[i].sig != l[i - 1].sig) backs++;
            if (backs >= 3) Fail(now, "notice flipping", n.Id, $"notice \"{Short(n.Text)}\" changed back and forth {backs + 1} times in 2 minutes");
        }
        _noticeLog.RemoveAll(e => now - e.t > 600);

        // As the pilot comes over the runway's start to land: nobody on it in front of them (1 Jan, KRSW SWA1283).
        if (!_w.UserOnGround && !_c.Outbound && _w.UserAltFt - _w.Apt.ElevationFt < 200 && _w.UserVs < 300 && _w.Apt.Ends.FirstOrDefault(e => Math.Abs(e.Offset(u)) < 60 && e.Along(u) is > -600 and < 600 && Math.Abs(Geo2.Diff(e.Heading, _w.UserTrack)) < 20) is { } over)
            foreach (var f in _w.Flights.Where(f => !f.Done && f.OnGround && f.OnRunway == over.Runway && over.Along(f.Pos) > over.Along(u)))
                Fail(now, "runway occupied", f.Callsign, $"{f.Callsign} ({f.Type}) on runway {over.Ident} ({f.Phase}) as you came in to land on it");

        var fwd = V2.FromBearing(_w.UserTrack);
        if (!_w.UserOnGround && _w.UserAltFt - _w.Apt.ElevationFt > 300)
        {
            var userLined = _w.UserLinedUpOn();
            foreach (var f in _w.Flights)
            {
                if (f.Done || f.OnGround || f.Kind is not ("arrival" or "departure")) continue;
                var apart = (f.Pos - u).Length / nm; var vert = Math.Abs(f.AltFt - _w.UserAltFt);
                // Separation: 3 nm / 1,000 ft (terminal), parallel finals excepted. 1,000 ft is between assigned altitudes, and
                // a readout within ±300 ft of the assigned one counts as at it (FAA 7110.65 5-2-17): a pilot at 2,840 ft under an
                // arrival level at 3,800 ft (28 Dec flight tests, KBOS: ten "losses" at 940–1,000 ft) is separated. Checked at
                // under 900 ft — stricter than that tolerance, so only a real squeeze fails.
                const double vertMin = 900;
                var parallel = (userLined is { } ul && _w.LinedUp(f) && f.Rwy is { } fr && fr.Runway != ul.Runway) || _w.LegalBesideUser(f, u) || _w.OwnParallels(f, u);
                // Already that close in the first two minutes, as the recording had it at the start: where LAIA placed it
                // live then, not a decision of the version being tested — noted, not failed.
                var inherited = _w.Time < 120 && _atStart.Contains(f.Callsign);
                if (apart < 3 && vert < vertMin && !parallel && inherited)
                {
                    if (_inheritedSaid.Add(f.Callsign)) _r.Notes.Add($"{f.Callsign} started {apart:0.0} nm / {vert:0} ft from you as recorded (not this version's doing)");
                }
                else if (apart < 3 && vert < vertMin && !parallel)
                {
                    if (!_lossFrom.ContainsKey(f.Callsign)) _lossFrom[f.Callsign] = now;
                    _lossMin[f.Callsign] = Math.Min(_lossMin.GetValueOrDefault(f.Callsign, 99), apart);
                    Fail(now, "separation", f.Callsign, $"{f.Callsign} ({f.Type}) {apart:0.0} nm and {vert:0} ft from you (you at {_w.UserAltFt:N0} ft)");
                }
                else if (_lossFrom.Remove(f.Callsign) && _lossMin.Remove(f.Callsign, out var mn))
                    _said.Remove("separation|" + f.Callsign);   // a new episode is said again
                // Unwarned closure: ahead of the pilot, going their way, the gap shrinking.
                var rel = f.Pos - u; var along = V2.Dot(rel, fwd) / nm; var side = Math.Abs(rel.X * fwd.Y - rel.Y * fwd.X) / nm;
                var sameWay = Math.Abs(Geo2.Diff(f.Heading, _w.UserTrack)) < 45;
                // Not traffic "ahead" on a parallel runway's own final (KLAX, 29 Dec: UAL2333 for 24R, the pilot for 25L).
                if (f.Rwy is { } frw && _w.UserArr?.Rwy is { } urw && frw.Runway != urw.Runway && Math.Abs(Geo2.Diff(frw.Heading, urw.Heading)) < 10 && _w.LinedUp(f)) sameWay = false;
                if (along > 0 && side < 5 && sameWay && vert < 2000)
                {
                    if (_closing.TryGetValue(f.Callsign, out var was) && now - was.t >= 30)
                    {
                        var shrinking = apart < was.apart - 0.05;
                        _closing[f.Callsign] = (now, apart);
                        // A warning names it and says what to do about the gap (a speed, slowing, catching or closing) — a
                        // "joining your arrival … expect to follow" alone isn't one.
                        if (shrinking && apart < 5 && !_noticeLog.Any(e => e.text.Contains(f.Callsign, StringComparison.Ordinal) && Warns(e.text)))
                            Fail(now, "unwarned closure", f.Callsign, $"closing on {f.Callsign} ({f.Type}) ahead of you, {apart:0.0} nm and {vert:0} ft, with no warning about it in the last 10 minutes");
                    }
                    else if (!_closing.ContainsKey(f.Callsign)) _closing[f.Callsign] = (now, apart);
                }
                else _closing.Remove(f.Callsign);
            }
        }
        // On the ground.
        foreach (var f in _w.Flights)
        {
            if (f.Done || !f.OnGround) { _ground.Remove(f.Callsign); continue; }
            // Holding for the pilot while ahead of them, going their way.
            if (_w.UserOnGround && (f.HeadOnHold || f.BlockedByUser))
            {
                var rel = f.Pos - u; var along = V2.Dot(rel, fwd); var side = Math.Abs(rel.X * fwd.Y - rel.Y * fwd.X);
                if (along > 0 && along < 800 && side < 40 && Math.Abs(Geo2.Diff(f.Heading, _w.UserTrack)) < 100)
                    Fail(now, "holding for you while ahead", f.Callsign, $"{f.Callsign} ({f.Type}) stopped for your aircraft while {along:0} m ahead of you, going your way");
            }
            // Turning in place (not pushing back).
            if (f.Phase is "pushback" or "parked" or "boarding" or "at gate") { _ground.Remove(f.Callsign); continue; }
            var g = _ground.TryGetValue(f.Callsign, out var gl) ? gl : _ground[f.Callsign] = new();
            g.Add((now, f.Heading, f.Pos));
            g.RemoveAll(e => now - e.t > 10);
            if (g.Count > 4)
            {
                var turned = 0.0; for (var i = 1; i < g.Count; i++) turned += Math.Abs(Geo2.Diff(g[i].hdg, g[i - 1].hdg));
                var moved = (g[^1].p - g[0].p).Length;
                if (turned > 60 && moved < 15)
                {
                    // Where on its path (for finding the cause): how far along, the path's own turn there, how long in this phase.
                    var at = f.Path is { } fp ? $"; {f.S:0} of {fp.Length:0} m along its path{(f.Reverse ? " (reversing)" : "")}, path heading {fp.At(f.S).dir:000}° then {fp.At(Math.Min(fp.Length, f.S + 30)).dir:000}° 30 m on, {_w.Time - f.PhaseTime:0} s in {f.Phase}, {f.Gs:0} kt" : "; no path";
                    Fail(now, "turning in place", f.Callsign, $"{f.Callsign} ({f.Type}) turned {turned:0}° in 10 s moving {moved:0} m ({f.Phase}){at}");
                }
            }
        }
        // Needless re-route: "Re-routed — X coming at you" (judged once, when it's given) while X was ahead of the pilot on
        // their route going their way — or not moving toward them at all.
        foreach (var n in _w.Notices)
        {
            if (!n.Text.StartsWith("Re-routed — ", StringComparison.Ordinal)) continue;
            if (_reroutes.Contains(n.Text)) continue;
            _reroutes.Add(n.Text);
            var cs = n.Text["Re-routed — ".Length..].Split(' ')[0];
            if (_w.Flights.FirstOrDefault(x => x.Callsign == cs && !x.Done) is not { } o) continue;
            var toward = V2.Dot(u - o.Pos, V2.FromBearing(o.Heading)) > 0 && o.Gs >= 3;
            if (_w.AheadOnUserRoute(o) || !toward)
                Fail(now, "needless re-route", cs + "@" + (int)(now / 60), $"your taxi route was changed for {cs} \"coming at you\" — it was {(toward ? "ahead of you on your route, going your way" : "not moving toward you")} (it heading {o.Heading:000}° at {o.Gs:0} kt, you {_w.UserTrack:000}°)");
        }
    }

    public void Finish()
    {
        // A full circle by any of LAIA's aircraft fails the test (31 Dec: seven were missed in the summary).
        foreach (var l in _r.Log.Where(x => x.Contains("UNREALISTIC") && x.Contains("a loop: turned")).ToList())
            Fail(_c.StartT + (double.TryParse(l.AsSpan(0, Math.Min(6, l.Length)), out var t) ? t : 0), "full circle", l.Split(':')[0].Trim(), l.Trim());
    }

    private static bool Warns(string t) =>
        new[] { "reduce", "slow", "Mach", "catching", "closing", "go around", "speed" }.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static string Short(string s) => s.Length <= 90 ? s : s[..90] + "…";
}
