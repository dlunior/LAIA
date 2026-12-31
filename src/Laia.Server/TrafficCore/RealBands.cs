using System.IO.Compression;
using System.Text.Json;

namespace Laia.Server.TrafficCore;

/// <summary>
/// The real bands (user, 29 Dec — the hard rule: "LAIA is forbidden to make tracks outside the ADS-B cones of real traffic
/// laterally or vertically, it may not go slower than or faster than ADS-B data by 15 knots. Only when ADS-B data is not
/// available then it can fall back on the rules we've worked on"). For every runway end, arrivals and departures apart,
/// from the real tracks out to 200 nm: at each spot, for each direction of flight (30° buckets), how many different real
/// aircraft flew there, and the lowest, median and highest altitude and the slowest, median and fastest ground speed they
/// flew there.
/// <list type="bullet">
/// <item>A spot is in the band when at least <see cref="MinAircraft"/> different real aircraft flew through it going the same
/// way (30° directions, the neighbouring one counted too); spots grow with the distance from the runway, as real traffic
/// spreads out: 0.5 nm squares within 10 nm, 1 nm to 30 nm, 2 nm to 80 nm, 4 nm out to 200 nm.</item>
/// <item>Lowest and highest (slowest and fastest): the most extreme 2% at each end left out (at most 5 aircraft; none where
/// fewer than 50 passed), so one bad ADS-B point never widens a band.</item>
/// <item>LAIA may fly anywhere inside, between the lowest and highest, and within <see cref="SpeedMarginKt"/> of the real
/// slowest and fastest ("if the fastest and slowest speed over a certain waypoint is 250–290 kt, then it can do
/// 235–305"). Normally it flies the median.</item>
/// <item>A runway (and kind) with fewer than <see cref="MinTracks"/> real tracks has no band: LAIA's own rules there, logged.</item>
/// </list>
/// Ground speed as recorded (user, 29 Dec: the band of real speeds is purposely ground speed). Published altitude and speed
/// restrictions on a STAR, SID or approach come first; the band is used inside them.
/// Step 1 of the air core (agreed 29 Dec): measuring only — the bands are built and every LAIA aircraft in the flight tests is
/// checked against them; nothing flies by them yet.
/// </summary>
public sealed class RealBands
{
    public const int MinAircraft = 5;
    public const int MinTracks = 30;
    public const double SpeedMarginKt = 15;
    public const double MaxNm = 200;
    private const int Buckets = 12;

    public string Icao { get; set; } = "";
    public string Signature { get; set; } = "";
    public int Days { get; set; }
    /// <summary>Hours of past winds aloft known for the real days (0: the speed limits are from all days).</summary>
    public int WindHours { get; set; }
    /// <summary>Real tracks per runway end and kind ("22L A", "04R D"), including those too few to make a band.</summary>
    public Dictionary<string, int> Tracks { get; set; } = new();
    /// <summary>Real flights against bands built without them, per runway end and kind (see <see cref="Calibrate"/>).</summary>
    public Dictionary<string, string> Calibration { get; set; } = new();
    /// <summary>The bands, per runway end and kind (only those with at least <see cref="MinTracks"/> real tracks).</summary>
    public Dictionary<string, Band> Bands { get; set; } = new();

    /// <summary>One runway end's band for one kind: the spots, each [x, y, bucket, aircraft, altLo, altMed, altHi, gsLo, gsMed, gsHi]
    /// (x, y in the airport's frame, nm ×10 of the spot's centre), its size ring (0.5, 1, 2, 4 nm), the real aircraft's mean
        /// direction there and their median flying nm to go (×10), then the speeds by wind [step, aircraft, slowest, fastest]….</summary>
    public sealed class Band
    {
        public int Tracks { get; set; }
        public List<int[]> Spots { get; set; } = new();
        /// <summary>Real flights themselves (30 Dec, user: no old rules where there's ADS-B data): up to 120 typical ones from every
        /// direction, each [x, y, height, ground speed]… (nm × 100 in the airport's frame) — flown when no way through the
        /// spots is found, so there's always a real one.</summary>
        public List<int[]> Flown { get; set; } = new();
        /// <summary>The route library (agreed with the user, 31 Dec): real arrivals' own ways in, every kind of way controllers use here with
        /// how many flew it. LAIA's arrivals fly these.</summary>
        public List<RouteFlight> Library { get; set; } = new();
        /// <summary>How much of the gap real pairs here lose between the second rolling onto the final and the first landing: enough
        /// for three in four (nm; NaN-free: 1.7, the figure for 32 airports, when too few pairs).</summary>
        public double CompressionNm { get; set; } = 1.7;
        /// <summary>Seconds between real landings here in busy times: the middle one of the pairs under 3 minutes apart (110 when too few).</summary>
        public double GapSec { get; set; } = 110;
        private List<LibTrack>? _lib;
        /// <summary>The library's flights unpacked, with the flying miles to go at each point.</summary>
        internal List<LibTrack> Lib()
        {
            if (_lib is { } have) return have;
            var l = new List<LibTrack>(Library.Count);
            foreach (var f in Library)
            {
                var p = Unpack(f.P);
                if (p.Count < 6) continue;
                var go = new double[p.Count];
                for (var i = p.Count - 2; i >= 0; i--) go[i] = go[i + 1] + (p[i + 1].p - p[i].p).Length / Geo2.MPerNm;
                l.Add(new LibTrack(p, go, Math.Max(0.1, f.N)));
            }
            return _lib = l;
        }
        /// <summary>Real go-arounds to this runway: from their lowest point on the final, round and back to the landing.</summary>
        public List<int[]> GoArounds { get; set; } = new();
        private Dictionary<(int, int, int, int), int[]>? _idx;

        internal Dictionary<(int, int, int, int), int[]> Index()
        {
            if (_idx is not null) return _idx;
            var d = new Dictionary<(int, int, int, int), int[]>();
            foreach (var s in Spots)
            {
                if (s.Length < 13) continue;
                var cs = RingNm(s[10]);
                d[(s[10], Fl(s[0] / 10.0 * Geo2.MPerNm, cs), Fl(s[1] / 10.0 * Geo2.MPerNm, cs), s[2])] = s;
            }
            return _idx = d;
        }
    }

