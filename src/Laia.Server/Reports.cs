using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Laia.Server;

/// <summary>
/// Release D — performance checks without the user's PC (user, 27 Dec: "how can we schedule a performance check? It cant
/// be on this PC as i turn it off when i sleep"; "i need a way for you to read it and evalute it"):
/// <list type="bullet">
/// <item>a daily report about 6 AM US Eastern (11:00 UTC) on the last 24 hours;</item>
/// <item>a weekly speed test on Sundays about 4 AM Eastern (09:00 UTC), only with nobody flying (it waits);</item>
/// <item>both saved with the logs (so they reach the Hub) and uploaded to a private GitHub repository the admin sets up
/// (its name and an access key limited to it, pasted into the admin page) — World only sends out, nothing is opened;</item>
/// <item>a warning emailed through the feedback form's route when something looks wrong (user: "email too, just have it
/// email to the feedback form").</item>
/// </list>
/// A weekly scheduled task of Claude's reads the repository (agreed: Monday mornings).
/// </summary>
public sealed class ReportService(PerfMonitor perf, TrafficEngine traffic, Pilots pilots, SettingsStore settings, ServerState state, ILogger<ReportService> log) : BackgroundService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30), DefaultRequestHeaders = { { "User-Agent", "LAIA-World" } } };
    private readonly string _statePath = Path.Combine(Paths.DataDir, "reports-state.json");

    private sealed class Done { public string Daily { get; set; } = ""; public string Weekly { get; set; } = ""; public int LastKeeps { get; set; } = -1; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Only where the world runs: World (the NUC), or a one-box server.
        if (!(ServerRole.IsWorld || ServerRole.IsFull)) return;
        try { await Task.Delay(TimeSpan.FromMinutes(2), ct); } catch { return; }
        var done = Load();
        string? speedFor = null; DateTime speedStarted = default;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow;
                var day = now.ToString("yyyy-MM-dd");
                if (now.Hour >= 11 && done.Daily != day)
                {
                    done.Daily = day; Save(done);
                    var (text, warn) = Daily(now);
                    await Deliver($"perf-report-{day}", $"reports/{now:yyyy}/{day}-daily.md", text, warn, ct);
                }
                // The weekly speed test: Sunday from 09:00 UTC, with nobody flying (it waits up to the end of the day).
                var week = $"{System.Globalization.ISOWeek.GetYear(now)}-W{System.Globalization.ISOWeek.GetWeekOfYear(now):00}";
                if (speedFor is null && now.DayOfWeek == DayOfWeek.Sunday && now.Hour >= 9 && done.Weekly != week && pilots.Live().Count == 0 && !traffic.SpeedTestRunning)
                {
                    var (ok, msg) = traffic.StartSpeedTest();
                    log.LogInformation("Weekly speed test: {msg}", msg);
                    if (ok) { speedFor = week; speedStarted = now; }
                    else { done.Weekly = week; Save(done); await Deliver($"speed-test-{day}", $"reports/{now:yyyy}/{day}-speed-test.md", $"# LAIA World weekly speed test — {day}\n\nNot run: {msg}\n", null, ct); }
                }
                if (speedFor is not null && !traffic.SpeedTestRunning && now - speedStarted > TimeSpan.FromMinutes(1))
                {
                    var result = traffic.SpeedTestStatus;
                    var keeps = System.Text.RegularExpressions.Regex.Match(result, @"keeps (\d+|no) busy") is { Success: true } m ? (m.Groups[1].Value == "no" ? 0 : int.Parse(m.Groups[1].Value)) : -1;
                    string? warn = null;
                    if (keeps >= 0 && done.LastKeeps > 0 && keeps < done.LastKeeps) warn = $"The weekly speed test kept {keeps} busy airports under budget, fewer than last time ({done.LastKeeps}).";
                    if (keeps == 0) warn = "The weekly speed test kept no busy airport under the 100 ms budget.";
                    var text = new StringBuilder()
                        .AppendLine($"# LAIA World weekly speed test — {day}").AppendLine()
                        .AppendLine($"- Machine: {Environment.MachineName}, {Environment.ProcessorCount} processor threads, version {state.Version}")
                        .AppendLine($"- Result: {result}")
                        .AppendLine($"- Last week: {(done.LastKeeps >= 0 ? done.LastKeeps + " airports" : "no earlier result")}")
                        .ToString();
                    if (keeps >= 0) done.LastKeeps = keeps;
                    done.Weekly = speedFor; Save(done); speedFor = null;
                    await Deliver($"speed-test-{day}", $"reports/{now:yyyy}/{day}-speed-test.md", text, warn, ct);
                }
                if (speedFor is not null && now - speedStarted > TimeSpan.FromHours(3)) speedFor = null;   // never left hanging
            }
            catch (Exception ex) { log.LogInformation("Performance report failed: {msg}", ex.Message); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch { break; }
        }
    }

    /// <summary>The last 24 hours, and a warning when something looks wrong.</summary>
    private (string text, string? warn) Daily(DateTime now)
    {
        var ms = perf.Minutes(TimeSpan.FromHours(24));
        var sb = new StringBuilder();
        sb.AppendLine($"# LAIA World daily performance report — {now:yyyy-MM-dd}").AppendLine();
        sb.AppendLine($"Machine {Environment.MachineName} ({ServerRole.Name}), version {state.Version}, {Environment.ProcessorCount} processor threads. The last 24 hours ({ms.Count} minutes recorded).").AppendLine();
        if (ms.Count == 0) { sb.AppendLine("No minutes recorded (World restarted within the last minute?)."); return (sb.ToString(), null); }
        var ticks = ms.Sum(m => m.Ticks);
        var avg = ticks > 0 ? ms.Sum(m => m.AvgMs * m.Ticks) / ticks : 0;
        var over = ms.Sum(m => m.Over); var slow = ms.Sum(m => m.Slow);
        var worst = ms.OrderByDescending(m => m.AvgMs).First();
        var longest = ms.OrderByDescending(m => m.MaxMs).First();
        var flying = ms.Where(m => m.Pilots > 0).ToList();
        var flyAvg = flying.Sum(m => m.Ticks) is var ft and > 0 ? flying.Sum(m => m.AvgMs * m.Ticks) / ft : double.NaN;
        sb.AppendLine("## Updates (budget 100 ms each, 4 a second)");
        sb.AppendLine($"- Average {avg:0.0} ms over {ticks:N0} updates; {over:N0} over the budget ({100.0 * over / Math.Max(1, ticks):0.00}%), {slow:N0} over 250 ms.");
        sb.AppendLine($"- While anyone was flying ({flying.Count} minutes): average {(double.IsNaN(flyAvg) ? "—" : flyAvg.ToString("0.0") + " ms")}.");
        sb.AppendLine($"- Busiest minute: {worst.At:HH:mm} UTC, average {worst.AvgMs:0.0} ms ({worst.Pilots} pilots, {worst.Airports} airports awake).");
        sb.AppendLine($"- Longest single update: {longest.MaxMs:0} ms at {longest.At:HH:mm} UTC{(longest.MaxWhere.Length > 0 ? $" — {longest.MaxWhere}" : "")}.");
        sb.AppendLine().AppendLine("## Machine");
        sb.AppendLine($"- Processor (whole box): average {ms.Where(m => m.PcCpu is not null).Select(m => m.PcCpu!.Value).DefaultIfEmpty(0).Average():0}%, highest {ms.Where(m => m.PcCpu is not null).Select(m => m.PcCpu!.Value).DefaultIfEmpty(0).Max():0}%; LAIA average {ms.Average(m => m.LaiaCpu):0.0}%.");
        sb.AppendLine($"- Memory: LAIA average {ms.Average(m => m.LaiaMb):N0} MB, highest {ms.Max(m => m.LaiaMb):N0} MB; whole box highest {ms.Where(m => m.MemPct is not null).Select(m => m.MemPct!.Value).DefaultIfEmpty(0).Max():0}%.");
        sb.AppendLine().AppendLine("## The world");
        sb.AppendLine($"- Most pilots at once: {ms.Max(m => m.Pilots)}; minutes with anyone flying: {flying.Count}.");
        sb.AppendLine($"- Most airports awake at once: {ms.Max(m => m.Airports)}.");
        sb.AppendLine($"- Whole sky: {ms.Where(m => m.Sky > 0).Select(m => m.Sky).DefaultIfEmpty(0).Average():N0} flights on average, most {ms.Max(m => m.Sky):N0}.");
        sb.AppendLine($"- Weekly speed test airport ready: {traffic.SpeedSourceIcao ?? "none yet (an airport has to have run since World started)"}.");
        // Warnings (agreed: over 80 ms averaged for a minute; a lot over budget; memory high).
        var warns = new List<string>();
        var bad = ms.Where(m => m.AvgMs > 80).ToList();
        if (bad.Count > 0) warns.Add($"{bad.Count} minute(s) averaged over 80 ms (worst {bad.Max(m => m.AvgMs):0} ms at {bad.OrderByDescending(m => m.AvgMs).First().At:HH:mm} UTC).");
        if (ticks > 0 && over > ticks * 0.02) warns.Add($"{100.0 * over / ticks:0.0}% of updates were over budget.");
        if (ms.Any(m => m.MemPct > 90)) warns.Add("The box's memory went over 90%.");
        sb.AppendLine().AppendLine("## Warnings");
        if (warns.Count == 0) sb.AppendLine("- None."); else foreach (var w in warns) sb.AppendLine("- " + w);
        return (sb.ToString(), warns.Count == 0 ? null : string.Join(" ", warns));
    }

    /// <summary>Saved with the logs (they reach the Hub), uploaded to the private repository, and a warning emailed.</summary>
    private async Task Deliver(string logName, string repoPath, string text, string? warn, CancellationToken ct)
    {
        try { Directory.CreateDirectory(Paths.LogsDir); await File.WriteAllTextAsync(Path.Combine(Paths.LogsDir, logName + ".log"), text, ct); } catch { }
        LastReport = (DateTime.UtcNow, repoPath, warn);
        var up = await Upload(repoPath, text, ct);
        log.LogInformation("Performance report written: {name}{up}{w}", logName, up, warn is null ? "" : " — WARNING: " + warn);
        if (warn is not null) await Email($"LAIA World performance warning ({Environment.MachineName}): {warn}\n\n{text}", ct);
    }

    /// <summary>The latest report, for the admin page.</summary>
    public static (DateTime at, string path, string? warn)? LastReport { get; private set; }

    /// <summary>Uploads one file to the private repository (GitHub's contents API; replaced if it's there).</summary>
    private async Task<string> Upload(string path, string text, CancellationToken ct)
    {
        var repo = settings.Get("reports_repo")?.Trim();
        var token = settings.Get("reports_token")?.Trim();
        if (string.IsNullOrEmpty(repo) || string.IsNullOrEmpty(token)) return " (not uploaded: no reports repository set on the admin page)";
        try
        {
            var url = $"https://api.github.com/repos/{repo}/contents/{path}";
            string? sha = null;
            using (var get = new HttpRequestMessage(HttpMethod.Get, url))
            {
                get.Headers.Authorization = new("Bearer", token);
                get.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var gr = await Http.SendAsync(get, ct);
                if (gr.IsSuccessStatusCode) { using var d = JsonDocument.Parse(await gr.Content.ReadAsStringAsync(ct)); sha = d.RootElement.TryGetProperty("sha", out var s) ? s.GetString() : null; }
            }
            using var put = new HttpRequestMessage(HttpMethod.Put, url)
            {
                Content = JsonContent.Create(new { message = "LAIA World report " + Path.GetFileName(path), content = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)), sha }),
            };
            put.Headers.Authorization = new("Bearer", token);
            put.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var pr = await Http.SendAsync(put, ct);
            return pr.IsSuccessStatusCode ? $" (uploaded to {repo})" : $" (upload to {repo} refused: {(int)pr.StatusCode} {pr.ReasonPhrase})";
        }
        catch (Exception ex) { return $" (upload failed: {ex.Message})"; }
    }

    /// <summary>The feedback form's route (the same Cloudflare Worker as RouteGen's form, which emails bugs@sageks.dev).</summary>
    public const string DefaultFeedbackUrl = "https://dfg.dlunior10.workers.dev/feedback";

    private async Task Email(string text, CancellationToken ct)
    {
        var (ok, err) = await SendFeedback(settings, "bug", text, "", $"LAIA World {state.Version} · {Environment.MachineName} (automatic)", ct);
        log.LogInformation(ok ? "Performance warning emailed" : "Performance warning not emailed: {err}", err);
    }

    /// <summary>Sends feedback (or a warning) through the feedback form's route. (ok, error)</summary>
    public static async Task<(bool ok, string error)> SendFeedback(SettingsStore settings, string kind, string text, string reply, string details, CancellationToken ct)
    {
        var url = settings.Get("feedback_url") is { Length: > 0 } u ? u : DefaultFeedbackUrl;
        try
        {
            using var r = await Http.PostAsJsonAsync(url, new { kind = kind == "bug" ? "bug" : "idea", text, reply, details, website = "" }, ct);
            var body = await r.Content.ReadAsStringAsync(ct);
            var ok = false; var err = "";
            try { using var d = JsonDocument.Parse(body); ok = d.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True; err = d.RootElement.TryGetProperty("error", out var e) ? e.GetString() ?? "" : ""; } catch { }
            if (r.IsSuccessStatusCode && ok) return (true, "");
            return (false, err.Length > 0 ? err : $"the feedback service answered {(int)r.StatusCode}");
        }
        catch (Exception ex) { return (false, "couldn't reach the feedback service (" + ex.Message + ")"); }
    }

    private Done Load()
    {
        try { if (File.Exists(_statePath)) return JsonSerializer.Deserialize<Done>(File.ReadAllText(_statePath)) ?? new Done(); } catch { }
        return new Done();
    }
    private void Save(Done d) { try { File.WriteAllText(_statePath, JsonSerializer.Serialize(d)); } catch { } }
}
