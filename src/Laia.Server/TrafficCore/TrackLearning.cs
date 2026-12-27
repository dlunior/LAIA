using System.Text.Json;
using System.Text.Json.Serialization;

namespace Laia.Server.TrafficCore;

/// <summary>One aircraft's recorded positions (from adsb.lol history): seconds, position, altitude (null on the ground), track.</summary>
/// <summary>A point of a real track: time, position, altitude as the aircraft's ADS-B reports it (pressure altitude, on
/// the standard 29.92), track, and — where it reports one — its GPS height (above the WGS84 ellipsoid).</summary>
public sealed record TrackPoint(double T, double Lat, double Lon, double? AltFt, double Track, double? GeomFt = null, string? Cs = null);

/// <summary>
/// What an airport's real traffic does, learned from real tracks (M6): per landing runway, where vectored arrivals
/// join the final, at what angle, how far out the downwind sits and where it turns base, and the altitudes on the way
/// in; per departure runway, the typical paths flown off it in each direction (the radar-vector departures); and a
/// sample of real tracks to show on the map next to LAIA's.
/// </summary>
public sealed class AirportProfile
{
    public string Icao { get; set; } = "";
    public string Source { get; set; } = "";
    public string Day { get; set; } = "";
    /// <summary>How the real heights were put on the local altimeter (10 Dec).</summary>
    public string AltitudeNote { get; set; } = "";
    public DateTime LearnedUtc { get; set; }
    public Dictionary<string, RunwayArrivals> Arrivals { get; set; } = new();
    public Dictionary<string, RunwayDepartures> Departures { get; set; } = new();
    public List<SampleTrack> Samples { get; set; } = new();
    /// <summary>Real taxi tracks (ground positions off the runways), each with the runway it landed on or left from.</summary>
    public List<TaxiTrack> Taxi { get; set; } = new();
    /// <summary>What the profile holds: 2 = with taxi tracks; 3 = airline passenger jets only; 4 = three days. Older ones are learned again.</summary>
    public int Version { get; set; }
    public const int CurrentVersion = 17;  // 17: no stretch across a gap of more than 5 minutes (another visit joined on); 16: ground tracks with their callsigns (real gate use); 15: each real track's aircraft type (from the collector's flight records); 14: real departures' first 100 nm with their destinations; 13: heights on the local altimeter (GPS height, else each flight's own altimeter offset from its final), not pressure altitude; 12: arrival flows (by the direction they come from); 11: close parallels told apart (nearest centreline); 10: arrivals counted by the direction they came from; 9: seen only well above the runway (KGPI)
    // 8: thin flows;   // 7: more days when one flow wasn't seen (KATL);   // 5: landings seen only down to a few hundred feet count (KMCI); 6: arrival samples kept (KMCI)

    /// <summary>Where a point lies seen from a runway's threshold, measured from the extended final (degrees, -180…180;
    /// + clockwise from the final, which is the pilot's left on it).</summary>
    public static double FromDeg(RunwayEnd r, V2 p) => Geo2.Diff(r.Heading + 180, (p - r.Threshold).Bearing);
    /// <summary>The 30° sector (its centre) a direction falls in.</summary>
    public static int Sector(double fromDeg) { var c = (int)Math.Round(fromDeg / 30) * 30; return c == -180 ? 180 : c; }

    public sealed class TaxiTrack
    {
        public string Kind { get; set; } = "";       // arrival (taxi in) or departure (taxi out)
        public string Runway { get; set; } = "";
        public List<double[]> Points { get; set; } = new();   // lat, lon, track (°)
        /// <summary>When it landed or took off (Unix seconds), to find its flight in the collector's records.</summary>
        public double T { get; set; }
        /// <summary>Its callsign (e.g. EDV5183), from the collector's records (14 Dec: where each airline's aircraft really
        /// park, and which brand a regional flight flies for); "" when it couldn't be told.</summary>
        public string Callsign { get; set; } = "";
    }

    /// <summary>Each learned ground track's callsign, matched by landing / take-off time within 90 s (only one match).</summary>
    public static int TagTaxi(AirportProfile prof, string icao, IEnumerable<TraceLegs.Leg> legs)
    {
        var arr = legs.Where(l => l.Arr.Equals(icao, StringComparison.OrdinalIgnoreCase) && !double.IsNaN(l.ArrT) && l.Callsign.Length >= 4).Select(l => (t: l.ArrT, cs: l.Callsign.Trim())).ToList();
        var dep = legs.Where(l => l.Dep.Equals(icao, StringComparison.OrdinalIgnoreCase) && !double.IsNaN(l.DepT) && l.Callsign.Length >= 4).Select(l => (t: l.DepT, cs: l.Callsign.Trim())).ToList();
        var n = 0;
        foreach (var t in prof.Taxi)
        {
            if (t.T <= 0) continue;
            var near = (t.Kind == "arrival" ? arr : dep).Where(x => Math.Abs(x.t - t.T) < 90).ToList();
            if (near.Count == 1) { t.Callsign = near[0].cs; n++; }
        }
        return n;
    }

    public sealed class RunwayArrivals
    {
        public int Count { get; set; }
        public int Vectored { get; set; }
        /// <summary>Distance from the threshold where they're established on the final (nm): 25th, 50th, 75th percentile.</summary>
        public double JoinP25 { get; set; }
        public double JoinP50 { get; set; }
        public double JoinP75 { get; set; }
        public double InterceptDeg { get; set; }
        public double DownwindNm { get; set; }
        public double BaseNm { get; set; }
        public int LeftDownwinds { get; set; }
        public int RightDownwinds { get; set; }
        /// <summary>Median altitude (ft) at 10, 20 and 30 nm from the airport.</summary>
        public double[] AltAt { get; set; } = new double[3];
        /// <summary>
        /// How many of them came from each direction (12 bins of 30°: the bearing from the airport to where the track
        /// starts, ~45 nm out) — which runway arrivals from each side really land on (user, 19 Nov: "ADSB can tell us which
        /// arrivals land on which runways and they should weigh into LAIA's calculations").
        /// </summary>
        public int[] FromBearing { get; set; } = new int[12];
        /// <summary>
        /// The ways in, apart (user, 1 Dec: "How do we get LAIA to learn this from the data instead of doing tiny individual
        /// fix for each field?"): real arrivals grouped by where they came from relative to the runway, each group with its
        /// own technique — where it joins the final, at what angle, how far off its downwind is, where it turns base and how
        /// far controllers stretch that when busy. One shape per runway had mixed them: at KLAX the north downwind, the
        /// east straight-ins and the south joins averaged into one that fitted none.
        /// </summary>
        public List<ArrivalFlow> Flows { get; set; } = new();
    }