    /// <summary>What the band says at a point going a direction: the real aircraft there (0 = outside), and the limits.</summary>
    public readonly record struct At(int Aircraft, double AltLo, double AltMed, double AltHi, double GsLo, double GsMed, double GsHi, int WindAircraft = 0, double Hdg = double.NaN, double AlongNm = double.NaN, V2 Centre = default)
    {
        /// <summary>The speed limits came from real flights with about today's wind there (that many of them); 0: all days.</summary>
        public bool FromSimilarWind => WindAircraft >= MinAircraft;
        public bool Inside => Aircraft >= MinAircraft;
        public double GsMin => GsLo - SpeedMarginKt;
        public double GsMax => GsHi + SpeedMarginKt;
    }

    /// <summary>
    /// The spot size (nm) at a distance from the airport, about as wide as "near" is there (real traffic spreads out with
    /// distance): 0.5 nm within 10 nm, 1 nm to 30 nm, 2 nm to 80 nm, 4 nm beyond.
    /// </summary>
    private static double CellNm(double fromNm) => fromNm < 10 ? 0.5 : fromNm < 30 ? 1 : fromNm < 80 ? 2 : 4;
    private static int Ring(double cellNm) => cellNm < 0.75 ? 0 : cellNm < 1.5 ? 1 : cellNm < 3 ? 2 : 3;
    private static double RingNm(int ring) => ring switch { 0 => 0.5, 1 => 1, 2 => 2, _ => 4 };
    private static int Fl(double m, double cellNm) => (int)Math.Floor(m / (cellNm * Geo2.MPerNm));
    private static int Bucket(double deg) => (int)Math.Floor(Geo2.Norm(deg) / 30) % Buckets;

    public Band? For(string rwy, bool arrival) => Bands.GetValueOrDefault($"{rwy} {(arrival ? 'A' : 'D')}");

    /// <summary>
    /// The band at a point (the airport's frame) going a direction: the point's own spot (its direction, else the
    /// neighbouring 30° direction within 45°), else the nearest spot in the band among the eight around it. Default (0
    /// aircraft) when outside the band.
    /// </summary>
    public static At Look(Band b, V2 p, double dirDeg, double windKt = double.NaN)
    {
        var idx = b.Index();
        var cs = CellNm(p.Length / Geo2.MPerNm); var ring = Ring(cs);
        int cx = Fl(p.X, cs), cy = Fl(p.Y, cs);
        int[]? best = null; var bestD = double.MaxValue;
        var bk0 = Bucket(dirDeg);
        foreach (var bk in new[] { bk0, (bk0 + 1) % Buckets, (bk0 + Buckets - 1) % Buckets })
        {
            if (Math.Abs(Geo2.Diff(bk * 30 + 15, dirDeg)) > 45) continue;
            for (var x = cx - 1; x <= cx + 1; x++)
                for (var y = cy - 1; y <= cy + 1; y++)
                {
                    if (!idx.TryGetValue((ring, x, y, bk), out var s) || s[3] < MinAircraft) continue;
                    var c = new V2((x + 0.5) * cs * Geo2.MPerNm, (y + 0.5) * cs * Geo2.MPerNm);
                    // Its own spot first, then its own direction; a neighbouring spot only within one spot's width.
                    var d = (x == cx && y == cy ? 0 : (c - p).Length) + (bk == bk0 ? 0 : 0.01);
                    if (x != cx || y != cy) { if ((c - p).Length > cs * Geo2.MPerNm) continue; }
                    if (d < bestD) { bestD = d; best = s; }
                }
        }
        static double N(int v) => v == int.MinValue ? double.NaN : v;
        if (best is null) return default;
        // Up high the jet stream swings real ground speeds by 100 kt and more (user, 29 Dec: "Real days with similar wind"):
        // the speed limits from the real flights that had about today's wind along their track there (its 20-kt step, else
        // with the steps either side), when 5 or more did; else from all days.
        double gsLo = N(best[7]), gsMed = N(best[8]), gsHi = N(best[9]); var wn = 0;
        if (!double.IsNaN(windKt) && best.Length > 11)
        {
            var want = WindBin(windKt);
            for (var spread = 0; spread <= 1 && wn < MinAircraft; spread++)
            {
                int n = 0; var lo = double.MaxValue; var hi = double.MinValue;
                for (var q = 13; q + 3 < best.Length; q += 4)
                {
                    if (Math.Abs(best[q] - want) > spread) continue;
                    n += best[q + 1]; lo = Math.Min(lo, best[q + 2]); hi = Math.Max(hi, best[q + 3]);
                }
                if (n >= MinAircraft) { wn = n; gsLo = lo; gsHi = hi; gsMed = (lo + hi) / 2; }
            }
        }
        var centre = new V2(best[0] / 10.0 * Geo2.MPerNm, best[1] / 10.0 * Geo2.MPerNm);
        return new At(best[3], N(best[4]), N(best[5]), N(best[6]), gsLo, gsMed, gsHi, wn, best.Length > 12 ? best[11] : double.NaN, best.Length > 12 ? best[12] / 10.0 : double.NaN, centre);
    }

    /// <summary>The 20-kt step a wind along the track (kt, + tailwind) falls in: −120 to +200 kt, 0–15.</summary>
    public static int WindBin(double kt) => Math.Clamp((int)Math.Floor((kt + 120) / 20), 0, 15);

    // ------------------------------------------------------------------ building

    private sealed class Sample { public int Track; public float Alt, Gs, Wc = float.NaN, Dir, Along; public double D; }

