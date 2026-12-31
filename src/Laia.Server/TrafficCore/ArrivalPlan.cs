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
    /// <param name="latest">The latest it can be: past that it keeps the time in reach with the most room round it.</param>
    public double Take(string? runway, string? stream, double eta, double latest = double.PositiveInfinity)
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
        if (t > latest)
        {
            double Room(double x) => lines.Count == 0 ? 1 : lines.Min(q => q.l.Count == 0 ? 1 : q.l.Min(y => Math.Abs(y - x)) / q.gap);
            double best = eta, br = Room(eta);
            for (var x = eta; x <= latest + 1e-9; x += Math.Max(0.1, (latest - eta) / 40)) if (Room(x) > br + 0.01) { br = Room(x); best = x; }
            t = best;
        }
        foreach (var (l, _) in lines) l.Add(t);
        return t;
    }

    /// <summary>Gives a taken time back and takes the first free one from <paramref name="eta"/> on, with no limit.</summary>
    public double Move(string? runway, string? stream, double had, double eta)
    {
        if (runway is { Length: > 0 }) Line("R" + runway).Remove(had);
        if (stream is { Length: > 0 }) Line("S" + stream).Remove(had);
        return Take(runway, stream, eta);
    }
}
