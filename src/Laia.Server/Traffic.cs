using Laia.Common.SimConnect;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Runs the AI traffic: picks the airport near the user that MSFS has given us the layout of, runs the
/// traffic simulation there (TrafficWorld) four times a second, and hands LAIA Sim the aircraft to draw.
/// Without a layout (or for the test buttons at an airport not read yet) a simple runway-only world is used.
/// </summary>
public sealed class TrafficEngine(RunwayDb runways, FrequencyDb freqs, AirportStore airports, FlightSource source, SettingsStore settings,
    SimBriefService simbrief, ServerState state, ScheduleStore schedules, RealTimetableService timetable, NetworkStore network, WorldAirports worldAirports, RoutesDb routesDb, NasrDb nasrDb, AdsbHistory history, MetarReader metar, WindsAloftReader winds, LiveRunways liveRunways, SimBriefService simBrief, PerfMonitor perf, ILogger<TrafficEngine> log) : BackgroundService
{
    private readonly object _gate = new();
    // ------------------------------------------------------------------ pilots' seats (Release D2b)

    private readonly Queue<(double t, double ms)> _valveTicks = new();
    private double _valveSum, _valveAt = -9999, _valveQuietSince = double.NaN;

    /// <summary>
    /// The safety valve (Release D, Q11, user 27 Dec: no hard cap on pilots): when World's updates average over 80 ms for a
    /// minute, the newest neighbouring field is put to sleep (its aircraft carry on in the whole sky) — never a pilot's own
    /// airport or destination. One a minute while it stays busy; when updates average under 40 ms for 5 minutes, one sleeping
    /// field wakes again. Each step is logged.
    /// </summary>
    private void SafetyValve(double now, double tickMs)
    {
        _valveTicks.Enqueue((now, tickMs)); _valveSum += tickMs;
        while (_valveTicks.Count > 0 && now - _valveTicks.Peek().t > 60) _valveSum -= _valveTicks.Dequeue().ms;
        if (_valveTicks.Count < 100 || now - _valveTicks.Peek().t < 55) return;
        var avg = _valveSum / _valveTicks.Count;
        var seats = Seats();
        if (avg > 80 && now - _valveAt > 60)
        {
            _valveAt = now; _valveQuietSince = double.NaN;
            var own = seats.SelectMany(x => new[] { x.World, x.Ahead }).Where(x => x is not null).ToHashSet();
            var pick = seats.SelectMany(st => st.Neighbours.Where(n => !own.Contains(n)).Select(n => (st, n)))
                .OrderByDescending(x => _nbSetUpAt.GetValueOrDefault(x.n.Apt.Icao)).FirstOrDefault();
            if (pick.n is null) { log.LogWarning("Safety valve: updates averaged {avg:0} ms over the last minute — no neighbouring field left to put to sleep (pilots' own airports always run)", avg); return; }
            pick.st.Asleep.Add(pick.n.Apt.Icao);
            On(pick.st, () => { Retire(pick.n); pick.st.Neighbours.Remove(pick.n); });
            log.LogWarning("Safety valve: updates averaged {avg:0} ms over the last minute (over 80) — neighbouring field {icao} put to sleep (newest; its aircraft carry on in the whole sky){who}", avg, pick.n.Apt.Icao, _others.Count == 0 ? "" : $" for {pick.st.Name}");
            return;
        }
        if (avg < 40 && seats.Any(x => x.Asleep.Count > 0))
        {
            if (double.IsNaN(_valveQuietSince)) _valveQuietSince = now;
            if (now - _valveQuietSince < 300) return;
            _valveQuietSince = now;
            var st = seats.First(x => x.Asleep.Count > 0);
            var icao = st.Asleep.First(); st.Asleep.Remove(icao);
            st.NeighbourAt = DateTime.MinValue;
            log.LogInformation("Safety valve: updates averaged {avg:0} ms for 5 minutes — {icao} woken again", avg, icao);
        }
        else _valveQuietSince = double.NaN;
    }

    /// <summary>Per-pilot load for the admin page (Release D2b): each seat's airports and aircraft.</summary>
    public List<object> SeatLoad()
    {
        lock (_gate)
            return Seats().Where(x => x.Id != "" || x.OwnWorlds().Any()).Select(x => (object)new
            {
                pilot = x.Name.Length > 0 ? x.Name : "(first pilot)",
                live = x.Live,
                airports = x.OwnWorlds().Select(w => w.Apt.Icao + (OwnerOf(w) == x ? "" : " (shared)")).ToList(),
                aircraft = x.OwnWorlds().Where(w => OwnerOf(w) == x).Sum(w => w.Flights.Count(f => !f.Done)),
                asleep = x.Asleep.ToList(),
            }).ToList();
    }

    /// <summary>The seat the code is working on now (the first pilot's when there's no other).</summary>
    private Seat _s => t_cur ?? Home;
    /// <summary>Set only inside the traffic lock, on the thread working on that seat (never across an await).</summary>
    [ThreadStatic] private static Seat? t_cur;
    /// <summary>The first pilot's seat — the single pilot's from before Release D: World's own SimBrief setting, the traffic
    /// switch kept over a restart, and the admin page's gates and buttons are this seat's.</summary>
    private Seat Home => _home ??= HomeSeat();
    private Seat? _home;
    /// <summary>Every other pilot's seat, by their LAIA Sim's ID.</summary>
    private readonly List<Seat> _others = new();
    private int _seatOrder;
    private Seat HomeSeat()
    {
        var on = (settings.Get("traffic_on") ?? "0") == "1";
        return new Seat { Id = "", Order = 0, Active = on, Flown = on, ActiveWhy = on ? "on (kept from before LAIA Server restarted)" : "off until you're at a gate at your SimBrief origin" };
    }
    /// <summary>The seats in order of joining (home first).</summary>
    private List<Seat> Seats() { var l = new List<Seat>(1 + _others.Count) { Home }; l.AddRange(_others); return l; }
    /// <summary>Works on one pilot's seat for a moment (inside the traffic lock).</summary>
    private T On<T>(Seat st, Func<T> f) { var was = t_cur; t_cur = st; try { return f(); } finally { t_cur = was; } }
    private void On(Seat st, Action f) { var was = t_cur; t_cur = st; try { f(); } finally { t_cur = was; } }

    /// <summary>
    /// A pilot's update (Release D2b): their seat, found by their LAIA Sim's ID. The first pilot takes the home seat (as the
    /// single pilot did); it's free again 5 minutes after its pilot was last seen with their airports asleep. Everyone else
    /// gets a seat of their own, their own SimBrief plan (from their LAIA Sim's username) and the full experience.
    /// </summary>
    public bool PilotState(string id, AircraftState st, FlightPlan? ownPlan, string name)
    {
        lock (_gate)
        {
            var seat = Seats().FirstOrDefault(x => x.Id == id);
            if (seat is null)
            {
                var h = Home;
                if (h.Id == "" || !h.Live && DateTime.UtcNow - h.SimAt > TimeSpan.FromMinutes(5) && !h.OwnWorlds().Any())
                {
                    if (h.Id != "" && h.Id != id) { h.UserDepGate = h.UserArrGate = null; h.UserGatesPlan = ""; h.GateSuggest = null; h.SettleLat = null; h.SettleDone.Clear(); }
                    h.Id = id; seat = h;
                }
                else
                {
                    _others.RemoveAll(x => !x.Live && DateTime.UtcNow - x.SimAt > TimeSpan.FromMinutes(10) && !x.OwnWorlds().Any());
                    seat = new Seat { Id = id, Order = ++_seatOrder, ServerPlan = false, JoinedAirborne = !st.OnGround };
                    _others.Add(seat);
                    log.LogInformation("Pilot {name}: a seat of their own (pilot {n} flying) — their own airports, landing and departure order and notices", name, 1 + _others.Count);
                }
            }
            seat.Name = name;
            seat.Sim = st; seat.SimAt = DateTime.UtcNow;
            if (seat != Home) seat.Plan = ownPlan;
            return seat == Home;
        }
    }

    /// <summary>A pilot who went quiet (VATSIM mode, or asked to refile): their seat is left to sleep like a closed sim.</summary>
    public void PilotQuiet(string id) { lock (_gate) if (Seats().FirstOrDefault(x => x.Id == id) is { } st) st.SimAt = DateTime.MinValue; }

    private Seat? SeatOf(string? id) => id is null ? Home : Seats().FirstOrDefault(x => x.Id == id);

    /// <summary>
    /// Release D2b (more than one pilot, user 26–27 Dec: each pilot gets what a single pilot got): everything that was
    /// "the pilot's" — their aircraft, their plan, their airports (field, destination, neighbours), the traffic switch,
    /// gates, pause, the en-route traffic near them, the positions sent to their sim — is one seat per pilot. The code
    /// works on the current seat (<see cref="_s"/>); the main loop takes each live pilot's seat in turn.
    /// </summary>
    private sealed class Seat
    {
        public string Id = "";
        public string Name = "";
        public string? OffPlan;
        public bool JoinedAirborne;
        public (string text, DateTime until)? GateNotice;
        public (DateTime at, string? dep, string? arr)? GatesNow;
        /// <summary>Neighbouring fields put to sleep by the safety valve (World too busy), woken again when it's quiet.</summary>
        public readonly HashSet<string> Asleep = new(StringComparer.OrdinalIgnoreCase);
        public int Order;
        public AircraftState? Sim;
        public DateTime SimAt = DateTime.MinValue;
        public FlightPlan? Plan;
        public bool ServerPlan = true;
        public double LastWorldCheck = -10;
        public bool Live => Sim is { Connected: true } && DateTime.UtcNow - SimAt < TimeSpan.FromSeconds(30);
        public IEnumerable<TrafficWorld> OwnWorlds()
        {
            if (World is not null) yield return World;
            if (Ahead is not null) yield return Ahead;
            foreach (var n in Neighbours) yield return n;
        }
        public readonly List<TrafficWorld> Neighbours = new();
        public List<string> NeighbourWant = new();
        public string NeighbourKeptSaid = "";
        public TrafficWorld? NeighbourFor;
        public string NeighbourWhy = "";
        public string NeighbourHow = "";
        public DateTime NeighbourAt = DateTime.MinValue;
        public TrafficWorld? World;
        public bool Active;
        public string ActiveWhy = "off until you're at a gate at your SimBrief origin";
        public bool Flown;
        public double GateSince = double.NaN;
        public string? GateAt;
        public double OriginSince = double.NaN;
        public string? UserDepGate, UserArrGate;
        public string UserGatesPlan = "";
        public (DateTime at, string? dep, string? arr, string depWhy, string arrWhy)? GateSuggest;
        public Prep? Prep;
        public TrafficWorld? Ahead;
        public Prep? AheadPrep;
        public List<string> AheadNeighbourWant = new();
        public volatile List<TrafficAircraft>? Snap;
        public DateTime SnapAt;
        public readonly Dictionary<string, (long t, double lat, double lon, double alt, double vs, double gs)> SmLast = new();
        public readonly Dictionary<string, int> SmBad = new();
        public int SmChecked;
        public double SmAt = Environment.TickCount64 / 1000.0;
        public HashSet<string> DrawnLast = new();
        public List<Laia.Server.TrafficCore.NetLeg> Enroute = new();
        public double EnrouteAt = -99;
        public readonly Dictionary<string, string> Alias = new();
        public readonly Dictionary<string, string> NetDrawnRegs = new(StringComparer.OrdinalIgnoreCase);
        public double TrueMinusPressure;
        public double AltLogAt = double.NegativeInfinity;
        public double ParkedSince = double.NaN;
        public readonly EnRouteSeparation Sep = new();
        public bool QuietSky;
        public int AroundUser;
        public HashSet<string> Thinned = new();
        public DateTime? ClearSpaceAt;
        public double DrawBudget = 1;
        public DateTime DrawBudgetAt = DateTime.UtcNow;
        public PauseState Pause = PauseState.None;
        public (double lat, double lon)? StillAnchor;
        public DateTime StillSince = DateTime.UtcNow, PauseStepAt = DateTime.UtcNow;
        public long ResumeHandledMs;
        public DateTime? PauseArmedAt;
        public double PilotSeenAt = double.NegativeInfinity;
        public double? SettleLat; public double SettleLon, SettleSince; public bool SettleLogged;
        public readonly HashSet<string> SettleDone = new();
        public string? HereIcao;
    }

    private readonly LogRepeatGuard _repeat = new();
    /// <summary>The flight source, one caller at a time: the airports now step side by side on their own cores.</summary>
    private readonly SyncFlightSource _syncSource = new(source);
    /// <summary>Who's flying at each airport, taken before the airports step side by side (a callsign in use elsewhere).</summary>
    private Dictionary<TrafficWorld, HashSet<string>> _callsigns = new();
    /// <summary>The airports' log lines, the same line again within 5 minutes left out.</summary>
    private void WorldLog(string s) { if (_repeat.Pass(s) is { } line) log.LogInformation("{msg}", line); }
    private List<TrafficWorld> _neighbours => _s.Neighbours;
    private List<string> _neighbourWant { get => _s.NeighbourWant; set => _s.NeighbourWant = value; }
    private string _neighbourKeptSaid { get => _s.NeighbourKeptSaid; set => _s.NeighbourKeptSaid = value; }
    private TrafficWorld? _neighbourFor { get => _s.NeighbourFor; set => _s.NeighbourFor = value; }
    private string _neighbourWhy { get => _s.NeighbourWhy; set => _s.NeighbourWhy = value; }
    private string _neighbourHow { get => _s.NeighbourHow; set => _s.NeighbourHow = value; }
    private DateTime _neighbourAt { get => _s.NeighbourAt; set => _s.NeighbourAt = value; }
    private readonly Dictionary<string, DateTime> _nbSetUpAt = new(StringComparer.OrdinalIgnoreCase);
    private AtisReader? _atisReader;
    private AtisReader Atis => _atisReader ??= new AtisReader(log);
    private AaupReader? _aaupReader;
    private AaupReader Aaup => _aaupReader ??= new AaupReader(log);
    private TrafficWorld? _world { get => _s.World; set => _s.World = value; }   // the airport near the pilot (with layout)
    private TrafficWorld? _testWorld;   // runway-only world for test buttons at airports without layout
    private readonly List<TrafficWorld> _retiring = new();
    private long _stampMs;
    private readonly System.Diagnostics.Stopwatch _started = System.Diagnostics.Stopwatch.StartNew();

    public string Motion => "laia";
    public void SetMotion(string mode) { }

    /// <summary>
    /// The traffic level in force: the chosen level while traffic is on, Off while it's off (user, 9 Dec: "traffic off
    /// by default until the user spawns at their gate of their departure field of their SimBrief plan. Then when they
    /// get to their gate at the arrival field for 5 minutes it turns back off automatically").
    /// </summary>
    public TrafficLevel Level => _active ? ChosenLevel : TrafficLevel.Off;

    /// <summary>The level picked on the control page (how busy), kept while traffic is off. A saved "off" from older
    /// versions reads as medium: on and off are now their own switch.</summary>
    private TrafficLevel ChosenLevel => ChosenName switch { "light" => TrafficLevel.Light, "busy" => TrafficLevel.Busy, "real" => TrafficLevel.RealWorld, "peak" => TrafficLevel.Peak, _ => TrafficLevel.Medium };
    private string ChosenName => (settings.Get("traffic_level") ?? "medium") is "normal" or "off" ? "medium" : settings.Get("traffic_level") ?? "medium";

    /// <summary>The level's name for the control page: "off" while traffic is off.</summary>
    private string LevelName => _active ? ChosenName : "off";

    /// <summary>The new air core: on unless turned off on the admin page (user, 30 Dec: "make new core the default").</summary>
    public bool AirCoreOn => settings.Get("air_core") != "off";
    public string SetAirCore(bool on)
    {
        settings.Update(System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["air_core"] = on ? "on" : "off" }));
        log.LogInformation("New air core switched {s}", on ? "on" : "off");
        var have = BandStore.Files().Select(f => f.icao).OrderBy(x => x).ToList();
        return !on ? "New air core off: the current rules fly everything again."
            : have.Count == 0 ? "New air core on, but this server has no real-traffic bands yet, so the current rules still fly everything."
            : $"New air core on at your own airports, where there are real-traffic bands: {string.Join(", ", have)}.";
    }
    public void SetLevel(string level)
    {
        if (level == "normal") level = "medium";
        if (level is not ("off" or "light" or "medium" or "busy" or "real" or "peak")) return;
        lock (_gate)
        {
            if (level == "off")
            {
                // Off by hand: stays off for this flight plan (it isn't turned straight back on at the gate).
                SetActive(false, "turned off on the control page", PlanKey(PlanNow));
                Shutdown("turned off on the control page");
                return;
            }
            settings.Update(System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["traffic_level"] = level }));
            if (ChosenName != level) { log.LogWarning("Traffic level {level} wasn't saved (still {now})", level, ChosenName); return; }
            if (!_active) { SetActive(true, "turned on on the control page", null); _flown = false; _gateSince = double.NaN; }
            foreach (var w in Worlds()) w.Level = Level;   // the destination ahead and the neighbouring fields too
        }
        log.LogInformation("Traffic level: {level}", level);
    }

    // ------------------------------------------------------------------ traffic on and off by itself

    private bool _active { get => _s.Active; set => _s.Active = value; }
    private string _activeWhy { get => _s.ActiveWhy; set => _s.ActiveWhy = value; }
    private bool _flown { get => _s.Flown; set => _s.Flown = value; }
    private double _gateSince { get => _s.GateSince; set => _s.GateSince = value; }
    private string? _gateAt { get => _s.GateAt; set => _s.GateAt = value; }
    private double _originSince { get => _s.OriginSince; set => _s.OriginSince = value; }

    /// <summary>A flight plan's identity: callsign, origin, destination and route (a new plan is a new flight).</summary>
    private static string? PlanKey(FlightPlan? p) => p is null ? null : $"{p.Callsign}|{p.Origin}|{p.Destination}|{p.Route}".ToUpperInvariant();

    private void SetActive(bool on, string why, string? stopKey)
    {
        var changed = _active != on;
        _active = on;
        _activeWhy = (on ? "on: " : "off: ") + why;
        if (_s == Home)
        {
            var save = new Dictionary<string, string> { ["traffic_on"] = on ? "1" : "0" };
            if (stopKey is not null) save["traffic_off_plan"] = stopKey;
            settings.Update(System.Text.Json.JsonSerializer.SerializeToElement(save));
        }
        else if (stopKey is not null) _s.OffPlan = stopKey;
        if (changed) log.LogInformation("Traffic {state}{who}: {why}", on ? "ON" : "OFF", Who, why);
    }

    /// <summary>
    /// Turns traffic on at a parking spot of the SimBrief origin, and off after 5 minutes parked at a gate after a
    /// flight (the arrival field, or wherever the user diverted or returned to). Starting elsewhere, or with no
    /// SimBrief plan, traffic stays off until it's turned on on the control page. Turned off by hand, it stays off
    /// for that flight plan.
    /// </summary>
    private void UpdateActive(AircraftState sim)
    {
        var now = Environment.TickCount64 / 1000.0;
        var plan = PlanNow;
        var key = PlanKey(plan);
        // A pilot joining in flight (their LAIA Sim reconnecting after World restarted, say): traffic on for their flight, as
        // the first pilot's switch is kept over a restart.
        if (!_active && _s.JoinedAirborne && plan is { Origin.Length: > 0, Destination.Length: > 0 } && !sim.OnGround)
        {
            _s.JoinedAirborne = false;
            SetActive(true, $"you joined LAIA World in flight ({plan.Callsign} {plan.Origin}-{plan.Destination})", null);
            _flown = true;
            return;
        }
        if (sim.OnGround) _s.JoinedAirborne = false;
        if (!_active)
        {
            if (plan is null || plan.Origin.Length == 0 || !sim.OnGround || sim.GroundSpeed > 3) { _originSince = double.NaN; return; }
            if (key is not null && key == (_s == Home ? settings.Get("traffic_off_plan") : _s.OffPlan)) return;   // turned off (by hand or at the arrival gate) for this plan
            var spot = ParkingAt(sim, plan.Origin, out var known);
            // Without the airport's layout yet (LAIA Sim sends it once MSFS has loaded the airport), 60 s stopped on the
            // ground within 2 nm of the origin counts as at the gate.
            var near = !known && airports.Nearest(sim.Lat, sim.Lon, 2) is { } here && here.model.Icao.Equals(plan.Origin, StringComparison.OrdinalIgnoreCase)
                       || !known && worldAirports.Find(plan.Origin) is { } op && Geo2.DistanceNm(sim.Lat, sim.Lon, op.lat, op.lon) < 2;
            if (spot is null && !near) { _originSince = double.NaN; return; }
            if (spot is null) { if (double.IsNaN(_originSince)) _originSince = now; if (now - _originSince < 60) return; }
            SetActive(true, $"you're at {spot ?? "a stand"} at {plan.Origin}, your SimBrief origin ({plan.Callsign} to {plan.Destination})", null);
            _flown = false; _gateSince = double.NaN; _originSince = double.NaN;
            return;
        }
        // On: off again after 5 minutes parked after a flight.
        if (!sim.OnGround && sim.AglFt > 500) _flown = true;
        if (!_flown || !sim.OnGround || sim.GroundSpeed > 1) { _gateSince = double.NaN; return; }
        var at = airports.Nearest(sim.Lat, sim.Lon, 3) is { } a ? a.model.Icao : null;
        var gate = at is null ? null : ParkingAt(sim, at, out _);
        if (gate is null) { _gateSince = double.NaN; return; }
        if (double.IsNaN(_gateSince) || _gateAt != at + gate) { _gateSince = now; _gateAt = at + gate; return; }
        if (now - _gateSince < 300) return;
        SetActive(false, $"5 minutes at {gate} at {at} after your flight — back on at a gate of your next SimBrief origin", key);
        Shutdown("parked at the arrival gate");
    }

    /// <summary>The parking spot the user is at (its label), or null; known says whether the airport's layout is in.</summary>
    // ------------------------------------------------------------------ the user's gates (control page)

    private string? _userDepGate { get => _s.UserDepGate; set => _s.UserDepGate = value; }
    private string? _userArrGate { get => _s.UserArrGate; set => _s.UserArrGate = value; }
    private string _userGatesPlan { get => _s.UserGatesPlan; set => _s.UserGatesPlan = value; }
    private (DateTime at, string? dep, string? arr, string depWhy, string arrWhy)? _gateSuggest { get => _s.GateSuggest; set => _s.GateSuggest = value; }

    /// <summary>LAIA's suggestion for a gate: where the user is parked (origin), else the real gate of this flight today
    /// (AirLabs / SimRouteGen), else the stands its airline really uses (real data), else none.</summary>
    private (string? label, string why) SuggestGate(string icao, string callsign, bool departing, AircraftState? sim)
    {
        var model = airports.Model(icao);
        if (model is not { HasGround: true }) return (null, "the airport's layout isn't on this server yet");
        if (departing && sim is { OnGround: true } && ParkingAt(sim, icao, out _) is { } here) return (here, "where you're parked");
        if (source.Gates(icao) is { } rg)
        {
            var plan = new GatePlan(model, rg);
            if (callsign.Length > 0 && plan.ByFlight.TryGetValue(callsign, out var exact) && exact.Count > 0) return (exact[0].Label, "your flight's real gate today");
            var airline = callsign.Length >= 3 ? callsign[..3] : "";
            if (plan.ByAirline.TryGetValue(airline, out var mine) && mine.Count > 0)
                return (mine.OrderBy(x => x.Label).First().Label, $"a gate {airline} really uses");
        }
        return (null, "no real gate data for this flight");
    }

    /// <summary>
    /// Release D: a pilot's gate lists for their own plan, for LAIA Sim's Flight plan page (user, 27 Dec: gates move into
    /// LAIA Sim, each pilot's own).
    /// </summary>
    public object GatesFor(string origin, string destination, string callsign)
    {
        if (origin.Length == 0 || destination.Length == 0) return new { ok = false, message = "Load a SimBrief plan first." };
        static List<string> Stands(AirportModel? m) => m is null ? new() : m.Spots.Where(x => x.RadiusM >= 14 && x.Type is not (1 or 2 or 11 or 12 or 13)).Select(x => x.Label).Distinct().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var (dep, depWhy) = SuggestGate(origin, callsign, true, null);
        var (arr, arrWhy) = SuggestGate(destination, callsign, false, null);
        return new
        {
            ok = true, origin, destination, callsign,
            gatesFor = $"{callsign}|{origin}|{destination}",
            dep = new { suggested = dep, why = depWhy, options = Stands(airports.Model(origin)) },
            arr = new { suggested = arr, why = arrWhy, options = Stands(airports.Model(destination)) },
        };
    }

    /// <summary>The flying pilot's gate choices from their LAIA Sim (Release D): taken as the user's gates when they change.</summary>
    public void PilotGates(string? pilot, string gatesFor, string dep, string arr)
    {
        // Picked on the map: that's the choice (user, 1 Jan: gates move to the users' map; an older LAIA Sim still sends its own).
        if (pilot is not null && _mapGates.TryGetValue(pilot, out var mg) && mg.Plan == gatesFor) return;
        lock (_gate) if (SeatOf(pilot) is { } seat) On(seat, () => PilotGatesCore(gatesFor, dep, arr));
    }

    /// <summary>A pilot's gates picked on the users' map, for one flight plan; kept over a restart.</summary>
    public sealed record MapGates(string Plan, string Dep, string Arr);
    private static string MapGatesFile => Path.Combine(Paths.DataDir, "map-gates.json");
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, MapGates> _mapGates = LoadMapGates();
    private static System.Collections.Concurrent.ConcurrentDictionary<string, MapGates> LoadMapGates()
    {
        try { if (File.Exists(MapGatesFile)) return new(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, MapGates>>(File.ReadAllText(MapGatesFile)) ?? new()); } catch { }
        return new();
    }

    /// <summary>Kept in step with every update from that pilot's LAIA Sim (their seat or LAIA World may have been restarted since).</summary>
    public void KeepMapGates(string pilot)
    {
        if (!_mapGates.TryGetValue(pilot, out var mg)) return;
        lock (_gate) if (SeatOf(pilot) is { } seat) On(seat, () => PilotGatesCore(mg.Plan, mg.Dep, mg.Arr));
    }

    /// <summary>The map's gate boxes for one pilot: their plan's two airports, the stands and where they are, LAIA's suggestion, their choice.</summary>
    public object? PilotUserGates(string pilot)
    {
        lock (_gate) { object? r = null; if (SeatOf(pilot) is { } seat) On(seat, () => r = UserGates()); return r; }
    }

    /// <summary>A gate picked on the map (empty: LAIA's suggestion). Only a stand there is at that airport, and only for the plan it was shown for.</summary>
    public bool SetMapGates(string pilot, string plan, string dep, string arr)
    {
        lock (_gate)
        {
            if (SeatOf(pilot) is not { } seat) return false;
            var ok = false;
            On(seat, () =>
            {
                if (PlanNow is not { Origin.Length: > 0, Destination.Length: > 0 } p || plan != $"{p.Callsign}|{p.Origin}|{p.Destination}") return;
                bool Is(string icao, string g) => g.Length == 0 || airports.Model(icao)?.Spots.Any(x => x.Label == g) == true;
                if (!Is(p.Origin, dep) || !Is(p.Destination, arr)) return;
                _mapGates[pilot] = new(plan, dep, arr);
                PilotGatesCore(plan, dep, arr);
                ok = true;
            });
            if (ok) try { File.WriteAllText(MapGatesFile, System.Text.Json.JsonSerializer.Serialize(_mapGates.ToDictionary(x => x.Key, x => x.Value))); } catch (Exception ex) { log.LogInformation("Gates picked on the map not kept for a restart: {m}", ex.Message); }
            return ok;
        }
    }
    private void PilotGatesCore(string gatesFor, string dep, string arr)
    {
        var plan = PlanNow;
        if (plan is null || gatesFor != $"{plan.Callsign}|{plan.Origin}|{plan.Destination}") return;
        var d = dep.Length == 0 ? null : dep; var a = arr.Length == 0 ? null : arr;
        if (d == _userDepGate && a == _userArrGate && _userGatesPlan == gatesFor) return;
        _userGatesPlan = gatesFor;
        SetUserGates(d, a);
    }

    /// <summary>The control page's gate boxes: the plan's two airports, their stands, LAIA's suggestion and the choice.</summary>
    public object UserGates()
    {
        var plan = PlanNow;
        if (plan is not { Origin.Length: > 0, Destination.Length: > 0 }) return new { ok = false, message = "Load a SimBrief plan first." };
        var key = $"{plan.Callsign}|{plan.Origin}|{plan.Destination}";
        if (key != _userGatesPlan) { _userGatesPlan = key; _userDepGate = null; _userArrGate = null; _gateSuggest = null; }
        var (dep, depWhy) = SuggestGate(plan.Origin, plan.Callsign ?? "", true, _s.Sim);
        var (arr, arrWhy) = SuggestGate(plan.Destination, plan.Callsign ?? "", false, null);
        static List<string> Stands(AirportModel? m) => m is null ? new() : m.Spots.Where(x => x.RadiusM >= 14 && x.Type is not (1 or 2 or 11 or 12 or 13)).Select(x => x.Label).Distinct().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        static List<object> Places(AirportModel? m) => m is null ? new() : m.Spots.Where(x => x.RadiusM >= 14 && x.Type is not (1 or 2 or 11 or 12 or 13)).DistinctBy(x => x.Label)
            .Select(x => { var (la, lo) = m.Map.ToLatLon(x.P); return (object)new { g = x.Label, lat = Math.Round(la, 6), lon = Math.Round(lo, 6) }; }).ToList();
        return new
        {
            ok = true, plan = key,
            origin = plan.Origin, destination = plan.Destination, callsign = plan.Callsign,
            dep = new { chosen = _userDepGate ?? dep, suggested = dep, why = depWhy, mine = _userDepGate is not null, options = Stands(airports.Model(plan.Origin)), places = Places(airports.Model(plan.Origin)) },
            arr = new { chosen = _userArrGate ?? arr, suggested = arr, why = arrWhy, mine = _userArrGate is not null, options = Stands(airports.Model(plan.Destination)), places = Places(airports.Model(plan.Destination)) },
        };
    }

    public void SetUserGates(string? dep, string? arr)
    {
        lock (_gate)
        {
            _userDepGate = string.IsNullOrWhiteSpace(dep) ? null : dep.Trim();
            _userArrGate = string.IsNullOrWhiteSpace(arr) ? null : arr.Trim();
            _gateSuggest = null;
            log.LogInformation("Your gates{who}: departure {d}, arrival {a}", Who, _userDepGate ?? "(LAIA's suggestion)", _userArrGate ?? "(LAIA's suggestion)");
        }
    }

    /// <summary>The gates in effect (the user's choice, else the suggestion — worked out at most every 30 s).</summary>
    private (string? dep, string? arr) EffectiveUserGates(AircraftState sim)
    {
        if (_s.GatesNow is { } gn && DateTime.UtcNow - gn.at < TimeSpan.FromSeconds(2)) return (gn.dep, gn.arr);
        var r = EffectiveUserGatesCore(sim);
        _s.GatesNow = (DateTime.UtcNow, r.dep, r.arr);
        return r;
    }
    private (string? dep, string? arr) EffectiveUserGatesCore(AircraftState sim)
    {
        var plan = PlanNow;
        if (plan is not { Origin.Length: > 0, Destination.Length: > 0 }) return (null, null);
        if (_gateSuggest is not { } g || DateTime.UtcNow - g.at > TimeSpan.FromSeconds(30))
        {
            var (d, dw) = SuggestGate(plan.Origin, plan.Callsign ?? "", true, sim);
            var (a, aw) = SuggestGate(plan.Destination, plan.Callsign ?? "", false, null);
            _gateSuggest = g = (DateTime.UtcNow, d, a, dw, aw);
        }
        var arr = _userArrGate ?? g.arr;
        // First to park gets it (Release D2b): another pilot already parked on this pilot's arrival gate.
        if (arr is { Length: > 0 } && airports.Model(plan.Destination) is { HasGround: true } am && am.Spots.FirstOrDefault(x => string.Equals(x.Label, arr, StringComparison.OrdinalIgnoreCase)) is { } want)
        {
            var parked = PilotsBut(_s).Where(p => p.onGround && p.gs < 2)
                .Select(p => PilotGateRule.ParkedOn(am, am.Map.ToXY(p.lat, p.lon))).Where(x => x is not null).Select(x => x!).ToList();
            if (PilotGateRule.Taken(want, parked))
            {
                var alt = PilotGateRule.Instead(am, want, parked);
                var text = alt is null ? $"Another pilot is parked at {want.Label} — no other free stand that size; LAIA's choice is off for now."
                    : $"Another pilot is parked at {want.Label} — your gate is {alt.Label} instead.";
                if (_s.GateNotice?.text != text)
                {
                    _s.GateNotice = (text, DateTime.UtcNow.AddMinutes(10));
                    log.LogInformation("Gate{who}: {text}", Who, text);
                }
                arr = alt?.Label;
            }
        }
        return (_userDepGate ?? g.dep, arr);
    }

    private string? ParkingAt(AircraftState sim, string icao, out bool known)
    {
        var model = airports.Model(icao);
        known = model is { HasGround: true };
        if (!known) return null;
        var p = model!.Map.ToXY(sim.Lat, sim.Lon);
        var best = model.Spots.MinBy(sp => (sp.P - p).Length);
        return best is not null && (best.P - p).Length <= Math.Max(best.RadiusM + 15, 30) ? best.Label : null;
    }

    /// <summary>Every airport, neighbour, destination-ahead and leftover copy stopped at once: traffic is off.</summary>
    private void Shutdown(string why)
    {
        // The control page's test buttons work with traffic off too (a test departure or arrival is asked for by hand).
        var n = 0;
        // The busiest airport that was running is kept (not flown) for the weekly speed test, which runs with nobody flying
        // (Release D: "how can we schedule a performance check?").
        if (Worlds().Where(x => x != _testWorld && x.Learned is not null && x.Schedule is { Legs.Count: > 0 }).OrderByDescending(x => x.Schedule!.Legs.Count).FirstOrDefault() is { } busiest
            && (_speedSource is null || busiest.Schedule!.Legs.Count >= (_speedSource.Schedule?.Legs.Count ?? 0) || DateTime.UtcNow - _speedSourceAt > TimeSpan.FromDays(3)))
        { _speedSource = busiest; _speedSourceAt = DateTime.UtcNow; }
        // Only this pilot's airports (Release D2b): one another pilot also uses carries on for them.
        var lastSeat = Seats().All(st => st == _s || !st.OwnWorlds().Any());
        foreach (var w in _s.OwnWorlds().Concat(lastSeat ? _retiring : Enumerable.Empty<TrafficWorld>()).Where(x => x != _testWorld && !UsedElsewhere(x)).ToList())
        { foreach (var f in w.Flights) { if (!f.Done) n++; f.Done = true; } w.Automatic = false; }
        _world = null; _prep = null; _ahead = null; _aheadPrep = null;
        _neighbours.Clear(); _neighbourFor = null;
        if (lastSeat) _retiring.Clear();
        if (n > 0) log.LogInformation("Traffic stopped{who} ({why}): {n} aircraft removed", Who, why, n);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _testWorld = null;
            _retiring.Clear();
            if (_world is not null) foreach (var f in _world.Flights) f.Done = true;
            _world = null; // restarts (and refills) on the next tick
        }
    }

    // ------------------------------------------------------------------ preparation (quality over speed)

    /// <summary>
    /// Before any traffic at an airport, everything is gathered and worked out first (user, 12 Nov: "quality over
    /// speed"): the layout, the installed models, the real schedule, the live ATIS and METAR, the FAA AAUP rules and
    /// SID charts, the real-traffic learning (adsb.lol), then the runways in use (settled once, from all of that), the
    /// taxi flow for them and the pushback plans. Each item waits only so long; what doesn't come is noted and skipped.
    /// Traffic (here and at the neighbouring fields) starts only when it's all done (user, 13 Nov: "then and only then";
    /// there's no "start now"). Picking a level while it's preparing shows a box on the control page with each item.
    /// </summary>
    private sealed class Prep(string icao)
    {
        public readonly string Icao = icao;
        public readonly DateTime Started = DateTime.UtcNow;
        public Task? Survey;
        public Task<(string summary, List<string> lines)>? RouteCheck;
        public bool Ready, Forced, RunwaysSettled, RouteLogged;
        public DateTime? SettledAt;
        public readonly List<(string item, bool done, string note)> Items = new();
        public double Secs => (DateTime.UtcNow - Started).TotalSeconds;
    }
    private Prep? _prep { get => _s.Prep; set => _s.Prep = value; }
    private TrafficWorld? _ahead { get => _s.Ahead; set => _s.Ahead = value; }   // the flight plan's destination, prepared and run before the pilot gets there
    private Prep? _aheadPrep { get => _s.AheadPrep; set => _s.AheadPrep = value; }
    private List<string> _aheadNeighbourWant { get => _s.AheadNeighbourWant; set => _s.AheadNeighbourWant = value; }

    /// <summary>
    /// Towers with runway safety logic: the 35 ASDE-X airports and the civil ASSC airports (FAA surface surveillance) —
    /// where line up and wait is allowed with an aircraft cleared to land (7110.65 3-9-4 c).
    /// </summary>
    private static readonly HashSet<string> SafetyLogicAirports = new(StringComparer.OrdinalIgnoreCase)
    {
        "KATL", "KBDL", "KBOS", "KBWI", "KCLT", "KDCA", "KDEN", "KDFW", "KDTW", "KEWR", "KFLL", "PHNL", "KHOU", "KIAD", "KIAH",
        "KJFK", "KLAS", "KLAX", "KLGA", "KMCO", "KMDW", "KMEM", "KMIA", "KMKE", "KMSP", "KORD", "KPHL", "KPHX", "KPVD", "KSAN",
        "KSDF", "KSEA", "KSLC", "KSNA", "KSTL",
        "KSFO", "KCLE", "KPDX", "KMCI", "KCVG", "KMSY", "KPIT", "PANC",
    };

    /// <summary>Each STAR's fix names (for reading its chart).</summary>
    private static Dictionary<string, HashSet<string>> StarFixes(AirportModel apt) =>
        apt.Data.Arrivals.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.SelectMany(a => a.Legs
            .Concat(a.RunwayTransitions.SelectMany(t => t.Legs)).Concat(a.EnrouteTransitions.SelectMany(t => t.Legs)))
            .Where(l => l.Fix.Length > 0).Select(l => l.Fix.ToUpperInvariant()).ToHashSet(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a field has airline passenger service: 14 or more passenger airline flights a week in its real
    /// schedule (not cargo); null until its schedule is known.</summary>
    private bool? PassengerService(string icao) =>
        (timetable.For(icao) ?? schedules.Get(icao)) is { } sd ? sd.Legs.Count(l => !TrafficWorld.IsCargo(l.Airline)) >= 14 : null;


    private void UpdatePrep(TrafficWorld w, Prep? p, IReadOnlyList<TrafficWorld> neighbours)
    {
        if (p is null || p.Ready || p.Icao != w.Apt.Icao) return;
        var icao = w.Apt.Icao;
        var us = icao.Length == 4 && icao[0] == 'K';
        var t = p.Secs;
        p.Items.Clear();
        void Item(string name, bool done, string note) => p.Items.Add((name, done, note));
        Item("Airport layout", true, $"{w.Apt.Spots.Count} parking spots, {w.Apt.Data.Departures.Count} SIDs, {w.Apt.Data.Arrivals.Count} STARs");
        Item("Real schedule", w.Schedule is not null || t > 90, w.Schedule is { } sd ? $"{sd.Legs.Count} flights a week ({sd.Source})" : t > 90 ? "none found, made-up flights" : "reading the AIG schedule…");
        var atisDone = Atis.Known(icao) || t > 45;
        Item("Live ATIS", atisDone, !us ? "none (not a US airport)" : Atis.Known(icao) ? (w.Atis.CodeArr is { } c ? $"info {c}" : "this airport publishes none") : atisDone ? "didn't answer" : "asking…");
        var metarDone = metar.Known(icao) || t > 45;
        Item("METAR wind", metarDone, metar.Wind(icao) is { } mw ? $"{(mw.dir is { } d ? $"{d:000}°" : "variable")} at {mw.kt:0} kt" : metarDone ? "not available, the sim's wind" : "asking…");
        var aaupDone = !us || Aaup.Get(icao) is not null || t > 180;
        Item("FAA runway rules (AAUP)", aaupDone, !us ? "none (not a US airport)" : w.Rules is { Charts.Length: > 0 } ru ? ru.Describe() : aaupDone ? "none published" : "downloading the charts…");
        var expDone = !us || w.StarExpects is not null || t > 180;
        Item("STAR \"expect\" restrictions (charts)", expDone, !us ? "none (not a US airport)" : w.StarExpects is { } se ? (se.Count == 0 ? "none on the charts" : $"{se.Sum(kv => kv.Value.Count)} on {se.Count} STARs") : expDone ? "charts not read" : "reading the arrival charts…");
        var topsDone = !us || w.SidTops is not null || t > 180;
        Item("SID top altitudes (charts)", topsDone, !us ? "from the STARs (not a US airport)" : w.SidTops is { Count: > 0 } st ? $"{st.Count} SIDs" : topsDone ? "none on the charts, from the STARs" : "reading the departure charts…");
        var pax = PassengerService(icao);
        var learnDone = pax == false || (pax is null && t > 90) || history.Current(icao) || history.Gave(icao) || t > 900
                        || (!history.Learning(icao) && t > 60 && history.Profile(icao) is null && !history.Status.StartsWith("learning"));
        Item("Real traffic (adsb.lol, passenger jets)", learnDone, pax == false ? "no airline passenger service, not needed" : history.Current(icao) ? $"learned from {history.Profile(icao)!.Day}"
            : learnDone ? "not available" : history.Learning(icao) ? history.Status : "starting…");
        // The new air core's real-traffic bands, pulled from the Learning PC as the pilot signs in (user, 30 Dec): no traffic before
        // they're here and read, or it's known there are none.
        if (AirCoreOn && !ServerRole.IsFull)
        {
            var pull = LearningService.BandPull(icao);
            var there = BandStore.FileOf(icao) is not null;
            var bandsDone = pull is { pending: false } ? !there || w.UseAirCore || t > 600 : t > (pull is null ? 60 : 600);
            Item("Real tracks for the new air core", bandsDone, pull is { } pn ? pn.note + (pn.pending || !there ? "" : w.UseAirCore ? "" : bandsDone ? " (didn't read)" : " — reading it…") : bandsDone ? there ? "the copy here" : "not asked for" : "asking…");
        }
        // The neighbouring fields' runway use, learned in the same download.
        var nbs = neighbours.Select(n => n.Apt.Icao).ToList();
        var nbDone = nbs.All(n => history.Current(n) || history.Gave(n)) || t > 900;
        Item("Neighbouring fields (adsb.lol)", nbDone, nbs.Count == 0 ? (w == _ahead ? "when you get there" : "none with airline service") : string.Join(", ", nbs.Select(n => n + (history.Current(n) ? " ✓" : history.Gave(n) ? " (not available)" : " …"))));
        // The runways: once everything they're decided from is in, settled once.
        // No ATIS here: the runways real traffic is using right now (adsb.lol live positions) rank above the wind — wait
        // for them too (until some are seen, or two looks have come back).
        var noAtis = atisDone && w.AtisLanding.Count == 0;
        var lr = noAtis ? liveRunways.Get(w.Apt) : (new List<string>(), new List<string>());
        var liveDone = !noAtis || lr.Item1.Count > 0 || liveRunways.Polls(icao) >= 2 || t > 300;
        Item("Live runway use (adsb.lol)", liveDone, !noAtis ? "not needed (the ATIS says)" : lr.Item1.Count > 0 ? $"landing {string.Join("/", lr.Item1)}{(lr.Item2.Count > 0 ? $", departing {string.Join("/", lr.Item2)}" : "")}"
            : liveDone ? "none seen, from the wind and what was learned" : $"watching live traffic ({liveRunways.Polls(icao)} looks)…");
        if (noAtis) { w.LiveLanding = lr.Item1; w.LiveDeparting = lr.Item2; }
        var inputs = atisDone && metarDone && aaupDone && learnDone && liveDone;
        if (inputs && !p.RunwaysSettled) { w.HoldRunways = false; w.SelectRunways(true); p.RunwaysSettled = true; p.SettledAt = DateTime.UtcNow; }
        Item("Runways in use", p.RunwaysSettled, p.RunwaysSettled ? $"landing {string.Join("/", w.ArrRwys.Select(e => e.Ident))}, departing {string.Join("/", w.DepRwys.Select(e => e.Ident))}" : "waiting for the ATIS, wind and rules…");
        var flowDone = p.RunwaysSettled && (w.FlowReady || (DateTime.UtcNow - p.SettledAt!.Value).TotalSeconds > 60);
        Item("Taxi flow", flowDone, w.Flow is { Full: true } fl ? $"{fl.OneWay} one-way stretches{(fl.RealStretches > 0 ? $", {fl.RealStretches} from real taxi tracks" : "")}" : flowDone ? "not worked out" : p.RunwaysSettled ? "rehearsing the taxi routes…" : "after the runways");
        var pushDone = p.Survey is null || p.Survey.IsCompleted || t > 120;
        Item("Pushback plans", pushDone, pushDone ? "planned" : "planning every stand…");
        // Every SID and STAR as LAIA will fly it, compared with the real tracks (the check that found the FATHE4 35L
        // intercept 0.9 nm off), once the runways are settled and the real tracks are in.
        if (p.RunwaysSettled && learnDone && p.RouteCheck is null)
        {
            // Once, here on the traffic thread (it reads the runways in use; well under a second).
            try { p.RouteCheck = Task.FromResult(w.RouteCheck()); }
            catch (Exception ex) { p.RouteCheck = Task.FromResult(("couldn't compare: " + ex.Message, new List<string>())); }
        }
        var rcDone = p.RouteCheck is { IsCompleted: true } || (p.RouteCheck is not null && (DateTime.UtcNow - p.SettledAt!.Value).TotalSeconds > 60) || (learnDone && w.Learned is null && p.RunwaysSettled);
        if (p.RouteCheck is { IsCompletedSuccessfully: true } rc && !p.RouteLogged)
        {
            p.RouteLogged = true;
            foreach (var line in rc.Result.lines) log.LogInformation("{icao} route check: {line}", icao, line);
        }
        Item("Routes vs real tracks", rcDone, p.RouteCheck is { IsCompletedSuccessfully: true } rc2 ? rc2.Result.summary : rcDone ? "no real tracks to compare" : p.RunwaysSettled ? "comparing…" : "after the runways");
        if (p.Items.All(i => i.done) || p.Forced)
        {
            if (!p.RunwaysSettled) { w.HoldRunways = false; w.SelectRunways(true); }
            p.Ready = true;
            w.Automatic = w != _ahead || _s.Sim is not { } sm || DestinationNear(sm, w.Apt);
            foreach (var n in neighbours) n.Automatic = !n.HoldRunways;   // a neighbour still waiting for its ATIS starts once it has its runways
            log.LogInformation("{icao} prepared in {s:0} s{forced}{ahead}: {items}", icao, t, p.Forced ? " (started early by the user)" : "",
                w == _ahead ? " (your destination, ahead of you: its traffic runs unseen until you're in range)" : "",
                string.Join("; ", p.Items.Select(i => $"{i.item}: {(i.done ? "" : "skipped, ")}{i.note}")));
        }
    }

    // ------------------------------------------------------------------ what LAIA Sim draws

    /// <summary>The positions for LAIA Sim, put together at the end of each traffic update (user, 14 Dec: every fetch made the
    /// traffic wait while it was built — up to 80–105 ms most minutes on the NAS); a fetch just takes the latest.</summary>
    private List<TrafficAircraft>? _snap { get => _s.Snap; set => _s.Snap = value; }
    private DateTime _snapAt { get => _s.SnapAt; set => _s.SnapAt = value; }

    /// <summary>Something changed the traffic outside the update (a test aircraft, one removed, a new level): the next fetch
    /// builds its positions afresh instead of taking the last update's.</summary>
    public void Invalidate() { foreach (var st in Seats()) st.Snap = null; }

    public List<TrafficAircraft> Snapshot(string? pilot = null)
    {
        var seat = SeatOf(pilot);
        if (seat is null) return new();
        if (seat.Snap is { } ready)
        {
            var age = (DateTime.UtcNow - seat.SnapAt).TotalSeconds;
            if (age < 0.35) return ready;
            // An update running long (a take-over, a busy airport): the traffic isn't held while it works (user, 24 Dec,
            // KFLL on the NAS: updates of 1–2 s, every aircraft stopped, then caught up). The last positions are carried on
            // at each aircraft's own speed, heading and climb or descent, without waiting for the traffic lock; the next
            // update takes over from where they really are.
            if (age < 4) return CarriedOn(ready, age);
        }
        lock (_gate) return On(seat, () => BuildSnapshot());
    }

    /// <summary>The last positions moved on by their speed, heading and vertical speed (at most 4 s), stamped now.</summary>
    private static List<TrafficAircraft> CarriedOn(List<TrafficAircraft> last, double ageSec)
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var list = new List<TrafficAircraft>(last.Count);
        foreach (var a in last)
        {
            var dt = Math.Clamp((nowMs - a.TimeMs) / 1000.0, 0, 4);
            var nm = a.GroundSpeed * dt / 3600;
            var h = a.Heading * Math.PI / 180;
            var lat = a.Lat + nm * Math.Cos(h) / 60;
            var lon = a.Lon + nm * Math.Sin(h) / (60 * Math.Max(0.05, Math.Cos(a.Lat * Math.PI / 180)));
            var dz = a.OnGround ? 0 : a.VerticalSpeed * dt / 60;
            list.Add(new TrafficAircraft
            {
                Id = a.Id, Callsign = a.Callsign, Airline = a.Airline, Brand = a.Brand, Type = a.Type, Model = a.Model,
                Lat = lat, Lon = lon, AltFt = a.AltFt + dz, AglFt = Math.Max(0, a.AglFt + dz), OnGround = a.OnGround, TimeMs = nowMs,
                Heading = a.Heading, Pitch = a.Pitch, Bank = a.Bank, GroundSpeed = a.GroundSpeed, VerticalSpeed = a.VerticalSpeed,
                GearDown = a.GearDown, Phase = a.Phase, Lights = a.Lights,
            });
        }
        return list;
    }

    private List<TrafficAircraft> BuildSnapshot()
    {
        var sim = _s.Sim;
        {
            var drawn = DrawnIds();
            var list = new List<TrafficAircraft>();
            foreach (var w in Worlds())
                foreach (var f in w.Flights)
                    if (drawn is null || drawn.Contains(OutId(f)))
                    {
                        var a = ToAircraft(w, f);
                        a.Id = OutId(f);
                        if (!a.OnGround) a.AltFt += FlCorrection(a.AltFt);
                        list.Add(a);
                    }
            if (drawn is not null)
            {
                // The whole sky at the very moment the positions are stamped (the airports' clock was set at the start of
                // the update, which can be a second or two earlier after a slow one).
                var clock = _world is null ? WeekMinuteAt(_stampMs) : NetClock + (_stampMs - _clockSetMs) / 60000.0;
                foreach (var l in _enroute)
                    if (drawn.Contains(l.Id) && EnRouteAircraft(l, clock) is { } a) list.Add(a);
            }
            return list;
        }
    }

    // ------------------------------------------------------------------ smoothness of what's drawn

    private Dictionary<string, (long t, double lat, double lon, double alt, double vs, double gs)> _smLast => _s.SmLast;
    private Dictionary<string, int> _smBad => _s.SmBad;
    private int _smChecked { get => _s.SmChecked; set => _s.SmChecked = value; }
    private double _smAt { get => _s.SmAt; set => _s.SmAt = value; }

    /// <summary>
    /// Every airborne aircraft drawn for the user, update to update: where it moved against the speed it says it flies,
    /// and how its climb or descent changed. A jump (moving 25% and 60 kt off its speed, its vertical speed changing more
    /// than 1,500 ft/min in a second, or its height moving 2,500 ft/min off its own vertical speed) is counted; once a
    /// minute the count is logged, with the aircraft that jumped most (user, 14 Dec: "anything near the user has to be
    /// smooth" — measured on every flight).
    /// </summary>
    private int _smSlowBad, _smGround, _smGroundBad, _smGroundSlow;
    private long _smPrevStamp, _smLastGap;

    private void CheckSmooth(List<TrafficAircraft> list)
    {
        var stamp = list.Count > 0 ? list[0].TimeMs : 0;
        _smLastGap = _smPrevStamp > 0 ? stamp - _smPrevStamp : 0;
        _smPrevStamp = stamp;
        var seen = new HashSet<string>();
        foreach (var a in list)
        {
            seen.Add(a.Id);
            if (_smLast.TryGetValue(a.Id, out var p))
            {
                var dt = (a.TimeMs - p.t) / 1000.0;
                if (a.OnGround)
                {
                    // On the ground too (user, 16 Dec: "the traffic on the ground seems jerky"), moving ones only: a move
                    // not matching its speed by more than 15 kt or 50%.
                    if (dt > 0.1 && dt < 2 && (p.gs > 3 || a.GroundSpeed > 3))
                    {
                        _smGround++;
                        var implG = Geo2.DistanceNm(p.lat, p.lon, a.Lat, a.Lon) / (dt / 3600);
                        var expG = (p.gs + a.GroundSpeed) / 2;
                        if (Math.Abs(implG - expG) > Math.Max(15, 0.5 * expG)) { _smGroundBad++; if (_smLastGap > 450) _smGroundSlow++; }
                    }
                }
                else if (dt > 0.1 && dt < 2)
                {
                    _smChecked++;
                    var implied = Geo2.DistanceNm(p.lat, p.lon, a.Lat, a.Lon) / (dt / 3600);
                    var expect = (p.gs + a.GroundSpeed) / 2;
                    var vsChange = Math.Abs(a.VerticalSpeed - p.vs) / dt;
                    var altRate = (a.AltFt - p.alt) / (dt / 60);
                    if (Math.Abs(implied - expect) > Math.Max(60, 0.25 * expect) || vsChange > 1500 || Math.Abs(altRate - (p.vs + a.VerticalSpeed) / 2) > 2500)
                    {
                        _smBad[a.Callsign] = _smBad.GetValueOrDefault(a.Callsign) + 1;
                        // Right after a slow update (the samples more than 0.45 s apart): a freeze, not the way it moves.
                        if (_smLastGap > 450) _smSlowBad++;
                    }
                }
            }
            _smLast[a.Id] = (a.TimeMs, a.Lat, a.Lon, a.AltFt, a.VerticalSpeed, a.GroundSpeed);
        }
        foreach (var k in _smLast.Keys.Where(k => !seen.Contains(k)).ToList()) _smLast.Remove(k);
        var now = Environment.TickCount64 / 1000.0;
        if (now - _smAt < 60) return;
        _smAt = now;
        if (_smChecked > 0)
        {
            var bad = _smBad.Values.Sum();
            var worst = string.Join(", ", _smBad.OrderByDescending(x => x.Value).Take(5).Select(x => $"{x.Key} {x.Value}"));
            log.LogInformation("Smoothness of the aircraft drawn for you, last minute: {n:N0} moves checked, {bad} jumps in speed or height ({slow} right after a slow update, {rest} in how they move){w}; on the ground {gn:N0} moves, {gb} jumps ({gs} after a slow update)",
                _smChecked, bad, _smSlowBad, bad - _smSlowBad, bad > 0 ? $" — most: {worst}" : "", _smGround, _smGroundBad, _smGroundSlow);
        }
        _smChecked = 0; _smBad.Clear(); _smSlowBad = 0; _smGround = 0; _smGroundBad = 0; _smGroundSlow = 0;
    }

    /// <summary>Most aircraft drawn in the sim at once (MSFS slows down with many AI objects).</summary>
    /// <summary>Real world and Peak allow more, as there's more traffic close by worth seeing.</summary>
    private int MaxDrawn => Level >= TrafficLevel.RealWorld ? 80 : 50;
    private const double DrawRadiusNm = 60, DrawBandFt = 10000;   // nearest 50 (80 at Real world and Peak) within 60 nm (a TRACON's satellites, e.g. MLB 55 nm from MCO)

    /// <summary>
    /// Which simulated flights are drawn in the sim (null = all, when MSFS isn't connected): airborne traffic within
    /// 40 nm and 10,000 ft above or below the user; ground traffic at the airports within 40 nm (the user's field
    /// with its gates and taxiing, neighbours on their runways). At most 50, nearest first — ground traffic close to
    /// the user and aircraft near the user's level win over distant ones.
    /// </summary>
    private HashSet<string>? DrawnIds(bool forMap = false)
    {
        var sim = _s.Sim;
        if (sim is null || !sim.Connected || DateTime.UtcNow - _s.SimAt > TimeSpan.FromSeconds(30)) return null;
        var cands = new List<(string id, double score)>();
        foreach (var w in Worlds())
            foreach (var f in w.Flights)
            {
                if (f.Done) continue;
                var (lat, lon) = w.Apt.Map.ToLatLon(f.Pos);
                var nm = Geo2.DistanceNm(sim.Lat, sim.Lon, lat, lon);
                // A little give for what's already drawn (no flicker at the edges): 3 nm and 1,000 ft beyond.
                var drawn = _drawnLast.Contains(f.Id);
                if (nm > DrawRadiusNm + (drawn ? 3 : 0)) continue;
                var dz = Math.Abs(f.AltFt - UserLevelFt(sim));
                if (!f.OnGround && dz > DrawBandFt + (drawn ? 1000 : 0)) continue;
                // What matters first: moving traffic (in the air, taxiing, on the runway) before aircraft parked at a
                // gate — a parked aircraft counts as 25 nm further away (MLB's arrivals 50 nm out weren't drawn while
                // MCO's parked aircraft filled the 80).
                var parked = f.OnGround && f.Phase is "parked" or "boarding" or "at gate";
                cands.Add((OutId(f), nm + dz / 2000 + (parked ? 25 : 0)));
            }
        // The whole-sky flights passing within range of the user en route (airborne passenger jets no airport here
        // runs), drawn like the rest (user, 13 Nov: traffic seen on the way, not only at the two airports).
        var clock = NetClock;
        foreach (var l in _enroute)
        {
            if (NetworkModel.At(l, clock) is not { } p) continue;
            var nm = Geo2.DistanceNm(sim.Lat, sim.Lon, p.Lat, p.Lon);
            var drawn = _drawnLast.Contains(l.Id);
            if (nm > DrawRadiusNm + (drawn ? 3 : 0)) continue;
            var dz = Math.Abs(NetAlt(l, clock, p.AltFt) - UserLevelFt(sim));
            if (dz > DrawBandFt + (drawn ? 1000 : 0)) continue;
            cands.Add((l.Id, nm + dz / 2000));
        }
        // The nearest that matter, MaxDrawn of them; one already drawn stays while it's within the first MaxDrawn + 8
        // (it isn't swapped out the moment another comes a little closer).
        var ordered = cands.OrderBy(c => c.score).Select(c => c.id).ToList();
        var keep = ordered.Take(MaxDrawn + 8).Where(_drawnLast.Contains).ToHashSet();
        var want = ordered.Where(id => keep.Contains(id) || !_drawnLast.Contains(id)).Take(Math.Max(MaxDrawn, keep.Count)).ToList();
        foreach (var id in keep) if (!want.Contains(id)) want.Add(id);
        if (forMap) return want.Where(_drawnLast.Contains).ToHashSet();   // the map shows what the sim has; it doesn't add
        // Brought in gradually (user: no "big bang"; 4 a second still looked like all at once): aircraft already drawn
        // stay; new ones join at one a second, nearest first, so a busy airport fills over about a minute.
        var now = DateTime.UtcNow;
        _drawBudget = Math.Min(1, _drawBudget + (now - _drawBudgetAt).TotalSeconds * 1);
        _drawBudgetAt = now;
        var res = new HashSet<string>();
        foreach (var id in want)
        {
            if (_drawnLast.Contains(id)) { res.Add(id); continue; }
            if (_drawBudget < 1) continue;
            _drawBudget -= 1;
            res.Add(id);
        }
        _drawnLast = res;
        return res;
    }
    private HashSet<string> _drawnLast { get => _s.DrawnLast; set => _s.DrawnLast = value; }

    // ------------------------------------------------------------------ en-route traffic drawn

    private List<Laia.Server.TrafficCore.NetLeg> _enroute { get => _s.Enroute; set => _s.Enroute = value; }
    private double _enrouteAt { get => _s.EnrouteAt; set => _s.EnrouteAt = value; }
    private Dictionary<string, string> _alias => _s.Alias;   // flight id → the id the sim knows it by
    private Dictionary<string, string> _netDrawnRegs => _s.NetDrawnRegs;   // registration → drawn en-route id

    private double NetClock => _world?.ScheduleClock ?? WeekMinuteNow();

    /// <summary>
    /// Flight levels in the sim's real air (user, 15 Nov: traffic at "-07" on the TCAS, 700 ft below, at FL380 — LAIA
    /// flew its traffic at true altitudes, 37,000 ft, while the user's FL380 was 37,750 ft true that day). Above the
    /// transition (18,000 ft) LAIA's altitudes are flight levels, so they're drawn at the true altitude that flight
    /// level has where the user is: plus (true − pressure altitude) of the user's own aircraft, eased in from 15,000 ft.
    /// Below that, altitudes are on the local altimeter setting, as before. Needs LAIA Sim 0.1.194+ (pressure altitude).
    /// </summary>
    private double _trueMinusPressure { get => _s.TrueMinusPressure; set => _s.TrueMinusPressure = value; }
    private double FlCorrection(double altFt) => _trueMinusPressure * Math.Clamp((altFt - 15000) / 3000, 0, 1);
    /// <summary>The user's altitude on LAIA's scale (a flight level above the transition).</summary>
    private double UserLevelFt(AircraftState sim) => sim.AltitudeFt - FlCorrection(sim.AltitudeFt);
    private void UpdateFlCorrection(AircraftState sim)
    {
        LogAltitudes(sim);
        if (sim.PressureAltFt == 0) return;
        var raw = Math.Clamp(sim.AltitudeFt - sim.PressureAltFt, -3000, 3000);
        _trueMinusPressure += (raw - _trueMinusPressure) * 0.1;
    }

    /// <summary>
    /// Every 5 minutes above 15,000 ft (user, 27 Nov: UAL436 and SKW4031 at FL360 shown +14 on the TCAS while the user,
    /// at FL360 by Navigraph and Volanta too, and LAIA both had them level): what the sim says of the user's altitude
    /// (true, standard-pressure, the altimeter and its setting, the outside temperature against standard), the correction
    /// LAIA draws its flight levels with, and the nearest drawn airborne aircraft — its level and the altitude it's sent at.
    /// </summary>
    private double _altLogAt { get => _s.AltLogAt; set => _s.AltLogAt = value; }
    private void LogAltitudes(AircraftState sim)
    {
        var now = Environment.TickCount64 / 1000.0;
        if (sim.AltitudeFt < 15000 || now - _altLogAt < 300) return;
        _altLogAt = now;
        var isa = 15 - 1.98 * Math.Min(sim.PressureAltFt > 0 ? sim.PressureAltFt : sim.AltitudeFt, 36089) / 1000;
        var near = "";
        try
        {
            TrafficAircraft? best = null; double bd = double.MaxValue;
            foreach (var a in Snapshot())
            {
                if (a.OnGround) continue;
                var d = Laia.Server.TrafficCore.Geo2.DistanceNm(sim.Lat, sim.Lon, a.Lat, a.Lon);
                if (d < bd) { bd = d; best = a; }
            }
            if (best is not null && bd < 60)
            {
                var corr = FlCorrection(best.AltFt);
                near = $"; nearest drawn: {best.Callsign} {bd:0} nm away, at {best.AltFt - corr:0} ft on LAIA's scale, sent to the sim at {best.AltFt:0} ft true ({best.AltFt - sim.AltitudeFt:+0;-0} ft from your true altitude)";
            }
        }
        catch { }
        log.LogInformation("Altitudes: you at {t:0} ft true, {p:0} ft standard pressure, altimeter {i:0} ft at {k:0.00} inHg; outside {c:0}°C (standard {d:+0;-0}°C); LAIA draws flight levels {x:+0;-0} ft (true − pressure){near}",
            sim.AltitudeFt, sim.PressureAltFt, sim.IndicatedAltFt, sim.AltimeterInHg, sim.OutsideTempC, sim.OutsideTempC - isa, _trueMinusPressure, near);
    }

    /// <summary>
    /// The id an aircraft is drawn under. A whole-sky flight drawn en route that an airport then takes over (at 200 nm)
    /// keeps the id it was drawn with, so the sim moves the same aircraft on instead of removing it and adding a new one.
    /// </summary>
    private string OutId(Flight f)
    {
        if (_alias.TryGetValue(f.Id, out var a)) return a;
        if (f.Reg.Length > 0 && _netDrawnRegs.TryGetValue(f.Reg, out var nid) && _drawnLast.Contains(nid) && !f.OnGround)
        {
            _alias[f.Id] = nid;
            _netDrawnRegs.Remove(f.Reg);
            return nid;
        }
        return f.Id;
    }

    /// <summary>The whole-sky flights that may be drawn near the user: airborne passenger jets (user, 13 Nov), above
    /// 8,000 ft, not flown by an airport here (not within 30 nm of one, nor within its 200 nm take-over to or from it).</summary>
    private List<Laia.Server.TrafficCore.NetLeg> EnRoute(AircraftState sim)
    {
        // Traffic off is all traffic off (user, 15 Nov: "if the traffic is off, why do I see traffic?").
        if (Level == TrafficLevel.Off) return new();
        var swR = System.Diagnostics.Stopwatch.StartNew();
        var worlds = Worlds().ToList();
        // Departures that have just climbed out: the whole sky takes them on from where they are, and they're drawn from
        // then on — not hidden as the airport's for its 200 nm, nor below 8,000 ft (5 Dec, MDPC: DAL1919 vanished at
        // 8,800 ft, 25 nm out, 3.5 nm from the user).
        foreach (var w0 in worlds)
        {
            var wIcao = w0.Apt.Icao;
            w0.HandOffFit ??= (cs, la, lo) => network.FitNm(cs, wIcao, la, lo, NetClock);
            List<(string Callsign, double Lat, double Lon, double AltFt)> outs;
            lock (w0.ClimbedOut) { outs = w0.ClimbedOut.ToList(); w0.ClimbedOut.Clear(); }
            foreach (var o in outs)
            {
                var fit = network.Adopt(o.Callsign, w0.Apt.Icao, o.Lat, o.Lon, NetClock, o.AltFt);
                var adopted = fit is { } fo && fo < Laia.Server.TrafficCore.TrafficWorld.HandOffAdoptNm;
                // "Just handed out" (drawn even low and near the airport) only when the whole sky really took it on from
                // where it is (user, 13 Dec, KSEA: DAL2635 and SWA3832 were marked handed out when the hand-off was
                // refused, and the whole sky's own copies took off from KSEA again 15 minutes later). Otherwise the
                // whole sky's flight of it from this airport is never started again: the airport has flown it.
                if (adopted) _handedOut[o.Callsign] = DateTime.UtcNow;
                else _flownOut[o.Callsign + "|" + w0.Apt.Icao] = DateTime.UtcNow;
                log.LogInformation("{cs}: climbed out of {apt} at {alt:N0} ft — {what}", o.Callsign, w0.Apt.Icao, o.AltFt,
                    fit is { } nmOff ? (adopted ? $"carried on by the whole sky from there ({nmOff:0.0} nm from its schedule's place, eased in)" : $"the whole sky's flight is {nmOff:0} nm away; not carried on, and its copy from {w0.Apt.Icao} won't be flown") : "not in the whole sky's schedules; not carried on");
            }
        }
        foreach (var k in _handedOut.Where(kv => DateTime.UtcNow - kv.Value > TimeSpan.FromMinutes(30)).Select(kv => kv.Key).ToList()) _handedOut.Remove(k);
        foreach (var k in _flownOut.Where(kv => DateTime.UtcNow - kv.Value > TimeSpan.FromHours(6)).Select(kv => kv.Key).ToList()) _flownOut.Remove(k);
        var tHand = swR.Elapsed.TotalMilliseconds;
        var exclude = new HashSet<string>(worlds.SelectMany(x => x.Flights).Select(f => f.Reg).Where(r => r.Length > 0), StringComparer.OrdinalIgnoreCase);
        var callsigns = worlds.SelectMany(x => x.Flights).Where(f => !f.Done).Select(f => f.Callsign).ToHashSet();
        var cand = new List<(Laia.Server.TrafficCore.NetLeg l, bool keep, bool near)>();
        var userFt = UserLevelFt(sim);
        foreach (var p in network.Around(NetClock, sim.Lat, sim.Lon, DrawRadiusNm + 40, exclude, 400))
        {
            var l = p.Leg;
            var handed = _handedOut.ContainsKey(l.Callsign);
            if ((p.AltFt < 8000 && !handed) || TrafficWorld.IsCargo(l.Airline) || TrafficWorld.IsCargo(l.Operator) || Perf.For(l.Type).Family == "turboprop") continue;
            var keep = TrafficWorld.KeepAtLevel(Level, l.Reg.Length > 0 ? l.Reg : l.Callsign);   // the level thins it, as at the airports
            if (callsigns.Contains(l.Callsign)) continue;
            // Already flown out by an airport here and not taken on by the whole sky: its copy isn't flown again.
            if (!handed && _flownOut.ContainsKey(l.Callsign + "|" + l.Dep.ToUpperInvariant()))
            {
                if (_dupKept.Add(l.Callsign + "|" + l.Dep)) log.LogInformation("{cs}: the whole sky's copy from {dep} kept off — the airport already flew it out (duplicates kept off: {n})", l.Callsign, l.Dep, _dupKept.Count);
                continue;
            }
            var owned = false;
            if (!handed)
            foreach (var wd in worlds)
            {
                var d = Geo2.DistanceNm(p.Lat, p.Lon, wd.Apt.Data.Lat, wd.Apt.Data.Lon);
                var ours = l.Dep.Equals(wd.Apt.Icao, StringComparison.OrdinalIgnoreCase) || l.Arr.Equals(wd.Apt.Icao, StringComparison.OrdinalIgnoreCase);
                if (d < 30 || (ours && d < wd.HandoverNm + 10)) { owned = true; break; }
            }
            if (!owned) cand.Add((l, keep, Geo2.DistanceNm(sim.Lat, sim.Lon, p.Lat, p.Lon) <= DrawRadiusNm && Math.Abs(p.AltFt - userFt) <= DrawBandFt));
        }
        // A quiet sky isn't thinned (user, 15 Nov, MCO–ORD at FL360 on Medium: a United 1,000 ft above, beside the one
        // Southwest drawn, was left out — "if the amount of aircraft in the area of the user is less than 15, they all
        // get drawn"): the level only thins when 15 or more aircraft are around the user (within 60 nm and 10,000 ft,
        // en route and the airports' moving traffic together). Back to thinning above 18, so it doesn't flip each time
        // one comes or goes.
        var around = cand.Count(c => c.near);
        foreach (var wd in worlds)
            foreach (var f in wd.Flights)
            {
                if (f.Done || (f.OnGround && f.Phase is "parked" or "boarding" or "at gate")) continue;
                var (la, lo) = wd.Apt.Map.ToLatLon(f.Pos);
                if (Geo2.DistanceNm(sim.Lat, sim.Lon, la, lo) <= DrawRadiusNm && (f.OnGround || Math.Abs(f.AltFt - userFt) <= DrawBandFt)) around++;
            }
        if (_quietSky ? around > QuietSky + 3 : around < QuietSky) _quietSky = !_quietSky;
        _aroundUser = around;
        var res = new List<Laia.Server.TrafficCore.NetLeg>();
        var thinned = new HashSet<string>();
        foreach (var c in cand)
        {
            if (c.keep || _quietSky) res.Add(c.l);
            else thinned.Add(c.l.Id);
        }
        _thinned = thinned;
        // Remember which drawn ones are which aircraft (for the take-over); forget aliases of flights now gone.
        foreach (var l in res) if (l.Reg.Length > 0 && _drawnLast.Contains(l.Id)) _netDrawnRegs[l.Reg] = l.Id;
        if (_alias.Count > 0)
        {
            var live = worlds.SelectMany(x => x.Flights).Where(f => !f.Done).Select(f => f.Id).ToHashSet();
            foreach (var k in _alias.Keys.Where(k => !live.Contains(k)).ToList()) _alias.Remove(k);
        }
        if (_netDrawnRegs.Count > 300) _netDrawnRegs.Clear();
        var tPick = swR.Elapsed.TotalMilliseconds;
        SeparateEnRoute(sim, res);
        var tAll = swR.Elapsed.TotalMilliseconds;
        if (tAll > 500 && Environment.TickCount64 / 1000.0 - _enrSlowLogAt > 60)
        {
            _enrSlowLogAt = Environment.TickCount64 / 1000.0;
            log.LogInformation("Traffic near you took {ms:0} ms: hand-offs from the airports {h:0} ms, finding and choosing the {n} to draw {p:0} ms, separating them {s:0} ms",
                tAll, tHand, res.Count, tPick - tHand, tAll - tPick);
        }
        return res;
    }

    private double _windsAt = -99, _windsLogAt = -9999, _meterAt = -99, _meterLogAt = -9999, _routesAt = -99;

    /// <summary>
    /// Arrival metering for the airports LAIA runs (user, 18 Nov: Peak at KORD, the busiest real three hours, "isn't the
    /// amount of traffic but how they are spaced when injected"): the real schedule bunches arrivals (many at the same
    /// minute), and they were handed to the airport's arrival manager 200 nm out already bunched, with more delay than
    /// speed and the downwind could take. As the FAA's time-based flow does, each flight landing in the next 3 hours gets
    /// a slot in order of its scheduled time, one per landing runway about every 95 s (after the arrivals the airport
    /// already has), and runs late by the difference — a departure delay at its origin if it hasn't left yet, a slower
    /// cruise (no more than 15% slower) if it's flying. So it reaches the 200 nm hand-over at about its slot.
    /// </summary>
    // ------------------------------------------------------------------ self-test (offline Peak replay)

    /// <summary>
    /// A fast offline replay of the traffic airport (user, 19 Nov: "feels like we are playing whack a mole" — the tests
    /// in CI use a made-up one-runway airport, so problems with several runways and real tracks only showed on the
    /// user's screen). Once per server version and airport, when the airport is prepared, a second copy of it runs
    /// unseen: an hour of its busiest three (Peak), from an empty sky, with the same data (layout, schedule, procedures,
    /// learned real tracks, ATIS rules, wind). A few milliseconds of each traffic step, so it takes several minutes, and
    /// the result goes to the log as a scorecard ("Self-test …") to compare one version with the next.
    /// </summary>
    private TrafficWorld? _shadow;
    private string? _shadowDoneFor, _shadowKey;
    private readonly HashSet<string> _shadowDone = new();
    private readonly List<string> _shadowSummary = new();
    private readonly List<string> _shadowLog = new();
    private double _shadowStartWeek, _shadowStartedAt;
    private const double ShadowSecs = 3600;
    public bool SelfTestRunning => _shadow is not null;
    /// <summary>Removes one of LAIA's aircraft (by its map id or callsign) at the user's request.</summary>
    public (bool ok, string message) RemoveAircraft(string id)
    {
        lock (_gate)
        {
            foreach (var w in Worlds())
                foreach (var f in w.Flights)
                    if (!f.Done && (OutId(f) == id || f.Id == id || string.Equals(f.Callsign, id, StringComparison.OrdinalIgnoreCase)))
                        return w.RemoveByUser(f) is { } cs ? (true, $"{cs} removed.") : (false, "That one can't be removed.");
        }
        return (false, "Not found (it may already be gone).");
    }

    // ------------------------------------------------------------------ speed test (how many busy airports this machine carries)

    private volatile bool _speedRunning;
    public string SpeedTestStatus { get; private set; } = "";
    public bool SpeedTestRunning => _speedRunning;
    /// <summary>The busiest airport that ran most recently (kept when airports sleep), for the weekly speed test.</summary>
    private TrafficWorld? _speedSource;
    private DateTime _speedSourceAt;
    /// <summary>The airport the weekly speed test would use with nobody flying.</summary>
    public string? SpeedSourceIcao => _speedSource?.Apt.Icao;

    /// <summary>
    /// The speed test (user, 14 Dec: "if the NAS can't cut it, then we work on alternative solutions" — for the persistent
    /// world: how many busy airports at once a machine keeps under the 100 ms update budget). Copies of the traffic
    /// airport (its real data, at Peak) are filled for 15 minutes each, then stepped side by side — 1, 2, 3 … at once —
    /// for two minutes of traffic each time, timing every update; it stops when an update averages over the budget. Only
    /// while you're parked or traffic is off. The result goes to the log and the control page.
    /// </summary>
    public (bool ok, string message) StartSpeedTest()
    {
        TrafficWorld? src;
        lock (_gate)
        {
            if (_speedRunning) return (false, "The speed test is already running: " + SpeedTestStatus);
            var sim = _s.Sim;
            var parked = sim is not { Connected: true } || (sim.OnGround && sim.GroundSpeed < 1);
            if (_active && !parked) return (false, "Run the speed test while parked at a gate or with traffic off — not during a flight.");
            src = new[] { _world, _ahead }.Concat(_neighbours).FirstOrDefault(x => x is { Learned: not null, Schedule.Legs.Count: > 0 })
                  ?? _speedSource;
            if (src is null) return (false, "Set up a busy airport first (park at a gate there with traffic on), then run the speed test.");
            _speedRunning = true;
        }
        var w = src;
        SpeedTestStatus = $"filling copies of {w.Apt.Icao}…";
        _ = Task.Run(() =>
        {
            try
            {
                const double budget = 100;
                var copies = new List<TrafficWorld>();
                TrafficWorld Copy(int k)
                {
                    TrafficWorld? c = null;
                    c = new TrafficWorld(w.Apt, _syncSource, seed: 11 + k) { Automatic = true, GenericTraffic = false, HoldRunways = false, Log = _ => { } };
                    c.Schedule = w.Schedule; c.Gates = w.Gates; c.Atis = w.Atis; c.Rules = w.Rules; c.SidTops = w.SidTops; c.StarExpects = w.StarExpects;
                    c.Routes = w.Routes; c.NavData = w.NavData; c.Learned = w.Learned; c.Locate = w.Locate; c.Wind = w.Wind; c.Aloft = w.Aloft;
                    c.LowWeather = w.LowWeather; c.SafetyLogic = w.SafetyLogic; c.LiveLanding = w.LiveLanding; c.LiveDeparting = w.LiveDeparting;
                    c.WeekMinute = w.WeekMinute; c.LearnedRoutes = w.LearnedRoutes; c.Atc = w.Atc; c.AtcAirport = w.AtcAirport; c.Tech = w.Tech;
                    c.Level = TrafficLevel.Peak;
                    var start = w.WeekMinute;
                    for (var t = 0; t < 1800; t++) { c.WeekMinute = start + c.Time / 60; c.Step(0.5); }   // 15 minutes of Peak
                    return c;
                }
                var results = new List<string>();
                var keeps = 0;
                // Up to 16 copies (25 Dec: the NUC passed all 6 the old cap allowed, so its real limit didn't show); it stops
                // at the first that doesn't keep the budget.
                var max = Math.Clamp(Environment.ProcessorCount * 2, 2, 16);
                for (var n = 1; n <= max; n++)
                {
                    SpeedTestStatus = $"{w.Apt.Icao}: filling airport copy {n} of up to {max}…";
                    copies.Add(Copy(n));
                    SpeedTestStatus = $"{w.Apt.Icao}: timing {n} busy airport{(n == 1 ? "" : "s")} at once…";
                    var times = new List<double>();
                    for (var step = 0; step < 480; step++)   // two minutes of traffic, 4 updates a second
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        Parallel.ForEach(copies, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, c => { c.WeekMinute += 0.25 / 60; c.Step(0.25); });
                        times.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    times.Sort();
                    var avg = times.Average(); var p95 = times[(int)(times.Count * 0.95)];
                    var flights = copies.Sum(c => c.Flights.Count(f => !f.Done));
                    results.Add($"{n} at once: average {avg:0} ms, 95% under {p95:0} ms ({flights} aircraft)");
                    log.LogInformation("Speed test {icao} at Peak, {n} at once: average {avg:0} ms an update, 95% under {p95:0} ms, longest {max:0} ms ({flights} aircraft in all)", w.Apt.Icao, n, avg, p95, times[^1], flights);
                    if (avg <= budget && p95 <= budget * 2.5) keeps = n; else break;
                }
                SpeedTestStatus = $"Done: this machine keeps {(keeps == 0 ? "no" : keeps.ToString())} busy airport{(keeps == 1 ? "" : "s")} like {w.Apt.Icao} under the {budget:0} ms budget at once ({string.Join("; ", results)}; {Environment.ProcessorCount} processor threads).";
                log.LogInformation("Speed test result: {r}", SpeedTestStatus);
            }
            catch (Exception ex) { SpeedTestStatus = "The speed test stopped: " + ex.Message; log.LogInformation("Speed test stopped: {m}", ex.Message); }
            finally
            {
                _speedRunning = false;
                // Peak is a test (user, 25 Dec: the NUC was left on Peak after its speed test, and KBOS then ran the busiest
                // hour of the week on the next flight): the traffic goes back to the real schedule when the test ends.
                if (ChosenName == "peak") { SetLevel("real"); log.LogInformation("Speed test over: traffic back to Real world"); }
            }
        });
        return (true, $"Speed test started with copies of {w.Apt.Icao} at Peak — it takes 10–30 minutes. The result goes to the log and shows here.");
    }

    public void RestartSelfTest() { lock (_gate) { _shadowDoneFor = null; _shadow = null; _shadowDone.Clear(); _shadowSummary.Clear(); } }

    // Airports waiting for their self-test (the world as it was set up: its data is only read).
    private readonly List<TrafficWorld> _selfTestQueue = new();
    private double _parkedSince { get => _s.ParkedSince; set => _s.ParkedSince = value; }

    private volatile bool _selfTestRun, _stopShadow, _shadowFailed;
    private Task? _shadowTask;
    private void SelfTestStep()
    {
        var ver = typeof(TrafficEngine).Assembly.GetName().Version?.ToString(3);
        // Every airport in play is queued once (the traffic airport, the destination prepared ahead, the neighbours).
        if (_world is not null && _prep is { Ready: true })
            foreach (var x in new[] { _world }.Concat(_ahead is null ? Array.Empty<TrafficWorld>() : new[] { _ahead }).Concat(_neighbours))
                if (x.Learned is not null && x.Schedule is { Legs.Count: > 0 } && !_shadowDone.Contains($"{ver}|{x.Apt.Icao}") && _selfTestQueue.All(q => q.Apt.Icao != x.Apt.Icao))
                    _selfTestQueue.Add(x);
        // Never while the user is flying (user, 10 Dec, KEWR: the self-test switching airports during the arrival froze the
        // traffic 3 and 8.5 s): only with traffic off, or parked (stopped on the ground for 2 minutes — at the gate before
        // the flight). Paused, not lost, as soon as they move.
        var sim = _s.Sim;
        var parked = sim is { Connected: true, OnGround: true } && sim.GroundSpeed < 1;
        if (!parked) _parkedSince = double.NaN; else if (double.IsNaN(_parkedSince)) _parkedSince = Environment.TickCount64 / 1000.0;
        var allowed = !_active || (parked && Environment.TickCount64 / 1000.0 - _parkedSince > 120);
        // Paused the moment anything of LAIA's moves near the user (user, 10 Dec: after parking at O'Hare the self-test
        // stalled the traffic 12.6 s, then updates took twice as long): within 1.5 km, at the gate included.
        if (allowed && _active && _world is { } mw && mw.UserPos is { } up && mw.Flights.Any(f => !f.Done && f.Gs > 1 && (f.Pos - up).Length < 1500)) allowed = false;
        _selfTestRun = allowed;
        if (_shadowTask is { IsCompleted: false }) return;   // running on its own core
        if (!allowed) return;
        if (_shadow is null)
        {
            // Every airport in play, one after another (plan: "a self-test across several airports"): the traffic
            // airport first, then the destination prepared ahead and the neighbouring fields — each replayed as a full
            // airport at Peak — so a change is judged at airports of different shapes, not one.
            var w = _selfTestQueue.FirstOrDefault(x => !_shadowDone.Contains($"{ver}|{x.Apt.Icao}"));
            _selfTestQueue.RemoveAll(x => _shadowDone.Contains($"{ver}|{x.Apt.Icao}") || x == w);
            if (w is null) return;
            _shadowKey = $"{ver}|{w.Apt.Icao}";
            if (_shadowDoneFor == _shadowKey) return;
            _shadowLog.Clear();
            TrafficWorld? s = null;
            s = new TrafficWorld(w.Apt, _syncSource, seed: 7)
            {
                Automatic = true, GenericTraffic = false, HoldRunways = false,
                Log = line => { if (_shadowLog.Count < 20000) _shadowLog.Add($"{s!.Time,6:0} {line}"); },
            };
            s.Schedule = w.Schedule; s.Gates = w.Gates; s.Atis = w.Atis; s.Rules = w.Rules; s.SidTops = w.SidTops; s.StarExpects = w.StarExpects;
            s.Routes = w.Routes; s.NavData = w.NavData; s.Learned = w.Learned; s.Locate = w.Locate; s.Wind = w.Wind; s.Aloft = w.Aloft;
            s.LowWeather = w.LowWeather; s.SafetyLogic = w.SafetyLogic; s.LiveLanding = w.LiveLanding; s.LiveDeparting = w.LiveDeparting;
            s.WeekMinute = w.WeekMinute;
            s.LearnedRoutes = w.LearnedRoutes;
            s.Atc = w.Atc; s.AtcAirport = w.AtcAirport; s.Tech = w.Tech;
            s.Level = TrafficLevel.Peak;
            _shadowStartWeek = w.WeekMinute; _shadowStartedAt = DateTime.UtcNow.Ticks;
            _shadow = s;
            log.LogInformation("Self-test started: {icao} at Peak, an hour replayed offline (version {v})", w.Apt.Icao, _shadowKey.Split('|')[0]);
            return;
        }
        var sh = _shadow;
        // On its own core, never on the traffic's (user, 10 Dec): the hour is replayed by a background thread that pauses
        // whenever it isn't allowed (the user moving, traffic near them) and goes on when it is.
        if (sh.Time < ShadowSecs)
        {
            _shadowTask = Task.Run(() =>
            {
                try
                {
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    while (sh.Time < ShadowSecs && !_stopShadow)
                    {
                        if (!_selfTestRun) { Thread.Sleep(500); continue; }
                        sh.WeekMinute = _shadowStartWeek + sh.Time / 60;
                        sh.Step(0.5);
                    }
                }
                catch (Exception ex) { log.LogInformation("Self-test stopped: {msg}", ex.Message); _shadowFailed = true; }
            });
            return;
        }
        if (_shadowFailed) { _shadowFailed = false; _shadow = null; if (_shadowKey is not null) _shadowDone.Add(_shadowKey); return; }
        _shadow = null;
        _shadowDoneFor = _shadowKey;
        if (_shadowKey is not null) _shadowDone.Add(_shadowKey);
        var mins = (DateTime.UtcNow.Ticks - _shadowStartedAt) / TimeSpan.TicksPerMinute;
        // The scorecard is worked out away from the traffic (reading 20,000 lines took seconds — part of the freezes).
        var lines = _shadowLog.ToList();
        var slotSummary = sh.SlotSummary;
        _ = Task.Run(() =>
        {
            try
            {
                var card = Scorecard(lines, sh, mins);
                foreach (var line in card) log.LogInformation("{line}", line);
                var landed = lines.Count(l => l.Contains(": landed runway"));
                int C(string k) => lines.Count(l => l.Contains(k));
                lock (_shadowSummary)
                {
                    _shadowSummary.Add($"{sh.Apt.Icao} {landed} landings, break-offs {C("breaking off")}, go-arounds {C("going around")}, separation {C("SEPARATION")}, removed {C("removed after")}{(slotSummary is { } ss ? ", " + ss : "")}");
                    if (_shadowSummary.Count > 1) log.LogInformation("Self-test, all airports so far ({n}): {s}", _shadowSummary.Count, string.Join(" | ", _shadowSummary));
                }
            }
            catch (Exception ex) { log.LogInformation("Self-test scorecard failed: {msg}", ex.Message); }
        });
    }

    /// <summary>The self-test's scorecard: what happened in the hour, per 10 landings, and the worst moments.</summary>
    private static List<string> Scorecard(List<string> lines, TrafficWorld sh, double realMin)
    {
        int C(string k) => lines.Count(l => l.Contains(k));
        var landed = lines.Where(l => l.Contains(": landed runway")).ToList();
        int met = 0, tot = 0, shortGaps = 0; var extra = new List<int>();
        foreach (var l in landed)
        {
            var m = System.Text.RegularExpressions.Regex.Match(l, @"restrictions (\d+) of (\d+) met");
            if (m.Success) { met += int.Parse(m.Groups[1].Value); tot += int.Parse(m.Groups[2].Value); }
            var g = System.Text.RegularExpressions.Regex.Match(l, @"(\d+) s behind \S+ \(needed (\d+)\)");
            if (g.Success) { var e = int.Parse(g.Groups[1].Value) - int.Parse(g.Groups[2].Value); extra.Add(e); if (e < -5) shortGaps++; }
        }
        var n = Math.Max(1, landed.Count);
        string Per(int x) => (10.0 * x / n).ToString("0.0");
        var spacing = lines.Count(l => l.Contains("vectors for spacing (") && !l.Contains("delay for the sequence"));
        var delay = C("delay for the sequence),");
        var takeovers = lines.Where(l => l.Contains("taken over from the whole sky")).ToList();
        var real = takeovers.Count(l => l.Contains("real traffic flies"));
        var tooHigh = takeovers.Count(l => System.Text.RegularExpressions.Regex.Match(l, @"([\d.]+) nm out at (\d+) ft") is { Success: true } m
            && double.Parse(m.Groups[2].Value) > double.Parse(m.Groups[1].Value) * 300 + 4000 && double.Parse(m.Groups[1].Value) < 150);
        extra.Sort();
        var res = new List<string>
        {
            $"Self-test {sh.Apt.Icao} (Peak, {sh.Time / 60:0} min replayed offline in {realMin:0} min; landing {string.Join("/", sh.ArrRwys.Select(r => r.Ident))}): " +
            $"{landed.Count} landings, {C(": took off") + C(": airborne")} take-offs; per 10 landings — vectors for spacing {Per(spacing)}, delay vectors {Per(delay)}, " +
            $"break-offs {Per(C("breaking off"))}, go-arounds {Per(C("going around"))}, runway switches {Per(C("for less delay") + C("lands about"))}, real-track moves {Per(C("real track off its STAR"))}, routes refused {Per(C("route refused"))}, loops and unrealistic turns {C("UNREALISTIC")} (goal: none), " +
            $"trombones {Per(C("downwind extended"))}; holds {C("holding for")}, 360s {C("making a 360")}; separation warnings {C("SEPARATION")}; " +
            $"restrictions {met} of {tot} met; landings short of the gap needed {shortGaps}" + (extra.Count > 0 ? $", median {extra[extra.Count / 2]} s beyond it" : "") +
            $"; take-overs {takeovers.Count} ({(takeovers.Count > 0 ? 100 * real / takeovers.Count : 0)}% on real tracks, {C("sequenced: starts")} moved back, {tooHigh} too high); " +
            $"failures {C("failed")}, removed {C("removed after")}; traffic management: {C("Traffic management:") - C("lifted") - C("eased")} restrictions set" + (sh.SlotSummary is { } slotS ? $"; {slotS}" : ""),
        };
        foreach (var l in lines.Where(l => l.Contains("breaking off") || l.Contains("going around") || l.Contains("SEPARATION") || l.Contains("failed")).Take(8))
            res.Add("Self-test   " + l);
        return res;
    }

    /// <summary>The metering delay the whole sky's copy of a scheduled arrival has (0 when none).</summary>
    private double MeterFor(string icao, Laia.Common.Airports.ScheduleLeg l)
    {
        var list = network.ArrivingAt(icao);
        if (!_meterIndex.TryGetValue(icao, out var ix) || !ReferenceEquals(ix.list, list))
        {
            var d = new Dictionary<(string, string, int), NetLeg>();
            foreach (var n in list) d.TryAdd((n.Dep.ToUpperInvariant(), n.Flight, n.DepMin), n);
            _meterIndex[icao] = ix = (list, d);
        }
        return ix.map.TryGetValue((l.Dep.ToUpperInvariant(), l.Flight, l.DepMin), out var leg) ? leg.MeterMin : 0;
    }
    private readonly Dictionary<string, (List<NetLeg> list, Dictionary<(string, string, int), NetLeg> map)> _meterIndex = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The pilots on their way to this airport: the runway they can expect and the minutes until they land.</summary>
    private IEnumerable<(string? rwy, double min)> PilotsInbound(TrafficWorld w)
    {
        if (w.UserArr is { EtaSec: > 0, Rwy: { } ur }) { yield return (ur.Ident, w.UserArr.EtaSec / 60); yield break; }
        foreach (var st in Seats())
        {
            var p = st.Plan ?? (st.ServerPlan ? simBrief.Plan : null);
            if (p?.Destination is not { } d || !d.Equals(w.Apt.Icao, StringComparison.OrdinalIgnoreCase) || st.Sim is not { Connected: true } sim) continue;
            // At the gate or taxiing: a place kept from sign-in, about 25 minutes to get airborne and the flight at 440 kt.
            if (sim.OnGround || sim.GroundSpeed < 200)
            {
                var nm0 = Geo2.DistanceNm(sim.Lat, sim.Lon, w.Apt.Data.Lat, w.Apt.Data.Lon);
                if (nm0 > 30) yield return (w.ArrivalRunwayFor(p.Origin)?.Ident, 25 + nm0 * 1.08 / 440 * 60 + 12);
                continue;
            }
            yield return (w.ExpectedRunway ?? w.ArrivalRunwayFor(p.Origin)?.Ident, Geo2.DistanceNm(sim.Lat, sim.Lon, w.Apt.Data.Lat, w.Apt.Data.Lon) * 1.08 / sim.GroundSpeed * 60 + 6);
        }
    }

    private void MeterArrivals()
    {
        var clock = NetClock;
        foreach (var w in Worlds().ToList())
        {
            if (w.RunwayOnly || w.ArrRwys.Count == 0 || w.Level == TrafficLevel.Off) continue;
            var near = Seats().Where(st => st.Sim is { Connected: true }).Select(st => (st.Sim!.Lat, st.Sim!.Lon)).ToList();
            var (n, total, maxD, held) = ArrivalPlanner.Plan(w, network.ArrivingAt(w.Apt.Icao), clock, PilotsInbound(w).ToList(),
                (lat, lon) => near.Any(q => Geo2.DistanceNm(q.Lat, q.Lon, lat, lon) < 80));
            if (_meterAt - _meterLogAt > 900 && (w == _world || (_world is null && w == _ahead)) && n > 0)
            {
                _meterLogAt = _meterAt;
                log.LogInformation("Arrival plan for {icao}: {n} flights landing in the next 3 hours, each with a time at one of {runways} landing runways — average {avg:0.0} min after the timetable, most {max:0} min; {held} waiting at their gates for a gap (the timetable is only a guide: spacing comes first)",
                    w.Apt.Icao, n, w.ArrRwys.Count, total / n, maxD, held);
            }
        }
    }

    /// <summary>
    /// The wind MSFS gives the user goes into the winds-aloft field as they fly, and every 15 s each airport's traffic
    /// gets the wind at every level over it (user, 17 Nov: LAIA's aircraft and the user in the same air, so the same
    /// airspeed gives the same ground speed).
    /// </summary>
    private void UpdateWinds(AircraftState sim, double now)
    {
        var field = winds.Field;
        var sfc = _world?.Wind ?? new Wind(sim.WindDirection, sim.WindSpeed);
        var sfcElev = _world?.Apt.ElevationFt ?? Math.Max(0, sim.AltitudeFt - sim.AglFt);
        field.AddUserSample(DateTime.UtcNow, sim.Lat, sim.Lon, sim.AltitudeFt, sim.WindDirection, sim.WindSpeed, sfc, sfcElev);
        if (now - _windsAt < 15) return;
        _windsAt = now;
        var known = field.StationCount > 0 || field.SampleCount > 0;
        foreach (var w in Worlds().ToList())
            w.Aloft = known ? field.Profile(DateTime.UtcNow, w.Apt.Data.Lat, w.Apt.Data.Lon, w.Wind, w.Apt.ElevationFt) : null;
        if (now - _windsLogAt > 1800 && _world is { Aloft: { } a } mw)
        {
            _windsLogAt = now;
            string At(double ft) { var x = WindsAloft.FromProfile(a, ft); return $"{ft / 1000:0}k {x.FromDeg:000}/{x.Kt:0}"; }
            log.LogInformation("Winds aloft over {icao}: {w} (surface {sd:000}/{sk:0}; {what}); you: {ud:000}/{uk:0} at {ua:N0} ft",
                mw.Apt.Icao, string.Join(", ", new[] { 3000.0, 6000, 10000, 18000, 24000, 34000, 39000 }.Select(At)), mw.Wind.FromDeg, mw.Wind.Kt,
                field.Describe(DateTime.UtcNow), sim.WindDirection, sim.WindSpeed, sim.AltitudeFt);
        }
    }

    private EnRouteSeparation _sep => _s.Sep;
    private const int QuietSky = 15;
    private bool _quietSky { get => _s.QuietSky; set => _s.QuietSky = value; }
    private int _aroundUser { get => _s.AroundUser; set => _s.AroundUser = value; }
    private HashSet<string> _thinned { get => _s.Thinned; set => _s.Thinned = value; }

    private static string LevelTitle(TrafficLevel l) => l switch { TrafficLevel.RealWorld => "Real world", _ => l.ToString() };

    /// <summary>Why a whole-sky flight isn't drawn in the sim (for the map's details), or null when it is.</summary>
    private string? WhyNotDrawn(Laia.Server.TrafficCore.NetLeg l, double lat, double lon, double altFt)
    {
        if (_drawnLast.Contains(l.Id)) return null;
        var sim = _s.Sim;
        if (sim is null || !sim.Connected) return "MSFS isn't connected";
        if (Level == TrafficLevel.Off) return "traffic is off";
        if (TrafficWorld.IsCargo(l.Airline) || TrafficWorld.IsCargo(l.Operator)) return "cargo (only passenger jets are drawn)";
        if (Perf.For(l.Type).Family == "turboprop") return "turboprop (only passenger jets are drawn)";
        var nm = Geo2.DistanceNm(sim.Lat, sim.Lon, lat, lon);
        if (nm > DrawRadiusNm) return $"{nm:0} nm from you (drawn within {DrawRadiusNm:0} nm)";
        if (altFt < 8000) return "below 8,000 ft, near an airport whose traffic isn't run here";
        var dz = altFt - UserLevelFt(sim);
        if (Math.Abs(dz) > DrawBandFt) return $"{Math.Abs(dz):N0} ft {(dz > 0 ? "above" : "below")} you (drawn within {DrawBandFt:N0} ft)";
        if (_thinned.Contains(l.Id)) return $"thinned out by the {LevelTitle(Level)} level ({_aroundUser} aircraft around you; all are drawn below {QuietSky})";
        return $"not among the nearest {MaxDrawn}, or joining shortly (one a second)";
    }

    /// <summary>A whole-sky flight's altitude as drawn (its schedule's altitude, unless separation changed it).</summary>
    private double NetAlt(Laia.Server.TrafficCore.NetLeg l, double clock, double baseAlt) => _sep.Has(l) ? _sep.Alt(l, clock, baseAlt) : _sepFar.Alt(l, clock, baseAlt);
    private double? NetRate(Laia.Server.TrafficCore.NetLeg l) => _sep.Rate(l) ?? _sepFar.Rate(l);

    /// <summary>
    /// Separation for the rest of the whole sky (plan: "separation everywhere in the whole sky, outside LAIA's own
    /// airports"): every 10 s, every airborne whole-sky flight not near the user nor an airport's, region by region
    /// (4° squares), by the same rules — 5 nm and 1,000 ft, one levelling off or moving 2,000 ft. Logged as a count.
    /// </summary>
    private Task<List<NetPos>>? _farGather;

    /// <summary>
    /// The round's gathering — where every whole-sky flight is — worked out on another core, so the traffic update
    /// doesn't wait for it (user, 14 Dec, NAS: "whole sky 105 ms" in one update every 10 s; agreed: the far sky about
    /// every 10 s, off the main update). The round starts when it's ready.
    /// </summary>
    private void StartFarSky()
    {
        if (_farGather is not null) return;
        var worlds = Worlds().Select(w => (w.Apt.Data.Lat, w.Apt.Data.Lon)).ToList();
        var exclude = new HashSet<string>(Worlds().SelectMany(x => x.Flights).Select(f => f.Reg).Where(r => r.Length > 0), StringComparer.OrdinalIgnoreCase);
        var near = Seats().SelectMany(x => x.Enroute).Select(l => l.Id).ToHashSet();
        // The whole world, pilots or none (Release C, agreed 26 Dec: the always-on world — every flight in the air kept
        // apart 24/7, so the sky is tidy for anyone who connects or opens the map).
        var clock = NetClock;
        _farGather = Task.Run(() => network.Around(clock, 30, -40, 11000, exclude, 30000)
            .Where(p => p.AltFt >= 3000 && !near.Contains(p.Leg.Id) && !worlds.Any(w => Geo2.DistanceNm(p.Lat, p.Lon, w.Lat, w.Lon) < 30))
            .ToList());
    }

    /// <summary>
    /// The gathered round, once ready: taken in a slice at a time (agreed 26 Dec — not all 6,000-odd flights in one update),
    /// then its regions queued for <see cref="StepFarSky"/>. A crowded region is split into four, and again if still
    /// crowded, so no one region takes long (a region is worked through whole, it can't stop half way).
    /// </summary>
    private void FinishFarSky()
    {
        if (_farTake is null)
        {
            if (_farGather is not { IsCompleted: true } g) return;
            _farGather = null;
            if (g.IsFaulted) { log.LogInformation("Whole-sky gathering failed: {msg}", g.Exception?.GetBaseException().Message); return; }
            _farTake = g.Result; _farTakeAt = 0;
            _farRoundMs = 0; _farTiles = 0;
            _farBefore = _sepFar.Limits;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var all = _farTake;
        var end = Math.Min(all.Count, _farTakeAt + 1500);
        for (var i = _farTakeAt; i < end; i++) _sepFar.Adopt(all[i].Leg, _sep);
        _farTakeAt = end;
        var ms = sw.Elapsed.TotalMilliseconds;
        _farRoundMs += ms;
        if (ms > 5) _farSlowWhy.Add($"taking in the round's positions {ms:0} ms ({end} of {all.Count} flights)");
        if (_farTakeAt < all.Count) return;
        _farTake = null;
        sw.Restart();
        foreach (var st in Seats()) foreach (var l in st.Enroute) st.Sep.Adopt(l, _sepFar);
        _farIds = all.Select(p => p.Leg.Id).ToHashSet();
        _farCount = all.Count;
        _farRounds++;
        void Queue(double lat0, double lon0, double size, List<NetPos> pts)
        {
            if (pts.Count < 2) return;
            if (pts.Count > FarRegionMax && size > 1.01)
            {
                var half = size / 2;
                foreach (var q in pts.GroupBy(p => (Math.Floor((p.Lat - lat0) / half), Math.Floor((p.Lon - lon0) / half))))
                    Queue(lat0 + q.Key.Item1 * half, lon0 + q.Key.Item2 * half, half, q.ToList());
                return;
            }
            _farQueue.Enqueue((lat0 + size / 2, lon0 + size / 2, pts.Select(p => p.Leg).ToList()));
        }
        foreach (var tile in all.GroupBy(p => (Math.Floor(p.Lat / 4), Math.Floor(p.Lon / 4))))
            Queue(tile.Key.Item1 * 4, tile.Key.Item2 * 4, 4, tile.ToList());
        var ms2 = sw.Elapsed.TotalMilliseconds;
        _farRoundMs += ms2;
        if (ms2 > 5) _farSlowWhy.Add($"sorting the round into regions {ms2:0} ms");
    }
    /// <summary>The most flights in one whole-sky region before it's split into four (down to 1° across).</summary>
    private const int FarRegionMax = 60;
    private List<NetPos>? _farTake; private int _farTakeAt;
    private int _farRounds;
    private readonly List<string> _farSlowWhy = new();

    /// <summary>
    /// Release D: the other pilots flying (not the one the airports are built around), set at start: the whole sky keeps
    /// clear of them as of the pilot (agreed 27 Dec — pilots in VATSIM mode too: "LAIA still keeps its AI clear of them").
    /// </summary>
    public static Func<List<(string id, string name, double lat, double lon, double hdg, double gs, double altFt, double vs, bool onGround)>>? OtherPilots { get; set; }
    /// <summary>The pilots other than the given seat's (Release D2b: each seat's "other pilots"); with skipSeats, also
    /// those with a live seat of their own (the whole sky leaves the space around a pilot to that pilot's seat).</summary>
    private List<(string id, string name, double lat, double lon, double hdg, double gs, double altFt, double vs, bool onGround)> PilotsBut(Seat? me, bool skipSeats = false)
    {
        if (OtherPilots?.Invoke() is not { Count: > 0 } all) return new();
        var seated = skipSeats ? Seats().Where(x => x.Live).Select(x => x.Id).ToHashSet() : null;
        return all.Where(p => (me is null || p.id != me.Id) && (seated is null || !seated.Contains(p.id))).ToList();
    }
    /// <summary>Release D: every pilot for the map's gold markers and "Who's flying".</summary>
    public static Func<List<object>>? PilotsForMap { get; set; }
    /// <summary>Release D: the message of the day for the users' page (set on the admin page).</summary>
    public static Func<string?>? Motd { get; set; }
    /// <summary>Airports awake now (not the test airport), and whole-sky flights — for the performance report.</summary>
    public int AirportsAwake { get; private set; }
    public int SkyFlights => _farCount;

    private List<EnRouteSeparation.Obstacle> PilotObstacles(double lat, double lon, double withinNm)
    {
        var res = new List<EnRouteSeparation.Obstacle>();
        foreach (var p in PilotsBut(_s))
            if (!p.onGround && Geo2.DistanceNm(lat, lon, p.lat, p.lon) <= withinNm)
                res.Add(new(p.name + " (a pilot)", p.lat, p.lon, p.hdg, p.gs, p.altFt, p.vs, 5));
        return res;
    }

    /// <summary>The whole sky's regions, worked through a few at a time (about <paramref name="budgetMs"/> each update).</summary>
    private void StepFarSky(double budgetMs)
    {
        var pilotsNow = PilotsBut(null, skipSeats: true) is { Count: > 0 } pn ? pn.Where(p => !p.onGround).ToList() : null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (_farQueue.Count > 0 && sw.Elapsed.TotalMilliseconds < budgetMs)
        {
            var (lat, lon, legs) = _farQueue.Dequeue();
            var t0 = sw.Elapsed.TotalMilliseconds;
            var near = pilotsNow is null ? (IReadOnlyList<EnRouteSeparation.Obstacle>)Array.Empty<EnRouteSeparation.Obstacle>()
                : pilotsNow.Where(p => Geo2.DistanceNm(lat, lon, p.lat, p.lon) < 250).Select(p => new EnRouteSeparation.Obstacle(p.name + " (a pilot)", p.lat, p.lon, p.hdg, p.gs, p.altFt, p.vs, 5)).ToList();
            _sepFar.Update(NetClock, lat, lon, legs, near, prune: false);
            var one = sw.Elapsed.TotalMilliseconds - t0;
            if (one > 5) { var lt = _sepFar.LastTiming; _farSlowWhy.Add($"the region at {lat:0.0},{lon:0.0} with {legs.Count} flights {one:0} ms (projecting {lt.projMs:0}, pairs {lt.pairsMs:0}, solving {lt.solveMs:0})"); }
            _farTiles++;
        }
        _farRoundMs += sw.Elapsed.TotalMilliseconds;
        if (_farQueue.Count > 0) return;
        var tp = sw.Elapsed.TotalMilliseconds;
        _sepFar.Prune(_farIds);
        if (sw.Elapsed.TotalMilliseconds - tp > 5) _farSlowWhy.Add($"forgetting flights no longer in the sky {sw.Elapsed.TotalMilliseconds - tp:0} ms");
        _farGiven += _sepFar.Limits - _farBefore;
        if (Environment.TickCount64 / 1000.0 - _farLogAt > 900)
        {
            _farLogAt = Environment.TickCount64 / 1000.0;
            log.LogInformation("Whole sky: {n} flights in the air away from you and the airports; {g} given a level to keep 5 nm / 1,000 ft apart in the last 15 minutes (each round {ms:0} ms of work over {t} regions, spread across the updates)", _farCount, _farGiven, _farRoundMs, _farTiles);
            _farGiven = 0;
        }
    }
    private readonly Queue<(double lat, double lon, List<Laia.Server.TrafficCore.NetLeg> legs)> _farQueue = new();
    private HashSet<string> _farIds = new(); private int _farBefore, _farCount, _farTiles; private double _farRoundMs;
    private double _farSlowLogAt = -9999;
    private readonly EnRouteSeparation _sepFar = new();
    private int _farGiven; private double _farLogAt = -9999, _farAt = -99;

    /// <summary>Separation for the whole-sky flights near the user (see EnRouteSeparation): against each other, the
    /// user and the airports' aircraft.</summary>
    /// <summary>When to clear the user's space after a resume (agreed 27 Dec) — a few seconds on, once their arrival is known.</summary>
    private DateTime? _clearSpaceAt { get => _s.ClearSpaceAt; set => _s.ClearSpaceAt = value; }

    private void SeparateEnRoute(AircraftState sim, List<Laia.Server.TrafficCore.NetLeg> legs)
    {
        var obs = new List<EnRouteSeparation.Obstacle>();
        foreach (var o in PilotObstacles(sim.Lat, sim.Lon, DrawRadiusNm + 60)) obs.Add(o);
        if (!sim.OnGround && !UserIgnored)
            obs.Add(new((UserCallsignOf(sim) is { Length: > 0 } cs ? cs : "your aircraft") + " (you)", sim.Lat, sim.Lon, sim.HeadingTrue, sim.GroundSpeed, UserLevelFt(sim), sim.VerticalSpeed, 6, PlanNow is { CruiseFt: > 5000 } pc0 ? pc0.CruiseFt : double.NaN));
        foreach (var w in Worlds())
            foreach (var f in w.Flights)
            {
                if (f.Done || f.OnGround) continue;
                var (la, lo) = w.Apt.Map.ToLatLon(f.Pos);
                if (Geo2.DistanceNm(sim.Lat, sim.Lon, la, lo) > DrawRadiusNm + 60) continue;
                obs.Add(new($"{f.Callsign} ({w.Apt.Icao})", la, lo, f.Heading, f.Gs, f.AltFt, f.Vs, 5));
            }
        var swE = System.Diagnostics.Stopwatch.StartNew();
        var evs = _sep.Update(NetClock, sim.Lat, sim.Lon, legs, obs);
        if (swE.Elapsed.TotalMilliseconds > 500 && Environment.TickCount64 / 1000.0 - _nearSlowLogAt > 60)
        {
            _nearSlowLogAt = Environment.TickCount64 / 1000.0;
            var t = _sep.LastTiming;
            log.LogInformation("Separation near you took {ms:0} ms: {n} flights and {o} others — projecting {p:0} ms, pairs {q:0} ms, solving {s:0} ms",
                swE.Elapsed.TotalMilliseconds, t.n, obs.Count, t.projMs, t.pairsMs, t.solveMs);
        }
        foreach (var e in evs)
        {
            if (_drawnLast.Contains(e.Leg.Id) || e.Who.Contains("(you)") || e.Text.Contains("(you)"))
                log.LogInformation("En route: {cs} {what}{who}", e.Leg.Callsign, e.Text, e.Who.Length > 0 ? " for " + e.Who : "");
            if (NetworkModel.At(e.Leg, NetClock) is { } ep && Geo2.DistanceNm(sim.Lat, sim.Lon, ep.Lat, ep.Lon) < 60)
                TrackRecorder.Instance.EnRouteEvent(e.Leg.Callsign, ep.Lat, ep.Lon, NetAlt(e.Leg, NetClock, ep.AltFt), $"{e.Text}{(e.Who.Length > 0 ? $" for {e.Who}" : "")}");
        }
        // Recorded for the replay: the user and the traffic between airports within 60 nm (user, 24 Nov).
        if (!sim.OnGround)
        {
            var rows = new List<object[]>
            {
                new object[] { (UserCallsignOf(sim) ?? "you") + " (you)", "", "user", Math.Round(sim.Lat, 5), Math.Round(sim.Lon, 5), Math.Round(UserLevelFt(sim)), Math.Round(sim.GroundSpeed), Math.Round(sim.HeadingTrue), "air", "", 0, "" },
            };
            foreach (var l in legs)
            {
                if (NetworkModel.At(l, NetClock) is not { } p || Geo2.DistanceNm(sim.Lat, sim.Lon, p.Lat, p.Lon) > 60) continue;
                rows.Add(new object[] { l.Callsign, l.Type, "enroute", Math.Round(p.Lat, 5), Math.Round(p.Lon, 5), Math.Round(NetAlt(l, NetClock, p.AltFt)), Math.Round(p.GsKt + l.SpdKt), Math.Round(p.Heading), p.Phase, "", 0, _sep.Why(l) ?? "" });
            }
            TrackRecorder.Instance.EnRoute(rows);
        }
    }

    private double _nearSlowLogAt = -9999, _enrSlowLogAt = -9999;
    private string? UserCallsignOf(AircraftState sim) => _world?.UserCallsign is { Length: > 0 } c ? c : PlanNow?.Callsign;

    /// <summary>
    /// The airline code LAIA Sim picks the livery by: the one a livery was found for when the flight was kept — the
    /// operator's own (JZA, EDV, JIA) if installed, else its brand's (Air Canada for Jazz, Delta for Endeavor, American for
    /// PSA). LAIA Sim had been given only the operator, found nothing, and drew any airline's livery of the type (5 Dec,
    /// CYWG: Jazz, Endeavor and PSA CRJ-900s all in SAS colours).
    /// </summary>
    private readonly Dictionary<string, DateTime> _handedOut = new();
    private readonly Dictionary<string, DateTime> _flownOut = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dupKept = new(StringComparer.OrdinalIgnoreCase);

    // Since 9 Dec LAIA Sim is given the operator and the brand as they are and picks by both (brand first for an operator
    // flying for another airline — SkyWest's Alaska E175 had been drawn for every SkyWest flight).
    private string LiveryAirline(string op, string? brand, string type)
    {
        brand ??= "";
        if (DateTime.UtcNow - _liveryAt > TimeSpan.FromMinutes(5)) { _liveryPick.Clear(); _liveryAt = DateTime.UtcNow; }   // a new catalog
        return _liveryPick.GetOrAdd((op, brand, type), k =>
            k.op.Length > 0 && source.HasLivery(k.op, k.type) ? k.op
            : k.brand.Length > 0 && source.HasLivery(k.brand, k.type) ? k.brand
            : k.op.Length > 0 ? k.op : k.brand);
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string op, string brand, string type), string> _liveryPick = new();
    /// <summary>The one of operator and brand that LiveryAirline didn't pick (empty when they're the same).</summary>
    private string OtherLivery(string op, string? brand, string type)
    {
        var pick = LiveryAirline(op, brand, type);
        var other = pick == op ? brand ?? "" : op;
        return other == pick ? "" : other;
    }
    private DateTime _liveryAt = DateTime.UtcNow;

    private TrafficAircraft? EnRouteAircraft(Laia.Server.TrafficCore.NetLeg l, double clock)
    {
        if (NetworkModel.At(l, clock) is not { } p) return null;
        var vs = NetworkModel.At(l, clock + 0.25) is { } q ? (q.AltFt - p.AltFt) * 4 : 0;
        if (NetRate(l) is { } r) { vs = r; p = p with { AltFt = NetAlt(l, clock, p.AltFt) }; }
        var gs = p.GsKt + l.SpdKt;
        return new TrafficAircraft
        {
            Id = l.Id, Callsign = l.Callsign, Airline = l.Operator.Length > 0 ? l.Operator : l.Airline, Brand = l.Airline.Equals(l.Operator, StringComparison.OrdinalIgnoreCase) ? "" : l.Airline, Type = l.Type, Model = l.Title,
            Lat = p.Lat, Lon = p.Lon, AltFt = p.AltFt + FlCorrection(p.AltFt), AglFt = p.AltFt, OnGround = false, TimeMs = _stampMs, Heading = p.Heading,
            Pitch = Math.Clamp(2.5 + Math.Atan2(vs / 60, Math.Max(gs, 120) * 1.688) * 180 / Math.PI, -3, 12), Bank = 0,
            GroundSpeed = gs, VerticalSpeed = vs, GearDown = false, Phase = p.Phase,
            Lights = 1 | 2 | 4 | 32 | (p.AltFt < 10000 ? 8 : 0),
        };
    }
    private double _drawBudget { get => _s.DrawBudget; set => _s.DrawBudget = value; }
    private DateTime _drawBudgetAt { get => _s.DrawBudgetAt; set => _s.DrawBudgetAt = value; }

    private double _othersAt = -99;

    /// <summary>
    /// Each airport's airborne traffic shown to the others (in their own frame), so they keep clear of each other:
    /// MCO's departures level under MLB's arrivals, MLB's arrivals stay above MCO's traffic, and losses between
    /// airports are logged (user, 13 Nov).
    /// </summary>
    private void ShareTraffic()
    {
        var worlds = Worlds().ToList();
        var mains = Seats().Select(x => x.World).Where(x => x is not null).ToHashSet();
        foreach (var w in worlds)
        {
            var list = new List<TrafficWorld.Foreign>();
            foreach (var o in worlds)
            {
                if (o == w) continue;
                foreach (var f in o.Flights)
                {
                    if (f.Done || f.OnGround) continue;
                    var (la, lo) = o.Apt.Map.ToLatLon(f.Pos);
                    if (Geo2.DistanceNm(la, lo, w.Apt.Data.Lat, w.Apt.Data.Lon) > 80) continue;
                    list.Add(new TrafficWorld.Foreign(f.Callsign, o.Apt.Icao, f.Kind, w.Apt.Map.ToXY(la, lo), f.AltFt, f.Vs, f.Gs, f.Heading, f.Phase, mains.Contains(o)));
                }
            }
            // The whole-sky flights near the user too: the airports' departures stop their climbs below them and the
            // arrivals their descents above (user, 15 Nov: separation for all traffic, not only the user).
            var clock = NetClock;
            foreach (var l in Seats().SelectMany(x => x.Enroute).DistinctBy(x => x.Id))
            {
                if (NetworkModel.At(l, clock) is not { } p) continue;
                if (Geo2.DistanceNm(p.Lat, p.Lon, w.Apt.Data.Lat, w.Apt.Data.Lon) > 80) continue;
                var a = NetAlt(l, clock, p.AltFt);
                var vs = NetRate(l) ?? (NetworkModel.At(l, clock + 0.25) is { } q ? (q.AltFt - p.AltFt) * 4 : 0);
                list.Add(new TrafficWorld.Foreign(l.Callsign, "en route", vs < -300 ? "arrival" : "departure", w.Apt.Map.ToXY(p.Lat, p.Lon), a, vs, p.GsKt, p.Heading, p.Phase, true));
            }
            // The other pilots flying (Release D, agreed 27 Dec: "AI kept clear of every pilot at the airports too"): this
            // airport's climbs stop below them, its descents above, its take-offs wait — as for any other airport's traffic.
            if (PilotsBut(OwnerOf(w)) is { Count: > 0 } ops)
                foreach (var op in ops)
                {
                    if (op.onGround || Geo2.DistanceNm(op.lat, op.lon, w.Apt.Data.Lat, w.Apt.Data.Lon) > 80) continue;
                    list.Add(new TrafficWorld.Foreign(op.name, "pilot", "pilot", w.Apt.Map.ToXY(op.lat, op.lon), op.altFt, op.vs, op.gs, op.hdg, "pilot", false));
                }
            w.Others = list;
            // The other airports' landing runways in use (in this airport's frame), within 40 nm: the approach here is
            // picked to keep clear of their finals when the ATIS doesn't name one (LGA's RNAV X or Y 31 by JFK's flow).
            var finals = new List<(V2 thr, double hdg, string who)>();
            foreach (var o in worlds)
            {
                if (o == w || o.ArrRwys.Count == 0) continue;
                if (Geo2.DistanceNm(o.Apt.Data.Lat, o.Apt.Data.Lon, w.Apt.Data.Lat, w.Apt.Data.Lon) > 40) continue;
                foreach (var r in o.ArrRwys)
                {
                    var (la, lo) = o.Apt.Map.ToLatLon(r.Threshold);
                    finals.Add((w.Apt.Map.ToXY(la, lo), r.Heading, $"{o.Apt.Icao} {r.Ident}"));
                }
            }
            w.NeighbourFinals = finals;
            // The other airports LAIA runs nearby, for the floors real arrivals keep near them (user, 24 Dec, CSN699 over LGA).
            w.NearFields = worlds.Where(o => o != w && o != _testWorld && o.Apt.Icao != w.Apt.Icao
                    && Geo2.DistanceNm(o.Apt.Data.Lat, o.Apt.Data.Lon, w.Apt.Data.Lat, w.Apt.Data.Lon) <= 40)
                .DistinctBy(o => o.Apt.Icao).Select(o => (o.Apt.Icao, o.Apt.Data.Lat, o.Apt.Data.Lon, w.Apt.Map.ToXY(o.Apt.Data.Lat, o.Apt.Data.Lon))).ToList();
        }
    }

    private readonly HashSet<TrafficWorld> _recorded = new();

    private readonly Dictionary<string, TrafficWorld> _shapeWorlds = new();

    private DateTime _lastRecordedCheck = DateTime.UtcNow.AddMinutes(-15);   // the first look 5 minutes in

    /// <summary>Every airport running: every pilot's (each once — two pilots at one airport share it), the test one, and
    /// those retiring.</summary>
    private IEnumerable<TrafficWorld> Worlds()
    {
        var seen = new HashSet<TrafficWorld>();
        foreach (var st in Seats())
            foreach (var w in st.OwnWorlds())
                if (seen.Add(w)) yield return w;
        if (_testWorld is not null && seen.Add(_testWorld)) yield return _testWorld;
        foreach (var w in _retiring) if (seen.Add(w)) yield return w;
    }

    /// <summary>The seat whose pilot an airport is run for (the first to have it): its pilot is the airport's "you".</summary>
    private Seat? OwnerOf(TrafficWorld w)
    {
        Seat? first = null;
        foreach (var st in Seats())
            if (st.OwnWorlds().Contains(w)) { if (st.Live) return st; first ??= st; }
        return first;   // a connected pilot first: one who has gone leaves the airport to the other
    }

    /// <summary>An airport another pilot's seat already runs (shared rather than started twice — "one airport, one owner").</summary>
    private TrafficWorld? RunningElsewhere(string icao) =>
        Seats().Where(st => st != _s).SelectMany(st => st.OwnWorlds()).FirstOrDefault(w => w.Apt.Icao.Equals(icao, StringComparison.OrdinalIgnoreCase));

    /// <summary>Still in use by another pilot's seat (so not to be stopped when this one lets go of it).</summary>
    private bool UsedElsewhere(TrafficWorld w) => Seats().Any(st => st != _s && st.OwnWorlds().Contains(w));

    /// <summary>The preparation of an airport another pilot's seat started (shared with it).</summary>
    private Prep? PrepOf(TrafficWorld w) => Seats().Select(st => st.World == w ? st.Prep : st.Ahead == w ? st.AheadPrep : null).FirstOrDefault(x => x is not null);
    /// <summary>" for <callsign>" in log lines once more than one pilot flies.</summary>
    private string Who => _others.Count == 0 ? "" : $" (for {(_s.Name.Length > 0 ? _s.Name : "a pilot")})";

    /// <summary>The current pilot's flight plan: their own (from their LAIA Sim's SimBrief username), else World's one setting.</summary>
    private FlightPlan? PlanNow => _s.Plan ?? (_s.ServerPlan ? simBrief.Plan : null);

    private long _clockSetMs;

    // ------------------------------------------------------------------ paused in the air

    /// <summary>
    /// A pilot paused in the air (user, 24 Dec: paused two hours on the KFLL downwind, LAIA kept him number 1 — some 40
    /// arrivals stretched out behind him to 29 nm, two flew over him, 11 go-arounds and 10 break-offs). Not moving in the air
    /// for 15 s: ignored completely — out of the landing order, no separation from them, traffic flies through where they
    /// sit. "Ready to resume" in LAIA Sim: they're fitted back in as a new arrival from where they are, the traffic near
    /// them kept clear by the usual separation, and told when to unpause (10–30 s). Moving again without it: back in at once.
    /// </summary>
    private enum PauseState { None, Paused, Preparing, Ready }
    private PauseState _pause { get => _s.Pause; set => _s.Pause = value; }
    private (double lat, double lon)? _stillAnchor { get => _s.StillAnchor; set => _s.StillAnchor = value; }
    private DateTime _stillSince { get => _s.StillSince; set => _s.StillSince = value; }
    private DateTime _pauseStepAt { get => _s.PauseStepAt; set => _s.PauseStepAt = value; }
    private long _resumeHandledMs { get => _s.ResumeHandledMs; set => _s.ResumeHandledMs = value; }
    private DateTime? _pauseArmedAt { get => _s.PauseArmedAt; set => _s.PauseArmedAt = value; }
    private bool UserIgnored => _pause == PauseState.Paused;

    private void UpdatePause(AircraftState sim)
    {
        var now = DateTime.UtcNow;
        var airborne = !sim.OnGround && sim.AglFt > 50;
        var moved = _stillAnchor is not { } an || Geo2.DistanceNm(an.lat, an.lon, sim.Lat, sim.Lon) * 1852 > 50;
        if (moved) { _stillAnchor = (sim.Lat, sim.Lon); _stillSince = now; }
        var still = airborne && now - _stillSince >= TimeSpan.FromSeconds(15);
        // Watched only once traffic is on and the user has been flying a minute (user, 24 Dec: "paused" at 20:19:59 while
        // he was updating LAIA — LAIA Sim restarting, the position frozen — before traffic was even on).
        if (!_active || !airborne) _pauseArmedAt = null;
        else if (moved && _pauseArmedAt is null) _pauseArmedAt = now;
        var armed = _pauseArmedAt is { } pa && now - pa >= TimeSpan.FromSeconds(60);
        if (sim.ResumeRequestMs <= _resumeHandledMs) { }
        else if (_pause == PauseState.Paused)
        {
            _resumeHandledMs = sim.ResumeRequestMs;
            _pause = PauseState.Preparing; _pauseStepAt = now;
            log.LogInformation("{cs} (you): Ready to resume pressed — fitting you back in from where you are", UserCallsignOf(sim) ?? "you");
        }
        else _resumeHandledMs = sim.ResumeRequestMs;
        switch (_pause)
        {
            case PauseState.None:
                if (still && armed) { _pause = PauseState.Paused; _pauseStepAt = now; log.LogInformation("{cs} (you): paused in the air (not moving for 15 s) — out of the landing order; the traffic ignores you until you resume", UserCallsignOf(sim) ?? "you"); }
                break;
            case PauseState.Paused:
                if (moved || !airborne) { _pause = PauseState.None; _clearSpaceAt = DateTime.UtcNow.AddSeconds(4); log.LogInformation("{cs} (you): moving again without Ready to resume — fitted back in now; traffic inside your space is placed again behind you", UserCallsignOf(sim) ?? "you"); }
                break;
            case PauseState.Preparing:
            case PauseState.Ready:
                if (moved || !airborne)
                {
                    log.LogInformation("{cs} (you): unpaused — carrying on", UserCallsignOf(sim) ?? "you");
                    _pause = PauseState.None; _clearSpaceAt = DateTime.UtcNow.AddSeconds(4); break;
                }
                if (_pause == PauseState.Preparing)
                {
                    var el = (now - _pauseStepAt).TotalSeconds;
                    var close = UserCloseTraffic(sim);
                    if (el >= 10 && close == 0 || el >= 30)
                    {
                        _pause = PauseState.Ready; _pauseStepAt = now;
                        log.LogInformation("{cs} (you): ready — unpause when you like ({n} aircraft within 3 nm and 1,000 ft)", UserCallsignOf(sim) ?? "you", close);
                    }
                }
                // Ready but still paused after 3 minutes: out again, so the traffic doesn't pile up behind.
                else if (now - _pauseStepAt > TimeSpan.FromMinutes(3) && still)
                {
                    _pause = PauseState.Paused; _pauseStepAt = now;
                    log.LogInformation("{cs} (you): still paused 3 minutes after getting ready — out of the landing order again", UserCallsignOf(sim) ?? "you");
                }
                break;
        }
    }

    /// <summary>LAIA's airborne aircraft within 3 nm and 1,000 ft of the user.</summary>
    private int UserCloseTraffic(AircraftState sim)
    {
        var n = 0; var lvl = UserLevelFt(sim);
        foreach (var w in Worlds())
            foreach (var f in w.Flights)
            {
                if (f.Done || f.OnGround || Math.Abs(f.AltFt - lvl) >= 1000) continue;
                var (la, lo) = w.Apt.Map.ToLatLon(f.Pos);
                if (Geo2.DistanceNm(sim.Lat, sim.Lon, la, lo) < 3) n++;
            }
        return n;
    }

    private Laia.Common.SimConnect.NoticeDto? PauseNotice() => _pause switch
    {
        PauseState.Paused => new() { Id = "pause", Text = "Paused — you're out of the landing sequence and the traffic ignores you. Press Ready to resume when you're coming back.", Action = "resume" },
        PauseState.Preparing => new() { Id = "pause", Text = "Getting the traffic ready for you — stay paused a moment." },
        PauseState.Ready => new() { Id = "pause", Text = "Ready — unpause when you like.", Clear = true },
        _ => null,
    };
    private Task? _routesTask;
    private DateTime _simClockLogged = DateTime.MinValue;
    /// <summary>Logs (at most every 30 minutes) when the sim's clock is set more than 5 minutes from real time: the traffic
    /// stays on real time, as in LAIA World it's shared by everyone.</summary>
    private void NoteSimClock(double simWeekMin)
    {
        var d = ((simWeekMin - WeekMinuteNow()) % 10080 + 10080 + 5040) % 10080 - 5040;
        if (Math.Abs(d) <= 5 || DateTime.UtcNow - _simClockLogged < TimeSpan.FromMinutes(30)) return;
        _simClockLogged = DateTime.UtcNow;
        log.LogInformation("Your sim's clock is {d:0} min {dir} real time: the traffic follows real time (the server's clock), not the sim's", Math.Abs(d), d > 0 ? "ahead of" : "behind");
    }

    /// <summary>The week's minute at the moment the positions are stamped with. Between airports the clock had been read after the update's work, up to 100 ms
    /// later on the one a second with more of it, so every cruise aircraft hitched once a second (1 Jan).</summary>
    private static double WeekMinuteAt(long unixMs) => WeekMinute(DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime);
    private static double WeekMinuteNow() => WeekMinute(DateTime.UtcNow);
    private static double WeekMinute(DateTime n)
    {
        return (((int)n.DayOfWeek + 6) % 7) * 1440 + n.TimeOfDay.TotalMinutes;
    }

    private TrafficAircraft ToAircraft(TrafficWorld w, Flight f)
    {
        var (lat, lon) = w.Apt.Map.ToLatLon(f.Pos);
        var ground = f.Rwy is not null && f.OnRunway >= 0 ? f.Rwy.ElevationFt : w.Apt.ElevationFt;
        if (!f.OnGround && f.Rwy is not null && (f.Phase is "final" or "flare" or "climbing" or "takeoff roll")) ground = f.Rwy.ElevationFt;
        return new TrafficAircraft
        {
            Id = f.Id, Callsign = f.Callsign, Airline = f.Airline.Length > 0 ? f.Airline : f.Brand ?? "", Brand = f.Brand is { Length: > 0 } fb && !fb.Equals(f.Airline, StringComparison.OrdinalIgnoreCase) ? fb : "", Type = f.Type, Model = f.Title, Lat = lat, Lon = lon, AltFt = f.AltFt,
            AglFt = f.OnGround ? 0 : Math.Max(0, f.AltFt - ground), OnGround = f.OnGround, TimeMs = _stampMs, Heading = f.Heading,
            Pitch = f.Pitch, Bank = f.Bank, GroundSpeed = f.Gs, VerticalSpeed = f.Vs, GearDown = f.Gear, Phase = f.Phase, Lights = w.ShownLights(f),
        };
    }

    // ------------------------------------------------------------------ the live map (control page)


    /// <summary>Everything the live map shows: the user, every simulated flight (drawn in the sim or not), runways in use.</summary>
    /// <summary>The destination ahead in a line: ready (runways, approach, the runway to expect, flights running) or what it's
    /// still waiting on; null without one. On the control page and (user, 25 Dec) on the map, the pilots' page.</summary>
    private string? DestinationLine() => _ahead is { } ah ? $"{ah.Apt.Icao} {ah.Apt.Name}: " + (_aheadPrep is { Ready: true } ? $"ready — landing {string.Join(", ", ah.ArrRwys.Select(e => e.Ident).DefaultIfEmpty(ah.ArrRwy?.Ident ?? "?"))}{(ah.ApproachInUse is { Length: > 0 } aa ? $" ({aa})" : "")}{(ah.ExpectedRunway is { } er ? $"; expect runway {er}, {ah.ExpectedApproach}" : "")}; {ah.Flights.Count(f => !f.Done && f.Kind != "parked")} flights running ahead of you"
                    : _aheadPrep is { } ap ? "preparing (" + string.Join("; ", ap.Items.Where(i => !i.done).Select(i => i.item)) + ")" : "preparing") : null;

    /// <summary>
    /// The map's colours (user, 26 Dec): how each aircraft relates to the pilot's field — the one they're at or climbing out
    /// of, then their destination. "field": at, to or from it; "sat": to or from one of its satellite fields; "ahead": the
    /// one aircraft directly ahead of the pilot (traffic to follow); "": the rest.
    /// </summary>
    private (string? field, HashSet<string> sats, string? ahead) MapRelations(bool onGround)
    {
        var org = PlanNow?.Origin; var dest = PlanNow?.Destination;
        var w = _world;
        string? field = onGround || (w is not null && org is { Length: > 0 } && w.Apt.Icao.Equals(org, StringComparison.OrdinalIgnoreCase))
            ? w?.Apt.Icao : dest is { Length: > 0 } ? dest : w?.Apt.Icao;
        var fw = Worlds().FirstOrDefault(x => field is not null && x.Apt.Icao.Equals(field, StringComparison.OrdinalIgnoreCase) && x.ClockOwner is null);
        var sats = new HashSet<string>(Worlds().Where(x => fw is not null && x.ClockOwner == fw && x != fw).Select(x => x.Apt.Icao), StringComparer.OrdinalIgnoreCase);
        if (fw is not null && fw == _ahead) foreach (var i in _aheadNeighbourWant) sats.Add(i);
        if (fw is not null && fw == _world) foreach (var i in _neighbourWant) sats.Add(i);
        var ahead = fw?.UserArr?.LeaderCs is { Length: > 0 } lc ? lc : fw?.Sequence?.AheadCallsign;
        return (field, sats, ahead);
    }
    private static string Rel((string? field, HashSet<string> sats, string? ahead) r, string cs, params string?[] ends)
    {
        if (r.ahead is not null && cs == r.ahead) return "ahead";
        if (r.field is not null && ends.Any(e => e is not null && e.Equals(r.field, StringComparison.OrdinalIgnoreCase))) return "field";
        if (ends.Any(e => e is not null && r.sats.Contains(e))) return "sat";
        return "";
    }

    private static double[] LL(TrafficWorld w, V2 p) { var (a, o) = w.Apt.Map.ToLatLon(p); return new[] { Math.Round(a, 5), Math.Round(o, 5) }; }

    public object MapData(bool withSky = false)
    {
        var sim = _s.Sim;
        var live = sim is not null && sim.Connected && DateTime.UtcNow - _s.SimAt < TimeSpan.FromSeconds(30);
        lock (_gate)
        {
            var w = _world;
            var rel = MapRelations(sim?.OnGround ?? true);
            var flights = new List<object>();
            var drawnIds = DrawnIds(forMap: true);
            foreach (var wd in Worlds())
                foreach (var f in wd.Flights)
                {
                    if (f.Done) continue;
                    var (lat, lon) = wd.Apt.Map.ToLatLon(f.Pos);
                    var drawn = drawnIds is null || drawnIds.Contains(OutId(f));
                    // Sequences only at the pilots' own fields (user, 24 Dec: "the live map shows the sequence for the
                    // satellite airports … just the sequences for the fields the users are flying into"): neighbours'
                    // aircraft are shown with no landing or departure number, slot or metering.
                    var own = wd == _world || wd == _ahead;
                    flights.Add(new
                    {
                        id = f.Id, cs = f.Callsign, type = f.Type, airline = f.Airline, kind = f.Kind, phase = f.Phase,
                        lat = Math.Round(lat, 6), lon = Math.Round(lon, 6), alt = Math.Round(f.AltFt), gs = Math.Round(f.Gs), ias = Math.Round(f.Ias),
                        hdg = Math.Round(f.Heading), drawn, ground = f.OnGround, runway = f.Rwy?.Ident, route = f.Route, gate = f.Spot?.Label,
                        other = f.Other, reg = f.Reg, wake = f.Wake.ToString(), title = f.Title,
                        eta = own && f.Kind == "arrival" && !f.OnGround && !double.IsNaN(f.EtaSec) ? Math.Round(Math.Max(0, f.EtaSec - (wd.Time - f.EtaAt))) : (double?)null,
                        // A landing number only in the landing sequence (~40 nm / 8,000 ft); before it, metering (user,
                        // 10 Dec: far-out aircraft showed a landing number long before the sequence).
                        seq = own && f.Kind == "arrival" && !f.OnGround && f.InSeq ? f.Seq : 0,
                        meter = own && f.Kind == "arrival" && !f.OnGround && !f.InSeq && f.Delay > 30 ? Math.Round(f.Delay / 60, 1) : (double?)null,
                        depSeq = own && f.Kind == "departure" && f.OnGround ? f.DepSeq : 0,
                        mgr = own && f.Kind == "arrival" && !f.OnGround && f.Mgr.Length > 0 ? f.Mgr : null,
                        slotdev = own && f.Kind == "arrival" && !f.OnGround && !double.IsNaN(f.SlotDev) ? Math.Round(f.SlotDev) : (double?)null,
                        gapnm = own && f.Kind == "arrival" && !f.OnGround && !double.IsNaN(f.GapNm) ? Math.Round(f.GapNm, 1) : (double?)null,
                        dth = f.Kind == "arrival" && !f.OnGround ? Math.Round((f.ThrS - f.S) / Geo2.MPerNm, 1) : (double?)null,
                        fixes = own && f.Kind == "arrival" && !f.OnGround && f.FixEtas.Count > 0
                            ? f.FixEtas.Take(4).Select(x => new { fix = x.Fix, eta = Math.Round(Math.Max(0, x.At - wd.Time)) }).ToList() : null,
                        etd = own && f.Kind == "departure" && f.OnGround && !double.IsNaN(f.TakeoffAt) && f.Phase != "takeoff roll" ? Math.Round(Math.Max(0, f.TakeoffAt - wd.Time)) : (double?)null,
                        rel = Rel(rel, f.Callsign, wd.Apt.Icao, f.Other),
                        // The controller tools (user, 31 Dec): slot marker, J-ring, ATPA cone.
                        slot = own && wd.SlotMarker(f) is { } sm ? LL(wd, sm) : null,
                        jring = own && f.Kind == "arrival" && !f.OnGround && !double.IsNaN(f.JRingNm) ? new { at = LL(wd, f.JRingPos), nm = Math.Round(f.JRingNm, 1), shortBy = Math.Round(f.JRingShortNm, 1) } : null,
                        atpa = own && f.Kind == "arrival" && !f.OnGround && f.AtpaState.Length > 0 ? new { need = Math.Round(f.AtpaNeedNm, 1), gap = Math.Round(f.AtpaGapNm, 1), state = f.AtpaState } : null,
                    });
                }
            // The aircraft in cruise drawn in the pilot's sim, every second at the positions actually drawn (user, 25 Dec:
            // "map updates of aircraft really close to me jumped around" — they came only with the whole sky, every 20 s,
            // at their timetable positions).
            if (drawnIds is not null)
            {
                var clock = _world is null ? WeekMinuteAt(_stampMs) : NetClock + (_stampMs - _clockSetMs) / 60000.0;
                foreach (var l in _enroute)
                {
                    if (!drawnIds.Contains(l.Id) || EnRouteAircraft(l, clock) is not { } a) continue;
                    flights.Add(new
                    {
                        id = l.Id, cs = l.Callsign, type = l.Type, airline = a.Airline, kind = "enroute", phase = a.Phase,
                        lat = Math.Round(a.Lat, 6), lon = Math.Round(a.Lon, 6), alt = Math.Round(a.AglFt), gs = Math.Round(a.GroundSpeed), ias = 0.0,
                        hdg = Math.Round(a.Heading), drawn = true, ground = false, runway = (string?)null, route = $"{l.Dep}–{l.Arr}", gate = (string?)null,
                        other = l.Arr, reg = l.Reg, wake = "", title = l.Title,
                        eta = (double?)null, seq = 0, meter = (double?)null, depSeq = 0, mgr = _sep.Why(l), slotdev = (double?)null, gapnm = (double?)null,
                        dth = (double?)null, fixes = (object?)null, etd = (double?)null,
                        rel = Rel(rel, l.Callsign, l.Dep, l.Arr),
                    });
                }
            }
            object? runways = null;
            if (w is not null)
            {
                var ends = new List<object>();
                foreach (var e in w.Apt.Ends)
                {
                    bool L(TrafficCore.RunwayEnd x) => x == w.ArrRwy || w.ArrRwys.Contains(x);
                    bool D(TrafficCore.RunwayEnd x) => x == w.DepRwy || w.DepRwys.Contains(x);
                    var use = L(e) && D(e) ? "landing and departing" : L(e) ? "landing" : D(e) ? "departing" : null;
                    var (tla, tlo) = w.Apt.Map.ToLatLon(e.Threshold);
                    var (ela, elo) = w.Apt.Map.ToLatLon(e.FarEnd);
                    ends.Add(new { ident = e.Ident, use, thr = new[] { tla, tlo }, end = new[] { ela, elo } });
                }
                runways = ends;
            }
            return new
            {
                airport = w is null ? null : new { icao = w.Apt.Icao, name = w.Apt.Name, lat = w.Apt.Map.ToLatLon(new V2(0, 0)).lat, lon = w.Apt.Map.ToLatLon(new V2(0, 0)).lon },
                user = live ? new { lat = sim!.Lat, lon = sim.Lon, hdg = Math.Round(sim.HeadingTrue), alt = Math.Round(sim.AltitudeFt), gs = Math.Round(sim.GroundSpeed), ground = sim.OnGround, callsign = sim.AtcId } : null,
                userLands = Worlds().Where(x => (x == _world || x == _ahead) && x.UserArr is { } ua && ua.EtaSec > 0 && ua.Rwy is not null)
                    .Select(x => new { eta = Math.Round(x.UserArr!.EtaSec), runway = x.UserArr.Rwy!.Ident }).FirstOrDefault(),
                // The pilot as LAIA sees him (user, 31 Dec): track, trend line, expected way in, who he follows.
                userTag = Worlds().Where(x => x == _ahead || x == _world).OrderByDescending(x => x.UserArr is not null).Select(x => x.UserTag() is not { } g ? null : (object)new
                {
                    track = Math.Round(g.track), trend = g.trend.Select(q => LL(x, q)).ToList(), way = g.way.Select(q => LL(x, q)).ToList(), g.how,
                    miles = double.IsNaN(g.miles) ? (double?)null : Math.Round(g.miles, 1), eta = double.IsNaN(g.etaSec) ? (double?)null : Math.Round(g.etaSec),
                    g.follow, followNm = double.IsNaN(g.followNm) ? (double?)null : Math.Round(g.followNm, 1), closing = double.IsNaN(g.closingKt) ? (double?)null : Math.Round(g.closingKt),
                    runway = x.UserArr?.Rwy?.Ident,
                }).FirstOrDefault(g => g is not null),
                userTaxi = w?.UserTaxi is { } ut ? new { pts = ut.pts, text = ut.text } : null,
                drawRadiusNm = DrawRadiusNm,
                level = LevelName,
                peak = w?.PeakInfo,
                approach = w?.ApproachInUse,
                runways,
                destination = DestinationLine(),
                flights,
                net = withSky ? NetFlightsCached(w, live ? sim!.Lat : (double?)null, live ? sim!.Lon : null) : null,
                netStatus = network.Status,
                pilots = PilotsForMap?.Invoke(),
                motd = Motd?.Invoke() is { Length: > 0 } motd ? motd : null,
                version = state.Version,
            };
        }
    }

    private const double NetRadiusNm = 400;
    private double _pilotSeenAt { get => _s.PilotSeenAt; set => _s.PilotSeenAt = value; }
    /// <summary>The map's view (centre and radius) when nobody is flying: the whole sky shown where the map is looking.</summary>
    public (double lat, double lon, double nm)? MapView { get; set; }
    private (DateTime at, List<object> list)? _netCache;
    private string _netKey = "";

    /// <summary>The map's whole-sky layer, worked out at most every 15 s (user, 14 Dec: "the whole sky traffic isn't really
    /// near the user, maybe we can lower the refresh rate on that"; on the NAS each map refresh packed up to 1,500
    /// flights inside the traffic lock).</summary>
    private List<object> NetFlightsCached(TrafficWorld? w, double? lat, double? lon)
    {
        var key = lat is null && w is null && MapView is { } mv ? $"{mv.lat:0.0},{mv.lon:0.0},{mv.nm:0}" : "";
        if (_netCache is { } c && DateTime.UtcNow - c.at < TimeSpan.FromSeconds(15) && key == _netKey) return c.list;
        var list = NetFlights(w, lat, lon);
        _netCache = (DateTime.UtcNow, list); _netKey = key;
        return list;
    }

    /// <summary>The rest of the sky: scheduled flights flying logically (not drawn in the sim), around the user or the airport.</summary>
    private List<object> NetFlights(TrafficWorld? w, double? lat, double? lon)
    {
        var list = new List<object>();
        double clat, clon;
        var radius = NetRadiusNm;
        if (lat is not null) { clat = lat.Value; clon = lon!.Value; }
        else if (w is not null) (clat, clon) = w.Apt.Map.ToLatLon(new V2(0, 0));
        // Nobody flying (Release C): where the map is looking, up to 1,500 nm across (the US by default).
        else if (MapView is { } mv) { (clat, clon) = (mv.lat, mv.lon); radius = Math.Clamp(mv.nm, 50, 1500); }
        else { (clat, clon) = (39, -97); radius = 1500; }
        // Flights the detailed traffic is flying (handed over, or at and around the airport) aren't shown twice.
        var exclude = new HashSet<string>(Worlds().SelectMany(x => x.Flights).Select(f => f.Reg).Where(r => r.Length > 0), StringComparer.OrdinalIgnoreCase);
        var clock = w?.ScheduleClock ?? WeekMinuteNow();
        var worlds = Worlds().ToList();
        var rel = MapRelations(_s.Sim?.OnGround ?? true);
        foreach (var p0 in network.Around(clock, clat, clon, radius, exclude, radius > NetRadiusNm ? 6000 : 1500))
        {
            // Flights to or from the airports run here fly their filed STAR or SID (the same route the hand-over uses).
            var p = p0;
            foreach (var wd in worlds) p = wd.OnRoute(p);
            list.Add(new
            {
                id = p.Leg.Id, cs = p.Leg.Callsign, type = p.Leg.Type, airline = p.Leg.Airline, dep = p.Leg.Dep, arr = p.Leg.Arr,
                lat = Math.Round(p.Lat, 4), lon = Math.Round(p.Lon, 4), alt = Math.Round(NetAlt(p.Leg, NetClock, p.AltFt) / 100) * 100, gs = Math.Round(p.GsKt),
                hdg = Math.Round(p.Heading), phase = p.Phase, cruise = p.CruiseFt, eta = Math.Round(p.EtaMin), reg = p.Leg.Reg, title = p.Leg.Title,
                drawn = _drawnLast.Contains(p.Leg.Id),
                why = WhyNotDrawn(p.Leg, p.Lat, p.Lon, NetAlt(p.Leg, NetClock, p.AltFt)),
                rel = Rel(rel, p.Leg.Callsign, p.Leg.Dep, p.Leg.Arr),
            });
        }
        return list;
    }

    /// <summary>A network flight's great-circle route: flown so far and still to go.</summary>
    /// <summary>Smart traffic mode notices for the user (M8), from the traffic airport (and a neighbour the user is at).</summary>
    public List<Laia.Common.SimConnect.NoticeDto> UserNotices(string? pilot = null)
    {
        lock (_gate)
        {
            if (SeatOf(pilot) is not { } seat) return new();
            return On(seat, () => SeatNotices(seat));
        }
    }

    private List<Laia.Common.SimConnect.NoticeDto> SeatNotices(Seat seat)
    {
        {
            var res = new List<Laia.Common.SimConnect.NoticeDto>();
            if (seat.GateNotice is { } gn && DateTime.UtcNow < gn.until) res.Add(new() { Id = "gate", Text = gn.text, Warning = false });
            // An airport's notices are for its pilot (the seat it runs for); a second pilot sharing it is traffic there.
            foreach (var w in Worlds().Where(w => OwnerOf(w) == seat))
                foreach (var n in w.Notices)
                    res.Add(new() { Id = w.Apt.Icao + ":" + n.Id, Text = n.Text, Warning = n.Warning, Clear = n.Clear });
            // En route: an aircraft catching the user up at their level (ask them to speed up first; user, 25 Nov).
            if (_sep.UserNotice is { } en && !UserIgnored) res.Insert(0, new() { Id = "enroute:trail", Text = en.text, Warning = !en.clear, Clear = en.clear });
            if (PauseNotice() is { } pn) res.Insert(0, pn);
            return res.Take(5).ToList();
        }
    }

    /// <summary>Real tracks (adsb.lol) learned for the airport, for the map: every arrival and departure for the runways in use.</summary>
    public object? RealTracks()
    {
        // The departure field and the destination prepared ahead (user, 13 Nov, CYWG–CYYC: "not showing the real
        // track or taxi flow for my arrival airport").
        // And the satellite fields (user, 19 Nov: "incorporate ADSB data for satellite fields as well … different
        // colors on the map"), marked so the map draws them in their own colours.
        List<(TrafficWorld w, bool sat)> ws;
        lock (_gate) ws = MapAirports().Select(w => (w, false)).Concat(_neighbours.Select(n => (n, true))).DistinctBy(x => x.Item1.Apt.Icao).ToList();
        var parts = new List<(TrafficWorld w, AirportProfile p, string key, bool sat)>();
        foreach (var (w, sat) in ws)
        {
            if (history.Profile(w.Apt.Icao) is not { } p) continue;
            var key = $"{p.Icao}@{p.LearnedUtc:O}:{string.Join("/", w.ArrRwys.Select(e => e.Ident))}:{string.Join("/", w.DepRwys.Select(e => e.Ident))}";
            parts.Add((w, p, key, sat));
        }
        if (parts.Count == 0) return null;
        var all = string.Join("|", parts.Select(x => x.key));
        lock (_realGate)
        {
            // Worked out once per airport, profile and runways in use, not on every request.
            if (_realCache is { } c && c.key == all) return c.result;
        }
        var tracks = new List<object>();
        var icaos = new List<string>();
        foreach (var (w, p, _, sat) in parts)
        {
            // Every real arrival to the landing runways and departure from the departure runways, the part below FL200
            // (user, 15 Nov: "all arrival and departure tracks lower than FL200 should be shown" — no longer an equal
            // number of each).
            var arrRw = w.ArrRwys.Select(e => e.Ident).ToHashSet();
            var depRw = w.DepRwys.Select(e => e.Ident).ToHashSet();
            static List<double[]> Below(List<double[]> pts, bool arrival)
            {
                // The contiguous part below FL200 next to the runway: the end of an arrival, the start of a departure.
                var res = new List<double[]>();
                // Never across a jump of more than 3 nm between two points (user, 14 Dec: long straight lines on the map —
                // another visit of the same aircraft joined on; profiles learned before version 17 still hold them).
                static bool Jump(double[] a, double[] b) => Geo2.DistanceNm(a[0], a[1], b[0], b[1]) > 3;
                if (arrival) { for (var i = pts.Count - 1; i >= 0 && (pts[i].Length < 3 || pts[i][2] < 20000) && (i == pts.Count - 1 || !Jump(pts[i], pts[i + 1])); i--) res.Add(pts[i]); res.Reverse(); }
                else for (var i = 0; i < pts.Count && (pts[i].Length < 3 || pts[i][2] < 20000) && (i == 0 || !Jump(pts[i - 1], pts[i])); i++) res.Add(pts[i]);
                return res;
            }
            foreach (var t in p.Samples)
            {
                var arrival = t.Kind == "arrival";
                if (!(arrival ? arrRw.Count == 0 || arrRw.Contains(t.Runway) : depRw.Count == 0 || depRw.Contains(t.Runway))) continue;
                var pts = Thin(Below(t.Points, arrival));
                if (pts.Count >= 2) tracks.Add(new { kind = t.Kind, sat, points = pts });
            }
            icaos.Add($"{p.Icao} {p.Day}");
        }
        var result = new { key = all, icao = string.Join(", ", icaos), tracks };
        lock (_realGate) _realCache = (all, result);
        return result;
    }
    private readonly object _realGate = new();
    private (string key, object result)? _realCache;

    /// <summary>
    /// A track with only the points the map needs: a point is dropped when the line from the last kept point to the
    /// next one passes within about 40 m of it (straight stretches become one segment, turns keep their shape).
    /// Positions only, rounded to about a metre.
    /// </summary>
    private static List<double[]> Thin(List<double[]> pts)
    {
        var res = new List<double[]>();
        if (pts.Count == 0) return res;
        const double Tol = 0.00036;   // degrees of latitude, about 40 m
        double[] P(double[] q) => new[] { Math.Round(q[0], 5), Math.Round(q[1], 5) };
        var anchor = pts[0];
        res.Add(P(anchor));
        for (var i = 1; i < pts.Count - 1; i++)
        {
            var next = pts[i + 1];
            var cos = Math.Cos(anchor[0] * Math.PI / 180);
            double ax = anchor[1] * cos, ay = anchor[0], bx = next[1] * cos, by = next[0], px = pts[i][1] * cos, py = pts[i][0];
            double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
            var u = len2 > 0 ? Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0, 1) : 0;
            var off = Math.Sqrt(Math.Pow(ax + u * dx - px, 2) + Math.Pow(ay + u * dy - py, 2));
            if (off > Tol) { anchor = pts[i]; res.Add(P(anchor)); }
        }
        if (pts.Count > 1) res.Add(P(pts[^1]));
        return res;
    }

    /// <summary>The airports the map shows learned data for: the traffic airport and the destination prepared ahead.</summary>
    /// <summary>The traffic airport, the destination prepared ahead and the satellite fields.</summary>
    /// <summary>Every signed-in pilot's departure field and destination.</summary>
    public List<string> PilotFields()
    {
        lock (_gate) return Seats().Select(st => st.Plan ?? (st.ServerPlan ? simBrief.Plan : null)).Where(p => p is not null)
            .SelectMany(p => new[] { p!.Origin, p.Destination }).Where(i => i is { Length: 4 }).Select(i => i.ToUpperInvariant()).Distinct().ToList();
    }

    /// <summary>What the new air core is doing at the pilot's fields, for the admin page: the traffic airport and the destination.</summary>
    private string AirCoreLine() => string.Join(" · ", MapAirports().Select(x => x.AirCoreSummary).Where(x => x.Length > 0));

    public List<string> AirportsInUse()
    {
        lock (_gate) return MapAirports().Concat(_neighbours).Select(w => w.Apt.Icao).Distinct().ToList();
    }

    private IEnumerable<TrafficWorld> MapAirports()
    {
        if (_world is not null) yield return _world;
        if (_ahead is not null && _ahead.Apt != _world?.Apt) yield return _ahead;
    }

    /// <summary>The taxi flow for the map (the traffic airport's and the destination's): one-way stretches with their direction.</summary>
    public object? TaxiFlowMap()
    {
        lock (_gate)
        {
            var stretches = new List<object>();
            var keys = new List<string>();
            var sums = new List<string>();
            foreach (var w in MapAirports())
            {
                if (w.Flow is not { } fl) continue;
                keys.Add(w.Apt.Icao + fl.Key);
                sums.Add($"{w.Apt.Icao}: {fl.Summary}");
                foreach (var st in fl.Stretches)
                    stretches.Add(new
                    {
                        name = st.name, use = st.use, real = st.real, icao = w.Apt.Icao,
                        points = st.pts.Select(q => { var (la, lo) = w.Apt.Map.ToLatLon(q); return new[] { Math.Round(la, 6), Math.Round(lo, 6) }; }),
                    });
            }
            if (keys.Count == 0) return null;
            return new { key = string.Join("|", keys), summary = string.Join(" · ", sums), stretches };
        }
    }

    /// <summary>
    /// The taxiways of the airports on the map (user, 8 Dec: "can we add taxiways to the live map with their letter
    /// designations?"): every taxi line from the sim's layout, grouped by name, and a label point for each named taxiway
    /// about every 600 m along it (at the middle of its longer pieces). Apron lanes come unnamed.
    /// </summary>
    public object? TaxiwayMap()
    {
        lock (_gate)
        {
            var airports = new List<object>();
            var icaos = new List<string>();
            foreach (var w in MapAirports())
            {
                var apt = w.Apt;
                if (apt.TaxiLines.Count == 0) continue;
                double[] LL(V2 q) { var (la, lo) = apt.Map.ToLatLon(q); return new[] { Math.Round(la, 6), Math.Round(lo, 6) }; }
                var groups = apt.TaxiLines.GroupBy(e => AirportModel.IsTaxiway(e.Name) ? e.Name.Trim().ToUpperInvariant() : "");
                var lines = new List<object>();
                var labels = new List<object>();
                foreach (var g in groups)
                {
                    lines.Add(new { name = g.Key, segs = g.Select(e => new[] { LL(apt.Nodes[e.A]), LL(apt.Nodes[e.B]) }).ToList() });
                    if (g.Key.Length == 0) continue;
                    var placed = new List<V2>();
                    foreach (var e in g.Where(e => e.Len >= 15).OrderByDescending(e => e.Len))
                    {
                        var mid = (apt.Nodes[e.A] + apt.Nodes[e.B]) * 0.5;
                        if (placed.Any(q => (q - mid).Length < 600)) continue;
                        placed.Add(mid);
                        var d = apt.Nodes[e.B] - apt.Nodes[e.A];
                        var ang = Math.Atan2(-d.Y, d.X) * 180 / Math.PI;      // screen angle (north up)
                        if (ang > 90) ang -= 180; else if (ang < -90) ang += 180; // never upside down
                        labels.Add(new { name = g.Key, at = LL(mid), rot = Math.Round(ang) });
                    }
                }
                airports.Add(new { icao = apt.Icao, lines, labels });
                icaos.Add(apt.Icao);
            }
            return airports.Count == 0 ? null : new { key = string.Join("|", icaos), airports };
        }
    }

    public object? MapNetPath(string id)
    {
        var l = network.Find(id);
        if (l is null || !l.Located) return null;
        double clock;
        lock (_gate) clock = _world?.ScheduleClock ?? WeekMinuteNow();
        var p = NetworkModel.At(l, clock, includeGround: true);
        var f = p is null ? 0 : p.FlownNm / l.PathNm;
        return new
        {
            id, dep = l.Dep, arr = l.Arr, distNm = Math.Round(l.DistNm),
            flown = NetworkModel.Line(l, 0, f), points = NetworkModel.Line(l, f, 1),
        };
    }

    /// <summary>The selected flight's path ahead (and its procedure's speed-limit fixes), for the map overlay.</summary>
    public object? MapPath(string id)
    {
        lock (_gate)
        {
            foreach (var wd in Worlds())
                foreach (var f in wd.Flights)
                {
                    if (f.Id != id || f.Path is null) continue;
                    var path = f.Path;
                    var step = f.OnGround ? 10.0 : 250.0;
                    var pts = new List<double[]>();
                    for (var s = Math.Max(0, f.S); s < path.Length; s += step)
                    {
                        var (ll, lo) = wd.Apt.Map.ToLatLon(path.At(s).p);
                        pts.Add(new[] { Math.Round(ll, 6), Math.Round(lo, 6) });
                    }
                    var (el, eo) = wd.Apt.Map.ToLatLon(path.At(path.Length).p);
                    pts.Add(new[] { el, eo });
                    var limits = f.SpeedLimits.Where(l => l.S >= f.S).Select(l =>
                    {
                        var (la, lo2) = wd.Apt.Map.ToLatLon(path.At(l.S).p);
                        return new { lat = la, lon = lo2, kt = l.Kt };
                    }).ToList();
                    // Where it has been, ending at where it is now.
                    var flown = f.Trail.Select(t => { var (la, lo) = wd.Apt.Map.ToLatLon(t.P); return new[] { Math.Round(la, 6), Math.Round(lo, 6) }; }).ToList();
                    var (nla, nlo) = wd.Apt.Map.ToLatLon(f.Pos);
                    flown.Add(new[] { Math.Round(nla, 6), Math.Round(nlo, 6) });
                    return new { id = f.Id, cs = f.Callsign, route = f.Route, ground = f.OnGround, points = pts, flown, limits };
                }
        }
        return null;
    }

    /// <summary>For the control page.</summary>
    private (DateTime at, object o)? _statusCache;

    /// <summary>The status for LAIA Sim and the control page, worked out at most every 2 s (it counts the whole sky's flights
    /// in the air, and LAIA Sim asks four times a second — inside the traffic lock).</summary>
    public object Status()
    {
        if (_statusCache is { } c && DateTime.UtcNow - c.at < TimeSpan.FromSeconds(2)) return c.o;
        var o = StatusNow();
        _statusCache = (DateTime.UtcNow, o);
        return o;
    }

    private object StatusNow()
    {
        lock (_gate)
        {
            var w = _world;
            return new
            {
                level = (LevelName),
                speedTest = SpeedTestStatus,
                airCore = AirCoreOn, airCoreNow = AirCoreLine(),
                // No real gate data on this server (user, 14 Dec: the NAS had none at KATL — likely no AirLabs key there —
                // and quietly parked everything by the scenery's assignments).
                gateData = w is null ? null : w.Plan is null && w.AdsbGates is null
                    ? $"No real gate data for {w.Apt.Icao} on this server: aircraft are parked by the scenery's own gate assignments. Add your AirLabs key in this server's settings; LAIA also learns gates from ADS-B once it has re-learned {w.Apt.Icao}."
                    : null,
                chosenLevel = ChosenName,
                onOff = _activeWhy,
                // The traffic airport's checklist, or (en route, no traffic airport) the destination's being prepared ahead.
                preparing = _prep is { Ready: false } pp && w is not null && pp.Icao == w.Apt.Icao
                    ? new { icao = pp.Icao, ahead = false, seconds = (int)pp.Secs, items = pp.Items.Select(i => new { i.item, i.done, i.note }).ToList() }
                    : w is null && _aheadPrep is { Ready: false } ap0
                    ? new { icao = ap0.Icao, ahead = true, seconds = (int)ap0.Secs, items = ap0.Items.Select(i => new { i.item, i.done, i.note }).ToList() } : null,
                destinationPlanned = PlanNow?.Destination,
                // Which airports are awake and why (Release C: they wake for a pilot and sleep 5 minutes after the last one is seen).
                awake = Worlds().Where(x => x != _testWorld).Select(x => new { icao = x.Apt.Icao,
                    why = x == _world ? "a pilot is at or near it" : x == _ahead ? "a pilot is heading there" : _neighbours.Contains(x) ? $"neighbour of {_world?.Apt.Icao}" : "winding down" }).ToList(),
                pilotSeenSecsAgo = double.IsInfinity(_pilotSeenAt) ? (double?)null : Math.Round(Environment.TickCount64 / 1000.0 - _pilotSeenAt),
                skyFlights = _farCount,
                skyRounds = _farRounds,
                airport = w?.Apt.Icao,
                destination = DestinationLine(),
                airportName = w?.Apt.Name,
                layout = w is null ? null : $"{w.Apt.Spots.Count} parking spots, {w.Apt.Data.Departures.Count} SIDs, {w.Apt.Data.Arrivals.Count} STARs, {w.Apt.Data.Approaches.Count} approaches",
                landing = w is null ? null : string.Join(", ", w.ArrRwys.Select(e => e.Ident).DefaultIfEmpty(w.ArrRwy?.Ident ?? "")),
                approach = w?.ApproachInUse,
                prediction = w?.PredictionSummary,
                restrictions = w?.RestrictionSummary,
                separation = w?.SeparationSummary,
                topAltitude = w?.TopAltitudeSummary,
                arrivalManager = w?.ArrivalManagerSummary,
                navdata = nasrDb.Status,
                routes = $"{routesDb.Status}{(w is null ? "" : $"; {w.RoutesUsed} SIDs/STARs from them so far; {w.FiledRoutesFlown} whole-sky flights on their filed airways")}",
                rules = w?.Rules is { Charts.Length: > 0 } ru ? ru.Describe() : null,
                atis = w?.Atis.CodeArr is { } code ? $"real ATIS info {code}" : w is null ? null : "no ATIS: runways from the wind",
                departing = w is null ? null : string.Join(", ", w.DepRwys.Select(e => e.Ident).DefaultIfEmpty(w.DepRwy?.Ident ?? "")),
                airportsOnFile = airports.Count,
                catalog = source.HasCatalog,
                schedule = (w?.PeakInfo is { } pk ? pk + " · " : "") + (w?.Schedule is { } sd ? $"Real {sd.Source} schedule: {sd.Legs.Count} flights a week at {sd.Airport}" : source.ScheduleStatus)
                    + (w?.Plan is { } gp ? $" · real gates: {gp.Matched} of {gp.Gates} found in the scenery" : ""),
                flights = Worlds().SelectMany(x => x.Flights.Select(f => new
                {
                    f.Callsign, f.Type, f.Kind, f.Phase, other = f.Other, runway = f.Rwy?.Ident, route = f.Route,
                    alt = Math.Round(f.AltFt), gs = Math.Round(f.Gs), gate = f.Spot?.Label, ground = f.OnGround,
                })).Where(f => f.Kind != "parked").ToList(),
                parked = Worlds().Sum(x => x.Flights.Count(f => f.Kind == "parked")),
                windsAloft = "Winds aloft: " + winds.Status,
                timetable = char.ToUpper(timetable.Status[0]) + timetable.Status[1..],
                // (30 Dec: "nothing learned yet; …1,524 arrivals" — World learns nothing itself, it takes what the Learning PC learned.)
                learned = w is not null && history.Profile(w.Apt.Icao) is { } lp ? (history.Status == "nothing learned yet" ? "" : history.Status + "; ") + w.Apt.Icao + ": " + lp.Describe() : history.Status,
                neighbours = _neighbours.Count == 0 ? null : $"({_neighbourHow}) " + string.Join(", ", _neighbours.Select(n => $"{n.Apt.Icao} ({n.Flights.Count} flying{(n.PredictionSummary is { } ps ? "; predictions: " + ps : "")})")),
                sky = network.Count == 0 ? network.Status : $"{network.AirborneNow(w?.ScheduleClock ?? WeekMinuteNow()):N0} flights in the air worldwide · {network.Status}",
            };
        }
    }

    /// <summary>Airports the server would like LAIA Sim to read: the flight plan's and the nearest towered one.</summary>
    public List<string> NeededAirports(AircraftState sim)
    {
        var want = new List<string>();
        var plan = simbrief.Plan;
        if (plan is not null) { want.Add(plan.Origin); want.Add(plan.Destination); }
        var near = freqs.NearestAirport(sim.Lat, sim.Lon);
        if (near is { } n && n.nm < 40)
            want.Add(n.ident.Length == 3 && n.ident.All(char.IsLetter) ? "K" + n.ident : n.ident);
        want.AddRange(_neighbourWant);
        want.AddRange(_aheadNeighbourWant);
        var res = airports.Missing(want, sim.Simulator ?? "");
        // The hubs LAIA learns from whose layout it hasn't read yet (Step 6): two at a time, after anything the flight needs.
        if (res.Count == 0) res.AddRange(airports.Missing(LearningService.MissingLayouts.Take(2), "").Take(2));
        return res;
    }

    /// <summary>Real schedules wanted from LAIA Sim: the traffic airport and the flight plan's airports.</summary>
    public List<string> NeededSchedules(AircraftState sim)
    {
        var want = new List<string>();
        lock (_gate)
        {
            if (_world is not null) want.Add(_world.Apt.Icao);
            want.AddRange(_neighbourWant);
            want.AddRange(_aheadNeighbourWant);
        }
        var plan = simbrief.Plan;
        if (plan is not null) { want.Add(plan.Origin); want.Add(plan.Destination); }
        var list = schedules.Wanted(want);
        schedules.MarkAsked(list);
        return list;
    }

    // ------------------------------------------------------------------ test buttons

    public (bool ok, string message) StartTest(string kind)
    {
        var sim = _s.Sim;
        if (sim is null || !sim.Connected || DateTime.UtcNow - _s.SimAt > TimeSpan.FromSeconds(15))
            return (false, "Start MSFS and load a flight first, so LAIA knows where you are.");
        lock (_gate)
        {
            UpdateWorld(sim);
            var w = _world;
            if (w is null)
            {
                if (!runways.Loaded) return (false, "Runway data is still downloading. Try again in a minute.");
                var near = freqs.NearestAirport(sim.Lat, sim.Lon);
                if (near is null || near.Value.nm > 30) return (false, "You're not near an airport LAIA knows yet (a towered US airport within 30 nm, or one MSFS has given LAIA the layout of).");
                var rwy = runways.Active(near.Value.ident, sim.WindDirection, sim.WindSpeed);
                if (rwy is null) return (false, $"No runway data for {near.Value.ident}.");
                if (_testWorld is null || _testWorld.Apt.Icao != rwy.Airport)
                {
                    var model = AirportModel.RunwayOnly(rwy.Airport, rwy.Lat, rwy.Lon, rwy.ElevationFt, rwy.TrueHeading, rwy.LengthFt, rwy.Id, rwy.Lat, rwy.Lon);
                    _testWorld = new TrafficWorld(model, _syncSource) { Automatic = false, Log = WorldLog };
                }
                w = _testWorld;
            }
            w.Wind = new Wind(sim.WindDirection, sim.WindSpeed);
            var (ok, message) = kind == "departure" ? w.TestDeparture() : w.TestArrival();
            log.LogInformation("Test {kind} at {apt}: {msg}", kind, w.Apt.Icao, message);
            return (ok, message + (w == _testWorld ? "" : ""));
        }
    }

    // ------------------------------------------------------------------ loop

    /// <summary>
    /// The neighbouring fields around the traffic airport: the busiest scheduled airports within 40 nm (up to four),
    /// flown runway-only on the main airport's schedule clock. Their STARs also tell the main airport which of its
    /// published STARs are also a neighbour's (a stopgap until real filed routes).
    /// </summary>
    private void UpdateNeighbours()
    {
        var main = _world;
        if (main is null)
        {
            foreach (var n in _neighbours) Retire(n);
            _neighbours.Clear();
            return;
        }
        // At once when the traffic airport changes (16 Nov: after O'Hare, Midway was set up as Orlando's neighbour for two
        // minutes, until the list was worked out again).
        if (DateTime.UtcNow - _neighbourAt > TimeSpan.FromMinutes(2) || _neighbourFor != main)
        {
            _neighbourAt = DateTime.UtcNow;
            _neighbourFor = main;
            // The airports worked by the same approach control (the FAA's records: MCO's F11 also works SFB, ORL, MLB,
            // ISM, TIX, LEE) that have airline traffic in the schedules; a 40 nm circle where the FAA data has none.
            var family = Family(main.Apt);
            var want = NeighbourWant(main.Apt, family);
            // A neighbour once running stays while this is the traffic airport (user, 15 Dec, KLAX: KSAN and KPSP were
            // dropped and added again every 4 minutes as the real-traffic ranking and the FAA fallback took turns while
            // neighbours re-learned — each flip handed their aircraft back to the whole sky and took them over again;
            // SWA4605 went from 58 to 36 to 18 nm out and in with no place in the sequence, and AAL2051 went around).
            var keep = _neighbours.Where(n => n.ClockOwner == main && !want.Contains(n.Apt.Icao, StringComparer.OrdinalIgnoreCase)).Select(n => n.Apt.Icao).ToList();
            if (keep.Count > 0 && _neighbourKeptSaid != string.Join(",", keep))
            {
                _neighbourKeptSaid = string.Join(",", keep);
                log.LogInformation("Neighbouring fields kept while {icao} is your airport: {kept} (no longer ranked, but dropping them now would hand their traffic back mid-approach)", main.Apt.Icao, _neighbourKeptSaid);
            }
            _neighbourWant = want.Concat(keep).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _neighbourHow = (family.Count > 0 ? $"{nasrDb.ApproachFacility(main.Apt.Icao)} approach control" : "within 40 nm") + "; airline fields within 30 nm first";
            // Say which fields were considered and why each is or isn't a neighbour (user, 13 Nov: "I don't see SFB").
            if (family.Count > 0)
            {
                var counts = network.WeeklyCounts(family);
                var why = family.Where(i => !i.Equals(main.Apt.Icao, StringComparison.OrdinalIgnoreCase)).Select(i =>
                {
                    var c = counts.GetValueOrDefault(i);
                    var used = _neighbourWant.Contains(i, StringComparer.OrdinalIgnoreCase);
                    var reason = used ? (airports.Model(i) is null ? "waiting for its layout from LAIA Sim" : "neighbour")
                        : c < 14 ? "fewer than 14 airline flights a week in your installed AIG schedules" : "more than 6 busier fields";
                    return $"{i} {c} a week ({reason})";
                });
                var sig = string.Join("; ", why);
                if (sig != _neighbourWhy) { _neighbourWhy = sig; log.LogInformation("Neighbouring fields considered ({how}): {why}", _neighbourHow, sig); }
            }
            // Learn the airport and its neighbours from real tracks (M6), once, in the background.
            // Only fields with airline passenger service (user, 13 Nov); the neighbours are chosen that way already.
            var learn = new List<AirportModel>();
            if (PassengerService(main.Apt.Icao) == true) learn.Add(main.Apt);
            foreach (var icao in _neighbourWant) if (airports.Model(icao) is { } m) learn.Add(m);
            if (_ahead is { } ah && PassengerService(ah.Apt.Icao) != false) learn.Add(ah.Apt);
            foreach (var icao in _aheadNeighbourWant) if (airports.Model(icao) is { } m) learn.Add(m);
            if (learn.Count > 0) history.Want(learn);
        }
        foreach (var n in _neighbours.Where(n => !_neighbourWant.Contains(n.Apt.Icao) || _s.Asleep.Contains(n.Apt.Icao) || n.ClockOwner != main).ToList())
        {
            Retire(n); _neighbours.Remove(n);
        }
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var icao in _neighbourWant)
        {
            var model = airports.Model(icao);
            if (model is null) continue;
            foreach (var a in model.Data.Arrivals) shared.Add(AirportRules.Base(a.Name));
            if (_neighbours.Any(n => n.Apt.Icao == icao)) continue;
            if (_s.Asleep.Contains(icao)) continue;   // the safety valve has it asleep (World busy)
            // Never a second copy of an airport LAIA already runs in full (the destination prepared ahead).
            if (_ahead?.Apt.Icao == icao) continue;
            // Or that another pilot's seat runs already (Release D2b): it's flying anyway, one copy.
            if (RunningElsewhere(icao) is not null) continue;
            OneOwner(icao);
            var nb = new TrafficWorld(model, _syncSource)
            {
                RunwayOnly = true, Level = Level, ClockFrom = () => main.ScheduleClock, ClockOwner = main, Automatic = _prep?.Ready ?? true,
                Log = WorldLog,
            };
            nb.Wind = metar.Wind(icao) is { } nw ? new Wind(nw.dir ?? main.Wind.FromDeg, nw.kt) : main.Wind;
            // Patient (user, 10 Dec, KEWR: JFK was given 31R from the wind the moment it was set up, then switched to
            // 22L/13L when its ATIS came in — arrivals already on their way were re-planned): a neighbour's runways wait for
            // its own ATIS and METAR (or, with no ATIS, its live runway use), up to 45 s; it runs no traffic until then.
            nb.HoldRunways = true; nb.Automatic = false;
            _nbSetUpAt[icao] = DateTime.UtcNow;
            _neighbours.Add(nb);
            log.LogInformation("Neighbouring field: {icao} {name} (runway traffic only) — waiting for its ATIS and METAR before choosing runways", model.Icao, model.Name);
            // One new neighbour at a time (user, 10 Dec, KEWR: PHL, LGA and JFK were set up in the same update, about 2 s
            // each, and the traffic froze for 6–9 s); the next follows on the next airport check, 5 s later.
            break;
        }
        foreach (var nb in _neighbours.Where(n => n.HoldRunways))
        {
            var icao = nb.Apt.Icao;
            var waited = (DateTime.UtcNow - _nbSetUpAt.GetValueOrDefault(icao, DateTime.UtcNow)).TotalSeconds;
            var atisIn = Atis.Known(icao);
            var metarIn = metar.Known(icao);
            var noAtis = atisIn && Atis.Get(icao).Landing.Count == 0;
            var live = noAtis ? liveRunways.Get(nb.Apt) : (new List<string>(), new List<string>());
            var liveIn = !noAtis || live.Item1.Count > 0 || liveRunways.Polls(icao) >= 2;
            if (!(atisIn && metarIn && liveIn) && waited < 45) continue;
            nb.Atis = Atis.Get(icao);
            if (metar.Wind(icao) is { } mw2) nb.Wind = new Wind(mw2.dir ?? nb.Wind.FromDeg, mw2.kt);
            if (noAtis) { nb.LiveLanding = live.Item1; nb.LiveDeparting = live.Item2; }
            nb.HoldRunways = false;
            nb.SelectRunways(true);
            nb.Automatic = _prep?.Ready ?? true;
            var from = nb.AtisLanding.Count > 0 ? "its ATIS" : noAtis && live.Item1.Count > 0 ? "live runway use (no ATIS)" : "the wind and what was learned";
            var missing = string.Join(", ", new[] { atisIn ? null : "ATIS", metarIn ? null : "METAR", liveIn ? null : "live runway use" }.Where(x => x is not null));
            log.LogInformation("{icao}: runways from {from} after {s:0} s — landing {arr}, departing {dep}{fb}", icao, from, waited,
                string.Join("/", nb.ArrRwys.Select(e => e.Ident)), string.Join("/", nb.DepRwys.Select(e => e.Ident)),
                missing.Length > 0 ? $" (fallback: no {missing} after 45 s)" : "");
        }
        main.NeighbourStars = shared;
    }

    /// <summary>The airports worked by the same approach control as this one (within 120 nm).</summary>
    private List<string> Family(AirportModel apt) => nasrDb.SameApproach(apt.Icao)
        .Where(i => worldAirports.Find(i) is { } p && Geo2.DistanceNm(apt.Data.Lat, apt.Data.Lon, p.lat, p.lon) < 120).ToList();

    /// <summary>The neighbouring fields of an airport: the busiest airline fields of its approach control (or within 40 nm), up to six.
    /// Airline fields within 30 nm always come first, whoever staffs them (user, 22 Nov: Newark's approach control
    /// moved to Philadelphia's staffing but its airspace is still New York's — the FAA records give "PHL", so Newark
    /// got Philadelphia, 70 nm away, and not LaGuardia (14 nm) or JFK (18 nm)); then the approach control's fields.</summary>
    private List<string> NeighbourWant(AirportModel apt, List<string> family)
    {
        var close = network.BusyAirportsNear(apt.Data.Lat, apt.Data.Lon, 30, 14, apt.Icao);
        var rest = family.Count > 0 ? network.BusyAmong(family, 14) : network.BusyAirportsNear(apt.Data.Lat, apt.Data.Lon, 40, 14, apt.Icao);
        var fallback = close.Concat(rest).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(i => !i.Equals(apt.Icao, StringComparison.OrdinalIgnoreCase)).ToList();
        // Chosen from real traffic first (user, 10 Dec): the fields whose real arrivals and departures, below 10,000 ft,
        // come within about 10 nm of this airport's at overlapping heights — busiest interaction first, up to six. The FAA
        // approach-control records and the distance are only the fallback, for fields not learned yet (asked for now).
        var cands = network.BusyAirportsNear(apt.Data.Lat, apt.Data.Lon, 60, 14, apt.Icao).Concat(fallback)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(i => !i.Equals(apt.Icao, StringComparison.OrdinalIgnoreCase)).ToList();
        var rank = InteractionRank(apt.Icao, cands);
        if (rank is null) return fallback.Take(6).ToList();
        var chosen = rank.Where(r => r.tracks >= 20 && r.share >= 0.03).OrderByDescending(r => r.tracks).Select(r => r.icao).Take(6).ToList();
        var unknown = rank.Where(r => r.tracks < 0).Select(r => r.icao).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var i in fallback) if (chosen.Count < 6 && unknown.Contains(i) && !chosen.Contains(i)) chosen.Add(i);
        var sig = string.Join("; ", rank.OrderByDescending(r => r.tracks).Select(r => r.tracks < 0
            ? $"{r.icao} not learned yet{(chosen.Contains(r.icao) ? " — a neighbour from the FAA records/distance (fallback)" : "")}"
            : $"{r.icao} {r.tracks} real flights near yours ({r.share:0%} of its own){(chosen.Contains(r.icao) ? " — neighbour" : r.tracks < 20 || r.share < 0.03 ? " — too few" : " — more than 6 busier")}"));
        if (sig != _interactionSaid.GetValueOrDefault(apt.Icao)) { _interactionSaid[apt.Icao] = sig; log.LogInformation("{icao} neighbours from real traffic (arrivals and departures below 10,000 ft within 10 nm of yours, at overlapping heights): {why}", apt.Icao, sig); }
        var learn = unknown.Where(i => history.ProfileFile(i) is null).Select(i => airports.Model(i)).Where(m => m is not null).Select(m => m!).Take(3).ToList();
        if (learn.Count > 0) history.Want(learn);
        return chosen;
    }

    private readonly Dictionary<string, string> _interactionSaid = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string key, List<(string icao, int tracks, double share)> rank)> _interaction = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _interactionBusy = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How much each candidate's real traffic mixes with this airport's (worked out in the background; null until
    /// it's ready). tracks −1: that field isn't learned yet.</summary>
    private List<(string icao, int tracks, double share)>? InteractionRank(string icao, List<string> cands)
    {
        var key = string.Join(",", cands.OrderBy(x => x)) + "|" + string.Join(",", cands.Select(c => history.ProfileFile(c) is { } pf ? File.GetLastWriteTimeUtc(pf).Ticks.ToString() : "0"));
        lock (_interaction)
        {
            if (_interaction.TryGetValue(icao, out var hit) && hit.key == key) return hit.rank;
            if (!_interactionBusy.Add(icao)) return _interaction.TryGetValue(icao, out var old) ? old.rank : null;
        }
        _ = Task.Run(() =>
        {
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                var res = new List<(string, int, double)>();
                if (history.Profile(icao) is not { } main) return;
                // This airport's airspace below 10,000 ft: 2-nm cells and 2,000-ft bands, grown by 10 nm and one band.
                const double cellNm = 2;
                (int, int, int) Cell(double lat, double lon, double alt) => ((int)Math.Floor(lat * 60 / cellNm), (int)Math.Floor(lon * 60 * Math.Cos(lat * Math.PI / 180) / cellNm), (int)Math.Floor(alt / 2000));
                var own = new HashSet<(int, int, int)>();
                foreach (var smp in main.Samples) foreach (var q in smp.Points) if (q.Length >= 3 && q[2] > 0 && q[2] < 10000) own.Add(Cell(q[0], q[1], q[2]));
                var grown = new HashSet<(int, int, int)>();
                foreach (var (x, y, z) in own) for (var dx = -5; dx <= 5; dx++) for (var dy = -5; dy <= 5; dy++) for (var dz = -1; dz <= 1; dz++) grown.Add((x + dx, y + dy, z + dz));
                foreach (var c in cands)
                {
                    if (!history.Current(c) || history.Profile(c) is not { } p) { res.Add((c, -1, 0)); continue; }
                    var n = 0; var all = 0;
                    foreach (var smp in p.Samples)
                    {
                        all++;
                        if (smp.Points.Any(q => q.Length >= 3 && q[2] > 0 && q[2] < 10000 && grown.Contains(Cell(q[0], q[1], q[2])))) n++;
                    }
                    res.Add((c, n, all == 0 ? 0 : n / (double)all));
                }
                lock (_interaction) _interaction[icao] = (key, res);
            }
            catch (Exception ex) { log.LogInformation("{icao}: neighbours from real traffic failed: {msg}", icao, ex.Message); }
            finally { lock (_interaction) _interactionBusy.Remove(icao); }
        });
        return null;
    }

    private void UpdateWorld(AircraftState sim)
    {
        UpdateActive(sim);
        if (!_active) { if (_s.OwnWorlds().Any(w => w != _testWorld)) Shutdown("traffic is off"); return; }
        try { UpdateWorldCore(sim); UpdateAhead(sim); } finally { UpdateNeighbours(); }
    }

    /// <summary>
    /// One airport, one owner (9 Dec, SJC–SLC: KSFO was rebuilt at 17:19 while the old copy still ran its close-in
    /// arrivals, so SKW3011 and UAL2313 were sequenced to 28L by two copies at once, 0.4 nm apart): before a new copy of
    /// an airport starts, any leftover copy of it is stopped and its airborne flights go back to the whole sky, which the
    /// new copy takes them over from (sequenced).
    /// </summary>
    private void OneOwner(string icao)
    {
        // Another pilot's neighbouring field (runway traffic only) that this pilot now needs in full: their copy steps aside.
        foreach (var st in Seats().Where(x => x != _s))
            foreach (var nb in st.Neighbours.Where(x => x.Apt.Icao.Equals(icao, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                st.Neighbours.Remove(nb);
                foreach (var f in nb.Flights) f.Done = true;
                log.LogInformation("{icao}: another pilot's neighbouring field, now needed in full — their runway-only copy stopped", icao);
            }
        foreach (var old in _retiring.Where(r => r.Apt.Icao.Equals(icao, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var n = old.Flights.Count(f => !f.Done);
            foreach (var f in old.Flights) f.Done = true;
            _retiring.Remove(old);
            log.LogInformation("{icao}: an older copy of it was still running {n} flights — stopped, so only one copy runs it (they carry on from the whole sky)", icao, n);
        }
    }

    /// <summary>
    /// The destination, ready before the user gets there (user, 13 Nov: everything prepared first, quality over speed):
    /// once the user is on the way and within 300 nm of the flight plan's destination (250 until 16 Nov; user: "to
    /// allow the user to configure arriving runway and approach sooner"), its world is created and
    /// prepared exactly like the departure field (layout, schedule, ATIS, METAR, AAUP, charts, real tracks, runways,
    /// taxi flow, pushbacks, routes) and its traffic runs unseen; it's drawn as the user comes within range, and it
    /// becomes the traffic airport at 40 nm with its traffic already flowing (not started from nothing then).
    /// Its neighbouring fields' layouts, schedules and real tracks are asked for at the same time.
    /// </summary>
    private static bool DestinationNear(AircraftState sim, AirportModel m) => !sim.OnGround && Geo2.DistanceNm(sim.Lat, sim.Lon, m.Data.Lat, m.Data.Lon) < 300;

    private void UpdateAhead(AircraftState sim)
    {
        var dest = PlanNow?.Destination;
        var model = dest is { Length: > 0 } ? airports.Model(dest) : null;
        // From the gate on (user, 30 Dec: the arrival plan starts when he signs in): its runways are known and the whole sky's flights to
        // it get their times hours ahead; its own traffic still starts within 300 nm (DestinationNear).
        var want = Level != TrafficLevel.Off && model is { HasGround: true } && _world?.Apt != model
                   && (sim.OnGround ? _world is not null && _prep is { Ready: true } : true);
        if (_ahead is { Automatic: false } wake && wake.Apt == model && _aheadPrep is { Ready: true } && DestinationNear(sim, model))
        {
            wake.Automatic = true;
            log.LogInformation("Destination {icao}: within 300 nm — its traffic starts, planned since it was prepared", model.Icao);
        }
        if (_ahead is not null && (!want || _ahead.Apt != model))
        {
            log.LogInformation("Destination {icao} no longer ahead{who} (flight plan changed or turned back): its traffic is dropped", _ahead.Apt.Icao, Who);
            if (!UsedElsewhere(_ahead)) foreach (var f in _ahead.Flights) f.Done = true;
            _ahead = null; _aheadPrep = null; _aheadNeighbourWant = new();
        }
        if (!want || _ahead is not null || model is null) return;
        if (!source.CatalogKnown) return;
        if (RunningElsewhere(model.Icao) is { RunwayOnly: false } shared)
        {
            _ahead = shared; _aheadPrep = PrepOf(shared); _aheadNeighbourWant = new();
            log.LogInformation("Destination {icao}{who}: already running for another pilot — shared (one copy of an airport, its landing order includes you both)", model.Icao, Who);
            return;
        }
        OneOwner(model.Icao);
        _ahead = new TrafficWorld(model, _syncSource) { Level = Level, Automatic = false, HoldRunways = true, GenericTraffic = false, Log = WorldLog };
        _aheadPrep = new Prep(model.Icao);
        if (metar.Wind(model.Icao) is { } mw) _ahead.Wind = new Wind(mw.dir ?? 0, mw.kt);
        _aheadNeighbourWant = NeighbourWant(model, Family(model));
        log.LogInformation("Destination {icao} {name}: preparing it ahead of you ({nm:0} nm out); neighbouring fields asked for: {nbs}", model.Icao, model.Name,
            Geo2.DistanceNm(sim.Lat, sim.Lon, model.Data.Lat, model.Data.Lon), _aheadNeighbourWant.Count == 0 ? "none" : string.Join(", ", _aheadNeighbourWant));
        var w = _ahead;
        _aheadPrep.Survey = Task.Run(() =>
        {
            try { var r = w.PushbackSurvey(); log.LogInformation("{icao}: {survey}", w.Apt.Icao, r); }
            catch (Exception ex) { log.LogWarning("Pushback survey failed: {msg}", ex.Message); }
        });
        var learn = new List<AirportModel>();
        if (PassengerService(model.Icao) != false) learn.Add(model);
        foreach (var icao in _aheadNeighbourWant) if (airports.Model(icao) is { } m) learn.Add(m);
        if (learn.Count > 0) history.Want(learn);
    }

    /// <summary>
    /// The airports LAIA runs with ground traffic (user, 12 Nov: "as far as ground traffic we only need the departing
    /// and arriving fields of the user"; 15 Nov, KORD: airliners landing at KPWK). With a flight plan: its departure
    /// and destination fields only — flying past or near another airport (KBIS, KRST, KDBQ, KJVL, then KPWK 19 nm
    /// from O'Hare) no longer makes it the traffic airport, and the destination takes over as soon as the user is
    /// within 40 nm of it. On the ground somewhere else (a different start), that airport. With no flight plan: the
    /// nearest airport with airline service (14+ passenger flights a week in the schedules).
    /// </summary>
    private bool MayRun(string icao, AircraftState sim)
    {
        if (PlanNow is { } plan && (plan.Origin.Length > 0 || plan.Destination.Length > 0))
        {
            if (icao.Equals(plan.Origin, StringComparison.OrdinalIgnoreCase) || icao.Equals(plan.Destination, StringComparison.OrdinalIgnoreCase)) return true;
            if (!sim.OnGround) return false;
            // On the ground somewhere that isn't the plan's (user, 8 Dec: "the initial load of an airport should not
            // happen until the location of the user matches their departure field" — MSFS 2024 parks you at Boeing
            // Field while it loads, and KBFI/KSEA were set up before every flight): the plan is read again at once (it
            // may have changed since), and that airport is used only after 2 minutes there.
            return _hereIcao is { } here && here == icao && SettledAt(sim, icao, plan);
        }
        // No flight plan yet: in the air, give it a minute after the server starts before going by the nearest
        // airport (KMLI, 15 Nov: the server restarted after an update in cruise ORD–MCI and picked Quad City 23 nm
        // away, a moment before the SimBrief plan was read). And only an airport known to have airline service.
        if (!sim.OnGround && _started.Elapsed < TimeSpan.FromSeconds(60)) return false;
        // On the ground with no flight plan: only after 2 minutes at that airport, so the sim's loading spot isn't used.
        if (sim.OnGround && !SettledAt(sim, icao, null)) return false;
        return PassengerService(icao) == true;
    }

    /// <summary>
    /// True once the user has stayed within 3 nm of the same spot on the ground for 2 minutes — or at once when this is
    /// already the traffic airport. Logged once per spot; with a flight plan that doesn't start here, the plan is read
    /// again straight away.
    /// </summary>
    private bool SettledAt(AircraftState sim, string icao, FlightPlan? plan)
    {
        if (_world?.Apt.Icao == icao) return true;
        var now = Environment.TickCount64 / 1000.0;
        if (_settleLat is not { } sla || Geo2.DistanceNm(sla, _settleLon, sim.Lat, sim.Lon) > 3)
        {
            _settleLat = sim.Lat; _settleLon = sim.Lon; _settleSince = now; _settleLogged = false;
        }
        var waited = now - _settleSince;
        if (!_settleLogged)
        {
            _settleLogged = true;
            log.LogInformation("You're at {icao}{plan}: waiting 2 minutes before setting it up (the sim's loading spot isn't a flight)", icao,
                plan is null ? " with no flight plan" : $", not your SimBrief origin {plan.Origin}");
            if (plan is not null) _ = Task.Run(async () => { try { await simBrief.RefreshAsync(); } catch { } });
        }
        if (waited < 120) return false;
        if (!_settleDone.Contains(icao))
        {
            _settleDone.Add(icao);
            log.LogInformation("{icao}: you've been here 2 minutes{plan} — using where you are", icao,
                plan is null ? "" : $"; your position doesn't match your SimBrief origin ({plan.Origin})");
        }
        return true;
    }
    private double? _settleLat { get => _s.SettleLat; set => _s.SettleLat = value; }
    private double _settleLon { get => _s.SettleLon; set => _s.SettleLon = value; }
    private double _settleSince { get => _s.SettleSince; set => _s.SettleSince = value; }
    private bool _settleLogged { get => _s.SettleLogged; set => _s.SettleLogged = value; }
    private HashSet<string> _settleDone => _s.SettleDone;

    /// <summary>The airport the user is on the ground at (within 3 nm), worked out once per airport check — not once per
    /// stored airport (user, 16 Dec: "airport check" took ~428 ms every 5 s on the NAS while parked at KLAX all night:
    /// for each stored airport, every stored airport was scanned again).</summary>
    private string? _hereIcao { get => _s.HereIcao; set => _s.HereIcao = value; }

    private void UpdateWorldCore(AircraftState sim)
    {
        _hereIcao = sim.OnGround ? airports.Nearest(sim.Lat, sim.Lon, 3)?.model.Icao : null;
        // A traffic airport that's no longer one LAIA may run (the flight plan arrived after it was picked, or
        // changed): in the air, it's let go — its flights finish, nothing new starts.
        if (_world is not null && !sim.OnGround && !MayRun(_world.Apt.Icao, sim))
        {
            log.LogInformation("Traffic airport {icao} let go: not your departure or destination", _world.Apt.Icao);
            _world.Automatic = false;
            if (_world.Flights.Count > 0) Retire(_world);
            _world = null; _prep = null;
        }
        var near = airports.Nearest(sim.Lat, sim.Lon, 40, icao => MayRun(icao, sim));
        // Keep the traffic airport while the user is still within 40 nm of it: flying out past a neighbour (Mirabel,
        // climbing west out of Montréal) doesn't make the neighbour the traffic airport — only landing or being on
        // the ground at another airport does, or leaving the area.
        if (_world is not null && near is { } n0 && n0.model != _world.Apt && !(sim.OnGround && n0.nm < 3)
            && Geo2.DistanceNm(sim.Lat, sim.Lon, _world.Apt.Data.Lat, _world.Apt.Data.Lon) < 40) return;
        if (near is { } n && n.model.HasGround)
        {
            if (_world is null || _world.Apt != n.model)
            {
                // Wait (up to a minute) for the list of installed models, so the first aircraft use real liveries.
                if (!source.CatalogKnown && _started.Elapsed < TimeSpan.FromSeconds(60)) return;
                if (_world is not null && _world.Flights.Count > 0) Retire(_world);
                if (_ahead is { } a && a.Apt == n.model)
                {
                    // The destination prepared ahead: it carries on as the traffic airport, its traffic already flowing.
                    _world = a; _prep = _aheadPrep; _ahead = null; _aheadPrep = null;
                    _neighbourAt = DateTime.MinValue;   // its neighbours now
                    log.LogInformation("Traffic airport: {icao} {name} ({nm:0} nm away), prepared ahead ({ready}); {n} flights already running", a.Apt.Icao, a.Apt.Name, n.nm,
                        _prep?.Ready == true ? "ready" : "still preparing", a.Flights.Count(f => !f.Done));
                    _testWorld = null;
                    return;
                }
                if (RunningElsewhere(n.model.Icao) is { RunwayOnly: false } shared)
                {
                    _world = shared; _prep = PrepOf(shared); _neighbourAt = DateTime.MinValue; _testWorld = null;
                    log.LogInformation("Traffic airport{who}: {icao} — already running for another pilot, shared", Who, n.model.Icao);
                    return;
                }
                OneOwner(n.model.Icao);
                _world = new TrafficWorld(n.model, _syncSource) { Level = Level, Automatic = false, HoldRunways = true, GenericTraffic = false, Log = WorldLog };
                _prep = new Prep(n.model.Icao);
                _world.Wind = new Wind(sim.WindDirection, sim.WindSpeed);
                log.LogInformation("Traffic airport: {icao} {name} ({nm:0} nm away); taxi map {cal}; {desc}", n.model.Icao, n.model.Name, n.nm, n.model.Calibration, n.model.Describe());
                _testWorld = null;
                var w = _world;
                _prep.Survey = Task.Run(() =>
                {
                    try { var r = w.PushbackSurvey(); log.LogInformation("{icao}: {survey}", w.Apt.Icao, r); }
                    catch (Exception ex) { log.LogWarning("Pushback survey failed: {msg}", ex.Message); }
                });
            }
        }
        else if (_world is not null && sim.Connected
                 && Geo2.DistanceNm(sim.Lat, sim.Lon, _world.Apt.Data.Lat, _world.Apt.Data.Lon) > 80)
        {
            // The departure field keeps its traffic (departures still going, arrivals still coming) until the user is
            // well away (80 nm: beyond the 60 nm drawn), so it doesn't go quiet while still in sight.
            // Left the airport's area: let the remaining flights finish, but start nothing new.
            Retire(_world);
            _world = null;
        }
    }

    /// <summary>
    /// An airport the user has left: nothing new starts, the aircraft on its ground and close in finish, and the rest
    /// go back to the whole sky at once (user, 19 Nov: "TM seems still to work on the departure field's traffic way after
    /// departure" — with the 400 nm hand-over it kept O'Hare's arrivals for 45 minutes after the user had gone).
    /// </summary>
    private void Retire(TrafficWorld w)
    {
        // Still another pilot's airport (Release D2b): it carries on in full for them.
        if (UsedElsewhere(w)) return;
        w.Automatic = false;
        var nm = Geo2.MPerNm;
        // Except those in your drawing range: they finish here, flown smoothly, and go to the whole sky once out of it
        // (user, 14 Dec: "anything near the user has to be smooth").
        var gone = w.Flights.RemoveAll(f => !f.OnGround && f != w.UserArr && !w.NearUser(f)
            && (f.Kind == "arrival" && f.Pos.Length > 40 * nm || f.Kind == "departure" && f.Pos.Length > 20 * nm));
        if (gone > 0) log.LogInformation("{icao}: {n} aircraft far from it handed back to the whole sky (you've left)", w.Apt.Icao, gone);
        if (!_retiring.Contains(w)) _retiring.Add(w);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // The Learning PC flies no traffic (LAIA World, 24 Dec: learning only; pilots connect to the Hub).
        if (ServerRole.IsLearning) { log.LogInformation("Traffic: none on the Learning PC (pilots fly with the Hub)"); return; }
        // The whole sky flies the winds aloft too (cruise ground speed = its normal speed through the air + the tailwind).
        NetworkModel.WindAloft = (la, lo, ft) => winds.Field.StationCount > 0 ? winds.Field.At(DateTime.UtcNow, la, lo, ft, new Wind(0, 0), 0) : new Wind(0, 0);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(0.25));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = clock.Elapsed.TotalSeconds;
        while (await timer.WaitForNextTickAsync(ct))
        {
            var now = clock.Elapsed.TotalSeconds;
            // Up to 3 s caught up after a slow update, in steps of at most a second (user, 24 Dec: a 2 s update had moved
            // the traffic only 1 s on, so it fell behind real time — and behind where LAIA Sim had been carrying it on).
            var dt = Math.Clamp(now - last, 0.01, 3.0);
            // The moment the traffic is moved to this update: its positions are stamped with it (user, 24 Dec: stamped at the
            // end of the update, a long one — KLGA's landing order ~0.5 s — made every aircraft seem to slow, then catch up:
            // ~40 jumps a minute each).
            var stepToMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            last = now;
            // Timing for the performance line (PerfMonitor): the whole update, the wait for the lock, and its parts.
            var tickSw = System.Diagnostics.Stopwatch.StartNew();
            var parts = new List<(string, double)>();
            double lockMs = 0;
            var partSw = new System.Diagnostics.Stopwatch();
            void Part(string name) { parts.Add((name, partSw.Elapsed.TotalMilliseconds)); partSw.Restart(); }
            try
            {
                // Every pilot's seat (Release D2b): each live pilot's airports, pause and en-route traffic in turn.
                var seats = Seats();
                var live = false;
                foreach (var st in seats) if (st.Live) { live = true; st.PilotSeenAt = now; }
                if (live) WindsAloftReader.PilotSeenUtc = DateTime.UtcNow;
                if (live) LearningService.LastFlyingUtc = DateTime.UtcNow;   // the nightly learning waits while anyone flies
                var lockSw = System.Diagnostics.Stopwatch.StartNew();
                lock (_gate)
                try
                {
                    lockMs = lockSw.Elapsed.TotalMilliseconds;
                    tickSw.Restart();
                    partSw.Restart();
                    // A pilot's airports sleep 5 minutes after their aircraft was last seen (Release C, user, 26 Dec: "after 5
                    // minutes after the last user sim is not seen") — a LAIA Sim restart or a connection blip carries on where it
                    // was. An airport another pilot still uses carries on for them.
                    foreach (var st in seats)
                        if (!st.Live && now - st.PilotSeenAt > 300 && st.OwnWorlds().Any(x => x != _testWorld))
                            On(st, () => Shutdown(seats.Any(o => o.Live) ? "pilot not seen for 5 minutes — their airports asleep" : "no pilot seen for 5 minutes — airports asleep; the whole sky flies on"));
                    if (!live && now - seats.Max(x => x.PilotSeenAt) > 300 && _retiring.Count > 0) On(Home, () => Shutdown("no pilot seen for 5 minutes"));
                    var checkedAny = false;
                    foreach (var st in seats)
                    {
                        if (!st.Live || now - st.LastWorldCheck <= 5) continue;
                        st.LastWorldCheck = now; checkedAny = true;
                        t_cur = st;
                        UpdateWorld(st.Sim!);
                    }
                    t_cur = null;
                    if (checkedAny) Part("airport check");
                    AirportsAwake = Worlds().Count(x => x != _testWorld && x.Automatic);
                    foreach (var st in seats)
                        if (st.ClearSpaceAt is { } csa && DateTime.UtcNow >= csa)
                        {
                            st.ClearSpaceAt = null;
                            try { foreach (var cw in new[] { st.World, st.Ahead }) if (cw is not null && OwnerOf(cw) == st) cw.ClearUserSpace(); } catch (Exception ex) { log.LogInformation("Clearing your space failed: {msg}", ex.Message); }
                        }
                    if (now - _othersAt > 1) { _othersAt = now; ShareTraffic(); Part("sharing between airports"); }
                    var enrouteDone = false;
                    foreach (var st in seats)
                    {
                        if (!st.Live) continue;
                        t_cur = st;
                        var ssim = st.Sim!;
                        UpdateFlCorrection(ssim);
                        try { UpdatePause(ssim); } catch (Exception ex) { log.LogInformation("Pause check failed: {msg}", ex.Message); }
                        if (now - st.EnrouteAt > 2) { st.EnrouteAt = now; st.Enroute = EnRoute(ssim); enrouteDone = true; }
                    }
                    t_cur = null;
                    if (enrouteDone) Part("en route");
                    // Spread over the updates (user, 13 Dec, KSEA: the whole-sky work took 85–128 ms in one go about every 10 s,
                    // and at those moments LAIA Sim's updates came more than a second apart — the finals on 16L "slewed up and
                    // down"): a new round every 10 s, its regions worked through about 15 ms per update.
                    // Whatever the traffic switch says (user, 26 Dec: agreed after the LAX–SJC flight — Release C had tied the
                    // whole sky to the switch, so with nobody flying, 21:55–22:07, nothing was kept apart): the switch is
                    // for what's drawn in a pilot's sim and the airports; the whole sky is the world's and never stops.
                    {
                        var skySw = System.Diagnostics.Stopwatch.StartNew();
                        _farSlowWhy.Clear();
                        try
                        {
                            if (_farQueue.Count == 0 && _farGather is null && _farTake is null && now - _farAt > 10) { _farAt = now; StartFarSky(); }
                            if (_farQueue.Count == 0) FinishFarSky();
                            if (_farQueue.Count > 0) StepFarSky(15);
                        }
                        catch (Exception ex) { log.LogWarning("Whole-sky separation failed: {msg}", ex.Message); _farQueue.Clear(); _farTake = null; }
                        Part("whole sky");
                        // Over 50 ms: what it was (agreed 26 Dec — three 356–448 ms moments at 23:06 couldn't be told apart).
                        var skyMs = skySw.Elapsed.TotalMilliseconds;
                        if (skyMs > 50 && now - _farSlowLogAt > 10)
                        {
                            _farSlowLogAt = now;
                            log.LogInformation("Whole sky slow: {ms:0} ms in one update — {why}", skyMs, _farSlowWhy.Count > 0 ? string.Join("; ", _farSlowWhy) : "no single part over 5 ms (the rest of the update's whole-sky work)");
                        }
                    }
                    network.PilotFlights = seats.Where(x => x.Live).Select(x => x.Plan ?? (x.ServerPlan ? simBrief.Plan : null))
                        .Where(p => p is { Callsign.Length: > 0, Origin.Length: > 0, Destination.Length: > 0 }).Select(p => (p!.Callsign, p.Origin, p.Destination)).ToList();
                    foreach (var st in seats) if (st.Live) { t_cur = st; UpdateWinds(st.Sim!, now); }
                    t_cur = null;
                    if (AirportStore.Nav is null && nasrDb.Nav is { } navLoaded) { AirportStore.Nav = navLoaded; airports.NavLoaded(); }
                    if (now - _routesAt >= 60 && routesDb.Routes is { } prr && nasrDb.Nav is { } navr && _routesTask is not { IsCompleted: false }) { _routesAt = now; _routesTask = Task.Run(() => { try { network.ApplyRoutes(prr, navr); } catch (Exception ex) { log.LogInformation("Whole-sky routes failed: {msg}", ex.Message); } }); }
                    if (now - _meterAt >= 30) { _meterAt = now; try { MeterArrivals(); } catch (Exception ex) { log.LogInformation("Metering failed: {msg}", ex.Message); } Part("metering"); }
                    foreach (var w in Worlds().ToList())
                    {
                        partSw.Restart();
                        // The airport's pilot is the seat it runs for (the first pilot to have it): its "you" (Release D2b).
                        var owner = OwnerOf(w) ?? seats.FirstOrDefault(x => x.Live) ?? Home;
                        t_cur = owner;
                        var sim = owner?.Sim;
                        var wlive = owner is { Live: true };
                        // The learned ways in, where the model beat the rules on this airport's scoreboard (Step 6).
                        w.LearnedRoutes = LearningService.ModelFor(w.Apt.Icao);
                        // The controller's techniques learned at the hubs (Release 4b), where they beat the rules.
                        w.Atc = LearningService.AtcFor(w.Apt.Icao);
                        w.Tech = LearningService.TechniquesInUse;
                        w.AtcAirport = w.Atc is { } atcm && atcm.KnowsAirport(w.Apt.Icao) ? w.Apt.Icao : "general";
                        if (wlive)
                        {
                            // The airport's METAR is the source of truth for its wind (user rule). Only with no METAR is
                            // the sim's wind used — and only while the user is at the airport (within 15 nm, below 5,000 ft
                            // above it), since it's the wind where the user is; otherwise the last wind stays.
                            var dNm = Geo2.DistanceNm(sim!.Lat, sim.Lon, w.Apt.Data.Lat, w.Apt.Data.Lon);
                            if (metar.Wind(w.Apt.Icao) is { } mw) w.Wind = new Wind(mw.dir ?? w.Wind.FromDeg, mw.kt);
                            else if (dNm < 15 && sim.AltitudeFt < w.Apt.ElevationFt + 5000) w.Wind = new Wind(sim.WindDirection, sim.WindSpeed);
                            w.LowWeather = metar.LowWeather(w.Apt.Icao);
                            (w.CloudBaseFt, w.SurfaceTempC) = metar.Cloud(w.Apt.Icao);
                            w.SafetyLogic = SafetyLogicAirports.Contains(w.Apt.Icao);
                            // Paused in the air: ignored completely (no place in the order, no separation from them).
                            w.UserPos = UserIgnored ? null : w.Apt.Map.ToXY(sim.Lat, sim.Lon);
                            w.UserOnGround = sim.OnGround;
                            w.UserAltFt = UserLevelFt(sim); w.UserGs = sim.GroundSpeed; w.UserTrack = sim.HeadingTrue; w.UserVs = sim.VerticalSpeed;
                            var plan = PlanNow;
                            w.UserCallsign = plan?.Callsign is { Length: > 0 } pc ? pc : (sim.AtcAirline + " " + sim.AtcFlightNumber).Trim() is { Length: > 0 } ac ? ac : sim.AtcId;
                            w.UserType = plan?.Aircraft ?? "";
                            w.UserDestination = plan?.Destination;
                            w.UserOrigin = plan?.Origin;
                            (w.UserDepGate, w.UserArrGate) = EffectiveUserGates(sim);
                            // The other pilots' gates here (Release D2b): where they're parked, and the arrival gates of those
                            // landing here, kept free of LAIA's aircraft as this airport's own pilot's is.
                            var pg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var os in seats)
                                if (os != owner && os.Live && os.GatesNow is { arr: { Length: > 0 } oa } && (os.Plan ?? (os.ServerPlan ? simBrief.Plan : null))?.Destination is { } od
                                    && od.Equals(w.Apt.Icao, StringComparison.OrdinalIgnoreCase)) pg.Add(oa);
                            foreach (var op in PilotsBut(owner))
                                if (op.onGround && Geo2.DistanceNm(op.lat, op.lon, w.Apt.Data.Lat, w.Apt.Data.Lon) < 3 && PilotGateRule.ParkedOn(w.Apt, w.Apt.Map.ToXY(op.lat, op.lon)) is { } ps) pg.Add(ps.Label);
                            w.OtherPilotGates = pg;
                            network.UserFlight = plan is { Callsign.Length: > 0, Origin.Length: > 0, Destination.Length: > 0 } up0 ? (up0.Callsign, up0.Origin, up0.Destination) : null;
                            w.UserStar = plan?.Star;
                            w.UserSid = plan?.Sid;
                            w.UserStarFrom = plan?.Star is { Length: > 0 } pst && plan.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } toks
                                && Array.FindLastIndex(toks, x => x.Equals(pst, StringComparison.OrdinalIgnoreCase)) is > 0 and var si ? toks[si - 1] : null;
                        }
                        if (w == _world || w == _ahead || _neighbours.Contains(w))
                        {
                            w.Level = Level;
                            // The installed AIG schedule is the real one to follow (exact models and registrations).
                            // Or the real timetable from ADS-B, where it's good (user, 24 Nov).
                            if (w.Schedule is null) w.Schedule = timetable.For(w.Apt.Icao) ?? schedules.Get(w.Apt.Icao);
                            if (w == _world || w == _ahead) w.Gates = source.Gates(w.Apt.Icao);
                            w.Atis = Atis.Get(w.Apt.Icao);
                            if (w.Rules is null && Aaup.Get(w.Apt.Icao) is { } aaup)
                            {
                                w.Rules = AaupReader.Rules(aaup.text, aaup.charts, w.Apt.Data);
                                if (aaup.charts.Length > 0) log.LogInformation("{icao}: {rules}", w.Apt.Icao, w.Rules.Describe());
                            }
                            if (w.SidTops is not { Count: > 0 }) w.SidTops = Aaup.SidTops(w.Apt.Icao);
                            if (w.StarExpects is null && Aaup.StarExpects(w.Apt.Icao, StarFixes(w.Apt)) is { } ex)
                                w.StarExpects = ex.ToDictionary(kv => kv.Key, kv => kv.Value.Select(e => (e.Fix, e.MinFt, e.MaxFt, e.Kt, e.When, e.How)).ToList(), StringComparer.OrdinalIgnoreCase);
                            // A neighbour shares the main airport's STARs: BITHO7 is MCO's and MLB's. Their charts' "expects"
                            // are read for each airport itself, since a chart lists which airports each one is for (BITHO7:
                            // LAMMA at 15,000 landing Melbourne, 12,000 landing Orlando).
                            if (_neighbours.Contains(w) && _world is { } mw) w.SharedArrivals = mw.Apt.Data.Arrivals;
                            w.Routes = routesDb.Routes;
                            w.NavData = nasrDb.Nav;
                            w.Learned = history.Profile(w.Apt.Icao);
                            // The new air core's live test (30 Dec): only when switched on, at the pilots' own airports, and only
                            // where this box has the airport's real-traffic bands.
                            w.SetAirCore(AirCoreOn && !_neighbours.Contains(w), AirCoreOn && !_neighbours.Contains(w) ? BandStore.Get(w.Apt.Icao, m => log.LogInformation("{m}", m)) : null);
                            // No ATIS here: the runways real traffic is using now (live adsb.lol positions).
                            if (w.AtisLanding.Count == 0) { var lr = liveRunways.Get(w.Apt); w.LiveLanding = lr.landing; w.LiveDeparting = lr.departing; }
                            else { w.LiveLanding = new(); w.LiveDeparting = new(); }
                            w.Locate ??= code => worldAirports.Find(code) is { } p ? (p.lat, p.lon) : null;
                            var icaoM = w.Apt.Icao;
                            w.MeterOf ??= l => MeterFor(icaoM, l);
                            var self = w;
                            w.CallsignInUse ??= cs => _callsigns.Any(kv => kv.Key != self && kv.Value.Contains(cs));
                            if (w == _world) UpdatePrep(w, _prep, _neighbours);
                            else if (w == _ahead) UpdatePrep(w, _aheadPrep, Array.Empty<TrafficWorld>());
                        }
                        if (w != _testWorld) w.TakeOverBudgetMs = 40;
                        // The world's clock is the server's own (user, 24 Dec: the sim's clock reached LAIA once a second, so
                        // every whole-sky aircraft stood still for three updates and jumped a second ahead on the fourth —
                        // ~60 jumps a minute each; and one pilot's sim clock set the time for everyone in LAIA World). The
                        // server's UTC (the NAS keeps it with a time server) moves smoothly every update; the sim's time is
                        // only compared, and a different time set in the sim is logged, never followed.
                        w.WeekMinute = WeekMinuteNow(); _clockSetMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        if (wlive && sim!.ZuluWeekMinute >= 0) NoteSimClock(sim.ZuluWeekMinute);
                        Part(w.Apt.Icao + " set-up");
                    }
                    t_cur = null;
                    // The airports step side by side, each on its own core (user, 10 Dec: the server PC sat at 1% while
                    // each airport waited for the one before — one slow airport held up all the traffic). Don't run
                    // traffic while nobody is flying (sim closed): it would all depart unseen.
                    {
                        var stepping = Worlds().Where(w => live || w.Flights.Any(f => f.Test)).ToList();
                        _callsigns = Worlds().ToDictionary(w => w, w => w.Flights.Where(f => !f.Done && f.Kind != "parked").Select(f => f.Callsign).ToHashSet());
                        var times = new System.Collections.Concurrent.ConcurrentDictionary<string, double>();
                        Parallel.ForEach(stepping, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, w =>
                        {
                            var sw1 = System.Diagnostics.Stopwatch.StartNew();
                            try { var nSteps = (int)Math.Ceiling(dt / 1.0); for (var si = 0; si < nSteps; si++) w.Step(dt / nSteps); }
                            catch (Exception ex) { log.LogWarning("{icao} step failed: {msg}", w.Apt.Icao, ex.Message); }
                            var ms1 = sw1.Elapsed.TotalMilliseconds;
                            // A slow airport says where its time went (user, 14 Dec, NAS: "KATL 1,1xx ms" every 20 s, nothing more).
                            times[ms1 >= 100 && w.StepPartsText(3) is { Length: > 0 } wp ? $"{w.Apt.Icao} ({wp})" : w.Apt.Icao] = ms1;
                        });
                        partSw.Restart();
                        foreach (var (k, v) in times.OrderByDescending(x => x.Value)) parts.Add((k, v));
                        Part("airports side by side");
                    }
                    _retiring.RemoveAll(w => w.Flights.Count == 0 || w.Flights.All(f => f.Kind == "parked"));
                    // LAIA's own track recording (map replay, and the log reviews): each world's log lines about an
                    // aircraft become markers where it was.
                    if (live)
                    {
                        foreach (var w in Worlds())
                        {
                            if (w == _testWorld || !_recorded.Add(w)) continue;
                            var inner = w.Log; var ww = w;
                            w.Log = s => { inner?.Invoke(s); TrackRecorder.Instance.Event(ww, s); };
                        }
                        TrackRecorder.Instance.Frame(Worlds().Where(w => w != _testWorld && !_retiring.Contains(w)));
                        // The recording read back and judged against real traffic (RecordedCheck), every 20 minutes.
                        foreach (var w in Worlds()) if (w != _testWorld) _shapeWorlds[w.Apt.Icao] = w;
                        if (DateTime.UtcNow - _lastRecordedCheck > TimeSpan.FromMinutes(20))
                        {
                            _lastRecordedCheck = DateTime.UtcNow;
                            var byIcao = new Dictionary<string, TrafficWorld>(_shapeWorlds);
                            _ = Task.Run(() =>
                            {
                                try
                                {
                                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                                    var files = TrackRecorder.Files().Select(f => f.name).Where(n => n.StartsWith("tracks-")).OrderBy(n => n, StringComparer.Ordinal).TakeLast(3)
                                        .Select(n => Path.Combine(TrackRecorder.Dir, n)).ToList();
                                    var found = RecordedCheck.Run(files, icao => byIcao.GetValueOrDefault(icao));
                                    foreach (var l in found) log.LogInformation("Recorded track: {line}", l);
                                    if (found.Count > 0)
                                    {
                                        Directory.CreateDirectory(Paths.LogsDir);
                                        File.AppendAllText(Path.Combine(Paths.LogsDir, $"recorded-check-{DateTime.Now:yyyy-MM-dd}.txt"), string.Join("\n", found) + "\n");
                                    }
                                }
                                catch (Exception ex) { log.LogInformation("Recorded-track check failed: {msg}", ex.Message); }
                            });
                        }
                    }
                    try { SelfTestStep(); } catch (Exception ex) { log.LogInformation("Self-test stopped: {msg}", ex.Message); _shadow = null; _shadowDoneFor = _shadowKey; }
                    // Stamped with the time the positions are for (they had carried the previous update's time: after a slow
                    // update its positions were stamped up to 2 s too early, and every aircraft seemed to leap).
                    _stampMs = stepToMs;
                    // Each pilot's own positions to draw (Release D2b): their drawing range, their scale.
                    foreach (var st in seats)
                    {
                        t_cur = st;
                        try { st.Snap = BuildSnapshot(); st.SnapAt = DateTime.UtcNow; } catch { st.Snap = null; }
                        try { if (st.Snap is { } sn && st.Live) CheckSmooth(sn); } catch { }
                    }
                    t_cur = null;
                    Part("positions for LAIA Sim");
                }
                finally { t_cur = null; }
            }
            catch (Exception ex) { log.LogWarning("Traffic step failed: {msg}", ex.Message); }
            perf.Tick(tickSw.Elapsed.TotalMilliseconds, lockMs, parts);
            try { lock (_gate) SafetyValve(now, tickSw.Elapsed.TotalMilliseconds); } catch (Exception ex) { log.LogInformation("Safety valve check failed: {msg}", ex.Message); }
        }
    }
}
