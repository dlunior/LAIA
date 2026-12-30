using System.IO.Compression;
using System.Text.Json;

namespace Laia.Server.TrafficCore;

/// <summary>
/// The real-traffic bands on this box (step 2, 30 Dec): built on the Learning PC, taken from there by the Hub and from the Hub by
/// World like the airport profiles, and read here once per airport, in the background, for the air core's live test.
/// </summary>
public static class BandStore
{
    public static string Dir => Path.Combine(Paths.DataDir, "data", "learning", "bands");
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime stamp, RealBands? bands, bool loading)> Loaded = new(StringComparer.OrdinalIgnoreCase);

    private static bool Good(string icao) => icao.Length is >= 3 and <= 5 && icao.All(char.IsLetterOrDigit);
    public static string? FileOf(string icao) => Good(icao) && Path.Combine(Dir, icao.ToUpperInvariant() + ".json.gz") is var f && File.Exists(f) ? f : null;

    public static List<(string icao, DateTime modified)> Files() => !Directory.Exists(Dir) ? new() :
        Directory.GetFiles(Dir, "*.json.gz").Select(f => (Path.GetFileName(f)[..^8], File.GetLastWriteTimeUtc(f))).ToList();

    /// <summary>The airport's bands, or null while they're being read (off the traffic thread) or when this box has none.</summary>
    public static RealBands? Get(string icao, Action<string>? log = null)
    {
        if (FileOf(icao) is not { } f) return null;
        var stamp = File.GetLastWriteTimeUtc(f);
        lock (Gate)
        {
            if (Loaded.TryGetValue(icao, out var have) && (have.loading || have.stamp == stamp)) return have.bands;
            Loaded[icao] = (stamp, have.bands, true);
        }
        _ = Task.Run(() =>
        {
            RealBands? b = null;
            try { b = Read(f); log?.Invoke($"{icao}: real-traffic bands read ({b?.Bands.Count ?? 0} runway ways, {b?.Days ?? 0} days of real tracks)"); }
            catch (Exception ex) { log?.Invoke($"{icao}: the real-traffic bands didn't read: {ex.Message}"); }
            lock (Gate) Loaded[icao] = (stamp, b, false);
        });
        lock (Gate) return Loaded[icao].bands;
    }

    private static RealBands? Read(string file)
    {
        using var fs = File.OpenRead(file); using var gz = new GZipStream(fs, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<RealBands>(gz);
    }

    /// <summary>A copy from another box: kept only when it reads.</summary>
    public static bool Put(string icao, byte[] bytes, DateTime modifiedUtc)
    {
        if (!Good(icao)) return false;
        Directory.CreateDirectory(Dir);
        var f = Path.Combine(Dir, icao.ToUpperInvariant() + ".json.gz"); var tmp = f + ".download";
        File.WriteAllBytes(tmp, bytes);
        try { if (Read(tmp) is not { Bands.Count: > 0 }) { File.Delete(tmp); return false; } } catch { File.Delete(tmp); return false; }
        File.Move(tmp, f, true);
        File.SetLastWriteTimeUtc(f, modifiedUtc);
        return true;
    }
}
