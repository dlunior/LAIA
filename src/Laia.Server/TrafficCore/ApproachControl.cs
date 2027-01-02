namespace Laia.Server.TrafficCore;

/// <summary>
/// Approach works live (user, a VATSIM controller, 31 Dec: "approach controllers don't really plan... ever. they work in live time just
/// keep spacing and turns to ensure separation between aircraft"). Inside 45 flying miles there's no landing-time plan: every few
/// seconds, for each aircraft, the controller's own questions — who does it follow and how far back is it; closing: slow it
/// (ATPA, ControllerTools.cs); if it turns in now, does it roll out with room (the J-ring): yes, turn; no, keep it on the
/// downwind and ask again; more to lose than speed can take: a longer real way now. Turns only where real flights turn. Further
/// out, center and flow keep the landing times, so traffic arrives spaced.
/// </summary>
public sealed partial class TrafficWorld
{
    private const double LiveNm = 45;

    /// <summary>Worked live by approach: on a real way in, inside 45 flying miles, not coming back round.</summary>
    private bool LiveApproach(Flight f) => UseAirCore && f.AirCore && f.Kind == "arrival" && !f.OnGround && !f.Done && f.Path is not null && !f.WentAround && !f.Rejoin
        && f.Phase != "go-around" && (f.ThrS - f.S) / Geo2.MPerNm < LiveNm;

    /// <summary>Too high to get down and slowed in so many flying miles (about 300 ft a mile, two to slow in).</summary>
    private static bool TooHigh(Flight f, RunwayEnd rwy, double miles) => (f.AltFt - rwy.ElevationFt) / 310 + 2 > miles;

    /// <summary>
    /// How much sooner (s) the one behind must get to the runway to go first. Worked live, the order stands: one kept on its downwind for the one
    /// ahead isn't passed for it (JZA597, CYVR, 31 Dec: 1.3 nm further for WJA325, WJA119 put in front of it, 5.6 nm short, a go-around).
    /// </summary>
    private double LiveSwapSec(Flight a, Flight b, bool bOnFinal) => !LiveApproach(a) || !LiveApproach(b) ? 10 : bOnFinal ? 20 : Time - a.TurnAskedAt < 180 ? 90 : 50;

    /// <summary>Where a way rolls onto the final: flying miles to there and miles to go from there; and how far to the first turn off the
    /// heading it's on now (its base turn, on a downwind). NaN when it never does.</summary>
    private static (double toRoll, double fromRoll, double toTurn, V2 at) RollOn(IReadOnlyList<V2> pts, RunwayEnd rwy, double heading)
    {
        var nm = Geo2.MPerNm; double run = 0, total = 0; var turn = double.NaN; var roll = double.NaN; V2 where = default;
        for (var i = 1; i < pts.Count; i++) total += (pts[i] - pts[i - 1]).Length;
        for (var i = 1; i < pts.Count; i++)
        {
            var seg = pts[i] - pts[i - 1]; var L = seg.Length;
            if (L < 1) continue;
            var b = seg.Bearing;
            if (double.IsNaN(turn) && run + L > 0.3 * nm && Math.Abs(Geo2.Diff(heading, b)) > 30) turn = run;
            for (var s = 0.0; s < L && double.IsNaN(roll); s += 0.25 * nm)
            {
                var p = pts[i - 1] + seg * (s / L);
                if (rwy.Along(p) < 0 && Math.Abs(rwy.Offset(p)) < 0.35 * nm && Math.Abs(Geo2.Diff(b, rwy.Heading)) < 35) { roll = run + s; where = p; }
            }
            if (!double.IsNaN(roll)) break;
            run += L;
        }
        return (roll / nm, (total - roll) / nm, double.IsNaN(turn) ? double.PositiveInfinity : turn / nm, where);
    }

    /// <summary>Miles of room as it rolls onto the final behind the one ahead, beyond what's needed there (radar, wake, four behind the pilot, and what
    /// real pairs here lose to compression); negative: short of it.</summary>
    private double RollRoom(Flight f, Flight lead, double sec, double toGoNm, double compressionNm)
    {
        var ltg = LeadToGo(lead, sec);
        return double.IsNaN(ltg) ? 99 : toGoNm - ltg - FinalNeedNm(lead, f) - compressionNm * Math.Clamp(toGoNm / 12, 0.3, 1);
    }