    /// <summary>
    /// Builds an airport's bands from the Learning PC's stored real tracks: dataset-long/ICAO (each arrival's last 200 nm and
    /// departure's first 200 nm, every height) when there are any, else dataset/ICAO (the arrivals within 45 nm). Cached in
    /// cacheDir by the files' count and size.
    /// </summary>
    public static RealBands? ForAirport(string icao, AirportModel apt, string learningDir, string? cacheDir, PastWinds? winds = null)
    {
        var longDir = Path.Combine(learningDir, "dataset-long", icao);
        var nearDir = Path.Combine(learningDir, "dataset", icao);
        var useLong = Directory.Exists(longDir) && Directory.GetFiles(longDir, "*.json.gz").Length > 0;
        var dir = useLong ? longDir : nearDir;
        if (!Directory.Exists(dir)) return null;
        var files = Directory.GetFiles(dir, "*.json.gz");
        var sig = $"b14:{(useLong ? "long" : "near")}:{files.Length}:{files.Sum(f => new FileInfo(f).Length)}:w{(winds is null ? 0 : 1)}";
        var cache = cacheDir is null ? null : Path.Combine(cacheDir, icao + ".json.gz");
        var kept = new Dictionary<string, List<RouteFlight>>();
        if (cache is not null && File.Exists(cache))
            try
            {
                using var fs = File.OpenRead(cache); using var gz = new GZipStream(fs, CompressionMode.Decompress);
                var c = JsonSerializer.Deserialize<RealBands>(gz);
                if (c?.Signature == sig) return c;
                // The route library is kept when the bands are made again (user, 31 Dec: it "will get bigger over time"): the Collector
                // drops its raw days after 90.
                if (c is not null) foreach (var (k, b0) in c.Bands) if (b0.Library.Count > 0) kept[k] = b0.Library;
            }
            catch { }
        var tracks = new Dictionary<string, List<List<(double t, V2 p, double alt)>>>();
        var dayOf = new Dictionary<List<(double t, V2 p, double alt)>, int>(ReferenceEqualityComparer.Instance);
        var days = 0;
        foreach (var f in files.OrderBy(x => x, StringComparer.Ordinal))
        {
            try
            {
                var bytes = Gunzip(File.ReadAllBytes(f));
                if (useLong)
                {
                    foreach (var (kind, _, _, pts) in TrackStore.ReadLong(bytes))
                    {
                        if (kind is not ("A" or "D")) continue;
                        // Heights as LAIA flies them (29 Dec: the real check had 8–18% of real arrivals "below" their own band at ATL
                        // and BOS — pressure altitude moves with each day's pressure; GPS heights, tried next, mix ellipsoid heights
                        // from some aircraft with pressure altitude from those that send none): below 18,000 ft each pressure altitude
                        // corrected by that hour's sea-level pressure, flight levels above as they are.
                        var xy = pts.Where(q => q.AltFt is { } a && a > -1000)
                            .Select(q => (q.T, apt.Map.ToXY(q.Lat, q.Lon), winds is null ? q.AltFt!.Value : winds.TrueAlt(q.T, q.AltFt!.Value))).ToList();
                        if (xy.Count < 8) continue;
                        var arr = kind == "A";
                        var end = arr ? ArrivalRunway(apt, xy) : DepartureRunway(apt, xy);
                        if (end is null) continue;
                        // A departure only on its way out (29 Dec flight test, KSJC: departures that turned back over the field at
                        // 10,000–17,000 ft made the spots 2 nm out going 337° "real departures at 13,800 ft", and LAIA's departures
                        // there were held to climb for it): its track ends once it's 3 nm nearer the field than it has been.
                        if (!arr)
                        {
                            double maxR = 0; var cut = xy.Count;
                            for (var i = 0; i < xy.Count; i++)
                            {
                                var r = xy[i].Item2.Length;
                                if (r > maxR) maxR = r;
                                else if (r < maxR - 3 * Geo2.MPerNm) { cut = i; break; }
                            }
                            if (cut < 8) continue;
                            if (cut < xy.Count) xy = xy.Take(cut).ToList();
                        }
                        Add(tracks, $"{end.Ident} {(arr ? 'A' : 'D')}", xy); dayOf[xy] = days;
                    }
                }
                else
                {
                    using var doc = JsonDocument.Parse(bytes);
                    if (!doc.RootElement.TryGetProperty("Arrivals", out var arrs)) continue;
                    foreach (var a in arrs.EnumerateArray())
                    {
                        var rwy = a.TryGetProperty("Rwy", out var rr) ? rr.GetString() ?? "" : "";
                        if (apt.Ends.All(e => e.Ident != rwy) || !a.TryGetProperty("Pts", out var ps)) continue;
                        var xy = new List<(double, V2, double)>();
                        foreach (var q in ps.EnumerateArray())
                        {
                            if (q.GetArrayLength() < 4 || q[3].ValueKind != JsonValueKind.Number) continue;
                            var alt = q[3].GetDouble();
                            if (alt < -1000) continue;
                            xy.Add((q[0].GetDouble(), apt.Map.ToXY(q[1].GetDouble(), q[2].GetDouble()), alt));
                        }
                        if (xy.Count >= 8) { Add(tracks, $"{rwy} A", xy); dayOf[xy] = days; }
                    }
                }
                days++;
            }
            catch { }
        }
        var res = new RealBands { Icao = icao, Signature = sig, Days = days, WindHours = winds?.Hours ?? 0 };
        foreach (var (key, list) in tracks)
        {
            res.Tracks[key] = list.Count;
            if (list.Count < MinTracks) continue;
            res.Bands[key] = Build(list, winds, key.EndsWith('A'));
            res.Bands[key].Flown = Typical(list, key.EndsWith('A'));
            if (key.EndsWith('A'))
            {
                res.Bands[key].Library = MakeLibrary(list, kept.GetValueOrDefault(key));
                var thr = apt.Ends.FirstOrDefault(e => e.Ident == key.Split(' ')[0]);
                var landed = thr is null ? list : list.Select(t => ToThreshold(t, thr)).Where(t => t.Count >= 8).ToList();
                res.Bands[key].CompressionNm = Compression(landed);
                var at = landed.Select(t => t[^1].t).OrderBy(t => t).ToList();
                var gaps = at.Zip(at.Skip(1), (a, b) => b - a).Where(g => g is > 40 and < 180).OrderBy(g => g).ToList();
                if (gaps.Count >= 60) res.Bands[key].GapSec = gaps[gaps.Count / 2];
            }
            if (key.EndsWith('A') && apt.Ends.FirstOrDefault(e => key.StartsWith(e.Ident + " ")) is { } ge) res.Bands[key].GoArounds = RealGoArounds(list, ge);
            // Checked against real flights it wasn't built from (29 Dec): built from three days in four, the fourth day's real
            // flights judged against it — how often a real airliner would itself be "outside".
            var test = list.Where(t => dayOf.GetValueOrDefault(t) % 4 == 3).ToList();
            var train = list.Where(t => dayOf.GetValueOrDefault(t) % 4 != 3).ToList();
            if (test.Count >= 10 && train.Count >= MinTracks) res.Calibration[key] = Calibrate(Build(train, winds, key.EndsWith('A')), test, winds);
        }
        if (cache is not null)
            try
            {
                Directory.CreateDirectory(cacheDir!);
                using var fs = File.Create(cache + ".tmp");
                using (var gz = new GZipStream(fs, CompressionLevel.Optimal)) JsonSerializer.Serialize(gz, res);
                fs.Close();
                File.Move(cache + ".tmp", cache, true);
            }
            catch { }
        return res;

        static void Add(Dictionary<string, List<List<(double, V2, double)>>> d, string k, List<(double, V2, double)> t)
        {
            if (!d.TryGetValue(k, out var l)) d[k] = l = new();
            l.Add(t);
        }
    }

