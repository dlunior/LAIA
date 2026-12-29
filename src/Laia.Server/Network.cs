using Laia.Common.Airports;
using System.Globalization;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Every airport in the world with its position (OurAirports' public data, refreshed monthly), so a flight
/// between any two airports in the AIG schedules can be flown logically. US airports fall back to the FAA
/// runway file when this isn't downloaded yet.
/// </summary>
public sealed class WorldAirports(RunwayDb runways, ILogger<WorldAirports> log)
{
    private const string Url = "https://davidmegginson.github.io/ourairports-data/airports.csv";
    private Dictionary<string, (double lat, double lon, double elevFt)> _byCode = new(StringComparer.OrdinalIgnoreCase);
    public string Status { get; private set; } = "not loaded";
    public int Count => _byCode.Count;
    private static string File_ => Path.Combine(Paths.DataDir, "data", "world-airports.csv");

    public (double lat, double lon, double elevFt)? Find(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        if (_byCode.TryGetValue(code, out var p)) return p;
        var ends = runways.ForAirport(code);
        if (ends is { Count: > 0 }) return (ends.Average(e => e.Lat), ends.Average(e => e.Lon), ends.Average(e => e.ElevationFt));
        return null;
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        if (_byCode.Count == 0 && File.Exists(File_)) Load(File_);
        if (File.Exists(File_) && DateTime.UtcNow - File.GetLastWriteTimeUtc(File_) < TimeSpan.FromDays(30)) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Server");
            log.LogInformation("Downloading world airports {url}", Url);
            var bytes = await http.GetByteArrayAsync(Url, ct);
            await File.WriteAllBytesAsync(File_ + ".tmp", bytes, ct);
            File.Move(File_ + ".tmp", File_, true);
            Load(File_);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("World airports download failed: {msg}", ex.Message);
            if (_byCode.Count == 0) Status = "couldn't download the world airport list: " + ex.Message;
        }
    }

    private void Load(string path)
    {
        try
        {
            var rows = Csv.Read(path).ToList();
            var h = rows[0];
            int iType = Array.IndexOf(h, "type"), iLat = Array.IndexOf(h, "latitude_deg"), iLon = Array.IndexOf(h, "longitude_deg"),
                iEl = Array.IndexOf(h, "elevation_ft"), iIcao = Array.IndexOf(h, "icao_code"), iGps = Array.IndexOf(h, "gps_code"), iId = Array.IndexOf(h, "ident");
            var map = new Dictionary<string, (double, double, double)>(StringComparer.OrdinalIgnoreCase);
            var weak = new Dictionary<string, (double, double, double)>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows.Skip(1))
            {
                if (r.Length <= Math.Max(iGps, iIcao)) continue;
                if (r[iType] is "closed" or "heliport" or "balloonport") continue;
                if (!double.TryParse(r[iLat], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                    !double.TryParse(r[iLon], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)) continue;
                double.TryParse(r[iEl], NumberStyles.Float, CultureInfo.InvariantCulture, out var el);
                var p = (lat, lon, el);
                // The ICAO code wins; GPS code and ident only fill gaps (several small fields can share an ident).
                if (r[iIcao].Length > 0) map[r[iIcao]] = p;
                foreach (var k in new[] { r[iGps], r[iId] })
                    if (k.Length is >= 3 and <= 4 && !weak.ContainsKey(k)) weak[k] = p;
            }
            foreach (var (k, p) in weak) map.TryAdd(k, p);
            _byCode = map;
            Status = $"{map.Count:N0} airports worldwide";
            log.LogInformation("World airports: {n}", map.Count);
        }
        catch (Exception ex) { Status = "couldn't read the world airport list: " + ex.Message; }
    }
}

