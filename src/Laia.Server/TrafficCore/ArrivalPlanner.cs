namespace Laia.Server.TrafficCore;

/// <summary>
/// Makes the shared arrival plan for an airport from the whole sky's flights to it (every 30 s): each gets a time at its own runway
/// with the gaps kept, round the airport's own arrivals and the pilots (who come first). The timetable says which flights and about
/// how many; it never decides when one lands (user, 31 Dec: "i dont care if a sim traffic is late, the schedules are just a refernce
/// point for what and how much traffic to and from airports").
/// </summary>
public static class ArrivalPlanner
{
    public static (int n, double total, double most, int held) Plan(TrafficWorld w, IEnumerable<NetLeg> arriving, double clock,
        IReadOnlyList<(string? rwy, double min)> pilots, Func<double, double, bool> nearPilot)
    {
        var mine = w.Flights.Where(f => f.Kind == "arrival" && !f.OnGround && !f.Done).Select(f => f.Reg).Where(r => r.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The shared arrival plan (user, 30 Dec): a time at its own runway for each — 110 s apart there, 80 s (about 10 nm) in the same
        // stream — around those the airport already has and the pilot.
        // Each field's own real gap where it's known (95 s at KATL, 134 at KSAN), with the margin for not landing to the second.
        var own = w.ArrRwys.Select(r => w.Bands?.For(r.Ident, true)?.GapSec ?? double.NaN).Where(g => !double.IsNaN(g)).DefaultIfEmpty(110).Average();
        var plan = new ArrivalPlan(Math.Clamp(own, 100, 140) / 60, 80.0 / 60);
        foreach (var f in w.Flights) if (f.Kind == "arrival" && !f.OnGround && !f.Done && f.Rwy is { } fr && f.EtaSec > 0) plan.Fix(fr.Ident, null, clock + f.EtaSec / 60);
        foreach (var (rwyU, etaU) in pilots) plan.Fix(rwyU, null, clock + etaU);
        // The first plan for an airport, before its traffic is seen: those already flying are put where the plan has them at once
        // (30 Dec, KDEN: 64 taken over in one minute, bunched as the timetable had them); afterwards by speed only.
        var first = w.PlanFirst;
        var legs = new List<(NetLeg l, double eta, bool flying)>();
        foreach (var l in arriving)
        {
            if (mine.Contains(l.Reg) || w.HasTaken(l) || TrafficWorld.IsCargo(l.Airline) || TrafficWorld.IsCargo(l.Operator) || Perf.For(l.Type).Family == "turboprop") continue;
            if (!TrafficWorld.KeepAtLevel(w.Level, l.Reg.Length > 0 ? l.Reg : l.Callsign)) continue;
            var rel = ((NetworkModel.LandingMin(l) - clock) % 10080 + 10080) % 10080;
            // Its timetable time gone by, but held or slowed for the plan: still to come.
            if (rel > 5040 && l.MeterMin > 0 && rel - 10080 + l.MeterMin > 0) rel -= 10080;
            // Landed (late as planned) a while ago: its delay is done.
            if (l.MeterMin != 0 && rel >= 0 && ((NetworkModel.LandingMin(l) + l.MeterMin - clock) % 10080 + 10080) % 10080 > 9000) { l.MeterMin = 0; l.MeterTarget = 0; }
            // Inside 30 minutes it's (about to be) the airport's own — unless that isn't running yet.
            if ((rel + l.MeterMin < 30 && w.Automatic && !first) || rel > 180) continue;
            var flying = ((clock - l.MeterMin - l.DepMin) % 10080 + 10080) % 10080 < l.BlockMin;
            // One still on the ground can't land sooner than its flight takes.
            legs.Add((l, flying ? clock + rel : Math.Max(clock + rel, clock + l.BlockMin - Math.Min(6, l.BlockMin * 0.1)), flying));
        }
        double total = 0; var n = 0; var maxD = 0.0; var held = 0;
        // Those flying first (they can only slow down), the ones still on the ground fit in round them and wait at the gate for
        // their gap, however long (user, 31 Dec: "hold it at the gate, until a spot opens open, kinda like a EDCT"; "i dont care
        // if a sim traffic is late").
        foreach (var (l, eta, flying) in legs.OrderBy(x => x.flying ? 0 : 1).ThenBy(x => x.eta))
        {
            var (rw, star) = w.PlannedArrival(l);
            var rl = ((NetworkModel.LandingMin(l) - clock) % 10080 + 10080) % 10080;
            var sched = clock + (rl > 5040 ? rl - 10080 : rl);
            double target;
            if (!flying)
            {
                target = plan.Take(rw?.Ident, star, eta) - sched;
                if (target > l.MeterMin + 0.5 || target < l.MeterMin - 0.5) l.MeterMin = Math.Max(0, target);
                if (l.MeterMin > 1) held++;
            }
            else
            {
                // Its earliest is as it's flying now; what it can still lose by 40 nm out is about 15% of the time left.
                var now = sched + l.MeterMin;
                var slot = plan.Take(rw?.Ident, star, Math.Max(sched, now - 0.05 * Math.Max(0, now - clock)), now + 0.15 * Math.Max(0, now - clock - 12));
                target = slot - sched;
                if (first && NetworkModel.At(l, clock) is { } at && !nearPilot(at.Lat, at.Lon))
                {
                    // Not put back beyond where it could have come from.
                    slot = plan.Move(rw?.Ident, star, slot, Math.Max(sched, now)); target = slot - sched;
                    l.MeterMin = Math.Clamp(target, 0, Math.Max(0, ((clock - l.DepMin) % 10080 + 10080) % 10080 - 15));
                }
                else l.MeterMin += Math.Clamp(target - l.MeterMin, -0.025, 0.075);   // per 30 s: at most 15% slower, 5% faster
            }
            l.MeterTarget = target;
            total += l.MeterMin; n++; maxD = Math.Max(maxD, l.MeterMin);
        }
        if (n > 0) w.PlanFirst = false;
        return (n, total, maxD, held);
    }
}