    /// <summary>The runway an arrival landed on: each of its last 20 points votes for the end whose final it is on (going its way
    /// within 25°, from 4 nm out to the runway's end, within 0.6 nm of the centreline) — the nearest centreline when close
    /// parallels both fit (29 Dec: EWR 22L and 22R are 800 ft apart; the first one checked took every landing). Null when
    /// fewer than 2 points vote.</summary>
    public static RunwayEnd? ArrivalRunway(AirportModel apt, IReadOnlyList<(double t, V2 p, double alt)> xy) =>
        Vote(apt, xy, Math.Max(1, xy.Count - 20), xy.Count, e => (-4 * Geo2.MPerNm, e.LengthM));

    /// <summary>The runway a departure took off from: each of its first 20 points votes for the end it's climbing out along (going
    /// its way within 25°, from the threshold to 4 nm beyond the far end, within 0.6 nm of the centreline), the nearest
    /// centreline when close parallels both fit. Null when fewer than 2 points vote.</summary>
    public static RunwayEnd? DepartureRunway(AirportModel apt, IReadOnlyList<(double t, V2 p, double alt)> xy) =>
        Vote(apt, xy, 1, Math.Min(xy.Count, 20), e => (0, e.LengthM + 4 * Geo2.MPerNm));

    private static RunwayEnd? Vote(AirportModel apt, IReadOnlyList<(double t, V2 p, double alt)> xy, int from, int to, Func<RunwayEnd, (double lo, double hi)> span)
    {
        var votes = new Dictionary<RunwayEnd, int>();
        for (var i = from; i < to; i++)
        {
            var p = xy[i].p; var seg = xy[i].p - xy[i - 1].p;
            RunwayEnd? best = null; var bestOff = 0.6 * Geo2.MPerNm;
            foreach (var e in apt.Ends)
            {
                var (lo, hi) = span(e);
                var along = e.Along(p);
                if (along < lo || along > hi) continue;
                if (seg.Length > 20 && Math.Abs(Geo2.Diff(seg.Bearing, e.Heading)) > 25) continue;
                var off = Math.Abs(e.Offset(p));
                if (off < bestOff) { bestOff = off; best = e; }
            }
            if (best is not null) votes[best] = votes.GetValueOrDefault(best) + 1;
        }
        var top = votes.OrderByDescending(v => v.Value).FirstOrDefault();
        return top.Value >= 2 ? top.Key : null;
    }

