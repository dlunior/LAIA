using Laia.Common.SimConnect;

namespace Laia.Server.TrafficCore;

/// <summary>One pilot flying in LAIA World: their LAIA Sim, their aircraft, their own SimBrief plan.</summary>
public sealed class Pilot
{
    public string Id { get; init; } = "";
    public AircraftState State { get; set; } = new();
    public DateTime SeenUtc { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public string Address { get; set; } = "";
    public string SimBriefUser { get; set; } = "";
    /// <summary>Their SimBrief plan's parts LAIA uses for them (set when it's loaded).</summary>
    public string PlanCallsign { get; set; } = "";
    public string PlanOrigin { get; set; } = "";
    public string PlanDestination { get; set; } = "";
    public string PlanAircraft { get; set; } = "";
    public string PlanStatus { get; set; } = "";
    public DateTime PlanTriedUtc { get; set; } = DateTime.MinValue;
    public string PlanFor { get; set; } = "";
    /// <summary>VATSIM mode, the pilot's own choice in LAIA Sim.</summary>
    public bool Vatsim => State.VatsimMode;
    /// <summary>World's reason for putting them in VATSIM mode itself (another pilot is already flying their callsign).</summary>
    public string? VatsimBecause { get; set; }
    public bool Quiet => Vatsim || VatsimBecause is not null;
    public bool Live => State.Connected && DateTime.UtcNow - SeenUtc < TimeSpan.FromSeconds(30);
    /// <summary>Their callsign: the SimBrief plan's, else what the sim says.</summary>
    public string Callsign => PlanCallsign is { Length: > 0 } c ? c.ToUpperInvariant()
        : State.AtcAirline.Length > 0 || State.AtcFlightNumber.Length > 0 ? (State.AtcAirline + State.AtcFlightNumber).ToUpperInvariant().Replace(" ", "")
        : State.AtcId.ToUpperInvariant();
}

/// <summary>
/// Release D (more than one pilot): every LAIA Sim that sends updates, told apart by its own ID (user, 27 Dec: "LAIA-Sim
/// should the one APP all users use"). For now (D1) one of them — the first to connect who isn't in VATSIM mode — is the
/// pilot the airports and notices are built around, as the single pilot was; the others are drawn in each other's sims,
/// shown on the map and kept clear of by the whole sky. D2 gives every pilot the full experience.
/// </summary>
public sealed class PilotRoster
{
    private readonly object _gate = new();
    /// <summary>Where the roster's log lines go.</summary>
    public Action<string> Log { get; set; } = _ => { };
    /// <summary>Asked to load a pilot's SimBrief plan (the server does it; tests set plans by hand).</summary>
    public Action<Pilot, string>? FetchPlan { get; set; }
    private readonly Dictionary<string, Pilot> _all = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An update from a LAIA Sim. A LAIA Sim from before Release D sends no ID: it's known by its address.</summary>
    public Pilot Seen(AircraftState st, string? address)
    {
        var id = st.PilotId is { Length: > 0 } pid ? pid : "ip:" + (address ?? "?");
        Pilot p;
        lock (_gate)
        {
            if (!_all.TryGetValue(id, out p!))
            {
                p = new Pilot { Id = id, FirstSeenUtc = DateTime.UtcNow };
                _all[id] = p;
            }
            if (!p.Live && st.Connected) p.FirstSeenUtc = DateTime.UtcNow;   // back after a while: joins the queue again
            var wasVatsim = p.Vatsim;
            p.State = st; p.SeenUtc = DateTime.UtcNow; p.Address = address ?? "";
            p.SimBriefUser = st.SimBriefUser?.Trim() ?? "";
            if (wasVatsim != p.Vatsim) Log($"Pilot {Name(p)}: VATSIM mode {(p.Vatsim ? "on (no LAIA traffic or notices in their sim)" : "off")}");
            Forget();
            CheckCallsigns();
        }
        // Their own plan, as the single pilot's was: on connecting, when the username changes, and every 15 minutes.
        if (p.SimBriefUser.Length > 0 && (p.PlanFor != p.SimBriefUser || DateTime.UtcNow - p.PlanTriedUtc > TimeSpan.FromMinutes(15)))
        {
            p.PlanTriedUtc = DateTime.UtcNow; p.PlanFor = p.SimBriefUser;
            FetchPlan?.Invoke(p, p.SimBriefUser);
        }
        return p;
    }

