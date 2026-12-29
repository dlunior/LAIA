using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Laia.Common;
using Laia.Common.Airports;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Keeps LAIA's real timetable (RealTimetable) up to date from the LAIA Collector: the newest 28 days of real flights
/// (each day downloaded once and kept), rebuilt every 6 hours and whenever LAIA Sim's AIG timetable or model catalog
/// changes, then used at every airport where it's good — for that airport's traffic and for the whole sky's flights to
/// and from it (NetworkStore), the AIG timetable everywhere else.
/// </summary>
public sealed class RealTimetableService(SettingsStore settings, NetworkStore network, FlightSource source, WorldAirports world,
    ILogger<RealTimetableService> log) : BackgroundService
{
    private readonly object _gate = new();
    private Dictionary<string, List<ScheduleLeg>> _byAirport = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _good = new(StringComparer.OrdinalIgnoreCase);
    public string Status { get; private set; } = "real timetable: waiting for the LAIA Collector";
    private int _builtFor = -1;
    private int _catalogSig = -1;

    private sealed record LegDay([property: JsonPropertyName("day")] string Day, [property: JsonPropertyName("flights")] int Flights);

    /// <summary>The real timetable for an airport, when it's good there (null: use the AIG timetable).</summary>
    public ScheduleData? For(string icao)
    {
        lock (_gate)
        {
            if (!_good.Contains(icao) || !_byAirport.TryGetValue(icao, out var legs)) return null;
            return new ScheduleData { Airport = icao.ToUpperInvariant(), Source = "ADS-B (LAIA Collector)", Legs = legs.ToList() };
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // The real routes kept from before are read at once, before the traffic starts taking flights over (user, 29 Dec, KMSP:
        // read 45 s after start, 12 take-overs in the first minute had already been given the great circle).
        LoadPairsFromDisk();
        await Task.Delay(TimeSpan.FromSeconds(45), ct).ContinueWith(_ => { });
        var lastPairs = DateTime.MinValue;
        var last = DateTime.MinValue;
        var lastLook = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var sig = source.CatalogSignature;
                // Every 15 minutes, a look at the collector's newest day: a new one (or the first ones, after an update
                // of the collector) is built in at once rather than at the 6-hour rebuild (24 Nov: it waited 6 hours).
                var newDay = false;
                if (DateTime.UtcNow - lastLook > TimeSpan.FromMinutes(15)) { lastLook = DateTime.UtcNow; newDay = await NewestDayAsync(ct) is { } nd && nd != _builtDay; }
                if (newDay || DateTime.UtcNow - lastPairs > TimeSpan.FromHours(3)) { lastPairs = DateTime.UtcNow; await LoadPairsAsync(ct); }
                if (network.AigVersion != _builtFor || sig != _catalogSig || newDay || DateTime.UtcNow - last > TimeSpan.FromHours(6))
                {
                    if (network.AigCount > 0) { await RebuildAsync(ct); _builtFor = network.AigVersion; _catalogSig = sig; last = DateTime.UtcNow; }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Status = "real timetable: " + ex.Message; log.LogWarning("Real timetable failed: {msg}", ex.Message); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch { break; }
        }
    }

    private string? _builtDay;

    /// <summary>The airport pairs' real routes in use (for the control page).</summary>
    public string PairsStatus { get; private set; } = "real routes between airports: waiting for the LAIA Collector";
    private static string PairsFile => Path.Combine(Paths.DataDir, "timetable", "pairs.json.gz");

    private void LoadPairsFromDisk()
    {
        try
        {
            if (!File.Exists(PairsFile)) return;
            var routes = PairRoutes.ReadRoutes(File.ReadAllBytes(PairsFile));
            PairRoutes.Set(routes);
            PairsStatus = $"real routes between airports: {routes.Count:N0} (from the LAIA Collector, kept from before)";
        }
        catch (Exception ex) { log.LogInformation("Real routes on file couldn't be read: {msg}", ex.Message); }
    }

    /// <summary>
    /// The airport pairs' real routes from the LAIA Collector (user, 9 Dec: the whole sky flies the real routes between
    /// city pairs, with their real altitudes), kept on disk. An older collector without them is noted.
    /// </summary>
    private async Task LoadPairsAsync(CancellationToken ct)
    {
        var src = Source();
        if (src.Equals("off", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Server");
            using var r = await http.GetAsync($"{src}/api/pairs", ct);
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                PairsStatus = PairRoutes.Count > 0 ? PairsStatus
                    : "real routes between airports: not built yet — the LAIA Collector on the NAS reads its stored days again for them (it updates itself overnight)";
                return;
            }
            if (!r.IsSuccessStatusCode) return;
            var bytes = await r.Content.ReadAsByteArrayAsync(ct);
            var routes = PairRoutes.ReadRoutes(bytes);
            if (routes.Count == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(PairsFile)!);
            await File.WriteAllBytesAsync(PairsFile + ".tmp", bytes, ct);
            File.Move(PairsFile + ".tmp", PairsFile, true);
            var was = PairRoutes.Count;
            PairRoutes.Set(routes);
            var days = r.Headers.TryGetValues("X-Pairs-Days", out var dv) ? dv.FirstOrDefault()?.Split(',').Length ?? 0 : 0;
            PairsStatus = $"real routes between airports: {routes.Count:N0} from the LAIA Collector ({days} days of real flights)";
            if (was != routes.Count) log.LogInformation("Whole sky: {n:N0} real routes between airports from the LAIA Collector ({d} days of real flights)", routes.Count, days);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogInformation("Real routes between airports couldn't be fetched: {msg}", ex.Message); }
    }

    private string Source()
    {
        var src = (settings.Get("track_source") ?? "").Trim();
        if (src.Length == 0) src = AdsbHistory.DefaultSource;
        return src.TrimEnd('/');
    }

    /// <summary>The collector's newest day with flights (null: none, or it can't be reached); also notes when the
    /// collector is an older version without them (its /api/legdays unknown).</summary>
    private async Task<string?> NewestDayAsync(CancellationToken ct)
    {
        var src = Source();
        if (src.Equals("off", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var r = await http.GetAsync($"{src}/api/legdays", ct);
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                Status = "real timetable: the LAIA Collector on the NAS needs updating — it's an older version without the real flights (Container Manager: stop and clean the laia-collector project, delete its image, build it again)";
                return null;
            }
            if (!r.IsSuccessStatusCode) return null;
            var days = JsonSerializer.Deserialize<List<LegDay>>(await r.Content.ReadAsStringAsync(ct)) ?? new();
            return days.Where(d => d.Flights > 0).Select(d => d.Day).OrderByDescending(d => d, StringComparer.Ordinal).FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    private async Task RebuildAsync(CancellationToken ct)
    {
        var src = (settings.Get("track_source") ?? "").Trim();
        if (src.Length == 0) src = AdsbHistory.DefaultSource;
        if (src.Equals("off", StringComparison.OrdinalIgnoreCase)) { Status = "real timetable: off (no LAIA Collector)"; return; }
        src = src.TrimEnd('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Server");
        List<LegDay> days;
        try { days = JsonSerializer.Deserialize<List<LegDay>>(await http.GetStringAsync($"{src}/api/legdays", ct)) ?? new(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Status = ex.Message.Contains("404") ? "real timetable: the LAIA Collector on the NAS needs updating — it's an older version without the real flights (Container Manager: stop and clean the laia-collector project, delete its image, build it again)"
                : $"real timetable: the LAIA Collector can't be reached ({ex.Message})";
            return;
        }
        days = days.Where(d => d.Flights > 0).OrderByDescending(d => d.Day, StringComparer.Ordinal).Take(28).ToList();
        _builtDay = days.FirstOrDefault()?.Day;
        if (days.Count == 0) { Status = "real timetable: the LAIA Collector has no flights yet (it reads its days again for them first)"; return; }
        var dir = Path.Combine(Paths.DataDir, "timetable");
        Directory.CreateDirectory(dir);
        var all = new List<List<TraceLegs.Leg>>();
        foreach (var d in days)
        {
            var file = Path.Combine(dir, d.Day + ".json.gz");
            byte[] bytes;
            if (File.Exists(file) && new FileInfo(file).Length > 0) bytes = await File.ReadAllBytesAsync(file, ct);
            else { bytes = await http.GetByteArrayAsync($"{src}/api/legs/{d.Day}", ct); await File.WriteAllBytesAsync(file, bytes, ct); }
            using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            using var raw = new MemoryStream();
            await gz.CopyToAsync(raw, ct);
            all.Add(TraceLegs.Read(raw.ToArray()));
        }
        RealFlights.Set(all);
        foreach (var old in Directory.GetFiles(dir, "*.json.gz").Where(f => !days.Any(d => Path.GetFileName(f).StartsWith(d.Day)))) { try { File.Delete(old); } catch { } }
        // What the AIG timetable knows: airframes by registration (exact model, livery, brand), and each callsign's ends.
        var aig = network.AigLegs();
        var byReg = new Dictionary<string, RealTimetable.AigInfo>(StringComparer.OrdinalIgnoreCase);
        var route = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        var aigWeekly = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Whose flight it is, for an operator flying for several airlines (SkyWest: United, Delta, American, Alaska):
        // AIG's brand for the same callsign, else for the operator on that route, else at either airport.
        var brandByCs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var brandCount = new Dictionary<(string op, string key), Dictionary<string, int>>();
        void Count(string op, string key, string brand)
        {
            if (!brandCount.TryGetValue((op, key), out var d)) brandCount[(op, key)] = d = new(StringComparer.OrdinalIgnoreCase);
            d[brand] = d.GetValueOrDefault(brand) + 1;
        }
        foreach (var l in aig)
        {
            if (l.Airline.Length == 3 && l.Operator.Length == 3 && !l.Airline.Equals(l.Operator, StringComparison.OrdinalIgnoreCase))
            {
                brandByCs[l.Callsign] = l.Airline;
                Count(l.Operator, l.Dep + "-" + l.Arr, l.Airline);
                Count(l.Operator, l.Dep, l.Airline); Count(l.Operator, l.Arr, l.Airline);
            }
        }
        string? BrandFor(string cs, string op, string dep, string arr)
        {
            if (brandByCs.TryGetValue(cs, out var b)) return b;
            foreach (var key in new[] { dep + "-" + arr, arr + "-" + dep })
                if (brandCount.TryGetValue((op, key), out var d)) return d.MaxBy(kv => kv.Value).Key;
            var both = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in new[] { dep, arr })
                if (brandCount.TryGetValue((op, key), out var d)) foreach (var (k, v) in d) both[k] = both.GetValueOrDefault(k) + v;
            return both.Count > 0 ? both.MaxBy(kv => kv.Value).Key : null;
        }
        foreach (var l in aig)
        {
            if (l.Reg.Length > 0 && l.Title.Length > 0) byReg[l.Reg] = new RealTimetable.AigInfo(l.Airline, l.Title, l.Operator);
            route[l.Callsign] = (l.Dep, l.Arr);
            aigWeekly[l.Dep] = aigWeekly.GetValueOrDefault(l.Dep) + 1;
            aigWeekly[l.Arr] = aigWeekly.GetValueOrDefault(l.Arr) + 1;
        }
        var res = RealTimetable.Build(all, source.HasLivery, byReg, route, c => world.Find(c) is { } p ? (p.lat, p.lon) : null, BrandFor);
        var good = RealTimetable.GoodAirports(res, c => aigWeekly.GetValueOrDefault(c));
        // Hour by hour against what ADS-B saw (agreed 26 Dec, KLAX: about 21 arrivals an hour planned late afternoon
        // against about 37 real): at each airport using the real timetable, an hour (UTC) with under 80% of the landings
        // or take-offs ADS-B saw there on an average day is topped up with AIG's flights at that airport and hour.
        var realCs = res.Legs.Select(l => l.Callsign).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fillAt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var checkLines = new List<string>();
        var fill = new List<ScheduleLeg>();
        var aigByArr = aig.GroupBy(l => l.Arr, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var aigByDep = aig.GroupBy(l => l.Dep, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var busiest = res.WeeklyAt.Where(kv => good.Contains(kv.Key)).OrderByDescending(kv => kv.Value).Take(15).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var apt in good)
        {
            var parts = new List<string>();
            foreach (var (seenD, keptD, pool, arrSide) in new[] { (res.SeenArr, res.KeptArr, aigByArr, true), (res.SeenDep, res.KeptDep, aigByDep, false) })
            {
                if (!seenD.TryGetValue(apt, out var seenH)) continue;
                var keptH = keptD.GetValueOrDefault(apt) ?? new int[24];
                var shortHours = new List<string>();
                for (var h = 0; h < 24; h++)
                {
                    var realWeek = seenH[h] * 7.0 / res.Days;
                    var need = (int)Math.Round(0.8 * realWeek - keptH[h]);
                    if (realWeek < 7 || need < 1) continue;
                    var got = 0;
                    if (pool.TryGetValue(apt, out var cands))
                        foreach (var l in cands.Where(l => ((arrSide ? l.ArrMin : l.DepMin) % 1440) / 60 == h && !realCs.Contains(l.Callsign)).OrderBy(l => (arrSide ? l.ArrMin : l.DepMin)))
                        {
                            if (got >= need) break;
                            fill.Add(new ScheduleLeg { Airline = l.Airline, Operator = l.Operator, Title = l.Title, Type = l.Type, Reg = l.Reg, Flight = l.Flight, Dep = l.Dep, Arr = l.Arr, DepMin = l.DepMin, ArrMin = l.ArrMin });
                            realCs.Add(l.Callsign); got++;
                        }
                    fillAt[apt] = fillAt.GetValueOrDefault(apt) + got;
                    shortHours.Add($"{h:00}Z {keptH[h] / 7.0:0.#}/{realWeek / 7:0.#} a day{(got > 0 ? $" +{got / 7.0:0.#} AIG" : "")}");
                }
                if (shortHours.Count > 0) parts.Add($"{(arrSide ? "arrivals" : "departures")} short at {string.Join(", ", shortHours)}");
            }
            if (busiest.Contains(apt))
            {
                var rp = res.RepairsAt.GetValueOrDefault(apt);
                checkLines.Add($"{apt}: {res.WeeklyAt.GetValueOrDefault(apt)} a week kept ({rp.joined} joined from two halves, {rp.history} an end from other days, {rp.aig} from AIG's route, {fillAt.GetValueOrDefault(apt)} AIG added for thin hours)" +
                    (parts.Count > 0 ? "; " + string.Join("; ", parts) : "; every hour at 80% or more of what ADS-B saw"));
            }
        }
        res.Legs.AddRange(fill);
        var byAirport = new Dictionary<string, List<ScheduleLeg>>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in res.Legs)
        {
            if (good.Contains(l.Dep)) (byAirport.TryGetValue(l.Dep, out var a) ? a : byAirport[l.Dep] = new()).Add(l);
            if (good.Contains(l.Arr)) (byAirport.TryGetValue(l.Arr, out var b) ? b : byAirport[l.Arr] = new()).Add(l);
        }
        lock (_gate) { _byAirport = byAirport; _good = good; }
        network.ApplyTimetable(good, res.Legs);
        Status = $"real timetable (ADS-B, {days.Count} days to {days[0].Day}): {res.Summary}; used at {good.Count} airports";
        log.LogInformation("{s}", Status);
        var top = byAirport.OrderByDescending(kv => kv.Value.Count).Take(10).Select(kv => $"{kv.Key} {kv.Value.Count} (AIG {aigWeekly.GetValueOrDefault(kv.Key)})");
        log.LogInformation("Real timetable, busiest airports it's used at (flights a week): {t}", string.Join(", ", top));
        log.LogInformation("Real timetable against ADS-B, hour by hour (UTC; timetable/real flights a day): {n} AIG flights a week added for thin hours at {a} airports", fill.Count, fillAt.Count(kv => kv.Value > 0));
        foreach (var line in checkLines) log.LogInformation("Real timetable check, {l}", line);
    }
}
