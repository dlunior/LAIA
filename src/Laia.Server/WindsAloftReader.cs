using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Keeps the winds-aloft field (TrafficCore.WindsAloft) up to date once an hour: Open-Meteo's GFS pressure-level winds
/// on a grid over the US (free, no key; 3,000–39,000 ft), else the FD/FB text where it can still be had. The user's own sim wind is added by the traffic
/// engine as they fly.
/// </summary>
public sealed class WindsAloftReader(WorldAirports airports, NasrDb nasr, SettingsStore settings, ILogger<WindsAloftReader> log) : BackgroundService
{
    // region=us: the service lists "all" in its help but no longer accepts it (400 Bad Request from 18 Nov 2026 — every
    // aircraft away from the user then flew the surface wind at every height); "us" is the whole contiguous US set.
    private const string Url = "https://aviationweather.gov/api/data/windtemp?region=us&level=low&fcst=06";
    private DateTime _lastOk = DateTime.UtcNow, _warned = DateTime.MinValue;
    public WindsAloft Field { get; } = new();
    public string Status { get; private set; } = "no forecast yet";

    // The same FD forecast (FD1US1, 6-hour, 3,000–39,000 ft) from three places, in order: aviationweather.gov (which
    // answered 400 to region=all from 18 Nov and still to region=us on 22 Nov), the NWS text server, the NWS API.
    private static readonly (string name, string url)[] Sources =
    {
        ("aviationweather.gov", Url),
        ("NWS (tgftp)", "https://tgftp.nws.noaa.gov/data/raw/fd/fd1us1.txt"),
        ("NWS API", "https://api.weather.gov/products/types/FD1/locations/US1/latest"),
    };

    private async Task<(string text, string from)> FetchAsync(HttpClient http, CancellationToken ct)
    {
        var why = new List<string>();
        foreach (var (name, url) in Sources)
        {
            try
            {
                using var resp = await http.GetAsync(url, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    why.Add($"{name}: {(int)resp.StatusCode} {body.Replace('\n', ' ')[..Math.Min(160, body.Length)]}");
                    continue;
                }
                if (body.TrimStart().StartsWith("{"))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(body);
                    body = doc.RootElement.TryGetProperty("productText", out var pt) ? pt.GetString() ?? "" : "";
                }
                if (WindsAloft.ParseFd(body).Count > 0) return (body, name);
                why.Add($"{name}: nothing readable ({body.Length} characters)");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { why.Add($"{name}: {ex.Message}"); }
        }
        throw new InvalidOperationException(string.Join(" · ", why));
    }

    // Open-Meteo (free, no key): the GFS winds at nine pressure levels, every hour, on a grid over the US and its
    // edges — every 3° of latitude from 24° to 48° N and every 4° of longitude from 125° to 65° W (about 200 nm apart;
    // the field uses the nearest four within 300 nm). The FD text (aviationweather.gov) was discontinued with the NAM
    // model in November 2026 ("Wind/temp tables have been discontinued"), so it's only tried after.
    private static readonly (double lat, double lon)[] Grid =
        Enumerable.Range(0, 9).SelectMany(i => Enumerable.Range(0, 16).Select(j => (24.0 + 3 * i, -125.0 + 4 * j))).ToArray();

    private static string OpenMeteoUrl() =>
        "https://api.open-meteo.com/v1/gfs?latitude=" + string.Join(",", Grid.Select(g => g.lat.ToString(System.Globalization.CultureInfo.InvariantCulture))) +
        "&longitude=" + string.Join(",", Grid.Select(g => g.lon.ToString(System.Globalization.CultureInfo.InvariantCulture))) +
        "&hourly=" + WindsAloft.OpenMeteoHourly() + "&wind_speed_unit=kn&forecast_days=1&timezone=GMT";

    private async Task<(List<WindsAloft.Station> st, string from)?> OpenMeteoAsync(HttpClient http, List<string> why, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(OpenMeteoUrl(), ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) { why.Add($"Open-Meteo: {(int)resp.StatusCode} {body.Replace('\n', ' ')[..Math.Min(160, body.Length)]}"); return null; }
            var st = WindsAloft.ParseOpenMeteo(body, DateTime.UtcNow);
            if (st.Count > 0) return (st, "Open-Meteo GFS");
            why.Add($"Open-Meteo: nothing readable ({body.Length} characters)");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { why.Add($"Open-Meteo: {ex.Message}"); }
        return null;
    }

