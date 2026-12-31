using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Laia.Common;
using Laia.Common.Airports;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// LAIA World, three boxes (user, 24 Dec): the Learning PC (the 2080 Ti) does all the learning — every airport from
/// each new Collector day, the models on the graphics card, the scoreboard — and the Hub (the NAS today, the NUC later)
/// takes the results from it:
/// - Learning: a round as soon as the Collector has a new day (checked every hour; adsb.lol publishes one day at a time,
///   so learning more often would learn the same again), and an airport the Hub asks for learned at once.
/// - The Hub: every hour, the layouts, airport profiles, trained models and the scoreboard's decisions newer on the
///   Learning PC — an airport's files only while no pilot is at it or headed to it, the models only while nobody flies —
///   and the layouts pilots' sims sent the Hub handed to Learning. Only from a Learning PC on the same version.
///   An airport the Hub doesn't know is asked of Learning first; the Hub learns one itself only as the last resort.
/// </summary>
public sealed partial class LearningService
{
    /// <summary>The files the Hub takes from Learning besides airports: the trained models, the scoreboard's decisions
    /// on where they're used, and the pattern learned across the hubs.</summary>
    public static readonly string[] SyncFiles = { "atc.json", "techniques.json", "atc-approved.json", "techniques-approved.json", "general-shape.json" };

    private static string MyVersion => typeof(LearningService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    /// <summary>One line for the control page: how this box stands with the other (Hub ↔ Learning).</summary>
    public static string LinkStatus { get; private set; } = "";

    // ------------------------------------------------------------------ the Learning PC

    private readonly ConcurrentDictionary<string, DateTime> _requests = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _started = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _reqGate = new(1, 1);
    private const string RoundFile = "last-round.txt";

    /// <summary>
    /// The real-traffic bands for every airport with real tracks (user, 30 Dec: "any field that has ADSB data"; the same evening: not
    /// only the 69 hubs): each built again when its tracks change, one after another, those without any first; one a pilot has
    /// signed in for goes ahead of them all (<see cref="RequestBands"/>). The Hub and World take them from here.
    /// </summary>
    private async Task BandsLoop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(4), ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            var built = 0; var none = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var longDir = Path.Combine(Root, "dataset-long");
                var icaos = (Directory.Exists(longDir) ? Directory.GetDirectories(longDir).Select(d => Path.GetFileName(d)!) : Array.Empty<string>())
                    .Concat(history.Files().Select(f => f.icao)).Select(i => i.ToUpperInvariant()).Distinct().ToList();
                foreach (var icao in icaos.OrderBy(i => TrafficCore.BandStore.FileOf(i) is null ? 0 : 1).ThenBy(i => i, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    while (SomeoneFlying || _bandState.Values.Any(v => v == "building")) await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    if (airports.Data(icao) is null) { none++; continue; }
                    var before = TrafficCore.BandStore.FileOf(icao) is { } f0 ? File.GetLastWriteTimeUtc(f0) : default;
                    try { await BuildBands(icao, ct); }
                    catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Bands: {icao} not built: {m}", icao, ex.Message); }
                    if (TrafficCore.BandStore.FileOf(icao) is { } f1 && File.GetLastWriteTimeUtc(f1) != before) { built++; await Task.Delay(TimeSpan.FromSeconds(5), ct); }
                }
                if (built > 0) log.LogInformation("Bands: real-traffic bands built for {n} airports in {m:0} min ({have} have them now; {none} have no layout here yet)", built, sw.Elapsed.TotalMinutes, TrafficCore.BandStore.Files().Count, none);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Bands: stopped ({m}); tried again in an hour", ex.Message); }
            catch { return; }
            try { await Task.Delay(TimeSpan.FromHours(1), ct); } catch { return; }
        }
    }

