using System.IO.Compression;
using System.Text.Json;

namespace Laia.Server.TrafficCore;

/// <summary>
/// Real routes between airport pairs, from the LAIA Collector's ADS-B (user, 9 Dec: "in the absence of a flight plan, a
/// majority of the time dont we have the ADSB data between two city pairs" — "What arent we just implementing the ADSB
/// data as the fix, it should also have altitude data"). The collector keeps each real flight's path (41 points evenly
/// along it, with altitude and ground speed) day by day, and from the newest 60 days builds one route per pair: the
/// most typical real path flown (the one closest to all the others), the altitude and ground speed real flights had at
/// each point along it, the typical cruise level and where the climb and the descent really end and start. The whole
/// sky flies these; held departures level at the real cruise.
/// </summary>
public static class PairRoutes
{
    public const int Samples = 41;

    /// <summary>One real flight's path: 41 points evenly along it (lat, lon, altitude ft, ground speed kt).</summary>
    public sealed record FlightPath(string Dep, string Arr, string Callsign, string Type, float[] Lat, float[] Lon, float[] Alt, float[] Gs)
    {
        public double LengthNm { get { var d = 0.0; for (var i = 1; i < Lat.Length; i++) d += Geo2.DistanceNm(Lat[i - 1], Lon[i - 1], Lat[i], Lon[i]); return d; } }
    }

    /// <summary>A pair's real route.</summary>
    public sealed record Route(string Dep, string Arr, int Flights, double CruiseFt, double TocNm, double TodNm, float[] Lat, float[] Lon, float[] Alt, float[] Gs)
    {
        public double LengthNm { get { var d = 0.0; for (var i = 1; i < Lat.Length; i++) d += Geo2.DistanceNm(Lat[i - 1], Lon[i - 1], Lat[i], Lon[i]); return d; } }
    }

