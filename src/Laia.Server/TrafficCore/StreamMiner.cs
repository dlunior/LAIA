using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Laia.Server.TrafficCore;

/// <summary>
/// How real controllers build the arrival stream (user, 28 Dec: "The goal is to prevent this to begin with — ATC
/// sequencing techniques learned from the ADS-B data and from the FAA 7110"): from every pair of real arrivals landing
/// one after the other on the same runway (within 5 minutes), measured on the Learning PC's stored real tracks
/// (out to about 45 nm, under 18,000 ft above the field):
/// <list type="bullet">
/// <item>how far and how many seconds the second was behind the first when it was 40, 30, 20, 15, 10 and 6 nm from the
/// runway — the spacing controllers set up, and how early;</item>
/// <item>its ground speed at those distances — when speed control comes in;</item>
/// <item>where two streams from different directions joined (the second within 1.5 nm of the first's track) and the gap
/// there — the merge, the point a controller plans the order for.</item>
/// </list>
/// The rules that frame it stay the FAA's (7110.65: 5-5-4 radar minima, 5-7 speed control); these numbers are what real
/// controllers do inside them, per airport and runway.
/// </summary>
public static class StreamMiner
{
    public static readonly double[] Dists = { 40, 30, 20, 15, 10, 6 };

    public sealed class RunwayStream
    {
        public string Runway { get; set; } = "";
        public int Pairs { get; set; }
        public double ThrGapP10 { get; set; }
        public double ThrGapP50 { get; set; }
        /// <summary>Per distance in Dists: pairs measured there, gap (nm, straight) p10/p50, time behind at the same distance (s) p10/p50, the second's ground speed p50 (kt).</summary>
        public int[] N { get; set; } = new int[6];
        public double[] GapNmP10 { get; set; } = new double[6];
        public double[] GapNmP50 { get; set; } = new double[6];
        public double[] GapSecP10 { get; set; } = new double[6];
        public double[] GapSecP50 { get; set; } = new double[6];
        public double[] GsP50 { get; set; } = new double[6];
        public int Joins { get; set; }
        public double JoinNmP25 { get; set; }
        public double JoinNmP50 { get; set; }
        public double JoinNmP75 { get; set; }
        public double JoinGapNmP10 { get; set; }
        public double JoinGapNmP50 { get; set; }
        public double JoinGapSecP10 { get; set; }
        public double JoinGapSecP50 { get; set; }
    }

    public sealed class AirportStreams
    {
        public string Icao { get; set; } = "";
        public string Signature { get; set; } = "";
        public int Days { get; set; }
        public int Arrivals { get; set; }
        public List<RunwayStream> Runways { get; set; } = new();
    }

    private sealed class DayDto { public List<ArrDto> Arrivals { get; set; } = new(); }
    private sealed class ArrDto { public string Rwy { get; set; } = ""; public double ThrT { get; set; } public List<double[]> Pts { get; set; } = new(); }

