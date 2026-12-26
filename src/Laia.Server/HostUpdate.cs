using System.Text.Json;
using Laia.Common;

namespace Laia.Server;

/// <summary>
/// Updating the server boxes that run LAIA in a container — the NAS and the NUC (LAIA World, user 24–25 Dec: "one
/// release updates all three boxes", "Update all now" on the Hub, a restart only when there's a new version).
/// A container can't replace itself, so LAIA writes a small helper script into its data folder; the box's own
/// scheduled task (DSM's Task Scheduler on the NAS, cron on the NUC) runs it every 5 minutes as root. The helper pulls
/// the newest image and recreates the container only if the image changed — once a night after 04:30, and at once when
/// the control page asks (an "update-now" file in the data folder).
/// </summary>
public static class HostUpdate
{
    public static bool InContainer => Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
    private static string Script => Path.Combine(Paths.DataDir, "laia-host-update.sh");
    private static string Flag => Path.Combine(Paths.DataDir, "update-now");
    private static string Seen => Path.Combine(Paths.DataDir, "host-update.seen");
    private static string LogFile => Path.Combine(Paths.LogsDir, "host-update.log");

    /// <summary>The helper has run in the last 15 minutes (the box's scheduled task is set up).</summary>
    public static bool HelperRunning => File.Exists(Seen) && DateTime.UtcNow - File.GetLastWriteTimeUtc(Seen) < TimeSpan.FromMinutes(15);

    /// <summary>Written at every start, so a new release brings its newest helper with it.</summary>
    public static void WriteScript(ILogger log)
    {
        if (!InContainer) return;
        try
        {
            Directory.CreateDirectory(Paths.DataDir);
            File.WriteAllText(Script, ScriptText.Replace("\r\n", "\n"));
            log.LogInformation("Update helper written to the data folder (the box's scheduled task runs it every 5 minutes): {state}",
                HelperRunning ? "it is running" : "not running yet — the box's task needs setting up");
        }
        catch (Exception ex) { log.LogInformation("Update helper not written ({msg})", ex.Message); }
    }

    /// <summary>The control page asks for an update: the helper picks it up within 5 minutes — once nobody flying on this
    /// box is in the air (user, 26 Dec: "Update all now" restarted World at 22,000 ft and the traffic around him was
    /// rebuilt from scratch). Asked again within 15 minutes while held, it updates anyway.</summary>
    public static (bool ok, string message) Request()
    {
        if (!InContainer) return (false, "This box doesn't run in a container.");
        if (!HelperRunning)
            return (false, "This box's update helper isn't running yet: its scheduled task needs setting up once (Claude has the steps). It updates itself only when that's done.");
        var who = AirborneWho?.Invoke();
        if (who is not null)
        {
            var again = File.Exists(Flag) && File.ReadAllText(Flag).StartsWith("held") && DateTime.UtcNow - File.GetLastWriteTimeUtc(Flag) < TimeSpan.FromMinutes(15);
            if (again)
            {
                File.WriteAllText(Flag, "force " + DateTime.UtcNow.ToString("o"));
                return (true, $"Updating anyway (asked twice): within 5 minutes it restarts on the newest LAIA — {who}'s traffic is rebuilt.");
            }
            File.WriteAllText(Flag, "held " + DateTime.UtcNow.ToString("o"));
            return (true, $"World will update after {who} lands (press Update all now again to update anyway).");
        }
        File.WriteAllText(Flag, DateTime.UtcNow.ToString("o"));
        return (true, "Update asked for: within 5 minutes it fetches the newest LAIA and restarts if there's a new version.");
    }

    /// <summary>Who is in the air flying on this box (null when nobody): set at start.</summary>
    public static Func<string?>? AirborneWho { get; set; }
    private static string Hold => Path.Combine(Paths.DataDir, "update-hold");