    /// <summary>One band from its real tracks: each track resampled every 0.25 nm (with its altitude and ground speed), one sample
    /// per track per spot and direction (the one nearest the spot's centre), then each spot's limits from its own samples.</summary>
    private static Band Build(List<List<(double t, V2 p, double alt)>> list, PastWinds? winds, bool arrival)
    {
        var cells = new Dictionary<(int ring, int x, int y, int b), Dictionary<int, Sample>>();
        for (var ti = 0; ti < list.Count; ti++)
        {
            var tr = list[ti];
            // Ground speed at each point over about the 2 points either side.
            var gs = new double[tr.Count];
            var cum = new double[tr.Count];
            for (var i = 1; i < tr.Count; i++) cum[i] = cum[i - 1] + (tr[i].p - tr[i - 1].p).Length;
            for (var i = 0; i < tr.Count; i++)
            {
                int a = Math.Max(0, i - 2), b = Math.Min(tr.Count - 1, i + 2);
                var dt = tr[b].t - tr[a].t;
                gs[i] = dt > 5 ? (cum[b] - cum[a]) / Geo2.MPerNm / dt * 3600 : double.NaN;
            }
            var step = 0.25 * Geo2.MPerNm;
            for (var i = 1; i < tr.Count; i++)
            {
                var seg = tr[i].p - tr[i - 1].p;
                var len = seg.Length;
                if (len < 1 || len > 30 * Geo2.MPerNm) continue;   // a gap in the data
                var dir = seg.Bearing;
                var n = Math.Max(1, (int)Math.Ceiling(len / step));
                for (var k = 0; k < n; k++)
                {
                    var f = k / (double)n;
                    var p = tr[i - 1].p + seg * f;
                    var r = p.Length / Geo2.MPerNm;
                    if (r > MaxNm) continue;
                    var alt = tr[i - 1].alt + (tr[i].alt - tr[i - 1].alt) * f;
                    var g = double.IsNaN(gs[i - 1]) ? gs[i] : double.IsNaN(gs[i]) ? gs[i - 1] : gs[i - 1] + (gs[i] - gs[i - 1]) * f;
                    var cs = CellNm(r);
                    var key = (Ring(cs), Fl(p.X, cs), Fl(p.Y, cs), Bucket(dir));
                    if (!cells.TryGetValue(key, out var byTrack)) cells[key] = byTrack = new();
                    var dc = (p - new V2((key.Item2 + 0.5) * cs * Geo2.MPerNm, (key.Item3 + 0.5) * cs * Geo2.MPerNm)).Length;
                    if (!byTrack.TryGetValue(ti, out var have) || dc < have.D)
                    {
                        var wc = winds is null ? double.NaN : winds.Along(tr[i - 1].t + (tr[i].t - tr[i - 1].t) * f, alt, dir);
                        var flown = cum[i - 1] + len * f;
                        byTrack[ti] = new Sample { Track = ti, Alt = (float)alt, Gs = double.IsNaN(g) ? float.NaN : (float)g, D = dc, Wc = double.IsNaN(wc) ? float.NaN : (float)wc,
                            Dir = (float)dir, Along = (float)((arrival ? cum[^1] - flown : flown) / Geo2.MPerNm) };
                    }
                }
            }
        }
        var band = new Band { Tracks = list.Count };
        foreach (var (key, own) in cells)
        {
            // Five aircraft a spot (the user's rule) counted going about the same way: this 30° direction and the ones either side.
            // (30 Dec: a stream split across two directions counted as two thin ones, and one thin spot cut the way in — KSLC 16R
            // refused 25 arrivals.) Two at least going this very way.
            var byTrack = own;
            if (own.Count < MinAircraft)
            {
                if (own.Count < 2) continue;
                byTrack = new Dictionary<int, Sample>(own);
                foreach (var nb in new[] { (key.b + 1) % Buckets, (key.b + Buckets - 1) % Buckets })
                    if (cells.TryGetValue((key.ring, key.x, key.y, nb), out var o2))
                        foreach (var (t, m) in o2) if (Math.Abs(Geo2.Diff(m.Dir, key.b * 30 + 15)) <= 40) byTrack.TryAdd(t, m);
                if (byTrack.Count < MinAircraft) continue;
            }
            var cs = RingNm(key.ring);
            var c = new V2((key.x + 0.5) * cs * Geo2.MPerNm, (key.y + 0.5) * cs * Geo2.MPerNm);
            var alts = byTrack.Values.Select(m => (double)m.Alt).OrderBy(v => v).ToList();
            var gss = byTrack.Values.Where(m => !float.IsNaN(m.Gs) && m.Gs is > 60 and < 700).Select(m => (double)m.Gs).OrderBy(v => v).ToList();
            // One bad ADS-B point never widens a band: the most extreme 2% at each end left out (at most 5 aircraft, none with
            // fewer than 50 there) — 29 Dec: "the 5th from each end" turned the band inside out where only 5–9 aircraft passed.
            double Lo(List<double> v) => v.Count == 0 ? double.NaN : v[Trim(v.Count)];
            double Hi(List<double> v) => v.Count == 0 ? double.NaN : v[^(Trim(v.Count) + 1)];
            double Med(List<double> v) => v.Count == 0 ? double.NaN : v[v.Count / 2];
            static int R(double v) => double.IsNaN(v) ? int.MinValue : (int)Math.Round(v);
            var spot = new List<int> { (int)Math.Round(c.X / Geo2.MPerNm * 10), (int)Math.Round(c.Y / Geo2.MPerNm * 10), key.b, byTrack.Count,
                R(Lo(alts)), R(Med(alts)), R(Hi(alts)), R(Lo(gss)), R(Med(gss)), R(Hi(gss)), key.ring,
                // The way real aircraft went through it (their mean direction) and their median flying miles still to go (arrivals:
                // to the runway; departures: flown from it), for the planner's median route.
                (int)Math.Round(Geo2.Norm(Math.Atan2(byTrack.Values.Sum(m => Math.Sin(m.Dir * Math.PI / 180)), byTrack.Values.Sum(m => Math.Cos(m.Dir * Math.PI / 180))) * 180 / Math.PI)),
                (int)Math.Round(Med(byTrack.Values.Select(m => (double)m.Along).OrderBy(x => x).ToList()) * 10) };
            // The speeds by the wind each real flight had along its track there (20-kt steps): [step, aircraft, slowest, fastest]…
            foreach (var g in byTrack.Values.Where(m => !float.IsNaN(m.Wc) && !float.IsNaN(m.Gs) && m.Gs is > 60 and < 700).GroupBy(m => WindBin(m.Wc)).OrderBy(g => g.Key))
            {
                var v = g.Select(m => (double)m.Gs).OrderBy(x => x).ToList();
                if (v.Count < 2) continue;
                spot.AddRange(new[] { g.Key, v.Count, R(Lo(v)), R(Hi(v)) });
            }
            band.Spots.Add(spot.ToArray());
        }
        return band;
    }

    /// <summary>A real track as whole numbers, a point every 0.5 / 1 / 2 / 4 nm by distance from the field.</summary>
    private static int[] Pack(IReadOnlyList<(double t, V2 p, double alt)> tr)
    {
        var res = new List<int>(); V2? last = null;
        for (var i = 0; i < tr.Count; i++)
        {
            var (_, p, alt) = tr[i];
            if (p.Length > MaxNm * Geo2.MPerNm) continue;
            // Long gaps between reports filled in along the line, so a turn point is never far from where it's looked for.
            var from = last ?? p; var step = CellNm(p.Length / Geo2.MPerNm) * Geo2.MPerNm; var d = (p - from).Length;
            if (last is not null && d < step && i < tr.Count - 1) continue;
            int a = Math.Max(0, i - 2), b = Math.Min(tr.Count - 1, i + 2);
            double len = 0; for (var k = a + 1; k <= b; k++) len += (tr[k].p - tr[k - 1].p).Length;
            var dt = tr[b].t - tr[a].t;
            var gs = dt > 5 ? Math.Clamp(len / Geo2.MPerNm / dt * 3600, 80, 650) : 0;
            res.Add((int)Math.Round(p.X / Geo2.MPerNm * 100)); res.Add((int)Math.Round(p.Y / Geo2.MPerNm * 100)); res.Add((int)Math.Round(alt)); res.Add((int)Math.Round(gs));
            last = p;
        }
        return res.ToArray();
    }

