using System.Text.Json;
using Laia.Common.Airports;

namespace Laia.Server.TrafficCore;

/// <summary>
/// A run of flight tests (agreed 28 Dec): every case with the airport files, learned profile and models the live World
/// would use there, the result of each written to a log the Hub collects. The same code runs inside the Learning service
/// (for the version installed) and in the flight-test runner downloaded for a candidate build (to prove a fix before it's
/// released) — so both judge the same way.
/// </summary>
public sealed class FlightTestJob
{
    /// <summary>What's being tested ("0.1.399", or "candidate abc1234 (branch …)").</summary>
    public string Label { get; set; } = "";
    public List<string> Cases { get; set; } = new();
    /// <summary>ICAO → the airport file (the scenery's layout, as LAIA reads it).</summary>
    public Dictionary<string, string> Airports { get; set; } = new();
    /// <summary>ICAO → the learned profile file.</summary>
    public Dictionary<string, string> Profiles { get; set; } = new();
    public string? AtcModel { get; set; }
    /// <summary>Where the scoreboard approved the learned ATC model (as live).</summary>
    public List<string> AtcAirports { get; set; } = new();
    public string? Techniques { get; set; }
    /// <summary>Where the logs go (the Learning PC's logs folder: shipped to the Hub).</summary>
    public string OutDir { get; set; } = "";

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Recorded flights the user has said aren't a fair test, with why — not flown or counted.</summary>
    public static readonly Dictionary<string, string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        // User, 29 Dec: "skip the Boston arrival as I had to fly irregularly due to flying on the VATSIM network and we
        // hadn't implemented VATSIM mode yet."
        ["KBOS-in-DAL1196-20261226-0411"] = "flown on VATSIM, following VATSIM controllers, before LAIA's VATSIM mode (the user, 29 Dec)",
    };
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    /// <summary>Runs every case; returns the summary lines (also written to flight-tests-YYYY-MM-DD.log in OutDir).</summary>
    public List<string> Run(Func<bool>? keepGoing = null, Action<string>? progress = null)
    {
        // Every replay the same each time it's run (29 Dec: the same build gave KBOS 2 then 9 separation failures): the work
        // isn't spread by wall-clock time budgets, and the taxi flow is waited for, not picked up whenever it's ready.
        var spread = TrafficWorld.SpreadWork;
        TrafficWorld.SpreadWork = false;
        try { return RunAll(keepGoing, progress); }
        finally { TrafficWorld.SpreadWork = spread; }
    }

    private List<string> RunAll(Func<bool>? keepGoing, Action<string>? progress)
    {
        var lines = new List<string>();
        Cases = ReadAgain(Cases);
        var atc = AtcModel is { } ap && File.Exists(ap) ? TrafficCore.AtcModel.Load(ap) : null;
        var tech = Techniques is { } tp && File.Exists(tp) ? TechniqueModel.Load(tp) : null;
        var models = new Dictionary<string, AirportModel>(StringComparer.OrdinalIgnoreCase);
        var passed = 0; var skipped = 0;
        // The real arrival streams first (the replay spaces by them), then the cases.
        var streams = MineStreams(Cases.Select(c => Path.GetFileNameWithoutExtension(c).Split('-')[0]).Distinct(StringComparer.OrdinalIgnoreCase));
        // The real bands (step 1 of the air core, 29 Dec): built, and every LAIA aircraft measured against them.
        var (bands, winds) = BuildBands(Cases.Select(c => Path.GetFileNameWithoutExtension(c).Split('-')[0]).Distinct(StringComparer.OrdinalIgnoreCase));
        var bandLines = new List<string>();
        var coreLines = new List<string>(); int coreRun = 0, corePassed = 0;
        foreach (var path in Cases)
        {
            if (keepGoing is not null && !keepGoing()) { lines.Add("stopped before the end (someone started flying)"); break; }
            var c = File.Exists(path) ? FlightCase.FromJson(File.ReadAllText(path)) : null;
            if (c is null) { lines.Add($"{Path.GetFileNameWithoutExtension(path)}: couldn't be read"); continue; }
            if (Excluded.TryGetValue(c.Name, out var whyOut)) { lines.Add($"{c.Name}: left out — {whyOut}"); skipped++; continue; }
            if (c.Traffic.Count == 0) { lines.Add($"{c.Name}: left out — none of LAIA's aircraft in it"); skipped++; continue; }
            if (c.UserFlewALoop) { lines.Add($"{c.Name}: left out — you flew a full circle yourself ({c.UserTurning():0}° of turning)"); skipped++; continue; }
            progress?.Invoke(c.Name);
            if (!Airports.TryGetValue(c.Airport, out var af) || !File.Exists(af)) { lines.Add($"{c.Name}: no airport file for {c.Airport} here — not run"); continue; }
            AirportProfile? prof = null;
            if (Profiles.TryGetValue(c.Airport, out var pf) && File.Exists(pf))
                try { prof = JsonSerializer.Deserialize<AirportProfile>(File.ReadAllText(pf), AdsbTrace.Json); } catch { }
            FlightResult r;
            try
            {
                // A fresh model each case (a replay changes the model's state as it runs).
                var data = JsonSerializer.Deserialize<AirportData>(File.ReadAllText(af), WebJson)!;
                var apt = new AirportModel(data);
                r = FlightReplay.Run(apt, prof, c, Label, null, AtcAirports.Contains(c.Airport, StringComparer.OrdinalIgnoreCase) ? atc : null, tech, keepGoing, streams.GetValueOrDefault(c.Airport), bands.GetValueOrDefault(c.Airport), winds.GetValueOrDefault(c.Airport));
            }
            catch (Exception ex) { lines.Add($"{c.Name}: the replay failed ({ex.GetType().Name}: {ex.Message})"); continue; }
            if (r.Passed) passed++;
            lines.Add(r.Line());
            foreach (var f in r.Failures) lines.Add($"    {f.Utc} (+{f.T / 60:0.0} min) {f.Check}: {f.Text}");
            // The air core beside it (step 2, 29 Dec): the same case flown by the new core where there are bands.
            if (bands.GetValueOrDefault(c.Airport) is { } cb)
            {
                try
                {
                    var data2 = JsonSerializer.Deserialize<AirportData>(File.ReadAllText(af), WebJson)!;
                    var r2 = FlightReplay.Run(new AirportModel(data2), prof, c, Label, null, AtcAirports.Contains(c.Airport, StringComparer.OrdinalIgnoreCase) ? atc : null, tech, keepGoing,
                        streams.GetValueOrDefault(c.Airport), cb, winds.GetValueOrDefault(c.Airport), airCore: true);
                    if (r2.Passed) corePassed++;
                    coreRun++;
                    coreLines.Add(r2.Line());
                    foreach (var f in r2.Failures.Take(25)) coreLines.Add($"    {f.Utc} (+{f.T / 60:0.0} min) {f.Check}: {f.Text}");
                    bandLines.Add(r2.BandLine());
                    if (r2.Bands is not null)
                        foreach (var t in r2.Bands.Values.Where(t => t.Outside + t.Low + t.High + t.Slow + t.Fast > 0).OrderByDescending(t => t.Outside + t.Low + t.High + t.Slow + t.Fast).Take(15))
                            bandLines.Add($"    {t.Callsign} ({t.Kind} {t.Runway}): {t.Points - t.NoBand} points judged — outside side to side {t.Outside}, below {t.Low}, above {t.High} (worst {t.WorstAltFt:0} ft), slower {t.Slow}, faster {t.Fast} (worst {t.WorstKt:0} kt); first: {t.FirstOut}{(t.FirstVert.Length > 0 ? $" | first up/down: {t.FirstVert}" : "")}{(t.FirstSideNear.Length > 0 ? $" | first side to side within 45 nm: {t.FirstSideNear}" : "")}");
                    WriteDetail(r2);
                }
                catch (Exception ex) { coreLines.Add($"{c.Name} [air core]: the replay failed ({ex.GetType().Name}: {ex.Message})"); }
            }
            bandLines.Add(r.BandLine());
            if (r.Bands is not null)
                foreach (var t in r.Bands.Values.Where(t => t.Outside + t.Low + t.High + t.Slow + t.Fast > 0).OrderByDescending(t => t.Outside + t.Low + t.High + t.Slow + t.Fast).Take(15))
                    bandLines.Add($"    {t.Callsign} ({t.Kind} {t.Runway}): {t.Points - t.NoBand} points judged — outside side to side {t.Outside}, below {t.Low}, above {t.High} (worst {t.WorstAltFt:0} ft), slower {t.Slow}, faster {t.Fast} (worst {t.WorstKt:0} kt); first: {t.FirstOut}");
            WriteDetail(r);
        }
        lines.Insert(0, $"Flight tests — {Label}: {passed} of {Cases.Count - skipped} passed{(skipped > 0 ? $" ({skipped} left out)" : "")}");
        if (coreRun > 0)
        {
            lines.Add($"AIR CORE (the new core, same cases where there are real bands): {corePassed} of {coreRun} passed");
            lines.AddRange(coreLines);
        }
        try
        {
            Directory.CreateDirectory(OutDir);
            var bl = new List<string> { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} ---- {Label}: LAIA's aircraft against the real bands (measuring only; nothing flies by them yet)" };
            foreach (var (_, b) in bands.OrderBy(x => x.Key)) bl.AddRange(b.Describe());
            bl.AddRange(bandLines);
            File.AppendAllLines(Path.Combine(OutDir, $"bands-{DateTime.Now:yyyy-MM-dd}.log"), bl);
        }
        catch { }
        try
        {
            Directory.CreateDirectory(OutDir);
            File.AppendAllLines(Path.Combine(OutDir, $"flight-tests-{DateTime.Now:yyyy-MM-dd}.log"),
                new[] { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} ----" }.Concat(lines));
        }
        catch { }
        return lines;
    }

    /// <summary>Cases kept with none of LAIA's aircraft in them are read from the recordings again (1 Jan: three arrivals had been kept as empty
    /// flights out of their destination). What's made goes in its own folder, never over a kept case.</summary>
    private List<string> ReadAgain(List<string> cases)
    {
        var res = new List<string>(); var have = cases.Select(c => Path.GetFileNameWithoutExtension(c)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var empty = new List<FlightCase>();
        foreach (var p in cases)
        {
            var c = File.Exists(p) ? FlightCase.FromJson(File.ReadAllText(p)) : null;
            if (c is { Traffic.Count: 0 }) empty.Add(c); else res.Add(p);
        }
        if (empty.Count == 0) return res;
        try
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(cases[0])))!;
            var rec = Path.Combine(root, "recordings"); var dir = Path.Combine(root, "cases-again");
            if (!Directory.Exists(rec)) return res;
            Directory.CreateDirectory(dir);
            var models = new Dictionary<string, AirportModel>(StringComparer.OrdinalIgnoreCase);
            AirportModel? Model(string icao)
            {
                if (models.TryGetValue(icao, out var m)) return m;
                return Airports.TryGetValue(icao, out var af) && File.Exists(af) ? models[icao] = new AirportModel(JsonSerializer.Deserialize<AirportData>(File.ReadAllText(af), WebJson)!) : null;
            }
            foreach (var machine in Directory.GetDirectories(rec))
            {
                var tracks = Path.Combine(machine, "tracks");
                if (!Directory.Exists(tracks)) continue;
                foreach (var e in empty)
                {
                    // That flight's hours only.
                    var a = DateTimeOffset.FromUnixTimeSeconds((long)e.StartT - 3600).UtcDateTime; var b = DateTimeOffset.FromUnixTimeSeconds((long)e.StartT + 8 * 3600).UtcDateTime;
                    string K(DateTime d) => $"tracks-{d:yyyyMMdd-HH}";
                    var files = Directory.GetFiles(tracks, "tracks-*").GroupBy(x => Path.GetFileName(x).Split('.')[0]).Where(g => string.CompareOrdinal(g.Key, K(a)) >= 0 && string.CompareOrdinal(g.Key, K(b)) <= 0)
                        .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.FirstOrDefault(x => !x.EndsWith(".gz", StringComparison.Ordinal)) ?? g.First()).ToList();
                    IEnumerable<string> Lines()
                    {
                        foreach (var x in files)
                        {
                            using var fs = new FileStream(x, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            using Stream s = x.EndsWith(".gz", StringComparison.Ordinal) ? new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress) : fs;
                            using var r = new StreamReader(s);
                            string? line; while ((line = r.ReadLine()) is not null) if (line.Contains("\"" + e.Airport + "\"", StringComparison.Ordinal)) yield return line;
                        }
                    }
                    List<FlightCase> made; try { made = FlightCase.FromRecording(Lines(), Model); } catch { continue; }
                    foreach (var c in made.Where(c => c.Airport == e.Airport && c.Traffic.Count > 0 && !c.Outbound && c.EndT < DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 300 && have.Add(c.Name)))
                    {
                        foreach (var d in new[] { -1, 0 })
                        {
                            var lf = Path.Combine(machine, "logs", $"server-{DateTimeOffset.FromUnixTimeSeconds((long)c.StartT).ToLocalTime().AddDays(d):yyyy-MM-dd}.log");
                            if (File.Exists(lf)) try { c.FillFromLog(File.ReadLines(lf)); } catch { }
                        }
                        var o = Path.Combine(dir, c.Name + ".json");
                        File.WriteAllText(o, c.ToJson()); res.Add(o);
                    }
                }
            }
        }
        catch (Exception ex) { try { File.AppendAllText(Path.Combine(OutDir, "streams-errors.log"), $"{DateTime.Now:u} reading cases again: {ex}\n"); } catch { } }
        return res;
    }

    /// <summary>The real arrival streams at the tested airports, from the Learning PC's stored real tracks (next to the logs
    /// folder), written to streams-ICAO.log for the review (step 1 of the far-out sequencing, 28 Dec).</summary>
    private Dictionary<string, StreamMiner.AirportStreams> MineStreams(IEnumerable<string> icaos)
    {
        var res = new Dictionary<string, StreamMiner.AirportStreams>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(OutDir));
            if (root is null) return res;
            var dataset = Path.Combine(root, "data", "learning", "dataset");
            if (!Directory.Exists(dataset)) return res;
            foreach (var icao in icaos)
            {
                if (!Airports.TryGetValue(icao, out var af) || !File.Exists(af)) continue;
                var apt = new AirportModel(JsonSerializer.Deserialize<AirportData>(File.ReadAllText(af), WebJson)!);
                var s = StreamMiner.ForAirport(icao, apt, dataset, Path.Combine(root, "data", "learning", "streams"));
                if (s is null) continue;
                res[icao] = s;
                File.WriteAllLines(Path.Combine(OutDir, $"streams-{icao}.log"), new[] { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {Label}" }.Concat(StreamMiner.Describe(s)));
            }
        }
        catch (Exception ex) { try { File.AppendAllText(Path.Combine(OutDir, "streams-errors.log"), $"{DateTime.Now:u} {ex}\n"); } catch { } }
        return res;
    }

    /// <summary>The real bands at the tested airports (step 1 of the air core, 29 Dec), from the Learning PC's stored real tracks
    /// (dataset-long, else dataset), cached in data/learning/bands.</summary>
    private (Dictionary<string, RealBands> bands, Dictionary<string, PastWinds> winds) BuildBands(IEnumerable<string> icaos)
    {
        var res = new Dictionary<string, RealBands>(StringComparer.OrdinalIgnoreCase);
        var wres = new Dictionary<string, PastWinds>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(OutDir));
            if (root is null) return (res, wres);
            var learning = Path.Combine(root, "data", "learning");
            if (!Directory.Exists(learning)) return (res, wres);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Learning/1.0 (+https://github.com/dlunior/LAIA)");
            foreach (var icao in icaos)
            {
                try
                {
                    if (!Airports.TryGetValue(icao, out var af) || !File.Exists(af)) continue;
                    var apt = new AirportModel(JsonSerializer.Deserialize<AirportData>(File.ReadAllText(af), WebJson)!);
                    // The past winds aloft for the real days and the days of the recorded flights here (speeds up high from
                    // real flights with about the same wind — user, 29 Dec).
                    var days = new List<string>();
                    foreach (var sub in new[] { "dataset-long", "dataset" })
                    {
                        var d = Path.Combine(learning, sub, icao);
                        if (Directory.Exists(d)) days.AddRange(Directory.GetFiles(d, "*.json.gz").Select(f => Path.GetFileName(f)[..10]));
                    }
                    foreach (var cf in Cases.Where(c => Path.GetFileNameWithoutExtension(c).StartsWith(icao + "-", StringComparison.OrdinalIgnoreCase)))
                    {
                        var digits = Path.GetFileNameWithoutExtension(cf).Split('-').FirstOrDefault(x => x.Length == 8 && x.All(char.IsDigit));
                        if (digits is not null) days.Add($"{digits[..4]}.{digits[4..6]}.{digits[6..]}");
                    }
                    var pw = PastWinds.Load(icao, apt.Map.Lat0, apt.Map.Lon0, days, Path.Combine(learning, "winds-aloft"), http);
                    if (pw.Note.Length > 0) File.AppendAllText(Path.Combine(OutDir, "bands-errors.log"), $"{DateTime.Now:u} {icao} {pw.Note}\n");
                    wres[icao] = pw;
                    var b = RealBands.ForAirport(icao, apt, learning, Path.Combine(learning, "bands"), pw.Hours > 0 ? pw : null);
                    if (b is not null) res[icao] = b;
                }
                catch (Exception ex) { try { File.AppendAllText(Path.Combine(OutDir, "bands-errors.log"), $"{DateTime.Now:u} {icao} {ex}\n"); } catch { } }
            }
        }
        catch (Exception ex) { try { File.AppendAllText(Path.Combine(OutDir, "bands-errors.log"), $"{DateTime.Now:u} {ex}\n"); } catch { } }
        return (res, wres);
    }

    /// <summary>Each case's replay in full for the review: the failures, what the pilot was shown, and the airport's log.</summary>
    private void WriteDetail(FlightResult r)
    {
        try
        {
            // The build in the name: each run its own file (the Hub's copy is sent by appending).
            var safe = new string((string.Join("-", Label.Split(' ').Take(2)) + "-" + r.Case).Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '.' ? ch : '_').ToArray());
            var all = new List<string> { r.Line(), "", "FAILURES:" };
            all.AddRange(r.Failures.Select(f => $"  {f.Utc} (+{f.T / 60:0.0} min) {f.Check}: {f.Text}"));
            all.Add(""); all.Add("WHAT YOU WERE SHOWN (each notice as it changed; seconds into the replay):");
            all.AddRange(r.NoticesShown);
            all.Add(""); all.Add("THE AIRPORT'S LOG (seconds into the replay):");
            all.AddRange(r.Log.Take(25000));
            File.WriteAllLines(Path.Combine(OutDir, $"flighttest-{safe}.log"), all);
            if (r.Tracks.Count > 0) File.WriteAllLines(Path.Combine(OutDir, $"fttracks-{safe}.log"), r.Tracks);
        }
        catch { }
    }
}