    /// <summary>Real arrivals to a runway from one direction (a 30° sector of the bearing from the threshold to where they
    /// were 40 nm out, measured from the extended final: 0 straight in, ±90 abeam, 180 from beyond the field; + is left of
    /// the final as the pilot sees it).</summary>
    public sealed class ArrivalFlow
    {
        public int SectorDeg { get; set; }   // centre of the sector
        public int Count { get; set; }
        public int Vectored { get; set; }    // flew a downwind
        public double JoinP25 { get; set; }
        public double JoinP50 { get; set; }
        public double JoinP75 { get; set; }
        public double InterceptDeg { get; set; }
        public double DownwindNm { get; set; }
        public double BaseNm { get; set; }
        /// <summary>How far out the base turn goes when controllers stretch it (90th percentile).</summary>
        public double BaseP90 { get; set; }
    }

    public sealed class RunwayDepartures
    {
        public int Count { get; set; }
        /// <summary>Typical paths off this runway, by the direction they leave in (30° bins of the bearing at ~20 nm):
        /// the median position at each nm of path, as lat/lon pairs.</summary>
        public List<DeparturePath> Paths { get; set; } = new();
        public double FirstTurnNm { get; set; }
    }

    public sealed class DeparturePath
    {
        public int Bearing { get; set; }
        public int Count { get; set; }
        public List<double[]> Points { get; set; } = new();
    }

    /// <summary>
    /// Real departures' first 100 nm with where they went (user, 12 Dec): off which runway, to which airport ("" when it
    /// landed somewhere not watched), the bearing from the field where it was last seen (about 100 nm out, on course by
    /// then), and every nm along its way: lat, lon, height (local altimeter below 18,000 ft), seconds since the take-off.
    /// </summary>
    public List<DepartureTrack> Departures100 { get; set; } = new();
    public sealed class DepartureTrack
    {
        public string Runway { get; set; } = "";
        public string To { get; set; } = "";
        public double EndBearing { get; set; }
        public List<double[]> Points { get; set; } = new();
    }

    public sealed class SampleTrack
    {
        public string Kind { get; set; } = "";
        public string Runway { get; set; } = "";
        public List<double[]> Points { get; set; } = new();   // lat, lon, alt, seconds to the landing / since the take-off
        /// <summary>When it landed or took off (Unix seconds): real landing order, rates and gaps.</summary>
        public double T { get; set; }
        /// <summary>The aircraft's ICAO type, from the collector's record of the flight that landed or took off then (13 Dec:
        /// "different aircraft have different landing speeds"); "" when it couldn't be told.</summary>
        public string Type { get; set; } = "";
        /// <summary>The flight's callsign (user, 26 Dec: runway choice by airline where it clearly differs — LAX's
        /// terminals): from the trace itself, else matched from the collector's flight records; null when unknown.</summary>
        public string? Cs { get; set; }
    }

    /// <summary>
    /// Each real track's aircraft type (user, 13 Dec, KSEA–KIAD): the collector's flight records (callsign, type, take-off
    /// and landing times) matched to the tracks by the landing or take-off time at this airport — the record within 90 s,
    /// and only when no other record is within 90 s of it too.
    /// </summary>
    public static int TagTypes(AirportProfile prof, string icao, IEnumerable<TraceLegs.Leg> legs)
    {
        var arr = legs.Where(l => l.Arr.Equals(icao, StringComparison.OrdinalIgnoreCase) && !double.IsNaN(l.ArrT) && l.Type.Length > 0).Select(l => (t: l.ArrT, l.Type, l.Callsign)).OrderBy(x => x.t).ToList();
        var dep = legs.Where(l => l.Dep.Equals(icao, StringComparison.OrdinalIgnoreCase) && !double.IsNaN(l.DepT) && l.Type.Length > 0).Select(l => (t: l.DepT, l.Type, l.Callsign)).OrderBy(x => x.t).ToList();
        var n = 0;
        foreach (var smp in prof.Samples)
        {
            var list = smp.Kind == "arrival" ? arr : dep;
            if (list.Count == 0 || smp.T <= 0) continue;
            var near = list.Where(x => Math.Abs(x.t - smp.T) < 90).ToList();
            if (near.Count == 1) { smp.Type = near[0].Type; smp.Cs ??= near[0].Callsign; n++; }
        }
        return n;
    }

    /// <summary>Families of airliners that fly the approach alike (for matching the user with real flights).</summary>
    public static string ApproachFamily(string t) => t switch
    {
        "" => "",
        _ when t.StartsWith("CRJ") || t is "E135" or "E145" or "E35L" or "E170" or "E75L" or "E75S" or "E190" or "E195" or "E290" or "E295" or "BCS1" or "BCS3" or "A220" or "A221" or "A223" => "regional jet",
        _ when t is "DH8A" or "DH8B" or "DH8C" or "DH8D" or "AT43" or "AT45" or "AT72" or "AT75" or "AT76" => "turboprop",
        _ when t.StartsWith("B73") || t is "B37M" or "B38M" or "B39M" or "B3XM" || t.StartsWith("A31") || t.StartsWith("A32") || t is "A19N" or "A20N" or "A21N" or "B712" or "MD88" or "MD90" => "narrowbody",
        _ when t is "B752" or "B753" => "757",
        _ when t.StartsWith("B76") || t.StartsWith("B77") || t.StartsWith("B78") || t.StartsWith("A33") || t.StartsWith("A34") || t.StartsWith("A35") || t.StartsWith("B74") || t.StartsWith("A38") => "widebody",
        _ => "other",
    };