    /// <summary>Every 4 s for each: the controller's questions.</summary>
    private void ApproachLive()
    {
        var nm = Geo2.MPerNm;
        foreach (var f in Flights.ToList())
        {
            if (!LiveApproach(f) || f.Rwy is not { } rwy) { f.JRingNm = double.NaN; continue; }
            var dth = (f.ThrS - f.S) / nm;
            // The real speeds again once a conflict's plan has done its work: spacing is on the one ahead from here.
            if (f.AirCoreScale != 1 && Time - f.AirCorePlannedAt > 120) { f.AirCoreScale = 1; f.EtaAt = -99; }
            if (dth < 4 || LinedUp(f)) { f.JRingNm = double.NaN; continue; }
            if (Time - f.JRingAt < 4) continue;
            var lead = FinalLead(f);
            f.JRingAt = Time;
            // Somebody else in front of it now: the way it was given was for the old order, so it's looked at afresh, at once (1 Jan, KRSW DAL1225: sent
            // 20 nm round to follow the pilot, then put ahead of him, and it flew the whole 20 nm with nearly 5 minutes of room).
            var leadCs = lead?.Callsign ?? "";
            if (f.LiveLeadCs is { } was0 && was0 != leadCs) { f.TurnedEarly = 0; f.TurnAskedAt = -1e9; }
            f.LiveLeadCs = leadCs;
            var band = Bands?.For(rwy.Ident, true); var comp = band?.CompressionNm ?? 1.7;
            // The way it's on.
            var here = new List<V2>();
            for (var s = f.S; s < f.ThrS; s += 0.4 * nm) here.Add(f.Path!.At(s).p);
            here.Add(rwy.Threshold);
            if (here.Count < 4) continue;
            var (toRoll, fromRoll, toTurn, at) = RollOn(here, rwy, f.Heading);
            if (double.IsNaN(toRoll)) { f.JRingNm = double.NaN; continue; }
            var sec = Math.Max(0, EtaToThreshold(f, dth) - EtaToThreshold(f, fromRoll));
            var room = lead is null ? 99 : RollRoom(f, lead, sec, fromRoll, comp);
            var high = dth < 30 && TooHigh(f, rwy, dth + 1.5);
            if (lead is null) f.JRingNm = double.NaN;
            else { f.JRingNm = FinalNeedNm(lead, f); f.JRingPos = at; f.JRingShortNm = Math.Max(0, -room); }
            if (band is null || TurnedIn(f, dth) || Time - f.TurnAskedAt < 12) continue;
            // Speed takes about a twelfth of what's left before the final (210 kt is the slowest a controller may give beyond 20 miles).
            var speedNm = Math.Max(0, toRoll - 3) * 0.08;
            var atTurn = toTurn < 3.5 && toRoll < 25;
            var later = (room < -0.3 || high) && atTurn || room < -(speedNm + 0.7) && Time - f.RouteChangedAt > 60;
            // More room than it needs: turned in earlier (user, 1 Jan: "it's like it set a path and ignored that there was plenty of room"). Whoever
            // is behind it, the pilot included, and with nobody ahead of it too. Only where real flights turned.
            // The room a departure between the two needs is left too (flight tests, 1 Jan: KATL EDV5209 turned in and took a departure's gap).
            var gapNm = lead is null ? 0 : Math.Max(0, ThresholdGapNeeded(lead, f) - ThresholdGapNeeded(lead, f, forDepartures: false)) / 3600 * 140;
            var sooner = !later && !high && room > 3 + gapNm && f.TurnedEarly < 3 && Time - f.RouteChangedAt > 30 && toTurn > 1 && !double.IsInfinity(toTurn) && fromRoll > 8
                && (lead is null ? !f.BehindUser : !lead.Rejoin && !lead.WentAround);
            if (!later && !sooner) continue;
            f.TurnAskedAt = Time;
            // One coming straight in behind it, with no turn left to make: it goes first when this one would only be kept out in front of it (KLAX SWA361, 31 Dec:
            // 26 nm straight in, UAL1221 sent 7 nm further round ahead of it, 1.3 nm behind it at 6 miles).
            if (later && lead is not null && lead != UserArr && Flights.FirstOrDefault(o => o != f && !o.Done && !o.OnGround && o.LeaderCs == f.Callsign && o.AirCore && o.Rwy?.Runway == rwy.Runway && (o.ThrS - o.S) / nm < Math.Min(30, dth + 4)
                    && Math.Abs(rwy.Offset(o.Pos)) < 1.2 * nm && rwy.Along(o.Pos) < 0 && Math.Abs(Geo2.Diff(o.Heading, rwy.Heading)) < 20) is { } sb
                && EtaToThreshold(sb, (sb.ThrS - sb.S) / nm) is var sbs && sbs < sec + EtaToThreshold(f, fromRoll) - room / 150 * 3600 + 75
                && sbs > LandsIn(lead, (lead.ThrS - lead.S) / nm) + ThresholdGapNeeded(lead, sb, forDepartures: false) - 30 && !double.IsNaN(sb.OrderKey) && !double.IsNaN(f.OrderKey))
            {
                (f.OrderKey, sb.OrderKey) = (sb.OrderKey, f.OrderKey); f.Frozen = true; sb.Frozen = true; f.LeaderCs = sb.Callsign; sb.LeaderCs = lead.Callsign;
                Log($"{sb.Callsign}: ahead of {f.Callsign} for {rwy.Ident} — it's straight in, {f.Callsign} still has its turn to make and no room behind {lead.Callsign}");
                continue;
            }
            var opts = AirCore.FromLibrary(band, rwy, f.Pos, f.Heading, TailwindKt(f.AltFt, f.Heading), 24).Concat(later ? AirCore.FlownOptions(band, rwy, f.Pos, f.Heading) : new())
                .Where(o => later ? o.LengthNm > dth + 0.7 && o.LengthNm < dth + 12 : o.LengthNm < dth - (f.TurnedEarly == 0 ? 1.5 : 3) && o.MinAircraft >= 3).Where(o => WayProblem(f, rwy, o.Pts) is null && !WouldCircle(f, o.Pts))
                .OrderBy(o => o.LengthNm).ToList();
            AirCore.Way? pick = null; var pickRoom = room; var n = 0;
            foreach (var o in opts)
            {
                var (tr, fr, tt, _) = RollOn(o.Pts, rwy, f.Heading);
                if (double.IsNaN(tr) || fr < (sooner ? 7 : 5) || (sooner && TooHigh(f, rwy, o.LengthNm))) continue;
                var rm = lead is null ? 99 : RollRoom(f, lead, Math.Max(0, sec + (tr - toRoll) / 210 * 3600), fr, comp);
                // Right at the turn what's asked is a clear roll-out; further out, what speed can't take.
                var enough = later ? rm >= (atTurn ? 0 : -Math.Max(0, tr - 3) * 0.08) : rm >= 2 + gapNm;
                if (later && high && TooHigh(f, rwy, o.LengthNm + 0.5) && o.LengthNm < dth + 8) { pick = o; pickRoom = rm; continue; }
                if (!enough) { if (later && rm > pickRoom + 0.8 && o.LengthNm < dth + 12) { pick = o; pickRoom = rm; } continue; }
                if (n++ < 4 && PlannedMeet(f, o.Pts) is not null) continue;
                pick = o; pickRoom = rm; break;
            }
            if (pick is null)
            {
                // No room behind the one ahead by any real way: the order is looked at again while that one still has its turn to make.
                if (later && lead is not null) { f.NoFitAt = Time; f.NoFitNm = -room; f.NoFitBehind = lead.Callsign; }
                if (later && _airCoreNoted.Add("nolater" + f.Callsign))
                    Log($"{f.Callsign}: {-room:0.0} nm short of the room behind {lead?.Callsign ?? "nobody"} as it rolls onto the final ({toRoll:0} nm ahead, {fromRoll:0} nm out), no longer real way from here ({opts.Count} looked at) — speed");
                continue;
            }
            var was = dth;
            SetAirCoreWay(f, rwy, band, pick.Pts, pick.Alt, pick.Gs, pick.How, pick.MinAircraft);
            f.S = 0; f.EtaAt = -99;   // its place in the order stays (Frozen): kept on its downwind for the one ahead, nobody goes past it
            f.AirCoreHow = pick.How; f.AirCorePlannedAt = Time;
            RefreshEta(f);
            if (atTurn || sooner) f.TurnSteps++; else { f.RouteChanges++; f.RouteChangedAt = Time; }
            if (sooner) f.TurnedEarly++;
            var who = lead?.Callsign ?? "nobody";
            Log(high && later && room >= -0.3 ? $"{f.Callsign}: not turning in yet — too high ({f.AltFt - rwy.ElevationFt:N0} ft above the field, {was:0} nm to fly); on for {pick.LengthNm - was:0.0} nm more, as real flights went"
                : sooner ? $"{f.Callsign}: turned in {was - pick.LengthNm:0.0} nm sooner, as real flights were — {(lead is null ? "nobody ahead of it" : $"{room:0.0} nm more room behind {who} than it needs")}"
                : atTurn ? $"{f.Callsign}: not turning in yet — {-room:0.0} nm short of the room behind {who} if it did; on for {pick.LengthNm - was:0.0} nm more, as real flights went"
                : $"{f.Callsign}: {pick.LengthNm - was:0.0} nm further round, as real flights went — {-room:0.0} nm short behind {who}, more than speed can take");
        }
    }
}
