using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Laia.Server.TrafficCore;

/// <summary>
/// A flight test (agreed 28 Dec, after ATL–LAX: "your flights become permanent tests"): one of the pilot's real flights
/// into an airport, taken from LAIA's own recording (the tracks every World writes every 5 s), so it can be flown again
/// offline on the Learning PC — the pilot along their recorded track, LAIA's traffic brought in where and when it really
/// was — and LAIA's decisions checked (<see cref="FlightChecks"/>). Kept on the Learning PC only (decided 28 Dec: the
/// airport files come from the pilot's scenery, so nothing of it goes to GitHub).
/// </summary>
public sealed class FlightCase
{
    public string Name { get; set; } = "";
    public string Airport { get; set; } = "";
    public string UserCallsign { get; set; } = "";
    public string UserType { get; set; } = "";
    /// <summary>A flight out (starts at the gate) rather than in.</summary>
    public bool Outbound { get; set; }
    /// <summary>The STAR in the pilot's SimBrief plan (from World's log), if known.</summary>
    public string? UserStar { get; set; }
    /// <summary>Where the pilot parked at the end (flight in) or started from (flight out): the stand nearest, if any.</summary>
    public string? UserGate { get; set; }
    public double WindFrom { get; set; }
    public double WindKt { get; set; }
    public List<string> ArrRunways { get; set; } = new();
    public List<string> DepRunways { get; set; } = new();
    /// <summary>First and last time (unix seconds) of the case.</summary>
    public double StartT { get; set; }
    public double EndT { get; set; }
    public List<CasePoint> User { get; set; } = new();
    public List<CaseAircraft> Traffic { get; set; } = new();

    /// <summary>How far he turned one way in the air, within 60 nm of where the flight was lowest (degrees).</summary>
    public double UserTurning()
    {
        var air = User.Where(p => !p.OnGround).ToList();
        if (air.Count < 5) return 0;
        var home = air.MinBy(p => p.AltFt)!; var cos = Math.Cos(home.Lat * Math.PI / 180);
        return LoopGuard.Turning(air.Select(p => new V2((p.Lon - home.Lon) * 60 * cos * Geo2.MPerNm, (p.Lat - home.Lat) * 60 * Geo2.MPerNm)).Where(q => q.Length < 60 * Geo2.MPerNm));
    }

    /// <summary>He flew a full circle himself: not a flight to test or learn from (user, 31 Dec: "I wouldn't use any flight of mine where I had to do a loop").</summary>
    [JsonIgnore] public bool UserFlewALoop => UserTurning() >= LoopGuard.Circle;

    [JsonIgnore] public double Minutes => (EndT - StartT) / 60;

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = false, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static FlightCase? FromJson(string json) { try { return JsonSerializer.Deserialize<FlightCase>(json, Json); } catch { return null; } }

    /// <summary>
    /// The pilot's flights into an airport found in a recording (the lines of tracks-*.jsonl, in time order): each a stretch
    /// where the pilot's row ("CALLSIGN (you)") is in that airport's frames, airborne at first, ending when they've stood
    /// still on the ground for a minute (parked) or the recording ends. Shorter than 10 minutes, or never airborne there:
    /// not a flight in.
    /// </summary>
    public static List<FlightCase> FromRecording(IEnumerable<string> lines, Func<string, AirportModel?>? airport = null)
    {
        var frames = new List<(double t, string w, JsonElement f)>();
        foreach (var line in lines)
        {
            // Only the frames with the pilot in them (the rest of the recording isn't part of any case).
            if (line.Length < 10 || !line.Contains("\"f\"") || !line.Contains(" (you)\"", StringComparison.Ordinal)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (!r.TryGetProperty("f", out var f) || !r.TryGetProperty("w", out var w) || !r.TryGetProperty("t", out var t)) continue;
                var ws = w.GetString() ?? "";
                if (ws == "enroute") continue;
                frames.Add((t.GetDouble(), ws, f.Clone()));
            }
            catch { }
        }
        frames.Sort((a, b) => a.t.CompareTo(b.t));
        var res = new List<FlightCase>();
        foreach (var byApt in frames.GroupBy(x => x.w))
        {
            var list = byApt.ToList();
            // Stretches with the pilot present (a gap of 10 minutes ends one).
            var cur = new List<(double t, JsonElement f, JsonElement you)>();
            void Close()
            {
                if (cur.Count > 0 && Build(byApt.Key, cur, airport?.Invoke(byApt.Key)) is { } c) res.Add(c);
                cur = new();
            }
            foreach (var (t, _, f) in list)
            {
                JsonElement? you = null;
                foreach (var row in f.EnumerateArray())
                    if (row.GetArrayLength() >= 9 && (row[0].GetString() ?? "").EndsWith(" (you)", StringComparison.Ordinal)) { you = row; break; }
                if (you is null) continue;
                if (cur.Count > 0 && t - cur[^1].t > 600) Close();
                cur.Add((t, f, you.Value));
            }
            Close();
        }
        return res;
    }

