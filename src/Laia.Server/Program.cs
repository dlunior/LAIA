using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Laia.Common;
using Laia.Server;

Directory.CreateDirectory(Paths.LogsDir);
ServerRole.Init(args);

// Memory tidying never stops the traffic for long (user, 15 Dec, KLAX: .NET pauses of 1.5–2 s a minute while the
// destination was learned in the background — every drawn aircraft jumped at once): the collector avoids full blocking
// collections while the server runs, doing that work alongside instead.
System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Host.UseWindowsService(o => o.ServiceName = ServerRole.IsLearning ? "LAIA-Learning" : "LAIA");
builder.WebHost.UseUrls($"http://0.0.0.0:{LaiaPorts.Http}");
builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(Paths.LogsDir, "server.log")));
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);

builder.Services.AddSingleton<ServerState>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<FrequencyDb>();
builder.Services.AddHostedService<FrequencyUpdater>();
builder.Services.AddSingleton<SimBriefService>();
builder.Services.AddSingleton<Pilots>();
builder.Services.AddSingleton<RunwayDb>();
builder.Services.AddHostedService<RunwayUpdater>();
builder.Services.AddSingleton<AirportStore>();
builder.Services.AddSingleton<Updater>();
builder.Services.AddSingleton<WorldBoxes>();
builder.Services.AddSingleton<WorldLocator>();
builder.Services.AddHostedService<LogShipper>();
builder.Services.AddSingleton<ScheduleStore>();
builder.Services.AddSingleton<WorldAirports>();
builder.Services.AddSingleton<NetworkStore>();
builder.Services.AddHostedService<NetworkUpdater>();
builder.Services.AddSingleton<RoutesDb>();
builder.Services.AddHostedService<RoutesUpdater>();
builder.Services.AddSingleton<NasrDb>();
builder.Services.AddSingleton<AdsbHistory>();
builder.Services.AddSingleton<LearningService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LearningService>());
builder.Services.AddSingleton<MetarReader>();
builder.Services.AddSingleton<WindsAloftReader>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WindsAloftReader>());
builder.Services.AddSingleton<LiveRunways>();
builder.Services.AddHostedService<NasrUpdater>();
builder.Services.AddSingleton<FlightSource>();
builder.Services.AddSingleton<RealTimetableService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RealTimetableService>());
builder.Services.AddSingleton<PerfMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PerfMonitor>());
builder.Services.AddHostedService<ReportService>();
builder.Services.AddSingleton<TrafficEngine>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TrafficEngine>());
builder.Services.AddSingleton<SpeechWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SpeechWorker>());
builder.Services.AddHostedService<DiscoveryResponder>();
builder.Services.AddHttpClient("speech", c =>
{
    c.BaseAddress = new Uri($"http://127.0.0.1:{LaiaPorts.SpeechWorker}/");
    c.Timeout = TimeSpan.FromSeconds(120);
});

var app = builder.Build();
HostUpdate.WriteScript(app.Services.GetRequiredService<ILogger<Updater>>());
{
    var st0 = app.Services.GetRequiredService<ServerState>();
    var sb0 = app.Services.GetRequiredService<SimBriefService>();
    HostUpdate.AirborneWho = () => st0.Sim is { Connected: true, OnGround: false } && DateTime.UtcNow - st0.SimUpdatedUtc < TimeSpan.FromMinutes(2)
        ? (sb0.Plan?.Callsign is { Length: > 0 } cs ? cs : "a pilot") : null;
    _ = HostUpdate.HoldLoop(app.Services.GetRequiredService<ILogger<Updater>>(), app.Lifetime.ApplicationStopping);
}
{ var wl = app.Services.GetRequiredService<WorldLocator>(); ServerState.WorldLine = () => wl.Line; }
var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);

static byte[] Resource(string name)
{
    using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
    using var ms = new MemoryStream();
    s.CopyTo(ms);
    return ms.ToArray();
}
var indexHtml = Resource("index.html");
var logoPng = Resource("logo.png");
var mapHtml = Resource("map.html");

// Release D: the other pilots for the whole sky to keep clear of, and every pilot for the map.
{
    var pl = app.Services.GetRequiredService<Pilots>();
    // Every pilot with their ID: each pilot's seat leaves out its own pilot (Release D2b).
    TrafficEngine.OtherPilots = () =>
    {
        return pl.Live().Where(p => p.State.Connected)
            .Select(p => (p.Id, Pilots.Name(p), p.State.Lat, p.State.Lon, p.State.HeadingTrue, p.State.GroundSpeed, Laia.Server.TrafficCore.PilotRoster.LevelFt(p.State), p.State.VerticalSpeed, p.State.OnGround)).ToList();
    };
    TrafficEngine.PilotsForMap = pl.MapList;
    var te = app.Services.GetRequiredService<TrafficEngine>();
    PerfMonitor.WorldNow = () => (pl.Live().Count, te.AirportsAwake, te.SkyFlights);
    var stg = app.Services.GetRequiredService<SettingsStore>();
    TrafficEngine.Motd = () => stg.Get("motd");
}
app.MapGet("/", () => Results.Bytes(indexHtml, "text/html; charset=utf-8"));
app.MapGet("/logo.png", () => Results.Bytes(logoPng, "image/png"));

