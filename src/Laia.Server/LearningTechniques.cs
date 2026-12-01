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
}