    private static FlightCase? Build(string icao, List<(double t, JsonElement f, JsonElement you)> st, AirportModel? apt)
    {
        static double D(JsonElement e, int i) => e.GetArrayLength() > i && e[i].ValueKind == JsonValueKind.Number ? e[i].GetDouble() : double.NaN;
        static string S(JsonElement e, int i) => e.GetArrayLength() > i && e[i].ValueKind == JsonValueKind.String ? e[i].GetString() ?? "" : "";
        // A flight in: starts airborne, ends parked (a minute on the ground at under 1 kt). A flight out: starts on the
        // ground, ends 10 minutes after take-off (or where the recording of that airport ends).
        int first, end;
        // On the ground at this airport, not at the one he comes from: a destination is prepared before he takes off now (1 Jan: KIND, KIAD
        // and KRSW kept as flights "out" of there, with no traffic in them).
        double Away(int i) => apt is null ? 0 : apt.Map.ToXY(D(st[i].you, 3), D(st[i].you, 4)).Length / Geo2.MPerNm;
        var outbound = S(st[0].you, 8) == "ground" && Away(0) < 10;
        if (outbound)
        {
            first = 0; end = st.Count - 1;
            var off = st.FindIndex(x => S(x.you, 8) == "air");
            if (off < 0) return null;
            for (var i = off; i < st.Count; i++) if (st[i].t - st[off].t >= 600) { end = i; break; }
        }
        else
        {
            // From 300 nm out, as before the destination was prepared early.
            first = -1;
            for (var i = 0; i < st.Count && first < 0; i++) if (S(st[i].you, 8) == "air" && Away(i) < 300) first = i;
            if (first < 0) return null;
            end = st.Count - 1;
            double stillSince = double.NaN;
            var landed = false;
            for (var i = first; i < st.Count; i++)
            {
                var ground = S(st[i].you, 8) == "ground";
                if (ground) landed = true;
                if (landed && ground && D(st[i].you, 6) < 1) { if (double.IsNaN(stillSince)) stillSince = st[i].t; else if (st[i].t - stillSince >= 60) { end = i; break; } }
                else stillSince = double.NaN;
            }
            if (!landed) return null;
        }
        if (st[end].t - st[first].t < 600) return null;
        var you0 = st[first].you;
        var cs = S(you0, 0); cs = cs[..^" (you)".Length];
        var c = new FlightCase
        {
            Airport = icao, UserCallsign = cs, UserType = S(you0, 1), StartT = st[first].t, EndT = st[end].t,
            Name = $"{icao}-{(outbound ? "out" : "in")}-{cs}-{DateTimeOffset.FromUnixTimeSeconds((long)st[end].t).UtcDateTime:yyyyMMdd-HHmm}",
            Outbound = outbound,
        };
        for (var i = first; i <= end; i++)
        {
            var y = st[i].you;
            c.User.Add(new CasePoint(st[i].t, D(y, 3), D(y, 4), D(y, 5), D(y, 6), D(y, 7), S(y, 8) == "ground"));
        }
        // Everyone else: where and when each was first seen in the stretch, and how it was recorded from then on.
        var seen = new Dictionary<string, CaseAircraft>();
        var arr = new HashSet<string>(); var dep = new HashSet<string>();
        for (var i = first; i <= end; i++)
            foreach (var row in st[i].f.EnumerateArray())
            {
                var rcs = S(row, 0);
                if (rcs.Length == 0 || rcs.EndsWith(" (you)", StringComparison.Ordinal)) continue;
                var kind = S(row, 2); var phase = S(row, 8); var rwy = S(row, 9);
                if (kind == "arrival" && rwy.Length > 0) arr.Add(rwy);
                if (kind == "departure" && rwy.Length > 0) dep.Add(rwy);
                if (!seen.TryGetValue(rcs, out var a))
                {
                    a = new CaseAircraft { Callsign = rcs, Type = S(row, 1), Kind = kind, FirstT = st[i].t, Lat = D(row, 3), Lon = D(row, 4), AltFt = D(row, 5),
                        Gs = D(row, 6), Heading = D(row, 7), Phase = phase, Runway = rwy, AtStart = i == first };
                    seen[rcs] = a;
                }
                a.LastT = st[i].t;
            }
        c.Traffic = seen.Values.OrderBy(a => a.FirstT).ToList();
        c.ArrRunways = arr.OrderBy(x => x).ToList(); c.DepRunways = dep.OrderBy(x => x).ToList();
        if (apt is not null && !outbound && c.User[^1].OnGround)
        {
            var p = apt.Map.ToXY(c.User[^1].Lat, c.User[^1].Lon);
            c.UserGate = apt.Spots.Where(s => (s.P - p).Length < s.RadiusM + 15).OrderBy(s => (s.P - p).Length).FirstOrDefault()?.Label;
        }
        if (apt is not null && outbound)
        {
            var p = apt.Map.ToXY(c.User[0].Lat, c.User[0].Lon);
            c.UserGate = apt.Spots.Where(s => (s.P - p).Length < s.RadiusM + 15).OrderBy(s => (s.P - p).Length).FirstOrDefault()?.Label;
        }
        return c;
    }