// Updates: the sim PC can see whether a newer LAIA exists and update this PC without anyone walking over.
app.MapGet("/api/update", async (Updater u, ServerState s) =>
{
    var latest = await u.LatestAsync();
    return Results.Json(new
    {
        server = s.Version,
        latest = latest?.Version,
        serverUpdate = latest is not null && Laia.Common.Updates.IsNewer(latest.Version, s.Version),
        updating = u.Updating,
        status = u.Status,
    }, jsonOpts);
});
app.MapPost("/api/update/server", async (Updater u) =>
{
    // LAIA World: servers are updated by the admin ("Update all now" on the Hub), not from a pilot's LAIA Sim.
    if (!ServerRole.IsFull) return Results.Json(new { ok = false, message = "LAIA World's servers are updated from the Hub's control page (Update all now), and every night." }, jsonOpts);
    var (ok, message) = await u.UpdateAsync();
    return Results.Json(new { ok, message }, jsonOpts);
});
// LAIA World (25 Dec): this box updates itself (asked by the Hub's "Update all now"); the boxes and "Update all now".
app.MapPost("/api/update/self", async (Updater u) => { var (ok, message) = await WorldBoxes.SelfUpdate(u); return Results.Json(new { ok, message }, jsonOpts); });
app.MapGet("/api/boxes", async (WorldBoxes w, CancellationToken ct) => Results.Json(await w.Status(ct), jsonOpts));
app.MapPost("/api/update/all", async (WorldBoxes w, CancellationToken ct) => Results.Json(new { lines = await w.UpdateAll(ct) }, jsonOpts));
// Logs, so LAIA Sim can keep a copy on the sim PC.
app.MapGet("/api/logs/{name}", (string name) =>
{
    var file = name switch { "server" => "server.log", "setup" => "setup.log", _ => null };
    if (file is null) return Results.NotFound();
    var path = Path.Combine(Paths.LogsDir, file);
    if (!File.Exists(path)) return Results.Text("", "text/plain");
    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    const long max = 3_000_000;
    if (fs.Length > max) fs.Seek(-max, SeekOrigin.End);
    using var sr = new StreamReader(fs);
    return Results.Text(sr.ReadToEnd(), "text/plain; charset=utf-8");
});
// The day's log files, from a byte position on (LAIA Sim keeps a copy beside its own log and asks for what's new).
app.MapGet("/api/logs/day/{name}/{date}", (string name, string date, long? from) =>
{
    if (name is not ("server" or "learning") || !DateTime.TryParseExact(date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d))
        return Results.NotFound();
    var path = FileLoggerProvider.DayFile(Paths.LogsDir, name, d);
    if (!File.Exists(path)) return Results.Bytes(Array.Empty<byte>(), "application/octet-stream");
    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    var start = Math.Clamp(from ?? 0, 0, fs.Length);
    var len = (int)Math.Min(fs.Length - start, 8_000_000);
    var buf = new byte[len];
    fs.Seek(start, SeekOrigin.Begin);
    var got = 0;
    while (got < len) { var n = fs.Read(buf, got, len - got); if (n <= 0) break; got += n; }
    // Only whole lines: up to the last newline.
    var end = Array.LastIndexOf(buf, (byte)'\n', Math.Max(0, got - 1));
    var whole = end < 0 ? 0 : end + 1;
    return Results.Bytes(buf.AsSpan(0, whole).ToArray(), "application/octet-stream");
});
app.MapGet("/api/status", (ServerState s, FrequencyDb f, SimBriefService sb) => Results.Json(s.Snapshot(FlightInfo(s, f, sb)), jsonOpts));

// LAIA Sim posts the user's aircraft about once a second.
app.MapPost("/api/sim/state", async (HttpContext ctx, ServerState s, SimBriefService sb, TrafficEngine traffic, FlightSource src, NetworkStore net, Pilots pilots) =>
{
    var st = await JsonSerializer.DeserializeAsync<Laia.Common.SimConnect.AircraftState>(ctx.Request.Body, jsonOpts);
    if (st is null) return Results.BadRequest();
    // Release D2b: every LAIA Sim is a pilot with a seat of their own — their own airports, landing and departure order,
    // notices, taxi routes and pause handling. A pilot in VATSIM mode (their choice, or asked to refile) gets nothing from
    // LAIA and their seat sleeps like a closed sim; the others still see them.
    var pilot = pilots.Seen(st, ctx.Connection.RemoteIpAddress?.ToString());
    var reply = new Laia.Common.SimConnect.SimStateReply { ServerTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Motion = traffic.Motion, VatsimBecause = pilot.VatsimBecause };
    if (pilot.Quiet)
    {
        traffic.PilotQuiet(pilot.Id);
        return Results.Json(reply, jsonOpts);
    }
    // The first pilot has the home seat (World's own SimBrief setting and the admin page are theirs, as before Release D).
    var home = traffic.PilotState(pilot.Id, st, pilots.PlanOf(pilot), Pilots.Name(pilot));
    if (home)
    {
        s.TouchSim(ctx.Connection.RemoteIpAddress?.ToString(), null);
        var justConnected = s.SetSim(st);
        if (st.SimBriefUser.Length > 0) sb.UserOverride = st.SimBriefUser;
        if (st.Connected && (justConnected || DateTime.UtcNow - sb.LastAttemptUtc > TimeSpan.FromMinutes(15)))
            _ = Task.Run(sb.RefreshAsync);
    }
    if (st.GatesFor.Length > 0) traffic.PilotGates(pilot.Id, st.GatesFor, st.DepGate, st.ArrGate);
    traffic.KeepMapGates(pilot.Id);
    // The reply carries the AI traffic for LAIA Sim to draw, and the other pilots near them.
    reply.Traffic = st.Connected ? traffic.Snapshot(pilot.Id) : new();
    if (st.Connected && pilots.DrawFor(pilot) is { Count: > 0 } others) reply.Traffic = reply.Traffic.Concat(others).ToList();   // a copy: the snapshot is shared
    if (st.Connected)
    {
        try { var need = traffic.NeededAirports(st); if (need.Count > 0) reply.NeedAirports = need; } catch { }
        try { var sch = traffic.NeededSchedules(st); if (sch.Count > 0) reply.NeedSchedules = sch; } catch { }
        reply.NeedCatalog = !src.HasCatalog;
        try { reply.Notices = traffic.UserNotices(pilot.Id); } catch { }
    }
    reply.NeedNetwork = src.HasCatalog && net.Wanted();
    return Results.Json(reply, jsonOpts);
});

