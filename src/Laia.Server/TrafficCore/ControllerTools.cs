namespace Laia.Server.TrafficCore;

/// <summary>
/// The final controller's own tools, as real controllers have them on STARS (agreed with the user, 31 Dec: "I use J rings and ATPA the
/// most for vectors to final"):
/// the J-ring — before an aircraft turns in, the spacing it will need is drawn round where it will be as it rolls onto the final; if
/// the one ahead would be inside, the turn waits (the next real turn-in further out); and ATPA — on the final, the miles behind the one
/// ahead against the miles needed, looked ahead to that one's landing, with the speed that keeps it given early.
/// </summary>
public sealed partial class TrafficWorld
{
    /// <summary>The one this arrival follows down the final, the pilot included, or null.</summary>
    private Flight? FinalLead(Flight f)
    {
        if (f.LeaderCs is not { Length: > 0 } cs || f.Rwy is not { } r) return null;
        if (UserArr is { } u && u.Callsign == cs) return u.Rwy?.Runway == r.Runway ? u : null;
        return Flights.FirstOrDefault(o => o != f && o.Callsign == cs && !o.Done && !o.OnGround && o.Kind == "arrival" && o.Rwy?.Runway == r.Runway && o.Path is not null);
    }

    /// <summary>Miles needed behind the one ahead on the final: radar and wake (7110.65 5-5-4), 4 behind the pilot.</summary>
    private double FinalNeedNm(Flight lead, Flight f) => Math.Max(Cwt.MilesBehind(lead.Wake, f.Wake), lead == UserArr ? 4 : 3);

    /// <summary>Miles wanted as the one ahead crosses the threshold: the needed miles, or what the runway takes (its roll-out).</summary>
    private double FinalWantNm(Flight lead, Flight f)
    {
        var gs = Math.Max(90, f.P.Vapp - WindAt(f.Rwy!.ElevationFt + 1000).Headwind(f.Rwy.Heading));
        return Math.Clamp(ThresholdGapNeeded(lead, f, forDepartures: false) / 3600 * gs, FinalNeedNm(lead, f), 8);
    }

    /// <summary>Miles to go for the one ahead some seconds from now, from its landing time (the last 5 at its approach speed, 170–180 kt to
    /// 20, 230 further out); NaN when it will have landed.</summary>
    private double LeadToGo(Flight lead, double t)
    {
        if (double.IsNaN(lead.EtaSec) || lead.EtaSec <= 0) return double.NaN;
        // One of LAIA's own: as it will really fly from here, being slowed for the one ahead of it included (31 Dec, KEWR UAL17: at a guessed 175 kt the one
        // ahead looked further on than it was, the turn was "clear", 55 s behind it at the runway).
        if (lead != UserArr && lead.Path is not null && lead.AirCore && (lead.ThrS - lead.S) / Geo2.MPerNm is > 1 and < 80 and var ld)
        {
            var n = (int)Math.Ceiling(ld / 0.5); var marks = new double[n]; var at = new double[n];
            for (var i = 0; i < n; i++) marks[i] = ld - i * 0.5;
            var total = EtaToThreshold(lead, ld, marks: marks, at: at);
            var k = total > 1 ? 1 + Math.Max(0, lead.AtpaLate) / total : 1;
            if (t >= total * k) return double.NaN;
            for (var i = 1; i < n; i++) if (at[i] * k >= t) return marks[i] + 0.5 * (at[i] * k - t) / Math.Max(1, (at[i] - at[i - 1]) * k);
            return marks[^1] * Math.Clamp((total * k - t) / Math.Max(1, (total - at[^1]) * k), 0, 1);
        }
        var left = lead.EtaSec - (lead == UserArr ? 0 : Math.Max(0, Math.Min(30, Time - lead.EtaAt)) - lead.AtpaLate) - t;
        if (left <= 0) return double.NaN;
        var v = Math.Max(90, lead.P.Vapp - WindAt(Apt.ElevationFt + 1000).Headwind(lead.Rwy?.Heading ?? 0)) / 3600;
        if (left * v <= 5) return left * v;
        left -= 5 / v;
        return left * 175 / 3600 <= 15 ? 5 + left * 175 / 3600 : 20 + (left - 15 * 3600 / 175.0) * 230 / 3600;
    }

    /// <summary>Turned in: heading within 100° of the runway's inside 18 flying miles. From there it's speed only (agreed 31 Dec).</summary>
    private bool TurnedIn(Flight f, double toGoNm) => f.Rwy is { } r && toGoNm < 18 && r.Along(f.Pos) < 0 && Math.Abs(Geo2.Diff(f.Heading, r.Heading)) < 100
        && Math.Abs(r.Offset(f.Pos)) < 6 * Geo2.MPerNm;

    /// <summary>
    /// The J-ring for one way and speed: how many miles short of the room needed it would be as it rolls onto the final behind the one
    /// ahead (0: clear). The room: the miles needed and what three in four real pairs here lose to compression.
    /// </summary>
    private double JRingShort(Flight f, Flight lead, double t, double toGoNm, double compressionNm)
    {
        var ltg = LeadToGo(lead, t);
        if (double.IsNaN(ltg)) return 0;
        // Compression only as far as there's final left to lose it on.
        return Math.Max(0, FinalNeedNm(lead, f) + compressionNm * Math.Clamp(toGoNm / 12, 0.3, 1) - (toGoNm - ltg));
    }

