using System.Text.Json;
using Laia.Common;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// LAIA World step 1 (user, 14 Dec: "I dont move anything by hand today"): the trained models travel by themselves.
/// The Windows server trains on its graphics card as before and hands its models out (GET /api/models); a server that
/// can't train (no Python — the NAS container) finds that server on the home network the way LAIA Sim does, and every
/// night (and a couple of minutes after it starts) fetches the learned ATC and techniques models when the Windows PC has
/// newer ones. Its own scoreboard then decides where they're used, exactly as on the Windows PC.
/// </summary>
public sealed partial class LearningService
{
    /// <summary>The trained models a server hands out: made by Python on the graphics card, so a server without Python
    /// can't make them itself. The scoreboard's approvals are not copied (each server scores them for itself).</summary>
    public static readonly string[] SharedModels = { "atc.json", "techniques.json" };

    /// <summary>The trained models here, for GET /api/models.</summary>
    public static IEnumerable<object> ModelFiles() => SharedModels
        .Select(n => Path.Combine(ModelDir, n)).Where(File.Exists)
        .Select(f => new { name = Path.GetFileName(f), modified = File.GetLastWriteTimeUtc(f), size = new FileInfo(f).Length });

    /// <summary>One trained model's path, or null for any other name.</summary>
    public static string? ModelFile(string name) =>
        SharedModels.Contains(name) && File.Exists(Path.Combine(ModelDir, name)) ? Path.Combine(ModelDir, name) : null;

    /// <summary>Only a server that can't train fetches models (the Windows PC with its graphics card never does).</summary>
    private static bool FetchesModels => !File.Exists(Paths.Python);

    /// <summary>Where the models came from last, for the log and status.</summary>
    public string ModelsStatus { get; private set; } = "";

    private bool _noPythonSaid;
    /// <summary>Training needs Python (the Windows PC's graphics card): said once, not every hour.</summary>
    private void NoPython()
    {
        if (_noPythonSaid) return;
        _noPythonSaid = true;
        log.LogInformation("Training: Python isn't installed here ({py}); the trained models are made on the Windows PC and fetched from it every night", Paths.Python);
    }

    private sealed record RemoteModel(string Name, DateTime Modified, long Size);

    private async Task ModelPickupLoop(CancellationToken ct)
    {
        if (!FetchesModels) return;
        try { await Task.Delay(TimeSpan.FromMinutes(2), ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            try { await PickUpModels(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { ModelsStatus = "not fetched: " + ex.Message; log.LogInformation("Trained models: not fetched this time ({msg})", ex.Message); }
            // Every night at 05:00 local time (the NAS's TZ), after the collector's 04:15 update.
            var now = DateTime.Now;
            var next = now.Date.AddHours(5);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, ct); } catch { return; }
        }
    }

    private async Task PickUpModels(CancellationToken ct)
    {
        var found = await Discovery.FindServersAsync(TimeSpan.FromSeconds(3), ct);
        var others = found.Where(s => !string.Equals(s.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count == 0)
        {
            ModelsStatus = "no other LAIA server found on the network";
            log.LogInformation("Trained models: no other LAIA server on the network to fetch them from (the Windows PC trains them); using what's here");
            return;
        }
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LAIA-Server");
        // The server with the newest models (normally there's only the Windows PC).
        (ServerInfo server, List<RemoteModel> models)? best = null;
        foreach (var s in others)
        {
            List<RemoteModel> list;
            try
            {
                using var resp = await http.GetAsync($"{s.BaseUrl}/api/models", ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    log.LogInformation("Trained models: {m} (LAIA {v}) doesn't hand out its models yet — it needs a newer LAIA Server", s.Machine, s.Version);
                    continue;
                }
                resp.EnsureSuccessStatusCode();
                list = JsonSerializer.Deserialize<List<RemoteModel>>(await resp.Content.ReadAsStringAsync(ct), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogInformation("Trained models: {m} didn't answer ({msg})", s.Machine, ex.Message); continue; }
            if (list.Count > 0 && (best is null || list.Max(x => x.Modified) > best.Value.models.Max(x => x.Modified))) best = (s, list);
        }
        if (best is not { } b) { ModelsStatus = "no trained models offered"; return; }

        Directory.CreateDirectory(ModelDir);
        var fetched = new List<string>();
        foreach (var m in b.models.Where(x => SharedModels.Contains(x.Name)))
        {
            var local = Path.Combine(ModelDir, m.Name);
            if (File.Exists(local) && File.GetLastWriteTimeUtc(local) >= m.Modified) continue;
            var tmp = local + ".download";
            await File.WriteAllBytesAsync(tmp, await http.GetByteArrayAsync($"{b.server.BaseUrl}/api/models/{m.Name}", ct), ct);
            var ok = m.Name == "atc.json" ? AtcModel.Load(tmp) is not null : TechniqueModel.Load(tmp) is not null;
            if (!ok) { File.Delete(tmp); log.LogInformation("Trained models: {n} from {m} didn't read; kept the one here", m.Name, b.server.Machine); continue; }
            File.Move(tmp, local, true);
            File.SetLastWriteTimeUtc(local, m.Modified);
            fetched.Add(m.Name);
        }
        if (fetched.Contains("atc.json")) LoadAtc();
        if (fetched.Contains("techniques.json")) LoadTechniques();
        ModelsStatus = $"from {b.server.Machine}, checked {DateTime.Now:dd MMM HH:mm}";
        if (fetched.Count > 0)
            log.LogInformation("Trained models: fetched {list} from {m} (trained there on the graphics card); the scoreboard here decides where they're used", string.Join(", ", fetched), b.server.Machine);
        else
            log.LogInformation("Trained models: {m} has nothing newer than what's here", b.server.Machine);
    }
}