    public string Describe()
    {
        var parts = new List<string>();
        foreach (var (r, a) in Arrivals.OrderByDescending(x => x.Value.Count).Take(4))
            parts.Add($"{r}: {a.Count} arrivals, final joined at {a.JoinP50:0.0} nm ({a.JoinP25:0.0}–{a.JoinP75:0.0}), {a.InterceptDeg:0}° intercept" +
                      (a.Vectored > 0 ? $", downwind {a.DownwindNm:0.0} nm out, base at {a.BaseNm:0} nm" : ""));
        foreach (var (r, d) in Departures.OrderByDescending(x => x.Value.Count).Take(3))
            parts.Add($"{r}: {d.Count} departures in {d.Paths.Count} directions");
        if (Departures100.Count > 0) parts.Add($"{Departures100.Count} departures to 100 nm with where they went ({Departures100.Count(d => d.To.Length > 0)} to a known airport)");
        if (Taxi.Count > 0) parts.Add($"{Taxi.Count} taxi tracks ({Taxi.Count(t => t.Kind == "arrival")} in, {Taxi.Count(t => t.Kind == "departure")} out, {Taxi.Sum(t => t.Points.Count)} ground positions)");
        return $"{Source} {Day}: " + (parts.Count == 0 ? "nothing usable" : string.Join("; ", parts));
    }
}

/// <summary>The real-world shape of vectors to final for a runway (defaults are the generic controller numbers).</summary>
public sealed record VectorShape(double JoinNm, double BaseNm, double DownwindNm, double InterceptDeg)
{
    public static readonly VectorShape Default = new(9.5, 12.5, double.NaN, 28);
}

/// <summary>
/// Learns an <see cref="AirportProfile"/> from real tracks. Landings are found where a track comes down onto a runway
/// aligned with it; take-offs where one climbs away off a runway aligned with it. All in the runway's own frame.
/// </summary>
public static class TrackLearner
{
    private const double Nm = 1852;

    /// <summary>Of the runways a track point fits, the one whose centreline it's nearest — not the first listed (KATL,
    /// 20 Nov: 14 days learned 26L 3,995 arrivals and 26R none, 27L 3,705 and 28 none; real Atlanta lands 26R/27L/28 and
    /// departs 26L/27R. Seen only down to a few hundred feet, the wider check fitted both close parallels — 1,000 ft
    /// apart — and the first listed won).</summary>
    private static RunwayEnd? Nearest(IReadOnlyList<RunwayEnd> ends, V2 p, Func<RunwayEnd, bool> ok)
    {
        RunwayEnd? best = null; var bd = double.MaxValue;
        foreach (var e in ends) { if (!ok(e)) continue; var d = Math.Abs(e.Offset(p)); if (d < bd) { bd = d; best = e; } }
        return best;
    }