    /// <summary>When a pilot last flew with this box or asked it where World is (set by the traffic engine and the Hub's
    /// "where is World" answer) — the Hub reads the winds hourly while pilots are about, every 3 hours otherwise.</summary>
    public static DateTime PilotSeenUtc { get; set; } = DateTime.MinValue;
    private static bool PilotsAbout => DateTime.UtcNow - PilotSeenUtc < TimeSpan.FromMinutes(5);

    /// <summary>The forecast for World (GET /api/sync/winds on the Hub).</summary>
    public object? ForWorld()
    {
        var (st, at) = Field.Forecast();
        if (st.Count == 0) return null;
        return new { at, stations = st.Select(x => new { id = x.Id, lat = x.Lat, lon = x.Lon, elev = x.ElevFt, w = x.Winds.Select(v => v is { } q ? new[] { q.X, q.Y } : null) }) };
    }

    private sealed record WStation(string Id, double Lat, double Lon, double Elev, double[]?[] W);
    private sealed record WForecast(DateTime At, List<WStation> Stations);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Server/1.0 (+https://github.com/dlunior/LAIA)");
        if (!ServerRole.IsWorld) await Task.Delay(TimeSpan.FromSeconds(20), ct).ContinueWith(_ => { });
        // LAIA World (user, 25 Dec: the NAS, the NUC and the Learning PC each read Open-Meteo every hour from the one home
        // address, and the NUC was refused for 1–7 hours at a time — traffic away from the pilot flew surface winds): only
        // the Hub reads the forecast; World takes it from the Hub; the Learning PC flies no traffic and needs none.
        if (ServerRole.IsLearning) { Status = "not needed on the Learning PC (it flies no traffic)"; return; }
        if (ServerRole.IsWorld) { await FromHubLoop(http, ct); return; }
        var lastTry = DateTime.MinValue; var wasAbout = false; var refusedUntil = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            // Hourly while pilots are about, every 3 hours otherwise; at once when the first pilot comes along and the
            // forecast is over an hour old; an hour's wait after a refusal (it used to try again every 10 minutes).
            var about = PilotsAbout;
            var age = DateTime.UtcNow - _lastOk;
            var due = DateTime.UtcNow >= refusedUntil && (lastTry == DateTime.MinValue
                || DateTime.UtcNow - lastTry >= (about ? TimeSpan.FromMinutes(60) : TimeSpan.FromHours(3))
                || (about && !wasAbout && age > TimeSpan.FromHours(1)));
            wasAbout = about;
            if (!due) { try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; } continue; }
            lastTry = DateTime.UtcNow;
            var ok = false;
            try
            {
                var why = new List<string>();
                List<WindsAloft.Station> stations;
                string from;
                var unplaced = new List<string>();
                if (await OpenMeteoAsync(http, why, ct) is { } om) (stations, from) = om;
                else
                {
                    string text;
                    try { (text, from) = await FetchAsync(http, ct); }
                    catch (InvalidOperationException ex) { throw new InvalidOperationException(string.Join(" · ", why) + " · " + ex.Message); }
                    var parsed = WindsAloft.ParseFd(text);
                    stations = new List<WindsAloft.Station>();
                    foreach (var (id, winds) in parsed)
                    {
                        var apt = airports.Find("K" + id) ?? airports.Find("P" + id) ?? airports.Find(id);
                        (double lat, double lon)? at = apt is { } a ? (a.lat, a.lon) : nasr.Nav?.Point(id, 39, -98);
                        if (at is not { } p) { unplaced.Add(id); continue; }
                        stations.Add(new WindsAloft.Station(id, p.lat, p.lon, apt?.elevFt ?? 0, winds));
                    }
                }
                if (stations.Count > 0)
                {
                    Field.SetForecast(stations, DateTime.UtcNow);
                    ok = true;
                    Status = $"{stations.Count} stations from {from} (read {DateTime.UtcNow:HH:mm}Z)";
                    log.LogInformation("Winds aloft forecast ({from}): {n} stations{un}", from, stations.Count,
                        unplaced.Count > 0 ? $" ({unplaced.Count} not placed: {string.Join(", ", unplaced.Take(8))})" : "");
                }
                else log.LogInformation("Winds aloft forecast: nothing readable from {from}", from);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogInformation("Winds aloft forecast not read: {msg}", ex.Message); }
            if (ok) _lastOk = DateTime.UtcNow;
            else if (DateTime.UtcNow - _lastOk > TimeSpan.FromHours(1))
            {
                // Not silently: an hour without it is a warning, and the control page says so.
                Status = $"forecast unavailable since {_lastOk:HH:mm}Z — traffic away from you flies the surface wind";
                if (DateTime.UtcNow - _warned > TimeSpan.FromHours(3))
                {
                    _warned = DateTime.UtcNow;
                    log.LogWarning("Winds aloft forecast unavailable for {h:0} h: traffic away from you flies the airports' surface wind at every height", (DateTime.UtcNow - _lastOk).TotalHours);
                }
            }
            if (!ok) refusedUntil = DateTime.UtcNow.AddHours(1);
        }
    }

    /// <summary>World: the forecast from the Hub every 5 minutes; only if the Hub has had none to give for 3 hours does World
    /// read it itself (the last resort), at most hourly.</summary>
    private async Task FromHubLoop(HttpClient http, CancellationToken ct)
    {
        Status = "from the Hub";
        var lastOwn = DateTime.MinValue; var said = false; var ever = false;
        // The last forecast taken, kept on disk (user, 26 Dec, KBOS–KCRW: after World restarted mid-flight its traffic flew
        // the pilot's own wind at every height for 5.5 minutes, until its first 5-minute check with the Hub): loaded at
        // start when under 3 hours old; then the Hub is asked every 30 s until it answers.
        var cache = Path.Combine(Paths.DataDir, "winds-from-hub.json");
        try
        {
            if (File.Exists(cache) && System.Text.Json.JsonSerializer.Deserialize<WForecast>(await File.ReadAllTextAsync(cache, ct), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) is { Stations.Count: > 0 } c
                && DateTime.UtcNow - c.At < TimeSpan.FromHours(3))
            {
                Field.SetForecast(c.Stations.Select(x => new WindsAloft.Station(x.Id, x.Lat, x.Lon, x.Elev, x.W.Select(v => v is { Length: 2 } q ? (V2?)new V2(q[0], q[1]) : null).ToArray())), c.At);
                _lastOk = c.At;
                Status = $"{c.Stations.Count} stations kept from the Hub's last forecast (read {c.At:HH:mm}Z)";
                log.LogInformation("Winds aloft: the Hub's last forecast loaded at start ({n} stations, read {at:HH:mm}Z)", c.Stations.Count, c.At);
            }
        }
        catch (Exception ex) { log.LogDebug("Winds cache: {msg}", ex.Message); }
        while (!ct.IsCancellationRequested)
        {
            var got = false;
            try
            {
                var hub = await LogShipper.FindHub(settings, ct);
                if (hub is not null)
                {
                    var f = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<WForecast>(http, $"{hub.BaseUrl}/api/sync/winds", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web), ct);
                    if (f is { Stations.Count: > 0 } && f.At > Field.ForecastAt)
                    {
                        Field.SetForecast(f.Stations.Select(x => new WindsAloft.Station(x.Id, x.Lat, x.Lon, x.Elev, x.W.Select(v => v is { Length: 2 } q ? (V2?)new V2(q[0], q[1]) : null).ToArray())), f.At);
                        Status = $"{f.Stations.Count} stations from the Hub {hub.Machine} (read {f.At:HH:mm}Z)";
                        if (!said) { said = true; log.LogInformation("Winds aloft: taken from the Hub {m} ({n} stations, read {at:HH:mm}Z) — World doesn't read Open-Meteo itself", hub.Machine, f.Stations.Count, f.At); }
                        try { await File.WriteAllTextAsync(cache, System.Text.Json.JsonSerializer.Serialize(f, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), ct); } catch { }
                    }
                    got = f is { Stations.Count: > 0 };
                    if (got) ever = true;
                    if (got) _lastOk = f!.At > _lastOk ? f.At : _lastOk;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogDebug("Winds from the Hub: {msg}", ex.Message); }
            if (!got && DateTime.UtcNow - _lastOk > TimeSpan.FromHours(3) && DateTime.UtcNow - lastOwn > TimeSpan.FromHours(1))
            {
                lastOwn = DateTime.UtcNow;
                var why = new List<string>();
                if (await OpenMeteoAsync(http, why, ct) is { } om)
                {
                    Field.SetForecast(om.st, DateTime.UtcNow); _lastOk = DateTime.UtcNow;
                    Status = $"{om.st.Count} stations read here — the Hub had none for 3 hours";
                    log.LogInformation("Winds aloft: the Hub has had none for 3 hours — read here ({n} stations)", om.st.Count);
                }
                else log.LogInformation("Winds aloft: none from the Hub for 3 hours, and not read here either ({why})", string.Join(" · ", why));
            }
            try { await Task.Delay(ever ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
        }
    }
}