/// <summary>
/// The whole-sky schedule: every flight in the AIG flight plans (installed models only), sent by LAIA Sim
/// and kept here so it survives restarts. Asked for again once a day so new AIG updates come through.
/// </summary>
public sealed class NetworkStore(WorldAirports world, ILogger<NetworkStore> log)
{
    private readonly object _gate = new();
    private List<NetLeg> _legs = new();
    private DateTime _readUtc = DateTime.MinValue, _askedUtc = DateTime.MinValue;
    private int _locatedWith = -1, _located;
    private static string File_ => Path.Combine(Paths.DataDir, "network.tsv.gz");
    public string Status { get; private set; } = "waiting for the schedules from LAIA Sim";
    public int Count { get { lock (_gate) return _legs.Count; } }

    // The AIG timetable as LAIA Sim sent it, and the real timetable (RealTimetableService) used at the airports where
    // it's good: the whole sky is the AIG flights not touching those airports, plus the real flights that do.
    private List<NetLeg> _aig = new();
    private HashSet<string> _ttGood = new(StringComparer.OrdinalIgnoreCase);
    private List<NetLeg> _ttLegs = new();
    public int AigVersion { get; private set; }
    public int AigCount { get { lock (_gate) return _aig.Count; } }
    public List<NetLeg> AigLegs() { lock (_gate) return _aig.ToList(); }

    private void SetAig(List<NetLeg> legs, DateTime read)
    {
        _aig = legs; AigVersion++;
        _readUtc = read;
        Merge();
    }

    private void Merge()
    {
        _legs = _ttGood.Count == 0 ? _aig
            : _aig.Where(l => !_ttGood.Contains(l.Dep) && !_ttGood.Contains(l.Arr)).Concat(_ttLegs.Where(l => _ttGood.Contains(l.Dep) || _ttGood.Contains(l.Arr))).ToList();
        _locatedWith = -1; _legsVersion++;
    }

    /// <summary>The real timetable, for the whole sky's flights to and from the airports where it's good.</summary>
    public void ApplyTimetable(HashSet<string> good, List<ScheduleLeg> legs)
    {
        var net = legs.Select(l => new NetLeg
        {
            Airline = l.Airline, Operator = l.Operator, Type = l.Type, Reg = l.Reg.Length > 0 ? l.Reg : "X" + l.Callsign, Flight = l.Flight,
            Dep = l.Dep, Arr = l.Arr, Title = l.Title, DepMin = l.DepMin, ArrMin = l.ArrMin,
        }).ToList();
        // The new whole sky is put together and placed before it's swapped in (user, 24 Dec: done while the traffic waited,
        // the next update spent ~0.9 s placing 470,000 flights).
        List<NetLeg> aigNow;
        lock (_gate) aigNow = _aig;
        var merged = good.Count == 0 ? aigNow
            : aigNow.Where(l => !good.Contains(l.Dep) && !good.Contains(l.Arr)).Concat(net.Where(l => good.Contains(l.Dep) || good.Contains(l.Arr))).ToList();
        var worldCount = world.Count;
        var located = NetworkModel.Locate(merged, world.Find);
        lock (_gate)
        {
            _ttGood = good; _ttLegs = net;
            if (ReferenceEquals(aigNow, _aig) && worldCount == world.Count)
            {
                _legs = merged; _legsVersion++;
                _located = located; _locatedWith = worldCount;
                Status = $"{_legs.Count:N0} flights a week, {_located:N0} placeable; {world.Status}";
            }
            else Merge();
            log.LogInformation("Whole sky: {aig:N0} AIG flights a week, {tt:N0} of them replaced by the real timetable's {n:N0} at {g} airports — {all:N0} in all",
                _aig.Count, _aig.Count(l => good.Contains(l.Dep) || good.Contains(l.Arr)), net.Count(l => good.Contains(l.Dep) || good.Contains(l.Arr)), good.Count, _legs.Count);
        }
    }

    public void LoadCache()
    {
        try
        {
            if (!File.Exists(File_)) return;
            using var f = File.OpenRead(File_);
            var (legs, read) = NetworkModel.Parse(f);
            legs = legs.Where(l => !Laia.Server.TrafficCore.TrafficWorld.LeaveOut(l.Airline, l.Operator)).ToList();
            var hash = Fingerprint(legs);
            lock (_gate) { SetAig(legs, read == DateTime.MinValue ? File.GetLastWriteTimeUtc(File_) : read); _aigHash = hash; }
            log.LogInformation("Network schedule from cache: {n} flights a week", legs.Count);
        }
        catch (Exception ex) { log.LogWarning("Network cache unreadable: {msg}", ex.Message); }
    }