    /// <summary>A packed track read back.</summary>
    public static List<(V2 p, double alt, double gs)> Unpack(int[] a)
    {
        var l = new List<(V2, double, double)>(a.Length / 4);
        for (var i = 0; i + 3 < a.Length; i += 4) l.Add((new V2(a[i] / 100.0 * Geo2.MPerNm, a[i + 1] / 100.0 * Geo2.MPerNm), a[i + 2], a[i + 3] > 0 ? a[i + 3] : double.NaN));
        return l;
    }

    /// <summary>One real arrival in the route library: the day it flew (days since 1970), how many flights it stands for, and its way
    /// ([x, y, height, ground speed]…, nm × 100).</summary>
    public sealed class RouteFlight { public int Day { get; set; } public double N { get; set; } public int[] P { get; set; } = Array.Empty<int>(); }
    internal sealed record LibTrack(List<(V2 p, double alt, double gs)> P, double[] Go, double N);

    /// <summary>
    /// The route library for a runway: the real arrivals grouped by the 15° they come from and how much further than straight they
    /// flew (each 2 nm: another downwind, another turn in), the newest of each group kept, each standing for its share of the
    /// group's flights. Flights already in the library stay when the raw days are gone; ones over 56 days old (two chart cycles)
    /// give way to newer ones of their group, and a group nobody has flown for 180 days is dropped.
    /// </summary>
    private static List<RouteFlight> MakeLibrary(List<List<(double t, V2 p, double alt)>> list, List<RouteFlight>? kept, int max = 700)
    {
        bool Whole(List<(double t, V2 p, double alt)> t)
        {
            for (var i = 1; i < t.Count; i++) if ((t[i].p - t[i - 1].p).Length > 8 * Geo2.MPerNm && t[i].p.Length < 60 * Geo2.MPerNm || (t[i].p - t[i - 1].p).Length > 15 * Geo2.MPerNm) return false;
            // Not one that circled, held or went around (LoopGuard).
            return t[0].p.Length > 40 * Geo2.MPerNm && LoopGuard.Turning(t.Select(q => q.p)) < LoopGuard.Circle;
        }
        var all = new Dictionary<(int day, int x, int y, int n), RouteFlight>();
        foreach (var k in kept ?? new()) if (k.P.Length >= 24 && LoopGuard.Turning(Unpack(k.P).Select(q => q.p)) < LoopGuard.Circle) all[(k.Day, k.P[0], k.P[1], k.P.Length)] = k;
        foreach (var t in list)
        {
            if (!Whole(t)) continue;
            var p = Pack(t);
            if (p.Length < 24) continue;
            all.TryAdd(((int)(t[0].t / 86400), p[0], p[1], p.Length), new RouteFlight { Day = (int)(t[0].t / 86400), P = p });
        }
        if (all.Count == 0) return new();
        var newest = all.Values.Max(f => f.Day);
        (int, int) Group(RouteFlight f)
        {
            // From where it passes 40 nm from the field: the direction and the extra miles from there.
            int i40 = 0;
            for (var i = 0; i + 3 < f.P.Length; i += 4) if (Math.Sqrt((double)f.P[i] * f.P[i] + (double)f.P[i + 1] * f.P[i + 1]) > 4000) i40 = i;
            double len = 0;
            for (var i = i40 + 4; i + 3 < f.P.Length; i += 4) len += Math.Sqrt(Math.Pow(f.P[i] - f.P[i - 4], 2) + Math.Pow(f.P[i + 1] - f.P[i - 3], 2)) / 100;
            return ((int)(new V2(f.P[i40], f.P[i40 + 1]).Bearing / 15), (int)((len - 40) / 2));
        }
        var groups = all.Values.GroupBy(Group).Where(g => g.Max(f => f.Day) > newest - 180).Select(g =>
        {
            var recent = g.Where(f => f.Day > newest - 56).ToList();
            var use = recent.Count >= 10 ? recent : g.ToList();
            return (n: use.Count, q: new Queue<RouteFlight>(use.OrderByDescending(f => f.Day).ThenBy(f => f.P[0])));
        }).OrderByDescending(g => g.n).ToList();
        // A few of every kind of way, more of the common ones: by the square root of how many flew it.
        var sum = groups.Sum(g => Math.Sqrt(g.n));
        var res = new List<RouteFlight>();
        foreach (var (n, q) in groups)
        {
            var take = Math.Clamp((int)Math.Round(max * Math.Sqrt(n) / sum), 1, q.Count);
            var got = Enumerable.Range(0, take).Select(_ => q.Dequeue()).ToList();
            foreach (var f in got) f.N = (double)n / take;
            res.AddRange(got);
        }
        return res;
    }

    /// <summary>A real arrival up to the runway threshold: cut there, or carried on to it when its last report was up to 3 nm short (31 Dec:
    /// LAX 25L's compression came out at 3.0 nm, measured to each track's last report, against 1.1 to the threshold). Empty when neither.</summary>
    private static List<(double t, V2 p, double alt)> ToThreshold(List<(double t, V2 p, double alt)> t, RunwayEnd e)
    {
        var nm = Geo2.MPerNm;
        for (var i = Math.Max(1, t.Count - 60); i < t.Count; i++)
        {
            var (a, b) = (e.Along(t[i - 1].p), e.Along(t[i].p));
            if (a >= 0 || b < 0 || b - a < 1 || Math.Abs(e.Offset(t[i].p)) > 0.5 * nm) continue;
            var k = -a / (b - a);
            return t.Take(i).Append((t[i - 1].t + (t[i].t - t[i - 1].t) * k, e.Threshold, t[i].alt)).ToList();
        }
        var last = t[^1]; var left = -e.Along(last.p);
        if (left < 0 || left > 3 * nm || Math.Abs(e.Offset(last.p)) > 0.5 * nm) return new();
        var j = t.Count - 2; while (j > 0 && last.t - t[j].t < 15) j--;
        var gs = (last.p - t[j].p).Length / Math.Max(1, last.t - t[j].t);
        return gs is < 40 or > 130 ? new() : t.Append((last.t + left / gs, e.Threshold, e.ElevationFt + 50)).ToList();
    }