    /// <summary>
    /// ATPA: behind another inside the live approach (45 flying miles), the gap as that one crosses the threshold if both go on as planned, against the miles
    /// wanted; the speed that makes it (never inside 5 miles, 7110.65 5-7-2). Returns the target airspeed. Its cone for the map: how
    /// many miles it needs, how many it has, and whether it will hold ("ok"), needs watching ("warn": short within 45 s) or acting
    /// on ("alert": within 24 s, or short now).
    /// </summary>
    private double Atpa(Flight f, double targetIas, double dth)
    {
        f.AtpaState = ""; f.AtpaLate = 0;
        if (!UseAirCore || f.Kind != "arrival" || f.OnGround || dth is > LiveNm or < 0.5 || f.Rwy is not { } rwy || FinalLead(f) is not { } lead) return targetIas;
        var nm = Geo2.MPerNm;
        var leadD = lead == UserArr ? LeadToGo(lead, 0) : (lead.ThrS - lead.S) / nm;
        if (double.IsNaN(leadD) || leadD < 0.1) return targetIas;
        // The one ahead may have more miles to fly (from the other side, kept on its downwind): it's spaced on its landing time all the same (31 Dec,
        // KDEN SWA1198 behind SWA3823: not slowed at all from 45 to 20 nm, 1.8 nm behind it as they merged). On the final it's the order's to sort out.
        if (leadD > dth && (dth < 12 || LinedUp(f))) return targetIas;
        var need = FinalNeedNm(lead, f); var gap = dth - leadD;
        f.AtpaNeedNm = need; f.AtpaGapNm = Math.Max(0, gap);
        var closing = (f.Gs - (lead == UserArr ? UserGs : lead.Gs)) / 3600;   // nm a second
        double At(double t) => gap - Math.Max(0, closing) * t;
        var both = LinedUp(f) && (lead == UserArr ? leadD < 20 : LinedUp(lead));
        if (both) f.AtpaState = gap < need || At(24) < need ? "alert" : At(45) < need ? "warn" : "ok";
        if (dth < 5) return targetIas;
        // The miles it may still fly until the one ahead crosses the threshold, the last of them (inside 5) at its approach speed.
        var tl = LandsIn(lead, leadD);
        if (double.IsNaN(tl) || tl < 10) return targetIas;
        var want = FinalWantNm(lead, f) + 0.6;
        var vappGs = Math.Max(90, f.P.Vapp - WindAt(rwy.ElevationFt + 1000).Headwind(rwy.Heading));
        var slow = want < 5 ? (5 - want) / vappGs * 3600 : 0;
        var run = dth - Math.Max(5, want);
        if (run < 0.3 || tl - slow < 5) return targetIas;
        var gs = run / (tl - slow) * 3600;
        // Far out the plan (way and speed) does it; here only what's short, and only down to a speed a controller may give.
        var ias = Wind.Cas(Math.Max(100, gs - TailwindKt(f.AltFt, f.Heading)), f.AltFt);
        var floor = dth > 20 ? 210.0 : f.P.Family != "turboprop" ? 170 : 150;
        if (dth < 9) floor = Math.Max(f.P.Vapp + 10, 150);
        // What it takes to get there at its own speeds, against what it may take: far out, the average to there isn't the speed to fly now (it slows
        // on the way anyway), so the same share off all of it.
        var own = EtaToThreshold(f, dth) - EtaToThreshold(f, Math.Max(5, want));
        // Against the speed it would really fly here (the real flights'), not the most it's allowed: 9 % off 250 kt was still what it was doing
        // (KDEN SWA1198, 31 Dec: 2.4 nm behind SWA3823 all the way down the final, never slowed).
        if (dth > 9) targetIas = Math.Min(targetIas, AirCoreSpeed(f, targetIas, dth));
        if (dth > 22) ias = own >= tl - slow - 3 ? targetIas : targetIas * own / (tl - slow);
        ias = Math.Round(Math.Max(floor, ias) / 5) * 5;
        // What it loses by that: the one behind it counts it.
        if (ias < targetIas - 3) f.AtpaLate = Math.Clamp(tl - slow - own, 0, own * (targetIas / ias - 1));
        if (ias >= targetIas - 3) return targetIas;
        if (_airCoreNoted.Add("atpa" + f.Callsign + lead.Callsign))
            Log($"{f.Callsign}: ATPA — {gap:0.0} nm behind {lead.Callsign} {dth:0} nm out, {want:0.0} wanted as it lands: reduce speed to {ias:0} knots");
        return ias;
    }

    private double LandsIn(Flight o, double dNm) => o == UserArr ? o.EtaSec : EtaToThreshold(o, dNm) + o.AtpaLate;   // and what it's being slowed for the one ahead of it

    /// <summary>Where an arrival would be if it were exactly on its planned landing time: its slot marker (null within 5 s of it).</summary>
    public V2? SlotMarker(Flight f)
    {
        if (f.Kind != "arrival" || f.OnGround || f.Path is not { } p || double.IsNaN(f.SlotDev) || Math.Abs(f.SlotDev) < 5 || Math.Abs(f.SlotDev) > 600) return null;
        var s = f.S + f.SlotDev * Math.Max(100, f.Gs) * Kt;
        return s < 0 || s > f.ThrS ? null : p.At(s).p;
    }

    /// <summary>For the landed line: how often its route was changed on the way in (agreed: more than about four means the spacing
    /// was wrong earlier).</summary>
    private static string RouteChangesReport(Flight f) => f.AirCore ? $"; {(f.TurnSteps > 0 ? $"base turn moved {f.TurnSteps} times; " : "")}route changed {f.RouteChanges} times{(f.RouteChanges > 4 ? " — more than it should need" : "")}" : "";
}