    private readonly SemaphoreSlim _bandGate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _bandState = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _bandChecked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One airport's bands from its stored real tracks (those to 200 nm fetched from the Collector first when it isn't a hub,
    /// whose days the round keeps). False when there are no real tracks for it. One at a time.</summary>
    private async Task<bool> BuildBands(string icao, CancellationToken ct)
    {
        await _bandGate.WaitAsync(ct);
        try
        {
            if (airports.Data(icao) is not { } d) return false;
            using var http = NewHttp(TimeSpan.FromMinutes(2));
            var dir = Path.Combine(LongDir, icao);
            if (!Hubs.Contains(icao, StringComparer.OrdinalIgnoreCase) || !Directory.Exists(dir)) await FetchLong(http, icao, dir, ct);
            if (!Directory.Exists(dir)) return false;
            return await Task.Run(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                try
                {
                    var apt = new TrafficCore.AirportModel(d);
                    var days = Directory.GetFiles(dir, "*.json.gz").Select(f => Path.GetFileName(f)[..10]).ToList();
                    var pw = TrafficCore.PastWinds.Load(icao, apt.Map.Lat0, apt.Map.Lon0, days, Path.Combine(Root, "winds-aloft"), http);
                    var b = TrafficCore.RealBands.ForAirport(icao, apt, Root, TrafficCore.BandStore.Dir, pw.Hours > 0 ? pw : null);
                    _bandChecked[icao] = DateTime.UtcNow;
                    return b is { Bands.Count: > 0 };
                }
                finally { Thread.CurrentThread.Priority = ThreadPriority.Normal; }
            }, ct);
        }
        finally { _bandGate.Release(); }
    }

    /// <summary>The Collector's days of an airport's tracks to 200 nm that aren't here yet.</summary>
    private async Task FetchLong(HttpClient http, string icao, string dir, CancellationToken ct)
    {
        var src = Source;
        List<string> days;
        using (var doc = JsonDocument.Parse(await http.GetStringAsync($"{src}/api/status", ct)))
            days = doc.RootElement.TryGetProperty("longDays", out var ld) ? ld.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length == 10).ToList() : new();
        foreach (var day in days)
        {
            var lf = Path.Combine(dir, day + ".json.gz");
            if (File.Exists(lf)) continue;
            byte[] b;
            try { b = await http.GetByteArrayAsync($"{src}/api/long/{icao}/{day}", ct); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { b = Gzip("[]"u8.ToArray()); }
            Directory.CreateDirectory(dir);
            var tmp = lf + ".bands-tmp";
            await File.WriteAllBytesAsync(tmp, b, ct);
            File.Move(tmp, lf, true);
        }
    }

    /// <summary>World asks for an airport's bands (a pilot signed in for it): "done", "building" (at once, ahead of the others),
    /// "nolayout", "none" (no real tracks) or "failed".</summary>
    public string RequestBands(string icao)
    {
        icao = icao.Trim().ToUpperInvariant();
        if (_bandState.TryGetValue(icao, out var st) && st == "building") return st;
        if (TrafficCore.BandStore.FileOf(icao) is not null && _bandChecked.TryGetValue(icao, out var at) && DateTime.UtcNow - at < TimeSpan.FromHours(26)) return _bandState[icao] = "done";
        if (airports.Data(icao) is null) return "nolayout";
        _bandState[icao] = "building";
        log.LogInformation("Bands: {icao} asked for (a pilot's field) — next in line", icao);
        _ = Task.Run(async () =>
        {
            try { _bandState[icao] = await BuildBands(icao, CancellationToken.None) ? "done" : "none"; }
            catch (Exception ex) { _bandState[icao] = "failed"; log.LogInformation("Bands: {icao} not built: {m}", icao, ex.Message); }
        });
        return "building";
    }
    public string BandsState(string icao) => _bandState.GetValueOrDefault(icao.Trim(), "unknown");

    // ------------------------------------------------------------------ a pilot's fields, pulled as they sign in

    /// <summary>Where each pilot's field stands: pending, or done with what came of it.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool pending, string note, DateTime at)> Pulls = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Null when it hasn't been asked for.</summary>
    public static (bool pending, string note)? BandPull(string icao) => Pulls.TryGetValue(icao, out var p) ? (p.pending, p.note) : null;

    /// <summary>
    /// A pilot's departure field and destination pulled straight from the Learning PC as soon as they sign in with a flight plan (user,
    /// 30 Dec: "if a user signs in, have the system pull the users fields before injecting the sim traffic"): built there at once if
    /// need be. The traffic waits for it (the "Real tracks for the new air core" item in UpdatePrep).
    /// </summary>
    private async Task PullLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var engine = services.GetService<TrafficEngine>();
                foreach (var icao in engine?.PilotFields() ?? new())
                {
                    if (Pulls.TryGetValue(icao, out var p) && (p.pending || DateTime.UtcNow - p.at < TimeSpan.FromHours(6))) continue;
                    Pulls[icao] = (true, "asking the Learning PC…", DateTime.UtcNow);
                    _ = Task.Run(async () =>
                    {
                        string note; var again = false;
                        try { (note, again) = await PullBands(icao, ct); }
                        catch (Exception ex) { note = "the Learning PC didn't answer (" + ex.Message + ")"; again = true; }
                        if (TrafficCore.BandStore.FileOf(icao) is not null && again) note += "; using the copy here";
                        // One that couldn't be asked is tried again after 10 minutes, not 6 hours.
                        Pulls[icao] = (false, note, again ? DateTime.UtcNow.AddHours(-6).AddMinutes(10) : DateTime.UtcNow);
                        log.LogInformation("Pilot's field {icao}: real-traffic bands — {note}", icao, note);
                    }, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Pilot's fields not looked at this time ({m})", ex.Message); }
            try { await Task.Delay(TimeSpan.FromSeconds(3), ct); } catch { return; }
        }
    }

    private async Task<(string note, bool again)> PullBands(string icao, CancellationToken ct)
    {
        var s = await FindLearning(ct);
        if (s is null) return ("the Learning PC wasn't found", true);
        using var http = NewHttp(TimeSpan.FromMinutes(2));
        var ix = await FetchIndex(http, s, ct);
        if (ix is null || ix.Version != MyVersion) return ($"the Learning PC is on {ix?.Version ?? "?"}, this server on {MyVersion}", true);
        async Task<string> Ask(HttpMethod m)
        {
            using var req = new HttpRequestMessage(m, $"{s.BaseUrl}/api/bands/{icao}");
            using var resp = await http.SendAsync(req, ct);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("state", out var st) ? st.GetString() ?? "" : "";
        }
        var state = await Ask(HttpMethod.Post);
        if (state == "nolayout" && airports.Data(icao) is { } d)
        {
            using (var r = await http.PostAsJsonAsync($"{s.BaseUrl}/api/airport", d, WebJson, ct)) r.EnsureSuccessStatusCode();
            state = await Ask(HttpMethod.Post);
        }
        var until = DateTime.UtcNow.AddMinutes(10);
        while (state == "building" && DateTime.UtcNow < until)
        {
            Pulls[icao] = (true, "the Learning PC is building it now…", DateTime.UtcNow);
            await Task.Delay(2000, ct);
            state = await Ask(HttpMethod.Get);
        }
        if (state != "done") return state switch
        {
            "none" => ("no real tracks for it — LAIA's own rules there", false),
            "nolayout" => ("no layout for it yet", true),
            "building" => ("still being built after 10 minutes", true),
            _ => ("couldn't be built", true),
        };
        using var got = await http.GetAsync($"{s.BaseUrl}/api/sync/bands/{icao}", ct);
        if (!got.IsSuccessStatusCode) return ("couldn't be fetched", true);
        var mod = got.Headers.TryGetValues("X-LAIA-Modified", out var v) && DateTime.TryParse(v.FirstOrDefault(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt) ? dt.ToUniversalTime() : DateTime.UtcNow;
        if (TrafficCore.BandStore.FileOf(icao) is { } mine && File.GetLastWriteTimeUtc(mine) >= mod.AddSeconds(-1)) return ("up to date", false);
        return TrafficCore.BandStore.Put(icao, await got.Content.ReadAsByteArrayAsync(ct), mod) ? ("newest taken from the Learning PC", false) : ("the copy fetched didn't read", true);
    }

    private async Task LearningLoop(CancellationToken ct)
    {
        LinkStatus = "learning for the Hub";
        _ = Task.Run(() => RequestLoop(ct), ct);
        _ = Task.Run(() => UpdateLoop(ct), ct);
        _ = Task.Run(() => FlightTestLoop(ct), ct);   // the pilot's flights flown again (agreed 28 Dec)
        _ = Task.Run(() => BandsLoop(ct), ct);
        try { await Task.Delay(TimeSpan.FromMinutes(2), ct); } catch { return; }
        var path = Path.Combine(Root, RoundFile);
        var last = File.Exists(path) ? (await File.ReadAllTextAsync(path, ct)).Trim() : "";
        while (!ct.IsCancellationRequested)
        {
            string? newest = null;
            try { newest = await NewestCollectorDay(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Learning: the Collector didn't answer ({msg}); trying again in an hour", ex.Message); }
            // A round for each new Collector day, and once for each new version (its scoreboard).
            var key = $"{newest ?? "?"}|{MyVersion}";
            if (newest is not null && key != last)
            {
                _night.Clear();
                log.LogInformation("Learning: round started — {why}", last.Split('|')[0] != newest ? $"new Collector day {newest}" : $"new version {MyVersion}");
                try
                {
                    await RefreshAirports(ct);
                    await Pass(ct);
                    last = key;
                    Directory.CreateDirectory(Root);
                    await File.WriteAllTextAsync(path, key, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Learning: round stopped ({msg}); tried again in an hour", ex.Message); }
                MorningSummary();
            }
            if (newest is not null) Status = $"{(LastSummary.Length > 0 ? LastSummary + " — " : "")}waiting for the Collector's next day (newest {newest}, checked every hour)";
            try { await Task.Delay(TimeSpan.FromHours(1), ct); } catch { return; }
        }
    }

    private async Task<string?> NewestCollectorDay(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Learning");
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"{Source}/api/status", ct));
        if (!doc.RootElement.TryGetProperty("daysStored", out var ds)) return null;
        return ds.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).OrderByDescending(x => x, StringComparer.Ordinal).FirstOrDefault();
    }

    private async Task RequestLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await ServeRequests(ct); } catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Learning: a request stopped ({msg})", ex.Message); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch { return; }
        }
    }

    /// <summary>The airports the Hub asked for, learned one at a time ahead of the round's own (seconds each).</summary>
    private async Task ServeRequests(CancellationToken ct)
    {
        if (!ServerRole.IsLearning || _requests.IsEmpty || !await _reqGate.WaitAsync(0, ct)) return;
        try
        {
            foreach (var old in _requests.Where(kv => DateTime.UtcNow - kv.Value > TimeSpan.FromHours(1)).Select(kv => kv.Key).ToList())
            { _requests.TryRemove(old, out _); _started.TryRemove(old, out _); }
            foreach (var (icao, _) in _requests.Where(kv => !_started.ContainsKey(kv.Key)).OrderBy(kv => kv.Value).ToList())
            {
                ct.ThrowIfCancellationRequested();
                if (airports.Model(icao) is not { } m) { _started[icao] = DateTime.UtcNow; continue; }
                while (history.Busy) await Task.Delay(500, ct);
                _started[icao] = DateTime.UtcNow;
                log.LogInformation("Learning: {icao} asked for by the Hub — learning it now", icao);
                history.Want(new[] { m }, force: true);
                await Task.Delay(300, ct);
                while (history.Busy) await Task.Delay(500, ct);
            }
        }
        finally { _reqGate.Release(); }
    }

    /// <summary>The Hub asks for an airport: "done" (a profile from today's data is here), "learning", or "nolayout".</summary>
    public string RequestLearn(string icao)
    {
        icao = icao.Trim().ToUpperInvariant();
        if (history.Profile(icao) is { } p && p.Version >= AirportProfile.CurrentVersion && DateTime.UtcNow - p.LearnedUtc < TimeSpan.FromHours(26) && !_requests.ContainsKey(icao))
            return "done";
        if (airports.Data(icao) is null) return "nolayout";
        _started.TryRemove(icao, out _);
        _requests[icao] = DateTime.UtcNow;
        return "learning";
    }

    /// <summary>Where the Hub's request stands: done, learning, nolayout, failed (no profile) or kept (an older profile only).</summary>
    public string RequestState(string icao)
    {
        icao = icao.Trim().ToUpperInvariant();
        var p = history.Profile(icao);
        if (!_requests.TryGetValue(icao, out var at)) return p is null ? "unknown" : "done";
        if (p is not null && p.LearnedUtc >= at.AddSeconds(-2)) return "done";
        if (_started.TryGetValue(icao, out var st))
        {
            if (airports.Data(icao) is null) return "nolayout";
            if (!history.Busy && DateTime.UtcNow - st > TimeSpan.FromSeconds(5)) return p is null ? "failed" : "kept";
        }
        return "learning";
    }

    /// <summary>What the Learning PC has for the Hub (GET /api/sync/index).</summary>
    public object SyncIndex() => new
    {
        version = MyVersion,
        role = ServerRole.Name,
        machine = Environment.MachineName,
        layouts = airports.All().Select(x => new { icao = x.icao, scanned = x.scanned }),
        learned = history.Files().Select(x => new { icao = x.icao, modified = x.modified }),
        files = SyncFiles.Select(n => Path.Combine(ModelDir, n)).Where(File.Exists).Select(f => new { name = Path.GetFileName(f), modified = File.GetLastWriteTimeUtc(f) }),
        network = File.Exists(NetworkFile) ? File.GetLastWriteTimeUtc(NetworkFile) : (DateTime?)null,
        bands = TrafficCore.BandStore.Files().Select(x => new { icao = x.icao, modified = x.modified }),
    };

    /// <summary>One of the files in <see cref="SyncFiles"/>, or null.</summary>
    public static string? SyncFile(string name) =>
        SyncFiles.Contains(name) && File.Exists(Path.Combine(ModelDir, name)) ? Path.Combine(ModelDir, name) : null;

    /// <summary>
    /// The Learning PC updates itself (user, 24 Dec: one release updates all three boxes): every morning at 05:15,
    /// after the Hub's own update, the newest LAIA Learning Setup from GitHub, installed silently when there is one.
    /// </summary>
    private async Task UpdateLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            var next = now.Date.AddHours(5).AddMinutes(15);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, ct); } catch { return; }
            try
            {
                var (ok, message) = await services.GetRequiredService<Updater>().UpdateAsync();
                log.LogInformation("Nightly update check: {msg}", message);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Nightly update check failed ({msg})", ex.Message); }
        }
    }

    // ------------------------------------------------------------------ the Hub

    private sealed record IndexLayout(string Icao, DateTime Scanned);
    private sealed record IndexFile(string Icao, DateTime Modified);
    private sealed record IndexModel(string Name, DateTime Modified);
    private sealed record SyncIndexDto(string Version, string Role, string Machine, List<IndexLayout> Layouts, List<IndexFile> Learned, List<IndexModel> Files, DateTime? Network = null, List<IndexFile>? Bands = null);

    private static string NetworkFile => Path.Combine(Paths.DataDir, "network.tsv.gz");

    /// <summary>World's whole-sky timetable kept the same as the Hub's: the newer one wins (the file keeps the source's
    /// time, so it isn't sent back).</summary>
    private async Task<string> SyncNetwork(HttpClient http, ServerInfo s, DateTime? theirs, CancellationToken ct)
    {
        var mine = File.Exists(NetworkFile) ? File.GetLastWriteTimeUtc(NetworkFile) : (DateTime?)null;
        var net = services.GetRequiredService<NetworkStore>();
        if (theirs is { } t && (mine is null || t > mine.Value.AddMinutes(1)))
        {
            await using var st = await http.GetStreamAsync($"{s.BaseUrl}/api/sync/network", ct);
            var n = await net.AddAsync(st, ct);
            if (n > 0 && File.Exists(NetworkFile)) File.SetLastWriteTimeUtc(NetworkFile, t);
            return n > 0 ? $"; whole-sky timetable taken ({n:N0} flights a week)" : "";
        }
        if (mine is { } m && (theirs is null || m > theirs.Value.AddMinutes(1)))
        {
            using var content = new ByteArrayContent(await File.ReadAllBytesAsync(NetworkFile, ct));
            using var resp = await http.PostAsync($"{s.BaseUrl}/api/network", content, ct);
            return resp.IsSuccessStatusCode ? "; whole-sky timetable sent to it" : "";
        }
        return "";
    }

    private (ServerInfo server, DateTime at)? _learningPc;
    private string _saidMismatch = "", _saidMissing = "";

    private async Task HubLoop(CancellationToken ct)
    {
        history.Remote = RemoteLearn;
        Status = "takes airports, models and the scoreboard from the Learning PC";
        LinkStatus = "looking for the Learning PC";
        _ = Task.Run(() => PullLoop(ct), ct);
        log.LogInformation("Hub: airports, trained models and the scoreboard come from the Learning PC (checked every 10 minutes); nothing is learned here unless the Learning PC can't be reached");
        try { await Task.Delay(TimeSpan.FromMinutes(2), ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            try { await HubSync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { LinkStatus = "Learning PC: not checked (" + ex.Message + ")"; log.LogInformation("Hub: Learning PC not checked this time ({msg})", ex.Message); }
            // Every 10 minutes (every hour until 30 Dec: 59 airports' bands sat finished on the Learning PC while the user flew).
            try { await Task.Delay(TimeSpan.FromMinutes(10), ct); } catch { return; }
        }
    }

    private static HttpClient NewHttp(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Hub");
        return http;
    }

    /// <summary>The Learning PC: the address in the "learning_address" setting (or LAIA_LEARNING), else found on the network.</summary>
    private async Task<ServerInfo?> FindLearning(CancellationToken ct, bool fresh = false)
    {
        if (!fresh && _learningPc is { } c && DateTime.UtcNow - c.at < TimeSpan.FromMinutes(10)) return c.server;
        var addr = settings.Get("learning_address") ?? Environment.GetEnvironmentVariable("LAIA_LEARNING");
        ServerInfo? found = null;
        if (!string.IsNullOrWhiteSpace(addr)) found = await ServerChoice.ProbeAsync(addr, TimeSpan.FromSeconds(5), ct);
        else found = (await Discovery.FindServersAsync(TimeSpan.FromSeconds(3), ct, "LAIA-Learning")).FirstOrDefault();
        _learningPc = found is null ? null : (found, DateTime.UtcNow);
        return found;
    }

    private async Task<SyncIndexDto?> FetchIndex(HttpClient http, ServerInfo s, CancellationToken ct) =>
        await http.GetFromJsonAsync<SyncIndexDto>($"{s.BaseUrl}/api/sync/index", WebJson, ct);

    private async Task<bool> HubSync(CancellationToken ct) => await SyncFrom(await FindLearning(ct, fresh: true), "Learning PC", ct);

    /// <summary>
    /// World (Release B, decided 25 Dec: "Learning → Hub → World"): everything from the Hub every 10 minutes — layouts,
    /// airport profiles, models, the scoreboard's decisions and the whole-sky timetable — kept here, so World flies on if
    /// the Hub restarts; the layouts and timetable pilots' sims sent World go up to the Hub. An airport World doesn't know
    /// is asked of the Learning PC straight away (seconds); the Hub takes it from Learning within the hour.
    /// </summary>
    private async Task WorldLoop(CancellationToken ct)
    {
        history.Remote = RemoteLearn;
        Status = "takes airports, models and the timetable from the Hub";
        LinkStatus = "looking for the Hub";
        _ = Task.Run(() => PullLoop(ct), ct);
        log.LogInformation("World: airports, models, the scoreboard and the whole-sky timetable come from the Hub (checked every 10 minutes); a new airport is asked of the Learning PC at once");
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            try { await SyncFrom(await LogShipper.FindHub(settings, ct), "Hub", ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { LinkStatus = "Hub: not checked (" + ex.Message + ")"; log.LogInformation("World: Hub not checked this time ({msg})", ex.Message); }
            try { await Task.Delay(TimeSpan.FromMinutes(10), ct); } catch { return; }
        }
    }

    /// <summary>The files newer at the source taken (the Hub from Learning; World from the Hub), and what the source lacks
    /// handed to it — only on the same version.</summary>
    private async Task<bool> SyncFrom(ServerInfo? s, string label, CancellationToken ct)
    {
        var who = ServerRole.IsWorld ? "World" : "Hub";
        if (s is null)
        {
            LinkStatus = $"{label} not found on the network — using the airports and models here";
            if (_saidMissing != DateTime.Now.ToString("yyyyMMdd")) { _saidMissing = DateTime.Now.ToString("yyyyMMdd"); log.LogInformation("{who}: no {label} found on the network; using the airports and models here (checked again every 10 minutes)", who, label); }
            return false;
        }
        using var http = NewHttp(TimeSpan.FromMinutes(5));
        var ix = await FetchIndex(http, s, ct);
        if (ix is null) return false;
        if (ix.Version != MyVersion)
        {
            LinkStatus = $"{label} {ix.Machine} is on {ix.Version}, this server on {MyVersion} — nothing taken until both are on the same version";
            if (_saidMismatch != ix.Version) { _saidMismatch = ix.Version; log.LogInformation("{who}: {label} {m} is on {v}, this server on {me}: nothing taken from it until both are on the same version", who, label, ix.Machine, ix.Version, MyVersion); }
            return false;
        }
        _saidMismatch = "";
        var engine = services.GetService<TrafficEngine>();
        var inUse = (engine?.AirportsInUse() ?? new()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var waiting = new List<string>();

        // 1. Layouts pilots' sims sent here that Learning doesn't have (or has older): handed over, so it learns them too.
        var theirs = ix.Layouts.GroupBy(l => l.Icao, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Scanned, StringComparer.OrdinalIgnoreCase);
        var sent = 0;
        foreach (var (icao, scanned) in airports.All())
        {
            ct.ThrowIfCancellationRequested();
            if (theirs.TryGetValue(icao, out var t) && scanned <= t.AddMinutes(1)) continue;
            if (airports.Data(icao) is not { } d) continue;
            using var resp = await http.PostAsJsonAsync($"{s.BaseUrl}/api/airport", d, WebJson, ct);
            if (resp.IsSuccessStatusCode) sent++;
        }

        // 2. Layouts Learning has that are newer than here (its 477, read from MSFS over the months).
        var took = 0;
        foreach (var (icao, scanned) in theirs)
        {
            ct.ThrowIfCancellationRequested();
            if (airports.Data(icao) is { } mine && scanned <= mine.ScannedUtc.AddMinutes(1)) continue;
            if (inUse.Contains(icao)) { waiting.Add(icao); continue; }
            var d = await http.GetFromJsonAsync<AirportData>($"{s.BaseUrl}/api/sync/layout/{icao}", WebJson, ct);
            if (d is null || d.Icao.Length == 0) continue;
            airports.Add(d, quiet: true);
            took++;
        }

        // 3. Airport profiles newer on Learning.
        var mineFiles = history.Files().ToDictionary(f => f.icao, f => f.modified, StringComparer.OrdinalIgnoreCase);
        var profiles = 0;
        foreach (var f in ix.Learned)
        {
            ct.ThrowIfCancellationRequested();
            if (mineFiles.TryGetValue(f.Icao, out var m) && f.Modified <= m.AddSeconds(1)) continue;
            if (inUse.Contains(f.Icao)) { waiting.Add(f.Icao); continue; }
            if (await FetchProfile(http, s, f.Icao, ct)) profiles++;
        }

        // 3b. The real-traffic bands (the new air core's), newer on the other box; one in use is replaced once nobody is there.
        var mineBands = TrafficCore.BandStore.Files().ToDictionary(f => f.icao, f => f.modified, StringComparer.OrdinalIgnoreCase);
        var bands = 0;
        foreach (var f in ix.Bands ?? new())
        {
            ct.ThrowIfCancellationRequested();
            if (mineBands.TryGetValue(f.Icao, out var bm))
            {
                if (f.Modified <= bm.AddSeconds(1)) continue;
                if (inUse.Contains(f.Icao)) { waiting.Add(f.Icao); continue; }
            }
            if (TrafficCore.BandStore.Put(f.Icao, await http.GetByteArrayAsync($"{s.BaseUrl}/api/sync/bands/{f.Icao}", ct), f.Modified.ToUniversalTime())) bands++;
        }
        if (bands > 0) log.LogInformation("{who}: {n} airports' real-traffic bands taken from the {label}", who, bands, label);

        // 4. The trained models, the scoreboard's decisions and the general pattern: only while nobody flies.
        var models = new List<string>();
        var held = false;
        foreach (var f in ix.Files.Where(f => SyncFiles.Contains(f.Name)))
        {
            var local = Path.Combine(ModelDir, f.Name);
            if (File.Exists(local) && File.GetLastWriteTimeUtc(local) >= f.Modified.AddSeconds(-1)) continue;
            if (SomeoneFlying) { held = true; continue; }
            Directory.CreateDirectory(ModelDir);
            var tmp = local + ".download";
            await File.WriteAllBytesAsync(tmp, await http.GetByteArrayAsync($"{s.BaseUrl}/api/sync/file/{f.Name}", ct), ct);
            var reads = f.Name switch
            {
                "atc.json" => AtcModel.Load(tmp) is not null,
                "techniques.json" => TechniqueModel.Load(tmp) is not null,
                _ => Parses(tmp),
            };
            if (!reads) { File.Delete(tmp); log.LogInformation("{who}: {n} from the {label} didn't read; kept the one here", who, f.Name, label); continue; }
            File.Move(tmp, local, true);
            File.SetLastWriteTimeUtc(local, f.Modified);
            models.Add(f.Name);
        }
        if (models.Any(n => n.StartsWith("atc"))) LoadAtc();
        if (models.Any(n => n.StartsWith("techniques"))) LoadTechniques();
        if (models.Contains("general-shape.json")) LoadShape();

        // The hubs whose layout no box has yet: LAIA Sim is asked for them a few at a time while MSFS runs.
        MissingLayouts = Hubs.Where(h => airports.Data(h) is null).ToList();

        var w = waiting.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // 5. World: the whole-sky timetable, both ways — newer from the Hub, or the one a pilot's LAIA Sim sent here up to it.
        var net = "";
        if (ServerRole.IsWorld) net = await SyncNetwork(http, s, ix.Network, ct);

        LinkStatus = $"in step with the {label} {ix.Machine} ({ix.Version}), checked {DateTime.Now:dd MMM HH:mm}" + net +
                     (w.Count > 0 ? $"; waiting until nobody is at {string.Join(", ", w)}" : "") + (held ? "; new models wait until nobody is flying" : "");
        if (sent + took + profiles + models.Count > 0 || w.Count > 0 || held)
            log.LogInformation("{who}: from the {label} {m} ({v}): {p} airport profiles, {t} layouts{models}; {s} layouts sent to it{wait}{held}{net}",
                who, label, ix.Machine, ix.Version, profiles, took, models.Count > 0 ? ", " + string.Join(", ", models) : "", sent,
                w.Count > 0 ? $"; {string.Join(", ", w)} taken once nobody is at or headed to them" : "", held ? "; new models taken once nobody is flying" : "", net);
        return true;
    }

    private static bool Parses(string path)
    {
        try { using var _ = JsonDocument.Parse(File.ReadAllText(path)); return true; } catch { return false; }
    }

    private async Task<bool> FetchProfile(HttpClient http, ServerInfo s, string icao, CancellationToken ct)
    {
        using var resp = await http.GetAsync($"{s.BaseUrl}/api/sync/learned/{icao}", ct);
        if (!resp.IsSuccessStatusCode) return false;
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        var mod = resp.Headers.TryGetValues("X-LAIA-Modified", out var v) && DateTime.TryParse(v.FirstOrDefault(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)
            ? d.ToUniversalTime() : DateTime.UtcNow;
        return history.Replace(icao, bytes, mod);
    }

    /// <summary>
    /// An airport the Hub needs: the Learning PC asked to learn it (its layout sent first if it hasn't one), waited for
    /// (seconds from the Collector; up to 4 minutes), and its profile taken. False when Learning can't be reached, is on
    /// another version, or couldn't learn it — then the Hub uses what it has, and learns it itself only as the last resort.
    /// </summary>
    private async Task<bool> RemoteLearn(AirportModel a, CancellationToken ct)
    {
        var s = await FindLearning(ct);
        if (s is null) return false;
        using var http = NewHttp(TimeSpan.FromSeconds(30));
        var ix = await FetchIndex(http, s, ct);
        if (ix is null || ix.Version != MyVersion) { log.LogInformation("Learning request: {icao} not asked of the Learning PC (it is on {v}, this server on {me})", a.Icao, ix?.Version ?? "?", MyVersion); return false; }
        async Task<string> Ask(HttpMethod m)
        {
            using var req = new HttpRequestMessage(m, $"{s.BaseUrl}/api/learn/{a.Icao}");
            using var resp = await http.SendAsync(req, ct);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("state", out var st) ? st.GetString() ?? "" : "";
        }
        var state = await Ask(HttpMethod.Post);
        if (state == "nolayout" && airports.Data(a.Icao) is { } d)
        {
            using (var r = await http.PostAsJsonAsync($"{s.BaseUrl}/api/airport", d, WebJson, ct)) r.EnsureSuccessStatusCode();
            state = await Ask(HttpMethod.Post);
        }
        log.LogInformation("Learning request: {icao} asked of the Learning PC {m} ({state})", a.Icao, s.Machine, state);
        var until = DateTime.UtcNow.AddMinutes(4);
        while (state == "learning" && DateTime.UtcNow < until)
        {
            await Task.Delay(2000, ct);
            state = await Ask(HttpMethod.Get);
        }
        if (state is "done" or "kept" && await FetchProfile(http, s, a.Icao, ct))
        {
            log.LogInformation("Learning request: {icao} learned on the Learning PC and taken{old}", a.Icao, state == "kept" ? " (its older profile: today's learning didn't finish there)" : "");
            return true;
        }
        log.LogInformation("Learning request: the Learning PC couldn't learn {icao} ({state})", a.Icao, state);
        return false;
    }
}