    /// <summary>Every 30 s: the "update-hold" file is kept fresh while someone is in the air here, so the helper waits
    /// (the nightly update too); removed when everyone's down.</summary>
    public static async Task HoldLoop(ILogger log, CancellationToken ct)
    {
        if (!InContainer) return;
        string? was = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var who = AirborneWho?.Invoke();
                if (who is not null) File.WriteAllText(Hold, who);
                else if (File.Exists(Hold)) File.Delete(Hold);
                if (who != was && (who is null) != (was is null))
                    log.LogInformation(who is not null ? "Updates held: {who} is in the air (this box updates once everyone's down)" : "Updates no longer held: nobody in the air{x}", who ?? "", File.Exists(Flag) ? " — the update asked for goes ahead" : "");
                was = who;
            }
            catch { }
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One line for the control page: how this box updates and when it last did.</summary>
    public static string Summary()
    {
        if (!InContainer) return OperatingSystem.IsWindows() ? "updates itself every morning at 05:15" : "";
        if (!HelperRunning) return "update helper not set up yet";
        try
        {
            if (File.Exists(LogFile))
            {
                var last = File.ReadLines(LogFile).LastOrDefault(l => l.StartsWith("---- "));
                if (last is not null) return "update helper running; last update check " + last[5..];
            }
        }
        catch { }
        return "update helper running";
    }

    private const string ScriptText = """
#!/bin/bash
# LAIA update helper — written by LAIA into its data folder at every start. The box's scheduled task runs it every
# 5 minutes as root. It updates once a night after 04:30, and at once when the control page asks ("update-now").
# "up -d" recreates the server only if the newest image differs from the running one: no restart otherwise.
export PATH="$PATH:/usr/local/bin:/usr/bin:/bin"
D="$(cd "$(dirname "$0")" && pwd)"
touch "$D/host-update.seen"
why=""
# Held while a pilot flying on this box is in the air (LAIA keeps "update-hold" fresh then): the asked-for update waits,
# and so does the nightly one — unless the control page was asked twice ("force").
hold=""
if [ -n "$(find "$D/update-hold" -mmin -2 2>/dev/null)" ]; then hold=1; fi
if [ -f "$D/update-now" ]; then
  if [ -n "$hold" ] && ! grep -q '^force' "$D/update-now"; then exit 0; fi
  rm -f "$D/update-now"; why="asked from the control page"
fi
today=$(date +%F); now=$(date +%H%M)
if [ -z "$why" ] && [ -z "$hold" ] && (( 10#$now >= 430 )) && [ "$(cat "$D/host-update.night" 2>/dev/null)" != "$today" ]; then
  echo "$today" > "$D/host-update.night"; why="nightly"
fi
[ -n "$why" ] || exit 0
mkdir -p "$D/logs"
{
  echo "---- $(date '+%F %T') ($why)"
  C=laia-server
  P=$(docker inspect $C --format '{{ index .Config.Labels "com.docker.compose.project" }}' 2>/dev/null)
  W=$(docker inspect $C --format '{{ index .Config.Labels "com.docker.compose.project.working_dir" }}' 2>/dev/null)
  F=$(docker inspect $C --format '{{ index .Config.Labels "com.docker.compose.project.config_files" }}' 2>/dev/null)
  W=${W:-$D}; P=${P:-$(basename "$W")}
  if [ -z "$F" ]; then for f in compose.yaml docker-compose.yml compose.yml docker-compose.yaml; do [ -f "$W/$f" ] && F="$W/$f" && break; done; fi
  if docker compose version >/dev/null 2>&1; then DC="docker compose"; else DC="docker-compose"; fi
  cd "$W" && $DC -p "$P" -f "$F" pull -q && $DC -p "$P" -f "$F" up -d
  docker image prune -f >/dev/null 2>&1
  echo "done"
} >> "$D/logs/host-update.log" 2>&1
""";
}

/// <summary>The LAIA World boxes as the Hub's control page shows them (user, 25 Dec).</summary>
public sealed class WorldBoxes(ServerState state, Updater updater)
{
    private object? _cache;
    private DateTime _at;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed record Box(string Title, string Machine, string Role, string Version, bool Up, bool Self, string Detail, string BaseUrl);

    private static string Title(string role) => role switch { ServerRole.Hub => "Hub", ServerRole.Learn => "Learning", ServerRole.World => "World", _ => "LAIA Server" };