    /// <summary>
    /// A flight's path from its airborne points (time s, lat, lon, altitude ft), sampled evenly by distance flown; null
    /// when it's too short (under 80 nm) or has gaps too big to trust (a jump of more than 150 nm between points).
    /// </summary>
    public static FlightPath? Sample(IReadOnlyList<(double T, double Lat, double Lon, double Alt)> pts, string dep, string arr, string callsign, string type)
    {
        if (pts.Count < 8) return null;
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++)
        {
            var d = Geo2.DistanceNm(pts[i - 1].Lat, pts[i - 1].Lon, pts[i].Lat, pts[i].Lon);
            if (d > 150) return null;
            cum[i] = cum[i - 1] + d;
        }
        var len = cum[^1];
        if (len < 80) return null;
        var lat = new float[Samples]; var lon = new float[Samples]; var alt = new float[Samples]; var gs = new float[Samples];
        var k = 1;
        for (var s = 0; s < Samples; s++)
        {
            var want = len * s / (Samples - 1);
            while (k < pts.Count - 1 && cum[k] < want) k++;
            var a = pts[k - 1]; var b = pts[k];
            var seg = cum[k] - cum[k - 1];
            var f = seg < 1e-6 ? 0 : Math.Clamp((want - cum[k - 1]) / seg, 0, 1);
            lat[s] = (float)(a.Lat + (b.Lat - a.Lat) * f);
            lon[s] = (float)(a.Lon + (b.Lon - a.Lon) * f);
            alt[s] = (float)Math.Round((a.Alt + (b.Alt - a.Alt) * f) / 100) * 100;
            // Ground speed over about the 10 nm around the point.
            int i0 = k - 1, i1 = k;
            while (i0 > 0 && cum[k - 1] - cum[i0] < 5) i0--;
            while (i1 < pts.Count - 1 && cum[i1] - cum[k] < 5) i1++;
            var dt = pts[i1].T - pts[i0].T;
            gs[s] = dt > 1 ? (float)Math.Round(Math.Clamp((cum[i1] - cum[i0]) / dt * 3600, 80, 700)) : 0;
        }
        return new FlightPath(dep, arr, callsign, type, lat, lon, alt, gs);
    }

    /// <summary>
    /// A pair's route from its real flights: the most typical path (the one with the least average distance to the
    /// others, point by point), the median altitude and ground speed at each point, the median cruise level (each
    /// flight's highest, to the nearest 1,000 ft, never above FL410), and the median distances where the climb ended and
    /// the descent began (within 1,000 ft of that flight's highest). Null with fewer than 3 flights.
    /// </summary>
    public static Route? Summarize(IReadOnlyList<FlightPath> flights, int total)
    {
        if (flights.Count < 3) return null;
        var n = flights.Count;
        double Dist(FlightPath a, FlightPath b)
        {
            var d = 0.0;
            for (var s = 0; s < Samples; s += 2) d += Geo2.DistanceNm(a.Lat[s], a.Lon[s], b.Lat[s], b.Lon[s]);
            return d;
        }
        var best = flights[0]; var bestSum = double.MaxValue;
        foreach (var a in flights)
        {
            var sum = 0.0;
            foreach (var b in flights) if (!ReferenceEquals(a, b)) sum += Dist(a, b);
            if (sum < bestSum) { bestSum = sum; best = a; }
        }
        static float Median(IEnumerable<float> v) { var l = v.Where(x => x > 0).OrderBy(x => x).ToList(); return l.Count == 0 ? 0 : l[l.Count / 2]; }
        var alt = new float[Samples]; var gs = new float[Samples];
        for (var s = 0; s < Samples; s++) { alt[s] = Median(flights.Select(f => f.Alt[s])); gs[s] = Median(flights.Select(f => f.Gs[s])); }
        var cruises = new List<double>(); var tocs = new List<double>(); var tods = new List<double>();
        foreach (var f in flights)
        {
            var top = f.Alt.Max();
            if (top < 8000) continue;
            cruises.Add(Math.Min(41000, Math.Round(top / 1000) * 1000));
            var len = f.LengthNm;
            var first = Array.FindIndex(f.Alt, a => a >= top - 1000);
            var last = Array.FindLastIndex(f.Alt, a => a >= top - 1000);
            tocs.Add(len * first / (Samples - 1));
            tods.Add(len * (Samples - 1 - last) / (Samples - 1));
        }
        if (cruises.Count == 0) return null;
        static double Med(List<double> v) { v.Sort(); return v[v.Count / 2]; }
        return new Route(best.Dep, best.Arr, total, Med(cruises), Med(tocs), Med(tods), best.Lat, best.Lon, alt, gs);
    }

    // ---------------------------------------------------------------- stored forms (gzipped JSON)

    /// <summary>A day's flight paths: [[dep, arr, callsign, type, [lat…], [lon…], [alt…], [gs…]], …].</summary>
    public static byte[] WritePaths(IEnumerable<FlightPath> paths)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var w = new Utf8JsonWriter(gz))
        {
            w.WriteStartArray();
            foreach (var p in paths)
            {
                w.WriteStartArray();
                w.WriteStringValue(p.Dep); w.WriteStringValue(p.Arr); w.WriteStringValue(p.Callsign); w.WriteStringValue(p.Type);
                Nums(w, p.Lat, 4); Nums(w, p.Lon, 4); Nums(w, p.Alt, 0); Nums(w, p.Gs, 0);
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }
        return ms.ToArray();
    }

    public static List<FlightPath> ReadPaths(byte[] gzJson)
    {
        var res = new List<FlightPath>();
        using var doc = JsonDocument.Parse(Unzip(gzJson));
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.GetArrayLength() < 8) continue;
            res.Add(new FlightPath(e[0].GetString() ?? "", e[1].GetString() ?? "", e[2].GetString() ?? "", e[3].GetString() ?? "",
                Floats(e[4]), Floats(e[5]), Floats(e[6]), Floats(e[7])));
        }
        return res;
    }

    /// <summary>The routes: [[dep, arr, flights, cruiseFt, tocNm, todNm, [lat…], [lon…], [alt…], [gs…]], …].</summary>
    public static byte[] WriteRoutes(IEnumerable<Route> routes)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var w = new Utf8JsonWriter(gz))
        {
            w.WriteStartArray();
            foreach (var r in routes)
            {
                w.WriteStartArray();
                w.WriteStringValue(r.Dep); w.WriteStringValue(r.Arr); w.WriteNumberValue(r.Flights);
                w.WriteNumberValue(Math.Round(r.CruiseFt)); w.WriteNumberValue(Math.Round(r.TocNm, 1)); w.WriteNumberValue(Math.Round(r.TodNm, 1));
                Nums(w, r.Lat, 4); Nums(w, r.Lon, 4); Nums(w, r.Alt, 0); Nums(w, r.Gs, 0);
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }
        return ms.ToArray();
    }

    public static List<Route> ReadRoutes(byte[] gzJson)
    {
        var res = new List<Route>();
        using var doc = JsonDocument.Parse(Unzip(gzJson));
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.GetArrayLength() < 10) continue;
            res.Add(new Route(e[0].GetString() ?? "", e[1].GetString() ?? "", e[2].GetInt32(), e[3].GetDouble(), e[4].GetDouble(), e[5].GetDouble(),
                Floats(e[6]), Floats(e[7]), Floats(e[8]), Floats(e[9])));
        }
        return res;
    }

    private static void Nums(Utf8JsonWriter w, float[] v, int dp)
    {
        w.WriteStartArray();
        foreach (var x in v) w.WriteNumberValue(Math.Round((double)x, dp));
        w.WriteEndArray();
    }
    private static float[] Floats(JsonElement e) => e.EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
    private static byte[] Unzip(byte[] b)
    {
        if (b.Length < 2 || b[0] != 0x1f || b[1] != 0x8b) return b;
        using var gz = new GZipStream(new MemoryStream(b), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        gz.CopyTo(raw);
        return raw.ToArray();
    }

    // ---------------------------------------------------------------- in use (LAIA Server)

    private static Dictionary<(string, string), Route> _routes = new();
    private static Dictionary<string, List<Route>> _into = new(StringComparer.OrdinalIgnoreCase), _from = new(StringComparer.OrdinalIgnoreCase);
    private static System.Collections.Concurrent.ConcurrentDictionary<(string, string, int), List<(double lat, double lon)>?> _streams = new();
    /// <summary>Changes each time a new set of routes is put in use.</summary>
    public static int Version { get; private set; }
    public static int Count => _routes.Count;

    public static void Set(IEnumerable<Route> routes)
    {
        var d = new Dictionary<(string, string), Route>();
        foreach (var r in routes) d[(r.Dep.ToUpperInvariant(), r.Arr.ToUpperInvariant())] = r;
        var into = new Dictionary<string, List<Route>>(StringComparer.OrdinalIgnoreCase);
        var from = new Dictionary<string, List<Route>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in d.Values)
        {
            if (!into.TryGetValue(r.Arr, out var a)) into[r.Arr] = a = new();
            a.Add(r);
            if (!from.TryGetValue(r.Dep, out var b)) from[r.Dep] = b = new();
            b.Add(r);
        }
        _routes = d; _into = into; _from = from;
        _streams = new();
        Version++;
    }

    /// <summary>Every real route into this airport (from any origin).</summary>
    public static List<Route> Into(string arr) => _into.TryGetValue(arr, out var l) ? l : new List<Route>();

    /// <summary>Every real route out of this airport (to any destination).</summary>
    public static List<Route> From(string dep) => _from.TryGetValue(dep, out var l) ? l : new List<Route>();

    /// <summary>The real route between two airports, or null.</summary>
    public static Route? Get(string dep, string arr) =>
        dep.Length == 0 || arr.Length == 0 ? null : _routes.GetValueOrDefault((dep.ToUpperInvariant(), arr.ToUpperInvariant()));

    /// <summary>
    /// Bearing tolerance for picking a real stream (degrees): the stream's point at the join distance must lie within this
    /// of the direction to the other airport. Checked against the real data (29 Dec, 3,737 US pairs of 300 nm or more, each
    /// pair's own route left out): 25° finds a stream for 95% of them, and in the last 40–200 nm before the airport the
    /// route made from the stream lies a median 5.3 nm from where that pair's real flights fly, against 21 nm for the great
    /// circle (8°: 71% found, 4.8 nm; 40°: 97%, 5.4 nm).
    /// </summary>
    public const double StreamToleranceDeg = 25;

    /// <summary>
    /// The real streams into and out of the two airports, for a pair with no real route of its own (user, 29 Dec: "Can we
    /// get to more realistic whole route for all traffic, but if that too much, just to destination airfields?"). Real
    /// flights between other airports in the same direction show the way traffic really leaves the origin and joins the
    /// destination's arrivals: out of the origin on the real route to the destination nearest this flight's direction (to
    /// 40% of the way, at most 200 nm), the great circle across the middle, and into the destination on the real route
    /// from the origin nearest this flight's direction. Checked against real flights (see StreamToleranceDeg); an airway
    /// route (NASR airways, shortest way) was checked the same way and was no closer than the great circle — 26 nm off
    /// against 25 nm on 70 real pairs — because real airliners fly mostly direct between points, so it isn't used.
    /// Points from the origin to the destination, both included; null when neither end has a stream. Kept per pair.
    /// </summary>
    public static List<(double lat, double lon)>? Streams(string dep, string arr, double depLat, double depLon, double arrLat, double arrLon)
    {
        var key = (dep.ToUpperInvariant(), arr.ToUpperInvariant(), Version);
        return _streams.GetOrAdd(key, _ =>
        {
            var gc = Geo2.DistanceNm(depLat, depLon, arrLat, arrLon);
            if (gc < 150) return null;
            var reach = Math.Min(200, gc * 0.4);
            var inC = Stream(Into(arr), arrLat, arrLon, depLat, depLon, dep, arr, true, reach);
            var outC = Stream(From(dep), depLat, depLon, arrLat, arrLon, dep, arr, false, reach);
            if (inC is null && outC is null) return null;
            var res = new List<(double lat, double lon)> { (depLat, depLon) };
            if (outC is not null) res.AddRange(outC.Skip(1));
            if (inC is not null) res.AddRange(inC.Take(inC.Count - 1));
            res.Add((arrLat, arrLon));
            return res;
        });
    }

    /// <summary>Which ends of a pair's route come from real streams ("into", "out of", "into and out of"), or "".</summary>
    public static string StreamEnds(string dep, string arr, double depLat, double depLon, double arrLat, double arrLon)
    {
        var gc = Geo2.DistanceNm(depLat, depLon, arrLat, arrLon);
        if (gc < 150) return "";
        var reach = Math.Min(200, gc * 0.4);
        var i = Stream(Into(arr), arrLat, arrLon, depLat, depLon, dep, arr, true, reach) is not null;
        var o = Stream(From(dep), depLat, depLon, arrLat, arrLon, dep, arr, false, reach) is not null;
        return i && o ? "into and out of" : i ? "into" : o ? "out of" : "";
    }

    /// <summary>
    /// The real stream at an airport toward (or from) another point: of the airport's real routes, the one whose point at
    /// `reach` nm from the airport lies nearest the direction to the other point (within StreamToleranceDeg; more flights on
    /// a tie), from that point to the airport. Inbound: ordered far → airport; outbound: airport → far.
    /// </summary>
    private static List<(double lat, double lon)>? Stream(List<Route> list, double aLat, double aLon, double oLat, double oLon, string dep, string arr, bool inbound, double reach)
    {
        var want = Geo2.BearingDeg(aLat, aLon, oLat, oLon);
        Route? best = null; int bk = -1; double bd = double.MaxValue; int bn = 0;
        foreach (var c in list)
        {
            if (c.Flights < 3 || c.Lat.Length < 3) continue;
            if (c.Dep.Equals(dep, StringComparison.OrdinalIgnoreCase) && c.Arr.Equals(arr, StringComparison.OrdinalIgnoreCase)) continue;
            var n = c.Lat.Length;
            // The point at `reach` nm from the airport (walking out from the airport's end).
            int k = -1;
            if (inbound) { for (var i = n - 1; i >= 0; i--) if (Geo2.DistanceNm(c.Lat[i], c.Lon[i], aLat, aLon) >= reach) { k = i; break; } }
            else { for (var i = 0; i < n; i++) if (Geo2.DistanceNm(c.Lat[i], c.Lon[i], aLat, aLon) >= reach) { k = i; break; } }
            if (k < 0) continue;
            var d = Math.Abs(Geo2.Diff(Geo2.BearingDeg(aLat, aLon, c.Lat[k], c.Lon[k]), want));
            if (d < bd - 1e-9 || (Math.Abs(d - bd) < 1e-9 && c.Flights > bn)) { bd = d; best = c; bk = k; bn = c.Flights; }
        }
        if (best is null || bd > StreamToleranceDeg) return null;
        var res = new List<(double lat, double lon)>();
        if (inbound) for (var i = bk; i < best.Lat.Length; i++) res.Add((best.Lat[i], best.Lon[i]));
        else for (var i = 0; i <= bk; i++) res.Add((best.Lat[i], best.Lon[i]));
        return res;
    }

    /// <summary>A cruise level on the right semicircle (odd thousands eastbound, even westbound), never above FL410.</summary>
    public static double DirectionLevel(double wantFt, double courseDeg)
    {
        var k = (int)Math.Round(Math.Min(41000, wantFt) / 1000);
        var east = Geo2.Norm(courseDeg) < 180;
        if (east && k % 2 == 0) k--;
        if (!east && k % 2 == 1) k--;
        return k * 1000;
    }
}
