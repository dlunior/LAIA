using System.Text.Json;
using Laia.Common.Airports;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Airport layouts and procedures read from MSFS by LAIA Sim. Kept on disk (ProgramData\LAIA\airports) so an
/// airport is only read once per simulator; re-read after 28 days in case scenery or navigation data changed.
/// </summary>
public sealed class AirportStore(ILogger<AirportStore> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly Dictionary<string, AirportData> _data = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AirportModel> _models = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;
    private static string Dir => Path.Combine(Paths.DataDir, "airports");

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var file in Directory.GetFiles(Dir, "*.json"))
            {
                try
                {
                    var d = JsonSerializer.Deserialize<AirportData>(File.ReadAllText(file), Json);
                    if (d is not null && d.Icao.Length > 0) _data[d.Icao] = d;
                }
                catch (Exception ex) { log.LogWarning("Couldn't read {file}: {msg}", file, ex.Message); }
            }
            log.LogInformation("Airport layouts on file: {n}", _data.Count);
        }
        catch (Exception ex) { log.LogWarning("Airport folder error: {msg}", ex.Message); }
    }

    public void Add(AirportData d)
    {
        lock (_gate)
        {
            EnsureLoaded();
            d.Icao = d.Icao.Trim().ToUpperInvariant();
            _data[d.Icao] = d;
            _models.Remove(d.Icao);
            _filled.Remove(d.Icao);
            try
            {
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, d.Icao + ".json");
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(d, Json));
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception ex) { log.LogWarning("Couldn't save {icao}: {msg}", d.Icao, ex.Message); }
        }
        var m = Model(d.Icao);
        log.LogInformation("Airport {icao} received from MSFS: {rw} runways, {pk} parking spots ({gates} usable), {tp} taxi points, {sid} SIDs, {star} STARs, {app} approaches; taxi map {cal}",
            d.Icao, d.Runways.Count, d.Parkings.Count, m?.Spots.Count ?? 0, d.Points.Count, d.Departures.Count, d.Arrivals.Count, d.Approaches.Count, m?.Calibration ?? "-");
    }

    /// <summary>Which of these airports still need reading from the simulator.</summary>
    public List<string> Missing(IEnumerable<string> icaos, string simulator)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var list = new List<string>();
            foreach (var i in icaos.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim().ToUpperInvariant()).Distinct())
            {
                if (!_data.TryGetValue(i, out var d) || DateTime.UtcNow - d.ScannedUtc > TimeSpan.FromDays(28) || d.Format < AirportData.CurrentFormat ||
                    (simulator.Length > 0 && d.Simulator.Length > 0 && d.Simulator != simulator))
                    list.Add(i);
            }
            return list;
        }
    }

    /// <summary>An airport's layout as read from the simulator (for a model of its own, away from the live traffic's).</summary>
    public AirportData? Data(string icao) { lock (_gate) { EnsureLoaded(); return _data.GetValueOrDefault(icao.Trim().ToUpperInvariant()); } }

    public AirportModel? Model(string icao)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (_models.TryGetValue(icao, out var m)) return m;
            if (!_data.TryGetValue(icao, out var d)) return null;
            FillFixes(d);
            try { m = new AirportModel(d); }
            catch (Exception ex) { log.LogWarning("Airport {icao} layout couldn't be used: {msg}", icao, ex.Message); return null; }
            _models[icao] = m;
            return m;
        }
    }

    /// <summary>The nearest airport on file with a usable layout, within maxNm of the position.</summary>
    public (AirportModel model, double nm)? Nearest(double lat, double lon, double maxNm, Func<string, bool>? allowed = null)
    {
        List<AirportData> all;
        lock (_gate) { EnsureLoaded(); all = _data.Values.ToList(); }
        (AirportData d, double nm)? best = null;
        foreach (var d in all)
        {
            if (allowed is not null && !allowed(d.Icao)) continue;
            var nm = Geo2.DistanceNm(lat, lon, d.Lat, d.Lon);
            if (nm <= maxNm && (best is null || nm < best.Value.nm)) best = (d, nm);
        }
        if (best is null) return null;
        var m = Model(best.Value.d.Icao);
        return m is null ? null : (m, best.Value.nm);
    }

    public int Count { get { lock (_gate) { EnsureLoaded(); return _data.Count; } } }

    /// <summary>The FAA's fix and navaid positions (NASR), set once they're loaded.</summary>
    public static NavDb? Nav { get; set; }
    private readonly HashSet<string> _filled = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Procedure fixes that MSFS gave no position (9 Dec, KSJC: 43 fixes at 0°/0° — LOUPE, MLPTS, BMRNG … — so LOUPE1's
    /// middle couldn't be flown and the departure was half-flown): filled in place from the FAA's NASR fix and navaid
    /// positions (the nearest of that name within 150 nm of the airport). Checked when an airport is first used and
    /// again once the NASR data has loaded; logged with what's still missing.
    /// </summary>
    internal int FillFixes(AirportData d)
    {
        if (_filled.Contains(d.Icao)) return 0;
        var legs = AllLegs(d).Where(l => l.Fix.Length > 0 && l.Lat == 0 && l.Lon == 0).ToList();
        if (legs.Count == 0) { _filled.Add(d.Icao); return 0; }
        var nav = Nav;
        if (nav is null) { log.LogInformation("{icao}: {n} procedure fixes have no position in the MSFS data ({names}) — filled once the FAA's NASR data is loaded", d.Icao, legs.Select(l => l.Fix).Distinct().Count(), string.Join(", ", legs.Select(l => l.Fix).Distinct().Take(8))); return 0; }
        _filled.Add(d.Icao);
        var got = new List<string>(); var missing = new List<string>();
        foreach (var g in legs.GroupBy(l => l.Fix, StringComparer.OrdinalIgnoreCase))
        {
            if (nav.Point(g.Key, d.Lat, d.Lon) is { } p && Geo2.DistanceNm(d.Lat, d.Lon, p.lat, p.lon) < 150)
            {
                foreach (var l in g) { l.Lat = p.lat; l.Lon = p.lon; }
                got.Add(g.Key);
            }
            else missing.Add(g.Key);
        }
        log.LogInformation("{icao}: {n} procedure fixes had no position in the MSFS data — {got} filled from the FAA's NASR ({gl}){miss}", d.Icao, got.Count + missing.Count, got.Count,
            string.Join(", ", got.Take(10)) + (got.Count > 10 ? " …" : ""), missing.Count == 0 ? "" : $"; still missing: {string.Join(", ", missing)} (procedures using them are flown on the real-data path)");
        return got.Count;
    }

    /// <summary>Every procedure leg of an airport (SIDs, STARs, approaches).</summary>
    internal static IEnumerable<ProcedureLeg> AllLegs(AirportData d)
    {
        foreach (var p in d.Departures.Concat(d.Arrivals))
        {
            foreach (var l in p.Legs) yield return l;
            foreach (var t in p.RunwayTransitions.Concat(p.EnrouteTransitions)) foreach (var l in t.Legs) yield return l;
        }
        foreach (var a in d.Approaches)
        {
            foreach (var l in a.FinalLegs) yield return l;
            foreach (var t in a.Transitions) foreach (var l in t.Legs) yield return l;
        }
    }

    /// <summary>Once NASR has loaded: airports already in use get their missing fixes filled.</summary>
    public void NavLoaded()
    {
        lock (_gate) { EnsureLoaded(); foreach (var d in _data.Values.Where(x => _models.ContainsKey(x.Icao))) FillFixes(d); }
    }
}