// Release B: the map is World's; the Hub's address points the browser to it (a pointer, not a relay).
app.MapGet("/map", async (HttpContext ctx, WorldLocator wl, CancellationToken ct) =>
    await wl.Active(ct, pilot: false) is { } w ? Results.Redirect($"{w.BaseUrl}/map{ctx.Request.QueryString}") : Results.Bytes(mapHtml, "text/html; charset=utf-8"));
// The users' page's feedback form (Release D, user 27 Dec: "a feedback form thats nearly identical to the one i use for our
// routegen project"): sent on by World through the same route as RouteGen's (emailed to ideas@ or bugs@sageks.dev).
app.MapPost("/api/feedback", async (HttpContext ctx, SettingsStore st, ServerState s) =>
{
    using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
    var r = doc.RootElement;
    string G(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    if (G("website").Length > 0) return Results.Json(new { ok = true });   // a bot filled the hidden field
    var text = G("text").Trim();
    if (text.Length < 5 || text.Length > 5000) return Results.Json(new { ok = false, error = "please write a little more" });
    var (ok, err) = await ReportService.SendFeedback(st, G("kind"), text, G("reply").Trim(), $"LAIA World {s.Version} · {G("details")}", ctx.RequestAborted);
    return Results.Json(new { ok, error = err });
});
// LAIA Sim for the users' page (Release D): the .zip of the release this World runs, so pilots get the matching version.
app.MapGet("/download/laia-sim", (ServerState s) => Results.Redirect($"https://github.com/dlunior/LAIA/releases/download/v{s.Version}/LAIA-Sim-Setup.zip"));
// Who's flying (Release D): every pilot, for the users' page and the admin page.
app.MapGet("/api/pilots", (Pilots p) => Results.Json(p.MapList(), jsonOpts));
// Each pilot's load (Release D2b): their airports and aircraft, for the admin page.
app.MapGet("/api/seats", (TrafficEngine t) => Results.Json(t.SeatLoad(), jsonOpts));
// One admin page (user, 25 Dec: "having two spots with the same info and options is confusing" — Real world was set on
// the NAS's page while the NUC ran Peak): the Hub's page shows and controls World through the Hub (/w/... is passed to
// World when World is up; while it's down the Hub runs the world and its page works on itself).
app.Map("/w/{**rest}", async (HttpContext ctx, string? rest, WorldLocator wl) =>
{
    var w = await wl.Active(ctx.RequestAborted, pilot: false);
    if (w is null) { ctx.Response.StatusCode = 409; await ctx.Response.WriteAsync("World is this box"); return; }
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    using var req = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), $"{w.BaseUrl}/{rest}{ctx.Request.QueryString}");
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method))
    {
        var body = new MemoryStream(); await ctx.Request.Body.CopyToAsync(body, ctx.RequestAborted); body.Position = 0;
        req.Content = new StreamContent(body);
        if (ctx.Request.ContentType is { } ctype) req.Content.Headers.TryAddWithoutValidation("Content-Type", ctype);
    }
    try
    {
        using var resp = await http.SendAsync(req, ctx.RequestAborted);
        ctx.Response.StatusCode = (int)resp.StatusCode;
        if (resp.Content.Headers.ContentType is { } rct) ctx.Response.ContentType = rct.ToString();
        await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
    }
    catch (Exception ex) when (!ctx.RequestAborted.IsCancellationRequested) { ctx.Response.StatusCode = 502; await ctx.Response.WriteAsync("World didn't answer: " + ex.Message); }
});
// World's own page sends you to the Hub's (where every command is) whenever the Hub answers.
app.MapGet("/api/hub", async (SettingsStore st, CancellationToken ct) =>
    ServerRole.IsWorld && await LogShipper.FindHub(st, ct) is { } h ? Results.Json(new { url = h.BaseUrl, machine = h.Machine }, jsonOpts) : Results.Json(new { url = (string?)null }, jsonOpts));
