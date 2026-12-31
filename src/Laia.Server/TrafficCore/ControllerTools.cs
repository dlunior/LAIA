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
        var left = lead.EtaSec - (lead == UserArr ? 0 : Math.Max(0, Math.Min(30, Time - lead.EtaAt))) - t;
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

    /// <summary>Every 6 s, for each arrival still to turn in: where it will roll onto the final, and its J-ring there. Short: it is planned
    /// again at once — the next real turn-in out that is clear.</summary>
    private void JRingWatch()
    {
        var nm = Geo2.MPerNm;
        foreach (var f in Flights)
        {
            if (f.Kind != "arrival" || f.Done || f.OnGround || f.Path is not { } path || f.Rwy is not { } rwy) { f.JRingNm = double.NaN; continue; }
            var dth = (f.ThrS - f.S) / nm;
            if (!UseAirCore || dth is > 45 or < 4 || LinedUp(f) || FinalLead(f) is not { } lead) { f.JRingNm = double.NaN; continue; }
            if (Time - f.JRingAt < 6) continue;
            f.JRingAt = Time;
            // Where its way rolls onto the final.
            var join = double.NaN;
            for (var s = f.S; s < f.ThrS; s += 0.25 * nm)
            {
                var a = path.At(s);
                if (rwy.Along(a.p) < 0 && Math.Abs(rwy.Offset(a.p)) < 0.35 * nm && Math.Abs(Geo2.Diff(a.dir, rwy.Heading)) < 30) { join = s; f.JRingPos = a.p; break; }
            }
            if (double.IsNaN(join)) { f.JRingNm = double.NaN; continue; }
            var toGo = (f.ThrS - join) / nm;
            var t = Math.Max(0, EtaToThreshold(f, dth) - EtaToThreshold(f, toGo));
            f.JRingNm = FinalNeedNm(lead, f);
            f.JRingShortNm = JRingShort(f, lead, t, toGo, Bands?.For(rwy.Ident, true)?.CompressionNm ?? 1.7);
            var before = (join - f.S) / nm;
            if (f.JRingShortNm > 0.3 && f.AirCore && !TurnedIn(f, dth) && before < 25 && Time - f.JRingAsked > 20)
            {
                f.JRingAsked = Time; f.AirCoreUrgent = true;
                if (_airCoreNoted.Add("jring" + f.Callsign + lead.Callsign))
                    Log($"{f.Callsign}: J-ring — rolling onto the final {toGo:0.0} nm out, {f.JRingShortNm:0.0} nm short of the room behind {lead.Callsign} ({f.JRingNm:0.0} needed and this field's compression); looking for a later real turn-in");
            }
        }
    }

    /// <summary>
    /// ATPA: behind another inside 25 flying miles, the gap as that one crosses the threshold if both go on as planned, against the miles
    /// wanted; the speed that makes it (never inside 5 miles, 7110.65 5-7-2). Returns the target airspeed. Its cone for the map: how
    /// many miles it needs, how many it has, and whether it will hold ("ok"), needs watching ("warn": short within 45 s) or acting
    /// on ("alert": within 24 s, or short now).
    /// </summary>
    private double Atpa(Flight f, double targetIas, double dth)
    {
        f.AtpaState = "";
        if (!UseAirCore || f.Kind != "arrival" || f.OnGround || dth is > 25 or < 0.5 || f.Rwy is not { } rwy || FinalLead(f) is not { } lead) return targetIas;
        var nm = Geo2.MPerNm;
        var leadD = lead == UserArr ? LeadToGo(lead, 0) : (lead.ThrS - lead.S) / nm;
        if (double.IsNaN(leadD) || leadD < 0.1 || leadD > dth) return targetIas;
        var need = FinalNeedNm(lead, f); var gap = dth - leadD;
        f.AtpaNeedNm = need; f.AtpaGapNm = gap;
        var closing = (f.Gs - (lead == UserArr ? UserGs : lead.Gs)) / 3600;   // nm a second
        double At(double t) => gap - Math.Max(0, closing) * t;
        var both = LinedUp(f) && (lead == UserArr ? leadD < 20 : LinedUp(lead));
        if (both) f.AtpaState = gap < need || At(24) < need ? "alert" : At(45) < need ? "warn" : "ok";
        if (dth < 5) return targetIas;
        // The miles it may still fly until the one ahead crosses the threshold, the last of them (inside 5) at its approach speed.
        var tl = LandsIn(lead, leadD);
        if (double.IsNaN(tl) || tl < 10) return targetIas;
        var want = FinalWantNm(lead, f) + 0.3;
        var vappGs = Math.Max(90, f.P.Vapp - WindAt(rwy.ElevationFt + 1000).Headwind(rwy.Heading));
        var slow = want < 5 ? (5 - want) / vappGs * 3600 : 0;
        var run = dth - Math.Max(5, want);
        if (run < 0.3 || tl - slow < 5) return targetIas;
        var gs = run / (tl - slow) * 3600;
        // Far out the plan (way and speed) does it; here only what's short, and only down to a speed a controller may give.
        var ias = Wind.Cas(Math.Max(100, gs - TailwindKt(f.AltFt, f.Heading)), f.AltFt);
        var floor = dth > 20 ? 210.0 : f.P.Family != "turboprop" ? 170 : 150;
        if (dth < 9) floor = Math.Max(f.P.Vapp + 10, 150);
        ias = Math.Round(Math.Max(floor, ias) / 5) * 5;
        if (ias >= targetIas - 3) return targetIas;
        if (_airCoreNoted.Add("atpa" + f.Callsign + lead.Callsign))
            Log($"{f.Callsign}: ATPA — {gap:0.0} nm behind {lead.Callsign} {dth:0} nm out, {want:0.0} wanted as it lands: reduce speed to {ias:0} knots");
        return ias;
    }

    private double LandsIn(Flight o, double dNm) => o == UserArr ? o.EtaSec : EtaToThreshold(o, dNm);

    /// <summary>Where an arrival would be if it were exactly on its planned landing time: its slot marker (null within 5 s of it).</summary>
    public V2? SlotMarker(Flight f)
    {
        if (f.Kind != "arrival" || f.OnGround || f.Path is not { } p || double.IsNaN(f.SlotDev) || Math.Abs(f.SlotDev) < 5 || Math.Abs(f.SlotDev) > 600) return null;
        var s = f.S + f.SlotDev * Math.Max(100, f.Gs) * Kt;
        return s < 0 || s > f.ThrS ? null : p.At(s).p;
    }

    /// <summary>For the landed line: how often its route was changed on the way in (agreed: more than about four means the spacing
    /// was wrong earlier).</summary>
    private static string RouteChangesReport(Flight f) => f.AirCore ? $"; route changed {f.RouteChanges} times{(f.RouteChanges > 4 ? " — more than it should need" : "")}" : "";
}
