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

    private async Task LearningLoop(CancellationToken ct)
    {
        LinkStatus = "learning for the Hub";
        _ = Task.Run(() => RequestLoop(ct), ct);
        _ = Task.Run(() => UpdateLoop(ct), ct);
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
    private sealed record SyncIndexDto(string Version, string Role, string Machine, List<IndexLayout> Layouts, List<IndexFile> Learned, List<IndexModel> Files);

    private (ServerInfo server, DateTime at)? _learningPc;
    private string _saidMismatch = "", _saidMissing = "";

    private async Task HubLoop(CancellationToken ct)
    {
        history.Remote = RemoteLearn;
        Status = "takes airports, models and the scoreboard from the Learning PC";
        LinkStatus = "looking for the Learning PC";
        log.LogInformation("Hub: airports, trained models and the scoreboard come from the Learning PC (checked every hour); nothing is learned here unless the Learning PC can't be reached");
        try { await Task.Delay(TimeSpan.FromMinutes(2), ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            var ok = false;
            try { ok = await HubSync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { LinkStatus = "Learning PC: not checked (" + ex.Message + ")"; log.LogInformation("Hub: Learning PC not checked this time ({msg})", ex.Message); }
            // Every hour once in step; every 10 minutes while it can't be (not found, or another version — after an update).
            try { await Task.Delay(ok ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(10), ct); } catch { return; }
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

    private async Task<bool> HubSync(CancellationToken ct)
    {
        var s = await FindLearning(ct, fresh: true);
        if (s is null)
        {
            LinkStatus = "Learning PC not found on the network — using the airports and models here";
            if (_saidMissing != DateTime.Now.ToString("yyyyMMdd")) { _saidMissing = DateTime.Now.ToString("yyyyMMdd"); log.LogInformation("Hub: no Learning PC found on the network; using the airports and models here (checked again every 10 minutes)"); }
            return false;
        }
        using var http = NewHttp(TimeSpan.FromMinutes(5));
        var ix = await FetchIndex(http, s, ct);
        if (ix is null) return false;
        if (ix.Version != MyVersion)
        {
            LinkStatus = $"Learning PC {ix.Machine} is on {ix.Version}, this server on {MyVersion} — nothing taken until both are on the same version";
            if (_saidMismatch != ix.Version) { _saidMismatch = ix.Version; log.LogInformation("Hub: Learning PC {m} is on {v}, this server on {me}: nothing taken from it until both are on the same version", ix.Machine, ix.Version, MyVersion); }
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
            if (!reads) { File.Delete(tmp); log.LogInformation("Hub: {n} from the Learning PC didn't read; kept the one here", f.Name); continue; }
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
        LinkStatus = $"in step with the Learning PC {ix.Machine} ({ix.Version}), checked {DateTime.Now:dd MMM HH:mm}" +
                     (w.Count > 0 ? $"; waiting until nobody is at {string.Join(", ", w)}" : "") + (held ? "; new models wait until nobody is flying" : "");
        if (sent + took + profiles + models.Count > 0 || w.Count > 0 || held)
            log.LogInformation("Hub: from the Learning PC {m} ({v}): {p} airport profiles, {t} layouts{models}; {s} layouts sent to it{wait}{held}",
                ix.Machine, ix.Version, profiles, took, models.Count > 0 ? ", " + string.Join(", ", models) : "", sent,
                w.Count > 0 ? $"; {string.Join(", ", w)} taken once nobody is at or headed to them" : "", held ? "; new models taken once nobody is flying" : "");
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
        if (ix is null || ix.Version != MyVersion) { log.LogInformation("Hub: {icao} not asked of the Learning PC (it is on {v}, this server on {me})", a.Icao, ix?.Version ?? "?", MyVersion); return false; }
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
        log.LogInformation("Hub: {icao} asked of the Learning PC {m} ({state})", a.Icao, s.Machine, state);
        var until = DateTime.UtcNow.AddMinutes(4);
        while (state == "learning" && DateTime.UtcNow < until)
        {
            await Task.Delay(2000, ct);
            state = await Ask(HttpMethod.Get);
        }
        if (state is "done" or "kept" && await FetchProfile(http, s, a.Icao, ct))
        {
            log.LogInformation("Hub: {icao} learned on the Learning PC and taken{old}", a.Icao, state == "kept" ? " (its older profile: today's learning didn't finish there)" : "");
            return true;
        }
        log.LogInformation("Hub: the Learning PC couldn't learn {icao} ({state})", a.Icao, state);
        return false;
    }
}