// Where pilots fly (Release B): the Hub answers with World (the NUC) when it's up on the same version, else itself.
app.MapGet("/api/world", async (WorldLocator wl, ServerState s, HttpContext ctx, CancellationToken ct) =>
{
    var w = await wl.Active(ct, pilot: ctx.Request.Query["from"] == "sim");
    return w is null
        ? Results.Json(new { self = true, machine = Environment.MachineName, version = s.Version, role = ServerRole.Name }, jsonOpts)
        : Results.Json(new { self = false, machine = w.Machine, version = w.Version, role = w.Role, address = w.Address, port = w.Port, scheme = w.Scheme }, jsonOpts);
});
// Logs and replay tracks from World and Learning, kept on the Hub (Release B).
app.MapGet("/api/ingest/{machine}", (string machine) => Results.Json(LogShipper.Have(machine)));
// Flight tests (28 Dec): the Learning PC copies the World boxes' recordings from the Hub (home network only, read-only).
app.MapGet("/api/boxes/files", () => Results.Json(LogShipper.AllHave()));
app.MapGet("/api/boxes/file/{machine}/{kind}/{name}", (string machine, string kind, string name) => LogShipper.BoxFile(machine, kind, name));
// On the Learning PC: the flight tests' state, and "run them all again now".
app.MapGet("/api/flighttests", () => Results.Json(new { status = LearningService.FlightTestStatus }, jsonOpts));
app.MapPost("/api/flighttests/run", () => { LearningService.RunFlightTestsNow(); return Results.Json(new { ok = ServerRole.IsLearning }, jsonOpts); });
app.MapPost("/api/ingest/{machine}/{kind}/{name}", (string machine, string kind, string name, long from, HttpContext ctx) =>
    LogShipper.Ingest(machine, kind, name, from, ctx.Request.Body, ctx.RequestAborted));
app.MapGet("/api/sync/winds", (WindsAloftReader w) => w.ForWorld() is { } f ? Results.Json(f, jsonOpts) : Results.NotFound());
app.MapGet("/api/sync/network", () => File.Exists(Path.Combine(Paths.DataDir, "network.tsv.gz"))
    ? Results.File(Path.Combine(Paths.DataDir, "network.tsv.gz"), "application/gzip") : Results.NotFound());
app.MapGet("/api/map", (HttpContext ctx, TrafficEngine t, PerfMonitor pm) =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var sky = ctx.Request.Query["sky"] == "1";
    // Where the map is looking (Release C): with nobody flying, the whole sky is shown there.
    if (sky && double.TryParse(ctx.Request.Query["lat"], System.Globalization.CultureInfo.InvariantCulture, out var vla)
        && double.TryParse(ctx.Request.Query["lon"], System.Globalization.CultureInfo.InvariantCulture, out var vlo)
        && double.TryParse(ctx.Request.Query["nm"], System.Globalization.CultureInfo.InvariantCulture, out var vnm))
        t.MapView = (vla, vlo, vnm);
    var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(t.MapData(sky), jsonOpts);
    pm.Fetch(sky ? "map with whole sky" : "map", sw.Elapsed.TotalMilliseconds, bytes.Length);
    return Results.Bytes(bytes, "application/json; charset=utf-8");
});
app.MapGet("/api/map/path/{id}", (string id, TrafficEngine t) => t.MapPath(id) is { } p ? Results.Json(p, jsonOpts) : Results.NotFound());
app.MapGet("/api/traffic", (TrafficEngine t, RunwayDb r, PerfMonitor pm) =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { runways = r.Status, motion = t.Motion, status = t.Status(), traffic = t.Snapshot(), perf = pm.Latest }, jsonOpts);
    pm.Fetch("LAIA Sim", sw.Elapsed.TotalMilliseconds, bytes.Length);
    return Results.Bytes(bytes, "application/json; charset=utf-8");
});
app.MapPost("/api/traffic/level/{level}", (string level, TrafficEngine t) =>
{
    t.SetLevel(level); t.Invalidate();
    var msg = level switch { "off" => "AI traffic off.", "light" => "Light traffic: a quarter of the real schedule.", "busy" => "Busy traffic: three quarters of the real schedule.", "real" => "Real world: the whole real schedule.", "peak" => "Peak stress test: the airport's busiest 3 hours from its real schedule, replayed now in full, no limits.", _ => "Medium traffic: half of the real schedule." };
    return Results.Json(new { ok = true, message = msg }, jsonOpts);
});
// LAIA Sim sends an airport's layout and procedures, read from MSFS.
app.MapPost("/api/airport", async (HttpContext ctx, AirportStore store) =>
{
    var d = await JsonSerializer.DeserializeAsync<Laia.Common.Airports.AirportData>(ctx.Request.Body, jsonOpts);
    if (d is null || string.IsNullOrWhiteSpace(d.Icao)) return Results.BadRequest();
    store.Add(d);
    return Results.Json(new { ok = true }, jsonOpts);
});
app.MapPost("/api/schedule", async (HttpContext ctx, ScheduleStore store) =>
{
    var d = await JsonSerializer.DeserializeAsync<Laia.Common.Airports.ScheduleData>(ctx.Request.Body, jsonOpts);
    if (d is null || string.IsNullOrWhiteSpace(d.Airport)) return Results.BadRequest();
    store.Add(d);
    return Results.Json(new { ok = true }, jsonOpts);
});
app.MapPost("/api/network", async (HttpContext ctx, NetworkStore net) =>
{
    var n = await net.AddAsync(ctx.Request.Body, ctx.RequestAborted, ctx.Request.Headers["X-Laia-Aig"].ToString());
    return n > 0 ? Results.Json(new { ok = true, flights = n }, jsonOpts) : Results.BadRequest();
});
// LAIA Sim: "my AIG schedule is the one I sent before" — 200 when this box has it (marked fresh), 409 to send it.
app.MapPost("/api/network/fresh", (HttpContext ctx, NetworkStore net) =>
    net.MarkFresh(ctx.Request.Query["hash"].ToString()) ? Results.Json(new { ok = true }, jsonOpts) : Results.StatusCode(409));