/// <summary>Real schedules per airport, sent by LAIA Sim from the AIG flight plans (kept for the session, and on disk).</summary>
public sealed class ScheduleStore(ILogger<ScheduleStore> log)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ScheduleData> _data = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime at, int times)> _asked = new(StringComparer.OrdinalIgnoreCase);

    public void Add(ScheduleData d)
    {
        var cargo = d.Legs.RemoveAll(l => Laia.Server.TrafficCore.TrafficWorld.LeaveOut(l.Airline, l.Operator));
        if (cargo > 0) log.LogInformation("Schedule for {apt}: {n} cargo flights a week left out (passenger jets only for now)", d.Airport, cargo);
        lock (_gate) _data[d.Airport] = d;
        var airlines = d.Legs.GroupBy(l => l.Airline).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key} {g.Count()}");
        log.LogInformation("Schedule for {apt} from {src}: {n} flights a week ({airlines})", d.Airport, d.Source, d.Legs.Count, string.Join(", ", airlines));
    }

    public ScheduleData? Get(string airport) { lock (_gate) return _data.GetValueOrDefault(airport); }

    /// <summary>Airports to ask LAIA Sim for (once per session each).</summary>
    public List<string> Wanted(IEnumerable<string> airports)
    {
        // Asked again every 2 minutes until it arrives (LAIA Sim may have been busy or restarting), up to 5 times.
        lock (_gate) return airports.Where(a => !string.IsNullOrWhiteSpace(a) && !_data.ContainsKey(a) &&
            (!_asked.TryGetValue(a, out var x) || (x.times < 5 && DateTime.UtcNow - x.at > TimeSpan.FromMinutes(2)))).Distinct().ToList();
    }

    public void MarkAsked(IEnumerable<string> airports)
    {
        lock (_gate) foreach (var a in airports) _asked[a] = (DateTime.UtcNow, _asked.GetValueOrDefault(a).times + 1);
    }
}
