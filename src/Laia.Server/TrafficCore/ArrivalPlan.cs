namespace Laia.Server.TrafficCore;

/// <summary>
/// One arrival plan per airport, shared by the whole sky (World) and the airport's own traffic (Controlled) — agreed with the user,
/// 30 Dec, after the first KDEN arrival: 14 of 54 pairs crossed 40 nm for the same runway under 100 s apart, the whole sky having
/// spaced them for the airport, not for each runway. Every inbound flight gets a time at its runway that keeps the runway's gap
/// to the ones either side, and the stream's (10 nm in trail on the same arrival route, whatever the runway; height isn't spacing
/// there: they all end on a final). A flight that can't have its own time comes later, never sooner. Minutes throughout.
/// </summary>
public sealed class ArrivalPlan
{
    private readonly double _runwayGap, _streamGap;
    private readonly Dictionary<string, List<double>> _taken = new(StringComparer.OrdinalIgnoreCase);

    public ArrivalPlan(double runwayGapMin, double streamGapMin) { _runwayGap = runwayGapMin; _streamGap = streamGapMin; }

    private List<double> Line(string key) => _taken.TryGetValue(key, out var l) ? l : _taken[key] = new();

    /// <summary>One whose time is what it is (already the airport's own, or the pilot): the others are planned around it.</summary>
    public void Fix(string? runway, string? stream, double at)
    {
        if (runway is { Length: > 0 }) Line("R" + runway).Add(at);
        if (stream is { Length: > 0 }) Line("S" + stream).Add(at);
    }

    /// <summary>The first time at or after <paramref name="eta"/> with the gap on both sides, on its runway and in its stream; taken.</summary>
    public double Take(string? runway, string? stream, double eta)
    {
        var lines = new List<(List<double> l, double gap)>();
        if (runway is { Length: > 0 }) lines.Add((Line("R" + runway), _runwayGap));
        if (stream is { Length: > 0 }) lines.Add((Line("S" + stream), _streamGap));
        var t = eta;
        for (var guard = 0; guard < 2000; guard++)
        {
            var moved = false;
            foreach (var (l, gap) in lines)
                foreach (var x in l)
                    if (Math.Abs(x - t) < gap - 1e-9) { t = x + gap; moved = true; }
            if (!moved) break;
        }
        foreach (var (l, _) in lines) l.Add(t);
        return t;
    }
}
