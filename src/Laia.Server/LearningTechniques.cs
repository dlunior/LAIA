using System.Text;
using System.Text.Json;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Step 7, stage 1 — the technique miner (user, 28 Nov: "I want it to see what real world controls do, learn those
/// technique. … When to use speed control, when to have an aircraft come off a star and on to an approach. When to stop
/// a climb, when to stop a descent. The vectors used on radar vector or hybrid SIDs … it should be learning techniques,
/// not field by field quirks").
/// From every real track near the hubs (a point every 10 s), the moments a controller's instruction shows:
/// - a descent stopped: an arrival descending (800 ft/min or more) that then holds its height 45 s or more, above
///   2,000 ft over the field;
/// - a climb stopped: a departure climbing that then holds its height 45 s or more, below the top of the data (18,000 ft
///   over the field);
/// - speed taken off: an arrival's estimated indicated speed down 20 kt or more within a minute;
/// - a turn given: the track turning 20° or more within 40 s and then holding steady 30 s (a heading, or the next leg).
/// Each with the situation at that moment, in terms that carry to any airport — never which airport it is: how far out,
/// how high, how fast, climbing or descending, where it is against its runway (along and off the centreline, its track
/// against the runway's), the traffic around it (below and above within 5 nm and 3,000 ft, how close the nearest is,
/// traffic crossing within 8 nm and 2,000 ft, the nearest going its way ahead), and how many arrivals are within 30 nm.
/// And, every minute of each flight when nothing was done, the same situation with "nothing" — so the learning can tell
/// what made the controller act. Written to train\tech_*.bin (stage 2 learns from them); summed up in the log.
/// </summary>
public sealed partial class LearningService
{
    private const string TechFormat = "tech3";

    private async Task MineTechniques(List<string> hubs, CancellationToken ct)
    {
        var files = hubs.SelectMany(h => Directory.Exists(Path.Combine(DataDir, h)) ? Directory.GetFiles(Path.Combine(DataDir, h), "*.json.gz") : Array.Empty<string>()).ToList();
        var sig = $"{TechFormat}:{files.Count}:{files.Sum(f => new FileInfo(f).Length)}";
        var metaPath = Path.Combine(TrainDir, "tech_meta.json");
        if (File.Exists(metaPath))
        {
            using var md = JsonDocument.Parse(await File.ReadAllTextAsync(metaPath, ct));
            if (md.RootElement.TryGetProperty("signature", out var sg) && sg.GetString() == sig) return;
        }
        Status = "techniques: reading what real controllers did";
        Directory.CreateDirectory(TrainDir);
        var stats = new TechniqueMiner.Stats();
        var tmp = Path.Combine(TrainDir, "tech_rows.bin.tmp");
        await using (var fs = File.Create(tmp))
        {
            var w = new BinaryWriter(fs);
            foreach (var icao in hubs)
            {
                if (airports.Data(icao) is not { } data || !Directory.Exists(Path.Combine(DataDir, icao))) continue;
                var apt = new AirportModel(data);
                foreach (var f in Directory.GetFiles(Path.Combine(DataDir, icao), "*.json.gz"))
                {
                    ct.ThrowIfCancellationRequested();
                    var day = Path.GetFileName(f)[..^".json.gz".Length];
                    if (ReadDay(icao, day) is not { } dd || dd.Tracks.Count == 0) continue;
                    TechniqueMiner.MineDay(apt, dd.Tracks, HeldBack(dd.Day), w, stats);
                    await Task.Yield();
                }
            }
            w.Flush();
        }
        File.Move(tmp, Path.Combine(TrainDir, "tech_rows.bin"), true);
        await File.WriteAllTextAsync(metaPath, JsonSerializer.Serialize(new { format = TechFormat, signature = sig, cols = TechniqueMiner.Cols, rows = stats.Rows, written = DateTime.UtcNow.ToString("u") }), ct);
        foreach (var line in stats.Report()) log.LogInformation("Techniques: {line}", line);
    }

    private static TechniqueModel? _tech;
    /// <summary>The technique models (Step 7, stage 2), once trained; null before.</summary>
    public static TechniqueModel? Techniques => _tech;

    private void LoadTechniques()
    {
        if (TechniqueModel.Load(Path.Combine(ModelDir, "techniques.json")) is { } m)
        {
            _tech = m;
            try
            {
                var ap = Path.Combine(ModelDir, "techniques-approved.json");
                if (File.Exists(ap))
                {
                    using var d = JsonDocument.Parse(File.ReadAllText(ap));
                    _techOkFor = d.RootElement.GetProperty("model").GetString() ?? ""; _techOk = d.RootElement.GetProperty("ok").GetBoolean();
                }
            }
            catch { }
            log.LogInformation("Techniques {id} loaded (trained {t}): {kinds}", m.Id, m.Trained,
                string.Join(", ", m.Kinds.Select(k => $"{k} {(double.IsNaN(m.Auc(k)) ? "?" : (100 * m.Auc(k)).ToString("0") + "%")}")));
        }
    }

    /// <summary>Learns one model per technique on the graphics card when the miner's rows are newer than the models.</summary>
    private async Task TrainTechniquesIfNeeded(CancellationToken ct)
    {
        var rows = Path.Combine(TrainDir, "tech_rows.bin");
        var outPath = Path.Combine(ModelDir, "techniques.json");
        if (!File.Exists(rows)) return;
        if (File.Exists(outPath) && File.GetLastWriteTimeUtc(outPath) > File.GetLastWriteTimeUtc(rows)) return;
        var script = Path.Combine(Paths.InstallDir, "learning", "train_techniques.py");
        if (!File.Exists(Paths.Python) || !File.Exists(script)) { log.LogInformation("Techniques: Python or the training script isn't installed"); return; }
        if (!await EnsureTorch(ct)) return;
        Status = "techniques: learning on the graphics card";
        Directory.CreateDirectory(ModelDir);
        var tmpOut = Path.Combine(ModelDir, "techniques-new.json");
        log.LogInformation("Techniques: training started");
        var (code, last) = await RunPython($"-u \"{script}\" --data \"{TrainDir}\" --out \"{tmpOut}\" --pylib \"{PyLib}\"",
            line => log.LogInformation("Techniques: {line}", line), TimeSpan.FromHours(4), ct);
        if (code != 0 || TechniqueModel.Load(tmpOut) is null) { log.LogInformation("Techniques: training didn't finish (code {code}: {last})", code, last); return; }
        File.Move(tmpOut, outPath, true);
        LoadTechniques();
    }

    private static bool _techOk;
    private static string _techOkFor = "";
    /// <summary>The learned techniques, once they've beaten the rules across the hubs on the scoreboard; null before.</summary>
    public static TechniqueModel? TechniquesInUse => _techOk && _tech is { } m && m.Id == _techOkFor ? m : null;

    /// <summary>
    /// The learned techniques are used at every airport (they're techniques, not one airport's habits) once, over the
    /// same held-back hours at all the hubs scored (10 or more), the heights at 30/20/10 nm are closer to the real ones
    /// than the rules' (by 25 ft or more in the median), with no more loops or unrealistic turns, go-arounds or
    /// break-offs (0.3 per 10 landings) and landing times no worse (10 %).
    /// </summary>
    private void DecideTechniques(string ver, TechniqueModel m)
    {
        try
        {
            var all = Directory.GetFiles(ScoreDir, "*.json").SelectMany(f => JsonSerializer.Deserialize<List<ScoreRec>>(File.ReadAllText(f), Json) ?? new()).Where(r => r.Version == ver).ToList();
            var rules = all.Where(r => r.Variant == "rules").ToList();
            var tech = all.Where(r => r.Variant == $"learned techniques {m.Id}").ToList();
            var both = tech.Select(t => t.Airport + t.Window).Intersect(rules.Select(r => r.Airport + r.Window)).ToHashSet();
            rules = rules.Where(r => both.Contains(r.Airport + r.Window)).ToList(); tech = tech.Where(r => both.Contains(r.Airport + r.Window)).ToList();
            if (tech.Count < 10) return;
            double Per(List<ScoreRec> l, string k) => Med(l.Select(r => r.Per10.GetValueOrDefault(k)));
            double Ev(List<ScoreRec> l) => Med(l.Select(r => r.Per10.GetValueOrDefault("go-arounds") + r.Per10.GetValueOrDefault("break-offs")));
            var aR = Med(rules.Select(r => r.AltErr)); var aT = Med(tech.Select(r => r.AltErr));
            var tR = Med(rules.Select(r => r.TimeErr)); var tT = Med(tech.Select(r => r.TimeErr));
            var uR = Per(rules, "loops and unrealistic turns"); var uT = Per(tech, "loops and unrealistic turns");
            var why = new List<string>();
            if (!(aT <= aR - 25)) why.Add($"heights ±{aT:0} ft against the rules' ±{aR:0}");
            if (uT > uR + 0.3) why.Add($"loops and unrealistic turns {uT:0.0} per 10 against {uR:0.0}");
            if (Ev(tech) > Ev(rules) + 0.3) why.Add($"go-arounds and break-offs {Ev(tech):0.0} per 10 against {Ev(rules):0.0}");
            if (tT > tR * 1.1 + 5) why.Add($"landing times ±{tT:0} s against ±{tR:0}");
            _techOk = why.Count == 0; _techOkFor = m.Id;
            log.LogInformation("Learned techniques ({id}) over {n} airport-hours: heights at 30/20/10 nm ±{aT:0} ft (the rules ±{aR:0}), landing times ±{tT:0} s ({tR:0}), loops and unrealistic turns {uT:0.0} per 10 ({uR:0.0}) — {verdict}",
                m.Id, tech.Count, aT, aR, tT, tR, uT, uR, _techOk ? "USED at every airport" : "not used yet: " + string.Join("; ", why));
            File.WriteAllText(Path.Combine(ModelDir, "techniques-approved.json"), JsonSerializer.Serialize(new { model = m.Id, ok = _techOk, version = ver }));
        }
        catch (Exception ex) { log.LogInformation("Learned techniques: not decided ({msg})", ex.Message); }
    }
}