    /// <summary>
    /// Two pilots with the same callsign (user, 27 Dec: "Ask them to refile with a new callsign, if they dont they are in
    /// VATSIM mode til they do"): the one who connected later is asked to refile, and is in VATSIM mode until they do.
    /// </summary>
    /// <summary>A pilot's plan has loaded (or changed).</summary>
    public void PlanLoaded(Pilot p, string callsign, string origin, string destination, string aircraft)
    {
        var changed = p.PlanCallsign != callsign || p.PlanOrigin != origin || p.PlanDestination != destination;
        p.PlanCallsign = callsign; p.PlanOrigin = origin; p.PlanDestination = destination; p.PlanAircraft = aircraft;
        if (changed) Log($"Pilot {Name(p)}: SimBrief plan {callsign} {origin}-{destination} ({aircraft})");
        lock (_gate) CheckCallsigns();
    }

    private void CheckCallsigns()
    {
        var live = _all.Values.Where(x => x.Live).OrderBy(x => x.FirstSeenUtc).ToList();
        foreach (var p in live)
        {
            var cs = p.Callsign;
            var first = cs.Length == 0 ? null : live.FirstOrDefault(o => o != p && o.FirstSeenUtc <= p.FirstSeenUtc && o.Callsign == cs);
            var why = first is null ? null
                : $"Another pilot is already flying as {cs}. Refile in SimBrief with a new callsign — until then you're in VATSIM mode (no LAIA traffic or notices).";
            if (why == p.VatsimBecause) continue;
            Log(why is null ? $"Pilot {Name(p)}: callsign {cs} is clear now — out of VATSIM mode" : $"Pilot {Name(p)}: {cs} is already being flown by another pilot — asked to refile; in VATSIM mode until then");
            p.VatsimBecause = why;
        }
    }

    private void Forget()
    {
        foreach (var k in _all.Where(kv => DateTime.UtcNow - kv.Value.SeenUtc > TimeSpan.FromHours(2)).Select(kv => kv.Key).ToList()) _all.Remove(k);
    }

    public static string Name(Pilot p) => p.Callsign is { Length: > 0 } c ? c : "no callsign yet";

    /// <summary>Everyone flying now (seen in the last 30 s), first to connect first.</summary>
    public List<Pilot> Live()
    {
        lock (_gate) return _all.Values.Where(x => x.Live).OrderBy(x => x.FirstSeenUtc).ToList();
    }

    /// <summary>The pilot the airports and notices are built around for now (D1): the first to connect who isn't in VATSIM mode.</summary>
    public Pilot? Driver()
    {
        lock (_gate) return _all.Values.Where(x => x.Live && !x.Quiet).OrderBy(x => x.FirstSeenUtc).FirstOrDefault();
    }

    /// <summary>
    /// The other pilots to draw in this pilot's sim (user, 27 Dec, agreed: like AI traffic — their type from their SimBrief
    /// plan in their airline's paint, matched by LAIA Sim the same way): within 80 nm and 20,000 ft. Pilots in VATSIM mode
    /// are still drawn for the others (agreed: "Friends still see them"); a pilot in VATSIM mode sees nobody from LAIA.
    /// </summary>
    public List<TrafficAircraft> DrawFor(Pilot me)
    {
        var res = new List<TrafficAircraft>();
        if (me.Quiet) return res;
        foreach (var o in Live())
        {
            if (o == me || !o.State.Connected) continue;
            var s = o.State;
            if (Geo2.DistanceNm(me.State.Lat, me.State.Lon, s.Lat, s.Lon) > 80 || Math.Abs(me.State.AltitudeFt - s.AltitudeFt) > 20000) continue;
            var d = Draw(o);
            // On the receiver's scale, as LAIA's own traffic is drawn: the other pilot's flight level plus the receiver's
            // true − pressure (both read the same altimeter setting, so they see each other where their altimeters say).
            if (o.State.PressureAltFt != 0 && me.State.PressureAltFt != 0 && !o.State.OnGround)
                d.AltFt = o.State.PressureAltFt + Math.Clamp(me.State.AltitudeFt - me.State.PressureAltFt, -3000, 3000);
            res.Add(d);
        }
        return res;
    }