app.MapGet("/api/notices", (TrafficEngine t) => Results.Json(t.UserNotices(), jsonOpts));
app.MapGet("/notices", () => Results.Content(NoticesPage.Html, "text/html; charset=utf-8"));
app.MapGet("/api/map/taxiways", (TrafficEngine t) => t.TaxiwayMap() is { } r ? Results.Json(r, jsonOpts) : Results.NotFound());
app.MapGet("/api/map/flow", (TrafficEngine t) => t.TaxiFlowMap() is { } r ? Results.Json(r, jsonOpts) : Results.NotFound());
// Learned real-traffic profiles of the airports in use, so LAIA Sim keeps a copy beside the logs (the offline tests
// replay real airports from them).
app.MapGet("/api/learned", (TrafficEngine t, AdsbHistory h) => Results.Json(t.AirportsInUse().Select(i => new { icao = i, file = h.ProfileFile(i) })
    .Where(x => x.file is not null).Select(x => new { x.icao, modified = File.GetLastWriteTimeUtc(x.file!) }), jsonOpts));
// The user's gates (user, 14 Dec): shown beside "Reload SimBrief plan".
app.MapGet("/api/usergates", (HttpContext ctx, TrafficEngine t, Pilots pl) =>
{
    // Release D: LAIA Sim asks for its own pilot's gate lists (?pilot=its ID); the admin page for the flying pilot's.
    if (ctx.Request.Query["pilot"].ToString() is { Length: > 0 } pid && pl.Live().FirstOrDefault(p => p.Id == pid) is { } me)
        return Results.Json(t.GatesFor(me.PlanOrigin, me.PlanDestination, me.PlanCallsign), jsonOpts);
    return Results.Json(t.UserGates(), jsonOpts);
});
// Your gates on the users' map (user, 1 Jan): whose — the map opened from LAIA Sim says (?pilot=), else the pilot flying from the same address, else the
// only one flying. The gates come back without the ID.
static Laia.Server.TrafficCore.Pilot? MapPilot(HttpContext ctx, Pilots pl)
{
    var live = pl.Live();
    if (ctx.Request.Query["pilot"].ToString() is { Length: > 0 } pid) return live.FirstOrDefault(p => p.Id == pid);
    var ip = ctx.Connection.RemoteIpAddress?.ToString();
    return live.Where(p => p.Address == ip).ToList() is { Count: 1 } here ? here[0] : live.Count == 1 ? live[0] : null;
}
app.MapGet("/api/map/gates", (HttpContext ctx, TrafficEngine t, Pilots pl) =>
    MapPilot(ctx, pl) is { } me ? Results.Json(t.PilotUserGates(me.Id) ?? new { ok = false, message = "Your flight isn't in LAIA World yet." }, jsonOpts)
        : Results.Json(new { ok = false, message = pl.Live().Count > 1 ? "Open this map from LAIA Sim to pick your gates." : "Connect LAIA Sim with a SimBrief plan to pick your gates." }, jsonOpts));