    /// <summary>What three in four real pairs landing under 5 nm apart lose of their gap from the second rolling onto the final to the
    /// first landing (31 Dec: 1.7 nm over 32 airports; LAX 1.1, DEN 2.2, ORD 2.6).</summary>
    private static double Compression(List<List<(double t, V2 p, double alt)>> list)
    {
        var nm = Geo2.MPerNm; var lost = new List<double>();
        double[] Go(List<(double t, V2 p, double alt)> a) { var g = new double[a.Count]; for (var i = a.Count - 2; i >= 0; i--) g[i] = g[i + 1] + (a[i + 1].p - a[i].p).Length / nm; return g; }
        double At(List<(double t, V2 p, double alt)> a, double[] g, double t)
        {
            for (var i = a.Count - 1; i > 0; i--) if (a[i - 1].t <= t && t <= a[i].t) return a[i].t - a[i - 1].t > 60 ? double.NaN : g[i - 1] + (g[i] - g[i - 1]) * (t - a[i - 1].t) / Math.Max(0.1, a[i].t - a[i - 1].t);
            return double.NaN;
        }
        var s = list.OrderBy(a => a[^1].t).ToList();
        for (var k = 1; k < s.Count; k++)
        {
            var (l, f) = (s[k - 1], s[k]);
            var dt = f[^1].t - l[^1].t;
            if (dt is < 40 or > 160 || (l[^1].p - f[^1].p).Length > nm) continue;
            var (gl, gf) = (Go(l), Go(f));
            var hd = (f[^1].p - f[Math.Max(0, f.Count - 6)].p).Bearing; var it = -1;
            for (var i = f.Count - 2; i >= 0; i--) if ((f[i + 1].p - f[i].p).Length > 50 && Math.Abs(Geo2.Diff((f[i + 1].p - f[i].p).Bearing, hd)) > 25) { it = i + 1; break; }
            if (it < 0 || f[it].t >= l[^1].t) continue;
            var a0 = At(f, gf, f[it].t) - At(l, gl, f[it].t); var a1 = At(f, gf, l[^1].t);
            if (double.IsNaN(a0) || double.IsNaN(a1) || a1 > 5 || a1 < 1 || a0 < 1) continue;
            lost.Add(a0 - a1);
        }
        if (lost.Count < 40) return 1.7;
        lost.Sort();
        return Math.Clamp(lost[lost.Count * 3 / 4], 0.5, 3);
    }

    private static double Flew(IReadOnlyList<(double t, V2 p, double alt)> t) { double s = 0; for (var i = 1; i < t.Count; i++) s += (t[i].p - t[i - 1].p).Length; return s / Geo2.MPerNm; }

    /// <summary>The typical real flights: by the 15° they come from (or leave toward), those nearest the usual length there, taken in
    /// turn so every direction real traffic uses is there.</summary>
    private static List<int[]> Typical(List<List<(double t, V2 p, double alt)>> list, bool arrival, int max = 120)
    {
        bool Whole(List<(double t, V2 p, double alt)> t)
        {
            for (var i = 1; i < t.Count; i++) if ((t[i].p - t[i - 1].p).Length > 15 * Geo2.MPerNm) return false;   // no holes in it
            return (arrival ? t[0].p : t[^1].p).Length > 25 * Geo2.MPerNm && LoopGuard.Turning(t.Select(q => q.p)) < LoopGuard.Circle;
        }
        var queues = list.Where(Whole).GroupBy(t => (int)((arrival ? t[0].p : t[^1].p).Bearing / 15)).Select(g =>
        {
            var l = g.Select(t => (t, len: Flew(t), far: (arrival ? t[0].p : t[^1].p).Length / Geo2.MPerNm)).ToList();
            var extra = l.Select(x => x.len - x.far).OrderBy(x => x).ElementAt(l.Count / 2);
            return new Queue<List<(double, V2, double)>>(l.OrderByDescending(x => x.far > 60).ThenBy(x => Math.Abs(x.len - x.far - extra)).Select(x => x.t));
        }).ToList();
        var res = new List<int[]>();
        while (res.Count < max && queues.Any(q => q.Count > 0))
            foreach (var q in queues) if (q.Count > 0 && res.Count < max) res.Add(Pack(q.Dequeue()));
        return res;
    }

    /// <summary>Real go-arounds in the arrivals to a runway: low on its final (under 2,500 ft, within 5 nm), then up 1,000 ft or more
    /// and 3 nm or more away, then round to land on it: from the lowest point on. Up to 20, the usual length first.</summary>
    private static List<int[]> RealGoArounds(List<List<(double t, V2 p, double alt)>> list, RunwayEnd e)
    {
        var nm = Geo2.MPerNm;
        var found = new List<(List<(double t, V2 p, double alt)> t, double len)>();
        foreach (var tr in list)
        {
            var low = -1; var min = double.MaxValue;
            for (var i = 1; i < tr.Count; i++)
            {
                var (_, p, alt) = tr[i];
                var onFinal = Math.Abs(e.Offset(p)) < 0.5 * nm && e.Along(p) > -5 * nm && e.Along(p) < e.LengthM + nm && Math.Abs(Geo2.Diff((p - tr[i - 1].p).Bearing, e.Heading)) < 30;
                if (onFinal && alt < e.ElevationFt + 2500 && alt < min) { min = alt; low = i; }
                else if (low >= 0 && alt > min + 1000 && (p - e.Threshold).Length > 3 * nm)
                {
                    var rest = tr.Skip(low).ToList(); var len = Flew(rest);
                    if (len is > 10 and < 70 && (rest[^1].p - e.Threshold).Length < 3 * nm + e.LengthM) found.Add((rest, len));
                    break;
                }
            }
        }
        if (found.Count == 0) return new();
        var med = found.Select(x => x.len).OrderBy(x => x).ElementAt(found.Count / 2);
        return found.OrderBy(x => Math.Abs(x.len - med)).Take(20).Select(x => Pack(x.t)).ToList();
    }