    /// <summary>This box, the other Hubs on the network (the NAS and the NUC both run one until they're split) and the
    /// Learning PC, each asked for its status. Kept 15 seconds.</summary>
    private async Task<List<Box>> Find(CancellationToken ct)
    {
        var list = new List<Box> { new(Title(ServerRole.Name), Environment.MachineName, ServerRole.Name, state.Version, true, true, Detail(ServerRole.Name, LearningService.LinkStatus, HostUpdate.Summary()), "") };
        var found = (await Discovery.FindServersAsync(TimeSpan.FromSeconds(2), ct))
            .Concat(await Discovery.FindServersAsync(TimeSpan.FromSeconds(2), ct, "LAIA-Learning"))
            .Where(s => !string.Equals(s.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            .GroupBy(s => s.Machine, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        foreach (var s in found)
        {
            try
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync($"{s.BaseUrl}/api/status", ct));
                var r = doc.RootElement;
                var role = r.TryGetProperty("role", out var ro) ? ro.GetString() ?? "" : "";
                string? link = null, lstat = null, upd = null;
                if (r.TryGetProperty("learning", out var l) && l.ValueKind == JsonValueKind.Object)
                {
                    link = l.TryGetProperty("link", out var a) ? a.GetString() : null;
                    lstat = l.TryGetProperty("status", out var b) ? b.GetString() : null;
                }
                if (r.TryGetProperty("update", out var u)) upd = u.GetString();
                list.Add(new(Title(role), s.Machine, role, r.TryGetProperty("version", out var v) ? v.GetString() ?? "" : s.Version, true, false,
                    Detail(role, role == ServerRole.Learn ? lstat : link, upd), s.BaseUrl));
            }
            catch { list.Add(new(Title(""), s.Machine, "", s.Version, false, false, "", s.BaseUrl)); }
        }
        return list;
    }

    private static string Detail(string role, string? learning, string? update) =>
        string.Join(" · ", new[] { role == ServerRole.Learn ? learning : learning is { Length: > 0 } ? (role == ServerRole.World ? "Hub link: " : "Learning PC: ") + learning : null, update }.Where(x => !string.IsNullOrEmpty(x)));

    public async Task<object> Status(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache is not null && DateTime.UtcNow - _at < TimeSpan.FromSeconds(15)) return _cache;
            var boxes = await Find(ct);
            var latest = (await updater.LatestAsync())?.Version;
            _cache = new { latest, boxes = boxes.Select(b => new { b.Title, b.Machine, b.Role, b.Version, b.Up, b.Self, b.Detail }) };
            _at = DateTime.UtcNow;
            return _cache;
        }
        finally { _gate.Release(); }
    }

    /// <summary>"Update all now": every box asked to update itself — this one too.</summary>
    public async Task<List<string>> UpdateAll(CancellationToken ct)
    {
        var lines = new List<string>();
        var boxes = await Find(ct);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        foreach (var b in boxes.Where(b => !b.Self))
        {
            if (!b.Up) { lines.Add($"{b.Title} ({b.Machine}): not answering"); continue; }
            try
            {
                using var resp = await http.PostAsync($"{b.BaseUrl}/api/update/self", null, ct);
                // A box older than "Update all now" (0.1.384) doesn't know the question (user, 25 Dec: a JSON error showed).
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    lines.Add($"{b.Title} ({b.Machine}): too old to update from here (version {b.Version}) — it updates itself overnight, or run its installer");
                    continue;
                }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                lines.Add($"{b.Title} ({b.Machine}): {(doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : $"answered {(int)resp.StatusCode}")}");
            }
            catch (Exception ex) { lines.Add($"{b.Title} ({b.Machine}): couldn't ask ({ex.Message})"); }
        }
        var (_, msg) = await SelfUpdate(updater);
        lines.Add($"{Title(ServerRole.Name)} ({Environment.MachineName}, this page): {msg}");
        _cache = null;
        return lines;
    }

    /// <summary>This box updates itself: a container through its helper, the Learning PC with its installer.</summary>
    public static async Task<(bool ok, string message)> SelfUpdate(Updater updater) =>
        HostUpdate.InContainer ? HostUpdate.Request() : await updater.UpdateAsync();
}