    /// <summary>LAIA Sim's upload: the gzipped schedule file.</summary>
    public async Task<int> AddAsync(Stream body, CancellationToken ct, string? simHash = null)
    {
        if (!string.IsNullOrEmpty(simHash)) { lock (_gate) _simHash = simHash; try { File.WriteAllText(File_ + ".sim", simHash); } catch { } }
        using var ms = new MemoryStream();
        await body.CopyToAsync(ms, ct);
        ms.Position = 0;
        var bytes = ms.ToArray();
        var (legs, read) = NetworkModel.Parse(new MemoryStream(bytes));
        legs = legs.Where(l => !Laia.Server.TrafficCore.TrafficWorld.LeaveOut(l.Airline, l.Operator)).ToList();
        if (legs.Count == 0) return 0;
        var stamp = read == DateTime.MinValue ? DateTime.UtcNow : read;
        // The same flights as already loaded (user, 26 Dec, KBOS–KCRW: the daily re-send of an unchanged AIG schedule, then
        // the NUC → NAS → NUC bounce, reloaded 470,000 flights twice for nothing — 440 ms hiccups): only marked fresh.
        var hash = Fingerprint(legs);
        bool same; lock (_gate) same = hash == _aigHash && _aig.Count > 0;
        if (same)
        {
            lock (_gate) if (stamp > _readUtc) _readUtc = stamp;
            try { if (File.Exists(File_) && stamp > File.GetLastWriteTimeUtc(File_)) File.SetLastWriteTimeUtc(File_, stamp); } catch { }
            log.LogInformation("Network schedule received: unchanged ({n} flights a week) — kept as it is, marked fresh (read {at:yyyy-MM-dd HH:mm}Z)", legs.Count, stamp);
            return legs.Count;
        }
        lock (_gate) { SetAig(legs, stamp); _aigHash = hash; }
        // Saved with the date LAIA Sim read it, not today's: passed between the boxes it keeps that date, so the Hub's copy
        // never looks newer than World's own and bounces back.
        try { Directory.CreateDirectory(Paths.DataDir); await File.WriteAllBytesAsync(File_, bytes, ct); File.SetLastWriteTimeUtc(File_, stamp); } catch { }
        log.LogInformation("Network schedule received: {n} flights a week ({kb:N0} kB)", legs.Count, bytes.Length / 1024);
        return legs.Count;
    }

    /// <summary>LAIA Sim's word that its AIG schedule is the same as the one it last sent (its own fingerprint of what it
    /// read): only marked fresh, nothing sent or reloaded. False when this box has a different one (then it's sent).</summary>
    public bool MarkFresh(string simHash)
    {
        lock (_gate)
        {
            if (_simHash.Length == 0) try { if (File.Exists(File_ + ".sim")) _simHash = File.ReadAllText(File_ + ".sim").Trim(); } catch { }
            if (_aig.Count == 0 || simHash.Length == 0 || simHash != _simHash) return false;
            _readUtc = DateTime.UtcNow;
        }
        log.LogInformation("Network schedule: LAIA Sim's AIG files unchanged — kept as it is, marked fresh");
        return true;
    }
    public string AigHash { get { lock (_gate) return _aigHash; } }
    private string _aigHash = "", _simHash = "";