    /// <summary>
    /// The real departures' first 100 nm (user, 12 Dec): the runway each took off from (its first point on the runway or
    /// climbing out along its centreline), then a point every nm along its way with the seconds since its take-off. At
    /// most 30 to any one destination and 800 per runway, newest first, so a busy hub stays a manageable size.
    /// </summary>
    public static List<AirportProfile.DepartureTrack> LearnDepartures100(LocalMap map, double elevFt, IReadOnlyList<RunwayEnd> ends,
        IReadOnlyList<(string to, IReadOnlyList<TrackPoint> pts)> deps)
    {
        var res = new List<AirportProfile.DepartureTrack>();
        if (ends.Count == 0) return res;
        var perTo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var perRwy = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (to, tr) in deps.OrderByDescending(d => d.pts[0].T))
        {
            if (tr.Count < 10) continue;
            RunwayEnd? r = null; var i0 = -1;
            for (var i = 0; i < Math.Min(tr.Count, 200) && r is null; i++)
            {
                var xy = map.ToXY(tr[i].Lat, tr[i].Lon);
                var a = tr[i].AltFt ?? elevFt;
                if (a > elevFt + 5000) break;
                r = Nearest(ends, xy, e => e.Along(xy) > e.LengthM * 0.2 && e.Along(xy) < e.LengthM + 15 * Nm
                    && Math.Abs(e.Offset(xy)) < 300 + 0.1 * Math.Max(0, e.Along(xy) - e.LengthM)
                    && Math.Abs(Geo2.Diff(tr[i].Track, e.Heading)) < 20
                    && a - elevFt < 1500 + 700 * (Math.Max(0, e.Along(xy) - e.LengthM) / Nm));
                if (r is not null) i0 = i;
            }
            if (r is null) continue;
            var key = r.Ident + "|" + to;
            if (perTo.GetValueOrDefault(key) >= 30 || perRwy.GetValueOrDefault(r.Ident) >= 800) continue;
            var t0 = tr[i0].T;
            var pts = new List<double[]>();
            var start = map.ToXY(tr[i0].Lat, tr[i0].Lon);
            var prev = start; var run = 0.0; var next = 0.0;
            for (var i = i0; i < tr.Count; i++)
            {
                var q = map.ToXY(tr[i].Lat, tr[i].Lon);
                run += (q - prev).Length; prev = q;
                if (run < next || tr[i].AltFt is not { } alt) continue;
                pts.Add(new[] { Math.Round(tr[i].Lat, 5), Math.Round(tr[i].Lon, 5), Math.Round(alt), Math.Round(tr[i].T - t0) });
                next = run + Nm;
            }
            if (pts.Count < 10) continue;
            var end = map.ToXY(pts[^1][0], pts[^1][1]);
            if (end.Length < 30 * Nm) continue;   // seen only a little way out
            res.Add(new AirportProfile.DepartureTrack { Runway = r.Ident, To = to, EndBearing = Math.Round(end.Bearing), Points = pts });
            perTo[key] = perTo.GetValueOrDefault(key) + 1;
            perRwy[r.Ident] = perRwy.GetValueOrDefault(r.Ident) + 1;
        }
        return res;
    }

    /// <summary>
    /// Real heights on the scale real aircraft fly below 18,000 ft — the local altimeter — not the pressure altitude their
    /// ADS-B reports (user, 10 Dec, BGR–ORD: real arrivals level at 4,000 ft on O'Hare's downwind read about 3,850, and
    /// the band smeared a few hundred feet as the pressure changed day to day; LAIA's arrivals correctly at 4,000 were
    /// scored "too high"). Each flight's final (1–5 nm before a runway's threshold, on its centreline, coming down) is
    /// where the true height is known: the glidepath (the field + 50 ft + 318 ft a mile). From the finals:
    /// – with GPS heights: this airport's offset from the GPS height to the local altimeter (the geoid here), the median
    ///   over every final — every GPS height then becomes a local-altimeter height;
    /// – without: each flight's own pressure-to-altimeter offset from its final; a flight with no final here (a departure)
    ///   takes the median of the finals within 3 hours of it.
    /// Above 18,000 ft (flight levels) heights stay pressure altitude, as LAIA's do. Points with no fix keep what they have.
    /// </summary>
    public static List<IReadOnlyList<TrackPoint>> ToLocalAltimeter(LocalMap map, double elevFt, IReadOnlyList<RunwayEnd> ends,
        List<IReadOnlyList<TrackPoint>> tracks, out string note)
    {
        note = "";
        if (ends.Count == 0 || tracks.Count == 0) return tracks;
        var geoid = new List<double>();
        var baroOff = new List<(double t, double off)>();
        var flightOff = new Dictionary<int, double>();
        for (var k = 0; k < tracks.Count; k++)
        {
            var tr = tracks[k];
            var gs = new List<double>(); var bs = new List<double>();
            for (var i = 1; i < tr.Count; i++)
            {
                var p = tr[i];
                if (p.AltFt is not { } baro || baro > elevFt + 2500 || tr[i - 1].AltFt is not { } prev || prev < baro) continue;
                var xy = map.ToXY(p.Lat, p.Lon);
                foreach (var e in ends)
                {
                    var along = -e.Along(xy) / Nm;
                    if (along is < 1 or > 5 || Math.Abs(e.Offset(xy)) > 0.3 * Nm || Math.Abs(Geo2.Diff(p.Track, e.Heading)) > 15) continue;
                    var gp = e.ElevationFt + 50 + 318 * along;
                    bs.Add(gp - baro);
                    if (p.GeomFt is { } g) gs.Add(g - gp);
                    break;
                }
            }
            if (bs.Count >= 3) { bs.Sort(); var off = bs[bs.Count / 2]; if (Math.Abs(off) < 1500) { flightOff[k] = off; baroOff.Add((tr[^1].T, off)); } }
            if (gs.Count >= 3) { gs.Sort(); geoid.Add(gs[gs.Count / 2]); }
        }
        double? n = null;
        if (geoid.Count >= 10) { geoid.Sort(); n = geoid[geoid.Count / 2]; }
        baroOff.Sort((a, b) => a.t.CompareTo(b.t));
        double? Near(double t)
        {
            var near = baroOff.Where(x => Math.Abs(x.t - t) < 3 * 3600).Select(x => x.off).OrderBy(x => x).ToList();
            return near.Count >= 3 ? near[near.Count / 2] : null;
        }
        int byGeom = 0, byOwn = 0, byNear = 0, none = 0;
        var res = new List<IReadOnlyList<TrackPoint>>(tracks.Count);
        for (var k = 0; k < tracks.Count; k++)
        {
            var tr = tracks[k];
            var own = flightOff.TryGetValue(k, out var o) ? o : (double?)null;
            var near = own is null ? Near(tr[tr.Count / 2].T) : null;
            var hasGeom = n is not null && tr.Count(p => p.GeomFt is not null) >= tr.Count / 2;
            if (hasGeom) byGeom++; else if (own is not null) byOwn++; else if (near is not null) byNear++; else none++;
            var outp = new List<TrackPoint>(tr.Count);
            foreach (var p in tr)
            {
                if (p.AltFt is not { } baro || baro >= 18000) { outp.Add(p); continue; }
                double alt = hasGeom && p.GeomFt is { } g ? g - n!.Value : own is { } ow ? baro + ow : near is { } nr ? baro + nr : baro;
                outp.Add(p with { AltFt = alt });
            }
            res.Add(outp);
        }
        note = $"heights on the local altimeter: {byGeom} flights by GPS height{(n is { } nn ? $" (here {nn:+0;-0} ft from GPS to altimeter, from {geoid.Count} finals)" : "")}, {byOwn} by their own final's altimeter offset, {byNear} by nearby finals' (within 3 h), {none} left as reported";
        return res;
    }

    public static AirportProfile Learn(string icao, LocalMap map, double elevFt, IReadOnlyList<RunwayEnd> ends, IEnumerable<IReadOnlyList<TrackPoint>> tracks,
        string source = "", string day = "", IReadOnlyList<(string to, IReadOnlyList<TrackPoint> pts)>? departures = null)
    {
        // The departures to 100 nm go through the same altimeter correction as the rest (they're in the same batch, so
        // the day's finals give their offsets), then are split off again.
        var depList = departures ?? Array.Empty<(string, IReadOnlyList<TrackPoint>)>();
        if (depList.Count > 0) tracks = tracks.Concat(depList.Select(d => d.pts)).ToList();
        var arr = new Dictionary<string, List<(double join, double icpt, double dw, double bas, bool left, double[] alt, double from)>>();
        var fromBin = new Dictionary<string, int[]>();
        var dep = new Dictionary<string, List<List<V2>>>();
        var firstTurn = new Dictionary<string, List<double>>();
        var samples = new List<AirportProfile.SampleTrack>();
        var sampleCount = new Dictionary<string, int>();
        var taxi = new List<AirportProfile.TaxiTrack>();
        tracks = ToLocalAltimeter(map, elevFt, ends, tracks.ToList(), out var altNote);
        var depFixed = new List<(string to, IReadOnlyList<TrackPoint> pts)>();
        if (depList.Count > 0)
        {
            var all = tracks.ToList();
            var n0 = all.Count - depList.Count;
            for (var k = 0; k < depList.Count; k++) depFixed.Add((depList[k].to, all[n0 + k]));
            tracks = all.Take(n0).ToList();
        }
        foreach (var tr in tracks)
        {
            if (tr.Count < 5) continue;
            var xy = tr.Select(p => map.ToXY(p.Lat, p.Lon)).ToList();
            // ---- landings
            for (var i = 1; i < tr.Count; i++)
            {
                var low = tr[i].AltFt is null || tr[i].AltFt < elevFt + 300;
                RunwayEnd? r = null;
                if (low)
                    r = Nearest(ends, xy[i], e => e.Along(xy[i]) > -1000 && e.Along(xy[i]) < e.LengthM * 0.8 && Math.Abs(e.Offset(xy[i])) < 120
                        && Math.Abs(Geo2.Diff(tr[i].Track, e.Heading)) < 25);
                // Where the receivers don't see an aircraft below a few hundred feet (KMCI, 15 Nov: 57 arrivals learned
                // against 336 departures, none at all to 19L/19R): the last of it, low on a final, descending, with
                // nothing after it but the ground or the end of the track, is a landing on that runway too.
                if (r is null && tr[i].AltFt is { } al && al < elevFt + 1500 && tr[i - 1].AltFt is { } ap && ap > al)
                {
                    r = Nearest(ends, xy[i], e => e.Along(xy[i]) > -5 * Nm && e.Along(xy[i]) < 0 && Math.Abs(e.Offset(xy[i])) < 150 + 0.06 * -e.Along(xy[i])
                        && Math.Abs(Geo2.Diff(tr[i].Track, e.Heading)) < 20);
                    if (r is not null)
                    {
                        // Not a go-around or a low pass: no climb back above 2,000 ft in the next 3 minutes.
                        for (var q = i + 1; q < tr.Count && tr[q].T - tr[i].T < 180; q++)
                            if (tr[q].AltFt is { } aq && aq > elevFt + 2000) { r = null; break; }
                        // And the low part of the final not seen later on: this is its last point on the way down.
                        if (r is not null && i + 1 < tr.Count && tr[i + 1].T - tr[i].T < 30 && tr[i + 1].AltFt is { } an && an < al && an > elevFt + 300) r = null;
                    }
                }
                // Where the receivers lose them well above the runway (KGPI, 16 Nov, in the mountains: 24 tracks in 3 days,
                // not one seen below 1,500 ft — "nothing usable", no real tracks on the map): the last of the track, up to
                // 15 nm out, below 5,000 ft above the field and no higher than a steep approach, coming down, lined up with
                // a runway's final (inside a 6° cone), with nothing more of it for two minutes — a landing on that runway.
                if (r is null && tr[i].AltFt is { } al2 && al2 < elevFt + 5000 && tr[i - 1].AltFt is { } ap2 && ap2 > al2
                    && (i + 1 == tr.Count || tr[i + 1].T - tr[i].T > 120))
                    r = Nearest(ends, xy[i], e => e.Along(xy[i]) > -15 * Nm && e.Along(xy[i]) < 0
                        && Math.Abs(e.Offset(xy[i])) < 300 + 0.1 * -e.Along(xy[i])
                        && Math.Abs(Geo2.Diff(tr[i].Track, e.Heading)) < 15
                        && al2 - elevFt < 1500 + 500 * (-e.Along(xy[i]) / Nm));
                if (r is null) continue;
                // It must have been flying, a minute before.
                var j0 = Back(tr, i, 60);
                if (j0 < 0 || tr[j0].AltFt is null || tr[j0].AltFt < elevFt + 800) continue;
                var a = Arrival(tr, xy, i, r, elevFt);
                if (a is not null)
                {
                    if (!arr.TryGetValue(r.Ident, out var l)) arr[r.Ident] = l = new();
                    l.Add(a.Value);
                    // From 25 minutes before the landing, or from the start of what was kept of the track (only the part near the
                    // airport is kept, usually less than 25 minutes: every such arrival was left out of the samples — KMCI,
                    // 15 Nov: 3 lines on the map; it also starved the real-vectors-off-the-STAR rule).
                    var from = StretchStart(tr, i, 1500);
                    Sample("arrival", r.Ident, tr, from, i);
                    var start = xy[from];
                    if (start.Length > 15 * Nm)
                    {
                        if (!fromBin.TryGetValue(r.Ident, out var fb)) fromBin[r.Ident] = fb = new int[12];
                        fb[(int)Math.Floor(Geo2.Norm(start.Bearing) / 30) % 12]++;
                    }
                }
                Taxi("arrival", r.Ident, tr, xy, i, +1);
                // Skip past this landing (taxi, park).
                while (i < tr.Count && (tr[i].AltFt is null || tr[i].AltFt < elevFt + 2000)) i++;
            }
            // ---- take-offs
            for (var i = 0; i < tr.Count; i++)
            {
                RunwayEnd? r = null;
                if (i >= 1 && !(tr[i - 1].AltFt is not null && tr[i - 1].AltFt > elevFt + 200) && tr[i].AltFt is { } a1 && a1 <= elevFt + 1200)
                    r = Nearest(ends, xy[i], e => e.Along(xy[i]) > e.LengthM * 0.2 && e.Along(xy[i]) < e.LengthM + 3 * Nm && Math.Abs(e.Offset(xy[i])) < 300
                        && Math.Abs(Geo2.Diff(tr[i].Track, e.Heading)) < 20);
                // First seen already climbing out (KGPI: the receivers pick departures up only well above the runway):
                // the start of the track, up to 15 nm past the runway's end, below 5,000 ft above the field and no higher
                // than a steep climb, going up, on the runway's extended centreline (inside a 6° cone), heading out.
                if (r is null && (i == 0 || tr[i].T - tr[i - 1].T > 120) && tr[i].AltFt is { } a2 && a2 < elevFt + 5000
                    && i + 1 < tr.Count && tr[i + 1].AltFt is { } an2 && an2 > a2)
                    r = Nearest(ends, xy[i], e => e.Along(xy[i]) > e.LengthM * 0.5 && e.Along(xy[i]) < e.LengthM + 15 * Nm
                        && Math.Abs(e.Offset(xy[i])) < 300 + 0.1 * Math.Max(0, e.Along(xy[i]) - e.LengthM)
                        && Math.Abs(Geo2.Diff(tr[i].Track, e.Heading)) < 15
                        && a2 - elevFt < 1500 + 700 * (Math.Max(0, e.Along(xy[i]) - e.LengthM) / Nm));
                if (r is null) continue;
                Taxi("departure", r.Ident, tr, xy, i, -1);
                var path = new List<V2> { r.Threshold + r.Dir * r.LengthM };
                var k = i;
                double flown = 0;
                for (; k < tr.Count && tr[k].T - tr[i].T < 900; k++)
                {
                    if (k > i && tr[k].T - tr[k - 1].T > 300) break;   // a gap: another visit, not this climb-out
                    flown += (xy[k] - path[^1]).Length;
                    path.Add(xy[k]);
                    if (xy[k].Length > 30 * Nm) break;
                }
                if (path.Count >= 6 && path[^1].Length > 12 * Nm)
                {
                    if (!dep.TryGetValue(r.Ident, out var l)) dep[r.Ident] = l = new();
                    l.Add(path);
                    // Where it first turned more than 15° off the runway heading.
                    var turn = double.NaN; double s = 0;
                    for (var q = 1; q < path.Count; q++)
                    {
                        s += (path[q] - path[q - 1]).Length;
                        if (Math.Abs(Geo2.Diff((path[q] - path[q - 1]).Bearing, r.Heading)) > 15 && (path[q] - path[q - 1]).Length > 50) { turn = s / Nm; break; }
                    }
                    if (!double.IsNaN(turn)) { if (!firstTurn.TryGetValue(r.Ident, out var ft)) firstTurn[r.Ident] = ft = new(); ft.Add(turn); }
                    Sample("departure", r.Ident, tr, i, k);
                }
                i = k;
            }
        }

        var prof = new AirportProfile { Icao = icao, Source = source, Day = day, LearnedUtc = DateTime.UtcNow, Samples = samples, Taxi = taxi, Version = AirportProfile.CurrentVersion };
        prof.AltitudeNote = altNote;
        prof.Departures100 = LearnDepartures100(map, elevFt, ends, depFixed);
        foreach (var (rw, l) in arr)
        {
            if (l.Count < 3) continue;
            var joins = l.Select(x => x.join).Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList();
            if (joins.Count < 3) continue;
            var vec = l.Where(x => !double.IsNaN(x.dw)).ToList();
            prof.Arrivals[rw] = new AirportProfile.RunwayArrivals
            {
                Count = l.Count,
                Vectored = vec.Count,
                JoinP25 = Pct(joins, 0.25), JoinP50 = Pct(joins, 0.5), JoinP75 = Pct(joins, 0.75),
                InterceptDeg = Median(l.Select(x => x.icpt).Where(x => !double.IsNaN(x))),
                DownwindNm = Median(vec.Select(x => x.dw)),
                BaseNm = Median(vec.Select(x => x.bas).Where(x => !double.IsNaN(x))),
                LeftDownwinds = vec.Count(x => x.left), RightDownwinds = vec.Count(x => !x.left),
                AltAt = Enumerable.Range(0, 3).Select(k => Median(l.Select(x => x.alt[k]).Where(v => !double.IsNaN(v)))).ToArray(),
                FromBearing = fromBin.TryGetValue(rw, out var fbin) ? fbin : new int[12],
                Flows = l.Where(x => !double.IsNaN(x.from)).GroupBy(x => AirportProfile.Sector(x.from))
                    .Where(g => g.Count() >= 8).OrderBy(g => g.Key)
                    .Select(g =>
                    {
                        var gl = g.ToList();
                        var gj = gl.Select(x => x.join).Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList();
                        var gv = gl.Where(x => !double.IsNaN(x.dw)).ToList();
                        var gb = gv.Select(x => x.bas).Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList();
                        return new AirportProfile.ArrivalFlow
                        {
                            SectorDeg = g.Key, Count = gl.Count, Vectored = gv.Count,
                            JoinP25 = Pct(gj, 0.25), JoinP50 = Pct(gj, 0.5), JoinP75 = Pct(gj, 0.75),
                            InterceptDeg = Median(gl.Select(x => x.icpt)),
                            DownwindNm = gv.Count >= 5 ? Median(gv.Select(x => x.dw)) : double.NaN,
                            BaseNm = gb.Count >= 5 ? Pct(gb, 0.5) : double.NaN,
                            BaseP90 = gb.Count >= 5 ? Pct(gb, 0.9) : double.NaN,
                        };
                    }).ToList(),
            };
        }
        foreach (var (rw, paths) in dep)
        {
            var d = new AirportProfile.RunwayDepartures { Count = paths.Count, FirstTurnNm = firstTurn.TryGetValue(rw, out var ft) ? Median(ft) : double.NaN };
            // Resample each path every nm of path, group by the direction it's heading at ~20 nm.
            var res = paths.Select(p => Resample(p, 25)).Where(p => p.Count >= 10).ToList();
            foreach (var g in res.GroupBy(p => ((int)Math.Round(Geo2.Norm(p[^1].Bearing) / 30) % 12) * 30))
            {
                var list = g.ToList();
                if (list.Count < 3) continue;
                var n = list.Min(p => p.Count);
                var pts = new List<double[]>();
                for (var q = 0; q < n; q++)
                {
                    var mx = Median(list.Select(p => p[q].X)); var my = Median(list.Select(p => p[q].Y));
                    var (la, lo) = map.ToLatLon(new V2(mx, my));
                    pts.Add(new[] { Math.Round(la, 5), Math.Round(lo, 5) });
                }
                d.Paths.Add(new AirportProfile.DeparturePath { Bearing = g.Key, Count = list.Count, Points = pts });
            }
            prof.Departures[rw] = d;
        }
        return prof;

        // The ground part next to a landing (after it, dir +1) or a take-off (before it, dir -1): positions on the ground
        // within 6 km of the airport and off the runways, in time order.
        void Taxi(string kind, string rw, IReadOnlyList<TrackPoint> tr, List<V2> xy, int at, int dir)
        {
            if (taxi.Count >= 8000) return;
            var pts = new List<double[]>();
            var started = false;
            V2? last = null;
            for (var q = at; q >= 0 && q < tr.Count; q += dir)
            {
                if (Math.Abs(tr[q].T - tr[at].T) > 3600) break;
                if (q != at && Math.Abs(tr[q].T - tr[q - dir].T) > 300) break;   // a long gap: parked, or out of coverage
                var ground = tr[q].AltFt is null || tr[q].AltFt < elevFt + 50;
                if (!ground) { if (started) break; continue; }                 // still flying (or flying again)
                if (xy[q].Length > 6000) break;
                if (ends.Any(e => e.Contains(xy[q], 10))) continue;            // on a runway: the roll, or crossing one
                started = true;
                if (last is { } l && (xy[q] - l).Length < 5) continue;        // standing still: no direction to learn
                last = xy[q];
                pts.Add(new[] { Math.Round(tr[q].Lat, 6), Math.Round(tr[q].Lon, 6), Math.Round(tr[q].Track) });
            }
            if (pts.Count < 3) return;
            if (dir < 0) pts.Reverse();
            taxi.Add(new AirportProfile.TaxiTrack { Kind = kind, Runway = rw, Points = pts, T = tr[at].T });
        }

        void Sample(string kind, string rw, IReadOnlyList<TrackPoint> tr, int from, int to)
        {
            var key = kind + rw;
            var c = sampleCount.GetValueOrDefault(key);
            if (c >= 500 || from < 0) return;   // up to 500 of each kind per runway: every real track (3 days) for the map and the vectors (user, 15 Nov: "all arrival and departure tracks lower than FL200 should be shown")
            sampleCount[key] = c + 1;
            var pts = new List<double[]>();
            double lastT = double.MinValue;
            for (var q = Math.Max(0, from); q <= Math.Min(to, tr.Count - 1); q++)
            {
                if (tr[q].T - lastT < 15 && q != to) continue;
                lastT = tr[q].T;
                // Fourth: seconds to the landing (arrivals) or since the take-off (departures) — real timing and speeds.
                var secs = kind == "arrival" ? tr[Math.Min(to, tr.Count - 1)].T - tr[q].T : tr[q].T - tr[Math.Max(0, from)].T;
                pts.Add(new[] { Math.Round(tr[q].Lat, 5), Math.Round(tr[q].Lon, 5), Math.Round(tr[q].AltFt ?? elevFt), Math.Round(secs) });
            }
            // The callsign from the trace itself, near the landing or take-off (the point there, else the nearest with one).
            var atI = kind == "arrival" ? Math.Min(to, tr.Count - 1) : Math.Max(0, from);
            string? cs = null;
            for (var k = 0; k < 400 && cs is null; k++)
                cs = (atI - k >= 0 ? tr[atI - k].Cs : null) ?? (atI + k < tr.Count ? tr[atI + k].Cs : null);
            samples.Add(new AirportProfile.SampleTrack { Kind = kind, Runway = rw, Points = pts, Cs = cs,
                T = kind == "arrival" ? tr[Math.Min(to, tr.Count - 1)].T : tr[Math.Max(0, from)].T });
        }
    }

    /// <summary>
    /// Where the continuous stretch ending at i begins, going back at most this many seconds: never across a gap of more
    /// than 5 minutes (user, 14 Dec: the real-tracks map at KIAH full of long straight lines — 1,118 of 5,139 learned
    /// arrivals carried points from the same aircraft's visit 13–14 hours earlier, joined to its arrival by a straight
    /// line, because a track shorter than 25 minutes was taken "from its start").
    /// </summary>
    private static int StretchStart(IReadOnlyList<TrackPoint> tr, int i, double sec)
    {
        var j = i;
        while (j > 0 && tr[j].T - tr[j - 1].T <= 300 && tr[i].T - tr[j - 1].T <= sec) j--;
        return j;
    }

    /// <summary>The index about this many seconds before i (-1 if the track starts later).</summary>
    private static int Back(IReadOnlyList<TrackPoint> tr, int i, double sec)
    {
        for (var j = i; j >= 0; j--) if (tr[i].T - tr[j].T >= sec) return j;
        return -1;
    }

    private static (double join, double icpt, double dw, double bas, bool left, double[] alt, double from)? Arrival(IReadOnlyList<TrackPoint> tr, List<V2> xy, int land, RunwayEnd r, double elevFt)
    {
        var start = StretchStart(tr, land, 1800);
        // Where it came from: the bearing from the threshold to where it was 40 nm out (or first seen, if closer), from
        // the extended final (+ left of it as the pilot sees it). NaN if first seen within 15 nm.
        var from = double.NaN;
        {
            var e = start;
            while (e < land && (xy[e] - r.Threshold).Length > 40 * Nm) e++;
            if ((xy[e] - r.Threshold).Length > 15 * Nm) from = AirportProfile.FromDeg(r, xy[e]);
        }
        // Established on the final: going back from the landing, the first point that is no longer within 0.35 nm of
        // the extended centreline and within 8° of the runway heading.
        var k = land;
        while (k > start && Math.Abs(r.Offset(xy[k - 1])) < 0.35 * Nm && r.Along(xy[k - 1]) < 0 + 200 && Math.Abs(Geo2.Diff(tr[k - 1].Track, r.Heading)) < 8) k--;
        var join = -r.Along(xy[k]) / Nm;
        if (join < 1 || join > 40) return null;
        // The intercept: the track 1–2.5 nm (along the path) before joining.
        var icpt = double.NaN;
        {
            double s = 0;
            for (var q = k - 1; q > start; q--)
            {
                s += (xy[q + 1] - xy[q]).Length;
                if (s > 1 * Nm) { var dd = Math.Abs(Geo2.Diff(tr[q].Track, r.Heading)); if (dd < 90) icpt = dd; }
                if (s > 2.5 * Nm) break;
            }
        }
        // A downwind: flying the other way (within 30° of the reciprocal), off to one side, within 25 nm.
        var dws = new List<(double off, double along)>();
        for (var q = start; q < k; q++)
        {
            if (Math.Abs(Geo2.Diff(tr[q].Track, r.Heading + 180)) > 30) continue;
            var off = r.Offset(xy[q]); var al = r.Along(xy[q]);
            if (Math.Abs(off) < 1.5 * Nm || Math.Abs(off) > 15 * Nm || al < -25 * Nm || al > 15 * Nm) continue;
            dws.Add((off, al));
        }
        double dw = double.NaN, bas = double.NaN; var left = false;
        if (dws.Count >= 3)
        {
            dw = Median(dws.Select(x => Math.Abs(x.off))) / Nm;
            bas = -dws.Min(x => x.along) / Nm;   // the furthest out it flew on the downwind: where it turned base
            left = Median(dws.Select(x => x.off)) > 0;
        }
        // Altitudes at about 10, 20 and 30 nm from the airport.
        var alt = new double[3];
        for (var m = 0; m < 3; m++)
        {
            var want = (m + 1) * 10 * Nm;
            var best = double.NaN; var bd = double.MaxValue;
            for (var q = start; q < land; q++)
            {
                if (tr[q].AltFt is not { } a) continue;
                var dd = Math.Abs(xy[q].Length - want);
                if (dd < bd && dd < 1.5 * Nm) { bd = dd; best = a; }
            }
            alt[m] = best;
        }
        return (join, icpt, dw, bas, left, alt, from);
    }

    private static List<V2> Resample(List<V2> p, int nmMax)
    {
        var res = new List<V2> { p[0] };
        double carried = 0;
        for (var i = 1; i < p.Count && res.Count <= nmMax; i++)
        {
            var a = p[i - 1]; var b = p[i]; var len = (b - a).Length;
            if (len < 1e-6) continue;
            var pos = Nm - carried;
            while (pos <= len && res.Count <= nmMax) { res.Add(a + (b - a) * (pos / len)); pos += Nm; }
            carried = len - (pos - Nm);
        }
        return res;
    }

    private static double Median(IEnumerable<double> xs) { var l = xs.Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList(); return l.Count == 0 ? double.NaN : Pct(l, 0.5); }

    private static double Pct(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return double.NaN;
        var x = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(x); var hi = Math.Min(sorted.Count - 1, lo + 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (x - lo);
    }
}