    public static TrafficAircraft Draw(Pilot o)
    {
        var s = o.State;
        var cs = o.Callsign;
        var airline = new string(cs.TakeWhile(char.IsLetter).ToArray());
        if (airline.Length != 3) airline = s.AtcAirline.Length == 3 ? s.AtcAirline.ToUpperInvariant() : "";
        var agl = Math.Max(0, s.AglFt);
        var lights = 1 | 2 | 32;
        if (!s.OnGround) lights |= 4;
        if (!s.OnGround && s.AltitudeFt < 10000 || s.OnGround && s.GroundSpeed > 30) lights |= 8;
        if (s.OnGround && s.GroundSpeed > 3 && s.GroundSpeed <= 30) lights |= 16;
        return new TrafficAircraft
        {
            Id = "pilot-" + (o.Id.Length > 12 ? o.Id[..12] : o.Id),
            Callsign = cs,
            Airline = airline,
            Type = o.PlanAircraft is { Length: > 0 } t ? t.ToUpperInvariant() : "A320",
            Lat = s.Lat, Lon = s.Lon,
            AltFt = s.AltitudeFt, AglFt = agl, OnGround = s.OnGround,
            TimeMs = new DateTimeOffset(o.SeenUtc).ToUnixTimeMilliseconds(),
            Heading = s.HeadingTrue,
            GroundSpeed = s.GroundSpeed, VerticalSpeed = s.VerticalSpeed,
            GearDown = s.OnGround || agl < 2500,
            Phase = s.OnGround ? "ground" : "pilot",
            Lights = lights,
        };
    }

    /// <summary>For the map and "Who's flying" (user, 27 Dec: "Gold is good, with callsign DEP-ARR ATL").</summary>
    /// <summary>
    /// A pilot's height on the standard pressure scale LAIA's traffic flies by — their flight level as their altimeter
    /// shows it on 29.92, not the true altitude the sim also reports (user, 27 Dec: "I am still concerned im not being seen
    /// at the proper altitude" — the map said FL354 at FL350: it was his true altitude, 35,4xx ft on a cold day).
    /// </summary>
    public static double LevelFt(AircraftState s) => s.PressureAltFt != 0 ? s.PressureAltFt : s.AltitudeFt;

    public List<object> MapList() => Live().Select(p => (object)new
    {
        id = "pilot-" + (p.Id.Length > 12 ? p.Id[..12] : p.Id),
        callsign = Name(p),
        dep = p.PlanOrigin,
        arr = p.PlanDestination,
        type = p.PlanAircraft,
        lat = Math.Round(p.State.Lat, 5), lon = Math.Round(p.State.Lon, 5),
        alt = Math.Round(LevelFt(p.State)), hdg = Math.Round(p.State.HeadingTrue), gs = Math.Round(p.State.GroundSpeed),
        onGround = p.State.OnGround,
        vatsim = p.Quiet,
        minutes = (int)(DateTime.UtcNow - p.FirstSeenUtc).TotalMinutes,
    }).ToList();
}

/// <summary>
/// Two pilots wanting one gate (Release D2b, user 27 Dec: "First to actually take the spot"): whoever parks there first has
/// it. Choosing it, or flying towards it, holds nothing against another pilot; a pilot whose gate is taken by another pilot
/// parked on it gets the nearest stand that's as big and free, and a notice saying so.
/// </summary>
public static class PilotGateRule
{
    /// <summary>The stand another pilot is parked on (within its radius + 15 m), or null.</summary>
    public static AirportModel.ParkingSpot? ParkedOn(AirportModel apt, V2 p)
    {
        var best = apt.Spots.MinBy(sp => (sp.P - p).Length);
        return best is not null && (best.P - p).Length <= Math.Max(best.RadiusM + 15, 30) ? best : null;
    }

    /// <summary>Taken: the stand itself, or one drawn over it, has another pilot parked on it.</summary>
    public static bool Taken(AirportModel.ParkingSpot want, IEnumerable<AirportModel.ParkingSpot> parked) =>
        parked.Any(o => o == want || want.Overlaps.Contains(o) || o.Overlaps.Contains(want));

    /// <summary>The nearest stand to <paramref name="want"/> at least as big, of a passenger kind, and not taken.</summary>
    public static AirportModel.ParkingSpot? Instead(AirportModel apt, AirportModel.ParkingSpot want, IReadOnlyCollection<AirportModel.ParkingSpot> parked)
    {
        return apt.Spots
            .Where(s => s != want && s.RadiusM >= want.RadiusM - 0.5 && s.Type is not (1 or 2 or 11 or 12 or 13) && !Taken(s, parked))
            .OrderBy(s => (s.P - want.P).Length)
            .FirstOrDefault();
    }
}