    /// <summary>The pilot's SimBrief STAR and the airport's METAR wind from World's log lines of that day (best effort).</summary>
    public void FillFromLog(IEnumerable<string> logLines)
    {
        var start = DateTimeOffset.FromUnixTimeSeconds((long)StartT).ToLocalTime().DateTime;
        foreach (var l in logLines)
        {
            if (l.Length < 20) continue;
            // "2026-12-28 12:49:03 INFO SimBriefService: SimBrief plan: DAL1196 KATL-KLAX SID NASSA2 cruise 40000 route … GABBL HLYWD1"
            var i = l.IndexOf("SimBrief plan: " + UserCallsign + " ", StringComparison.Ordinal);
            if (i >= 0 && !Outbound && l.Contains("-" + Airport + " ", StringComparison.Ordinal))
            {
                var route = l.IndexOf(" route ", i, StringComparison.Ordinal);
                if (route > 0) { var last = l[(route + 7)..].Trim().Split(' ').LastOrDefault(); if (last is { Length: >= 4 } && last.Any(char.IsDigit) && char.IsLetter(last[0])) UserStar = last; }
            }
            // "… KLAX prepared in 4 s (…): … METAR wind: 250° at 6 kt …"
            var m = l.IndexOf("METAR wind: ", StringComparison.Ordinal);
            if (m > 0 && l.Contains(" " + Airport + " ", StringComparison.Ordinal) && DateTime.TryParse(l[..19], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) && at <= start.AddMinutes(60))
            {
                var w = l[(m + 12)..];
                var deg = w.IndexOf('°'); var atk = w.IndexOf(" at ", StringComparison.Ordinal); var kt = w.IndexOf(" kt", StringComparison.Ordinal);
                if (deg > 0 && atk > deg && kt > atk
                    && double.TryParse(w[..deg], NumberStyles.Float, CultureInfo.InvariantCulture, out var from)
                    && double.TryParse(w[(atk + 4)..kt], NumberStyles.Float, CultureInfo.InvariantCulture, out var k)) { WindFrom = from; WindKt = k; }
            }
        }
    }
}

/// <summary>A point of the pilot's recorded track (unix seconds, degrees, feet, knots over the ground, degrees).</summary>
public sealed record CasePoint(double T, double Lat, double Lon, double AltFt, double Gs, double Track, bool OnGround);

/// <summary>One of LAIA's aircraft in a flight test: where and when it was first recorded in the stretch, and as what.</summary>
public sealed class CaseAircraft
{
    public string Callsign { get; set; } = "";
    public string Type { get; set; } = "";
    public string Kind { get; set; } = "";
    public double FirstT { get; set; }
    public double LastT { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double AltFt { get; set; }
    public double Gs { get; set; }
    public double Heading { get; set; }
    public string Phase { get; set; } = "";
    public string Runway { get; set; } = "";
    /// <summary>Already there when the case starts (rather than appearing during it).</summary>
    public bool AtStart { get; set; }
}