/// <summary>adsb.lol / readsb trace files, and how profiles are saved.</summary>
public static class AdsbTrace
{
    /// <summary>A jet airliner type code (A220–A380, 717–787, MD-80/90/11, the E-jets and CRJs).</summary>
    public static bool IsAirlinerJet(string? type)
    {
        var t = (type ?? "").Trim().ToUpperInvariant();
        if (t.Length < 3) return false;
        return t.StartsWith("A3") || t.StartsWith("A2") || t.StartsWith("A19") || t.StartsWith("A20") || t.StartsWith("A21")
            || t.StartsWith("B37") || t.StartsWith("B38") || t.StartsWith("B39") || t.StartsWith("B3X") || t.StartsWith("B73") || t.StartsWith("B71")
            || t.StartsWith("B74") || t.StartsWith("B75") || t.StartsWith("B76") || t.StartsWith("B77") || t.StartsWith("B78")
            || t.StartsWith("MD8") || t.StartsWith("MD9") || t == "MD11" || t.StartsWith("BCS") || t.StartsWith("CRJ")
            || t.StartsWith("E17") || t.StartsWith("E19") || t.StartsWith("E29") || t.StartsWith("E75") || t is "E135" or "E145" or "E140" or "E35L";
    }

    /// <summary>An airline callsign: three letters, then a number (DAL1234, JBU22A), not a registration (N123AB).</summary>
    public static bool IsAirlineCallsign(string cs) =>
        cs.Length >= 4 && char.IsLetter(cs[0]) && char.IsLetter(cs[1]) && char.IsLetter(cs[2]) && char.IsDigit(cs[3]);