app.MapPost("/api/map/gates", async (HttpContext ctx, TrafficEngine t, Pilots pl) =>
{
    Dictionary<string, string?>? b = null;
    try { b = await JsonSerializer.DeserializeAsync<Dictionary<string, string?>>(ctx.Request.Body); } catch { }
    if (b is null || MapPilot(ctx, pl) is not { } me) return Results.BadRequest();
    return t.SetMapGates(me.Id, b.GetValueOrDefault("plan") ?? "", (b.GetValueOrDefault("dep") ?? "").Trim(), (b.GetValueOrDefault("arr") ?? "").Trim())
        ? Results.Json(t.PilotUserGates(me.Id), jsonOpts) : Results.Conflict();
});
app.MapPost("/api/usergates", async (HttpContext ctx, TrafficEngine t) =>
{
    var body = await System.Text.Json.JsonSerializer.DeserializeAsync<Dictionary<string, string?>>(ctx.Request.Body) ?? new();
    t.SetUserGates(body.GetValueOrDefault("dep"), body.GetValueOrDefault("arr"));
    return Results.Json(t.UserGates(), jsonOpts);
});
app.MapPost("/api/aircore/{state}", (string state, TrafficEngine t) =>
{
    if (state is not ("on" or "off")) return Results.BadRequest();
    var message = t.SetAirCore(state == "on"); t.Invalidate();
    return Results.Json(new { ok = true, message }, jsonOpts);
});
app.MapPost("/api/speedtest", (TrafficEngine t) => { var (ok, message) = t.StartSpeedTest(); return Results.Json(new { ok, message }, jsonOpts); });
app.MapPost("/api/selftest", (TrafficEngine t) => { t.RestartSelfTest(); return Results.Ok(); });
// Restart the server (user, 24 Nov: "Is there a way to remotely restart the service?"): a small detached command stops
// the LAIA service and starts it again a few seconds after this answers, so the page and LAIA Sim get the reply first.
app.MapPost("/api/restart", (ILogger<TrafficEngine> log, IHostApplicationLifetime life) =>
{
    if (!OperatingSystem.IsWindows())
    {
        // The NAS container (LAIA World): the server ends a moment after answering and Container Manager starts it again
        // ("restart: unless-stopped").
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true")
            return Results.Json(new { ok = false, message = "Restart works on Windows or in the NAS container only." }, jsonOpts);
        log.LogInformation("Restart asked for from {from}: the server stops and its container starts it again in a few seconds", "the control page or LAIA Sim");
        _ = Task.Run(async () => { await Task.Delay(1500); life.StopApplication(); });
        return Results.Json(new { ok = true, message = "LAIA Server is restarting — back in about 20 seconds." }, jsonOpts);
    }
    log.LogInformation("Restart asked for from {from}: the LAIA service stops and starts again in a few seconds", "the control page or LAIA Sim");
    var sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
    var svc = ServerRole.IsLearning ? "LAIA-Learning" : "LAIA";
    var ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
        $"/c \"\"{ping}\" -n 3 127.0.0.1 >nul & \"{sc}\" stop {svc} >nul & \"{ping}\" -n 8 127.0.0.1 >nul & \"{sc}\" start {svc} >nul\"")
        { UseShellExecute = false, CreateNoWindow = true });
    return Results.Json(new { ok = true, message = "LAIA Server is restarting — back in about 20 seconds." }, jsonOpts);
});
// LAIA World (24 Dec): what the Learning PC hands the Hub — its layouts, airport profiles, models and the scoreboard's
// decisions — and an airport the Hub asks it to learn now.
app.MapGet("/api/sync/index", (LearningService l) => Results.Json(l.SyncIndex(), jsonOpts));
app.MapGet("/api/sync/layout/{icao}", (string icao) => AirportStore.LayoutFile(icao) is { } f ? Results.File(f, "application/json") : Results.NotFound());
app.MapGet("/api/sync/learned/{icao}", (string icao, HttpContext ctx, AdsbHistory h) =>
{
    if (h.ProfileFile(icao) is not { } f) return Results.NotFound();
    ctx.Response.Headers["X-LAIA-Modified"] = File.GetLastWriteTimeUtc(f).ToString("o");
    return Results.File(f, "application/json");
});
app.MapGet("/api/sync/bands/{icao}", (string icao, HttpContext ctx) =>
{
    if (Laia.Server.TrafficCore.BandStore.FileOf(icao) is not { } f) return Results.NotFound();
    ctx.Response.Headers["X-LAIA-Modified"] = File.GetLastWriteTimeUtc(f).ToString("o");
    return Results.File(f, "application/gzip");
});
app.MapPost("/api/bands/{icao}", (string icao, LearningService l) =>
    ServerRole.IsLearning ? Results.Json(new { state = l.RequestBands(icao) }, jsonOpts) : Results.Json(new { state = "notlearning" }, jsonOpts, statusCode: 409));
app.MapGet("/api/bands/{icao}", (string icao, LearningService l) => Results.Json(new { state = l.BandsState(icao) }, jsonOpts));
app.MapGet("/api/sync/file/{name}", (string name) => LearningService.SyncFile(name) is { } f ? Results.File(f, "application/json") : Results.NotFound());
app.MapPost("/api/learn/{icao}", (string icao, LearningService l) =>
    ServerRole.IsLearning ? Results.Json(new { state = l.RequestLearn(icao) }, jsonOpts) : Results.Json(new { state = "notlearning" }, jsonOpts, statusCode: 409));