    private static readonly JsonSerializerOptions ReadJson = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    public static readonly JsonSerializerOptions WriteJson = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    /// <summary>Reads the day files under dataset/ICAO (cached by their count and size in cacheDir).</summary>
    public static AirportStreams? ForAirport(string icao, AirportModel apt, string datasetDir, string? cacheDir)
    {
        var dir = Path.Combine(datasetDir, icao);
        if (!Directory.Exists(dir)) return null;
        var files = Directory.GetFiles(dir, "*.json.gz");
        var sig = $"s1:{files.Length}:{files.Sum(f => new FileInfo(f).Length)}";
        var cache = cacheDir is null ? null : Path.Combine(cacheDir, icao + ".json");
        if (cache is not null && File.Exists(cache))
            try { var c = JsonSerializer.Deserialize<AirportStreams>(File.ReadAllText(cache), WriteJson); if (c?.Signature == sig) return c; } catch { }
        var byRwy = new Dictionary<string, Acc>();
        int days = 0, arrivals = 0;
        foreach (var f in files)
        {
            DayDto? d;
            try { using var fs = File.OpenRead(f); using var gz = new GZipStream(fs, CompressionMode.Decompress); d = JsonSerializer.Deserialize<DayDto>(gz, ReadJson); }
            catch { continue; }
            if (d is null) continue;
            days++;
            foreach (var g in d.Arrivals.GroupBy(a => a.Rwy))
            {
                var end = apt.Ends.FirstOrDefault(e => e.Ident == g.Key);
                if (end is null) continue;
                var list = g.Where(a => a.Pts.Count >= 3).OrderBy(a => a.ThrT).Select(a => Track.From(a, apt, end)).Where(t => t is not null).Select(t => t!).ToList();
                arrivals += list.Count;
                if (!byRwy.TryGetValue(g.Key, out var acc)) byRwy[g.Key] = acc = new Acc();
                for (var i = 1; i < list.Count; i++) Pair(list[i - 1], list[i], acc);
            }
        }
        var res = new AirportStreams { Icao = icao, Signature = sig, Days = days, Arrivals = arrivals };
        foreach (var (rw, a) in byRwy.OrderBy(k => k.Key))
        {
            if (a.Thr.Count < 20) continue;
            var r = new RunwayStream { Runway = rw, Pairs = a.Thr.Count, ThrGapP10 = Pc(a.Thr, 10), ThrGapP50 = Pc(a.Thr, 50) };
            for (var k = 0; k < Dists.Length; k++)
            {
                r.N[k] = a.GapNm[k].Count;
                r.GapNmP10[k] = Pc(a.GapNm[k], 10); r.GapNmP50[k] = Pc(a.GapNm[k], 50);
                r.GapSecP10[k] = Pc(a.GapSec[k], 10); r.GapSecP50[k] = Pc(a.GapSec[k], 50);
                r.GsP50[k] = Pc(a.Gs[k], 50);
            }
            r.Joins = a.JoinNm.Count;
            r.JoinNmP25 = Pc(a.JoinNm, 25); r.JoinNmP50 = Pc(a.JoinNm, 50); r.JoinNmP75 = Pc(a.JoinNm, 75);
            r.JoinGapNmP10 = Pc(a.JoinGapNm, 10); r.JoinGapNmP50 = Pc(a.JoinGapNm, 50);
            r.JoinGapSecP10 = Pc(a.JoinGapSec, 10); r.JoinGapSecP50 = Pc(a.JoinGapSec, 50);
            res.Runways.Add(r);
        }
        if (cache is not null) try { Directory.CreateDirectory(cacheDir!); File.WriteAllText(cache, JsonSerializer.Serialize(res, WriteJson)); } catch { }
        return res;
    }

    /// <summary>Plain-English lines for the log.</summary>
    public static IEnumerable<string> Describe(AirportStreams s)
    {
        yield return $"{s.Icao}: real arrival streams from {s.Arrivals:N0} arrivals on {s.Days} days";
        foreach (var r in s.Runways)
        {
            var sb = new StringBuilder($"  {r.Runway}: {r.Pairs:N0} pairs landing within 5 min of each other, {r.ThrGapP50:0} s apart at the runway (busiest tenth {r.ThrGapP10:0} s)");
            yield return sb.ToString();
            for (var k = 0; k < Dists.Length; k++)
                if (r.N[k] >= 20)
                    yield return $"    at {Dists[k]:0} nm out ({r.N[k]} pairs): {r.GapNmP50[k]:0.0} nm behind the one ahead (closest tenth {r.GapNmP10[k]:0.0}), {r.GapSecP50[k]:0} s behind at the same distance (closest tenth {r.GapSecP10[k]:0}), {r.GsP50[k]:0} kt over the ground";
            if (r.Joins >= 10)
                yield return $"    streams joining from different directions: {r.Joins} pairs, joining {r.JoinNmP50:0} nm out (half between {r.JoinNmP25:0} and {r.JoinNmP75:0}), {r.JoinGapNmP50:0.0} nm apart there (closest tenth {r.JoinGapNmP10:0.0}), {r.JoinGapSecP50:0} s behind (closest tenth {r.JoinGapSecP10:0})";
        }
    }

    private sealed class Acc
    {
        public List<double> Thr = new();
        public List<double>[] GapNm = Enumerable.Range(0, 6).Select(_ => new List<double>()).ToArray();
        public List<double>[] GapSec = Enumerable.Range(0, 6).Select(_ => new List<double>()).ToArray();
        public List<double>[] Gs = Enumerable.Range(0, 6).Select(_ => new List<double>()).ToArray();
        public List<double> JoinNm = new(), JoinGapNm = new(), JoinGapSec = new();
    }

