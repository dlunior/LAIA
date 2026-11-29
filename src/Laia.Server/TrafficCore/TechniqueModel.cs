using System.Text.Json;

namespace Laia.Server.TrafficCore;

/// <summary>
/// Step 7, stage 2: the controller's techniques learned across all the hubs by learning/train_techniques.py — for each
/// (stopping a descent, stopping a climb, taking speed off, a vector), how likely a real controller is to do it now in
/// this situation, and how much. The situation is the miner's: never which airport, so it carries to every airport.
/// </summary>
public sealed class TechniqueModel
{
    public string Id { get; private set; } = "";
    public string Trained { get; private set; } = "";
    private double[] _scale = Array.Empty<double>();
    private readonly Dictionary<string, (Mlp when, Mlp how, double howScale, double rate, double auc)> _m = new();

    public IEnumerable<string> Kinds => _m.Keys;
    public double Auc(string kind) => _m.TryGetValue(kind, out var e) ? e.auc : double.NaN;

    /// <summary>
    /// The situation, as the miner writes it: nm out, ft over the field, ground speed, vertical speed (ft/min), nm along
    /// and off its runway's centreline, sin and cos of its track against the runway's, traffic within 5 nm and 3,000 ft
    /// below and above, how close the nearest below and above (ft), crossing within 8 nm and 2,000 ft, the nearest going
    /// its way ahead (nm, 99 none), arrivals within 30 nm, arrival (1) or departure (0).
    /// </summary>
    private float[] Inputs(double[] s)
    {
        var x = new float[16];
        for (var i = 0; i < 16 && i < s.Length; i++)
        {
            var v = double.IsNaN(s[i]) ? 0 : s[i];
            if (i is 10 or 11) v = Math.Min(v, 3000);
            if (i == 13) v = Math.Min(v, 15);
            x[i] = (float)(v / (i < _scale.Length && _scale[i] != 0 ? _scale[i] : 1));
        }
        return x;
    }

    /// <summary>How likely a real controller is to do this now (in the next minute), 0–1; NaN if not learned.</summary>
    public double When(string kind, double[] situation)
    {
        if (!_m.TryGetValue(kind, out var e)) return double.NaN;
        var z = e.when.Forward(0, Inputs(situation))[0];
        return 1 / (1 + Math.Exp(-z));
    }

    /// <summary>How much: knots off (speed), degrees (vector), seconds held (descent/climb); NaN if not learned.</summary>
    public double How(string kind, double[] situation) =>
        _m.TryGetValue(kind, out var e) ? e.how.Forward(0, Inputs(situation))[0] * e.howScale : double.NaN;

    public static TechniqueModel? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { AllowTrailingCommas = true });
            var r = doc.RootElement;
            var m = new TechniqueModel { Id = r.GetProperty("id").GetString() ?? "", Trained = r.TryGetProperty("trained", out var t) ? t.GetString() ?? "" : "" };
            m._scale = r.GetProperty("scale").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            foreach (var p in r.GetProperty("models").EnumerateObject())
            {
                var e = p.Value;
                double Num(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
                m._m[p.Name] = (Mlp.Read(e.GetProperty("when")), Mlp.Read(e.GetProperty("how")), Num("how_scale"), Num("rate"), Num("auc"));
            }
            return m;
        }
        catch { return null; }
    }
}