    public static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    /// <summary>
    /// A readsb trace file: {"icao":…, "timestamp": t0, "trace": [[dt, lat, lon, alt|"ground", gs, track, flags, vrate, …], …]}.
    /// </summary>
    public static List<TrackPoint>? Parse(byte[] json) => Parse(json, passengerJetsOnly: false);

    /// <summary>
    /// As above; with passengerJetsOnly, only airline passenger jets are kept (user, 13 Nov: "only include air passenger
    /// jets"): the trace's type code must be a jet airliner, and its callsign (when it has one) an airline's — three
    /// letters and a number — that isn't a cargo airline. Light aircraft, business jets, turboprops, helicopters and
    /// freighters are skipped before their points are read.
    /// </summary>
    public static List<TrackPoint>? Parse(byte[] json, bool passengerJetsOnly)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (passengerJetsOnly)
        {
            var type = root.TryGetProperty("t", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : null;
            if (!IsAirlinerJet(type)) return null;
        }
        if (!root.TryGetProperty("trace", out var trace) || trace.ValueKind != JsonValueKind.Array) return null;
        if (passengerJetsOnly)
        {
            foreach (var p in trace.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 9 || p[8].ValueKind != JsonValueKind.Object) continue;
                if (!p[8].TryGetProperty("flight", out var fl) || fl.ValueKind != JsonValueKind.String) continue;
                var cs = (fl.GetString() ?? "").Trim().ToUpperInvariant();
                if (cs.Length == 0) continue;
                if (!IsAirlineCallsign(cs) || TrafficWorld.IsCargo(cs[..3])) return null;
                break;
            }
        }
        var t0 = root.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetDouble() : 0;
        var res = new List<TrackPoint>(trace.GetArrayLength());
        double lastTrack = 0;
        string? flightCs = null;
        foreach (var p in trace.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 6) continue;
            // The callsign as it's broadcast (readsb trace: index 8's "flight"), carried on until it changes.
            if (p.GetArrayLength() > 8 && p[8].ValueKind == JsonValueKind.Object && p[8].TryGetProperty("flight", out var fcs) && fcs.ValueKind == JsonValueKind.String
                && (fcs.GetString() ?? "").Trim().ToUpperInvariant() is { Length: >= 4 } fc) flightCs = fc;
            var dt = p[0].GetDouble(); var lat = p[1].GetDouble(); var lon = p[2].GetDouble();
            double? alt = p[3].ValueKind == JsonValueKind.Number ? p[3].GetDouble() : p[3].ValueKind == JsonValueKind.String ? null : null;
            if (p[3].ValueKind == JsonValueKind.Null) continue;   // no altitude: unusable
            var trk = p[5].ValueKind == JsonValueKind.Number ? p[5].GetDouble() : lastTrack;
            lastTrack = trk;
            // The GPS height (readsb trace index 10, feet above the WGS84 ellipsoid), where it's reported (user, 10 Dec:
            // the pressure altitude alone put real traffic level at 4,000 ft on O'Hare's downwind at about 3,850).
            double? geom = p.GetArrayLength() > 10 && p[10].ValueKind == JsonValueKind.Number ? p[10].GetDouble() : null;
            res.Add(new TrackPoint(t0 + dt, lat, lon, alt, trk, geom, flightCs));
        }
        return res;
    }

}