app.MapGet("/api/learn/{icao}", (string icao, LearningService l) => Results.Json(new { state = l.RequestState(icao) }, jsonOpts));
// The trained models (made by Python on the graphics card), so a server that can't train — the NAS container, LAIA
// World — fetches them from this one every night (LearningModels.cs).
app.MapGet("/api/models", () => Results.Json(LearningService.ModelFiles(), jsonOpts));
app.MapGet("/api/models/{name}", (string name) => LearningService.ModelFile(name) is { } f ? Results.File(f, "application/json") : Results.NotFound());
app.MapGet("/api/learned/{icao}", (string icao, AdsbHistory h) => h.ProfileFile(icao) is { } f ? Results.File(f, "application/json") : Results.NotFound());
// LAIA's own track recording (TrackRecorder): the files, one file, and a time range for the map's replay.
app.MapGet("/api/tracks", () => Results.Json(Laia.Server.TrafficCore.TrackRecorder.Files().Select(f => new { f.name, f.size, f.modified }), jsonOpts));
app.MapGet("/api/tracks/file/{name}", (string name) =>
{
    if (name.Contains('/') || name.Contains('\\') || !name.StartsWith("tracks-")) return Results.NotFound();
    var path = Path.Combine(Laia.Server.TrafficCore.TrackRecorder.Dir, name);
    if (!File.Exists(path)) return Results.NotFound();
    var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    return Results.File(fs, name.EndsWith(".gz") ? "application/gzip" : "application/x-ndjson", name);
});
app.MapGet("/api/tracks/range", (double from, double to, int? every) =>
    Results.Content(Laia.Server.TrafficCore.TrackRecorder.Instance.Range(from, Math.Min(to, from + 3 * 3600), Math.Max(5, every ?? 5)), "application/json"));
app.MapGet("/api/map/real", (TrafficEngine t) => t.RealTracks() is { } r ? Results.Json(r, jsonOpts) : Results.NotFound());
app.MapGet("/api/map/net/{id}", (string id, TrafficEngine t) => t.MapNetPath(id) is { } p ? Results.Json(p, jsonOpts) : Results.NotFound());
app.MapPost("/api/traffic/catalog", async (HttpContext ctx, FlightSource src) =>
{
    var c = await JsonSerializer.DeserializeAsync<Laia.Common.Airports.TrafficCatalog>(ctx.Request.Body, jsonOpts);
    if (c is not null) src.SetCatalog(c);
    return Results.Json(new { ok = true }, jsonOpts);
});
app.MapPost("/api/traffic/motion/{mode}", (string mode, TrafficEngine t) =>
{
    t.SetMotion(mode);
    return Results.Json(new { ok = true, message = t.Motion == "msfs" ? "Motion: MSFS flies the aircraft along LAIA's path. Send a new test flight." : "Motion: LAIA moves the aircraft every frame. Send a new test flight." }, jsonOpts);
});
app.MapPost("/api/traffic/test/{kind}", (string kind, TrafficEngine t) =>
{
    if (kind is not ("departure" or "arrival")) return Results.BadRequest();
    var (ok, message) = t.StartTest(kind); t.Invalidate();
    return Results.Json(new { ok, message }, jsonOpts);
});
app.MapPost("/api/traffic/remove/{id}", (string id, TrafficEngine t) =>
{
    var (ok, message) = t.RemoveAircraft(id); t.Invalidate();
    return Results.Json(new { ok, message }, jsonOpts);
});
app.MapPost("/api/traffic/clear", (TrafficEngine t) => { t.Clear(); t.Invalidate(); return Results.Json(new { ok = true, message = "Traffic removed." }, jsonOpts); });

app.MapPost("/api/simbrief/reload", async (SimBriefService sb) => { await sb.RefreshAsync(); return Results.Json(new { status = sb.Status }, jsonOpts); });

// Diagnostics: the published frequencies LAIA knows for an airport (e.g. /api/airport/KLGA/frequencies).
app.MapGet("/api/airport/{id}/frequencies", (string id, FrequencyDb f) =>
    Results.Json(new { status = f.Status, frequencies = f.AirportFrequencies(id).Select(x => new { x.Name, x.FreqText, kind = x.Kind.ToString(), x.Primary }) }, jsonOpts));
app.MapGet("/api/transcript", (ServerState s) => Results.Json(s.Recent(), jsonOpts));

