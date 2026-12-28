using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Laia.Common;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Flight tests on the Learning PC (agreed 28 Dec, after ATL–LAX: "your flights become permanent tests"; where: "Learning
/// PC only"). Every 10 minutes:
/// - the World boxes' replay recordings (and their logs, for the pilot's STAR and the wind) are copied from the Hub;
/// - each pilot flight in or out of an airport that's over (finished more than 30 minutes ago) becomes a case, kept here
///   for good;
/// - the cases are flown again with this version — all of them once per new version, a new case as soon as it's made —
///   while nobody flies;
/// - a candidate build (a fix not yet released: the "flighttest-candidate" release on GitHub, made from a branch) is
///   downloaded once and run against every case, so a fix is proven on the pilot's own flights before it ships.
/// Results go to flight-tests-YYYY-MM-DD.log and one flighttest-….log per case in the logs folder, which the Hub collects.
/// Nothing of it goes to GitHub (the airport files come from the pilot's scenery).
/// </summary>
public sealed partial class LearningService
{
    private static string FtDir => Path.Combine(Root, "flighttests");
    private static string FtCases => Path.Combine(FtDir, "cases");
    private static string FtRec => Path.Combine(FtDir, "recordings");
    private static volatile bool _ftRunAll;
    public static string FlightTestStatus { get; private set; } = "";

    /// <summary>Run every case again now (the control page's button / POST /api/flighttests/run).</summary>
    public static void RunFlightTestsNow() => _ftRunAll = true;

    private async Task FlightTestLoop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(3), ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            try { await FlightTestRound(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Flight tests: round stopped ({msg})", ex.Message); FlightTestStatus = "stopped: " + ex.Message; }
            try { await Task.Delay(TimeSpan.FromMinutes(10), ct); } catch { return; }
        }
    }

    private async Task FlightTestRound(CancellationToken ct)
    {
        Directory.CreateDirectory(FtCases);
        var hub = await LogShipper.FindHub(settings, ct);
        if (hub is not null) await CopyRecordings(hub, ct);
        var made = MakeCases();
        // This version: every case once per version, a new case as soon as it's made.
        var stamp = Path.Combine(FtDir, "tested-version.txt");
        var tested = File.Exists(stamp) ? (await File.ReadAllTextAsync(stamp, ct)).Trim() : "";
        var all = Directory.GetFiles(FtCases, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList();
        var toRun = tested != MyVersion || _ftRunAll ? all : made;
        if (toRun.Count > 0)
        {
            await WaitIdle(ct);
            _ftRunAll = false;
            var job = MakeJob(toRun, MyVersion);
            FlightTestStatus = $"running {toRun.Count} flight test(s) with {MyVersion}";
            log.LogInformation("Flight tests: {n} case(s) with {v}{why}", toRun.Count, MyVersion, tested != MyVersion ? " (new version)" : "");
            var lines = await Task.Run(() => { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; return job.Run(() => !SomeoneFlying && !ct.IsCancellationRequested, n => FlightTestStatus = $"replaying {n}"); }, ct);
            foreach (var l in lines) log.LogInformation("Flight tests: {line}", l);
            if (!lines.Any(l => l.StartsWith("stopped", StringComparison.Ordinal))) await File.WriteAllTextAsync(stamp, MyVersion, ct);
            FlightTestStatus = lines.FirstOrDefault() ?? "";
        }
        else if (FlightTestStatus.Length == 0) FlightTestStatus = $"{all.Count} case(s), all run with {MyVersion}";
        await CandidateRound(all, ct);
    }

    /// <summary>The World boxes' recordings and logs from the Hub, new or grown files only.</summary>
    private async Task CopyRecordings(ServerInfo hub, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        Dictionary<string, Dictionary<string, long>>? boxes;
        try { boxes = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, long>>>(await http.GetStringAsync($"{hub.BaseUrl}/api/boxes/files", ct)); }
        catch (Exception ex) { FlightTestStatus = $"the Hub's recordings not listed ({ex.Message})"; return; }
        if (boxes is null) return;
        var since = DateTime.UtcNow.AddDays(-8);
        foreach (var (machine, files) in boxes)
        {
            if (machine.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!files.Keys.Any(k => k.StartsWith("tracks/", StringComparison.Ordinal))) continue;
            foreach (var (key, size) in files)
            {
                var kind = key.Split('/')[0]; var name = key[(kind.Length + 1)..];
                if (!(kind == "tracks" && name.StartsWith("tracks-", StringComparison.Ordinal)) && !(kind == "logs" && name.StartsWith("server-", StringComparison.Ordinal))) continue;
                if (DayOf(name) is { } d && d < since.Date) continue;
                var local = Path.Combine(FtRec, machine, kind, name);
                if (File.Exists(local) && new FileInfo(local).Length == size) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                var bytes = await http.GetByteArrayAsync($"{hub.BaseUrl}/api/boxes/file/{Uri.EscapeDataString(machine)}/{kind}/{Uri.EscapeDataString(name)}", ct);
                await File.WriteAllBytesAsync(local, bytes, ct);
            }
        }
    }

    private static DateTime? DayOf(string name)
    {
        // tracks-20261228-22.jsonl(.gz), server-2026-12-28.log
        var digits = new string(name.Where(char.IsDigit).ToArray());
        return digits.Length >= 8 && DateTime.TryParseExact(digits[..8], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    }

    /// <summary>Cases from the recordings: each finished pilot flight not already kept. Returns the new case files.</summary>
    private List<string> MakeCases()
    {
        var made = new List<string>();
        if (!Directory.Exists(FtRec)) return made;
        foreach (var machineDir in Directory.GetDirectories(FtRec))
        {
            var trackDir = Path.Combine(machineDir, "tracks");
            if (!Directory.Exists(trackDir)) continue;
            // One file per hour: the gzipped one when both are there.
            var hours = Directory.GetFiles(trackDir, "tracks-*")
                .GroupBy(f => Path.GetFileName(f).Split('.')[0])
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.FirstOrDefault(f => f.EndsWith(".gz", StringComparison.Ordinal)) ?? g.First())
                .ToList();
            IEnumerable<string> Lines()
            {
                foreach (var f in hours)
                {
                    List<string> ls;
                    try
                    {
                        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using Stream s = f.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(fs, CompressionMode.Decompress) : fs;
                        using var r = new StreamReader(s);
                        ls = new List<string>();
                        string? line; while ((line = r.ReadLine()) is not null) ls.Add(line);
                    }
                    catch { continue; }
                    foreach (var l in ls) yield return l;
                }
            }
            List<FlightCase> cases;
            try { cases = FlightCase.FromRecording(Lines(), icao => airports.Model(icao)); }
            catch (Exception ex) { log.LogInformation("Flight tests: recordings from {m} not read ({msg})", Path.GetFileName(machineDir), ex.Message); continue; }
            foreach (var c in cases)
            {
                if (c.EndT > DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1800) continue;   // maybe not over yet
                var file = Path.Combine(FtCases, c.Name + ".json");
                if (File.Exists(file)) continue;
                var logDir = Path.Combine(machineDir, "logs");
                if (Directory.Exists(logDir))
                {
                    var day = DateTimeOffset.FromUnixTimeSeconds((long)c.StartT).ToLocalTime();
                    foreach (var d in new[] { day.AddDays(-1), day })
                    {
                        var lf = Path.Combine(logDir, $"server-{d:yyyy-MM-dd}.log");
                        if (File.Exists(lf)) try { c.FillFromLog(File.ReadLines(lf)); } catch { }
                    }
                }
                File.WriteAllText(file, c.ToJson());
                made.Add(file);
                log.LogInformation("Flight tests: new case {name} ({min:0} min, {n} of LAIA's aircraft recorded, STAR {star}, gate {gate})", c.Name, c.Minutes, c.Traffic.Count, c.UserStar ?? "?", c.UserGate ?? "?");
            }
        }
        return made;
    }

    /// <summary>A job for the cases: the airport files, profiles and models the live World would use for each.</summary>
    private FlightTestJob MakeJob(IEnumerable<string> caseFiles, string label)
    {
        var job = new FlightTestJob { Label = label, Cases = caseFiles.ToList(), OutDir = Paths.LogsDir };
        var aptDir = Path.Combine(FtDir, "airports");
        Directory.CreateDirectory(aptDir);
        foreach (var f in job.Cases)
        {
            var c = FlightCase.FromJson(File.ReadAllText(f));
            if (c is null || job.Airports.ContainsKey(c.Airport)) continue;
            if (airports.Data(c.Airport) is { } d)
            {
                var af = Path.Combine(aptDir, c.Airport + ".json");
                File.WriteAllText(af, JsonSerializer.Serialize(d, WebJson));
                job.Airports[c.Airport] = af;
            }
            if (history.ProfileFile(c.Airport) is { } pf) job.Profiles[c.Airport] = pf;
            if (AtcFor(c.Airport) is not null) job.AtcAirports.Add(c.Airport);
        }
        var atc = Path.Combine(ModelDir, "atc.json"); if (File.Exists(atc)) job.AtcModel = atc;
        var tech = Path.Combine(ModelDir, "techniques.json"); if (TechniquesInUse is not null && File.Exists(tech)) job.Techniques = tech;
        return job;
    }

    // ------------------------------------------------------------------ candidate builds

    private const string CandidateApi = "https://api.github.com/repos/dlunior/LAIA/releases/tags/flighttest-candidate";

    /// <summary>
    /// A fix before it's released: the "flighttest-candidate" release's runner (built from a branch), downloaded once per
    /// build and run against every case in its own process. Its results go to the same logs, labelled with the build.
    /// </summary>
    private async Task CandidateRound(List<string> cases, CancellationToken ct)
    {
        if (cases.Count == 0) return;
        using var http = Updates.NewClient();
        string body; try { body = await http.GetStringAsync(CandidateApi, ct); } catch { return; }
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var label = (root.TryGetProperty("name", out var nm) ? nm.GetString() : null) ?? "candidate";
        JsonElement? asset = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
            if ((a.GetProperty("name").GetString() ?? "").Equals("LAIA-FlightTest.zip", StringComparison.OrdinalIgnoreCase)) asset = a.Clone();
        if (asset is not { } aa) return;
        var id = aa.GetProperty("id").GetInt64().ToString() + "-" + (aa.TryGetProperty("updated_at", out var up) ? up.GetString() : "");
        var done = Path.Combine(FtDir, "candidate-done.txt");
        if (File.Exists(done) && (await File.ReadAllTextAsync(done, ct)).Trim() == id) return;
        await WaitIdle(ct);
        var dir = Path.Combine(FtDir, "runner");
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(FtDir, "runner.zip");
        await Updates.DownloadAsync(http, aa.GetProperty("browser_download_url").GetString()!, zip, aa.GetProperty("size").GetInt64(), ct);
        ZipFile.ExtractToDirectory(zip, dir, true);
        var exe = Directory.GetFiles(dir, "LaiaFlightTest.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (exe is null) { log.LogInformation("Flight tests: the candidate {label} has no runner in it", label); await File.WriteAllTextAsync(done, id, ct); return; }
        var job = MakeJob(cases, label);
        var jobFile = Path.Combine(FtDir, "candidate-job.json");
        await File.WriteAllTextAsync(jobFile, JsonSerializer.Serialize(job, FlightTestJob.Json), ct);
        log.LogInformation("Flight tests: candidate {label} — {n} case(s)", label, cases.Count);
        FlightTestStatus = $"running {cases.Count} flight test(s) with {label}";
        using var p = Process.Start(new ProcessStartInfo(exe, $"\"{jobFile}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir })!;
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        var finished = await Task.Run(() => p.WaitForExit((int)TimeSpan.FromHours(3).TotalMilliseconds), ct);
        if (!finished) { try { p.Kill(true); } catch { } log.LogInformation("Flight tests: candidate {label} ran over 3 hours — stopped", label); }
        var stdout = await outTask; var stderr = await errTask;
        foreach (var l in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)) log.LogInformation("Flight tests: {line}", l.TrimEnd());
        if (stderr.Trim().Length > 0) log.LogInformation("Flight tests: candidate errors: {err}", stderr.Trim()[..Math.Min(2000, stderr.Trim().Length)]);
        FlightTestStatus = stdout.Split('\n').FirstOrDefault()?.Trim() ?? "";
        await File.WriteAllTextAsync(done, id, ct);
    }
}
