using Laia.Common.Airports;

namespace Laia.Server.TrafficCore;

/// <summary>
/// The cone rule by procedure (user, 1 Jan: "must stay in cone for assigned SID/STAR and Runway combination?"): an aircraft is held to where real flights on
/// its own SID or STAR, to or from its own runway, fly — not to where any real flight off that runway does. No real ones on a
/// SID off its runway: a runway in use where there are (DepartureRunwayFor), else the SID as charted.
/// </summary>
public sealed partial class TrafficWorld
{
    private readonly object _sidTrGate = new();
    private Dictionary<(string rwy, string sid), List<List<V2>>>? _sidTr; private object? _sidTrFor;

    /// <summary>The real departures off a runway that flew a SID (told by its fixes, RealSidOf).</summary>
    private List<List<V2>> SidTracks(string rwy, string sid)
    {
        if (Learned is not { } lp) return new();
        lock (_sidTrGate)
        {
            if (_sidTr is null || !ReferenceEquals(_sidTrFor, lp))
            {
                var d = new Dictionary<(string, string), List<List<V2>>>();
                foreach (var smp in lp.Samples.Where(x => x.Kind == "departure" && x.Points.Count >= 4))
                {
                    if (Apt.Ends.FirstOrDefault(e => e.Ident == smp.Runway) is not { } end) continue;
                    var t = smp.Points.Where(q => q.Length >= 2).Select(q => Apt.Map.ToXY(q[0], q[1])).ToList();
                    if (t[^1].Length < 10 * Geo2.MPerNm || LoopGuard.Turning(t) >= 300) continue;   // never one that came round (KLAX KYLOW1 off 24L)
                    var s = RealSidOf(t, end);
                    if (s is "?" or "vectors") continue;
                    var k = (smp.Runway, AirportRules.Base(s));
                    if (!d.TryGetValue(k, out var l)) d[k] = l = new();
                    l.Add(t);
                }
                _sidTr = d; _sidTrFor = lp;
            }
            return _sidTr.GetValueOrDefault((rwy, AirportRules.Base(sid))) ?? new();
        }
    }

    /// <summary>How many real departures on this flight's SID used a runway.</summary>
    internal int SidUse(Flight f, RunwayEnd rwy) => f.SidPick is { } s ? SidTracks(rwy.Ident, s.p.Name).Count : 0;

    private static double NmTo(V2 p, IReadOnlyList<V2> line)
    {
        var best = double.MaxValue;
        for (var i = 1; i < line.Count; i++) best = Math.Min(best, DistToSegment(p, line[i - 1], line[i]));
        return best / Geo2.MPerNm;
    }

    /// <summary>Those that went on the same way: on its transition too (KLAX KYLOW1 off 24L: the usual real ones left KYLOW another way, and copying them,
    /// then back to its own transition, was a full circle). Where each was last seen, within 6 nm of the way.</summary>
    private static List<List<V2>> SameWayOn(List<List<V2>> tracks, List<AirPoint> pts)
    {
        var way = pts.Select(q => q.P).ToList();
        return way.Count < 2 ? new() : tracks.Where(t => NmTo(t[^1], way) < 6).ToList();
    }

    /// <summary>How many real departures flew this SID off this runway, and the share of a way within 1 nm of one of them (from 1.5 nm along it,
    /// as far out as half of them were seen).</summary>
    private (int n, double inside) SidCone(RunwayEnd rwy, string sid, List<AirPoint> pts)
    {
        var tr = SameWayOn(SidTracks(rwy.Ident, sid), pts);
        if (tr.Count == 0) return (0, double.NaN);
        var nm = Geo2.MPerNm; var reach = tr.Select(t => t[^1].Length).OrderBy(x => x).ElementAt(tr.Count / 2);
        double run = 0; int n = 0, ok = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var d = pts[i].P - pts[i - 1].P; var len = d.Length;
            if (len < 1) continue;
            for (var s = 0.25 * nm; s < len; s += 0.5 * nm)
            {
                var p = pts[i - 1].P + d * (s / len);
                if (run + s < 1.5 * nm) continue;
                if (p.Length > reach) return (tr.Count, n == 0 ? double.NaN : (double)ok / n);
                n++; if (tr.Any(t => NmTo(p, t) < 1)) ok++;
            }
            run += len;
        }
        return (tr.Count, n == 0 ? double.NaN : (double)ok / n);
    }

    /// <summary>The most usual of the real departures on a SID off a runway: the one nearest the rest.</summary>
    private List<V2>? SidTypical(RunwayEnd rwy, string sid, List<AirPoint> pts)
    {
        var tr = SameWayOn(SidTracks(rwy.Ident, sid), pts).TakeLast(40).ToList();
        return tr.Count == 0 ? null : tr.OrderBy(t => tr.Average(o => t.Where((_, i) => i % 3 == 0).Average(q => NmTo(q, o)))).First();
    }

    /// <summary>A SID that names fixes to fly (not a radar-vector one).</summary>
    private static bool NamesFixes(Procedure sid, RunwayEnd rwy) =>
        SidKind((sid.RunwayTransitions.FirstOrDefault(t => t.Name == rwy.Ident)?.Legs ?? new()).Concat(sid.Legs).ToList()) != "vectors";

    /// <summary>How far (nm) a way in misses its STAR's fixes still ahead of it, 35 to 200 nm out (inside that it's vectors, where real flights on every
    /// STAR share the same downwinds and finals): the worst one. 0 when there's none.</summary>
    private double OffItsStar(Flight f, IReadOnlyList<V2> pts)
    {
        if (f.StarPick is not { } sp || pts.Count < 2) return 0;
        var nm = Geo2.MPerNm; var r0 = pts[0].Length; var worst = 0.0;
        foreach (var l in sp.p.Legs)
        {
            if (l.Fix.Length == 0 || Math.Abs(l.Lat) < 0.0001 && Math.Abs(l.Lon) < 0.0001) continue;
            var q = Apt.Map.ToXY(l.Lat, l.Lon);
            if (q.Length < 35 * nm || q.Length > 200 * nm || q.Length > r0 - 8 * nm) continue;
            worst = Math.Max(worst, NmTo(q, pts));
        }
        return worst;
    }
}
