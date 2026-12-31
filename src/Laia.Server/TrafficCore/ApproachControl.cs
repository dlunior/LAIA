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
            if (dth < 4 || LinedUp(f) || FinalLead(f) is not { } lead) { f.JRingNm = double.NaN; continue; }
            if (Time - f.JRingAt < 4) continue;
            f.JRingAt = Time;
            var band = Bands?.For(rwy.Ident, true); var comp = band?.CompressionNm ?? 1.7;
            // The way it's on.
            var here = new List<V2>();
            for (var s = f.S; s < f.ThrS; s += 0.4 * nm) here.Add(f.Path!.At(s).p);
            here.Add(rwy.Threshold);
            if (here.Count < 4) continue;
            var (toRoll, fromRoll, toTurn, at) = RollOn(here, rwy, f.Heading);
            if (double.IsNaN(toRoll)) { f.JRingNm = double.NaN; continue; }
            var sec = Math.Max(0, EtaToThreshold(f, dth) - EtaToThreshold(f, fromRoll));
            var room = RollRoom(f, lead, sec, fromRoll, comp);
            f.JRingNm = FinalNeedNm(lead, f); f.JRingPos = at; f.JRingShortNm = Math.Max(0, -room);
            if (band is null || TurnedIn(f, dth) || Time - f.TurnAskedAt < 12) continue;
            // Speed takes up to a sixth of what's left before the final.
            var speedNm = Math.Max(0, toRoll - 3) * 0.16;
            var atTurn = toTurn < 3.5 && toRoll < 25;
            var later = room < -0.3 && atTurn || room < -(speedNm + 0.7) && Time - f.RouteChangedAt > 60;
            // More room than it needs, the turn near, somebody behind it: turned in earlier, once.
            var sooner = !later && room is > 2.5 and < 90 && f.TurnedEarly < 1 && toTurn is > 1 and < 8 && toRoll < 25 && fromRoll > 8
                && lead != UserArr && !lead.Rejoin && !lead.WentAround && Flights.Any(o => o != f && !o.Done && !o.OnGround && o.LeaderCs == f.Callsign && (o.ThrS - o.S) / nm - dth < 7);
            if (!later && !sooner) continue;
            f.TurnAskedAt = Time;
            var opts = AirCore.FromLibrary(band, rwy, f.Pos, f.Heading, TailwindKt(f.AltFt, f.Heading), 24)
                .Where(o => later ? o.LengthNm > dth + 0.7 : o.LengthNm < dth - 1.5).Where(o => WayProblem(f, rwy, o.Pts) is null && !WouldCircle(f, o.Pts))
                .OrderBy(o => later ? o.LengthNm : -o.LengthNm).ToList();
            AirCore.Way? pick = null; var pickRoom = room; var n = 0;
            foreach (var o in opts)
            {
                var (tr, fr, tt, _) = RollOn(o.Pts, rwy, f.Heading);
                if (double.IsNaN(tr) || fr < 5) continue;
                var rm = RollRoom(f, lead, Math.Max(0, sec + (tr - toRoll) / 210 * 3600), fr, comp);
                // Right at the turn what's asked is a clear roll-out; further out, what speed can't take.
                var enough = later ? rm >= (atTurn ? 0 : -Math.Max(0, tr - 3) * 0.16) : rm >= 0.8;
                if (!enough) { if (later && rm > pickRoom + 0.8 && o.LengthNm < dth + 12) { pick = o; pickRoom = rm; } continue; }
                if (n++ < 4 && PlannedMeet(f, o.Pts) is not null) continue;
                pick = o; pickRoom = rm; break;
            }
            if (pick is null) continue;
            var was = dth;
            SetAirCoreWay(f, rwy, band, pick.Pts, pick.Alt, pick.Gs, pick.How, pick.MinAircraft);
            f.S = 0; f.Frozen = false; f.EtaAt = -99; f.AirCoreHow = pick.How; f.AirCorePlannedAt = Time;
            RefreshEta(f);
            if (atTurn || sooner) f.TurnSteps++; else { f.RouteChanges++; f.RouteChangedAt = Time; }
            if (sooner) f.TurnedEarly++;
            Log(sooner ? $"{f.Callsign}: turned in {was - pick.LengthNm:0.0} nm sooner, as real flights were — {room:0.0} nm more room behind {lead.Callsign} than it needs"
                : atTurn ? $"{f.Callsign}: not turning in yet — {-room:0.0} nm short of the room behind {lead.Callsign} if it did; on for {pick.LengthNm - was:0.0} nm more, as real flights went"
                : $"{f.Callsign}: {pick.LengthNm - was:0.0} nm further round, as real flights went — {-room:0.0} nm short behind {lead.Callsign}, more than speed can take");
        }
    }
}
