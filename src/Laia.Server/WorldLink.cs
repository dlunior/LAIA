using System.Text.Json;
using Laia.Common;

namespace Laia.Server;

/// <summary>
/// LAIA World, Release B (user, 25 Dec): the Hub (NAS) is the one address pilots use. It tells LAIA Sim where World is
/// running — the NUC when it answers on the same version, otherwise the Hub itself (the backup) — and LAIA Sim follows
/// it: to the Hub when the NUC goes down, back to the NUC at once when it returns (decided: immediate handback,
/// everyone together). The live traffic goes straight to World, never through the Hub.
/// </summary>
public sealed class WorldLocator(ServerState state, SettingsStore settings, ILogger<WorldLocator> log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ServerInfo? _found;           // the World box last found on the network
    private DateTime _foundAt = DateTime.MinValue;
    private (ServerInfo? world, DateTime at) _active = (null, DateTime.MinValue);
    private bool? _wasUp;
    private bool _stoodIn;   // World had been up and went down: the Hub stood in (a later return is a hand-back)

    /// <summary>The World box pilots should fly with, or null for "this box" (not the Hub, or World isn't answering).</summary>
    public async Task<ServerInfo?> Active(CancellationToken ct, bool pilot = false)
    {
        if (!ServerRole.IsHub) return null;
        if (pilot) WindsAloftReader.PilotSeenUtc = DateTime.UtcNow;   // a pilot's LAIA Sim asking: pilots are about
        await _gate.WaitAsync(ct);
        try
        {
            if (DateTime.UtcNow - _active.at < TimeSpan.FromSeconds(5)) return _active.world;
            ServerInfo? up = null;
            var addr = settings.Get("world_address") ?? Environment.GetEnvironmentVariable("LAIA_WORLD");
            if (!string.IsNullOrWhiteSpace(addr))
                up = await ServerChoice.ProbeAsync(addr, TimeSpan.FromSeconds(2), ct);
            else
            {
                // Found on the network at most once a minute; its status asked every 5 s.
                if (_found is null || DateTime.UtcNow - _foundAt > TimeSpan.FromMinutes(1))
                {
                    var f = (await Discovery.FindServersAsync(TimeSpan.FromSeconds(2), ct)).FirstOrDefault(s => s.Role == ServerRole.World);
                    if (f is not null) _found = f;
                    _foundAt = DateTime.UtcNow;
                }
                if (_found is not null) up = await ServerChoice.ProbeAsync($"{_found.Scheme}://{_found.Address}:{_found.Port}", TimeSpan.FromSeconds(2), ct);
            }
            if (up is not null && (up.Role != ServerRole.World || up.Version != state.Version)) up = null;
            var isUp = up is not null;
            if (_wasUp != isUp)
            {
                if (isUp) { log.LogInformation("World: {m} ({v}) answering — pilots fly with it{back}", up!.Machine, up.Version, _stoodIn ? " (handed back from the Hub)" : ""); _stoodIn = false; }
                else if (_wasUp == true) { log.LogInformation("World: {m} not answering on {v} — the Hub stands in for it until it's back", _found?.Machine ?? "the World box", state.Version); _stoodIn = true; }
                else log.LogInformation("World: no World box answering on {v} — pilots fly with the Hub", state.Version);
                _wasUp = isUp;
            }
            _active = (up, DateTime.UtcNow);
            return up;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The Hub's status line about World, for the control page.</summary>
    public string Line => _wasUp switch
    {
        true => $"World: {_active.world?.Machine} — pilots fly with it",
        false => _found is null ? "World: none found — the Hub runs the world" : $"World: {_found.Machine} not answering — the Hub stands in",
        _ => "",
    };
}

/// <summary>
/// Release B (decided 25 Dec: "all logs and replays collected on the Hub"): World and Learning send their logs and
/// replay tracks to the Hub as they're written — new bytes every minute, the last two days' files — kept there in a
/// folder per box (data/boxes/{machine}/logs and /tracks), so the NAS's L: drive has all three side by side.
/// </summary>
public sealed class LogShipper(SettingsStore settings, ILogger<LogShipper> log) : BackgroundService
{
    private readonly Dictionary<string, long> _sent = new(StringComparer.OrdinalIgnoreCase);
    private ServerInfo? _hub;
    private DateTime _hubAt = DateTime.MinValue;
    private bool _said;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!(ServerRole.IsWorld || ServerRole.IsLearning)) return;
        try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            try { await Ship(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogDebug("Logs not sent this time ({msg})", ex.Message); _hub = null; }
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch { return; }
        }
    }

    /// <summary>The Hub: the "hub_address" setting (or LAIA_HUB), else found on the network.</summary>
    public static async Task<ServerInfo?> FindHub(SettingsStore settings, CancellationToken ct)
    {
        var addr = settings.Get("hub_address") ?? Environment.GetEnvironmentVariable("LAIA_HUB");
        if (!string.IsNullOrWhiteSpace(addr)) return await ServerChoice.ProbeAsync(addr, TimeSpan.FromSeconds(5), ct);
        return (await Discovery.FindServersAsync(TimeSpan.FromSeconds(3), ct)).FirstOrDefault(s => s.Role == ServerRole.Hub);
    }

    private async Task Ship(CancellationToken ct)
    {
        if (_hub is null || DateTime.UtcNow - _hubAt > TimeSpan.FromMinutes(30))
        {
            _hub = await FindHub(settings, ct); _hubAt = DateTime.UtcNow;
            if (_hub is null) return;
            // What the Hub already has (after a restart of either box nothing is sent twice).
            using var h0 = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            try
            {
                var have = JsonSerializer.Deserialize<Dictionary<string, long>>(await h0.GetStringAsync($"{_hub.BaseUrl}/api/ingest/{Environment.MachineName}", ct)) ?? new();
                foreach (var (k, v) in have) _sent[k] = v;
            }
            catch { }
            if (!_said) { _said = true; log.LogInformation("Logs and replay tracks sent to the Hub {m} as they're written", _hub.Machine); }
        }
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        var cutoff = DateTime.UtcNow.AddDays(-2);
        var files = new List<(string kind, string path)>();
        if (Directory.Exists(Paths.LogsDir))
            // The dated logs only: server.log and learning.log are the same lines again (25 Dec: everything was sent twice).
            files.AddRange(Directory.GetFiles(Paths.LogsDir, "*.log").Where(f => File.GetLastWriteTimeUtc(f) > cutoff && Path.GetFileName(f) is not ("server.log" or "learning.log")).Select(f => ("logs", f)));
        var td = Laia.Server.TrafficCore.TrackRecorder.Dir;
        if (Directory.Exists(td))
            files.AddRange(Directory.GetFiles(td, "tracks-*").Where(f => File.GetLastWriteTimeUtc(f) > cutoff).Select(f => ("tracks", f)));
        foreach (var (kind, path) in files)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            var key = kind + "/" + name;
            long len;
            try { len = new FileInfo(path).Length; } catch { continue; }
            var from = _sent.TryGetValue(key, out var s) ? s : 0;
            if (from > len) from = 0;   // started again (a new file of the same name)
            while (from < len)
            {
                var n = (int)Math.Min(len - from, 8_000_000);
                var buf = new byte[n];
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Seek(from, SeekOrigin.Begin);
                    var got = 0;
                    while (got < n) { var r = await fs.ReadAsync(buf.AsMemory(got, n - got), ct); if (r <= 0) break; got += r; }
                    n = got;
                }
                if (n == 0) break;
                using var content = new ByteArrayContent(buf, 0, n);
                using var resp = await http.PostAsync($"{_hub.BaseUrl}/api/ingest/{Environment.MachineName}/{kind}/{name}?from={from}", content, ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.Conflict)
                {
                    // The Hub has a different length: carry on from what it has (or from the start).
                    var theirs = long.TryParse(await resp.Content.ReadAsStringAsync(ct), out var t) ? t : 0;
                    from = theirs <= len ? theirs : 0;
                    if (from == len) break;
                    continue;
                }
                resp.EnsureSuccessStatusCode();
                from += n;
            }
            _sent[key] = from;
        }
    }

    // ------------------------------------------------------------------ the Hub's side

    private static string BoxDir(string machine, string kind) => Path.Combine(Paths.DataDir, "boxes", machine, kind);
    private static bool Safe(string s) => s.Length is > 0 and < 120 && s.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.') && !s.StartsWith('.');

    /// <summary>What the Hub has from a box: "kind/name" → bytes.</summary>
    public static Dictionary<string, long> Have(string machine)
    {
        var res = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (!Safe(machine)) return res;
        foreach (var kind in new[] { "logs", "tracks" })
        {
            var d = BoxDir(machine, kind);
            if (!Directory.Exists(d)) continue;
            foreach (var f in Directory.GetFiles(d)) res[kind + "/" + Path.GetFileName(f)] = new FileInfo(f).Length;
        }
        return res;
    }

    /// <summary>Every box's files on the Hub (flight tests, 28 Dec: the Learning PC copies the World boxes' recordings).</summary>
    public static Dictionary<string, Dictionary<string, long>> AllHave()
    {
        var res = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(Paths.DataDir, "boxes");
        if (!ServerRole.IsHub || !Directory.Exists(root)) return res;
        foreach (var d in Directory.GetDirectories(root)) { var m = Path.GetFileName(d); if (Safe(m)) res[m] = Have(m); }
        return res;
    }

    /// <summary>One of a box's files on the Hub (read-only), or not found.</summary>
    public static IResult BoxFile(string machine, string kind, string name)
    {
        if (!ServerRole.IsHub || !Safe(machine) || kind is not ("logs" or "tracks") || !Safe(name)) return Results.NotFound();
        var path = Path.Combine(BoxDir(machine, kind), name);
        if (!File.Exists(path)) return Results.NotFound();
        return Results.Stream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), "application/octet-stream");
    }

    /// <summary>New bytes from a box: appended when "from" is where the Hub's copy ends (0 starts it again); otherwise
    /// the Hub's length is returned so the box carries on from there.</summary>
    public static async Task<IResult> Ingest(string machine, string kind, string name, long from, Stream body, CancellationToken ct)
    {
        if (!ServerRole.IsHub || !Safe(machine) || kind is not ("logs" or "tracks") || !Safe(name)) return Results.NotFound();
        var dir = BoxDir(machine, kind);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var have = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (from != 0 && from != have) return Results.Text(have.ToString(), "text/plain", statusCode: 409);
        await using (var fs = new FileStream(path, from == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.Read))
            await body.CopyToAsync(fs, ct);
        return Results.Ok();
    }
}