    /// <summary>How many values to leave out at each end: 2% of them, at most 5 (none under 50).</summary>
    public static int Trim(int n) => Math.Min(5, n / 50);

    private static byte[] Gunzip(byte[] b)
    {
        if (b.Length < 2 || b[0] != 0x1f || b[1] != 0x8b) return b;
        using var ms = new MemoryStream(b); using var gz = new GZipStream(ms, CompressionMode.Decompress); using var o = new MemoryStream();
        gz.CopyTo(o); return o.ToArray();
    }

    // ------------------------------------------------------------------ checking (step 1: measuring old LAIA)

    /// <summary>What one aircraft did against the bands over a replay.</summary>
    public sealed class FlightTally
    {
        public string Callsign = "", Kind = "", Runway = "";
        public int Points, NoBand, Outside, Low, High, Slow, Fast;
        /// <summary>The same within 45 nm of the field (the approach) — the rest is the way in from 200 nm.</summary>
        public int NearPoints, NearOutside, NearLow, NearHigh, NearSlow, NearFast;
        public double WorstLateral, WorstAltFt, WorstKt;
        public string FirstOut = "";
        /// <summary>The first time it was out up or down, with what it was aiming for then (air core diagnosis).</summary>
        public string FirstVert = "";
        /// <summary>The first time it was out side to side within 45 nm (air core diagnosis).</summary>
        public string FirstSideNear = "";
    }

    /// <summary>
    /// Checks one LAIA aircraft's position against the band for its runway and kind: outside laterally (no real aircraft there
    /// going that way), below the lowest or above the highest, slower than the slowest − 15 kt or faster than the fastest + 15.
    /// Speeds are only judged where the band has them. Null when there's no band (LAIA's own rules apply there).
    /// </summary>
    public (bool lateral, double belowFt, double aboveFt, double slowKt, double fastKt)? Judge(string rwy, bool arrival, V2 p, double dirDeg, double altFt, double gsKt, double windKt = double.NaN)
    {
        var b = For(rwy, arrival);
        if (b is null || p.Length / Geo2.MPerNm > MaxNm) return null;
        var at = Look(b, p, dirDeg, windKt);
        if (!at.Inside) return (true, 0, 0, 0, 0);
        var below = double.IsNaN(at.AltLo) ? 0 : Math.Max(0, at.AltLo - altFt);
        var above = double.IsNaN(at.AltHi) ? 0 : Math.Max(0, altFt - at.AltHi);
        var slow = double.IsNaN(at.GsLo) ? 0 : Math.Max(0, at.GsMin - gsKt);
        var fast = double.IsNaN(at.GsHi) ? 0 : Math.Max(0, gsKt - at.GsMax);
        return (false, below, above, slow, fast);
    }

    /// <summary>Real tracks judged every 0.5 nm against a band built without them: the share of their points outside side to
    /// side, below, above, slower and faster — the bar LAIA's own share is measured against.</summary>
    private static string Calibrate(Band b, List<List<(double t, V2 p, double alt)>> test, PastWinds? winds)
    {
        int pts = 0, lat = 0, low = 0, high = 0, slow = 0, fast = 0;
        foreach (var tr in test)
        {
            var cum = new double[tr.Count];
            for (var i = 1; i < tr.Count; i++) cum[i] = cum[i - 1] + (tr[i].p - tr[i - 1].p).Length;
            for (var i = 2; i + 2 < tr.Count; i++)
            {
                var seg = tr[i + 1].p - tr[i - 1].p;
                if (seg.Length < 50 || tr[i].p.Length / Geo2.MPerNm > MaxNm || tr[i].p.Length / Geo2.MPerNm < 1) continue;
                var dt = tr[i + 2].t - tr[i - 2].t;
                var gs = dt > 5 ? (cum[i + 2] - cum[i - 2]) / Geo2.MPerNm / dt * 3600 : double.NaN;
                var at = Look(b, tr[i].p, seg.Bearing, winds is null ? double.NaN : winds.Along(tr[i].t, tr[i].alt, seg.Bearing));
                pts++;
                if (!at.Inside) { lat++; continue; }
                if (!double.IsNaN(at.AltLo) && tr[i].alt < at.AltLo) low++;
                if (!double.IsNaN(at.AltHi) && tr[i].alt > at.AltHi) high++;
                if (!double.IsNaN(gs) && !double.IsNaN(at.GsLo) && gs < at.GsMin) slow++;
                if (!double.IsNaN(gs) && !double.IsNaN(at.GsHi) && gs > at.GsMax) fast++;
            }
        }
        string P(int n) => pts == 0 ? "0%" : $"{100.0 * n / pts:0.#}%";
        return $"{test.Count} real flights it wasn't built from, {pts:N0} points: outside side to side {P(lat)}, below {P(low)}, above {P(high)}, slower {P(slow)}, faster {P(fast)}";
    }

    /// <summary>Plain-English lines for the log: each band's size.</summary>
    public IEnumerable<string> Describe()
    {
        yield return $"{Icao}: real bands from {Days} days of real tracks (a band needs {MinTracks} real tracks; a spot {MinAircraft} different aircraft); {(WindHours > 0 ? $"speeds from real flights with about the same wind, heights corrected by each hour's pressure ({WindHours:N0} hours of past weather)" : "speeds from all days and pressure altitudes uncorrected (no past winds aloft)")}";
        foreach (var (k, n) in Tracks.OrderBy(x => x.Key))
            yield return Bands.TryGetValue(k, out var b)
                ? $"  {k.Replace(" A", " arrivals").Replace(" D", " departures")}: {n:N0} real tracks, {b.Spots.Count:N0} spots in the band{(Calibration.TryGetValue(k, out var cal) ? $"; real check — {cal}" : "")}"
                : $"  {k.Replace(" A", " arrivals").Replace(" D", " departures")}: {n:N0} real tracks — too few for a band; LAIA's own rules there";
    }
}
