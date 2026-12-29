using System.Text.Json;

namespace Laia.Server.TrafficCore;

/// <summary>
/// Saved real tracks (LAIA Collector, 15 Nov): one day of an airport's nearby airline tracks as compact JSON —
/// [[[t, lat, lon, alt|null, track, gps height|null], …], …] (the GPS height since 10 Dec), one inner list per aircraft — and which way that day's landings faced.
/// Shared by the collector on the NAS (which writes them) and LAIA Server (which learns from them).
/// </summary>
public static class TrackStore
{
    /// <summary>What counts as near an airport: within 45 nm and below 18,000 ft above it (the rule learning has always used).</summary>
    public const double RadiusNm = 45, AboveFt = 18000;

    /// <summary>The part of a trace near this airport and low enough to be arriving or departing; null when under 5 points.</summary>
    public static List<TrackPoint>? Near(IReadOnlyList<TrackPoint> pts, double lat, double lon, double elevFt)
    {
        var near = pts.Where(p => (p.AltFt ?? 0) < elevFt + AboveFt && Geo2.DistanceNm(lat, lon, p.Lat, p.Lon) < RadiusNm).ToList();
        return near.Count >= 5 ? near : null;
    }

    /// <summary>One aircraft's track, written as an array of points.</summary>
    public static void Write(Utf8JsonWriter w, IReadOnlyList<TrackPoint> track)
    {
        w.WriteStartArray();
        string? lastCs = null;
        foreach (var p in track)
        {
            w.WriteStartArray();
            w.WriteNumberValue(Math.Round(p.T, 1));
            w.WriteNumberValue(Math.Round(p.Lat, 5));
            w.WriteNumberValue(Math.Round(p.Lon, 5));
            if (p.AltFt is { } a) w.WriteNumberValue(Math.Round(a)); else w.WriteNullValue();
            w.WriteNumberValue(Math.Round(p.Track));
            if (p.GeomFt is { } g) w.WriteNumberValue(Math.Round(g)); else w.WriteNullValue();   // GPS height (10 Dec), null if none
            // The callsign (26 Dec: runway choice by airline), written where it starts or changes only.
            if (p.Cs is { } cs && cs != lastCs) { w.WriteStringValue(cs); lastCs = cs; }
            w.WriteEndArray();
        }
        w.WriteEndArray();
    }

    /// <summary>A day's tracks, read back.</summary>
    public static List<IReadOnlyList<TrackPoint>> Read(byte[] json)
    {
        var res = new List<IReadOnlyList<TrackPoint>>();
        using var doc = JsonDocument.Parse(json);
        foreach (var tr in doc.RootElement.EnumerateArray())
        {
            var pts = new List<TrackPoint>(tr.GetArrayLength());
            string? cs = null;
            foreach (var p in tr.EnumerateArray())
            {
                if (p.GetArrayLength() < 5) continue;
                double? alt = p[3].ValueKind == JsonValueKind.Number ? p[3].GetDouble() : null;
                double? geom = p.GetArrayLength() >= 6 && p[5].ValueKind == JsonValueKind.Number ? p[5].GetDouble() : null;
                if (p.GetArrayLength() >= 7 && p[6].ValueKind == JsonValueKind.String) cs = p[6].GetString();
                pts.Add(new TrackPoint(p[0].GetDouble(), p[1].GetDouble(), p[2].GetDouble(), alt, p[4].GetDouble(), geom, cs));
            }
            if (pts.Count >= 5) res.Add(pts);
        }
        return res;
    }

    /// <summary>How far out a departure is kept with its destination (user, 12 Dec: "it only needs the first 100 miles or so").</summary>
    public const double DepartureNm = 100;

    /// <summary>
    /// A real departure's first 100 nm with where it was going (user, 12 Dec, KORD 22L: real departures chosen by where
    /// their 45-nm tracks ended sent east-bound flights north-north-west — "look at the airport pair"): from the take-off
    /// until it's first 100 nm from the field, every point at any height. Written as {"to": ICAO or "", "p": [points as
    /// in <see cref="Write"/>]}.
    /// </summary>
    public static void WriteDeparture(Utf8JsonWriter w, string to, IReadOnlyList<TrackPoint> pts)
    {
        w.WriteStartObject();
        w.WriteString("to", to);
        w.WritePropertyName("p");
        Write(w, pts);
        w.WriteEndObject();
    }

    /// <summary>How far out arrivals and departures are kept whole for learning how controllers space streams far out
    /// (user, 28 Dec: "200nm is fine … Are departures included?" — both).</summary>
    public const double LongNm = 200;

    /// <summary>
    /// A real arrival's last 200 nm (kind "A", other = where it came from) or departure's first 200 nm (kind "D", other =
    /// where it went), every point at any height, with the landing or take-off time: {"k", "o", "t", "p": [points as in
    /// <see cref="Write"/>]}.
    /// </summary>
    public static void WriteLong(Utf8JsonWriter w, string kind, string other, double t, IReadOnlyList<TrackPoint> pts)
    {
        w.WriteStartObject();
        w.WriteString("k", kind);
        w.WriteString("o", other);
        w.WriteNumber("t", Math.Round(t, 1));
        w.WritePropertyName("p");
        Write(w, pts);
        w.WriteEndObject();
    }

