using System.Diagnostics;
using Laia.Common;

namespace Laia.Server;

/// <summary>
/// Lets the sim PC update this PC: checks GitHub for a newer LAIA release, downloads the server installer
/// and runs it silently. The installer stops this service, installs the new version and starts it again.
/// </summary>
public sealed class Updater(ServerState state, ILogger<Updater> log)
{
    private readonly HttpClient _http = Updates.NewClient();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ReleaseInfo? _latest;
    private DateTime _checked = DateTime.MinValue;
    public string Status { get; private set; } = "";
    public bool Updating { get; private set; }

    public async Task<ReleaseInfo?> LatestAsync(bool force = false)
    {
        if (!force && _latest is not null && DateTime.UtcNow - _checked < TimeSpan.FromMinutes(20)) return _latest;
        try
        {
            _latest = await Updates.LatestAsync(_http);
            _checked = DateTime.UtcNow;
        }
        catch (Exception ex) { Status = "Couldn't check for updates: " + ex.Message; }
        return _latest;
    }

    public async Task<(bool ok, string message)> UpdateAsync()
    {
        // The NAS container (LAIA World) isn't updated by an installer: its nightly task fetches the newest image.
        if (!OperatingSystem.IsWindows())
            return (false, "This LAIA Server runs on the NAS. It updates itself every night when a new version is out (the NAS's scheduled task).");
        if (!await _gate.WaitAsync(0)) return (false, "An update is already running.");
        try
        {
            var latest = await LatestAsync(force: true);
            // The Learning PC installs LAIA Learning Setup; the old all-in-one server LAIA Server Setup.
            var learning = ServerRole.IsLearning;
            var what = learning ? "LAIA Learning" : "LAIA Server";
            var url = learning ? latest?.LearningUrl : latest?.ServerUrl;
            var size = learning ? latest?.LearningSize ?? 0 : latest?.ServerSize ?? 0;
            if (latest is null || url is null) return (false, Status.Length > 0 ? Status : $"No {what} release found on GitHub.");
            if (!Updates.IsNewer(latest.Version, state.Version)) return (true, $"{what} is already up to date ({state.Version}).");
            Updating = true;
            Status = $"Downloading {what} {latest.Version}…";
            log.LogInformation("Update: downloading {what} {v}", what, latest.Version);
            var dir = Path.Combine(Paths.DataDir, "updates");
            var stem = learning ? "LAIA-Learning-Setup" : "LAIA-Server-Setup";
            var file = Path.Combine(dir, $"{stem}-{latest.Version}.exe");
            await Updates.DownloadAsync(_http, url, file, size);
            foreach (var old in Directory.GetFiles(dir, "LAIA-*-Setup-*.exe").Where(f => f != file)) { try { File.Delete(old); } catch { } }
            Status = $"Installing {what} {latest.Version}… (it restarts; back in a few minutes)";
            log.LogInformation("Update: starting the {what} installer for {v}; this service will restart", what, latest.Version);
            Process.Start(new ProcessStartInfo(file, "/silent") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir });
            return (true, $"Updating {what} to {latest.Version}. It restarts and is back in a few minutes.");
        }
        catch (Exception ex)
        {
            Updating = false;
            Status = "Update failed: " + ex.Message;
            log.LogWarning("Update failed: {msg}", ex.Message);
            return (false, Status);
        }
        finally { _gate.Release(); }
    }
}