// The sim PC sends a push-to-talk recording here and gets the controller's spoken reply back.
app.MapPost("/api/radio", async (HttpContext ctx, IHttpClientFactory f, ServerState s, FrequencyDb freqs, SimBriefService sb, ILogger<Program> log) =>
{
    s.TouchSim(ctx.Connection.RemoteIpAddress?.ToString(), ctx.Request.Headers["X-LAIA-Client"].ToString());
    using var body = new MemoryStream();
    await ctx.Request.Body.CopyToAsync(body, ctx.RequestAborted);
    if (s.SpeechStatus == "off")
        return Results.Json(new { error = "Speech is off on this server (traffic only)." }, jsonOpts, statusCode: 503);
    if (s.SpeechStatus != "ready")
        return Results.Json(new { error = "LAIA is still warming up its speech engine. Try again in a minute." }, jsonOpts, statusCode: 503);

    var sw = Stopwatch.StartNew();
    using var content = new ByteArrayContent(body.ToArray());
    content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
    var (radioCtx, radioSummary) = RadioContext.Build(s, freqs, sb);
    s.LastRadioContext = radioSummary;
    using var req = new HttpRequestMessage(HttpMethod.Post, "radio") { Content = content };
    req.Headers.Add("X-LAIA-Context", Uri.EscapeDataString(JsonSerializer.Serialize(radioCtx)));
    HttpResponseMessage resp;
    try { resp = await f.CreateClient("speech").SendAsync(req, ctx.RequestAborted); }
    catch (Exception ex)
    {
        log.LogWarning("Speech engine call failed: {msg}", ex.Message);
        return Results.Json(new { error = "The speech engine didn't answer. It may be restarting." }, jsonOpts, statusCode: 502);
    }
    using (resp)
    {
        if (resp.StatusCode == System.Net.HttpStatusCode.NoContent)
        {
            // Nothing real was said (stray key-up), or nobody answers on that frequency.
            var heard0 = Header(resp, "X-LAIA-Heard");
            var note = Header(resp, "X-LAIA-Note");
            if (heard0.Length > 0)
            {
                s.AddExchange(heard0, $"(no reply: {note})", sw.Elapsed.TotalMilliseconds);
                ctx.Response.Headers["X-LAIA-Heard"] = Uri.EscapeDataString(heard0);
                ctx.Response.Headers["X-LAIA-Note"] = Uri.EscapeDataString(note);
                log.LogInformation("Radio: heard \"{heard}\" with no reply ({note})", heard0, note);
            }
            return Results.NoContent();
        }
        if (!resp.IsSuccessStatusCode)
            return Results.Json(new { error = await resp.Content.ReadAsStringAsync() }, jsonOpts, statusCode: 502);
        var heard = Header(resp, "X-LAIA-Heard");
        var reply = Header(resp, "X-LAIA-Reply");
        var wav = await resp.Content.ReadAsByteArrayAsync();
        s.AddExchange(heard, reply, sw.Elapsed.TotalMilliseconds);
        log.LogInformation("Radio [{ctx}]: heard \"{heard}\" -> \"{reply}\" ({ms:0} ms)", radioSummary, heard, reply, sw.Elapsed.TotalMilliseconds);
        ctx.Response.Headers["X-LAIA-Heard"] = Uri.EscapeDataString(heard);
        ctx.Response.Headers["X-LAIA-Reply"] = Uri.EscapeDataString(reply);
        return Results.Bytes(wav, "audio/wav");
    }
});

// Used by the control page's "Test the controller voice" box.
app.MapPost("/api/say", async (HttpContext ctx, IHttpClientFactory f, ServerState s) =>
{
    if (s.SpeechStatus != "ready")
        return Results.Json(new { error = "Speech engine is still warming up." }, jsonOpts, statusCode: 503);
    using var reader = new StreamReader(ctx.Request.Body);
    var json = await reader.ReadToEndAsync();
    using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
    using var resp = await f.CreateClient("speech").PostAsync("say", content, ctx.RequestAborted);
    var bytes = await resp.Content.ReadAsByteArrayAsync();
    return resp.IsSuccessStatusCode ? Results.Bytes(bytes, "audio/wav")
        : Results.Json(new { error = System.Text.Encoding.UTF8.GetString(bytes) }, jsonOpts, statusCode: 502);
});

// Settings entered in the LAIA Sim settings window. Keys never leave this PC in readable form.
app.MapGet("/api/settings", (SettingsStore st) => Results.Json(st.Public(), jsonOpts));
app.MapPut("/api/settings", async (HttpContext ctx, SettingsStore st, SimBriefService sb, ILogger<Program> log) =>
{
    using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
    st.Update(doc.RootElement);
    if (doc.RootElement.TryGetProperty("simbrief_user", out _)) _ = Task.Run(sb.RefreshAsync);
    log.LogInformation("Settings updated from {ip}", ctx.Connection.RemoteIpAddress);
    return Results.Json(st.Public(), jsonOpts);
});
app.MapPost("/api/settings/test/{service}", async (string service, HttpContext ctx, SettingsStore st) =>
{
    string? value = null;
    try
    {
        using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
        if (doc.RootElement.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Length > 0) value = v.GetString();
    }
    catch (JsonException) { }
    value ??= service switch { "simbrief" => st.Get("simbrief_user"), "airlabs" => st.Get("airlabs_key"), "aeroapi" => st.Get("aeroapi_key"), _ => null };
    return Results.Json(await ServiceTester.TestAsync(service, value), jsonOpts);
});

app.Run();

static object FlightInfo(ServerState s, FrequencyDb f, SimBriefService sb)
{
    var sim = s.Sim;
    var live = sim is { Connected: true } && DateTime.UtcNow - s.SimUpdatedUtc < TimeSpan.FromSeconds(15);
    object? where = null, radio = null;
    if (live && f.Loaded)
    {
        var near = sim!.AltitudeFt < 18000 ? f.NearestAirport(sim.Lat, sim.Lon) : null;
        if (near is { } n) where = new { airport = n.ident, nm = Math.Round(n.nm, 1) };
        var tuned = f.Lookup(sim.TransmitFrequency, sim.Lat, sim.Lon);
        radio = new { freq = sim.TransmitFrequency.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture), station = tuned?.Name };
    }
    var p = sb.Plan;
    return new
    {
        sim = live ? sim : null,
        where,
        radio,
        plan = p is null ? null : new { p.Callsign, p.Origin, p.Destination, p.Route, cruise = p.CruiseFt, p.Sid, p.Star, p.Aircraft, p.Squawk, p.DepartureFreq },
        planStatus = sb.Status,
        frequencies = f.Status,
        lastRadio = s.LastRadioContext,
    };
}

static string Header(HttpResponseMessage r, string name) =>
    r.Headers.TryGetValues(name, out var v) ? Uri.UnescapeDataString(v.FirstOrDefault() ?? "") : "";
