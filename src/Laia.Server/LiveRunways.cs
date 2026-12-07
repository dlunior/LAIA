using System.Text.Json;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// The runways an airport is really using right now, seen from live traffic (adsb.lol's free live API, else adsb.fi's, every 2
/// minutes): aircraft established on a runway's final, low and descending, are landing on it; aircraft climbing away
/// off its far end, aligned with it, are departing from it. For airports with no ATIS this ranks above the wind
/// (user rule, 12 Nov — CYWG: the panel showed real traffic on 18 while LAIA used 36).
/// </summary>
public sealed class LiveRunways(ILogger<LiveRunways> log)
{
    private static readonly HttpClient Http = MakeClient();
    private readonly Dictionary<string, List<(DateTime at, string hex, bool landing, string rwy)>> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _asked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _busy = new(StringComparer.OrdinalIgnoreCase);
    public int Calls { get; private set; }
    private readonly Dictionary<string, int> _polls = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many looks at this airport's live traffic have come back (answered or failed).</summary>
    public int Polls(string icao) { lock (_seen) return _polls.GetValueOrDefault(icao); }

    private static HttpClient MakeClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Server");
        return h;
    }

    /// <summary>The landing and departure runways seen in the last 30 minutes (at least two aircraft each, the most used
    /// first; others used at least a quarter as much), or empty lists. Starts a refresh when due.</summary>
    public (List<string> landing, List<string> departing) Get(AirportModel apt)
    {
        lock (_seen)
        {
            if ((!_asked.TryGetValue(apt.Icao, out var at) || DateTime.UtcNow - at > TimeSpan.FromMinutes(2)) && _busy.Add(apt.Icao))
            {
                _asked[apt.Icao] = DateTime.UtcNow;
                _ = Task.Run(() => PollAsync(apt));
            }
            var obs = _seen.GetValueOrDefault(apt.Icao) ?? new();
            obs.RemoveAll(o => DateTime.UtcNow - o.at > TimeSpan.FromMinutes(30));
            List<string> Pick(bool landing)
            {
                var counts = obs.Where(o => o.landing == landing).GroupBy(o => o.rwy).Select(g => (rwy: g.Key, n: g.Select(o => o.hex).Distinct().Count(), last: g.Max(o => o.at)))
                    .Where(x => x.n >= 2).OrderByDescending(x => x.last > DateTime.UtcNow.AddMinutes(-15)).ThenByDescending(x => x.n).ToList();
                if (counts.Count == 0) return new();
                var top = counts[0];
                var topEnd = apt.Ends.FirstOrDefault(e => e.Ident == top.rwy);
                // Others the same way round (parallels), used at least a quarter as much.
                return counts.Where(x => x.rwy == top.rwy || (x.n * 4 >= top.n && topEnd is not null && apt.Ends.FirstOrDefault(e => e.Ident == x.rwy) is { } e2
                        && Math.Abs(Geo2.Diff(e2.Heading, topEnd.Heading)) < 30)).Select(x => x.rwy).ToList();
            }
            return (Pick(true), Pick(false));
        }
    }

    // ---- Sources (user, 7 Dec: "we will need to monitor this adsb.lol blocking and get the .fi backup running") ----
    // adsb.lol first; when it refuses (429 "Too Many Requests" — its limits move with its load) or doesn't answer,
    // adsb.fi's open data (personal, non-commercial use; 1 request a second; credited on the control page and map).
    // A source that refuses is left alone for a while — 2 minutes, doubling to 30 — rather than asked again every 2
    // minutes per airport (refused requests count against the limit, and adsb.fi restricts an address that keeps
    // making them). Every 30 minutes the log says how each source did, so blocking shows up in every review.
    private sealed class Source(string name, string home, Func<double, double, string> url)
    {
        public readonly string Name = name, Home = home;
        public readonly Func<double, double, string> Url = url;
        public DateTime NotBefore = DateTime.MinValue;
        public double BackoffMin;
        public int Ok, Refused, TimedOut, Failed, Skipped;
        public bool Down;
        public DateTime LastCall = DateTime.MinValue;
    }
    private readonly Source[] _sources =
    {
        new("adsb.lol", "https://adsb.lol", (la, lo) => $"https://api.adsb.lol/v2/point/{la:0.0000}/{lo:0.0000}/15"),
        new("adsb.fi", "https://adsb.fi", (la, lo) => $"https://opendata.adsb.fi/api/v2/lat/{la:0.0000}/lon/{lo:0.0000}/dist/15"),
    };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastSummary = DateTime.UtcNow;
    private int _noneAnswered;

    /// <summary>Which source answered last, for the status page ("adsb.lol", "adsb.fi", or "" when none).</summary>
    public string LastSource { get; private set; } = "";

    /// <summary>The live traffic around the airport from the first source that answers, or null.</summary>
    private async Task<string?> FetchAsync(AirportModel apt)
    {
        await _gate.WaitAsync();
        try
        {
            foreach (var src in _sources)
            {
                if (DateTime.UtcNow < src.NotBefore) { src.Skipped++; continue; }
                // At most one request a second to any source.
                var wait = src.LastCall.AddSeconds(1.1) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                src.LastCall = DateTime.UtcNow;
                Calls++;
                try
                {
                    using var resp = await Http.GetAsync(src.Url(apt.Data.Lat, apt.Data.Lon));
                    if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500 || (int)resp.StatusCode == 403)
                    {
                        if ((int)resp.StatusCode == 429) src.Refused++; else src.Failed++;
                        var retry = resp.Headers.RetryAfter?.Delta;
                        BackOff(src, $"{(int)resp.StatusCode} {resp.ReasonPhrase}", retry);
                        continue;
                    }
                    resp.EnsureSuccessStatusCode();
                    var json = await resp.Content.ReadAsStringAsync();
                    src.Ok++;
                    if (src.Down) log.LogInformation("Live traffic: {src} answering again (after {min:0} min backed off)", src.Name, src.BackoffMin);
                    src.Down = false; src.BackoffMin = 0; src.NotBefore = DateTime.MinValue;
                    LastSource = src.Name;
                    return json;
                }
                catch (TaskCanceledException) { src.TimedOut++; BackOff(src, "no answer in 20 s", null); }
                catch (HttpRequestException ex) { src.Failed++; BackOff(src, ex.Message, null); }
            }
            _noneAnswered++;
            LastSource = "";
            return null;
        }
        finally { _gate.Release(); Summary(); }
    }

    private void BackOff(Source src, string why, TimeSpan? retryAfter)
    {
        src.BackoffMin = src.BackoffMin <= 0 ? 2 : Math.Min(30, src.BackoffMin * 2);
        var min = Math.Max(src.BackoffMin, retryAfter?.TotalMinutes ?? 0);
        src.NotBefore = DateTime.UtcNow.AddMinutes(min);
        var other = _sources.FirstOrDefault(o => o != src && DateTime.UtcNow >= o.NotBefore);
        // Once when it starts, and when the wait grows — not a line every 2 minutes per airport.
        if (!src.Down || src.BackoffMin >= 30 && min >= 30)
            log.LogInformation("Live traffic: {src} not answering ({why}) — left alone for {min:0} min{alt}", src.Name, why, min,
                other is not null ? $"; {other.Name} used meanwhile" : "; no other source free, so the learned days and the wind decide meanwhile");
        src.Down = true;
    }

    private void Summary()
    {
        if (DateTime.UtcNow - _lastSummary < TimeSpan.FromMinutes(30)) return;
        _lastSummary = DateTime.UtcNow;
        var parts = _sources.Select(s => $"{s.Name} {s.Ok} answered" + (s.Refused > 0 ? $", {s.Refused} refused (429)" : "") + (s.TimedOut > 0 ? $", {s.TimedOut} timed out" : "")
            + (s.Failed > 0 ? $", {s.Failed} failed" : "") + (s.Skipped > 0 ? $", {s.Skipped} skipped while backed off" : ""));
        if (_sources.Sum(s => s.Ok + s.Refused + s.TimedOut + s.Failed + s.Skipped) > 0)
            log.LogInformation("Live traffic, last 30 min: {parts}; {none} look(s) with no source answering", string.Join("; ", parts), _noneAnswered);
        foreach (var s in _sources) { s.Ok = s.Refused = s.TimedOut = s.Failed = s.Skipped = 0; }
        _noneAnswered = 0;
    }

    private async Task PollAsync(AirportModel apt)
    {
        try
        {
            var json = await FetchAsync(apt);
            if (json is null) return;
            using var doc = JsonDocument.Parse(json);
            // adsb.lol answers with "ac"; adsb.fi with "aircraft" (both the ADSBexchange v2 layout otherwise).
            if (!(doc.RootElement.TryGetProperty("ac", out var acs) && acs.ValueKind == JsonValueKind.Array)
                && !(doc.RootElement.TryGetProperty("aircraft", out acs) && acs.ValueKind == JsonValueKind.Array)) return;
            const double nm = 1852;
            var found = new List<(DateTime, string, bool, string)>();
            foreach (var a in acs.EnumerateArray())
            {
                if (!a.TryGetProperty("lat", out var la) || !a.TryGetProperty("lon", out var lo) || la.ValueKind != JsonValueKind.Number) continue;
                if (!a.TryGetProperty("alt_baro", out var al) || al.ValueKind != JsonValueKind.Number) continue;   // "ground" or missing
                if (!a.TryGetProperty("track", out var tr) || tr.ValueKind != JsonValueKind.Number) continue;
                var alt = al.GetDouble(); var trk = tr.GetDouble();
                var rate = a.TryGetProperty("baro_rate", out var br) && br.ValueKind == JsonValueKind.Number ? br.GetDouble()
                         : a.TryGetProperty("geom_rate", out var gr) && gr.ValueKind == JsonValueKind.Number ? gr.GetDouble() : 0;
                var hex = a.TryGetProperty("hex", out var hx) ? hx.GetString() ?? "" : "";
                // Airline traffic only (6 Dec, KMLB: two trainers in the pattern on 09L, the 6,000 ft runway, turned every
                // LAIA airliner — and the user's expected approach — to it, while real airline arrivals land 09R/27L).
                var cat = a.TryGetProperty("category", out var ca) ? ca.GetString() ?? "" : "";
                var typ = a.TryGetProperty("t", out var ty) ? ty.GetString() ?? "" : "";
                if (!Perf.Airliner(cat, typ)) continue;
                var p = apt.Map.ToXY(la.GetDouble(), lo.GetDouble());
                // The runway it's nearest the line of, among those it fits (close parallels both fit a 0.6 nm corridor:
                // KMLB's 09L and 09R are 420 m apart, and the first one checked had taken it).
                (bool landing, string id, double off)? best = null;
                foreach (var e in apt.Ends)
                {
                    var along = e.Along(p); var off = Math.Abs(e.Offset(p)); var dTrk = Math.Abs(Geo2.Diff(trk, e.Heading));
                    // Landing: on the final within 8 nm, low, not climbing.
                    if (along > -8 * nm && along < 300 && off < 0.6 * nm && dTrk < 15 && alt < apt.ElevationFt + 3000 && rate < 300)
                    { if (best is null || off < best.Value.off) best = (true, e.Ident, off); }
                    // Departing: past the middle of the runway, climbing away aligned with it, within 6 nm of the end.
                    else if (along > e.LengthM * 0.5 && along < e.LengthM + 6 * nm && off < 0.8 * nm && dTrk < 20 && alt < apt.ElevationFt + 5000 && rate > 300)
                    { if (best is null || off < best.Value.off) best = (false, e.Ident, off); }
                }
                if (best is { } b) found.Add((DateTime.UtcNow, hex, b.landing, b.id));
            }
            lock (_seen)
            {
                if (!_seen.TryGetValue(apt.Icao, out var l)) _seen[apt.Icao] = l = new();
                foreach (var f in found) if (!l.Any(o => o.hex == f.Item2 && o.landing == f.Item3 && DateTime.UtcNow - o.at < TimeSpan.FromMinutes(10))) l.Add(f);
            }
        }
        catch (Exception ex) { log.LogInformation("{icao} live traffic ({src}) couldn't be read: {msg}", apt.Icao, LastSource, ex.Message); }
        finally { lock (_seen) { _busy.Remove(apt.Icao); _polls[apt.Icao] = _polls.GetValueOrDefault(apt.Icao) + 1; } }
    }
}
