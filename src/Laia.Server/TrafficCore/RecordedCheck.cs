using System.IO.Compression;
using System.Text.Json;
namespace Laia.Server.TrafficCore;

/// <summary>
/// The track recording read back and judged (user, 30 Nov: "track recording need to be part of evals always going
/// forward"): every LAIA arrival and departure in the last three hours' recording that has finished its way in or out,
/// its whole recorded track against real traffic to that runway (TrackShape) — what the map's replay shows, not what
/// LAIA thought it flew. Each flight is judged once. The findings go to the server log, to
/// logs\recorded-check-&lt;date&gt;.txt and into the learning pass's report ("Recorded tracks (live)").
/// </summary>
public static class RecordedCheck
{
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> Recent = new();
    public static int Judged, Flagged;
    private static readonly HashSet<string> Done = new();
    private const double Nm = Geo2.MPerNm;

    private sealed record Pt(double T, double Lat, double Lon, double Alt, string Rwy);

    /// <summary>Judges what's finished in the recording files given (oldest first); returns the findings.</summary>
    public static List<string> Run(IEnumerable<string> files, Func<string, TrafficWorld?> worldFor)
    {
        var tracks = new Dictionary<(string w, string cs, string kind), List<Pt>>();
        var broken = new HashSet<(string, string)>();   // went around or broke off: the loop rule judges those
        foreach (var file in files)
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using Stream s = file.EndsWith(".gz") ? new GZipStream(fs, CompressionMode.Decompress) : fs;
                using var rd = new StreamReader(s);
                string? line;
                while ((line = rd.ReadLine()) is not null)
                {
                    if (line.Length < 10) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        var w = root.GetProperty("w").GetString() ?? "";
                        if (w == "enroute") continue;
                        var t = root.GetProperty("t").GetDouble();
                        if (root.TryGetProperty("e", out var e))
                        {
                            var text = e.GetArrayLength() > 4 ? e[4].GetString() ?? "" : "";
                            if (text.Contains("going around") || text.Contains("breaking off")) broken.Add((w, e[0].GetString() ?? ""));
                            continue;
                        }
                        if (!root.TryGetProperty("f", out var rows)) continue;
                        foreach (var r in rows.EnumerateArray())
                        {
                            var kind = r[2].GetString() ?? "";
                            if (kind is not ("arrival" or "departure")) continue;
                            var key = (w, r[0].GetString() ?? "", kind);
                            if (!tracks.TryGetValue(key, out var l)) tracks[key] = l = new();
                            l.Add(new Pt(t, r[3].GetDouble(), r[4].GetDouble(), r[5].GetDouble(), r[9].GetString() ?? ""));
                        }
                    }
                    catch { /* a line cut off as the hour ended */ }
                }
            }
            catch { /* being compressed or cleaned just now: next time */ }
        }
        var res = new List<string>();
        foreach (var ((w, cs, kind), all) in tracks)
        {
            if (broken.Contains((w, cs))) continue;
            // One flight per stretch with no gap of more than ten minutes (a callsign flies again hours later).
            var parts = new List<List<Pt>> { new() };
            foreach (var p in all.OrderBy(p => p.T))
            {
                if (parts[^1].Count > 0 && p.T - parts[^1][^1].T > 600) parts.Add(new());
                parts[^1].Add(p);
            }
            foreach (var part in parts)
            {
                if (part.Count < 20 || worldFor(w) is not { } world) continue;
                var ident = part.LastOrDefault(p => p.Rwy.Length > 0)?.Rwy ?? "";
                var rwy = world.Apt.Ends.FirstOrDefault(x => x.Ident == ident);
                if (rwy is null) continue;
                var xy = part.Select(p => world.Apt.Map.ToXY(p.Lat, p.Lon)).ToList();
                var elev = world.Apt.ElevationFt;
                bool finished;
                if (kind == "arrival")
                {
                    // To the runway: the last airborne point within 3 nm of the threshold, low.
                    var air = Enumerable.Range(0, part.Count).Where(i => part[i].Alt > elev + 50).ToList();
                    if (air.Count < 20) continue;
                    var li = air[^1];
                    finished = (xy[li] - rwy.Threshold).Length < 3 * Nm && part[li].Alt < elev + 1500;
                    xy = xy.Take(li + 1).ToList();
                }
                else
                {
                    var first = part.FindIndex(p => p.Alt > elev + 300);
                    if (first < 0) continue;
                    xy = xy.Skip(first).ToList();
                    finished = xy.Any(q => (q - rwy.Threshold).Length > TrackShape.RadiusNm * Nm);
                }
                if (!finished) continue;
                var id = $"{w}|{cs}|{kind}|{part[0].T:0}";
                lock (Done) if (!Done.Add(id)) continue;
                if (world.ShapeReference(kind, rwy) is not { } refr) continue;
                Interlocked.Increment(ref Judged);
                var faults = refr.Judge(xy, rwy.Threshold);
                if (faults.Count == 0) continue;
                Interlocked.Increment(ref Flagged);
                var at = DateTimeOffset.FromUnixTimeSeconds((long)part[^1].T).ToLocalTime();
                var line = $"{w} {cs} ({kind} {rwy.Ident}, recorded {at:HH:mm}): {string.Join("; ", faults)}";
                res.Add(line);
                while (Recent.Count > 500) Recent.TryDequeue(out _);
                Recent.Enqueue(line);
            }
        }
        lock (Done) if (Done.Count > 20000) Done.Clear();
        return res;
    }
}
