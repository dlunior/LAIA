using System.Text.Json;

namespace Laia.Server.TrafficCore;

/// <summary>
/// The winds aloft at an airport for past days, hour by hour (Open-Meteo's archive of past forecasts, the same pressure
/// levels LAIA's live winds use). For the real bands' speeds up high (user, 29 Dec: "Real days with similar wind" — real
/// December ground speeds into EWR ran over 500 kt eastbound in the jet stream): each real sample's wind along its track
/// is known, so the speed band can be taken from real flights that had about the same wind as today.
/// Kept per airport in one file; only days not already kept are asked for.
/// </summary>
public sealed class PastWinds
{
    /// <summary>Unix hour → the wind (u east, v north, kt) at each of <see cref="WindsAloft.PressureLevels"/> (NaN when missing).</summary>
    private readonly Dictionary<long, double[]> _hours = new();
    public int Hours => _hours.Count;
    private static readonly JsonSerializerOptions Opts = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    public string Note { get; private set; } = "";

    /// <summary>The wind (u east, v north, kt) at a time and height, between the two pressure levels around it; null when that
    /// hour isn't known.</summary>
    public (double u, double v)? At(double unix, double altFt)
    {
        var h = (long)Math.Round(unix / 3600);
        if (!_hours.TryGetValue(h, out var w)) return null;
        var lv = WindsAloft.PressureLevels;
        int i = 0;
        while (i + 1 < lv.Length && lv[i + 1].ft < altFt) i++;
        var j = Math.Min(i + 1, lv.Length - 1);
        double f = j == i || altFt <= lv[i].ft ? 0 : Math.Clamp((altFt - lv[i].ft) / (lv[j].ft - lv[i].ft), 0, 1);
        double U(int k) => w[2 * k];
        double V(int k) => w[2 * k + 1];
        if (double.IsNaN(U(i)) || double.IsNaN(U(j))) return null;
        return (U(i) + (U(j) - U(i)) * f, V(i) + (V(j) - V(i)) * f);
    }

    /// <summary>The sea-level pressure (hPa) at a time; NaN when not known.</summary>
    public double Qnh(double unix) =>
        _hours.TryGetValue((long)Math.Round(unix / 3600), out var w) && w.Length > WindsAloft.PressureLevels.Length * 2 ? w[^1] : double.NaN;

    /// <summary>A pressure altitude (ft, as ADS-B sends it) as the true height that day: below 18,000 ft corrected by that hour's
    /// sea-level pressure (about 27 ft a hectopascal); flight levels above stay as they are.</summary>
    public double TrueAlt(double unix, double pressureAltFt)
    {
        if (pressureAltFt >= 18000) return pressureAltFt;
        var q = Qnh(unix);
        return double.IsNaN(q) ? pressureAltFt : pressureAltFt + (q - 1013.25) * 27.3;
    }

    /// <summary>The wind along a direction (kt, + tailwind) at a time and height; NaN when not known.</summary>
    public double Along(double unix, double altFt, double dirDeg)
    {
        if (At(unix, altFt) is not { } w) return double.NaN;
        var r = dirDeg * Math.PI / 180;
        return w.u * Math.Sin(r) + w.v * Math.Cos(r);
    }

    /// <summary>
    /// The winds for these days (yyyy.MM.dd or yyyy-MM-dd) at a place, from the file kept in cacheDir, asking Open-Meteo's
    /// archive only for the days missing (one request for the whole span). Days it can't get are left out (noted).
    /// </summary>
    public static PastWinds Load(string icao, double lat, double lon, IEnumerable<string> days, string cacheDir, HttpClient? http)
    {
        var pw = new PastWinds();
        var file = Path.Combine(cacheDir, icao + "-2.json");   // -2: with the sea-level pressure each hour
        var kept = new Dictionary<string, Dictionary<long, double[]>>();
        try { if (File.Exists(file)) kept = JsonSerializer.Deserialize<Dictionary<string, Dictionary<long, double[]>>>(File.ReadAllText(file), Opts) ?? new(); } catch { }
        var want = days.Select(d => d.Replace('.', '-')).Where(d => d.Length == 10).Distinct().OrderBy(d => d, StringComparer.Ordinal).ToList();
        var missing = want.Where(d => !kept.ContainsKey(d)).ToList();
        if (missing.Count > 0 && http is not null)
        {
            try
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                var url = $"https://historical-forecast-api.open-meteo.com/v1/forecast?latitude={lat.ToString("0.###", inv)}&longitude={lon.ToString("0.###", inv)}" +
                          $"&start_date={missing[0]}&end_date={missing[^1]}&hourly={WindsAloft.OpenMeteoHourly()},pressure_msl&wind_speed_unit=kn&timezone=GMT&timeformat=unixtime";
                using var doc = JsonDocument.Parse(http.GetStringAsync(url).GetAwaiter().GetResult());
                var hr = doc.RootElement.GetProperty("hourly");
                var t = hr.GetProperty("time").EnumerateArray().Select(x => x.GetDouble()).ToList();
                var lv = WindsAloft.PressureLevels;
                var cols = lv.Select(p => (sp: Arr(hr, $"wind_speed_{p.hPa}hPa"), dir: Arr(hr, $"wind_direction_{p.hPa}hPa"))).ToList();
                var qnh = Arr(hr, "pressure_msl");
                for (var i = 0; i < t.Count; i++)
                {
                    var d = DateTimeOffset.FromUnixTimeSeconds((long)t[i]).UtcDateTime.ToString("yyyy-MM-dd");
                    if (!missing.Contains(d)) continue;
                    var w = new double[lv.Length * 2 + 1];
                    w[^1] = i < qnh.Count ? qnh[i] : double.NaN;
                    for (var k = 0; k < lv.Length; k++)
                    {
                        var sp = i < cols[k].sp.Count ? cols[k].sp[i] : double.NaN; var dir = i < cols[k].dir.Count ? cols[k].dir[i] : double.NaN;
                        // Wind FROM dir: the air moves toward dir + 180.
                        var r = (dir + 180) * Math.PI / 180;
                        w[2 * k] = double.IsNaN(sp) || double.IsNaN(dir) ? double.NaN : Math.Round(sp * Math.Sin(r), 1);
                        w[2 * k + 1] = double.IsNaN(sp) || double.IsNaN(dir) ? double.NaN : Math.Round(sp * Math.Cos(r), 1);
                    }
                    if (!kept.TryGetValue(d, out var day)) kept[d] = day = new();
                    day[(long)Math.Round(t[i] / 3600)] = w;
                }
                Directory.CreateDirectory(cacheDir);
                File.WriteAllText(file, JsonSerializer.Serialize(kept, Opts));
            }
            catch (Exception ex) { pw.Note = $"winds aloft for {missing.Count} day(s) not got ({ex.Message})"; }
        }
        foreach (var d in want)
            if (kept.TryGetValue(d, out var hrs)) foreach (var (h, w) in hrs) pw._hours[h] = w;
        return pw;

        static List<double> Arr(JsonElement hr, string name) =>
            hr.TryGetProperty(name, out var a) ? a.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : double.NaN).ToList() : new();
    }
}