    /// <summary>An arrival's track in local metres with its time and distance to the threshold at each point.</summary>
    private sealed class Track
    {
        public double ThrT;
        public List<(double t, V2 p, double dtg)> P = new();
        public double FromBearing;
        public static Track? From(ArrDto a, AirportModel apt, RunwayEnd end)
        {
            var t = new Track { ThrT = a.ThrT };
            foreach (var q in a.Pts)
            {
                var p = apt.Map.ToXY(q[1], q[2]);
                t.P.Add((q[0], p, (p - end.Threshold).Length / Geo2.MPerNm));
            }
            t.P.Add((a.ThrT, end.Threshold, 0));
            if (t.P.Count < 4) return null;
            t.FromBearing = (t.P[0].p - end.Threshold).Bearing;
            return t;
        }
        /// <summary>When it first came within d nm (interpolated); NaN if it was never seen farther out.</summary>
        public double TimeAt(double d)
        {
            if (P[0].dtg < d) return double.NaN;
            for (var i = 1; i < P.Count; i++)
                if (P[i].dtg <= d)
                {
                    var a = P[i - 1]; var b = P[i];
                    if (b.t - a.t > 120) return double.NaN;   // a gap in the track
                    var k = (a.dtg - d) / Math.Max(1e-6, a.dtg - b.dtg);
                    return a.t + (b.t - a.t) * k;
                }
            return double.NaN;
        }
        public V2? PosAt(double time)
        {
            if (time < P[0].t || time > P[^1].t) return null;
            for (var i = 1; i < P.Count; i++)
                if (P[i].t >= time)
                {
                    var a = P[i - 1]; var b = P[i];
                    if (b.t - a.t > 120) return null;
                    var k = (time - a.t) / Math.Max(1e-6, b.t - a.t);
                    return a.p + (b.p - a.p) * k;
                }
            return null;
        }
        public double GsAt(double time)
        {
            var a = PosAt(time - 20); var b = PosAt(time + 20);
            return a is { } pa && b is { } pb ? (pb - pa).Length / 40 / Geo2.MpsPerKt : double.NaN;
        }
    }

    private static void Pair(Track l, Track f, Acc acc)
    {
        var thr = f.ThrT - l.ThrT;
        if (thr <= 20 || thr > 300) return;
        acc.Thr.Add(thr);
        for (var k = 0; k < Dists.Length; k++)
        {
            var tf = f.TimeAt(Dists[k]);
            if (double.IsNaN(tf)) continue;
            var tl = l.TimeAt(Dists[k]);
            var lp = l.PosAt(tf);
            if (tf > l.ThrT) lp = l.P[^1].p;   // the first already down: measured to the runway
            if (lp is not { } lpos) continue;
            var fp = f.PosAt(tf)!.Value;
            acc.GapNm[k].Add((fp - lpos).Length / Geo2.MPerNm);
            if (!double.IsNaN(tl)) acc.GapSec[k].Add(tf - tl);
            var gs = f.GsAt(tf); if (!double.IsNaN(gs) && gs > 60 && gs < 600) acc.Gs[k].Add(gs);
        }
        // Different directions: where the second comes within 1.5 nm of the first's track (at least 4 nm out).
        if (Math.Abs(Geo2.Diff(l.FromBearing, f.FromBearing)) < 40) return;
        for (var i = 0; i < f.P.Count; i++)
        {
            var fp = f.P[i];
            if (fp.dtg < 4) break;
            var best = double.MaxValue; var bestT = double.NaN;
            for (var j = 1; j < l.P.Count; j++)
            {
                var a = l.P[j - 1].p; var b = l.P[j].p; var ab = b - a; var L2 = V2.Dot(ab, ab);
                var u = L2 < 1 ? 0 : Math.Clamp(V2.Dot(fp.p - a, ab) / L2, 0, 1);
                var dd = (fp.p - (a + ab * u)).Length;
                if (dd < best) { best = dd; bestT = l.P[j - 1].t + (l.P[j].t - l.P[j - 1].t) * u; }
            }
            if (best > 1.5 * Geo2.MPerNm) continue;
            var lp = l.PosAt(fp.t) ?? (fp.t > l.ThrT ? l.P[^1].p : (V2?)null);
            if (lp is not { } lpos) return;
            acc.JoinNm.Add(fp.dtg);
            acc.JoinGapNm.Add((fp.p - lpos).Length / Geo2.MPerNm);
            if (!double.IsNaN(bestT)) acc.JoinGapSec.Add(fp.t - bestT);
            return;
        }
    }

    private static double Pc(List<double> v, double p)
    {
        if (v.Count == 0) return double.NaN;
        var s = v.OrderBy(x => x).ToList();
        return Math.Round(s[Math.Clamp((int)Math.Round((s.Count - 1) * p / 100), 0, s.Count - 1)], 1);
    }
}