    /// <summary>A day's long tracks as written by <see cref="WriteLong"/> (an array of them).</summary>
    public static List<(string kind, string other, double t, IReadOnlyList<TrackPoint> pts)> ReadLong(byte[] json)
    {
        var res = new List<(string, string, double, IReadOnlyList<TrackPoint>)>();
        using var doc = JsonDocument.Parse(json);
        foreach (var d in doc.RootElement.EnumerateArray())
        {
            var k = d.TryGetProperty("k", out var kk) && kk.ValueKind == JsonValueKind.String ? kk.GetString() ?? "" : "";
            var o = d.TryGetProperty("o", out var oo) && oo.ValueKind == JsonValueKind.String ? oo.GetString() ?? "" : "";
            var t = d.TryGetProperty("t", out var tt) && tt.ValueKind == JsonValueKind.Number ? tt.GetDouble() : double.NaN;
            if (!d.TryGetProperty("p", out var p) || p.ValueKind != JsonValueKind.Array) continue;
            var pts = new List<TrackPoint>();
            string? cs = null;
            foreach (var q in p.EnumerateArray())
            {
                if (q.GetArrayLength() < 5) continue;
                double? alt = q[3].ValueKind == JsonValueKind.Number ? q[3].GetDouble() : null;
                double? geom = q.GetArrayLength() >= 6 && q[5].ValueKind == JsonValueKind.Number ? q[5].GetDouble() : null;
                if (q.GetArrayLength() >= 7 && q[6].ValueKind == JsonValueKind.String) cs = q[6].GetString();
                pts.Add(new TrackPoint(q[0].GetDouble(), q[1].GetDouble(), q[2].GetDouble(), alt, q[4].GetDouble(), geom, cs));
            }
            if (pts.Count >= 5) res.Add((k, o, t, pts));
        }
        return res;
    }

    /// <summary>A day's departures as written by <see cref="WriteDeparture"/> (an array of them).</summary>
    public static List<(string to, IReadOnlyList<TrackPoint> pts)> ReadDepartures(byte[] json)
    {
        var res = new List<(string, IReadOnlyList<TrackPoint>)>();
        using var doc = JsonDocument.Parse(json);
        foreach (var d in doc.RootElement.EnumerateArray())
        {
            var to = d.TryGetProperty("to", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
            if (!d.TryGetProperty("p", out var p) || p.ValueKind != JsonValueKind.Array) continue;
            var pts = new List<TrackPoint>();
            string? cs = null;
            foreach (var q in p.EnumerateArray())
            {
                if (q.GetArrayLength() < 5) continue;
                double? alt = q[3].ValueKind == JsonValueKind.Number ? q[3].GetDouble() : null;
                double? geom = q.GetArrayLength() >= 6 && q[5].ValueKind == JsonValueKind.Number ? q[5].GetDouble() : null;
                if (q.GetArrayLength() >= 7 && q[6].ValueKind == JsonValueKind.String) cs = q[6].GetString();
                pts.Add(new TrackPoint(q[0].GetDouble(), q[1].GetDouble(), q[2].GetDouble(), alt, q[4].GetDouble(), geom, cs));
            }
            if (pts.Count >= 5) res.Add((to, pts));
        }
        return res;
    }

    /// <summary>
    /// Adds this track's landings to the day's count by direction (true track on final, to the nearest 10°): points 1–6 nm
    /// out, 200–1,500 ft above the field, flying at the airport and coming down. Each approach is counted once — a track
    /// broken by more than 10 minutes is another flight. Departures (flying away) and overflights don't count.
    /// </summary>
    public static void CountLandings(IReadOnlyList<TrackPoint> near, double lat, double lon, double elevFt, Dictionary<int, int> count)
    {
        var final = new List<TrackPoint>();
        void Close()
        {
            if (final.Count >= 3 && (final[0].AltFt ?? 0) > (final[^1].AltFt ?? 0))
            {
                double x = 0, y = 0;
                foreach (var p in final) { x += Math.Sin(p.Track * Math.PI / 180); y += Math.Cos(p.Track * Math.PI / 180); }
                var hdg = (Math.Atan2(x, y) * 180 / Math.PI + 360) % 360;
                var bin = (int)(Math.Round(hdg / 10) * 10) % 360;
                count[bin] = count.GetValueOrDefault(bin) + 1;
            }
            final.Clear();
        }
        double lastT = double.NaN;
        foreach (var p in near)
        {
            if (!double.IsNaN(lastT) && p.T - lastT > 600) Close();
            lastT = p.T;
            if (p.AltFt is not { } alt) continue;
            var above = alt - elevFt;
            if (above < 200 || above > 1500) continue;
            var d = Geo2.DistanceNm(p.Lat, p.Lon, lat, lon);
            if (d < 1 || d > 6) continue;
            if (Math.Abs(Geo2.Diff(p.Track, Geo2.BearingDeg(p.Lat, p.Lon, lat, lon))) > 25) continue;
            final.Add(p);
        }
        Close();
    }

    /// <summary>How many of a day's landings faced within 60° of this heading (true).</summary>
    public static int Facing(IReadOnlyDictionary<int, int>? count, double heading) =>
        count is null ? 0 : count.Where(kv => Math.Abs(Geo2.Diff(kv.Key, heading)) < 60).Sum(kv => kv.Value);
}