    /// <summary>The flights' fingerprint (what they are, not when they were read).</summary>
    public static string Fingerprint(IEnumerable<NetLeg> legs)
    {
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var l in legs)
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes($"{l.Airline}\t{l.Operator}\t{l.Type}\t{l.Reg}\t{l.Flight}\t{l.Dep}\t{l.Arr}\t{l.DepMin}\t{l.ArrMin}\t{l.Title}\n"));
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    /// <summary>True when the server should ask LAIA Sim for the schedules (none yet, or a day old), at most every 15 minutes.</summary>
    public bool Wanted()
    {
        lock (_gate)
        {
            if (_legs.Count > 0 && DateTime.UtcNow - _readUtc < TimeSpan.FromHours(24)) return false;
            if (DateTime.UtcNow - _askedUtc < TimeSpan.FromMinutes(15)) return false;
            _askedUtc = DateTime.UtcNow;
            return true;
        }
    }

    private void EnsureLocated()
    {
        if (_locatedWith == world.Count) return;
        _located = NetworkModel.Locate(_legs, world.Find);
        _locatedWith = world.Count;
        var missing = _legs.Where(l => !l.Located).SelectMany(l => new[] { l.Dep, l.Arr }).Where(a => world.Find(a) is null).Distinct().Take(8).ToList();
        Status = $"{_legs.Count:N0} flights a week, {_located:N0} placeable" + (missing.Count > 0 ? $" (unknown airports: {string.Join(", ", missing)})" : "") + $"; {world.Status}";
    }

    private int _routedFor = -1, _legsVersion;
    public string RouteStatus { get; private set; } = "";

    /// <summary>
    /// Real routes for the whole sky (user, 18 Nov: "would adding the real world routes to our sim traffic help?" —
    /// "yes"): each flight between a pair in the FAA's preferred routes flies that route — its fixes and airways
    /// expanded from the FAA's data — instead of the great circle (SIDs and STARs are left to the airports LAIA runs,
    /// which put their own flights on them). A route that comes out more than half as long again as the great circle
    /// (a name placed in the wrong part of the country) is not used. Once per schedule.
    /// </summary>
    private int _pairsFor = -1;
    public void ApplyRoutes(PreferredRoutes pr, TrafficCore.NavDb nav)
    {
        // Worked out without holding the schedule (or the traffic) while it runs (user, 24 Dec: inside the traffic update, every
        // 3 hours, it froze all the traffic for 2.1–2.4 s); each flight's new route is swapped in whole.
        List<NetLeg> legsNow;
        lock (_gate)
        {
            EnsureLocated();
            if (_routedFor == _legsVersion && _pairsFor == TrafficCore.PairRoutes.Version) return;
            _routedFor = _legsVersion; _pairsFor = TrafficCore.PairRoutes.Version;
            legsNow = _legs;
        }
        {
            var cache = new Dictionary<(string, string, bool), List<(double lat, double lon)>?>();
            int routed = 0, pairs = 0, real = 0, realPairs = 0, streams = 0, streamPairs = 0;
            foreach (var l in legsNow)
            {
                if (!l.Located || l.DistNm < 80) continue;
                var jet = TrafficCore.Perf.For(l.Type).Family != "turboprop";
                // The real route real flights between these airports fly (the LAIA Collector's ADS-B), first; the FAA's
                // preferred route where there's none; else the great circle. The ends near the airports are left to them
                // (their SIDs, STARs and vectors), as with the preferred routes.
                if (jet && TrafficCore.PairRoutes.Get(l.Dep, l.Arr) is { } pr0)
                {
                    var rp = new List<(double lat, double lon)> { (l.DepLat, l.DepLon) };
                    for (var i = 0; i < pr0.Lat.Length; i++)
                        if (Geo2.DistanceNm(pr0.Lat[i], pr0.Lon[i], l.DepLat, l.DepLon) > 15 && Geo2.DistanceNm(pr0.Lat[i], pr0.Lon[i], l.ArrLat, l.ArrLon) > 15)
                            rp.Add((pr0.Lat[i], pr0.Lon[i]));
                    rp.Add((l.ArrLat, l.ArrLon));
                    if (rp.Count > 2)
                    {
                        if (!cache.ContainsKey((l.Dep, l.Arr, true))) { cache[(l.Dep, l.Arr, true)] = rp; realPairs++; }
                        l.SetRoute(rp, $"real flights ({pr0.Flights})");
                        real++; routed++;
                        continue;
                    }
                }
                // No real route of its own: the real streams out of its origin and into its destination in its direction
                // (PairRoutes.Streams — checked against real flights), the great circle across the middle (user, 29 Dec).
                if (jet && TrafficCore.PairRoutes.Streams(l.Dep, l.Arr, l.DepLat, l.DepLon, l.ArrLat, l.ArrLon) is { Count: > 2 } sp)
                {
                    var rs = new List<(double lat, double lon)> { (l.DepLat, l.DepLon) };
                    rs.AddRange(sp.Where(q => Geo2.DistanceNm(q.lat, q.lon, l.DepLat, l.DepLon) > 15 && Geo2.DistanceNm(q.lat, q.lon, l.ArrLat, l.ArrLon) > 15));
                    rs.Add((l.ArrLat, l.ArrLon));
                    if (rs.Count > 2)
                    {
                        if (!cache.ContainsKey((l.Dep, l.Arr, true))) { cache[(l.Dep, l.Arr, true)] = rs; streamPairs++; }
                        l.SetRoute(rs, "real streams");
                        streams++; routed++;
                        continue;
                    }
                }
                var key = (l.Dep, l.Arr, jet);
                if (!cache.TryGetValue(key, out var pts))
                {
                    pts = null;
                    if (pr.RouteTokens(l.Dep, l.Arr, jet) is { Length: > 0 } toks)
                    {
                        var exp = nav.Expand(toks, l.DepLat, l.DepLon)
                            .Where(p => Geo2.DistanceNm(p.lat, p.lon, l.DepLat, l.DepLon) > 15 && Geo2.DistanceNm(p.lat, p.lon, l.ArrLat, l.ArrLon) > 15)
                            .Select(p => (p.lat, p.lon)).ToList();
                        if (exp.Count > 0)
                        {
                            var all = new List<(double lat, double lon)> { (l.DepLat, l.DepLon) };
                            all.AddRange(exp);
                            all.Add((l.ArrLat, l.ArrLon));
                            double len = 0;
                            for (var i = 1; i < all.Count; i++) len += Geo2.DistanceNm(all[i - 1].lat, all[i - 1].lon, all[i].lat, all[i].lon);
                            if (len <= 1.5 * l.DistNm + 50) { pts = all; pairs++; }
                        }
                    }
                    cache[key] = pts;
                }
                if (pts is not null) { l.SetRoute(pts, "preferred"); routed++; }
            }
            RouteStatus = $"{real:N0} flights a week fly the real route between their airports ({realPairs:N0} pairs, from ADS-B); {streams:N0} the real streams out of and into their airports ({streamPairs:N0} pairs with no real route of their own); {routed - real - streams:N0} their FAA preferred route ({pairs:N0} pairs)";
            log.LogInformation("Whole sky: {s}", RouteStatus);
        }
    }

    /// <summary>The week's flights to an airport.</summary>
    public List<NetLeg> ArrivingAt(string icao)
    {
        lock (_gate)
        {
            EnsureLocated();
            if (_arrCache.TryGetValue(icao, out var c) && ReferenceEquals(c.legs, _legs)) return c.list;
            var list = _legs.Where(l => l.Located && l.Arr.Equals(icao, StringComparison.OrdinalIgnoreCase)).ToList();
            _arrCache[icao] = (_legs, list);
            return list;
        }
    }
    private readonly Dictionary<string, (List<NetLeg> legs, List<NetLeg> list)> _arrCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The user's own flight (SimBrief callsign, origin, destination): the whole sky never flies its copy (user,
    /// 14 Dec: "if a human user flies an identical callsign and city pairing to one of LAIA's AI aircraft, the user
    /// aircraft stays, the AI one is removed").</summary>
    public (string cs, string dep, string arr)? UserFlight { get; set; }
    /// <summary>Release D2b: every pilot's flight (the same rule for each of them).</summary>
    public volatile List<(string cs, string dep, string arr)> PilotFlights = new();
    private bool IsUsers(NetLeg l) => UserFlight is { } u && Same(l, u) || PilotFlights.Any(u2 => Same(l, u2));
    private static bool Same(NetLeg l, (string cs, string dep, string arr) u) => l.Flight.Equals(u.cs, StringComparison.OrdinalIgnoreCase)
        && l.Dep.Equals(u.dep, StringComparison.OrdinalIgnoreCase) && l.Arr.Equals(u.arr, StringComparison.OrdinalIgnoreCase);

    /// <summary>Flights in the air now within a radius, nearest first, leaving out the airports run in detail.</summary>
    public List<NetPos> Around(double weekMin, double lat, double lon, double radiusNm, ICollection<string> excludeRegs, int max = 1500)
    {
        lock (_gate)
        {
            EnsureLocated();
            var list = new List<(NetPos p, double d)>();
            foreach (var l in _legs)
            {
                if (!l.Located || (l.Reg.Length > 0 && excludeRegs.Contains(l.Reg)) || IsUsers(l)) continue;
                if (radiusNm < 1500 && !l.MaybeNear(lat, lon, radiusNm)) continue;
                var p = NetworkModel.At(l, weekMin);
                if (p is null) continue;
                var d = Geo2.DistanceNm(lat, lon, p.Lat, p.Lon);
                if (d <= radiusNm) list.Add((p, d));
            }
            return list.OrderBy(x => x.d).Take(max).Select(x => x.p).ToList();
        }
    }

    /// <summary>Weekly flights (departures plus arrivals) at every airport, counted once per timetable (user, 26 Dec,
    /// KBOS–KCRW: "airport check" took ~140 ms every 2 minutes — picking the neighbours counted the ~470,000 weekly
    /// flights 5 times over). Call inside the lock.</summary>
    private Dictionary<string, int> Counts()
    {
        if (ReferenceEquals(_countsFor, _legs)) return _counts;
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in _legs)
        {
            counts[l.Dep] = counts.GetValueOrDefault(l.Dep) + 1;
            counts[l.Arr] = counts.GetValueOrDefault(l.Arr) + 1;
        }
        _counts = counts; _countsFor = _legs;
        return counts;
    }
    private Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private List<NetLeg>? _countsFor;

    /// <summary>Airports within a radius with at least this many scheduled flights a week, busiest first.</summary>
    public List<string> BusyAirportsNear(double lat, double lon, double radiusNm, int minWeekly, string except)
    {
        lock (_gate)
        {
            var counts = Counts();
            return counts.Where(kv => kv.Value >= minWeekly && !kv.Key.Equals(except, StringComparison.OrdinalIgnoreCase))
                .Select(kv => (kv.Key, kv.Value, p: world.Find(kv.Key)))
                .Where(x => x.p is { } p && Geo2.DistanceNm(lat, lon, p.lat, p.lon) <= radiusNm)
                .OrderByDescending(x => x.Value).Select(x => x.Key).ToList();
        }
    }

    /// <summary>Of these airports, those with at least this many scheduled flights a week, busiest first.</summary>
    /// <summary>Weekly flights (departures plus arrivals) at each of these airports in the installed schedules.</summary>
    public Dictionary<string, int> WeeklyCounts(IEnumerable<string> icaos)
    {
        var want = new HashSet<string>(icaos, StringComparer.OrdinalIgnoreCase);
        lock (_gate) { var all = Counts(); return want.ToDictionary(i => i, i => all.GetValueOrDefault(i), StringComparer.OrdinalIgnoreCase); }
    }

    public List<string> BusyAmong(IEnumerable<string> icaos, int minWeekly)
    {
        var want = new HashSet<string>(icaos, StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            var all = Counts();
            return want.Select(i => new KeyValuePair<string, int>(i, all.GetValueOrDefault(i))).Where(kv => kv.Value >= minWeekly).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
        }
    }

    public int AirborneNow(double weekMin)
    {
        lock (_gate)
        {
            EnsureLocated();
            var n = 0;
            foreach (var l in _legs) if (l.Located && NetworkModel.At(l, weekMin) is not null) n++;
            return n;
        }
    }

    public NetLeg? Find(string id)
    {
        lock (_gate) return _legs.FirstOrDefault(l => l.Id == id);
    }

    /// <summary>
    /// An airport's departure that has climbed out, carried on by the whole sky from where it really is (5 Dec, MDPC:
    /// DAL1919 left the airport 25 nm out at 8,800 ft and vanished — its whole-sky flight ran on the schedule's times,
    /// somewhere else): its leg's timing moved so that it is there now. Returns how far off the best fit is (nm), or
    /// null when the whole sky hasn't that flight.
    /// </summary>
    /// <summary>How far the whole sky's flight of this callsign from this airport would be from here at its best fit
    /// (nm), without changing anything; null when the whole sky hasn't it.</summary>
    public double? FitNm(string callsign, string dep, double lat, double lon, double weekMin)
    {
        lock (_gate)
        {
            double? best = null;
            foreach (var l in _legs)
            {
                if (!l.Located || l.Callsign != callsign || !l.Dep.Equals(dep, StringComparison.OrdinalIgnoreCase)) continue;
                var keep = l.AdoptMin; var keepClock = l.AdoptClock;
                l.AdoptClock = double.NaN;
                for (var lag = -360.0; lag <= 360; lag += 1)
                {
                    l.AdoptMin = lag;
                    if (NetworkModel.At(l, weekMin) is not { } p) continue;
                    var d = Geo2.DistanceNm(lat, lon, p.Lat, p.Lon);
                    if (best is null || d < best) best = d;
                }
                l.AdoptMin = keep; l.AdoptClock = keepClock;
            }
            return best;
        }
    }

    private const double AdoptNm = Laia.Server.TrafficCore.TrafficWorld.HandOffAdoptNm;

    public double? Adopt(string callsign, string dep, double lat, double lon, double weekMin, double altFt = double.NaN)
    {
        lock (_gate)
        {
            double? best = null;
            foreach (var l in _legs)
            {
                if (!l.Located || l.Callsign != callsign || !l.Dep.Equals(dep, StringComparison.OrdinalIgnoreCase)) continue;
                var keep = l.AdoptMin; double bestLag = keep, bestD = double.MaxValue;
                for (var lag = -360.0; lag <= 360; lag += 0.25)
                {
                    l.AdoptMin = lag;
                    if (NetworkModel.At(l, weekMin) is not { } p) continue;
                    var d = Geo2.DistanceNm(lat, lon, p.Lat, p.Lon);
                    if (d < bestD) { bestD = d; bestLag = lag; }
                }
                // Up to AdoptNm off (user, 13 Dec, KSEA: DAL2635 climbed out south on the real HAROB6, its whole-sky
                // flight's way was 26 nm west, the hand-off was refused — and the whole sky's own copy later took off
                // from KSEA a second time): taken on from where it really is, the difference eased out over about a
                // minute per nm (at most half an hour).
                l.AdoptMin = bestD < AdoptNm ? bestLag : keep;
                if (bestD < AdoptNm)
                {
                    // Carried on from exactly where it was: the schedule's place then, and the difference eased out.
                    l.AdoptClock = double.NaN;
                    if (NetworkModel.At(l, weekMin) is { } p0)
                    {
                        l.AdoptDLat = lat - p0.Lat; l.AdoptDLon = lon - p0.Lon;
                        l.AdoptBlendMin = Math.Clamp(bestD, 2, 30);
                        l.AdoptAlt = double.IsNaN(altFt) ? p0.AltFt : altFt;
                        l.AdoptClock = weekMin;
                    }
                }
                // A flight that couldn't be placed at any time (not flying then): not a distance (9 Dec: logged as
                // "1.8E+308 nm away").
                if (bestD < double.MaxValue && (best is null || bestD < best)) best = bestD;
            }
            return best;
        }
    }
}

public sealed class NetworkUpdater(WorldAirports world, NetworkStore net) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        net.LoadCache();
        await Task.Delay(TimeSpan.FromSeconds(30), ct).ContinueWith(_ => { });
        while (!ct.IsCancellationRequested)
        {
            try { await world.RefreshAsync(ct); } catch (OperationCanceledException) { break; } catch { }
            try { await Task.Delay(world.Count > 0 ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(10), ct); } catch { break; }
        }
    }
}
