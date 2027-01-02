using Laia.Common.Airports;

namespace Laia.Server.TrafficCore;

/// <summary>Peak is a test setting: the airport's busiest hours from its real schedule, replayed now (not the real time).</summary>
/// <summary>
/// Off; Light, Medium and Busy fly a share of the real schedule (35%, 65%, all of it) under caps that grow with the
/// airport's size; Real world flies the whole real schedule with no caps; Peak is the stress test — the airport's busiest
/// 3 hours, replayed now, in full and with no caps.
/// </summary>
public enum TrafficLevel { Off, Light, Medium, Busy, RealWorld, Peak }

public sealed record AircraftIdentity(string Airline, string Type, string Callsign, string Other);

/// <summary>Supplies believable airlines, types and flight numbers (from installed models and schedules).</summary>
public interface IFlightSource
{
    /// <summary>
    /// A new aircraft (airline + type) that fits a gate of the given size (0 small, 1 medium, 2 heavy), from one of
    /// the given airlines when possible (the airlines the stand belongs to).
    /// </summary>
    AircraftIdentity NewAircraft(string airport, int maxGateSize, Random rng, IReadOnlyCollection<string>? airlines = null);
    /// <summary>A flight number and the other airport for this airline's next departure or arrival.</summary>
    (string callsign, string other) NewFlight(string airport, string airline, bool departure, Random rng, string type = "");
}

public sealed class Stop
{
    public double S;
    public int Runway = -1;     // runway being crossed, or -1
    public double ExitS;        // distance at which the runway is clear again
    public bool Cleared;
    /// <summary>When it started waiting at this hold line (NaN: not waiting), and whether that wait was logged.</summary>
    public double WaitSince = double.NaN;
    public bool WaitLogged, Rerouted;
    public double WaitLoggedAt;
    /// <summary>When it was cleared across; a crossing that hasn't moved on gives the runway back.</summary>
    public double ClearedAt = double.NaN, ClearedS;
    /// <summary>It has been on the runway it's crossing (so off it again means across).</summary>
    public bool Entered;
}

public sealed class Flight
{
    public required string Id;
    public required string Callsign;
    public required string Airline;
    public required string Type;
    public string Other = "";
    public required string Kind;   // parked | departure | arrival
    public required Perf P;
    public V2 Pos;
    public double AltFt, Heading, Ias, Gs, Vs, Pitch, Bank;
    public bool OnGround = true, Gear = true;
    public string Phase = "parked";
    public int Lights;
    public PathGeom? Path;
    public double S;
    public bool Reverse;
    public double MaxKt = 20;
    public readonly List<Stop> Stops = new();
    public AirportModel.ParkingSpot? Spot;
    public RunwayEnd? Rwy;
    public double Timer, PhaseTime, Age;
    /// <summary>When it parked at its gate after landing here (NaN: it didn't).</summary>
    public double ArrivedAt = double.NaN;
    /// <summary>Parked after landing between 23:00 and 06:00 airport local time: stays for its next flight (user, 24 Nov).</summary>
    public bool Overnight;
    public bool NoTurnLogged;
    /// <summary>When its departure pushes back (world time), for one placed at its gate ahead of it.</summary>
    public double PushAt = double.NaN;
    public double LiftoffTime = -1;
    public int OnRunway = -1;
    public int Reserve = -1;
    public bool Done, Test;
    public double ThrS;                     // arrival: distance along the path of the landing threshold
    public int HoldNode = -1, EntryNode = -1, StartNode = -1;
    public List<int> LineupNodes = new();   // nodes between the hold-short point and the runway
    public double BlockedFor;
    public Flight? BlockedBy, Ignore;
    public double IgnoreUntil;
    /// <summary>Everyone else in a standoff ring this one was told to go first in (not only the one it saw first).</summary>
    public HashSet<Flight>? IgnoreAll;
    /// <summary>The rest of its filed route (airways, fixes) from the hand-over to its STAR — flown before the STAR.</summary>
    public List<V2>? Via;
    /// <summary>Path distance where its last delay vector rejoins (no new one before it's back on its route).</summary>
    public double VectorRejoinS = double.NegativeInfinity;
    public int DelayVectors, RwySwitches;
    public string? HoldWhy; public bool HoldWhyLogged;
    public double RunwayStopFor, SpeedAt = -1e9;
    public int BreakOffs;
    /// <summary>Ramp: holding short for this push-back; stopped nose to nose since; when the push first waited.</summary>
    public string? AlleyHoldFor;
    public double NoseSince = double.NaN, PushHeldSince = double.NaN;
    public bool NoseLogged;
    public bool JunctionHeld, GoFirstFailed;
    public HashSet<int> LeftRunways = new();
    public string? LeaderCs;
    /// <summary>The last arrival on a crossing runway or close parallel its landing slot was moved behind (logged once).</summary>
    public string? DepNote;
    /// <summary>The last kind of change the route check refused for it (logged once per kind).</summary>
    public string? RefusedNote;
    public double GoFirstAt = -1, JhCheckAt = -1e9, JunctionHeldSince = -1e9, JunctionFreeUntil = -1e9;
    public (string name, Flight ahead)? JhLast;
    public string ExitNote = "";
    public bool ReplanFree;
    /// <summary>Departures: its number in its runway's departure order (0 when not in it: at the gate, boarding).</summary>
    public int DepSeq;
    /// <summary>Seconds its current delay vectors add (cleared when its route is built again); the planner counts
    /// without them. Whether the runway planner has seen it yet.</summary>
    public double DetourSec;
    public double PredLogAt = -999;
    public string? PushHoldNote;
    public double PushHoldStart = double.NaN;
    /// <summary>The real arrival flow it belongs to (the 30° sector it comes from, AirportProfile.Sector), or null.</summary>
    public int? FlowSector;
    public double FlowHdg = double.NaN;   // the runway heading it was measured from
    public bool Planned;
    /// <summary>A lower level to keep 1,000 ft under another of this airport's arrivals en route (NaN when none), until when.</summary>
    public double SepCeiling = double.NaN, SepUntil;
    /// <summary>Its climb rate set from the real departures it's flown like (13 Dec).</summary>
    public bool RealClimbFollowed;
    /// <summary>After a loss of separation with the user (13 Dec): kept 1,000 ft below them, or level where it is above
    /// them, until UserSepUntil; when the first action was taken and how many.</summary>
    /// <summary>The path last checked for its intercept onto the final (13 Dec).</summary>
    /// <summary>Gaps it gave way to crossings in (one at most), and when that gap ends (13 Dec).</summary>
    public int CrossYields; public double CrossYieldGapEnd = double.NegativeInfinity;
    /// <summary>Waiting for the user on the taxiways (13 Dec), and whether that was logged.</summary>
    public bool HeadOnHold, HeadOnLogged;
    /// <summary>When it started holding for the user (NaN: not holding), and when it last went first after both had waited.</summary>
    public double HeadOnSince = double.NaN, UserGoFirstAt = -1e9;
    /// <summary>Why it waits at a hold line to cross (for the logs and tests).</summary>
    public string CrossWhy = "";
    public object? InterceptCheckedPath; public double InterceptReplanAt = double.NegativeInfinity;
    public double UserSepCeil = double.NaN, UserSepFloor = double.NaN, UserSepUntil, UserSepActAt = double.NaN; public int UserSepSteps;
    public string? SepFrom;
    /// <summary>The descent's last aim, published floor held and ceilings from other traffic (for a missed restriction's log line).</summary>
    public double DbgWant = double.NaN, DbgFloor = double.NaN, DbgPlan = double.NaN;
    /// <summary>"At or above" restrictions (by their S) cancelled by an ATC level-off below them.</summary>
    public HashSet<double> FloorsCancelled = new();
    public int ChecksCancelled;
    public bool LandingChecked, WentAround, BlockedByUser;
    public double StuckFor;
    public double RerouteTime = -999;
    public double LastOrbit = -999;
    public string Route = "";               // procedure names for the control page
    /// <summary>Flown by the air core (step 2, 29 Dec): a real median way from the band, its speed and height kept inside it.</summary>
    public bool AirCore, RealGoAround;
    public double AirCoreRetimeAt = -1e9, AirCoreLeft = double.NaN;
    public AirCore.Way? AirCoreWay;
    public double AirCoreScale = 1, AirCorePlannedAt = -1e9;
    public bool AirCoreUrgent;
    /// <summary>The controller tools (ControllerTools.cs): the J-ring where it will roll onto the final, and ATPA's cone on it.</summary>
    public double JRingNm = double.NaN, JRingShortNm, JRingAt = -1e9, JRingAsked = -1e9, AtpaNeedNm = double.NaN, AtpaGapNm = double.NaN;
    public V2 JRingPos; public string AtpaState = "";
    /// <summary>The one it was last following on the approach (worked live): a new one, and its way is looked at again.</summary>
    public string? LiveLeadCs;
    /// <summary>Waiting before a taxi lane another is coming out of.</summary>
    public bool LaneUser, PushWayHeld; public List<int>? PushWay; public double PushWayAt = -1e9, PushWaySince = double.NaN, SideStepAt = -1e9; public string? PushWayNote, SideStepFor;
    /// <summary>No real way left from here that follows the pilot with enough room (said by the approach controller), when; and it was put ahead of him for it.</summary>
    public double NoFitAt = -1e9, NoFitNm; public string? NoFitBehind; public bool AheadNoFit;
    public Flight? LaneFor; public string? LaneSaid; public double LaneAt = -1e9, LaneSince, LaneFreeUntil = -1e9;
    /// <summary>Times its route was changed in flight by the planner.</summary>
    public double LetPassUntil = -1e9, UserCloseUntil = -1e9, UserCloseAskedAt = -1e9; public double UserClimbUntil = -1e9, UserCapUntil = -1e9, UserCapFt; public double AtpaLate; public int RouteChanges, TurnSteps, TurnedEarly; public double TurnAskedAt = -1e9; public bool BreakingOff; public double RouteChangedAt = -1e9, ScaleAt = -1e9, SpeedLogAt = -1e9, SpeedLogDv;
    public string AirCoreHow = "", AirCorePlanNote = "";
    public double[] AirCoreLo = Array.Empty<double>(), AirCoreGo = Array.Empty<double>(); public AirCore.Way? AirCoreLoFor;
    /// <summary>The ways in inside the real-data cone (shortest first), and how far inside the one flown is.</summary>
    internal List<TrafficWorld.ConeWay>? ConeWays;
    public double ConeInside = double.NaN;
    /// <summary>The length (nm to go) the next rebuild of its way in should be nearest to: spacing along the cone.</summary>
    public double ConeWantNm = double.NaN;
    public double ConeOutM;
    /// <summary>Re-planned onto the real-data path once already (in flight, off the cone), and the flag that asks the
    /// next build of its way in for only the real-data path from where it is.</summary>
    public bool ConeReplanned, ConeFollow;
    /// <summary>A departure that has been airborne 6,000 ft down its runway, past its end, or turned away (3-9-6).</summary>
    public bool DepClear;
    public string Reg = "";                 // registration (scheduled flights: the same airframe flies on)
    public string Title = "";               // exact model/livery (scheduled flights)
    public bool BrandChecked;
    public string? Brand;                   // the airline whose flight it is (DAL for a Delta Connection flight), when known
    public bool UserIsObstacle;
    public char Wake => _wake ??= Cwt.For(Type, P);
    /// <summary>Where it has been (for the live map): position, altitude and time, every few seconds.</summary>
    public readonly List<(V2 P, double AltFt, double T)> Trail = new();
    private char? _wake;
    /// <summary>Published speed limits along the path: distance along the path of the fix, and the limit (kt).</summary>
    public List<(double S, double Kt)> SpeedLimits = new();
    /// <summary>The procedure's altitude restrictions on the path: at the fix at S, at or above Min and at or below Max (0 = none).</summary>
    public List<(double S, double Min, double Max)> AltLimits = new();
    public string RealBandNote = "";
    public double BandAt = -99;
    public int BandN, BandHigh, BandLow, SpdN, SpdFast, SpdSlow;
    /// <summary>Beyond 45 nm, against the real flights between its two airports (their median height ± 1,000 ft).</summary>
    public int FarN, FarHigh, FarLow;
    public double BandWorstFt;
    public double CaptureNm = double.NaN, CaptureFt;
    /// <summary>The procedure restrictions still to be crossed (fix, altitude window, speed limit), to check they are met.</summary>
    public List<(double S, string Fix, double Min, double Max, double Kt)> Checks = new();
    public int ChecksMet;
    public List<string> ChecksMissed = new();
    /// <summary>The named fixes still ahead on the arrival (distance along the path), their predicted crossing times
    /// (world time, updated every 5 s), and the time predicted for each about 10 minutes before it (to measure it).</summary>
    public List<(double S, string Fix)> Fixes = new();
    /// <summary>The taxi nodes of the current ground route (to see which taxiway segments it will use, and which way).</summary>
    public List<int>? TaxiRoute;
    public List<(string Fix, double At)> FixEtas = new();
    public Dictionary<string, double> FixPred10 = new();
    /// <summary>A departure's predicted take-off time (world time, NaN until predicted), and what was predicted 10 and 5 minutes before.</summary>
    public string DepReport = "";
    public double GateTryTime = -999;
    /// <summary>A departure's climb stopped below crossing traffic (NaN: none), and when that was last checked.</summary>
    public double ClimbStop = double.NaN, ProbeAt = -99, ClimbHoldFt = double.NaN;
    public string? StoppedFor;
    /// <summary>The SID's top altitude (the chart's "maintain 7,000", NaN: none) and whether the climb above it was given.</summary>
    public double TopAltFt = double.NaN, ReleaseAt = -99, TopReachedAt = double.NaN;
    public string? RealFloorSaid;
    public V2 PushEnd; public double PushEndHdg = double.NaN;
    public double UserCatchIas = double.NaN;
    /// <summary>A departure closing in behind another: no faster than it (NaN: free). An arrival kept above another
    /// airport's traffic: not below this (NaN: free), and when it was last checked.</summary>
    public double DepSpeedCap = double.NaN, DescentFloor = double.NaN, DescentProbeAt = -99;
    /// <summary>The real departures this one is flown like (user, 12 Dec), and where on its path the runway ends.</summary>
    internal TrafficWorld.DepRefSet? DepRef;
    public double DepRefS0;
    public int DepBandN, DepBandHigh, DepBandLow, DepSpdN, DepSpdFast, DepSpdSlow; public double DepBandAt = -99;
    public string? FloorFor;
    /// <summary>A push then pull: the tow forward after the push (null when there is none).</summary>
    public List<V2>? PullPath;
    public double PullRadius;
    public bool ClimbReleased;
    public string TopSource = "";
    public double TakeoffAt = double.NaN, TakeoffPred10 = double.NaN, TakeoffPred5 = double.NaN, ReadyAt = double.NaN;
    /// <summary>Kept below the user at cruise (an arrival level with them starts down early); NaN: none.</summary>
    public double UserCeiling = double.NaN;
    /// <summary>Waiting at the runway for a release (an arrival being vectored across the way out); since when.</summary>
    public double ReleaseWaitSince = double.NaN;
    /// <summary>A long wait lined up on the runway has been logged (with why).</summary>
    public bool LinedUpWaitLogged;
    public string? ReleaseWaitFor;
    /// <summary>Held at the gate for its departure slot since (world time; NaN: not held), and whether that's over.</summary>
    public double GateHeldSince = double.NaN;
    /// <summary>Its place in the departure queue while held at the gate: when it was ready to go as the hold began.</summary>
    public double QueueReadyAt = double.NaN;
    public bool GateHoldDone;
    /// <summary>The planned departure route (planned when lining up, so the spacing can look at where it goes).</summary>
    public List<AirPoint>? DepPlan;
    /// <summary>The runway DepPlan was planned from: a different runway now (a runway change) means planning again.</summary>
    public RunwayEnd? DepPlanRwy; public List<AirPoint>? DepCharted;
    public string DepRoute = "";
    /// <summary>How its SID is flown ("pilot-nav", "hybrid", "vectors"), and the vectors chosen against the real-data cone.</summary>
    public string SidKind = "", DepConeNote = "";
    /// <summary>The hand-off to the whole sky: how far its whole-sky flight was (nm), and whether it was kept flying.</summary>
    public double CruiseCapFt = double.NaN;
    /// <summary>Slowed in trail behind another arrival on the same STAR (kt), until.</summary>
    public double TrailKt = double.NaN, TrailUntil;
    public double BoostKt = double.NaN, BoostUntil;
    /// <summary>Sped up to stay ahead of a pilot (the shared picture, 28 Dec): wins over an in-trail slow-down for traffic it has room behind.</summary>
    public double UserBoostKt = double.NaN, UserBoostUntil;
    /// <summary>The published floor ahead and where its fix is (kept through a rebuilt way in until the fix is passed).</summary>
    public (double alt, V2 pos)? HeldFloor;
    /// <summary>Asked to keep its speed up to a 5-mile final (for the one behind).</summary>
    public bool KeepSpeedTo5;
    public double? HandOffNm; public bool HandOffHeld; public double HandOffHeldAt = double.NaN;
    /// <summary>Why its SID was chosen, when real departures decided it.</summary>
    public string SidWhy = "";
    public double DepCourse = double.NaN;   // the track about 4 nm after the runway end
    public bool StableChecked;
    /// <summary>Predicted seconds to the threshold (updated every 5 s), its place in the landing order on its runway,
    /// and the landing times predicted 30, 10 and 5 minutes out (world time), to measure the prediction.</summary>
    public double EtaNominal = double.NaN;
    /// <summary>When the arrival manager last looked at moving it to a runway with less delay, and when it last moved it.</summary>
    public double RwyCheckAt = -999, RwySwitchAt = -999;
    /// <summary>Its place in the landing order: its unhindered time when first sequenced (NaN: not yet). Stretching its
    /// path (delay vectors, the trombone) doesn't change it, so it can't swap the order.</summary>
    public double OrderKey = double.NaN;
    /// <summary>The arrival it has been plainly in front of on the same way since PlainSince (the order swap after 15 s).</summary>
    public Flight? PlainAheadOf; public double PlainSince;
    /// <summary>Track nm to the threshold where its STAR starts and where it leaves the STAR (vectors/approach), as built.</summary>
    public double StarNm = double.NaN, AppNm = double.NaN;
    /// <summary>Broken off or gone around: placed behind everyone nearer the runway than it when re-sequenced.</summary>
    public bool Rejoin;
    /// <summary>Sequenced behind the user (it takes the delay; kept there unless the user falls clearly behind it).</summary>
    public bool BehindUser;
    // Ahead of the user when the user was 35 minutes or less from landing: stays ahead (the user's place doesn't flip
    // back and forth) unless the tie rule or a break-off moves it behind.
    public bool AheadOfUser;
    public double BehindUserAt = -1e9;
    public double BehindUserReleased = double.NegativeInfinity;
    /// <summary>Its place against the user decided (13 Dec): from then on it only changes by the sticky rules.</summary>
    public bool UserSideKnown;
    /// <summary>Since when the flying miles have said the other side (NaN: they don't), and how many times it changed side.</summary>
    public double UserSwapSince = double.NaN, UserPlainSince = double.NaN; public int UserSwaps;
    /// <summary>The real tracks off its STAR (shortest to longest), which one it flies, and where that one leaves the STAR.</summary>
    public List<(int cut, List<V2> pts, double lenNm)>? Fan;
    public int FanIdx = -1;
    public string? FanKey;
    public V2 FanLeave;
    public double FanAt = -999;
    /// <summary>The delay a longer way in was last asked for, and until when it isn't asked again for about the same
    /// (25 Dec, KBOS: the same arrival rebuilt 3–5 times for 1–3 nm more each time once the cone had nothing more).</summary>
    public double ConeAskedSec = double.NaN, ConeHoldUntil = -999;
    public double EtaSec = double.NaN, EtaAt = -999, Pred30 = double.NaN, Pred10 = double.NaN, Pred5 = double.NaN;
    public int Seq;
    /// <summary>Arrival manager: seconds this arrival must lose to land at its slot behind the one ahead (0 = none),
    /// and whether it's flying slower to lose it.</summary>
    public double Delay; public bool Slowed;
    /// <summary>Constant traffic manager: how far its predicted landing (at the speeds and route it's flying) is from its
    /// slot (s; + late, − early), and what it was at 100, 40 and 20 nm to go (NaN until passed).</summary>
    public double SlotDev = double.NaN, Dev100 = double.NaN, Dev40 = double.NaN, Dev20 = double.NaN;
    /// <summary>Arrival manager: the speed reduction assigned for the sequence (kt below the normal speeds, far out),
    /// whether its landing order is fixed (frozen, inside ~15 minutes), the slot it was frozen with, what the manager
    /// is doing with it (for the map), the gap to the one ahead, and when it was last vectored.</summary>
    public double SlowDv, SlowAt = -99, FrozenSlot, LastVector = -999, GapNm = double.NaN, GapSec = double.NaN;
    /// <summary>The learned controller's speed reduction by distance to go (Release 4b): how much of <see cref="SlowDv"/>
    /// it takes at each nm from 20 to 45 out (1 = all of it), worked out for the delay it was last asked to lose.</summary>
    public double[]? AtcSlowShape;
    /// <summary>How far it is off its path (m) — it flies the path, banking at most 25°, so a path tighter than that is flown wider.</summary>
    public double OffPath;
    /// <summary>Flown by its own turns (the path ahead is tighter than it can fly, or it's off it), not exactly on the path.</summary>
    public bool FlyingFree;
    /// <summary>The flown-path watch (user, 28 Nov: "Even one loop or unrealistic turn is a failure"): headings and
    /// positions every 5 s since the last go-around or break-off, what's been found (once per kind), and whether it's
    /// been established on its final.</summary>
    public readonly List<(double t, V2 p, double hdg, double alt)> Flown = new();
    public readonly HashSet<string> FlownFaults = new();
    public bool FlownOnFinal;
    public int GoAroundCount;
    /// <summary>Step 7 stage 3: when the technique models next look at it; a learned level-off (height, until when).</summary>
    public double TechAt = double.NaN, TechLevelFt = double.NaN, TechLevelUntil = double.NaN;
    /// <summary>Decisions taken from the learned techniques for this flight.</summary>
    public int LearnedCount;
    public bool FlownRearm;
    public string CrossNote = "";
    public double LinedUpWaitAt = -999;
    /// <summary>What on a crossing runway last kept it from going, the runway, and about how long until it's past.</summary>
    public (Flight who, RunwayEnd rwy, double sec)? CrossBlock;
    public double CrossNoteT = double.MaxValue;
    public double AtcSlowShapeFor = double.NaN;
    public bool Frozen;
    /// <summary>In the landing sequence: within 40 nm of its runway's approach end and at or below 8,000 ft above the
    /// field (or the lowest its procedure still requires there + 500 ft). Before that: spacing only.</summary>
    public bool InSeq;
    public string? MitBehind;
    public string Mgr = "";
    /// <summary>Cruise level of a flight handed over from the whole sky (0 for one started near the airport).</summary>
    public double CruiseFt;
    /// <summary>The STAR (with its entry transition) or SID (with its exit) chosen with the runway, so the two match.</summary>
    public (Procedure p, Transition? t)? StarPick, SidPick;
    public double LastHold = -999;
    /// <summary>When the base turn was last moved (the trombone), and how far out it is now (nm; NaN: no downwind ahead).</summary>
    public double TromboneAdd, LastTrombone = -999, BaseTurnNm = double.NaN, TromboneLoggedNm = double.NaN, TromboneLeft = double.NaN;

    public double AglFt(double groundFt) => OnGround ? 0 : Math.Max(0, AltFt - groundFt);

    public void SetPhase(string phase, double now)
    {
        if (Phase == phase) return;
        Phase = phase;
        PhaseTime = now;
    }
}

/// <summary>
/// The traffic simulation for one airport: parked aircraft, pushback, taxi, runway use, takeoff and climb
/// along the real departure procedure, arrivals along the real arrival and approach, spacing on final,
/// landing, runway exit and taxi to a gate. Pure logic (no simulator or network), so it can be tested offline.
/// </summary>
public sealed partial class TrafficWorld
{
    public const int Nav = 1, Beacon = 2, Strobes = 4, Landing = 8, Taxi = 16, Logo = 32, Wing = 64, Cabin = 128;
    /// <summary>Spread routine re-checks over updates by time (live); off in the tests, which must repeat exactly.</summary>
    public static bool SpreadWork = true;
    private const double G = 9.81;
    private const double Kt = Geo2.MpsPerKt;

    public AirportModel Apt { get; }
    public IFlightSource Source { get; }
    public Random Rng { get; }
    public Action<string> Log
    {
        // The wrapper calls the log it was made for, not whatever is set later: the server wraps a world's log in
        // another that calls the first (the track recorder), and calling the field here looped until the stack ran
        // out (0.1.336 restarting over and over with live traffic, 28 Nov).
        get
        {
            if (_logWrap is { } w) return w;
            var target = _log;
            return _logWrap = l => { if (_deferLog is { } b) { b.Add(l); return; } _recentLog.Enqueue($"{Time,6:0} {l}"); while (_recentLog.Count > 600) _recentLog.TryDequeue(out _); target(l); };
        }
        set { _log = value ?? (_ => { }); _logWrap = null; }
    }
    private Action<string> _log = _ => { };
    /// <summary>While the per-aircraft checks run on several cores, each one's log lines wait here and are written in order after.</summary>
    [ThreadStatic] private static List<string>? _deferLog;
    private readonly object _par = new();
    private Action<string>? _logWrap;
    /// <summary>The last few hundred lines logged (for what led up to an unrealistic turn).</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _recentLog = new();
    public List<Flight> Flights { get; } = new();
    public double Time { get; private set; }
    /// <summary>The surface wind (the METAR): it picks the runways and is used on the ground.</summary>
    public Wind Wind { get; set; }
    /// <summary>
    /// The wind every 500 ft from 0 to 45,000 ft MSL here (WindsAloft: the user's own sim wind where they've flown,
    /// the winds-aloft forecast elsewhere), so LAIA's aircraft fly in the same air as the user — at the same airspeed
    /// they have the same ground speed (user, 17 Nov). Null: the surface wind at every level.
    /// </summary>
    public Wind[]? Aloft { get; set; }

    /// <summary>The wind at an altitude (feet MSL).</summary>
    public Wind WindAt(double altFt) => Aloft is { Length: > 1 } a ? WindsAloft.FromProfile(a, altFt) : Wind;
    /// <summary>The traffic level. Changing it re-picks the runways (a busy airport may use a second, crossing runway).</summary>
    public TrafficLevel Level
    {
        get => _level;
        set
        {
            if (_level == value) return;
            var wasBusy = _level >= TrafficLevel.Medium;
            _level = value;
            var isBusy = value >= TrafficLevel.Medium;
            if (value != TrafficLevel.Peak) { _peakSet = false; _peakOffset = 0; PeakInfo = null; }
            if ((wasBusy != isBusy || value == TrafficLevel.Peak || _wasPeak) && ArrRwy is not null) SelectRunways(true);
            _wasPeak = value == TrafficLevel.Peak;
            if (value != TrafficLevel.Off) _levelChanged = true;
        }
    }
    /// <summary>The level changed while traffic runs: refit it at once (more or fewer aircraft), not only as new flights come.</summary>
    private bool _levelChanged;
    private TrafficLevel _level = TrafficLevel.Medium;
    public RunwayEnd? ArrRwy { get; private set; }
    /// <summary>Every landing runway in use (the ATIS can name several, e.g. Orlando's 35L and 36L); ArrRwy is the main one.</summary>
    public List<RunwayEnd> ArrRwys { get; private set; } = new();
    /// <summary>Every departure runway in use; DepRwy is the main one.</summary>
    public List<RunwayEnd> DepRwys { get; private set; } = new();
    /// <summary>The FAA preferred routes (which STAR and SID a flight files, by airport pair and flow), when loaded.</summary>
    public PreferredRoutes? Routes { get; set; }
    /// <summary>US fixes, navaids and airways (FAA NASR), to fly whole filed routes in the whole sky.</summary>
    public NavDb? NavData { get; set; }
    /// <summary>How many SIDs/STARs came from the preferred routes (vs. picked by direction).</summary>
    public int RoutesUsed { get; private set; }
    /// <summary>The airport's own published runway rules (read from its FAA AAUPs), when it has any.</summary>
    public AirportRules? Rules { get; set; }
    /// <summary>Where an airport is (lat, lon), for choosing the STAR from the origin and the SID towards the destination.</summary>
    public Func<string, (double lat, double lon)?>? Locate { get; set; }

    private AtisInfo _atis = new();
    /// <summary>What the real ATIS says is in use: it decides the runways and the approach; the wind is only the fallback.</summary>
    public AtisInfo Atis
    {
        get => _atis;
        set
        {
            value ??= new AtisInfo();
            if (value.Key == _atis.Key) { _atis = value; return; }
            _atis = value;
            if (ArrRwy is not null) SelectRunways();
        }
    }
    /// <summary>Sets the ATIS from one combined broadcast's text.</summary>
    public string? AtisText { get => _atis.Text; set => Atis = AtisParse.FromText(value); }
    public List<(string kind, string suffix, string runway)> AtisApproaches => _atis.Approaches;
    public List<string> AtisLanding => _atis.Landing;
    public List<string> AtisDeparting => _atis.Departing;
    /// <summary>The one approach every arrival to the landing runway flies (never a mix), e.g. "RNAV Y 31".</summary>
    public string? ApproachInUse { get; private set; }
    private readonly Dictionary<RunwayEnd, (Approach? app, string key, string? label)> _apps = new();
    // An approach is flown to the runway if its last point is on the final at least this far out (LGA's RNAV X 31 turns
    // onto its final only 1.6 nm out; KSLC's RNAV 35 ends at FORXS, about a mile out, and was refused at 1.2 nm — 6 Dec).
    private const double MinFinalNm = 0.3;
    public RunwayEnd? DepRwy { get; private set; }
    public V2? UserPos { get; set; }
    public bool UserOnGround { get; set; }
    public bool Automatic { get; set; } = true;
    /// <summary>While the airport is being prepared: no runways chosen until the ATIS, wind and rules are in.</summary>
    public bool HoldRunways { get; set; }
    public int Movements { get; private set; }
    /// <summary>The airport's real schedule; when set, traffic follows it instead of made-up flights.</summary>
    public ScheduleData? Schedule { get; set; }
    /// <summary>
    /// Made-up airline traffic when the airport has no schedule (tests, and the test airport). Off for real airports:
    /// no schedule means no airline service, and no airliners are made up for it (KPWK and KJVL, 15 Nov: airliners
    /// landing at an executive airport and a regional field with no airline flights).
    /// </summary>
    public bool GenericTraffic { get; set; } = true;
    /// <summary>Current time as minutes into the week (Monday 00:00 UTC = 0), from the simulator's clock.</summary>
    public double WeekMinute { get; set; } = -1;
    /// <summary>The gates the airlines really use here (learned from real flight data); overrides the scenery's assignments.</summary>
    public RealGates? Gates { get; set; }
    private GatePlan? _plan;
    private RealGates? _planFrom;
    private int _planVersion = -1;

    /// <summary>The current real-gate plan for this airport's scenery (null without real gate data).</summary>
    public GatePlan? Plan
    {
        get
        {
            var g = Gates;
            if (g is null) return null;
            if (!ReferenceEquals(g, _planFrom) || g.Version != _planVersion)
            {
                _planFrom = g;
                _planVersion = g.Version;
                try { _plan = new GatePlan(Apt, g); Log($"{Apt.Icao}: real gates from {g.Source}: {_plan.Describe()}"); }
                catch (Exception ex) { _plan = null; Log($"{Apt.Icao}: real gates couldn't be used: {ex.Message}"); }
            }
            return _plan;
        }
    }

    /// <summary>
    /// Real gate use learned from ADS-B (user, 14 Dec: "scenery developers aren't good at updating airlines to gates in
    /// their sceneries"): where each real arrival's ground track ended and each real departure's began — within 60 m of a
    /// stand (at KATL a median 37 m for arrivals, 59 m for departures) — counted by airline and by callsign.
    /// </summary>
    internal sealed class AdsbGateUse
    {
        public readonly Dictionary<AirportModel.ParkingSpot, Dictionary<string, int>> ByStand = new();
        public readonly Dictionary<string, Dictionary<AirportModel.ParkingSpot, int>> ByAirline = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Dictionary<AirportModel.ParkingSpot, int>> ByCallsign = new(StringComparer.OrdinalIgnoreCase);
        public int Tracks, Placed;
        /// <summary>The airlines that really use a stand (two flights or more, a tenth or more of its use).</summary>
        public List<string> Owners(AirportModel.ParkingSpot s) =>
            ByStand.TryGetValue(s, out var d) ? d.Where(kv => kv.Value >= 2 && kv.Value >= d.Values.Sum() * 0.1).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList() : new();
        public bool Knows(string airline) => ByAirline.TryGetValue(airline, out var d) && d.Values.Sum() >= 5;
    }
    private AdsbGateUse? _adsbGates;
    private AirportProfile? _adsbGatesFrom;

    internal AdsbGateUse? AdsbGates
    {
        get
        {
            if (Learned is not { Taxi.Count: > 0 } lp) return null;
            if (ReferenceEquals(lp, _adsbGatesFrom)) return _adsbGates;
            _adsbGatesFrom = lp;
            var u = new AdsbGateUse();
            var stands = Apt.Spots.Where(x => x.RadiusM >= 14).ToList();
            foreach (var t in lp.Taxi)
            {
                if (t.Callsign.Length < 4 || t.Points.Count == 0) continue;
                u.Tracks++;
                var q = t.Kind == "arrival" ? t.Points[^1] : t.Points[0];
                var p = Apt.Map.ToXY(q[0], q[1]);
                var best = stands.MinBy(x => (x.P - p).Length);
                if (best is null || (best.P - p).Length > 60) continue;
                u.Placed++;
                var al = t.Callsign[..3];
                (u.ByStand.TryGetValue(best, out var a) ? a : u.ByStand[best] = new())[al] = a?.GetValueOrDefault(al) + 1 ?? 1;
                var ba = u.ByAirline.TryGetValue(al, out var b) ? b : u.ByAirline[al] = new();
                ba[best] = ba.GetValueOrDefault(best) + 1;
                var bc = u.ByCallsign.TryGetValue(t.Callsign, out var c) ? c : u.ByCallsign[t.Callsign] = new();
                bc[best] = bc.GetValueOrDefault(best) + 1;
            }
            _adsbGates = u.Placed >= 20 ? u : null;
            if (_adsbGates is not null)
                Log($"{Apt.Icao}: real gate use from ADS-B: {u.Placed} of {u.Tracks} real ground tracks ended at a stand; {u.ByAirline.Count} airlines at {u.ByStand.Count} stands ({string.Join(", ", u.ByAirline.OrderByDescending(kv => kv.Value.Values.Sum()).Take(5).Select(kv => $"{kv.Key} {kv.Value.Count} stands"))})");
            return _adsbGates;
        }
    }

    /// <summary>
    /// Who uses a stand: the airlines real ADS-B shows there, then those AirLabs / SimRouteGen saw there; without real data
    /// for the stand, the scenery's airlines (except airlines whose real gates are known to be elsewhere).
    /// </summary>
    public IReadOnlyList<string> AirlinesAt(AirportModel.ParkingSpot s)
    {
        var plan = Plan;
        var adsb = AdsbGates;
        if (adsb?.Owners(s) is { Count: > 0 } ao) return plan is not null && plan.Owners.TryGetValue(s, out var po0) ? ao.Union(po0).ToList() : ao;
        if (plan is not null && plan.Owners.TryGetValue(s, out var o)) return o;
        return s.Airlines.Where(a => !(plan?.Knows(a) ?? false) && !(adsb?.Knows(a) ?? false)).ToList();
    }

    /// <summary>
    /// The brand a regional flight really flies for, from where it parks here (user, 14 Dec: "can we also use this data to
    /// ensure the right main paint for the regionals is correct?"): the airline that really uses the stands this callsign
    /// was seen at (ADS-B). Null when not seen, or the stands are shared.
    /// </summary>
    internal string? BrandFromParking(string callsign, string op)
    {
        if (AdsbGates is not { } u || !u.ByCallsign.TryGetValue(callsign, out var stands)) return null;
        var votes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (st, n) in stands)
            foreach (var owner in u.Owners(st).Where(a => !a.Equals(op, StringComparison.OrdinalIgnoreCase) && !RegionalOperators.Contains(a)))
                votes[owner] = votes.GetValueOrDefault(owner) + n;
        if (votes.Count == 0) return null;
        var top = votes.MaxBy(kv => kv.Value);
        return top.Value >= votes.Values.Sum() * 0.7 ? top.Key : null;   // clearly one airline's stands
    }
    internal static readonly HashSet<string> RegionalOperators = new(StringComparer.OrdinalIgnoreCase)
        { "SKW", "EDV", "RPA", "ENY", "JIA", "PDT", "ASH", "GJS", "QXE", "CPZ", "ASQ", "AWI", "UCA", "JZA", "SKV", "MES", "LOF", "HZT" };
    private readonly HashSet<string> _brandLogged = new();

    /// <summary>A regional flight's brand checked against where it really parks here; a disagreement with AIG is logged.</summary>
    private void CheckBrand(Flight f)
    {
        if (!RegionalOperators.Contains(f.Airline) || BrandFromParking(f.Callsign, f.Airline) is not { } real) return;
        if (string.Equals(f.Brand, real, StringComparison.OrdinalIgnoreCase)) return;
        if (_brandLogged.Add(f.Callsign)) Log($"{f.Callsign}: {(f.Brand is { Length: > 0 } b ? $"AIG says {b}" : "no brand known")}, real flights park at {real}'s stands at {Apt.Icao} — flown in {real} colours");
        f.Brand = real;
        f.Title = "";   // the AIG livery picked for the old brand: LAIA Sim picks again by the right brand
    }

    private int _nextId = 1;
    private double _nextDep = double.NaN, _nextArr = double.NaN, _lastRunwayCheck = -999;
    private bool _filled;

    public TrafficWorld(AirportModel apt, IFlightSource source, int seed = 0)
    {
        Apt = apt;
        Source = source;
        Rng = seed == 0 ? new Random() : new Random(seed);
    }

    // ------------------------------------------------------------------ levels

    /// <summary>
    /// Most aircraft at the airport, most moving at once, the made-up movements an hour (only without a real schedule) and
    /// the share of parking filled. Light, Medium and Busy caps grow with the airport (<see cref="SizeFactor"/>, up to
    /// double); Real world and Peak have no practical cap — the real schedule decides.
    /// </summary>
    private (int maxObjects, int maxActive, double movementsPerHour, double parkedFill) Budget
    {
        get
        {
            var (o, a, m, f) = Level switch
            {
                // No count of aircraft limits any level (user, 15 Nov: "the limits should never be aircraft on the ground,
                // but rather a percentage of that field's scheduled traffic"): the level is the share of the real schedule
                // (KeepAtLevel); these are only a runaway guard. What the sim draws is limited separately (the nearest 50,
                // 80 at Real world and Peak).
                TrafficLevel.Light => (400, 150, 10.0, 0.25),
                TrafficLevel.Medium => (400, 150, 20.0, 0.40),
                TrafficLevel.Busy => (400, 150, 32.0, 0.55),
                TrafficLevel.RealWorld => (400, 150, 40.0, 0.65),
                TrafficLevel.Peak => (400, 150, 44.0, 0.70),
                _ => (0, 0, 0.0, 0.0),
            };
            return (o, a, m, f);
        }
    }

    private ScheduleData? _sizeFor;
    private double _size = 1;
    /// <summary>
    /// How big the airport is, from its real schedule: its busiest hour's movements over 20 (what the base caps suit),
    /// between 1 and 2. A regional field stays at 1; a hub like Orlando gets double the room. 1 without a schedule.
    /// </summary>
    public double SizeFactor
    {
        get
        {
            var s = Schedule;
            if (s is null) return 1;
            if (!ReferenceEquals(s, _sizeFor))
            {
                _sizeFor = s;
                var me = Apt.Icao;
                var bins = new int[168];
                foreach (var l in s.Legs)
                {
                    if (l.Dep == me) bins[((l.DepMin % 10080 + 10080) % 10080) / 60]++;
                    if (l.Arr == me) bins[((l.ArrMin % 10080 + 10080) % 10080) / 60]++;
                }
                _size = Math.Clamp(bins.Max() / 20.0, 1, 2);
            }
            return _size;
        }
    }

    // ------------------------------------------------------------------ runways

    /// <summary>Crosswind component (kt) on a heading.</summary>
    private double Crosswind(double heading) => Math.Abs(V2.Cross(V2.FromBearing(heading), Wind.Vector));

    /// <summary>
    /// Picks the runways: the one most into the wind for landing, kept until the tailwind on it is more than
    /// 5 knots (as real airports do, so light shifting winds don't flip the airport). Departures use a parallel
    /// runway if there is one, else — when it's busy enough to matter — a crossing runway whose departures don't
    /// fly through the arrivals' final approach (LaGuardia: land 22, depart 13), else the landing runway.
    /// </summary>
    public void SelectRunways(bool force = false)
    {
        if (Apt.Ends.Count == 0) return;
        // Nothing chosen while the airport waits for its runway inputs (user, 10 Dec: "wait for the data then give the user
        // a runway" — KBGR gave the user 15 from a calm wind 2 minutes before the real-traffic pick, 33; KORD showed 10L for
        // a second before its ATIS; KMKE announced 25L, then 01L a second later): asked for runways by the set-up (the
        // pushback survey, the whole sky's planning, a spawn), it has none yet — every caller copes with that.
        if (HoldRunways) return;
        var usable = Apt.Ends.Where(e => e.LengthM >= 1400).ToList();
        if (usable.Count == 0) usable = Apt.Ends.ToList();
        bool WindOk(RunwayEnd e) => Wind.Headwind(e.Heading) >= -5 && Crosswind(e.Heading) <= 20;
        // The Peak test replays the busiest real hours, but the ATIS and live traffic are today's, right now (KORD, 18 Nov
        // at 23:00 local: one landing runway, six closed for the night, under a Monday-afternoon rush — every arrival was
        // queued for 27C). In the Peak test the runways are the ones real traffic used on the learned days in this wind,
        // with no night closures.
        var peak = Level == TrafficLevel.Peak;
        // Closed runways (from the ATIS) are never used.
        if (!peak) usable = usable.Where(e => !_atis.Closed.Contains(e.Ident)).ToList();
        if (usable.Count == 0) return;
        // The real ATIS always decides when it names the runways; the wind is only the fallback.
        // Every runway it names is used: several landing runways (Orlando lands 35L and 36L) and several departure runways.
        List<RunwayEnd> Ends(IEnumerable<string> ids, bool dep = false) => AtisEnds(ids, dep);
        if (peak && PeakConfig(usable, Ends) is { } pc)
        {
            // Peak (user, 22 Nov: "for Peak I would not change ops unless the tailwind component is greater than five
            // knots"): once set, the runways stay while no landing runway has more than 5 kt of tailwind — calm, a few
            // knots more or a swing of the wind don't turn the airport round (KLGA Peak, 22 Nov: six changes in the night
            // between 22/31 and 31/31 as the wind wavered round 050 at 0–11 kt). Only better information (the ATIS, the
            // learned days, after the wind alone) or a new start replaces them sooner.
            var keep = !force && ArrRwys.Count > 0 && ArrRwys.All(e => Apt.Ends.Contains(e) && Wind.Headwind(e.Heading) >= -5) && pc.rank <= _peakRank;
            if (keep) return;
            if (!force && ArrRwys.Count > 0 && !pc.arr.SequenceEqual(ArrRwys) && UserRunwayHeld(pc.arr)) return;
            if (!ArrRwys.SequenceEqual(pc.arr) || !DepRwys.SequenceEqual(pc.dep))
                Log($"Runways in use at {Apt.Icao}: landing {string.Join(", ", pc.arr.Select(e => e.Ident))}, departing {string.Join(", ", pc.dep.Select(e => e.Ident))} ({pc.why}; wind {Wind.FromDeg:000} at {Wind.Kt:0} kt)");
            _peakRank = pc.rank; _lastRunwayChange = Time;
            ArrRwys = pc.arr; DepRwys = pc.dep; ArrRwy = pc.arr[0]; DepRwy = pc.dep[0];
            return;
        }
        var atisArrs = peak ? new List<RunwayEnd>() : Ends(AtisLanding);
        if (atisArrs.Count > 0)
        {
            var atisDeps = Ends(AtisDeparting, true);
            if (atisDeps.Count == 0) atisDeps = DepsWhenAtisUnmatched(usable, atisArrs);
            // The main departure runway is one not also used for landing, when there is one.
            atisDeps = atisDeps.OrderBy(e => atisArrs.Any(a => a.Runway == e.Runway) ? 1 : 0).ThenByDescending(e => e.LengthM).ToList();
            if (!ArrRwys.SequenceEqual(atisArrs) || !DepRwys.SequenceEqual(atisDeps))
                Log($"Runways in use at {Apt.Icao}: landing {string.Join(", ", atisArrs.Select(e => e.Ident))}, departing {string.Join(", ", atisDeps.Select(e => e.Ident))} (from the real ATIS{(!string.IsNullOrEmpty(_atis.CodeArr) ? " info " + _atis.CodeArr : "")}; wind {Wind.FromDeg:000} at {Wind.Kt:0} kt)");
            ArrRwys = atisArrs; DepRwys = atisDeps;
            ArrRwy = atisArrs[0];
            DepRwy = atisDeps[0];
            return;
        }
        // No ATIS: what real traffic is doing ranks above the wind (user rule) — first what it's doing now (live
        // positions), then what it did on the learned day in this wind (real tracks, M6); the wind rule is the last resort.
        if (RealConfig(usable) is { } rc)
        {
            var differs = !ArrRwys.SequenceEqual(rc.arr) || !DepRwys.SequenceEqual(rc.dep);
            // Back from live traffic to the learned days counts too (21 Nov, CYUL: learned 24L/24R → live 24R → learned
            // 24L/24R eight minutes later, while the user sat at the gate).
            if (differs && ArrRwys.Count > 0 && (rc.why.Contains("live traffic") || _rwyFromLive))
            {
                // Live traffic flickers between configurations (CYYC, 13 Nov: 17R → 17R+17L → 17L → 17L+17R in 4 minutes,
                // as the last few arrivals happened to use one or the other). A change from it must be seen for 10
                // minutes running, and at most one every 20 minutes.
                var sig = string.Join(",", rc.arr.Select(e => e.Ident)) + "/" + string.Join(",", rc.dep.Select(e => e.Ident));
                if (sig != _livePendingSig) { _livePendingSig = sig; _livePendingSince = Time; }
                if (!force && (Time - _livePendingSince < 600 || Time - _lastRunwayChange < 1200)) return;
            }
            if (differs && !force && UserRunwayHeld(rc.arr)) return;
            if (differs) { _lastRunwayChange = Time; _livePendingSig = ""; _rwyFromLive = rc.why.Contains("live traffic"); }
            if (!ArrRwys.SequenceEqual(rc.arr) || !DepRwys.SequenceEqual(rc.dep))
                Log($"Runways in use at {Apt.Icao}: landing {string.Join(", ", rc.arr.Select(e => e.Ident))}, departing {string.Join(", ", rc.dep.Select(e => e.Ident))} ({rc.why}; wind {Wind.FromDeg:000} at {Wind.Kt:0} kt)");
            ArrRwys = rc.arr; DepRwys = rc.dep; ArrRwy = rc.arr[0]; DepRwy = rc.dep[0];
            return;
        }
        RunwayEnd best;
        if (Wind.Kt < 4 && ArrRwy is not null && usable.Contains(ArrRwy) && !force) best = ArrRwy;
        else if (Wind.Kt < 4) best = usable.OrderByDescending(e => e.LengthM).First();
        else
        {
            // Like a real tower: the main (longest) runway whenever it's within limits (crosswind 20, tailwind 5),
            // the end more into the wind; only a shorter runway when the main one is out of limits.
            var ok = usable.Where(WindOk).ToList();
            best = ok.Count > 0
                ? ok.OrderByDescending(e => Math.Round(e.LengthM / 100)).ThenByDescending(e => Wind.Headwind(e.Heading)).First()
                : usable.OrderByDescending(e => Wind.Headwind(e.Heading)).ThenByDescending(e => e.LengthM).First();
        }
        // Keep the current runways unless the tailwind on the landing runway gets above 5 knots.
        if (!force && ArrRwy is not null && usable.Contains(ArrRwy) && WindOk(ArrRwy) && (DepRwy is null || WindOk(DepRwy) || DepRwy == ArrRwy)) return;
        var group = usable.Where(e => Math.Abs(Geo2.Diff(e.Heading, best.Heading)) < 25).OrderByDescending(e => e.LengthM).ToList();
        var arr = group[0];
        var dep = group.Skip(1).FirstOrDefault(e => e.Runway != arr.Runway && e.LengthM >= 2000);
        if (dep is null && Level >= TrafficLevel.Medium)
        {
            var nm = Geo2.MPerNm;
            dep = usable.Where(e => e.Runway != arr.Runway && e.LengthM >= 1900 && WindOk(e) && Crossing(arr, e) is not null)
                .Where(e =>
                {
                    // The departure's first miles must stay clear of the final approach to the landing runway.
                    var a0 = e.FarEnd; var a1 = e.FarEnd + e.Dir * (6 * nm);
                    var f0 = arr.Threshold - arr.Dir * (12 * nm); var f1 = arr.Threshold - arr.Dir * (0.5 * nm);
                    return !SegmentsCross(a0, a1, f0, f1) && Math.Abs(Geo2.Diff(e.Heading, arr.Heading + 180)) > 30;
                })
                .OrderByDescending(e => Math.Round(Wind.Headwind(e.Heading) / 3)).ThenByDescending(e => e.LengthM).FirstOrDefault();
        }
        dep ??= arr;
        if (ArrRwy != arr && !force && UserRunwayHeld(new() { arr })) return;
        if (ArrRwy != arr || DepRwy != dep) Log($"Runways in use at {Apt.Icao}: landing {arr.Ident}, departing {dep.Ident} (wind {Wind.FromDeg:000} at {Wind.Kt:0} kt)");
        ArrRwy = arr;
        DepRwy = dep;
        ArrRwys = new() { arr };
        DepRwys = new() { dep };
        if (peak) _peakRank = 0;
    }

    private int _peakRank = -1;

    /// <summary>
    /// The Peak test's runways: the real ATIS first (user, 22 Nov: "This is a field with an ATIS, which is supposed to be
    /// the first and most deciding factor"), with the runways real traffic also uses that way round added back when it
    /// names fewer (a night configuration: KORD, 18 Nov, one landing runway and six closed under a daytime rush). Without
    /// an ATIS, the learned days in this wind. rank: 2 ATIS, 1 learned days; null when neither (the wind decides).
    /// </summary>
    private (List<RunwayEnd> arr, List<RunwayEnd> dep, string why, int rank)? PeakConfig(List<RunwayEnd> usable, Func<IEnumerable<string>, bool, List<RunwayEnd>> ends)
    {
        var learned = RealConfig(usable);
        var aA = ends(AtisLanding, false);
        if (aA.Count == 0) return learned is { } l0 ? (l0.arr, l0.dep, l0.why + ", Peak test", 1) : null;
        var aD = ends(AtisDeparting, true);
        if (aD.Count == 0) aD = DepsWhenAtisUnmatched(usable, aA);
        aD = aD.OrderBy(e => aA.Any(a => a.Runway == e.Runway) ? 1 : 0).ThenByDescending(e => e.LengthM).ToList();
        var why = $"from the real ATIS{(!string.IsNullOrEmpty(_atis.CodeArr) ? " info " + _atis.CodeArr : "")}";
        if (learned is { } l)
        {
            var addA = l.arr.Where(e => !aA.Contains(e) && Math.Abs(Geo2.Diff(e.Heading, aA[0].Heading)) < 60).ToList();
            var addD = DeparturesWith(aA.Concat(addA).ToList()) is { Count: > 0 } dw && dw.Values.Sum() >= 20
                ? l.dep.Concat(dw.OrderByDescending(kv => kv.Value).Where(kv => kv.Value * 10 >= dw.Values.Max()).Select(kv => usable.FirstOrDefault(u => u.Ident == kv.Key)).Where(e => e is not null).Select(e => e!))
                    .Distinct().Where(e => !aD.Contains(e) && !aA.Concat(addA).Any(a => a.Runway == e.Runway) && Math.Abs(Geo2.Diff(e.Heading, aA[0].Heading)) < 100 && Wind.Headwind(e.Heading) >= -5).ToList()
                : new List<RunwayEnd>();
            // Only when the ATIS names fewer than real traffic uses that way round (a night configuration).
            if (aA.Count >= l.arr.Count(e => Math.Abs(Geo2.Diff(e.Heading, aA[0].Heading)) < 60)) addA.Clear();
            if (aD.Count >= l.dep.Count) addD.Clear();
            if (addA.Count + addD.Count > 0)
            {
                aA = aA.Concat(addA).ToList(); aD = aD.Concat(addD).ToList();
                why += $", with {string.Join(", ", addA.Concat(addD).Select(e => e.Ident))} added as real traffic uses them that way round (the ATIS's night configuration isn't the replayed rush's)";
            }
        }
        return (aA, aD, why + ", Peak test", 2);
    }

    private readonly HashSet<string> _atisNoted = new();

    /// <summary>
    /// The runway ends an ATIS names. A number without its L/C/R ("departing 24, 25" at KLAX, 14 Dec) is one of that
    /// number's runways, and the real data picks which: those real departures (arrivals) used within a fifth of the most
    /// used of them (KLAX 25: 25R 6,286, 25L 240 → 25R); with no real data, for departures those not landing, else all.
    /// A name with no such runway is logged, never quietly dropped (0.1.376 departed every KLAX flight off 25L, the
    /// landing runway, because "24" and "25" matched nothing).
    /// </summary>
    private List<RunwayEnd> AtisEnds(IEnumerable<string> ids, bool dep)
    {
        var res = new List<RunwayEnd>();
        foreach (var id in ids)
        {
            if (_atis.Closed.Contains(id)) continue;
            if (Apt.Ends.FirstOrDefault(e => e.Ident == id) is { } exact) { res.Add(exact); continue; }
            var num = id.TrimEnd('L', 'C', 'R');
            var cands = id.Length == num.Length && int.TryParse(num, out var n)
                ? Apt.Ends.Where(e => int.TryParse(e.Ident.TrimEnd('L', 'C', 'R'), out var en) && en == n && !_atis.Closed.Contains(e.Ident)).ToList()
                : new List<RunwayEnd>();
            if (cands.Count == 0)
            {
                if (_atisNoted.Add("none " + id)) Log($"{Apt.Icao}: the ATIS names runway {id} {(dep ? "for departures" : "for landing")} — there's no such runway here; left out");
                continue;
            }
            int Count(RunwayEnd e) => dep ? (Learned?.Departures.TryGetValue(e.Ident, out var d) == true ? d!.Count : 0)
                                          : (Learned?.Arrivals.TryGetValue(e.Ident, out var a) == true ? a!.Count : 0);
            var max = cands.Max(Count);
            List<RunwayEnd> pick;
            string why;
            if (max > 0) { pick = cands.Where(e => Count(e) * 5 >= max).ToList(); why = "real " + (dep ? "departures" : "arrivals") + ": " + string.Join(", ", cands.OrderByDescending(Count).Select(e => $"{e.Ident} {Count(e):N0}")); }
            else if (dep && cands.Where(e => !AtisLanding.Contains(e.Ident)).ToList() is { Count: > 0 } notLanding) { pick = notLanding; why = "no real data; the one not landing"; }
            else { pick = cands; why = "no real data"; }
            res.AddRange(pick);
            var key = $"{id}>{string.Join("/", pick.Select(e => e.Ident))}";
            if (_atisNoted.Add(key)) Log($"{Apt.Icao}: the ATIS says runway {id} {(dep ? "for departures" : "for landing")} without L/C/R — {string.Join(", ", pick.Select(e => e.Ident))} ({why})");
        }
        return res.Distinct().OrderByDescending(e => e.LengthM).ToList();
    }

    /// <summary>
    /// The ATIS named departure runways but none matched: the runways real traffic departs in this direction (the learned
    /// days), never quietly the landing runway; only with no real data the main landing runway, logged.
    /// </summary>
    private List<RunwayEnd> DepsWhenAtisUnmatched(List<RunwayEnd> usable, List<RunwayEnd> arrs)
    {
        if (AtisDeparting.Count > 0 && RealConfig(usable) is { } rc && rc.dep.Where(e => Math.Abs(Geo2.Diff(e.Heading, arrs[0].Heading)) < 60).ToList() is { Count: > 0 } rd)
        {
            if (_atisNoted.Add("unmatched " + string.Join(",", rd.Select(e => e.Ident))))
                Log($"{Apt.Icao}: the ATIS's departure runways ({string.Join(", ", AtisDeparting)}) match none here — departing {string.Join(", ", rd.Select(e => e.Ident))} as real traffic does this way round");
            return rd;
        }
        if (AtisDeparting.Count > 0 && _atisNoted.Add("fallback")) Log($"{Apt.Icao}: the ATIS's departure runways ({string.Join(", ", AtisDeparting)}) match none here and there's no real data — departing {arrs[0].Ident}, the main landing runway");
        return new() { arrs[0] };
    }

    private string _livePendingSig = "";
    private double _livePendingSince, _lastRunwayChange = double.NegativeInfinity;

    /// <summary>
    /// The user's landing runway isn't taken away below 10,000 ft (user, 13 Nov: "never below 10,000 ft"): a new
    /// configuration without it waits until the user has landed (or climbs back above 10,000 ft).
    /// </summary>
    private bool UserRunwayHeld(List<RunwayEnd> newArrs)
    {
        if (UserArr is not { Rwy: { } ur } || UserAltFt >= 10000 || newArrs.Contains(ur)) return false;
        if (!_userHoldLogged) { _userHoldLogged = true; Log($"Runway change at {Apt.Icao} to landing {string.Join("/", newArrs.Select(e => e.Ident))} waits: you're landing {ur.Ident} below 10,000 ft"); }
        return true;
    }
    private bool _userHoldLogged;

    /// <summary>Runways real traffic is landing on and departing from right now (live adsb.lol / adsb.fi positions), set by the server.</summary>
    public List<string> LiveLanding { get; set; } = new();
    public List<string> LiveDeparting { get; set; } = new();

    /// <summary>
    /// The runway configuration real traffic shows: live traffic first (both lists, or landing only — then departures
    /// use the same runways); otherwise the learned day's most used runways among those not out of limits in today's
    /// wind (tailwind up to 10 kt, crosswind 25), with parallels used at least a quarter as much. Null when neither.
    /// </summary>
    private bool _rwyFromLive;

    /// <summary>Take-offs (learned samples) per runway within 15 minutes of a landing on one of these runways.</summary>
    private Dictionary<string, int> DeparturesWith(List<RunwayEnd> arr)
    {
        var res = new Dictionary<string, int>();
        if (Learned is null) return res;
        var ids = arr.Select(a => a.Ident).ToHashSet();
        var lands = Learned.Samples.Where(x => x.Kind == "arrival" && ids.Contains(x.Runway) && x.T > 0).Select(x => x.T).OrderBy(t => t).ToList();
        if (lands.Count == 0) return res;
        foreach (var d in Learned.Samples)
        {
            if (d.Kind != "departure" || d.T <= 0) continue;
            var i = lands.BinarySearch(d.T - 900); if (i < 0) i = ~i;
            if (i < lands.Count && lands[i] <= d.T + 900) res[d.Runway] = res.GetValueOrDefault(d.Runway) + 1;
        }
        return res;
    }

    private (List<RunwayEnd> arr, List<RunwayEnd> dep, string why)? RealConfig(List<RunwayEnd> usable)
    {
        List<RunwayEnd> Map(IEnumerable<string> ids) => ids.Select(id => usable.FirstOrDefault(e => e.Ident == id)).Where(e => e is not null).Select(e => e!).Distinct().ToList();
        // Only a runway LAIA's airliners can use and real airline traffic does (6 Dec, KMLB: live traffic on 09L, 6,000 ft
        // — 0 of 123 learned airline arrivals — took the airport there): long enough for a narrowbody, and, where the
        // learned days know 30 or more arrivals (departures), one that had at least 3% of them.
        bool Fit(RunwayEnd e, Dictionary<string, AirportProfile.RunwayArrivals>? arrs, IReadOnlyDictionary<string, AirportProfile.RunwayDepartures>? deps)
        {
            if (e.LengthM < Perf.Narrowbody.MinRunwayM) return false;
            if (arrs is not null) { var tot = arrs.Values.Sum(v => v.Count); if (tot >= 30 && (arrs.TryGetValue(e.Ident, out var r) ? r.Count : 0) < tot * 0.03) return false; }
            if (deps is not null) { var tot = deps.Values.Sum(v => v.Count); if (tot >= 30 && (deps.TryGetValue(e.Ident, out var r) ? r.Count : 0) < tot * 0.03) return false; }
            return true;
        }
        var la = Level == TrafficLevel.Peak ? new List<RunwayEnd>() : Map(LiveLanding).Where(e => Fit(e, Learned?.Arrivals, null)).ToList();
        var ld = Level == TrafficLevel.Peak ? new List<RunwayEnd>() : Map(LiveDeparting).Where(e => Fit(e, null, Learned?.Departures)).ToList();
        // Tailwind up to 5 kt (7 for one already in use, so the wind wavering at the limit doesn't turn the airport round
        // and back: 21 Nov, KATL Peak flipped west → east → west at 060–070° 10–12 kt with a 10 kt limit, each flip
        // followed by break-offs and a ground jam).
        bool Ok(RunwayEnd e) => Wind.Kt < 4 || (Wind.Headwind(e.Heading) >= (ArrRwys.Contains(e) || DepRwys.Contains(e) ? -7 : -5) && Crosswind(e.Heading) <= 25);
        List<RunwayEnd> Top(IEnumerable<(string id, int n)> counts)
        {
            var c = counts.Select(x => (e: usable.FirstOrDefault(u => u.Ident == x.id), x.n)).Where(x => x.e is not null && Ok(x.e!) && x.n >= 3)
                .OrderByDescending(x => x.n).ThenByDescending(x => Wind.Headwind(x.e!.Heading)).ToList();
            if (c.Count == 0) return new();
            var top = c[0];
            // Peak replays the busiest hours: a runway with a tenth of the main one's traffic that way joins (KATL 10/28,
            // about 20% of 08L's and 13% of 26R's — the third arrival runway of the rushes); otherwise a quarter.
            var share = Level == TrafficLevel.Peak ? 10 : 4;
            return c.Where(x => x.e == top.e || (x.n * share >= top.n && Math.Abs(Geo2.Diff(x.e!.Heading, top.e!.Heading)) < 30)).Select(x => x.e!).ToList();
        }
        if (la.Count > 0 || ld.Count > 0)
        {
            if (la.Count == 0) la = ld.Take(1).ToList();
            var why = "from live traffic, adsb.lol / adsb.fi";
            if (ld.Count == 0)
            {
                // Live traffic shows the landings only: departures off the runways the learned days departed from the
                // same way round, not on top of the landings (CYYZ, 17 Nov: landing and departing 24R at Busy, while
                // real traffic departs 23 — go-arounds, vectors and holds followed).
                if (Learned is not null)
                {
                    var lv = Top(Learned.Departures.Select(kv => (kv.Key, kv.Value.Count)))
                        .Where(d => la.Any(a => Math.Abs(Geo2.Diff(a.Heading, d.Heading)) < 60)).ToList();
                    if (lv.Count > 0) { ld = lv; why = "landing from live traffic (adsb.lol / adsb.fi), departing as the learned days did"; }
                }
                if (ld.Count == 0) ld = la.ToList();
            }
            return (la, ld, why);
        }
        if (Learned is null) return null;
        var arr = Top(Learned.Arrivals.Select(kv => (kv.Key, kv.Value.Count)));
        var dep = Top(Learned.Departures.Select(kv => (kv.Key, kv.Value.Count)));
        if (arr.Count == 0) return null;
        // The departure runways real traffic used together with these landing runways (take-offs within 15 minutes of a
        // landing on them), not simply the most used ones overall (22 Nov, KLGA Peak: landing 31 came with departing 31 —
        // LaGuardia's busiest departure runway, but when it lands 31 it departs 04: 174 of 180 take-offs).
        var together = DeparturesWith(arr);
        if (together.Values.Sum() >= 20 && Top(together.Select(kv => (kv.Key, kv.Value))) is { Count: > 0 } tg) dep = tg;
        // Departures off the learned day must be the same way round as today's landings.
        dep = dep.Where(d => arr.Any(a => Math.Abs(Geo2.Diff(a.Heading, d.Heading)) < 100)).ToList();
        if (dep.Count == 0) dep = arr.ToList();
        return (arr, dep, $"as real traffic used them on {Learned.Day} in a wind like today's (adsb.lol)");
    }

    /// <summary>
    /// The fastest it can be in the turns on its path in the next 20 s at 28° of bank (indicated, kt): an airliner
    /// doesn't speed up through a turn it couldn't then fly — it finishes the turn first.
    /// </summary>
    private double CurveCapIas(Flight f)
    {
        if (f.Path is not { } p || f.OnGround) return double.MaxValue;
        var minR = double.MaxValue;
        var look = Math.Max(f.Gs, 150) * Kt * 20;
        for (var d = 0.0; d <= look; d += 200)
        {
            var k = Math.Abs(p.At(Math.Min(p.Length, f.S + d)).k);
            if (k > 1e-7) minR = Math.Min(minR, 1 / k);
        }
        if (minR == double.MaxValue) return double.MaxValue;
        var tasKt = Math.Sqrt(G * Math.Tan(28 * Math.PI / 180) * minR) / Kt;
        return Math.Min(tasKt, Wind.Cas(tasKt, f.AltFt));
    }

    private static bool SegmentsCross(V2 a0, V2 a1, V2 b0, V2 b1)
    {
        double C(V2 o, V2 a, V2 b) => V2.Cross(a - o, b - o);
        var d1 = C(b0, b1, a0); var d2 = C(b0, b1, a1); var d3 = C(a0, a1, b0); var d4 = C(a0, a1, b1);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    /// <summary>Where two runways cross: the distance from each end's threshold to the intersection. Null if they don't.</summary>
    private static (double alongA, double alongB)? Crossing(RunwayEnd a, RunwayEnd b)
    {
        if (a.Runway == b.Runway || !SegmentsCross(a.Threshold, a.FarEnd, b.Threshold, b.FarEnd)) return null;
        var r = a.FarEnd - a.Threshold; var q = b.FarEnd - b.Threshold;
        var t = V2.Cross(b.Threshold - a.Threshold, q) / V2.Cross(r, q);
        var x = a.Threshold + r * t;
        return (a.Along(x), b.Along(x));
    }

    /// <summary>
    /// The route check (user, 27 Nov: "we've been dealing with these loops every single release"): every way in an
    /// arrival is given — built at the start, a real track picked off its STAR, a downwind stretched or brought in, a
    /// vector — must be one an aircraft could sensibly fly, whichever part of LAIA built it. Checked from the first point
    /// to the threshold (index <paramref name="thrIndex"/>): it never crosses its own track (a loop, by definition); it
    /// doesn't turn through more than one and a half circles; once on its final (lined up within 0.3 nm, going the
    /// runway's way) it doesn't leave it again (KSFO, 27 Nov: UAL436 4 nm from joining 28R taken north across the bay
    /// and round again); and it isn't far longer than the way it has to go. The reason, or null when it passes.
    /// </summary>
    internal static string? RouteProblem(IReadOnlyList<V2> pts, int thrIndex, RunwayEnd rwy)
    {
        var nm = Geo2.MPerNm;
        var n = Math.Min(thrIndex, pts.Count - 1);
        if (n < 2) return null;
        // Crossing itself (segments of 30 m or more; neighbours share a point and don't count).
        var seg = new List<(V2 a, V2 b, int i)>();
        for (var i = 0; i < n; i++) if ((pts[i + 1] - pts[i]).Length >= 30) seg.Add((pts[i], pts[i + 1], i));
        for (var x = 0; x < seg.Count; x++)
            for (var y = x + 2; y < seg.Count; y++)
            {
                if (seg[y].i - seg[x].i < 2) continue;
                if (SegmentsCross(seg[x].a, seg[x].b, seg[y].a, seg[y].b, out var at))
                    return $"it crosses its own track {(rwy.Threshold - at).Length / nm:0.0} nm from the runway";
            }
        // Turning.
        double turn = 0; double? last = null;
        for (var i = 0; i < n; i++)
        {
            var d = pts[i + 1] - pts[i];
            if (d.Length < 30) continue;
            if (last is { } lb) turn += Math.Abs(Geo2.Diff(lb, d.Bearing));
            last = d.Bearing;
        }
        if (turn > 540) return $"it turns through {turn:0}°";
        // Leaving its final.
        var onFinal = false;
        for (var i = 0; i <= n; i++)
        {
            var q = pts[i];
            var along = rwy.Along(q); var off = Math.Abs(rwy.Offset(q));
            if (!onFinal)
            {
                if (i < n && along < -0.5 * nm && along > -25 * nm && off < 0.3 * nm && (pts[i + 1] - q).Length > 30
                    && Math.Abs(Geo2.Diff((pts[i + 1] - q).Bearing, rwy.Heading)) < 20) onFinal = true;
            }
            else if (along < 0 && off > 1.0 * nm) return $"it leaves its final {-along / nm:0.0} nm out";
        }
        // Far too long for where it starts.
        double len = 0;
        for (var i = 0; i < n; i++) len += (pts[i + 1] - pts[i]).Length;
        len += (rwy.Threshold - pts[n]).Length;
        var straight = (rwy.Threshold - pts[0]).Length;
        if (len > 2 * straight + 40 * nm) return $"too long: {len / nm:0} nm to fly from {straight / nm:0} nm out";
        return null;
    }

    private static bool SegmentsCross(V2 a, V2 b, V2 c, V2 d, out V2 at)
    {
        at = default;
        var r = b - a; var s = d - c;
        var den = V2.Cross(r, s);
        if (Math.Abs(den) < 1e-9) return false;
        var t = V2.Cross(c - a, s) / den; var u = V2.Cross(c - a, r) / den;
        if (t <= 1e-6 || t >= 1 - 1e-6 || u <= 1e-6 || u >= 1 - 1e-6) return false;
        at = a + r * t;
        return true;
    }

    /// <summary>Ways in refused by <see cref="RouteProblem"/> (and logged), for the self-test.</summary>
    private int _routesRefused;
    /// <summary>
    /// No flight flies a copied route (user, 28 Nov: "no flight should have a hard coded route. We want LAIA to learn the
    /// techniques from those busy airports and apply that to all airports"): real tracks aren't stitched into ways in
    /// ("vectors as real traffic flies them") or departures any more — every route is built by LAIA from the published
    /// procedures and its own downwind, base and intercept, with the shape (base distance, downwind, intercept, final)
    /// learned per airport, or across all the hubs where an airport has no data of its own. Kept as a switch for the tests
    /// of the old behaviour only.
    /// </summary>
    public static bool CopyRealTracks { get; set; }
    /// <summary>The pattern shape learned across all the hubs (median base, join, downwind, intercept), for airports
    /// with no real traffic of their own learned; null until the learning service has it.</summary>
    public static VectorShape? GeneralShape { get; set; }
    /// <summary>The learned ways in (Step 6), when the model has beaten the rules on this airport's scoreboard; null otherwise.</summary>
    public RouteModel? LearnedRoutes { get; set; }
    /// <summary>
    /// The controller's techniques learned at the hubs (Release 4b) — the speeds at each distance to go, where speed is
    /// taken off to lose time, the landing order, the gap at the threshold — when they beat the rules on the scoreboard
    /// (at this airport, or across the hubs for one with no data of its own); null otherwise. Never a route.
    /// </summary>
    /// <summary>
    /// The controller's techniques learned across the hubs (Step 7, stage 3; user, 28 Nov: "I want it to see what real
    /// world controls do, learn those technique") — when they beat the rules on the scoreboard; null otherwise. Used for:
    /// stopping a descent and stopping a climb, when and for how long a real controller would. Each decision is logged
    /// "(learned: …)".
    /// </summary>
    public TechniqueModel? Tech { get; set; }
    /// <summary>The techniques' own dice — so using them doesn't change which traffic comes when.</summary>
    private readonly Random _techRng = new(7);

    /// <summary>The situation the technique models read, as the miner wrote it from real tracks (see TechniqueMiner).</summary>
    private double[] TechSituation(Flight f, RunwayEnd r, bool arrival)
    {
        var nm = Geo2.MPerNm;
        int below = 0, above = 0, cross = 0, arr30 = 0;
        double dzB = 9999, dzA = 9999, ahead = 99;
        foreach (var o in Flights)
        {
            if (o == f || o.OnGround || o.Done || o.AglFt(Apt.ElevationFt) < 200) continue;
            var d = (o.Pos - f.Pos).Length / nm; var dz = o.AltFt - f.AltFt;
            if (o.Kind == "arrival" && o.Pos.Length / nm < 30) arr30++;
            if (d < 5 && dz < 0 && dz > -3000) { below++; dzB = Math.Min(dzB, -dz); }
            if (d < 5 && dz > 0 && dz < 3000) { above++; dzA = Math.Min(dzA, dz); }
            if (d < 8 && Math.Abs(dz) < 2000 && Math.Abs(Geo2.Diff(o.Heading, f.Heading)) > 45) cross++;
            if (d < 15 && Math.Abs(Geo2.Diff(o.Heading, f.Heading)) < 60 && Math.Abs(Geo2.Diff(f.Heading, (o.Pos - f.Pos).Bearing)) < 30) ahead = Math.Min(ahead, d);
        }
        var rel = Geo2.Diff(r.Heading, f.Heading) * Math.PI / 180;
        return new[] { f.Pos.Length / nm, f.AglFt(Apt.ElevationFt), f.Gs, f.Vs, r.Along(f.Pos) / nm, Math.Abs(r.Offset(f.Pos)) / nm,
                       Math.Sin(rel), Math.Cos(rel), below, above, dzB, dzA, cross, ahead, arr30, arrival ? 1 : 0 };
    }

    private static bool TechOnFinal(Flight x, RunwayEnd r, double d) => d < 15 && Math.Abs(r.Offset(x.Pos)) < 0.6 * Geo2.MPerNm && r.Along(x.Pos) < 0;

    private static string TechWhy(double[] s) =>
        s[12] > 0 ? $"traffic crossing within 8 nm" : s[8] > 0 ? $"traffic {s[10]:N0} ft below" : s[9] > 0 ? $"traffic {s[11]:N0} ft above" : s[13] < 99 ? $"traffic {s[13]:0.0} nm ahead" : "as at this point";

    /// <summary>
    /// Once a minute (the miner's rows are a minute apart): would a real controller stop this descent (arrival) or climb
    /// (departure) now? If the learned model says so (by its chance), it levels at the thousand it's passing, for as long
    /// as the model says (30 s–4 min) — never below 2,000 ft over the field, never where the descent couldn't then be
    /// made (450 ft a mile, 3 nm to spare), never on the final.
    /// </summary>
    private void TechLevel(Flight f, RunwayEnd r, bool arrival, double dth)
    {
        if (Tech is not { } tm) return;
        if (double.IsNaN(f.TechAt)) f.TechAt = Time + _techRng.NextDouble() * 60;
        if (Time < f.TechAt) return;
        f.TechAt = Time + 60;
        if (!double.IsNaN(f.TechLevelUntil) && Time < f.TechLevelUntil) return;
        var agl = f.AglFt(Apt.ElevationFt);
        if (arrival ? (f.Vs > -500 || agl < 2500 || dth < 10 || TechOnFinal(f, r, dth)) : (f.Vs < 500 || agl < 2000 || f.AltFt > 13000)) return;
        var kind = arrival ? "descent_stop" : "climb_stop";
        var sit = TechSituation(f, r, arrival);
        var pr = tm.When(kind, sit);
        if (double.IsNaN(pr) || _techRng.NextDouble() >= pr) return;
        var level = arrival ? Math.Floor(f.AltFt / 1000) * 1000 : Math.Ceiling(f.AltFt / 1000) * 1000;
        if (level - Apt.ElevationFt < 2000) return;
        var hold = Math.Clamp(tm.How(kind, sit), 30, 240);
        if (arrival)
        {
            var after = dth - f.Gs * hold / 3600 - 3;
            if (after <= 0 || level - r.ElevationFt > 450 * after) return;   // a steeper descent after it (450 ft a mile) still makes it
        }
        f.TechLevelFt = level; f.TechLevelUntil = Time + hold; f.LearnedCount++;
        Log($"{f.Callsign}: {(arrival ? "descent" : "climb")} stopped at {level:N0} ft for {hold:0} s (learned: a real controller does this here {100 * pr:0}% of the time — {TechWhy(sit)}; {f.Pos.Length / Geo2.MPerNm:0} nm out)");
    }

    public AtcModel? Atc
    {
        get => _atc;
        set
        {
            if (ReferenceEquals(value, _atc)) return;
            _atc = value;
            Log?.Invoke(value is null ? $"{Apt.Icao}: the standard speeds, landing order and gaps (no learned ATC)" : $"{Apt.Icao}: learned ATC {value.Id} in use — speeds, landing order and gaps as real controllers at the hubs");
        }
    }
    private AtcModel? _atc;
    /// <summary>Which airport's learned technique <see cref="Atc"/> uses: this one when it learned it, otherwise "general".</summary>
    public string AtcAirport { get; set; } = "general";
    /// <summary>Which of the model's candidate ways in <see cref="BuildArrivalPath"/> tries (the next after a refusal).</summary>
    private int _routeModelTry;
    /// <summary>While set, <see cref="BuildArrivalPath"/> uses no real-track way in (the standard one).</summary>
    private bool _noRealWay;
    /// <summary>Set when the last <see cref="BuildArrivalPath"/> had to drop its real-track way in.</summary>
    private bool _realWayRefused;

    /// <summary>
    /// Parallel runways, same direction, whose centrelines are less than 2,500 ft (762 m) apart and overlap: one runway
    /// for wake turbulence (7110.65 3-9-6 f, 5-5-4 g, 6-1-5).
    /// </summary>
    internal static bool CloseParallel(RunwayEnd a, RunwayEnd b) =>
        a.Runway != b.Runway && Math.Abs(Geo2.Diff(a.Heading, b.Heading)) < 15 && Math.Abs(a.Offset(b.Threshold)) < 762
        && a.Along(b.Threshold) < a.LengthM && a.Along(b.FarEnd) > 0;

    /// <summary>
    /// Seconds from crossing the threshold until a landing aircraft has passed a point this far down the runway — or has
    /// turned off before it, whichever comes first: about 400 m to touchdown at the approach speed, then braking at about
    /// 2.4 m/s² down to taxi speed.
    /// </summary>
    private double LandingTimeTo(RunwayEnd end, Perf p, double along)
    {
        var v0 = Math.Max(55, (p.Vapp - 5) * Kt);
        double t;
        if (along <= 400) t = Math.Max(0, along) / v0;
        else
        {
            const double a = 2.4, vMin = 10;
            var d = along - 400;
            var dSlow = (v0 * v0 - vMin * vMin) / (2 * a);
            t = 400 / v0 + (d <= dSlow ? (v0 - Math.Sqrt(v0 * v0 - 2 * a * d)) / a : (v0 - vMin) / a + (d - dSlow) / vMin);
        }
        return Math.Min(t, RunwayOccupancy(end, p));
    }

    /// <summary>
    /// An arrival to <paramref name="end"/> (crossing this arrival's runway <paramref name="alongX"/> m past its
    /// threshold) that is first to its threshold and won't be through the intersection, or off the runway before it,
    /// <see cref="CrossingMarginSec"/> before this one reaches its threshold in <paramref name="toThr"/> s. Its callsign, or null.
    /// </summary>
    private string? CrossingArrivalAhead(Flight f, RunwayEnd mine, RunwayEnd end, double alongX, double toThr)
    {
        // Seconds until it has passed the intersection: NaN if it isn't landing there or is already through.
        double Pass(V2 pos, double gs, double heading, bool onGround, double altFt, Perf p, out bool first)
        {
            first = false;
            if (Math.Abs(Geo2.Diff(heading, end.Heading)) > 35) return double.NaN;
            var along = end.Along(pos);
            if (Math.Abs(end.Offset(pos)) > (along < 0 ? 900 : end.WidthM / 2 + 30)) return double.NaN;
            if (along >= alongX - 30) return double.NaN;   // through it (or at it)
            if (along < 0)
            {
                if (onGround || along < -4 * Geo2.MPerNm || altFt - end.ElevationFt > 1500) return double.NaN;
                var toIts = -along / Math.Max(30, gs * Kt);
                first = toIts < toThr;
                return toIts + LandingTimeTo(end, p, alongX);
            }
            // On the runway, rolling out: it may turn off before the intersection.
            first = true;
            if (onGround && gs < 40 && alongX - along > 300) return double.NaN;
            var v = Math.Max(5, gs * Kt);
            return Math.Min((alongX - along) / v * 1.3, RunwayOccupancy(end, p));
        }
        foreach (var o in Flights)
        {
            if (o == f || o.Done || o.Kind != "arrival" || o.Rwy?.Runway != end.Runway || o.Phase is "go-around") continue;
            var t = Pass(o.Pos, o.Gs, o.Heading, o.OnGround, o.AltFt, o.P, out var first);
            if (first && !double.IsNaN(t) && t + CrossingMarginSec > toThr) return o.Callsign;
        }
        if (UserPos is { } u && UserArr is { } me0)
        {
            var t = Pass(u, UserGs, UserTrack, UserOnGround, UserAltFt, me0.P, out var first);
            if (first && !double.IsNaN(t) && t + CrossingMarginSec > toThr) return $"{me0.Callsign} (you)";
        }
        else if (UserPos is { } u2 && UserOnGround)
        {
            var t = Pass(u2, UserGs, UserTrack, true, UserAltFt, Perf.For(UserType.Length > 0 ? UserType : "A320"), out var first);
            if (first && !double.IsNaN(t) && UserGs > 30 && t + CrossingMarginSec > toThr) return "you";
        }
        return null;
    }

    /// <summary>
    /// Close in: how much later (s) this arrival must land to keep the stagger with the arrivals to runways that depend on
    /// its own that land before it — the user always, LAIA's own by the planned order (slot) — from the live predicted
    /// times of both; and who that is. 0 when it fits.
    /// </summary>
    private (double add, string? who) DependentAdd(Flight f, double dth)
    {
        if (f.Rwy is not { } me) return (0, null);
        var myT = Time + EtaToThreshold(f, dth);
        var list = new List<(RunwayEnd end, double slot, Flight f)>();
        var pool = UserArr is { } ua ? Flights.Append(ua) : Flights;
        foreach (var o in pool)
        {
            if (o == f || o.Done || o.OnGround || o.Kind != "arrival" || o.Rwy is not { } oe || oe.Runway == me.Runway || o.Phase == "go-around") continue;
            if (Crossing(me, oe) is null && !CloseParallel(me, oe)) continue;
            var user = o == UserArr;
            var od = (o.ThrS - o.S) / Geo2.MPerNm;
            // The user's time with 20 s more, for an approach LAIA can't predict as well (as behind the human on the same
            // runway; 13 Dec: without the "learn how you fly" multiplier the estimate can be ~15 s early).
            var tO = user ? (double.IsNaN(o.EtaSec) ? double.NaN : Time + o.EtaSec + 20) : Time + EtaToThreshold(o, od);
            if (double.IsNaN(tO)) continue;
            // Who lands first: the user always; between LAIA's own, whichever will be there first now — the plan sets
            // that order far out and speed flies it, but close in it's how they're really flying that counts (the offline
            // test, 27 Nov: AAL724 for 27, vectored off late for spacing, was still "first" by its slot; SWA770 for 36
            // waited for it, got to its threshold first anyway, and one of them had to go around).
            var first = user || tO < myT;
            if (first) list.Add((oe, tO, o));
        }
        if (list.Count == 0) return (0, null);
        var need = DependentSlot(f, myT, list) - myT;
        if (need <= 0) return (0, null);
        var lead = list.Where(x => x.slot <= myT + need).OrderByDescending(x => x.slot).First();
        var what = Crossing(me, lead.end) is not null ? "on the crossing runway" : "on the close parallel";
        return (need, $"{(lead.f == UserArr ? lead.f.Callsign + " (you)" : lead.f.Callsign)} {what} {lead.end.Ident}");
    }

    /// <summary>
    /// The stagger (s) real controllers keep between landings on two close parallels, from the real landings learned
    /// (the last 60 days): for each landing on one, the landing just before it on the other within 2 minutes — the 10th
    /// percentile of those gaps (0 when they're side by side); and whether real traffic usually lands on the other one
    /// first (70% or more of the pairs within a minute). Null with fewer than 15 such pairs.
    /// </summary>
    internal (double sec, bool otherLeads, int n)? LearnedStagger(RunwayEnd me, RunwayEnd other)
    {
        if (Learned is not { } lp) return null;
        var key = (me.Ident, other.Ident);
        lock (_staggers)
        {
            if (!ReferenceEquals(_staggersFor, lp)) { _staggers.Clear(); _staggersFor = lp; }
            if (_staggers.TryGetValue(key, out var hit)) return hit;
        }
        var newest = lp.Samples.Where(x => x.Kind == "arrival" && x.T > 0).Select(x => x.T).DefaultIfEmpty(0).Max();
        var lands = lp.Samples.Where(x => x.Kind == "arrival" && x.T > newest - 60 * 86400 && (x.Runway == me.Ident || x.Runway == other.Ident))
            .OrderBy(x => x.T).ToList();
        var gaps = new List<double>(); int otherFirst = 0, close = 0;
        for (var i = 1; i < lands.Count; i++)
        {
            if (lands[i].Runway == lands[i - 1].Runway) continue;
            var g = lands[i].T - lands[i - 1].T;
            if (g > 120) continue;
            gaps.Add(g);
            if (g < 60) { close++; if (lands[i - 1].Runway == other.Ident) otherFirst++; }
        }
        (double, bool, int)? res = null;
        if (gaps.Count >= 15)
        {
            gaps.Sort();
            var p10 = gaps[(int)(gaps.Count * 0.1)];
            res = (p10 < 10 ? 0 : p10, close >= 10 && otherFirst >= 0.7 * close, gaps.Count);
            Log($"{Apt.Icao}: real landings on {me.Ident} and {other.Ident} kept {(p10 < 10 ? "side by side" : $"{p10:0} s apart")} (10th percentile of {gaps.Count} pairs){(res.Value.Item2 ? $"; {other.Ident} usually first" : "")}");
        }
        lock (_staggers) _staggers[key] = res;
        return res;
    }
    private readonly Dictionary<(string, string), (double sec, bool otherLeads, int n)?> _staggers = new();
    private object? _staggersFor;

    /// <summary>Off its planned way in: on vectors, broken off or gone around and coming back round, or on a delay detour.</summary>
    private bool OffPlan(Flight x) => x != UserArr && (x.Mgr is "vectored" or "vectored around" || x.Rejoin || x.WentAround || Time - x.LastVector < 240);

    /// <summary>Margin (s) after the first arrival is through the intersection before the second may cross its threshold.</summary>
    private const double CrossingMarginSec = 25;

    /// <summary>
    /// The earliest slot (threshold time) at or after <paramref name="slot"/> that keeps this arrival clear of the arrivals
    /// already planned on runways that depend on its own: on a crossing runway, whoever is second may not cross its
    /// threshold until the first has passed the intersection (or turned off before it), with a margin (3-10-4); on a close
    /// parallel, the wake minimum behind a heavy or B757 as for one runway and a 1.5 nm stagger otherwise (dependent
    /// approaches). Fitted ahead of one where it fits, else after it.
    /// </summary>
    private double DependentSlot(Flight f, double slot, List<(RunwayEnd end, double slot, Flight f)> placed) => DependentSlot(f, slot, placed, out _);

    private double DependentSlot(Flight f, double slot, List<(RunwayEnd end, double slot, Flight f)> placed, out string? after)
    {
        after = null;
        var me = f.Rwy!;
        if (placed.Count == 0) return slot;
        var deps = new List<(double lo, double hi, string who)>();   // forbidden windows for this arrival's threshold time
        var gs = Math.Max(90, f.P.Vapp - WindAt(me.ElevationFt + 1000).Headwind(me.Heading)) / 3600.0;   // nm/s
        foreach (var (oe, ts, o) in placed)
        {
            if (oe.Runway == me.Runway || o == f || double.IsNaN(ts)) continue;
            // One off its plan doesn't hold up one on it (it fits in behind, close in).
            if (OffPlan(o) && !OffPlan(f)) continue;
            if (Crossing(me, oe) is { } x)
            {
                var po = LandingTimeTo(oe, o.P, x.alongB) + CrossingMarginSec;   // it first: this one waits for it to pass
                var pf = LandingTimeTo(me, f.P, x.alongA) + CrossingMarginSec;   // this one first: it must be through before
                deps.Add((ts - pf, ts + po, $"{Who(o)} on the crossing runway {oe.Ident}"));
            }
            else if (CloseParallel(me, oe))
            {
                // The stagger real controllers there keep between landings on the two runways, learned from the recent
                // real landings (user, 9 Dec: SFO's side-by-side waiver ended in March, staggered approaches since 12
                // August — the data shows what's done now); 1.5 nm (dependent approaches) when there's too little data
                // or the weather is low. The runway real traffic usually lands first on goes first.
                var learned = LowWeather ? null : LearnedStagger(me, oe);
                var stagger = learned?.sec ?? 1.5 / gs;
                var behind = Math.Max(stagger, Cwt.WakeMiles(o.Wake, f.Wake) / gs);
                var ahead = Math.Max(stagger, Cwt.WakeMiles(f.Wake, o.Wake) / gs);
                // The pairs the FAA exempts (SFO 28s, SEA, BOS 4s…): a mile on the diagonal, the learned stagger where real traffic keeps more.
                if (ExemptStaggerNm(me, oe, o, f) is var xb && !double.IsNaN(xb))
                {
                    behind = Math.Max(learned?.sec ?? 0, xb / gs); ahead = Math.Max(learned?.sec ?? 0, ExemptStaggerNm(me, oe, f, o) / gs);
                }
                if (learned is { otherLeads: true }) ahead = Math.Max(ahead, 2 * stagger + 10);
                deps.Add((ts - ahead, ts + behind, $"{Who(o)} on the close parallel {oe.Ident}"));
            }
        }
        if (deps.Count == 0) return slot;
        for (var it = 0; it < 50; it++)
        {
            var hits = deps.Where(w => slot > w.lo && slot < w.hi).ToList();
            if (hits.Count == 0) break;
            var top = hits.MaxBy(w => w.hi);
            slot = top.hi; after = top.who;
        }
        return slot;
        string Who(Flight o) => o == UserArr ? $"{o.Callsign} (you)" : o.Callsign;
    }

    // ------------------------------------------------------------------ main step

    private double _userMovedAt = -1e9;

    /// <summary>
    /// Where the last step's time went (user, 14 Dec, KATL on the NAS: "KATL 1,1xx ms" every 20 s with nothing to say what
    /// it was): each part's milliseconds, for the performance lines.
    /// </summary>
    public readonly Dictionary<string, double> StepParts = new();
    private readonly System.Diagnostics.Stopwatch _stepSw = new();
    private double _markAt;
    private void Mark(string part)
    {
        var now = _stepSw.Elapsed.TotalMilliseconds;
        StepParts[part] = StepParts.GetValueOrDefault(part) + (now - _markAt);
        _markAt = now;
    }
    /// <summary>The biggest parts of the last step, e.g. "runway planning 950 ms, flying 120 ms".</summary>
    public string StepPartsText(int n = 4) => string.Join(", ", StepParts.Where(kv => kv.Value >= 5).OrderByDescending(kv => kv.Value).Take(n).Select(kv => $"{kv.Key} {kv.Value:0} ms"));

    public void Step(double dt)
    {
        StepParts.Clear(); _stepSw.Restart(); _markAt = 0;
        try { StepCore(dt); }
        finally { Mark("the rest"); }
    }

    private void StepCore(double dt)
    {
        Time += dt;
        SeeUser();
        if (UserPos is not null && (!UserOnGround || UserGs > 3)) _userMovedAt = Time;
        if (!HoldRunways && (ArrRwy is null || Time - _lastRunwayCheck > 120)) { SelectRunways(); _lastRunwayCheck = Time; }
        Mark("runway choice");
        UpdateTaxiFlow();
        Mark("taxi flow");
        foreach (var f in Flights)
        {
            f.Age += dt;
            f.OnRunway = -1;
            var agl = f.AglFt(Apt.ElevationFt);
            if (f.OnGround || agl < 150)
                foreach (var e in Apt.Ends)
                    if (e.Contains(f.Pos, 3)) { f.OnRunway = e.Runway; break; }
        }
        if (Automatic && Level != TrafficLevel.Off && RunwayOnly)
        {
            if (Schedule is { Legs.Count: > 0 } && WeekMinute >= 0) RunNeighbour();
        }
        else if (Automatic && Level != TrafficLevel.Off && Apt.HasGround)
        {
            if (Schedule is { Legs.Count: > 0 } && WeekMinute >= 0) RunSchedule();
            else if (GenericTraffic) Schedule_();
        }
        Mark("schedule");
        if (Level == TrafficLevel.Off) foreach (var f in Flights) if (!f.Test) f.Done = true;
        var sig = string.Join(",", ArrRwys.Select(e => e.Ident)) + "|" + string.Join(",", DepRwys.Select(e => e.Ident));
        if (_rwySig.Length > 0 && sig != _rwySig) { try { FlowChanged(); } catch (Exception ex) { Log("Runway change: " + ex.Message); } }
        _rwySig = sig;
        // Each aircraft's own checks after it has moved (the restrictions, the real bands, how it flies against real
        // traffic) on several cores at once at a busy airport (user, 15 Dec: the NAS at 8% with KLAX's work on one core
        // — "use the cores"); its moving stays one at a time (it shares the runways, the gates and the taxiways).
        var parChecks = SpreadWork && Flights.Count(x => !x.Done) >= 40;
        void Checks(Flight f)
        {
            CheckPlannedIntercept(f); WatchFlown(f); BandSample(f); CaptureCheck(f);
            if (!f.OnGround && f.Checks.Count > 0) CheckRestrictions(f);
            if (!f.OnGround && f.Fixes.Count > 0) CheckFixes(f);
        }
        var moved = new List<Flight>(Flights.Count);
        foreach (var f in Flights.ToList())
        {
            if (f.Done) continue;
            if (!f.BrandChecked) { f.BrandChecked = true; try { CheckBrand(f); } catch { } }
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                Advance(f, dt);
                // Never past its maximum Mach, whatever asked for more.
                if (!f.OnGround && f.P.CruiseMach > 0 && f.Ias > IasCap(f, max: true)) f.Ias = IasCap(f, max: true);
                RecordTrail(f); if (!parChecks) Checks(f); else moved.Add(f);
            }
            catch (Exception ex) { Log($"{f.Callsign}: {ex.Message}; removed"); f.Done = true; }
            // One aircraft's move taking long is named (user, 15 Dec: "flying" froze KEWR 4.4 s and KJFK 2.5 s, once each,
            // with nothing to say which aircraft or what it was doing).
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            if (ms > 150) Log($"Slow move: {f.Callsign} ({f.Kind}, {f.Phase}, {(f.OnGround ? "on the ground" : $"{f.AltFt:0} ft")}) took {ms:0} ms to move this update");
        }
        Mark("flying");
        if (parChecks)
        {
            var bufs = new List<string>?[moved.Count];
            var failed = new string?[moved.Count];
            Parallel.For(0, moved.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 1) }, i =>
            {
                var b = new List<string>();
                _deferLog = b;
                try { Checks(moved[i]); }
                catch (Exception ex) { failed[i] = ex.Message; }
                finally { _deferLog = null; bufs[i] = b; }
            });
            for (var i = 0; i < moved.Count; i++)
            {
                if (bufs[i] is { } b) foreach (var line in b) Log(line);
                if (failed[i] is { } msg) { Log($"{moved[i].Callsign}: {msg}; removed"); moved[i].Done = true; }
            }
        }
        Mark("checks");
        foreach (var f in Flights.Where(f => f.Done && f.Spot is not null)) f.Spot = null;
        foreach (var f in _coneReplan.ToList())
        {
            if (_coneReplanAt.TryGetValue(f, out var ra) && Time < ra) continue;
            _coneReplan.Remove(f); _coneReplanAt.Remove(f);
            if (f.Done || f.OnGround || f.Rwy is null) continue;
            // Every in-flight re-plan passes the planned traffic check (user, 10 Dec, KSLC: FFT1268 re-planned onto the
            // real-data path straight into DAL1049's climb, 0.7 nm apart): the new way is kept only when it meets nobody
            // within 3 nm and 1,000 ft over the next 4 minutes that the old way didn't meet anyway; otherwise the old way
            // stays (logged) and it's tried again in a minute.
            var oldMeet = PlannedMeet(f, sameRunway: true);
            var (oPath, oS, oThr, oVia, oWays, oIn) = (f.Path, f.S, f.ThrS, f.Via, f.ConeWays, f.ConeInside);
            var (oRoute, oStar, oApp, oRej, oDet) = (f.Route, f.StarNm, f.AppNm, f.VectorRejoinS, f.DetourSec);
            var (oSpd, oAlt, oChk, oFix) = (f.SpeedLimits.ToList(), f.AltLimits.ToList(), f.Checks.ToList(), f.Fixes.ToList());
            f.ConeFollow = true;
            var built = false;
            try { BuildArrivalPath(f, null, f.Pos); built = true; }
            catch (Exception ex) { Log($"{f.Callsign}: re-plan onto the real data failed: {ex.Message}"); }
            finally { f.ConeFollow = false; }
            if (!built) continue;
            // Never a shortcut in place of spacing (agreed 26 Dec, KBOS: AAL469's spacing turn was refused for its 66° join
            // and the re-plan from where it was cut straight in — 1.0 nm from JBU1922), judged by the landing order, not by
            // path length (agreed 26 Dec, KLAX: SAS931, ASA1523 and ANA106 were kept outside the real lanes because their
            // old paths, with long delay legs from far out, were 30–70 minutes "longer"): the new way's time at the runway
            // against the one ahead's; short of the gap by more than 15 s, only that shortfall is put back — the downwind
            // extended (straight or curved), else a longer way in inside the real cone. Outside the real lanes is never
            // what's kept: if it can't be put back it still rejoins, and speed and the sequence take the rest.
            if (f.Rwy is not null && (f.LeaderCs is { } lcs ? Flights.FirstOrDefault(x => x.Callsign == lcs && !x.Done && !x.OnGround && x.Path is not null) : null) is { } ld)
            {
                var dNew = (f.ThrS - f.S) / Geo2.MPerNm;
                // The landing gap itself (wake and runway time), not room for departures — that's the sequence's to plan,
                // and putting it all back here stretched one downwind to 24 nm (CI, 26 Dec); at most two minutes this way.
                var shortSec = Math.Min(120, ThresholdGapNeeded(ld, f, forDepartures: false) - (EtaToThreshold(f, dNew) - EtaToThreshold(ld, (ld.ThrS - ld.S) / Geo2.MPerNm)));
                if (shortSec > 15)
                {
                    var left = Trombone(f, shortSec, $"keeping {shortSec:0} s behind {ld.Callsign} after rejoining the real lanes");
                    if ((double.IsNaN(left) || left > 30) && f.ConeWays is not null)
                        left = ConePick(f, double.IsNaN(left) ? shortSec : left, $"keeping {shortSec:0} s behind {ld.Callsign} after rejoining the real lanes");
                    if (double.IsNaN(left) || left > 30)
                        Log($"{f.Callsign}: rejoins the real lanes {shortSec:0} s short of the gap behind {ld.Callsign} — no longer downwind or way in could take it; speed and the sequence will");
                }
            }
            var saveS = f.S; f.S = 0;
            var meet = PlannedMeet(f, sameRunway: true);
            static string Who(string? m) => m is null ? "" : m.Split(" in ")[0];
            if (meet is not null && Who(meet) != Who(oldMeet) && oPath is not null)
            {
                f.Path = oPath; f.S = oS; f.ThrS = oThr; f.Via = oVia; f.ConeWays = oWays; f.ConeInside = oIn;
                (f.Route, f.StarNm, f.AppNm, f.VectorRejoinS, f.DetourSec) = (oRoute, oStar, oApp, oRej, oDet);
                (f.SpeedLimits, f.AltLimits, f.Checks, f.Fixes) = (oSpd, oAlt, oChk, oFix);
                Log($"{f.Callsign}: re-plan onto the real-data path held — it would meet {meet}; keeps its way for now, tried again in a minute");
                _coneReplanAt[f] = Time + 60; _coneReplan.Add(f);
                continue;
            }
            f.S = saveS;
            Log($"{f.Callsign}: off the real cone — re-planned onto the real-data path from where it is ({f.Route}){(meet is null ? "; planned traffic check clear" : "")}");
            f.S = 0; f.Frozen = false; f.EtaAt = -99;
            RefreshEta(f);
        }
        Mark("re-plans onto the real data");
        if (Time - _lastDepPredict >= 5) { _lastDepPredict = Time; try { PredictDepartures(); } catch { } }
        Mark("departure predictions");
        if (Time - _lastSepWatch >= 2) { _lastSepWatch = Time; try { WatchSeparation(); } catch { } try { SeparateOwnArrivals(); } catch { } try { StreamSpacing(); } catch (Exception ex) { Log("Stream spacing failed: " + ex.Message); } try { UserSpacing(); } catch (Exception ex) { Log("Your traffic picture failed: " + ex.Message); } try { AirCoreReplan(); } catch (Exception ex) { Log("Air core planning failed: " + ex.Message); } try { DepartingUserLookAhead(); } catch (Exception ex) { Log("Looking ahead of your climb-out failed: " + ex.Message); } try { DropUsersFlightCopy(); } catch { } try { KeepUserGateClear(); } catch (Exception ex) { Log("Keeping your gate clear failed: " + ex.Message); } }
        // Landing order on each runway, by predicted time, and the arrival manager: each arrival's slot is the later of
        // its own unhindered time and the slot ahead plus the gap needed; the difference is the delay it should lose
        // far out with speed (cruise and descent slower), so it reaches the approach already spaced instead of holding.
        Mark("separation and spacing");
        // The user takes part with a generous planned slot (M8): LAIA's arrivals space around it.
        try { UpdateUserArrival(); } catch { UserArr = null; }
        Mark("your arrival");
        if (Time - _lastTmi >= 60) { _lastTmi = Time; try { TrafficManagement(); } catch { } }
        Mark("traffic management");
        // Every 30 s, and at once when an arrival it hasn't planned yet appears (before its delay is taken anywhere).
        if (Time - _lastPlan >= 30 || Flights.Any(f => f.Kind == "arrival" && !f.Planned && !f.Done && !f.OnGround && !double.IsNaN(f.EtaNominal)))
        { _lastPlan = Time; try { PlanRunways(); } catch (Exception ex) { Log("Runway planning failed: " + ex.Message); } }
        Mark("runway planning");
        var sequenced = Flights.Where(f => f.Kind == "arrival" && !f.OnGround && !f.Done && !double.IsNaN(f.EtaSec) && f.Rwy is not null && f.Phase != "go-around").ToList();
        if (UserArr is { } ua) sequenced.Add(ua);
        // The routine re-checks (another runway every 30 s, speeds every 5 s) are spread over the updates (user, 15 Dec,
        // KLAX: the landing sequence took 100–250 ms every 10 s or so as the timers of many arrivals came due together):
        // once this update's sequence work passes 30 ms, the rest wait for the next update — the order and slots are
        // still worked out for everyone every time.
        var seqSw = System.Diagnostics.Stopwatch.StartNew();
        long SeqMs() => SpreadWork ? seqSw.ElapsedMilliseconds : 0;
        _speedCatchUp = false; _farPicks = 0;
        // Runways that depend on each other — two that cross (7110.65 3-10-4), or close parallels less than 2,500 ft
        // apart (one runway for wake, 5-5-4) — are sequenced together (user, 27 Nov, KPIT: AAL814 landing 32 crossed its
        // threshold 4 s after the user passed over the 28L/32 intersection: each runway had been planned on its own; "crossing
        // runways needs proper approach sequencing as well"). The user's runway is planned first, then the busiest: each
        // arrival on a runway planned later is fitted into the gaps the runways planned before it leave, so speed and the
        // downwind take the stagger from far out, as for any slot.
        var placedAll = new List<(RunwayEnd end, double slot, Flight f)>();
        _userAheadSlot = double.NaN; _userNoneAhead = false;
        UpdateCrossWindows();
        foreach (var g in sequenced.GroupBy(f => f.Rwy!.Runway).OrderByDescending(g => UserArr is not null && g.Contains(UserArr)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key))
        {
            var i = 0;
            Flight? prev = null; double prevSlot = 0;
            // Every arrival keeps its place in the landing order from the moment it's sequenced (KORD, 18 Nov: frozen only
            // inside 15 minutes, the order mixed frozen slots with unhindered times and kept changing — arrivals spaced
            // behind aircraft 60 nm behind them, held, vectored and broken off). A new arrival is placed by its own
            // unhindered time among the others' slots; an arrival that can no longer make its slot (its unhindered time
            // is past the next one's) drops back. The user is placed by their predicted time.
            // In the landing sequence only close to the approach (user, 26 Nov: "planes outside a certain range of the
            // approach should not be given a landing sequence, just spacing; sequencing for the approach should only happen
            // close to the assigned approach" — "8,000 ft AGL and less than 40 miles from the approach end of the runway",
            // both together; over high terrain, the lowest its STAR still requires there + 500 ft when that's higher).
            // Further out its place follows its own predicted time (nothing to hold, swap or vector into an order) and
            // it's spaced in its stream (miles-in-trail, by speed); once in, its place is kept as before.
            foreach (var f in g)
            {
                if (f == UserArr || f.InSeq || f.Path is null || f.Rwy is null) continue;
                if (SequencePoint(f) is { } why) { f.InSeq = true; Log($"{f.Callsign}: in the landing sequence for {f.Rwy.Ident} ({why})"); }
            }
            // (The order itself is kept from 60 flying miles in, or once in the sequence if sooner, so the approach can plan
            // its downwinds; further out it simply follows each one's predicted time.)
            // (The user's own place is frozen 35 minutes out — see UserAmongArrivals.)
            foreach (var f in g) if (f == UserArr || double.IsNaN(f.OrderKey) || !f.Frozen || !(f.InSeq || f.Path is null || (f.ThrS - f.S) / Geo2.MPerNm <= 60)) f.OrderKey = f.EtaNominal + (f == UserArr ? 0 : LearnedOrderOffset(f, g.Count()));
            // One coming back round (a break-off, a go-around) goes behind every arrival nearer the runway than it — never
            // in front of one already on its way in, which would then be broken off in turn (KORD Peak, 18 Nov: AAL1974
            // broke off, then AAL2616 and UAL415 behind it, each "200+ s short" behind the one before).
            foreach (var f in g.Where(x => x.Rejoin && x != UserArr && x.Path is not null))
            {
                var d = (f.ThrS - f.S) / Geo2.MPerNm;
                var ahead = g.Where(o => o != f && !o.Rejoin && o.Path is not null && (o.ThrS - o.S) / Geo2.MPerNm < d && !double.IsNaN(o.OrderKey)).Select(o => o.OrderKey).DefaultIfEmpty(double.NaN).Max();
                if (!double.IsNaN(ahead)) f.OrderKey = Math.Max(f.OrderKey, ahead + 1);
                f.Rejoin = false; f.Frozen = true;
            }
            if (UserArr is { } meU && g.Contains(meU)) UserAmongArrivals(meU, g.ToList());
            var ordered = g.OrderBy(f => f.OrderKey).ToList();
            // One that will clearly be first after all (it couldn't lose its delay, or the one ahead was slowed or
            // stretched more than planned): closer to the runway along its route by 2 nm or more, and landing with the
            // full gap before the other at the speeds they're flying now — they swap.
            for (var k = 0; k + 1 < ordered.Count; k++)
            {
                var a = ordered[k]; var b = ordered[k + 1];
                if (a == UserArr || b == UserArr || a.Path is null || b.Path is null || double.IsNaN(a.EtaSec) || double.IsNaN(b.EtaSec)) continue;
                // Not when the one ahead is on a planned detour (delay vectors, an extended downwind): that's the plan.
                var da = (a.ThrS - a.S) / Geo2.MPerNm; var db = (b.ThrS - b.S) / Geo2.MPerNm;
                // …unless the one behind is already established on the final: then the detour has put the one ahead
                // behind it, and the only other way out is to break it off (KORD, 19 Nov: UAL770 vectored off for DAL1390
                // while AAL2740 was on the final 8 nm behind — AAL2740 was broken off "327 s short").
                // Plainly ahead on the same path (user, 15 Dec, NAS Peak at KLAX: 12 aircraft broken off or sent round
                // "behind" one they were in front of — SKW5390 was 5.2 nm ahead of AAL3148): more than 1 nm ahead of it
                // along its way, within 1.5 nm of its line, going its way and fewer flying miles to go, for 15 s — they
                // swap at once, whatever the timings or a detour (KL1's rule for the user, between any two arrivals).
                {
                    var ax = V2.FromBearing(a.Heading);
                    var rel = b.Pos - a.Pos;
                    var along = V2.Dot(rel, ax) / Geo2.MPerNm;
                    var side = Math.Abs(rel.X * ax.Y - rel.Y * ax.X) / Geo2.MPerNm;
                    // "The same way": b is on a's own path where a will be that far on, and the miles to go agree with it.
                    var onPath = a.Path is { } apth && (apth.At(Math.Min(a.S + along * Geo2.MPerNm, apth.Length)).p - b.Pos).Length < 1.5 * Geo2.MPerNm;
                    var plain = along > 3 && side < 1.5 && onPath && da - db > 3 && Math.Abs((da - db) - along) < 2 && db < 40 && db > 5
                        && Math.Abs(Geo2.Diff(a.Heading, b.Heading)) < 30 && !b.OnGround && !a.OnGround;
                    if (!plain) { if (b.PlainAheadOf == a) b.PlainAheadOf = null; }
                    else if (b.PlainAheadOf != a) { b.PlainAheadOf = a; b.PlainSince = Time; }
                    else if (Time - b.PlainSince >= 15 && (k == 0 || ordered[k - 1] is var bf && (bf.Path is null || (b.ThrS - b.S) - (bf.ThrS - bf.S) > 3 * Geo2.MPerNm)))
                    {
                        b.PlainAheadOf = null;
                        (a.OrderKey, b.OrderKey) = (b.OrderKey, a.OrderKey);
                        ordered[k] = b; ordered[k + 1] = a;
                        a.Frozen = true; b.Frozen = true;
                        Log($"{b.Callsign}: now ahead of {a.Callsign} for {b.Rwy!.Ident} — it's {along:0.0} nm in front on the same way ({db:0} nm to go against {da:0})");
                        continue;
                    }
                }
                // Only where the order is kept (user, 16 Dec, NAS Peak: 7,101 "now ahead of" lines — further out the order is
                // rebuilt from each one's unhindered time every update, this rule swapped two by their planned times, and
                // the next update swapped them back; SWA4391/ASA721 457 times). Further out the order simply follows the
                // predicted times; here a swap sticks.
                bool Kept(Flight x, double dx) => x.InSeq || dx <= 60;
                if (!Kept(a, da) || !Kept(b, db)) continue;
                var bOnFinal = db < 15 && b.Rwy is { } brw && Math.Abs(brw.Offset(b.Pos)) < 0.6 * Geo2.MPerNm && brw.Along(b.Pos) < 0;
                // Two air-core arrivals (30 Dec flight tests, KMSP EDV5285/EDV5469, KATL DAL1322/EDV5084: on different real ways in,
                // the one behind reached the runway 43–49 s FIRST, its downwind stretched again and again to fall back, then a
                // go-around): the final controller's order follows who really gets there first — by time alone, whatever the miles.
                // (The one behind on the air core is enough: it has only its real ways to fall back with — 30 Dec, KEWR: RPA3485 81–94 s
                // ahead of ASA288 back from a go-around on LAIA's own rules, its downwind stretched six times, then broken off.)
                var bothCore = b.AirCore && b.Phase != "go-around";
                if (!bOnFinal && !bothCore && (Time - a.LastVector < 600 || Time - a.LastTrombone < 60 && !double.IsNaN(a.BaseTurnNm))) continue;
                // …and it also fits behind the one ahead of them both (AAL1974 swapped ahead of AAL2616 and then had to
                // be broken off, 111 s short behind UAL770).
                var before = k > 0 ? ordered[k - 1] : null;
                var fits = before is null || double.IsNaN(before.EtaSec) || b.EtaSec >= before.EtaSec + ThresholdGapNeeded(before, b, forDepartures: false);
                // (Two air-core arrivals swap as soon as the one behind gets there first at all: the delay to find is then the gap
                // less the lead, not the gap plus it.)
                // No room for it behind by any real way, and it's as near in: it goes first, on its normal way, while the other still has its turn to make and real ways
                // to fall back with (the rule agreed for the pilot, 1 Jan, for everyone: KATL DAL1737 and KDEN UAL338 were each passed on the final and went round).
                if (Time - b.NoFitAt < 12 && b.NoFitBehind == a.Callsign && !b.AheadNoFit && !a.AheadNoFit && LiveApproach(a) && LiveApproach(b) && !LinedUp(a) && da > 15 && db < da + 3
                    && (before is null || double.IsNaN(before.EtaSec) || b.EtaSec >= before.EtaSec + ThresholdGapNeeded(before, b, forDepartures: false) - 20))
                {
                    b.AheadNoFit = true; a.Frozen = true; b.Frozen = true;
                    (a.OrderKey, b.OrderKey) = (b.OrderKey, a.OrderKey);
                    ordered[k] = b; ordered[k + 1] = a;
                    Log($"{b.Callsign}: goes ahead of {a.Callsign} for {b.Rwy!.Ident} — {b.NoFitNm:0.0} nm short of the room behind it and no real way round to make it ({db:0} nm to go against {da:0})");
                    continue;
                }
                if (fits && (!LiveApproach(a) || !LiveApproach(b) || bOnFinal || db < da + 3) && (bothCore ? b.EtaSec < a.EtaSec - LiveSwapSec(a, b, bOnFinal) : db < da - 2 && b.EtaSec + ThresholdGapNeeded(b, a, forDepartures: false) < a.EtaSec))
                {
                    (a.OrderKey, b.OrderKey) = (b.OrderKey, a.OrderKey);
                    ordered[k] = b; ordered[k + 1] = a;
                    a.Frozen = true; b.Frozen = true;
                    Log($"{b.Callsign}: now ahead of {a.Callsign} for {b.Rwy!.Ident} ({db:0} nm to go against {da:0})");
                }
            }
            _timeline[g.Key] = new();
            // A runway for landings and take-offs both (KORD at night, 16 Nov: 10C for everything, arrivals every 107–124 s,
            // so the departures — which need about 165 s between two arrivals — waited 20 minutes and more): the arrival
            // manager plans a departure gap between arrivals for each departure still to go, as a controller spaces the
            // final for them.
            var deps = DepRwys.Count > 0 ? DepRwys : DepRwy is null ? new List<RunwayEnd>() : new() { DepRwy };
            var pending = deps.Any(d => d.Runway == g.Key) ? PendingDepartures(g.Key) : 0;
            // Aircraft waiting a while to cross this runway: the next gap that can still be planned (the arrival more
            // than a minute out) is made long enough for them to cross behind the landing ahead (and for a departure
            // too, if one is due in it) — a controller spaces the final for the crossings as for the departures.
            var crossNeed = CrossersWaiting(g.Key).Where(c => Time - c.st.WaitSince > 60).Select(c => CrossSec(c.f, c.st) + 30).DefaultIfEmpty(0).Max();
            if (UserCrossRunway == g.Key && Time - UserCrossSince > 60) crossNeed = Math.Max(crossNeed, UserCrossSec + 30);
            foreach (var f in ordered)
            {
                f.Seq = ++i;
                var slot = f.EtaNominal;
                if (prev is not null)
                {
                    var gapNeed = ThresholdGapNeeded(prev, f, forDepartures: false);
                    // The user's hole is planned in full (user, 10 Dec: "that minimum 12 miles gap … between the aircraft
                    // to follow and the aircraft after the user"): the arrival after the user is planned the same generous
                    // gap as the user behind the one they follow (close in, it's only broken off for real spacing).
                    if (prev == UserArr) gapNeed = Math.Max(gapNeed, UserSideGapSec);
                    if (pending > 0 && prev != UserArr && f != UserArr)
                    {
                        var occupancy = Math.Max(RunwayOccupancy(f.Rwy!, prev.P), _rotSeen.GetValueOrDefault(f.Rwy!)) + 10;
                        gapNeed = Math.Max(gapNeed, DepartureGap(occupancy));
                        pending--;
                        if (crossNeed > 0 && f.EtaNominal - Time > 60) { gapNeed += crossNeed - 30; crossNeed = 0; }
                    }
                    if (crossNeed > 0 && prev != UserArr && f != UserArr && f.EtaNominal - Time > 60)
                    {
                        var occupancy = Math.Max(RunwayOccupancy(f.Rwy!, prev.P), _rotSeen.GetValueOrDefault(f.Rwy!)) + 10;
                        gapNeed = Math.Max(gapNeed, occupancy + crossNeed);
                        crossNeed = 0;
                    }
                    slot = Math.Max(slot, prevSlot + gapNeed + 15);
                    if (f == UserArr) _userAheadSlot = prevSlot + gapNeed + 15;
                }
                else if (f == UserArr) _userNoneAhead = true;
                if (f != UserArr && f.Rwy is not null)
                {
                    var s0 = slot;
                    slot = DependentSlot(f, slot, placedAll, out var after);
                    if (slot - s0 > 20 && after is not null && f.DepNote != after)
                    {
                        f.DepNote = after;
                        Log($"{f.Callsign}: planned to land {slot - s0:0} s later on {f.Rwy.Ident}, after {after}");
                    }
                }
                // A gap for a departure waiting to go across this runway (30 Nov, KORD: AAL698 lined up on 22L for six
                // minutes and more while the arrivals to the runways across it came in one after the other): the
                // arrivals due in its window land after it, as a controller spaces the finals for a departure.
                if (f != UserArr && f.Rwy is not null && slot - Time > 120)
                    foreach (var (dcs, win) in _xWin)
                    {
                        if (win.depRwy is not { } dr || Crossing(dr, f.Rwy) is null || slot <= win.t0 - 5 || slot >= win.t1) continue;
                        var was0 = slot; slot = win.t1 + 5;
                        if (f.DepNote != "x" + dcs) { f.DepNote = "x" + dcs; Log($"{f.Callsign}: planned to land {slot - was0:0} s later on {f.Rwy.Ident}, leaving a gap for {dcs} departing {dr.Ident} across it"); }
                    }
                var outNm = f.Path is null ? 0 : (f.ThrS - f.S) / Geo2.MPerNm;
                // Left out further in too (overload, KATL 21 Nov on a stale ATIS: break-off after break-off close in):
                // 15 minutes late down to 60 nm out, before it's in the sequence near the field, where the only tools
                // left are break-offs.
                if (f != UserArr && !f.Frozen && !f.Test && f.Path is not null && f.BreakOffs == 0 && slot - f.EtaNominal > 900 && outNm > 60)
                {
                    // More than 15 minutes late on arrival, still 100 nm or more out (Peak beyond what the runways take,
                    // KORD 18 Nov: number 36 for 27C with 28 minutes to lose): another runway if one has room, else it's
                    // left out — no 10-minute detours and no holds.
                    f.Delay = slot - f.EtaNominal;
                    var was = f.Rwy;
                    try { BalanceRunway(f); } catch { }
                    if (f.Rwy != was) continue;
                    if (f.Delay > 900)
                    {
                        f.Done = true; _leftOut++;
                        Log($"{f.Callsign}: left out — {f.Delay / 60:0} min of delay for {was!.Ident} at this traffic level (more than the runways take)");
                        continue;
                    }
                }
                _timeline[g.Key].Add((slot, f));
                // The user's actual predicted time (not their held place) for the runways that depend on theirs.
                if (f.Rwy is not null) placedAll.Add((f.Rwy, f == UserArr && !double.IsNaN(f.EtaSec) ? Time + f.EtaSec : slot, f));
                if (f == UserArr) { prev = f; prevSlot = slot; continue; }
                f.Delay = slot - f.EtaNominal;
                if (!f.Frozen && f.Delay >= 60 && !f.Test && !(Planner && ArrRwys.Count >= 2))
                {
                    var was0 = f.Rwy;
                    try { BalanceRunway(f); } catch { }
                    if (f.Rwy != was0) { f.RwyCheckAt = Time; continue; }   // placed on its new runway next pass
                }
                f.Frozen = true; f.FrozenSlot = slot;
                TrackSlot(f, slot);
                if (Time - f.RwyCheckAt >= 30 && !(Planner && ArrRwys.Count >= 2) && SeqMs() < 30) { f.RwyCheckAt = Time; try { BalanceRunway(f); } catch { } }
                // Over the budget, only one arrival a update catches up (25 Dec, KBOS: with "everyone overdue by 10 s goes now",
                // the deferred arrivals all came due in the same update — a 150–250 ms burst exactly every 10 s).
                if (Time - f.SlowAt >= 5 && (SeqMs() < 30 || (!_speedCatchUp && Time - f.SlowAt >= 10 && (_speedCatchUp = true))))
                { f.SlowAt = Time; try { AssignSequenceSpeed(f); } catch (Exception ex) { Log($"{f.Callsign}: speed planning failed: {ex.Message}"); } }
                f.Slowed = f.SlowDv > 0;
                prev = f; prevSlot = slot;
            }
            if (UserArr is { } me && ordered.Contains(me)) DescribeUserSequence(ordered);
        }
        Mark("landing sequence");
        try { UpdateNotices(); } catch { }
        Mark("your notices");
        Flights.RemoveAll(f => f.Done);
    }

    // ------------------------------------------------------------------ scheduling

    private void Schedule_()
    {
        var (maxObjects, maxActive, mph, fill) = Budget;
        var gates = UsableSpots().ToList();
        if (!_filled)
        {
            _filled = true;
            _nextDep = Time + 20;
            _nextArr = Time + 3;
            var want = (int)Math.Min(gates.Count * fill, Math.Max(0, maxObjects - maxActive));
            foreach (var s in gates.OrderBy(_ => Rng.Next()).Take(want))
            {
                if (!SpotFree(s)) continue; // an overlapping alternative stand is already taken
                try { SpawnParked(s); }
                catch (Exception ex) { Log($"Couldn't park an aircraft at {s.Label}: {ex.Message}"); }
            }
            Log($"{Apt.Icao}: traffic started with {want} parked aircraft ({gates.Count} usable parking spots)");
        }
        var active = Flights.Count(f => f.Kind != "parked" && !f.Test);
        var interval = 3600 / Math.Max(1, mph / 2);
        if (Time >= _nextDep)
        {
            var queue = Flights.Count(f => f.Kind == "departure" && f.Phase is "pushback" or "engine start" or "taxi" or "holding short");
            if (active < maxActive && queue < 3 && StartDeparture(null, 60 + Rng.NextDouble() * 60) is not null) Movements++;
            _nextDep = Time + interval * (0.6 + 0.8 * Rng.NextDouble());
        }
        if (Time >= _nextArr)
        {
            var arrivalsAirborne = Flights.Count(f => f.Kind == "arrival" && !f.OnGround);
            if (active < maxActive && Flights.Count < maxObjects && arrivalsAirborne < 4)
            {
                var first = Movements == 0 && !Flights.Any(f => f.Kind == "arrival");
                if (SpawnArrival(first ? 14 : 40, false) is not null) Movements++;
            }
            var lastHeavy = Flights.Where(f => f.Kind == "arrival" && !f.OnGround).OrderBy(f => f.Age).FirstOrDefault()?.P.Heavy ?? false;
            _nextArr = Time + Math.Max(lastHeavy ? 170 : 130, interval * (0.6 + 0.8 * Rng.NextDouble()));
        }
        // Too many parked aircraft (arrivals keep coming): remove a few, far from the user first.
        var parked = Flights.Where(f => f.Kind == "parked" && f.Phase == "parked").ToList();
        if (Flights.Count > maxObjects && parked.Count > 0)
        {
            var victim = parked.OrderByDescending(f => UserPos is { } u ? (f.Pos - u).Length : 0).First();
            victim.Done = true;
        }
    }

    // ------------------------------------------------------------------ real schedule

    private readonly HashSet<string> _done = new();
    /// <summary>Minutes an aircraft is at its gate before push-back (user, 24 Nov: 45, was 20), and after arriving (user, 23 Nov).</summary>
    public const int GateBeforeMin = 45, GateAfterMin = 10;
    private int _gateGone; private double _gateLogAt = -1;
    private bool _schedStarted;

    /// <summary>Signed minutes from now until a time of the week (-5040..5040).</summary>
    /// <summary>For tests: the airport's local time (minutes of the day) to use for rules with hours.</summary>
    public int? LocalMinuteOverride { get; set; }
    /// <summary>The airport's local time now (minutes of the day), for AAUP rules with hours ("0700-2300 local").
    /// Real time, like the ATIS: US time zones by longitude, with daylight saving.</summary>
    public int? LocalMinuteNow
    {
        get
        {
            if (LocalMinuteOverride is { } o) return o;
            var lon = Apt.Data.Lon;
            var id = lon > -87.6 ? "America/New_York" : lon > -101 ? "America/Chicago" : lon > -114.5 ? "America/Denver" : lon > -130 ? "America/Los_Angeles" : lon > -150 ? "America/Anchorage" : "Pacific/Honolulu";
            double offMin;
            try { offMin = TimeZoneInfo.FindSystemTimeZoneById(id).GetUtcOffset(DateTime.UtcNow).TotalMinutes; }
            catch { offMin = Math.Round(lon / 15) * 60; }
            // Peak replays the busiest hours now: the airport's rules for those hours apply, not the real clock's
            // (user, MCO: the 17:00 rush replayed after 23:00 local got the night rules — FATHE off 36R/36L).
            var utcMin = Level == TrafficLevel.Peak && (_peakSet || ClockFrom is not null) ? ((SchedNow % 1440) + 1440) % 1440 : DateTime.UtcNow.Hour * 60 + DateTime.UtcNow.Minute;
            return (int)(((utcMin + offMin) % 1440 + 1440) % 1440);
        }
    }

    /// <summary>The airport's local time on the schedule's clock (minutes of the day): the real clock live, the replayed
    /// one at Peak, the test's in tests.</summary>
    public int LocalSchedMinute
    {
        get
        {
            if (LocalMinuteOverride is { } o) return o;
            var lon = Apt.Data.Lon;
            var id = lon > -87.6 ? "America/New_York" : lon > -101 ? "America/Chicago" : lon > -114.5 ? "America/Denver" : lon > -130 ? "America/Los_Angeles" : lon > -150 ? "America/Anchorage" : "Pacific/Honolulu";
            double offMin;
            try { offMin = TimeZoneInfo.FindSystemTimeZoneById(id).GetUtcOffset(DateTime.UtcNow).TotalMinutes; }
            catch { offMin = Math.Round(lon / 15) * 60; }
            var utcMin = WeekMinute >= 0 ? ((SchedNow % 1440) + 1440) % 1440 : DateTime.UtcNow.Hour * 60 + DateTime.UtcNow.Minute;
            return (int)(((utcMin + offMin) % 1440 + 1440) % 1440);
        }
    }

    /// <summary>Between 23:00 and 06:00 at the airport.</summary>
    public bool NightNow => LocalSchedMinute is >= 22 * 60 or < 6 * 60;   // 22:00–06:00 airport time (user, 24 Nov: "change it from 11PM to 10PM")

    /// <summary>How far out arrivals are taken over from the whole sky (nm).</summary>
    /// <summary>How far out arrivals are taken over from the whole sky (user, 19 Nov: "Let's push the bar... 400 —
    /// I rather hit a hardware limit than an arbitrary distance"; was 200).</summary>
    public double HandoverNm { get; set; } = 400;

    /// <summary>An arrival still far out (beyond 60 nm): simulated, but not near enough to count or be drawn.</summary>
    private static bool Far(Flight f) => f.Kind == "arrival" && !f.OnGround && f.Path is not null && (f.ThrS - f.S) / Geo2.MPerNm > 60;

    /// <summary>Where the whole-sky layer has a scheduled arrival right now (null if it isn't airborne or can't be placed).</summary>
    /// <summary>The arrival metering's delay (minutes) for a scheduled arrival, from the whole sky's copy of the leg.</summary>
    public Func<ScheduleLeg, double>? MeterOf { get; set; }

    internal NetPos? NetworkPosition(ScheduleLeg l)
    {
        if (Locate?.Invoke(l.Dep) is not { } d) return null;
        var leg = new NetLeg
        {
            Airline = l.Airline, Operator = l.Operator, Type = l.Type, Reg = l.Reg, Flight = l.Flight, Dep = l.Dep, Arr = Apt.Icao,
            DepMin = l.DepMin, ArrMin = l.ArrMin, DepLat = d.lat, DepLon = d.lon, ArrLat = Apt.Data.Lat, ArrLon = Apt.Data.Lon,
            ArrElev = Apt.ElevationFt, Located = true,
        };
        leg.DistNm = Geo2.DistanceNm(leg.DepLat, leg.DepLon, leg.ArrLat, leg.ArrLon);
        // The arrival metering's delay for this flight (found 19 Nov: the take-over built its own leg with none, so the
        // metering only ever moved the map's dots — arrivals still reached the hand-over bunched as scheduled).
        leg.MeterMin = MeterOf?.Invoke(l) ?? 0;
        var p = NetworkModel.At(leg, SchedNow);
        return p is null ? null : OnRoute(p, l.Type, Key(l, 'A'));
    }

    // ------------------------------------------------------------------ filed routes in the whole sky

    /// <summary>A whole-sky flight's route near this airport (lat/lon points, origin first) and the plan it was made with.</summary>
    private sealed record NetRoute(List<(double lat, double lon)> Pts, double[] Cum, double LengthNm, (RunwayEnd? rwy, (Procedure p, Transition? t)? star)? Plan, string Runways, double MadeAt)
    {
        /// <summary>Index of the first STAR point (arrivals): the filed route's en-route points are before it.</summary>
        public int StarIdx { get; init; } = -1;
        /// <summary>The real routes' version it was made with.</summary>
        public int PairsVersion { get; init; } = PairRoutes.Version;
    }
    private readonly Dictionary<string, NetRoute> _netRoutes = new();

    /// <summary>
    /// Moves a whole-sky flight to or from this airport onto its filed route: an arrival flies the great circle only
    /// as far as its STAR (with the entry transition chosen for its origin, the same choice the hand-over makes), then
    /// the STAR; a departure flies its SID and exit, then the great circle. The schedule's timing is kept (the same
    /// fraction of the way along); the descent keeps to ~300 ft per nm of route still to go. So when the airport takes
    /// an arrival over ~200 nm out it is already on its STAR or heading for it, as on a filed flight plan.
    /// </summary>
    public NetPos OnRoute(NetPos p, string? type = null, string? key = null)
    {
        var l = p.Leg;
        var arr = l.Arr.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase);
        var dep = !arr && l.Dep.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase);
        if (!arr && !dep || l.DistNm < 30) return p;
        try
        {
            var r = RouteFor(l, arr, type ?? l.Type, key ?? $"{(arr ? 'A' : 'D')}|{l.Reg}|{l.Flight}|{l.DepMin}");
            if (r is null || r.LengthNm < 1) return p;
            var frac = Math.Clamp(p.FlownNm / Math.Max(1, l.PathNm), 0, 1);
            var at = frac * r.LengthNm;
            var i = Array.FindIndex(r.Cum, c => c >= at);
            if (i <= 0) i = 1;
            var segLen = r.Cum[i] - r.Cum[i - 1];
            var u = segLen < 1e-6 ? 0 : (at - r.Cum[i - 1]) / segLen;
            var (a, b) = (r.Pts[i - 1], r.Pts[i]);
            var (lat, lon) = NetworkModel.Intermediate(a.lat, a.lon, b.lat, b.lon, u);
            var hdg = Geo2.BearingDeg(lat, lon, b.lat, b.lon);
            // Miles to go: the route's, but no more than the way it will be flown in from here (the hand-over goes direct
            // to the STAR's next fix ahead, so a STAR that loops round left arrivals thousands of feet high — AAL2867
            // 54 nm out at 32,450 ft, every Peak session).
            var rem = Math.Min(r.LengthNm - at, Geo2.DistanceNm(lat, lon, Apt.Data.Lat, Apt.Data.Lon) * 1.3 + 10);
            var alt = p.AltFt; var phase = p.Phase;
            if (arr && phase != "climbing") { alt = Math.Min(p.CruiseFt, l.ArrElev + rem * 300 + 1500); phase = alt < p.CruiseFt - 50 ? "descending" : "cruising"; }
            return p with { Lat = lat, Lon = lon, Heading = hdg, AltFt = Math.Round(alt / 10) * 10, Phase = phase };
        }
        catch { return p; }
    }

    /// <summary>
    /// The filed route's en-route points still ahead of a whole-sky arrival being taken over (airways and fixes up to
    /// its STAR), so it keeps flying them after the hand-over — at 400 nm the hand-over can't just go direct to the STAR
    /// (user, 19 Nov: "Let's push the bar... 400").
    /// </summary>
    private List<V2>? FiledAhead(ScheduleLeg sl, NetPos np)
    {
        try
        {
            var l = np.Leg;
            var r = RouteFor(l, true, sl.Type, Key(sl, 'A'));
            if (r is null || r.StarIdx <= 1 || r.LengthNm < 1) return null;
            var frac = Math.Clamp(np.FlownNm / Math.Max(1, l.PathNm), 0, 1);
            var at = frac * r.LengthNm;
            var res = new List<V2>();
            for (var k = 1; k < r.StarIdx && k < r.Pts.Count; k++)
                if (r.Cum[k] > at + 3) res.Add(Apt.Map.ToXY(r.Pts[k].lat, r.Pts[k].lon));
            return res.Count > 0 ? res : null;
        }
        catch { return null; }
    }

    private NetRoute? RouteFor(NetLeg l, bool arr, string type, string key)
    {
        var rw = string.Join(",", (arr ? ArrRwys : DepRwys).Select(e => e.Ident));
        // Made again when the real routes change (user, 29 Dec, KMSP: 12 take-overs in the first minute after a restart were
        // made before the real routes were read and kept the great circle).
        if (_netRoutes.TryGetValue(key, out var have) && have.Runways == rw && Time - have.MadeAt < 1800 && have.PairsVersion == PairRoutes.Version) return have;
        if (_netRoutes.Count > 3000) _netRoutes.Clear();
        var other = arr ? (l.DepLat, l.DepLon) : (l.ArrLat, l.ArrLon);
        var otherXY = Apt.Map.ToXY(other.Item1, other.Item2);
        var far = otherXY.Unit * (Math.Min(otherXY.Length, 250 * Geo2.MPerNm));
        List<V2> proc = new();
        (RunwayEnd? rwy, (Procedure p, Transition? t)? star)? plan = null;
        if (arr)
        {
            plan = PlanArrival(arr ? l.Dep : l.Arr, type, l.Callsign);
            if (plan.Value.rwy is { } rwy)
            {
                var tmp = new Flight { Id = "", Callsign = "", Airline = "", Type = type, Kind = "arrival", P = Perf.For(type), Other = l.Dep, StarPick = plan.Value.star };
                if (PickStar(tmp, rwy, out var legs) is not null)
                    proc = Apt.LegsToPoints(legs, far, 11000, out _).Select(x => x.P).ToList();
                // Join the STAR where the great circle meets it: skip fixes the next one is nearer the origin than.
                while (proc.Count >= 2 && (proc[1] - otherXY).Length < (proc[0] - otherXY).Length) proc.RemoveAt(0);
                proc.RemoveAll(q => q.Length < 3 * Geo2.MPerNm);
            }
        }
        else
        {
            var deps = DepRwys.Count > 0 ? DepRwys : DepRwy is null ? new() : new List<RunwayEnd> { DepRwy };
            var sid = deps.Count == 0 ? null : ChooseSid(deps, l.Arr);
            var rwy = sid is null ? deps.FirstOrDefault() : deps.FirstOrDefault(e => Serves(sid.Value.p, e)) ?? deps.FirstOrDefault();
            if (rwy is not null)
            {
                var tmp = new Flight { Id = "", Callsign = "", Airline = "", Type = type, Kind = "departure", P = Perf.For(type), Other = l.Arr, Rwy = rwy, SidPick = sid };
                if (PickSid(tmp, rwy, out var legs) is not null && legs.Count > 0)
                    proc = new List<V2> { rwy.FarEnd }.Concat(Apt.LegsToPoints(legs, rwy.FarEnd, rwy.ElevationFt + 400, out _, hybrid: true).Select(x => x.P)).ToList();
                // Leave the SID where the great circle to the destination is the way on.
                while (proc.Count >= 2 && (proc[^2] - otherXY).Length < (proc[^1] - otherXY).Length) proc.RemoveAt(proc.Count - 1);
            }
        }
        // The rest of the filed route (FAA preferred route string, airways and fixes from the FAA's NASR data),
        // between the other airport and the STAR (or after the SID); the great circle when there's none.
        // The real route flown between the two airports first (the LAIA Collector's pair route — the same order the whole
        // sky flies: user, 29 Dec, YVR–MSP: "sim traffic entering BAINY weirdly … they fly direct until they are drawn" —
        // SCX294 and SCX396 came at BAINY4 on the great circle, no FAA preferred route from the west, and were re-planned at
        // 39 nm when found outside where real arrivals fly), then the FAA preferred route, then the great circle.
        var real = RealPairEnroute(l, arr, proc);
        var enroute = real ?? EnrouteFor(l, arr, type, plan?.star, proc);
        var pts = new List<(double lat, double lon)>();
        if (arr)
        {
            pts.Add(other);
            pts.AddRange(enroute);
            pts.AddRange(proc.Select(q => Apt.Map.ToLatLon(q)));
            pts.Add((Apt.Data.Lat, Apt.Data.Lon));
        }
        else
        {
            pts.Add((Apt.Data.Lat, Apt.Data.Lon));
            pts.AddRange(proc.Select(q => Apt.Map.ToLatLon(q)));
            pts.AddRange(enroute);
            pts.Add(other);
        }
        var cum = new double[pts.Count];
        for (var k = 1; k < pts.Count; k++) cum[k] = cum[k - 1] + Geo2.DistanceNm(pts[k - 1].lat, pts[k - 1].lon, pts[k].lat, pts[k].lon);
        var r = new NetRoute(pts, cum, cum[^1], plan, rw, Time) { StarIdx = arr ? 1 + enroute.Count : -1 };
        _netRoutes[key] = r;
        return r;
    }

    /// <summary>Routes flown on their filed route string (airways and fixes), for the control page.</summary>
    public int FiledRoutesFlown { get; private set; }

    /// <summary>
    /// The en-route part of a whole-sky flight's filed route: the FAA preferred route between the two airports (the
    /// row that names this STAR, or SID), its fixes and airways placed with the NASR data. Empty when there's no row
    /// or it can't be placed sensibly (then the great circle is flown).
    /// </summary>
    private List<(double lat, double lon)> EnrouteFor(NetLeg l, bool arr, string type, (Procedure p, Transition? t)? star, List<V2> proc)
    {
        var none = new List<(double lat, double lon)>();
        if (NavData is null || Routes is null) return none;
        var jet = Perf.For(type).Family != "turboprop";
        var hdg = ArrRwy?.Heading ?? 0;
        string[] toks;
        if (arr)
        {
            if (star is not { } st) return none;
            var r = Routes.Arrival(l.Dep, Apt.Icao, hdg, jet, tok => AirportRules.Base(tok) == AirportRules.Base(st.p.Name));
            if (r is null) return none;
            var k = Array.FindIndex(r.Value.row.Route, t => AirportRules.Base(t) == AirportRules.Base(st.p.Name));
            if (k < 0) return none;
            toks = r.Value.row.Route[..k];
        }
        else
        {
            var deps = DepRwys.Count > 0 ? DepRwys : DepRwy is null ? new() : new List<RunwayEnd> { DepRwy };
            var sid = deps.Count == 0 ? null : ChooseSid(deps, l.Arr);
            var r = Routes.Departure(Apt.Icao, l.Arr, hdg, jet, tok => sid is { } sd ? AirportRules.Base(tok) == AirportRules.Base(sd.p.Name) : false);
            if (r is null) return none;
            var k = Array.FindIndex(r.Value.row.Route, t => sid is { } sd && AirportRules.Base(t) == AirportRules.Base(sd.p.Name));
            if (k < 0) return none;
            toks = r.Value.row.Route[(k + 1)..];
        }
        var start = arr ? (l.DepLat, l.DepLon) : proc.Count > 0 ? Apt.Map.ToLatLon(proc[^1]) : (Apt.Data.Lat, Apt.Data.Lon);
        var pts = NavData.Expand(toks, start.Item1, start.Item2).Select(x => (x.lat, x.lon)).ToList();
        // Not the airports themselves, nothing already in the procedure part, and only points between the two ends.
        var procLl = proc.Select(q => Apt.Map.ToLatLon(q)).ToList();
        pts = pts.Where(p => Geo2.DistanceNm(p.lat, p.lon, Apt.Data.Lat, Apt.Data.Lon) > 15
                          && Geo2.DistanceNm(p.lat, p.lon, arr ? l.DepLat : l.ArrLat, arr ? l.DepLon : l.ArrLon) > 15
                          && !procLl.Any(q => Geo2.DistanceNm(p.lat, p.lon, q.lat, q.lon) < 1)).ToList();
        if (pts.Count == 0) return none;
        // Sanity: a route more than half as long again as the great circle is a mismatch (a name placed in the wrong
        // part of the country): fly the great circle instead.
        double len = 0; var prev = arr ? (l.DepLat, l.DepLon) : start;
        foreach (var p in pts) { len += Geo2.DistanceNm(prev.Item1, prev.Item2, p.lat, p.lon); prev = p; }
        if (len > 1.5 * l.DistNm + 50) return none;
        FiledRoutesFlown++;
        return pts;
    }

    /// <summary>Whole-sky routes near this airport on the real route between the two airports (for the log).</summary>
    public int RealRoutesFlown { get; private set; }

    /// <summary>
    /// The real route between the two airports (PairRoutes: the most typical real path of the newest days' flights), the part
    /// between the other airport and where the procedure part takes over: for an arrival, up to the point of the real route
    /// nearest its STAR's first point (joined there, as real flights are); for a departure, from the point nearest the end of
    /// its SID. Null when there's no real route or it doesn't come within 25 nm of the procedure.
    /// </summary>
    private List<(double lat, double lon)>? RealPairEnroute(NetLeg l, bool arr, List<V2> proc)
    {
        try
        {
            var rt = arr ? PairRoutes.Get(l.Dep, Apt.Icao) : PairRoutes.Get(Apt.Icao, l.Arr);
            var pts = new List<(double lat, double lon)>();
            if (rt is not null && rt.Lat.Length >= 3) for (var i = 0; i < rt.Lat.Length; i++) pts.Add((rt.Lat[i], rt.Lon[i]));
            // No real route of its own: the real streams out of the origin and into the destination in its direction (user,
            // 29 Dec — the whole sky flies the same, PairRoutes.Streams).
            else if ((arr ? PairRoutes.Streams(l.Dep, Apt.Icao, l.DepLat, l.DepLon, Apt.Data.Lat, Apt.Data.Lon)
                          : PairRoutes.Streams(Apt.Icao, l.Arr, Apt.Data.Lat, Apt.Data.Lon, l.ArrLat, l.ArrLon)) is { Count: > 2 } st) pts.AddRange(st);
            else return null;
            if (proc.Count > 0)
            {
                var join = Apt.Map.ToLatLon(arr ? proc[0] : proc[^1]);
                var bi = -1; var bd = double.MaxValue;
                for (var i = 0; i < pts.Count; i++) { var d = Geo2.DistanceNm(pts[i].lat, pts[i].lon, join.lat, join.lon); if (d < bd) { bd = d; bi = i; } }
                if (bi < 0 || bd > 25) return null;
                pts = arr ? pts.Take(bi).ToList() : pts.Skip(bi + 1).ToList();
            }
            var o = arr ? (l.DepLat, l.DepLon) : (l.ArrLat, l.ArrLon);
            pts = pts.Where(p => Geo2.DistanceNm(p.lat, p.lon, Apt.Data.Lat, Apt.Data.Lon) > 15 && Geo2.DistanceNm(p.lat, p.lon, o.Item1, o.Item2) > 15).ToList();
            if (pts.Count == 0) return null;
            RealRoutesFlown++;
            return pts;
        }
        catch { return null; }
    }

    /// <summary>Where a take-over arrival's way here comes from, for the log.</summary>
    private string RouteSource(NetLeg l)
    {
        if (PairRoutes.Get(l.Dep, Apt.Icao) is not null) return "on the real route between the two airports";
        var ends = PairRoutes.StreamEnds(l.Dep, Apt.Icao, l.DepLat, l.DepLon, Apt.Data.Lat, Apt.Data.Lon);
        if (ends.Length > 0) return $"no real route between the two airports — on the real streams {ends} them in its direction";
        return PairRoutes.Count == 0 ? "the real routes aren't loaded yet — the FAA preferred route if there is one, else the great circle"
            : "no real route between the two airports, nor a real stream in its direction — the FAA preferred route if there is one, else the great circle";
    }

    /// <summary>The arrival plan (runway, STAR) a whole-sky flight's route was made with, so the hand-over keeps it.</summary>
    private (RunwayEnd? rwy, (Procedure p, Transition? t)? star)? RoutePlan(string key) =>
        _netRoutes.TryGetValue(key, out var r) && r.Plan is { } pl && pl.rwy is not null && (ArrRwys.Contains(pl.rwy) || ArrRwy == pl.rwy) ? pl : null;

    /// <summary>
    /// Takes over a scheduled arrival from the whole sky where it is now (position, level): it flies direct to its
    /// STAR, descends from its cruise level at the top of descent, and then the STAR, approach and landing as usual.
    /// </summary>
    private string _takeWhy = "";
    private readonly Dictionary<string, int> _takeFails = new();
    private readonly Dictionary<string, string> _takeWhyLast = new();

    /// <summary>
    /// A take-over still being placed in the sequence, one try per update (user, 24 Dec, KFLL on the NAS: a take-over that
    /// needed several tries built its way in up to four times in one update — ~0.55 s each, up to 2.2 s while all the
    /// traffic waited). Live, each update builds its way in at most once; the next try follows on the next update.
    /// </summary>
    private sealed class TakeResume
    {
        public (RunwayEnd? rwy, (Procedure p, Transition? t)? star) Plan;
        public NetPos Np = null!;
        public Func<double, double> Need = null!;
        public bool Before;
        public double Mine, D, StepNm, StartedAt;
        public string Why = "";
        public Foreign? Near;
        public int Tries, MaxTries;
    }
    private readonly Dictionary<string, TakeResume> _takeResume = new();
    /// <summary>True when the last SpawnFromNetwork call left its take-over for the next update (not a failure).</summary>
    private bool _takePending;

    private bool TakeSameRunway(Flight g, RunwayEnd rwy, Func<double, double> need)
    {
        var gd = (g.ThrS - g.S) / Geo2.MPerNm;
        return Flights.Any(o => o != g && !o.Done && o.Kind == "arrival" && !o.OnGround && o.Rwy?.Runway == rwy.Runway
            && (o.Phase == "go-around" ? 12.0 : (o.ThrS - o.S) / Geo2.MPerNm) is var od && Math.Abs(od - gd) < need(Math.Max(od, gd)));
    }
    // On the same STAR or stream, whatever its runway (user, 14 Dec, KLAX: JBU2501 for 24R and AAL2902 for 25L were
    // taken over in the same second at the same spot on SEAVU2 — each checked only against its own runway — and
    // flew side by side for 15 minutes in front of him): the 19 Nov gaps (10 nm before the STAR, 7 on it, 5 on the
    // approach) as a straight line from every arrival on the same stream, the ones taken over this moment included.
    private bool TakeSameStream(Flight g, RunwayEnd rwy, Func<double, double> need)
    {
        var key = StreamKey(g);
        var gd = (g.ThrS - g.S) / Geo2.MPerNm;
        return Flights.Any(o => o != g && !o.Done && o.Kind == "arrival" && !o.OnGround && o.Rwy is { } orr && orr.Runway != rwy.Runway
            && StreamKey(o) == key && (o.Pos - g.Pos).Length < need(Math.Max(gd, (o.ThrS - o.S) / Geo2.MPerNm)) * Geo2.MPerNm);
    }
    private Foreign? TakeOtherField(Flight g, Func<double, double> need)
    {
        var gd = (g.ThrS - g.S) / Geo2.MPerNm;
        return Others.FirstOrDefault(o => o.Kind == "arrival" && o.Phase != "user" && o.AltFt > 500 && Math.Abs(o.AltFt - g.AltFt) < 1000
            && (o.Pos - g.Pos).Length < need(gd) * Geo2.MPerNm);
    }

    /// <summary>
    /// A take-over, timed (agreed 25 Dec: KBOS take-overs took about 220 ms each, 76 in 75 minutes — measured before
    /// anything is changed): one over 100 ms is logged with how many ways in it built and how long they took.
    /// </summary>
    internal Flight? SpawnFromNetwork(ScheduleLeg l, NetPos np)
    {
        var b0 = _builds; var bms0 = _buildTicks; var rh0 = _rvHits; var rm0 = _rvMisses; var rt0 = _rvTicks; var stg0 = (long[])_stg.Clone();
        var ct0 = _coneTicks; var cw0 = _coneWays;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var f = SpawnFromNetworkCore(l, np);
        var ms = sw.Elapsed.TotalMilliseconds;
        if (ms > 100 && !_testTake)
        {
            var nb = _builds - b0; var bms = (_buildTicks - bms0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            var rm = _rvMisses - rm0; var rh = _rvHits - rh0; var rms = (_rvTicks - rt0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            var stages = string.Join(", ", Enumerable.Range(0, _stg.Length).Select(k => (k, ms: (_stg[k] - stg0[k]) * 1000.0 / System.Diagnostics.Stopwatch.Frequency))
                .Where(x => x.ms >= 1).OrderByDescending(x => x.ms).Select(x => $"{StageNames[x.k]} {x.ms:0}"));
            var cms = (_coneTicks - ct0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Log($"{Apt.Icao}: take-over of {l.Callsign} took {ms:0} ms — {nb} way{(nb == 1 ? "" : "s")} in built ({bms:0} ms: {(stages.Length > 0 ? stages : "no stage over 1 ms")}; of which choosing against the real lanes {cms:0} ms, {_coneWays - cw0} vectored ways judged on {Environment.ProcessorCount} cores; real-track search {rm} worked out ({rms:0} ms), {rh} remembered), the rest {ms - bms:0} ms{(f is null && _takePending ? "; placing it goes on next update" : f is null ? $"; not taken ({_takeWhy})" : "")}");
        }
        else if (!_testTake && _rvMisses - rm0 > 0)
        {
            var rms = (_rvTicks - rt0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Log($"{Apt.Icao}: take-over of {l.Callsign} took {ms:0} ms — real-track search worked out {_rvMisses - rm0} time{(_rvMisses - rm0 == 1 ? "" : "s")} ({rms:0} ms), {_rvHits - rh0} remembered");
        }
        return f;
    }
    private bool _testTake;
    private int _builds;
    private long _buildTicks;

    private Flight? SpawnFromNetworkCore(ScheduleLeg l, NetPos np)
    {
        _takePending = false;
        var tkey = Key(l, 'A');
        // A take-over already being placed: its next try (one build), from where the last one left off.
        if (_takeResume.TryGetValue(tkey, out var rs))
        {
            if (Time - rs.StartedAt > 120) { _takeResume.Remove(tkey); }
            else return TakeTry(l, tkey, rs);
        }
        // Never taken over just off the ground far away (it would be flown on from there at that height).
        _takeWhy = "";
        if (np.AltFt < 3000 && Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, np.Lat, np.Lon) > 25) { _takeWhy = $"only {np.AltFt:0} ft that far out"; return null; }
        var plan = RoutePlan(tkey) ?? KeptPlan(tkey) ?? PlanArrival(l.Dep, l.Type, l.Callsign);
        // The injection rule (user, 29 Dec): never brought in within 10 nm of another aircraft (7 nm on the same STAR) — later.
        if (UseAirCore && InjectionClash(Apt.Map.ToXY(np.Lat, np.Lon), plan.star is { } pst ? pst.p.Name : null) is { } ic)
        { _takeWhy = $"within {ic} — brought in later (the injection rule)"; return null; }
        var f = SpawnArrival(0, false, l, plan, entry: (Apt.Map.ToXY(np.Lat, np.Lon), np.AltFt, np.CruiseFt), via: FiledAhead(l, np));
        // The whole sky flies every leg on its own, so two arrivals can be almost on top of each other when they're
        // taken over (most at the start, when everything within 200 nm appears at once). Far out the arrival manager
        // spaces them with speed; close in it can't, so a clashing one starts on its arrival route one slot further
        // back (5 nm behind the one it clashed with), as if it had been sequenced before it got here.
        // How far apart in track miles (user, 19 Nov): at least 5 on the approach (vectors and final), 7 on the STAR,
        // 10 before it — measured to the same runway, by the farther of the two. And the same distances (straight line,
        // within 1,000 ft) from the arrivals of the other airports LAIA runs, the satellite fields and the main airport
        // ("make sure that includes aircraft to satellite fields as well").
        if (f is not null && plan.rwy is not null)
        {
            var mine = f.ThrS / Geo2.MPerNm;
            var need = InjectGap(f.AppNm, f.StarNm);
            var starNm = f.StarNm;
            // A route that loops from the start (KJFK Peak, 24 Nov: AAL1049 and JBU168 on CAMRN5 for 31L turned 437° and
            // 332° in their first 25 nm): started on its own way in at the same distance instead, when that doesn't.
            if (Turned(f, 25) > 300 && !f.Test)
            {
                var turned = Turned(f, 25);
                Flights.Remove(f);
                var alt = SpawnArrival(mine, false, l, plan);
                if (alt is not null && Turned(alt, 25) <= 300) { Log($"{alt.Callsign}: its way in from where it was turns {turned:0}° in the first 25 nm — started on {alt.Route} {mine:0} track nm out instead"); f = alt; }
                else { if (alt is not null) Flights.Remove(alt); Flights.Add(f); }
            }
            // A way in that isn't realistic from where it is (user, 24 Dec: CSN699 for JFK was taken over 48 nm out with its
            // best way in 31% inside the real lanes, and flew over LaGuardia at 8,000 ft and through its arrivals): under
            // half inside, or crossing another airport's floor, it starts on its real way in at the same distance instead,
            // when that one is better; else it flies the way it has, its descent kept above the other airport's floor.
            if (!f.Test && ((!double.IsNaN(f.ConeInside) && f.ConeInside < 0.5) || AreaConflict(f) is not null))
            {
                var why0 = AreaConflict(f) is { } ac ? $"its way in from where it is would cross {ac}" : $"its best way in from where it is is only {f.ConeInside:0%} inside where real arrivals fly";
                Flights.Remove(f);
                var alt2 = SpawnArrival(mine, false, l, plan);
                if (alt2 is not null && (double.IsNaN(alt2.ConeInside) || alt2.ConeInside >= Math.Max(0.5, double.IsNaN(f.ConeInside) ? 0 : f.ConeInside)) && AreaConflict(alt2) is null)
                { Log($"{alt2.Callsign}: {why0} — started on its real way in {mine:0} track nm out instead ({alt2.Route})"); f = alt2; }
                else { if (alt2 is not null) Flights.Remove(alt2); Flights.Add(f); Log($"{f.Callsign}: {why0}; no better way in from further back — it flies this one, kept above other airports' floors"); }
            }
            var near = TakeOtherField(f, need);
            // Placed by its landing slot as well (user, 24 Nov: "Sim traffic should be added already sequenced without
            // looping"): where it starts, its predicted landing must fit between the others' with the gap needed, or
            // be late by no more than speed can still take before 20 nm — no delay vectors or loops to fix the start.
            var shortSec = SlotShort(f);
            var clashRwy = TakeSameRunway(f, plan.rwy, need); var clashStream = TakeSameStream(f, plan.rwy, need);
            // Never moved (the shared picture, P3a, agreed 28 Dec: in a persistent world the aircraft already exists — moving
            // it back along its way is a jump anyone drawing it or watching the map sees; SWA1399 went from 261 to 287 nm
            // out, and KATL's waking on 27 Dec placed aircraft by jumps): it's taken over where it really is and spaced by
            // speed and its way in from there. Only one already inside the hard minimum of another (3 or 5 nm and 1,000
            // ft) is left out — never moved.
            var moveIt = clashRwy || clashStream || near is not null || shortSec > 0;
            if (moveIt)
            {
                moveIt = false;
                if (FloorClash(f) is { } fc)
                {
                    Flights.Remove(f);
                    _takeWhy = $"already inside the minimum from {fc} where it is — left out rather than moved";
                    return null;
                }
                var whyNot = clashRwy ? $"close to the traffic for {plan.rwy.Ident}" : clashStream ? "close to the traffic on its way in" : near is not null ? $"close to {near.Callsign} ({near.Airport})" : $"{shortSec:0} s more delay than speed can take for {plan.rwy.Ident}";
                Log($"{f.Callsign}: taken over where it is ({mine:0} track nm out; {whyNot}) — spaced by speed and its way in from here, not moved");
            }
            if (moveIt)
            {
                Flights.Remove(f);
                var why = clashRwy || clashStream || near is not null ? "" : $"its landing would be {shortSec:0} s more than speed can take behind the traffic for {plan.rwy.Ident}";
                var st = new TakeResume
                {
                    Plan = plan, Np = np, Need = need, Before = mine > starNm + 0.5, Mine = mine, D = mine, Why = why,
                    StepNm = why.Length > 0 ? shortSec / 12 + 1 : 0,   // about 300 kt behind: 12 s a mile
                    Near = near, Tries = 0, StartedAt = Time,
                    MaxTries = SpreadWork && _takeFails.GetValueOrDefault(tkey) > 0 ? 3 : 8,
                };
                if (SpreadWork)
                {
                    // Live: the tries follow one per update.
                    _takeResume[tkey] = st;
                    _takePending = true; _takeWhy = "being placed in the sequence, a try per update";
                    return null;
                }
                while (true)
                {
                    var g = TakeTry(l, tkey, st);
                    if (g is not null || !_takePending) return g;
                }
            }
        }
        if (f is null && _takeWhy.Length == 0) _takeWhy = "its way in couldn't be built";
        // No real way in where there are real tracks: it isn't brought in on LAIA's old rules (user, 30 Dec: "completely remove the old rules
        // as an option for any field that has ADSB data"); it's tried again, from further on, and comes in when one fits.
        if (f is { Rwy: { } nrw } && NoRealWayIn(f))
        {
            Flights.Remove(f); AirCoreOld("arrival tries put off (no real way in from there yet)");
            _takeWhy = $"no real way in to {nrw.Ident} from there yet — brought in later";
            return null;
        }
        if (f is not null) Log($"{f.Callsign}: taken over from the whole sky {Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, np.Lat, np.Lon):0} nm out at {np.AltFt:0} ft ({np.Phase}), from {l.Dep} ({RouteSource(np.Leg)}), {f.Route} for runway {f.Rwy?.Ident}");
        if (f is not null) RoomToDescend(f);
        return f;
    }

    /// <summary>One try at placing a clashing take-over further back (one way in built). Returns the flight once it fits;
    /// null with _takePending when another try is due, or null with _takeWhy when it can't be placed.</summary>
    private Flight? TakeTry(ScheduleLeg l, string tkey, TakeResume st)
    {
        _takePending = false; _takeWhy = "";
        var plan = st.Plan; var rwy = plan.rwy!; var np = st.Np; var need = st.Need;
        var tries = st.Tries;
        if (tries >= st.MaxTries)
        {
            _takeResume.Remove(tkey);
            _takeWhy = $"no place in the sequence for {rwy.Ident} in {st.MaxTries} tries ({(st.Why.Length > 0 ? st.Why : $"too close to {(st.Near is not null ? $"{st.Near.Callsign} ({st.Near.Airport})" : "the traffic ahead")}")})";
            return null;
        }
        var d = ArrivalSlot(tries == 0 ? st.D + st.StepNm : st.D + Math.Max(st.StepNm > 0 ? st.StepNm : need(st.D), st.StepNm > 0 ? 1 : 0), rwy, st.Before ? st.Mine + 80 : Math.Max(60, st.Mine + 40), need);
        if (d < 0) { _takeResume.Remove(tkey); _takeWhy = $"no free slot for {rwy.Ident} within reach{(tries > 0 ? $" after {tries} tries" : "")}"; return null; }
        Flight? g;
        if (st.Before)
        {
            // Still before its STAR: taken over further back on its way in, at the same level.
            var at = Apt.Map.ToXY(np.Lat, np.Lon);
            g = SpawnArrival(0, false, l, plan, entry: (at + at.Unit * ((d - st.Mine + 0.3 + tries * 0.5) * Geo2.MPerNm), np.AltFt, np.CruiseFt), via: FiledAhead(l, np));
        }
        else g = SpawnArrival(d, false, l, plan);
        if (g is null) { _takeResume.Remove(tkey); _takeWhy = "its way in from further back couldn't be built"; return null; }
        var near2 = TakeOtherField(g, need);
        var rw2 = TakeSameRunway(g, rwy, need); var sm2 = TakeSameStream(g, rwy, need);
        var short2 = near2 is null && !rw2 && !sm2 ? SlotShort(g) : 0;
        if (near2 is null && !rw2 && !sm2 && short2 <= 0)
        {
            _takeResume.Remove(tkey);
            Log($"{g.Callsign}: taken over from the whole sky, sequenced: starts {(g.ThrS - g.S) / Geo2.MPerNm:0} track nm out (it was {st.Mine:0}, {(st.Why.Length > 0 ? st.Why : $"too close to {(st.Near is not null ? $"{st.Near.Callsign} ({st.Near.Airport})" : "the traffic ahead")}")}), {g.Route} for runway {g.Rwy?.Ident}");
            RoomToDescend(g);
            return g;
        }
        st.StepNm = short2 > 0 ? short2 / 12 + 1 : 0;
        st.Near = near2 ?? st.Near;
        st.D = Math.Max(d, (g.ThrS - g.S) / Geo2.MPerNm);
        st.Tries = tries + 1;
        Flights.Remove(g);
        _takePending = true; _takeWhy = "being placed in the sequence, a try per update";
        return null;
    }

    /// <summary>
    /// Compared with real traffic as it flies (user, 10 Dec: "every review compares against the real bands"): every 30 s
    /// from 45 to 8 nm out, its height against the middle half of real arrivals there and its speed against theirs with
    /// as many track miles to go (20 ft and 10 kt of slack). Said when it lands.
    /// </summary>
    private void BandSample(Flight f)
    {
        if (f.Kind == "departure" && f.DepRef is { } dr && !f.OnGround && f.Path is not null && Time - f.DepBandAt >= 30)
        {
            f.DepBandAt = Time;
            var k = (int)Math.Round((f.S - f.DepRefS0) / Geo2.MPerNm);
            if (k >= 2 && k < dr.AltMid.Length && !double.IsNaN(dr.AltLo[k]))
            {
                var slack = dr.AltHi[k] - dr.AltLo[k] < 300 ? 100 : 20;
                f.DepBandN++;
                if (f.AltFt > dr.AltHi[k] + slack) f.DepBandHigh++; else if (f.AltFt < dr.AltLo[k] - slack) f.DepBandLow++;
            }
            if (k >= 2 && k < dr.IasMid.Length && !double.IsNaN(dr.IasLo[k]))
            {
                f.DepSpdN++;
                if (f.Ias > dr.IasHi[k] + 10) f.DepSpdFast++; else if (f.Ias < dr.IasLo[k] - 10) f.DepSpdSlow++;
            }
            return;
        }
        if (f.Kind != "arrival" || f.OnGround || f.Rwy is not { } rwy || f.Path is null || f.Test || Time - f.BandAt < 30) return;
        var toGo = (f.ThrS - f.S) / Geo2.MPerNm;
        if (toGo < 8) return;
        if (f.Pos.Length > 45 * Geo2.MPerNm)
        {
            // The whole descent is judged (user, 15 Dec): beyond 45 nm against the real flights between its two airports,
            // once they're coming down (their median under its cruise level).
            f.BandAt = Time;
            var pm = PairAltAt(f, f.Pos);
            if (!double.IsNaN(pm) && pm < (f.CruiseFt > 0 ? f.CruiseFt : f.AltFt) - 500)
            {
                f.FarN++;
                if (f.AltFt > pm + 1000) f.FarHigh++; else if (f.AltFt < pm - 1000) f.FarLow++;
            }
            return;
        }
        f.BandAt = Time;
        var dir = f.Path.At(Math.Min(f.Path.Length, f.S)).dir;
        var lo = RealAltAt(rwy, f.Pos, dir, "arrival", 0.25, 10);
        var hi = RealAltAt(rwy, f.Pos, dir, "arrival", 0.75, 10);
        if (!double.IsNaN(lo) && !double.IsNaN(hi))
        {
            f.BandN++;
            // ±100 ft on a level stretch (a band narrower than 300 ft: altitude-hold wobble isn't a miss), else 20 ft.
            var slack = hi - lo < 300 ? 100 : 20;
            if (f.AltFt > hi + slack) { f.BandHigh++; f.BandWorstFt = Math.Max(f.BandWorstFt, f.AltFt - hi); }
            else if (f.AltFt < lo - slack) { f.BandLow++; f.BandWorstFt = Math.Max(f.BandWorstFt, lo - f.AltFt); }
        }
        if (RealIasBand(rwy, toGo) is { } sb)
        {
            f.SpdN++;
            if (f.Ias > sb.p75 + 10) f.SpdFast++;
            else if (f.Ias < sb.p25 - 10) f.SpdSlow++;
        }
    }

    /// <summary>Where it got onto the glideslope: on the centreline, 3–15 nm out, at or above the glidepath height there
    /// less 60 ft (user, 10 Dec: real arrivals capture it from just below, where they come from).</summary>
    private void CaptureCheck(Flight f)
    {
        if (f.Kind != "arrival" || f.OnGround || f.Rwy is not { } r || !double.IsNaN(f.CaptureNm) || f.Test) return;
        var along = -r.Along(f.Pos) / Geo2.MPerNm;
        if (along is < 3 or > 15 || Math.Abs(r.Offset(f.Pos)) > 0.3 * Geo2.MPerNm || Math.Abs(Geo2.Diff(f.Heading, r.Heading)) > 15) return;
        if (f.AltFt >= r.ElevationFt + 50 + 318 * along - 60) { f.CaptureNm = along; f.CaptureFt = f.AltFt; }
    }

    private readonly Dictionary<string, double> _realCapture = new();
    /// <summary>The real arrivals' median distance out where they got onto the glideslope of this runway (NaN: too few).</summary>
    /// <summary>
    /// As real arrivals fly an ILS (user, 13 Dec, KSEA–KIAD: half of LAIA's arrivals got onto the glideslope at the real
    /// ~10 nm; the other half all at 6.3 nm — lined up 12–14 nm out, they kept descending 150–370 ft BELOW the glideslope,
    /// pulled down by the real arrivals' median, which on the final mixes those level at 3,000 and at 4,000 waiting for
    /// it): once lined up on its final, never below the glideslope — level until it comes down to meet it, then down it.
    /// Before it's lined up, within 10 nm beyond where real arrivals to this runway get onto the glideslope (their median),
    /// not below the glideslope height there (the real join height) unless an "at or below" says so. Returns the
    /// vertical speed to fly.
    /// </summary>
    private double OnTheGlideslope(Flight f, RunwayEnd rwy, double dth, double vsTarget)
    {
        if (f.Phase is "go-around" or "flare" || f.WentAround && f.Rejoin || dth < 1.5) return vsTarget;
        var nm = Geo2.MPerNm;
        var gsFt = rwy.ElevationFt + 50 + dth * 318;
        var lined = rwy.Along(f.Pos) < 0 && Math.Abs(rwy.Offset(f.Pos)) < 0.4 * nm && Math.Abs(Geo2.Diff(f.Heading, rwy.Heading)) < 20 && dth < 25;
        var slope = -(f.Gs * 101.27 * Math.Tan(3 * Math.PI / 180));
        if (lined)
        {
            if (f.AltFt < gsFt - 40) return Math.Max(vsTarget, 0);                       // under it: level until it reaches us
            if (f.AltFt < gsFt + 60) return Math.Max(vsTarget, slope - (f.AltFt - gsFt) * 3);   // on it: down it, never through it
            return vsTarget;                                                             // above it: the descent as planned
        }
        var cap = RealCaptureNm(rwy);
        if (double.IsNaN(cap) || dth < cap || dth > cap + 10) return vsTarget;
        var joinFt = rwy.ElevationFt + 50 + cap * 318 - 100;
        var capAhead = f.AltLimits.Where(c => c.Max > 0 && c.S >= f.S && c.S - f.S < 12 * nm).Select(c => c.Max).DefaultIfEmpty(double.MaxValue).Min();
        var floor = Math.Min(joinFt, capAhead);
        if (f.AltFt <= floor + 50) return Math.Max(vsTarget, Math.Min(0, (floor - f.AltFt) * 2));
        return Math.Max(vsTarget, -Math.Max(150, (f.AltFt - floor) * 4));
    }

    private double RealCaptureNm(RunwayEnd r)
    {
        if (Learned is not { Samples.Count: > 0 } prof) return double.NaN;
        lock (_realCapture) if (_realCapture.TryGetValue(r.Ident, out var c)) return c;
        var l = new List<double>();
        foreach (var smp in prof.Samples)
        {
            if (smp.Kind != "arrival" || smp.Runway != r.Ident) continue;
            foreach (var q in smp.Points)
            {
                if (q.Length < 3) continue;
                var xy = Apt.Map.ToXY(q[0], q[1]);
                var along = -r.Along(xy) / Geo2.MPerNm;
                if (along is < 3 or > 15 || Math.Abs(r.Offset(xy)) > 0.3 * Geo2.MPerNm) continue;
                if (q[2] >= r.ElevationFt + 50 + 318 * along - 60) { l.Add(along); break; }
            }
        }
        l.Sort();
        var res = l.Count >= 10 ? l[l.Count / 2] : double.NaN;
        lock (_realCapture) _realCapture[r.Ident] = res;
        return res;
    }

    private string BandReport(Flight f)
    {
        var parts = new List<string>();
        if (!double.IsNaN(f.CaptureNm) && f.Rwy is { } cr)
        {
            var real = RealCaptureNm(cr);
            parts.Add($"onto the glideslope {f.CaptureNm:0.0} nm out at {f.CaptureFt:N0} ft{(double.IsNaN(real) ? "" : $" (real arrivals: {real:0.0} nm, half of them)")}");
        }
        if (f.FarN > 0) parts.Add($"beyond 45 nm within 1,000 ft of the real flights from {f.Other} {f.FarN - f.FarHigh - f.FarLow} of {f.FarN} times ({f.FarHigh} above, {f.FarLow} below)");
        if (f.BandN > 0) parts.Add($"height in the real middle half {f.BandN - f.BandHigh - f.BandLow} of {f.BandN} times{(f.BandHigh + f.BandLow > 0 ? $" ({f.BandHigh} above, {f.BandLow} below, at most {f.BandWorstFt:0} ft out)" : "")}");
        if (f.RealBandNote.Length > 0) parts.Add("last plan's " + f.RealBandNote);
        if (f.SpdN > 0) parts.Add($"speed {f.SpdN - f.SpdFast - f.SpdSlow} of {f.SpdN}{(f.SpdFast + f.SpdSlow > 0 ? $" ({f.SpdFast} faster, {f.SpdSlow} slower)" : "")}");
        return parts.Count == 0 ? "" : "; against real arrivals: " + string.Join(", ", parts);
    }

    /// <summary>
    /// Room to get down (user, 10 Dec, LGA: RPA5637 taken over 21 nm out at 7,850 ft, too high to make it, went around):
    /// an arrival with fewer track miles left than a normal descent needs (300 ft per nm, and 2 nm level to slow) is
    /// given a longer way in inside the real cone, as a controller would; logged.
    /// </summary>
    private void RoomToDescend(Flight f)
    {
        if (f.Rwy is not { } rwy || f.Path is null || f.Test || f.AirCore) return;
        var nm = Geo2.MPerNm;
        var have = (f.ThrS - f.S) / nm;
        var need = Math.Max(0, f.AltFt - rwy.ElevationFt) / 300 + 2;
        if (have >= need) return;
        var was = have;
        f.ConeWantNm = need + 3;
        try { BuildArrivalPath(f, null, f.Pos); } catch (Exception ex) { Log($"{f.Callsign}: a longer way in failed: {ex.Message}"); }
        finally { f.ConeWantNm = double.NaN; }
        f.S = 0; f.EtaAt = -99;
        var now = f.ThrS / nm;
        Log(now >= need
            ? $"{f.Callsign}: too high for the miles left ({f.AltFt:0} ft, {was:0} track nm; needs about {need:0}) — given a longer way in, {now:0} track nm ({f.Route})"
            : $"{f.Callsign}: too high for the miles left ({f.AltFt:0} ft, {was:0} track nm; needs about {need:0}) — the longest way in inside the real cone is {now:0} nm; it slows and descends as steeply as it can");
    }

    private double Until(int weekMin) => ((weekMin - SchedNow) % 10080 + 10080 + 5040) % 10080 - 5040;

    // ------------------------------------------------------------------ peak-hour test setting
    private double _peakOffset;
    private bool _peakSet, _wasPeak;
    private double _peakStart, _peakLen = 180;
    /// <summary>What the peak test is replaying, for the control page (null when not in use).</summary>
    public string? PeakInfo { get; private set; }

    /// <summary>The schedule's clock: the real time, or in the peak test the replayed busiest hours.</summary>
    /// <summary>The schedule clock (minute of the week), shifted during the peak test.</summary>
    public double ScheduleClock => SchedNow;
    private double SchedNow => ClockFrom?.Invoke() ?? ((WeekMinute + _peakOffset) % 10080 + 10080) % 10080;

    /// <summary>
    /// A neighbouring field (JFK and EWR around LGA, SFB around MCO): its traffic only appears on its runways —
    /// arrivals land and disappear once slowed, departures appear lined up and take off — no gates or taxiing.
    /// </summary>
    public bool RunwayOnly { get; init; }
    /// <summary>The schedule clock to follow (a neighbour follows the main airport's, so the peak test lines up).</summary>
    public Func<double>? ClockFrom { get; set; }
    public TrafficWorld? ClockOwner { get; set; }
    /// <summary>STAR names also published at a neighbouring field (satellites): only used when nothing else fits.</summary>
    public HashSet<string> NeighbourStars { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Finds the airport's busiest three hours in the week from its real schedule (movements per 15 minutes)
    /// and shifts the schedule clock so they start now. When they're over, they are replayed again.
    /// </summary>
    private void PlanPeak(List<ScheduleLeg> legs)
    {
        var me = Apt.Icao;
        var bins = new int[672];
        foreach (var l in legs)
        {
            if (l.Dep == me) bins[(l.DepMin % 10080) / 15]++;
            if (l.Arr == me) bins[(l.ArrMin % 10080) / 15]++;
        }
        var win = (int)(_peakLen / 15);
        int best = 0, bestSum = -1;
        for (var b = 0; b < 672; b++)
        {
            var sum = 0;
            for (var k = 0; k < win; k++) sum += bins[(b + k) % 672];
            if (sum >= bestSum) { bestSum = sum; best = b; }   // equal: the later start, so the window begins where the rush does
        }
        _peakStart = best * 15;
        _peakOffset = _peakStart - WeekMinute;
        _peakSet = true;
        var day = new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" }[(int)(_peakStart / 1440) % 7];
        var t = TimeSpan.FromMinutes(_peakStart % 1440);
        PeakInfo = $"Peak test: replaying {Apt.Icao}'s busiest 3 hours ({day} {t:hh\\:mm} UTC, {bestSum} movements), not the real time";
        Log($"{Apt.Icao}: {PeakInfo}");
    }

    /// <summary>The traffic level thins the real schedule (the same flights each time).</summary>
    private List<ScheduleLeg> _deps = new(), _arrs = new();
    private object? _legsFor; private TrafficLevel _legsLevel;
    private readonly Dictionary<ScheduleLeg, (double at, NetPos? np)> _npCache = new();
    private Dictionary<string, List<ScheduleLeg>>? _depsByReg, _depsByCall; private object? _depsIndexFor;
    /// <summary>This airport's departures of an airframe (by registration) or a flight (by callsign), indexed once.</summary>
    private List<ScheduleLeg> DepsOf(string key, bool byReg)
    {
        if (!ReferenceEquals(_depsIndexFor, _deps))
        {
            _depsIndexFor = _deps;
            _depsByReg = _deps.Where(l => l.Reg.Length > 0).GroupBy(l => l.Reg).ToDictionary(g => g.Key, g => g.ToList());
            _depsByCall = _deps.GroupBy(l => l.Callsign).ToDictionary(g => g.Key, g => g.ToList());
        }
        var d = byReg ? _depsByReg! : _depsByCall!;
        return d.TryGetValue(key, out var v) ? v : new List<ScheduleLeg>();
    }

    /// <summary>Room now before the real split on the first plan — built, held back until the rush tests pass with it.</summary>
    private const bool RoomFirstOnFirstPlan = false;

    private bool Keep(ScheduleLeg l) => KeepAirframe(l.Reg.Length > 0 ? l.Reg : l.Callsign);

    private bool KeepAirframe(string key) => KeepAtLevel(Level, key);

    /// <summary>
    /// Whether an airframe flies at this level: Light about a third, Medium about two thirds, Busy and up every one.
    /// Whole airframes are kept or left out (so an aircraft that lands also leaves again), the same ones every time —
    /// at the airports and, since 15 Nov, between them (user: "should the traffic level also thin the traffic between
    /// airports?" — "Yes").
    /// </summary>
    public static bool KeepAtLevel(TrafficLevel level, string key)
    {
        // The share of the real schedule (user, 15 Nov): Light a quarter, Medium half, Busy three quarters, Real world
        // and Peak all of it.
        var pct = level switch { TrafficLevel.Off => 0, TrafficLevel.Light => 25, TrafficLevel.Medium => 50, TrafficLevel.Busy => 75, _ => 100 };
        uint h = 2166136261;
        foreach (var c in key) h = (h ^ c) * 16777619;
        return h % 100 < pct;
    }

    private static string Key(ScheduleLeg l, char kind) => $"{kind}|{l.Reg}|{l.Flight}|{l.DepMin}";

    private readonly Dictionary<string, (string inUse, (RunwayEnd? rwy, (Procedure p, Transition? t)? star) plan)> _arrPlans = new();
    /// <summary>The runway and arrival route a whole-sky flight is planned for here (the shared arrival plan), kept until the runways
    /// in use change; its take-over uses the same.</summary>
    public (RunwayEnd? rwy, string star) PlannedArrival(NetLeg l)
    {
        var key = $"A|{l.Reg}|{l.Flight}|{l.DepMin}";
        var plan = RoutePlan(key);
        if (plan is null)
        {
            var inUse = string.Join(",", ArrRwys.Select(r => r.Ident));
            if (!_arrPlans.TryGetValue(key, out var kept) || kept.inUse != inUse)
            {
                if (_arrPlans.Count > 3000) _arrPlans.Clear();
                _arrPlans[key] = kept = (inUse, PlanArrival(l.Dep, l.Type, l.Callsign));
            }
            plan = kept.plan;
        }
        return (plan.Value.rwy, plan.Value.star is { } st ? st.p.Name : "");
    }
    private (RunwayEnd? rwy, (Procedure p, Transition? t)? star)? KeptPlan(string key) =>
        _arrPlans.TryGetValue(key, out var k) && k.plan.rwy is { } r && ArrRwys.Contains(r) ? k.plan : null;

    /// <summary>
    /// Traffic from the real schedule: aircraft on the ground now are parked at their airline's gates, departures
    /// push back at their scheduled times, arrivals are placed so they land at theirs, and an arriving airframe
    /// later leaves again on its next scheduled flight.
    /// </summary>
    /// <summary>
    /// Where a new arrival can start: the wanted distance from the runway (nm), moved further out until it's at least
    /// 5 nm from every arrival already flying to the landing runway. -1 if that would be more than 50 nm out.
    /// </summary>
    private readonly Dictionary<string, double> _retryAt = new();

    /// <summary>The injection gap (track nm) at a distance to go: 5 on the approach, 7 on the STAR, 10 before it.</summary>
    private static Func<double, double> InjectGap(double appNm, double starNm)
    {
        var app = double.IsNaN(appNm) || appNm <= 0 ? 20 : appNm;
        var st = double.IsNaN(starNm) || starNm < app ? Math.Max(app, 60) : starNm;
        return x => x <= app + 0.5 ? 5 : x <= st + 0.5 ? 7 : 10;
    }

    private double ArrivalSlot(double wantNm, RunwayEnd? rwy, double maxNm = 50, Func<double, double>? need = null)
    {
        need ??= InjectGap(double.NaN, double.NaN);
        if (ArrRwy is null) SelectRunways(true);
        rwy ??= ArrRwy;
        var taken = Flights.Where(o => !o.Done && o.Kind == "arrival" && !o.OnGround && o.Rwy is not null && rwy is not null && o.Rwy.Runway == rwy.Runway)
            .Select(o => o.Phase == "go-around" ? 12.0 : (o.ThrS - o.S) / Geo2.MPerNm).ToList();
        // The user landing on this runway holds their place too (agreed 27 Dec, KATL: woken with the user on a 14 nm final,
        // SWA483 was placed 1.3 nm ahead of them at their height and DAL471 6 nm ahead).
        if (UserArr is { Rwy: { } urw } ua && rwy is not null && urw.Runway == rwy.Runway && !UserOnGround) taken.Add((ua.ThrS - ua.S) / Geo2.MPerNm);
        taken.Sort();
        var d = wantNm;
        for (var tries = 0; tries < 60; tries++)
        {
            var clash = taken.FirstOrDefault(o => Math.Abs(o - d) < need(Math.Max(o, d)), double.NaN);
            if (double.IsNaN(clash)) return d <= maxNm ? d : -1;
            d = clash + need(clash + 5);
        }
        return -1;
    }

    /// <summary>Inside the user's space (agreed 27 Dec): within 5 nm and 1,500 ft of them, or on their runway's way in
    /// within the gap needed ahead or behind them.</summary>
    internal bool InUserSpace(Flight f)
    {
        if (UserPos is not { } u || UserOnGround || f.OnGround || f.Done) return false;
        if ((f.Pos - u).Length < 5 * Geo2.MPerNm && Math.Abs(f.AltFt - UserAltFt) < 1500) return true;
        if (f.Kind == "arrival" && UserArr is { Rwy: { } urw } ua && f.Rwy?.Runway == urw.Runway)
        {
            var mine = (ua.ThrS - ua.S) / Geo2.MPerNm; var its = (f.ThrS - f.S) / Geo2.MPerNm;
            var need = InjectGap(double.NaN, double.NaN)(Math.Max(mine, its));
            if (Math.Abs(mine - its) < need) return true;
        }
        return false;
    }

    private readonly Dictionary<string, double> _injectWait = new();
    /// <summary>One just placed in the air against the injection rule: taken out again when it's too close to another (who), else null.</summary>
    private string? InjectedTooClose(Flight f)
    {
        if (!UseAirCore || f.OnGround) return null;
        Flights.Remove(f);
        var c = InjectionClash(f.Pos, f.StarPick?.p.Name);
        if (c is null) Flights.Add(f);
        return c;
    }

    /// <summary>A flight just placed inside the user's space is placed again further back, or not at all (logged).</summary>
    private Flight? KeepClearOfUser(Flight? f, ScheduleLeg l, (RunwayEnd? rwy, (Procedure p, Transition? t)? star) plan, double d)
    {
        if (UseAirCore && f is not null)
        {
            // The injection rule here too (user, 31 Dec: "Why isn't our traffic injection rules taking place for this?"): it only held for traffic handed over
            // from the whole sky; what an airport starts with (LAIA started with him 14 nm from KATL, 28 Dec: DAL2364 and SWA483 set down
            // beside him) went by its landing slot alone. Further back instead, up to 60 nm; else not yet, tried again a minute on.
            var clash = InjectedTooClose(f); var at = d; string? first = clash;
            for (var k = 0; k < 6 && clash is not null; k++)
            {
                at = ArrivalSlot(at + 8, plan.rwy);
                if (at < 0 || at > 60) break;
                f = SpawnArrival(at, false, l, plan);
                if (f is null) break;
                clash = InjectedTooClose(f);
            }
            if (first is null) return f;
            if (clash is null && f is not null) { Log($"{l.Callsign}: within {first} — started {at:0} nm out instead (the injection rule)"); return f; }
            _done.Remove(Key(l, 'A')); _injectWait[l.Callsign] = Time + 60;
            if (_airCoreNoted.Add("inj" + l.Callsign)) Log($"{l.Callsign}: within {first} — brought in later (the injection rule)");
            return null;
        }
        if (f is null || !InUserSpace(f)) return f;
        Flights.Remove(f);
        var need = InjectGap(double.NaN, double.NaN);
        var d2 = ArrivalSlot(Math.Max(d, (UserArr is { } ua ? (ua.ThrS - ua.S) / Geo2.MPerNm : d)) + need(d + 5), plan.rwy);
        var g = d2 > 0 ? SpawnArrival(d2, false, l, plan) : null;
        if (g is not null && InUserSpace(g)) { Flights.Remove(g); g = null; }
        Log(g is not null ? $"{l.Callsign}: would have started inside your space — started {d2:0} nm out instead" : $"{l.Callsign}: would have started inside your space and there's no room behind — left out of this arrival bank");
        return g;
    }

    /// <summary>
    /// Back from a pause with the airport still running (agreed 27 Dec): an arrival that ended up inside the user's space,
    /// still more than 4 nm from its runway, is placed again behind them (or left out if there's no room) — not left for
    /// the user to deal with.
    /// </summary>
    public void ClearUserSpace()
    {
        foreach (var f in Flights.Where(f => f.Kind == "arrival" && !f.Test && InUserSpace(f) && (f.ThrS - f.S) > 4 * Geo2.MPerNm).ToList())
        {
            var l = Schedule?.Legs.FirstOrDefault(x => x.Callsign == f.Callsign && x.Arr.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase));
            Flights.Remove(f);
            if (l is null) { Log($"{f.Callsign}: inside your space as you resumed — taken out (no schedule to place it again)"); continue; }
            var plan = PlanArrival(l.Dep, l.Type, l.Callsign);
            var mine = UserArr is { } ua ? (ua.ThrS - ua.S) / Geo2.MPerNm : 10;
            var d = ArrivalSlot(mine + InjectGap(double.NaN, double.NaN)(mine + 5), plan.rwy);
            var g = d > 0 ? SpawnArrival(d, false, l, plan) : null;
            if (g is not null && InUserSpace(g)) { Flights.Remove(g); g = null; }
            Log(g is not null ? $"{f.Callsign}: inside your space as you resumed — placed again {d:0} nm out, behind you" : $"{f.Callsign}: inside your space as you resumed — no room behind you; left out of this arrival bank");
        }
    }

    /// <summary>
    /// A neighbouring field's schedule, runway only: departures appear lined up about 12 minutes after their gate time
    /// (when the real one would be taking off) and climb out into the whole sky; arrivals are taken over from the whole
    /// sky within 60 nm and land, disappearing once slowed on the runway.
    /// </summary>
    private int _seenReplays;
    private double _capLogged = -1e9;
    /// <summary>How many times the Peak test has started over (neighbouring fields replay with it).</summary>
    public int PeakReplays { get; private set; }

    // Take-overs from the whole sky are spread over several updates (user, 10 Dec, KEWR: a neighbouring field set up
    // took over all its inbound flights in one update — 2 s each for PHL, LGA and JFK, the traffic froze). Each update
    // takes over flights for at most 40 ms, closest first; the rest follow on the next updates in the same order.
    /// <summary>Set by the engine for live traffic (40 ms); unlimited in the offline checks, so they stay repeatable.</summary>
    public double TakeOverBudgetMs = double.PositiveInfinity;
    private readonly System.Diagnostics.Stopwatch _takeOverSw = new();
    private int _takeOverDeferred;
    private double _takeOverLogged = -1e9;
    private bool TakeOverBudgetOut()
    {
        if (_takeOverSw.Elapsed.TotalMilliseconds < TakeOverBudgetMs) return false;
        _takeOverDeferred++;
        if (Time - _takeOverLogged > 120) { _takeOverLogged = Time; Log($"{Apt.Icao}: take-overs spread over several updates (40 ms each) — {_takeOverDeferred} waited a moment"); _takeOverDeferred = 0; }
        return true;
    }

    private void RunNeighbour()
    {
        _takeOverSw.Restart();
        var legs = Schedule!.Legs;
        var me = Apt.Icao;
        // When the main airport's Peak test replays its busiest hours, so does this field (22 Nov: JFK and Newark kept
        // the list of flights they had flown, so every replay skipped them — Newark's landings went 20 an hour, 6, 4, 0).
        if (ClockOwner is { } co && co.PeakReplays != _seenReplays) { _seenReplays = co.PeakReplays; _done.Clear(); }
        var active = Flights.Count(f => !f.Done);
        // No count of aircraft limits a level (user rule: a level is a share of the field's schedule); only the runaway
        // guard (JFK at Peak had been capped at 16 at once, arrivals and departures together — taken over up to 50
        // minutes out, its inbound traffic alone filled that).
        var (_, cap, _, _) = Budget;
        active += ReleaseQueue(cap - active);
        foreach (var l in legs)
        {
            if (active >= cap)
            {
                if (Time - _capLogged > 600) { _capLogged = Time; Log($"{me}: {active} aircraft at once — the runaway guard; later flights wait"); }
                break;
            }
            if (l.Dep == me && Keep(l))
            {
                var u = Until(l.DepMin);
                if (u > -12 || u < -16 || _done.Contains(Key(l, 'D'))) continue;
                if (CallsignBusy(l.Callsign) || FlownHere(l.Callsign, 'D') || IsUsersFlight(l.Callsign, l.Dep, l.Arr) || _depQueue.Any(q => q.f.Callsign == l.Callsign)) continue;
                if (l.Reg.Length > 0 && Flights.Any(f => !f.Done && f.Reg == l.Reg)) continue;
                if (QueueDeparture(l)) _done.Add(Key(l, 'D'));
            }
            else if (l.Arr == me && Keep(l))
            {
                var u = Until(l.ArrMin);
                if (u > 50 || u < 1 || _done.Contains(Key(l, 'A'))) continue;
                if (CallsignBusy(l.Callsign) || FlownHere(l.Callsign, 'A') || IsUsersFlight(l.Callsign, l.Dep, l.Arr)) continue;
                if (l.Reg.Length > 0 && Flights.Any(f => !f.Done && f.Reg == l.Reg)) continue;
                var np = NetworkPosition(l);
                if (np is null) continue;
                var dist = Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, np.Lat, np.Lon);
                // Taken over as far out as the main airport's arrivals (user, 13 Nov, DAL3043 to MLB: taken over only
                // 60 nm from MLB — by then 45 nm north of MCO, still a whole-sky dot: not drawn, not on its STAR, no
                // restrictions). From the hand-over it flies its STAR, restrictions and approach like any arrival.
                if (dist > HandoverNm) continue;
                // Still climbing out of its own field: later, as at the main airport (16 Nov, MDW: SWA1696 taken over
                // 119 nm out at 30 ft, just off the ground, and flown there at 30 ft until it went around 12 nm out).
                // Far out (150 nm+), until it's at its cruise level (20 Nov, KATL: SWA3224 taken over 342 nm out at 9,840 ft
                // still climbing, flew the rest level at 9,840 and crossed STRDR "at or above 24,000" 14,000 ft low).
                // Beyond 100 nm not while it's still climbing at all (21 Nov, KORD: AMZ3838 taken over exactly 150 nm out at
                // 29,420 ft climbing — the "beyond 150" rule never applied to short flights, picked up right at 150).
                if (dist > 25 && np.Phase == "climbing" && (dist > 100 || np.AltFt < Math.Min(10000, np.CruiseFt) - 200)) continue;
                if (dist > 12 && TakeOverBudgetOut()) break;
                _done.Add(Key(l, 'A'));
                if (dist > 12 && SpawnFromNetwork(l, np) is not null) { active++; Movements++; }
                else if (_takePending) { _done.Remove(Key(l, 'A')); break; }   // its next try on the next update
            }
        }
    }

    // ------------------------------------------------------------------ neighbouring fields: the hidden departure queue

    /// <summary>
    /// A neighbouring field's departures wait in a queue on the server, unseen (user, 9 Dec: "create a hidden queue and
    /// just have them spawn on the runway and take off on a realistic cadence, and fly the proper SID and enroute on the
    /// way to their destination"): the runway and SID chosen once as it joins; it appears lined up only when it can go
    /// (runway clear, the next arrival far enough out, nothing on a crossing runway in the way, wake spacing done) and
    /// at the rhythm real departures off that runway keep at that hour (the ADS-B), never closer than the rules allow.
    /// </summary>
    private readonly List<(Flight f, double since)> _depQueue = new();
    private readonly Dictionary<int, double> _lastRelease = new();

    private bool QueueDeparture(ScheduleLeg l)
    {
        if (DepRwy is null) SelectRunways(true);
        if (DepRwy is null) return false;
        var f = new Flight
        {
            Id = NewId(), Callsign = l.Callsign, Airline = l.Operator, Type = l.Type, Other = l.Arr, Kind = "departure", P = Perf.For(l.Type),
            Reg = l.Reg, Title = l.Title, Brand = l.Airline,
        };
        f.Rwy = DepartureRunwayFor(f);
        if (f.Rwy is null) return false;
        _depQueue.Add((f, Time));
        Log($"{f.Callsign}: in the departure queue for {f.Rwy.Ident} (unseen until it can go; real departures there go about every {RealCadenceSec(f.Rwy):0} s at this hour)");
        return true;
    }

    /// <summary>A neighbouring field's departure may roll: no arrival to its runway within 2 nm of the threshold (one in the
    /// flare or rolling out doesn't count — it's removed as it slows), wake spacing done, its way clear in the air.</summary>
    private bool NeighbourMayRoll(Flight f)
    {
        var r = f.Rwy!;
        var close = Flights.Any(o => o != f && !o.Done && o.Kind == "arrival" && !o.OnGround && o.Rwy?.Runway == r.Runway && o.Phase != "go-around"
            && o.ThrS - o.S is var d && d > 300 && d < 2 * Geo2.MPerNm);
        return !close && WakeRemaining(f) <= 0 && GoAroundAhead(f) is null && DepartureConflict(f) is null && CrossingRunwayClearForTakeoff(f, 10);
    }

    /// <summary>Lets queued departures go (lined up, rolling within seconds) when each can; returns how many went.</summary>
    private int ReleaseQueue(int room)
    {
        var n = 0;
        foreach (var (f, since) in _depQueue.OrderBy(q => q.since).ToList())
        {
            if (n >= room) break;
            var rwy = f.Rwy!;
            // The runway in use changed while it waited: the runway (and SID) chosen again, once.
            if (!DepRwys.Any(e => e.Runway == rwy.Runway && e.Ident == rwy.Ident) && DepRwys.Count > 0)
            {
                f.SidPick = null;
                f.Rwy = DepartureRunwayFor(f);
                if (f.Rwy is null) { _depQueue.RemoveAll(q => q.f == f); continue; }
                rwy = f.Rwy;
            }
            if (Time - since > 1800) { _depQueue.RemoveAll(q => q.f == f); Log($"{f.Callsign}: left the departure queue for {rwy.Ident} after 30 minutes (never a gap)"); continue; }
            // One at a time per runway, in order.
            if (_depQueue.Where(q => q.f.Rwy?.Runway == rwy.Runway).MinBy(q => q.since).f != f) continue;
            if (_lastRelease.TryGetValue(rwy.Runway, out var lr) && Time - lr < RealCadenceSec(rwy)) continue;
            if (OppositeArrival(rwy) is not null || UserOnRunway(rwy.Runway)) continue;
            f.Pos = rwy.Threshold + rwy.Dir * 60;
            f.Heading = rwy.Heading;
            f.AltFt = rwy.ElevationFt;
            f.OnGround = true;
            f.SetPhase("lined up", Time);
            // It must be able to go within the few seconds after it appears: by what can be seen in the air only — the
            // next arrival 2 nm out or more, wake, its way clear (user, 16 Dec: runway occupancy at a neighbouring field
            // doesn't matter; KSAN had 402 "runway not clear" go-arounds behind departures released into a landing flare).
            if (!NeighbourMayRoll(f)) continue;
            f.Timer = 3 + Rng.NextDouble() * 3;
            f.Lights = Nav | Beacon | Logo | Strobes | Landing | Taxi;
            Flights.Add(f);
            _depQueue.RemoveAll(q => q.f == f);
            _lastRelease[rwy.Runway] = Time;
            Movements++; n++;
            if (Time - since > 60) Log($"{f.Callsign}: out of the departure queue after {(Time - since) / 60:0.0} min — lined up on {rwy.Ident}");
        }
        return n;
    }

    /// <summary>
    /// How often real departures go off a runway at this hour (UTC, ±1 hour, as the real departures are timed), from the real
    /// departures learned: the 25th percentile of the gaps between one and the next under 10 minutes (how close they're
    /// sent when there's traffic). 90 s with too little data (under 10 gaps).
    /// </summary>
    internal double RealCadenceSec(RunwayEnd rwy)
    {
        if (Learned is not { } lp) return 90;
        var hour = (int)Math.Floor(((SchedNow % 1440) + 1440) % 1440 / 60.0);
        var key = (rwy.Ident, hour);
        lock (_cadence)
        {
            if (!ReferenceEquals(_cadenceFor, lp)) { _cadence.Clear(); _cadenceFor = lp; }
            if (_cadence.TryGetValue(key, out var hit)) return hit;
        }
        var deps = lp.Samples.Where(x => x.Kind == "departure" && x.Runway == rwy.Ident && x.T > 0).Select(x => x.T).OrderBy(t => t).ToList();
        var gaps = new List<double>();
        for (var i = 1; i < deps.Count; i++)
        {
            var g = deps[i] - deps[i - 1];
            var h = (int)Math.Floor(deps[i] % 86400 / 3600.0);
            if (g > 0 && g < 600 && Math.Abs(((h - hour) % 24 + 36) % 24 - 12) <= 1) gaps.Add(g);
        }
        var res = 90.0;
        if (gaps.Count >= 10) { gaps.Sort(); res = Math.Clamp(gaps[gaps.Count / 4], 45, 600); }
        lock (_cadence) _cadence[key] = res;
        return res;
    }
    private readonly Dictionary<(string, int), double> _cadence = new();
    private object? _cadenceFor;

    /// <summary>A neighbour's departure, lined up on the runway for its SID's side (runway-only fields).</summary>
    internal Flight? SpawnLinedUp(ScheduleLeg l)
    {
        if (DepRwy is null) SelectRunways(true);
        if (DepRwy is null) return null;
        var f = new Flight
        {
            Id = NewId(), Callsign = l.Callsign, Airline = l.Operator, Type = l.Type, Other = l.Arr, Kind = "departure", P = Perf.For(l.Type),
            Reg = l.Reg, Title = l.Title, Brand = l.Airline,
        };
        f.Rwy = DepartureRunwayFor(f);
        var rwy = f.Rwy;
        if (rwy is null) return null;
        // Only one at a time on the runway; the next one appears when it's free.
        if (Flights.Any(o => !o.Done && o.Rwy?.Runway == rwy.Runway && o.OnGround) || ArrivalEta(rwy.Runway) < 60) return null;
        // The same gates as any line-up: nothing landing the other way, nothing going around over it, no user on it.
        if (OppositeArrival(rwy) is not null || UserOnRunway(rwy.Runway)) return null;
        f.Pos = rwy.Threshold + rwy.Dir * 60;
        f.Heading = rwy.Heading;
        f.AltFt = rwy.ElevationFt;
        f.OnGround = true;
        f.Timer = 10;
        f.SetPhase("lined up", Time);
        f.Lights = Nav | Beacon | Logo | Strobes | Landing | Taxi;
        Flights.Add(f);
        return f;
    }

    private void RunSchedule()
    {
        var (maxObjects, maxActive, _, _) = Budget;
        var legs = Schedule!.Legs;
        var me = Apt.Icao;
        if (Level == TrafficLevel.Peak)
        {
            if (!_peakSet) { PlanPeak(legs); PeakReplays++; _schedStarted = false; foreach (var f in Flights.Where(f => f.Kind == "parked" && f.Phase == "parked" && f.Reg.Length > 0)) f.Done = true; }
            else if (((SchedNow - _peakStart) % 10080 + 10080) % 10080 >= _peakLen)
            {
                // The busiest hours are over: replay them (each flight may run again, but never one that's still around).
                _peakOffset -= _peakLen;
                _done.Clear();
                PeakReplays++;
                Log($"{me}: peak test: replaying the busiest hours again");
            }
        }
        if (_levelChanged)
        {
            // A new level while traffic runs (user, 15 Nov: "when I click Medium or Real world nothing seems to happen"
            // — the level only changed which new flights started, so Busy → Medium or Busy → Real world showed nothing
            // for many minutes). Fewer: the aircraft the new level leaves out go now — parked ones and arrivals still far
            // out; anything taxiing, departing or near the airport carries on. More: the gates and the arrivals on their
            // way in are filled again for the new level, as at the start.
            _levelChanged = false;
            if (_schedStarted)
            {
                var gone = 0;
                foreach (var f in Flights)
                {
                    if (f.Done || f.Test || f.Reg.Length == 0 && f.Callsign.Length == 0) continue;
                    if (KeepAirframe(f.Reg.Length > 0 ? f.Reg : f.Callsign)) continue;
                    if ((f.Kind == "parked" && f.Phase == "parked") || (f.Kind == "arrival" && Far(f))) { f.Done = true; gone++; }
                }
                _schedStarted = false;
                Log($"{me}: traffic level now {Level}: {gone} aircraft the new level leaves out removed; the gates and arrivals refilled for it");
            }
        }
        // This airport's flights picked out of the schedule once per schedule and level, not four times a second (user,
        // 15 Dec, NAS Peak at KLAX: "schedule" took 97 ms of the slow updates — the whole week re-read every update).
        if (!ReferenceEquals(_legsFor, legs) || _legsLevel != Level)
        {
            _legsFor = legs; _legsLevel = Level;
            _deps = legs.Where(l => l.Dep == me && Keep(l)).ToList();
            _arrs = legs.Where(l => l.Arr == me && Keep(l)).ToList();
        }
        var deps = _deps; var arrs = _arrs;
        if (!_schedStarted)
        {
            _schedStarted = true;
            _filled = true;
            // Made-up aircraft from before the schedule arrived make way for the real ones.
            foreach (var f in Flights.Where(f => f.Kind == "parked" && f.Phase == "parked" && f.Reg.Length == 0)) f.Done = true;
            // Aircraft at the gates now: only those pushing back in the next 20 minutes (user, 23 Nov: "Scheduled traffic
            // should only spawn at a gate 20 mins before push back and 10 minutes after arriving at a gate. No other gate
            // fillers"). An airframe that lands first and then leaves isn't put at a gate: it comes in on its flight.
            var parked = Flights.Count(f => f.Kind == "parked");
            var upcoming = new List<ScheduleLeg>();
            foreach (var g in deps.Where(l => Until(l.DepMin) is > 3 and <= GateBeforeMin).GroupBy(l => l.Reg.Length > 0 ? l.Reg : l.Callsign))
            {
                var next = g.OrderBy(l => Until(l.DepMin)).First();
                var untilDep = Until(next.DepMin);
                if (next.Reg.Length > 0 && arrs.Any(a => a.Reg == g.Key && Until(a.ArrMin) is >= -2 && Until(a.ArrMin) < untilDep)) continue;
                upcoming.Add(next);
            }
            upcoming = upcoming.OrderBy(l => Until(l.DepMin)).ToList();
            // Departures whose time passed more than 3 minutes ago have gone: not all started at once now (KORD, 15 Nov:
            // a dozen boarding together the moment the level was picked, and a 15-minute queue from the start).
            foreach (var l in deps.Where(l => Until(l.DepMin) < -3)) _done.Add(Key(l, 'D'));
            var room = Math.Max(0, maxObjects - maxActive - parked);
            var placed = 0;
            foreach (var l in upcoming)
            {
                if (placed >= room) break;
                if (Flights.Any(f => f.Reg == l.Reg && f.Reg.Length > 0)) continue;
                if (CallsignBusy(l.Callsign)) continue;
                var perf = Perf.For(l.Type);
                var gate = FindGate(perf, l.Operator, l.Airline, l.Callsign);
                if (gate is null) continue;
                try { SpawnParked(gate, l); placed++; } catch (Exception ex) { Log($"Couldn't park {l.Callsign}: {ex.Message}"); }
            }
            // Arrivals already on their way in.
            foreach (var l in arrs.Where(l => Until(l.ArrMin) is >= 1 and <= 13).OrderBy(l => Until(l.ArrMin)))
            {
                if (CallsignBusy(l.Callsign)) continue;
                if (l.Reg.Length > 0 && Flights.Any(f => !f.Done && f.Reg == l.Reg)) continue;
                // Spread out along the approach, clear of every arrival already flying, rather than on top of one.
                var plan = PlanArrival(l.Dep, l.Type, l.Callsign);
                var d = ArrivalSlot(Math.Clamp(Until(l.ArrMin) * 3.2, 7, 40), plan.rwy);
                if (d < 0) break;
                _done.Add(Key(l, 'A'));
                KeepClearOfUser(SpawnArrival(d, false, l, plan), l, plan, d);
            }
            Log($"{me}: following the real {Schedule.Source} schedule ({deps.Count} departures and {arrs.Count} arrivals a week at {Level}; {(maxObjects >= 400 ? "no cap" : $"up to {maxObjects} aircraft, {maxActive} moving, airport size x{SizeFactor:0.0}")}); {placed} aircraft at the gates pushing back in the next {GateBeforeMin} minutes");
        }
        // Arrivals still far out (handed over from the whole sky) don't count against the traffic level: only what's
        // near the airport does (and only that is ever drawn in the sim).
        // Moving aircraft: not those still boarding at the gate (held for their slot, or before push-back) — they're
        // parked, and counting them let a queue of held departures stop every new flight (KORD, 15 Nov: 29 flights
        // "skipped (traffic limit)" in 20 minutes).
        var active = Flights.Count(f => f.Kind != "parked" && !f.Test && !Far(f) && !(f.Kind == "departure" && f.Phase == "boarding"));
        var objects = Flights.Count(f => !Far(f));
        // At the gate only 20 minutes before push-back and 10 minutes after arriving (user, 23 Nov): a departure's aircraft
        // appears at its gate 20 minutes before its time; an aircraft that has landed here stays 10 minutes at its gate,
        // longer only when its next flight pushes back within 20 minutes (a quick turn), then it's taken away.
        // The airframes here now, once per update (was a search of every aircraft for each scheduled flight) — after the
        // first fill above, so what it placed counts.
        var regsHere = new HashSet<string>(Flights.Where(f => !f.Done && f.Reg.Length > 0).Select(f => f.Reg));
        var parkedCalls = new HashSet<string>(Flights.Where(f => !f.Done && f.Kind == "parked").Select(f => f.Callsign));
        foreach (var l in deps)
        {
            var u = Until(l.DepMin);
            if (u <= 3 || u > GateBeforeMin) continue;
            if (_done.Contains(Key(l, 'D')) || CallsignBusy(l.Callsign) || FlownHere(l.Callsign, 'D') || IsUsersFlight(l.Callsign, l.Dep, l.Arr)) continue;
            if (l.Reg.Length > 0 && regsHere.Contains(l.Reg)) continue;   // still flying in, or already there
            if (l.Reg.Length == 0 && parkedCalls.Contains(l.Callsign)) continue;
            var gate = FindGate(Perf.For(l.Type), l.Operator, l.Airline, l.Callsign);
            if (gate is null) continue;
            try { var pf = SpawnParked(gate, l); pf.Callsign = l.Callsign; if (pf.Reg.Length > 0) regsHere.Add(pf.Reg); parkedCalls.Add(pf.Callsign); } catch (Exception ex) { Log($"Couldn't park {l.Callsign}: {ex.Message}"); }
        }
        foreach (var f in Flights)
        {
            if (f.Done || f.Test || f.Kind != "parked" || f.Phase != "parked" || f == UserArr) continue;
            if (!double.IsNaN(f.ArrivedAt) && Time - f.ArrivedAt < GateAfterMin * 60) continue;
            // Parked for the night (landed after 23:00 local, user 24 Nov: "after 11PM local time of the airport change
            // arriving aircraft to not despawn"): it stays for its next flight; with none in the next 12 hours, until 06:00.
            var within = f.Overnight ? 720 : GateBeforeMin;
            var next = (f.Reg.Length > 0 ? DepsOf(f.Reg, true) : DepsOf(f.Callsign, false)).Any(l => !_done.Contains(Key(l, 'D')) && Until(l.DepMin) is var ud && ud > -15 && ud <= within);
            if (next || (f.Overnight && NightNow)) continue;
            f.Done = true; _gateGone++;
        }
        if (Time - _gateLogAt >= 900 && (_gateGone > 0 || _gateLogAt < 0))
        {
            Log($"{me}: gates — {Flights.Count(f => !f.Done && f.Kind == "parked")} aircraft at the gates (only from {GateBeforeMin} min before push-back, and {GateAfterMin} min after arriving); {_gateGone} taken away after arriving in the last 15 minutes");
            _gateGone = 0; _gateLogAt = Time;
        }
        // Departures: board a few minutes before, push back on time.
        foreach (var l in deps)
        {
            var u = Until(l.DepMin);
            if (u > 8 || u < -15) continue;   // boarding from 8 minutes before (it may push up to 5 early)
            if (_done.Contains(Key(l, 'D'))) continue;
            if (CallsignBusy(l.Callsign) || FlownHere(l.Callsign, 'D') || IsUsersFlight(l.Callsign, l.Dep, l.Arr)) continue;   // the same flight number still flying: this one waits
            _done.Add(Key(l, 'D'));
            if (active >= maxActive && !UnderShare("departure", maxActive)) { Log($"{l.Callsign}: skipped (traffic limit)"); continue; }
            var f = Flights.FirstOrDefault(x => !x.Done && (l.Reg.Length > 0 ? x.Reg == l.Reg : x.Callsign == l.Callsign && double.IsNaN(x.ArrivedAt))
                && x.Kind == "parked" && x.Phase == "parked" && x.Spot is not null);
            if (f is null)
            {
                var gate = FindGate(Perf.For(l.Type), l.Operator, l.Airline, l.Callsign);
                if (gate is null) continue;
                f = SpawnParked(gate, l);
            }
            if (StartDeparture(f, Math.Max(20, u * 60), l) is not null) { active++; Movements++; }
        }
        // Arrivals: handed over from the whole sky about 200 nm out, where the schedule has them flying; if their
        // origin can't be placed, they appear about 40 track miles out so they land on time.
        // Closest to the airport first (user, 19 Nov: "traffic should be injected on the ground, then on approach, then on
        // the STAR, then at cruise, in the order of closest to the airport and work its way out" — two were injected into
        // the middle of an earlier wave): when many appear at once (an airport prepared, a level or Peak change), each is
        // placed behind the ones already there, never in front of them.
        var npAt = new Dictionary<ScheduleLeg, NetPos?>();
        _takeOverSw.Restart();
        double UntilArr(ScheduleLeg l) => Until(l.ArrMin) + (MeterOf?.Invoke(l) ?? 0);   // later by its metering
        // Where each is on its way, worked out every 5 s, not every update (it moves less than half a mile in that).
        if (_npCache.Count > 3000) _npCache.Clear();
        var arrOrder = arrs.Where(l => UntilArr(l) is var u0 && u0 <= 100 && u0 >= 1)
            .Select(l =>
            {
                NetPos? np0;
                if (SpreadWork && _npCache.TryGetValue(l, out var c) && Time - c.at < 5) np0 = c.np;
                else { np0 = NetworkPosition(l); _npCache[l] = (Time, np0); }
                npAt[l] = np0;
                return (l, d: np0 is null ? double.MaxValue : Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, np0.Lat, np0.Lon));
            })
            .OrderBy(x => x.d).Select(x => x.l).ToList();
        NetPos? NetPosOf(ScheduleLeg l) => npAt.TryGetValue(l, out var v) ? v : NetworkPosition(l);
        foreach (var l in arrOrder)
        {
            var u = UntilArr(l);
            if (u > 75 || u < 1) continue;
            if (l.Reg.Length > 0 && Flights.Any(f => !f.Done && f.Reg == l.Reg)) continue;   // that airframe is still around
            if (_done.Contains(Key(l, 'A'))) continue;
            if (CallsignBusy(l.Callsign) || FlownHere(l.Callsign, 'A') || IsUsersFlight(l.Callsign, l.Dep, l.Arr)) continue;
            if (u > 13 || NetPosOf(l) is not null)
            {
                var np = NetPosOf(l);
                if (np is null) continue;                                   // not airborne yet, or can't be placed: later
                var dist = Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, np.Lat, np.Lon);
                if (dist > HandoverNm) continue;                             // still in the whole sky
                // A short flight from a field inside the hand-over ring is still climbing out there: wait until it
                // has reached 10,000 ft (or its cruise level, if lower) — ATC here doesn't own its take-off.
                // Far out (150 nm+), until it's at its cruise level (20 Nov, KATL: SWA3224 taken over 342 nm out at 9,840 ft
                // still climbing, flew the rest level at 9,840 and crossed STRDR "at or above 24,000" 14,000 ft low).
                // Beyond 100 nm not while it's still climbing at all (21 Nov, KORD: AMZ3838 taken over exactly 150 nm out at
                // 29,420 ft climbing — the "beyond 150" rule never applied to short flights, picked up right at 150).
                if (dist > 25 && np.Phase == "climbing" && (dist > 100 || np.AltFt < Math.Min(10000, np.CruiseFt) - 200)) continue;
                if (dist > 25)
                {
                    if (_retryAt.TryGetValue(Key(l, 'A'), out var ra) && Time < ra) continue;
                    if (TakeOverBudgetOut()) break;
                    var tk = Key(l, 'A');
                    var ts0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    var took = SpawnFromNetwork(l, np);
                    if (took is not null && InjectedTooClose(took) is { } tc) { took = null; _takeWhy = $"within {tc} where there'd be room for it — brought in later (the injection rule)"; }
                    var tms = System.Diagnostics.Stopwatch.GetElapsedTime(ts0).TotalMilliseconds;
                    if (tms > 300) Log($"Slow take-over: {l.Callsign} took {tms:0} ms ({(took is not null ? "taken over" : _takePending ? "one try of placing it, the next on the next update" : "didn't fit: " + _takeWhy)})");
                    if (took is not null) { _done.Add(tk); Movements++; _takeFails.Remove(tk); }
                    else if (_takePending) { _retryAt[tk] = Time; break; }   // one build per update: its next try on the next update
                    else
                    {
                        // No slot yet: try again — sooner at first, then less often (user, 15 Dec, KEWR on the NAS: one
                        // arrival that never fitted was tried every 20 s, and each try — its whole way in built up to nine
                        // times — froze the airport for ~1.2 s, three times a minute). Each failure is logged once with why.
                        var nFail = _takeFails.GetValueOrDefault(tk) + 1;
                        _takeFails[tk] = nFail;
                        var wait = !SpreadWork ? 20 : nFail switch { 1 => 20, 2 => 60, _ => 180 };
                        _retryAt[tk] = Time + wait;
                        if (nFail <= 3 || _takeWhy != _takeWhyLast.GetValueOrDefault(tk))
                            Log($"{l.Callsign}: not taken over yet, {dist:0} nm out ({_takeWhy}) — try {nFail}, again in {wait:0} s");
                        _takeWhyLast[tk] = _takeWhy;
                    }
                    continue;
                }
            }
            if (u > 13 || _injectWait.TryGetValue(l.Callsign, out var iw) && Time < iw) continue;
            if ((active >= maxActive && !UnderShare("arrival", maxActive)) || objects >= maxObjects) { _done.Add(Key(l, 'A')); Log($"{l.Callsign}: skipped (traffic limit)"); continue; }
            // Start clear of every arrival already flying (a little later than scheduled if needed); if there's no
            // room yet, try again on the next step.
            var plan = PlanArrival(l.Dep, l.Type, l.Callsign);
            var d = ArrivalSlot(Math.Clamp(u * 3.2, 7, 40), plan.rwy);
            if (d < 0) continue;
            _done.Add(Key(l, 'A'));
            if (KeepClearOfUser(SpawnArrival(d, false, l, plan), l, plan, d) is not null) { active++; Movements++; }
        }
        // Too many parked aircraft: remove the ones with no flight soon.
        if (Flights.Count > maxObjects)
        {
            var soon = new HashSet<string>(deps.Where(l => Until(l.DepMin) is > 0 and < 120).Select(l => l.Reg));
            var victim = Flights.Where(f => f.Kind == "parked" && f.Phase == "parked" && !soon.Contains(f.Reg))
                .OrderByDescending(f => UserPos is { } u2 ? (f.Pos - u2).Length : 0).FirstOrDefault();
            if (victim is not null) victim.Done = true;
        }
    }

    /// <summary>
    /// Departures and arrivals share the moving-aircraft limit: either kind still under half of it may start even when
    /// the limit is reached (KATL at Medium, 15 Nov: arrivals filled the 14 moving slots, so in 50 minutes 27 aircraft
    /// landed and 6 took off, 26 departures "skipped (traffic limit)").
    /// </summary>
    private bool UnderShare(string kind, int maxActive) =>
        Flights.Count(f => f.Kind == kind && !f.Test && !f.Done && !Far(f) && !(kind == "departure" && f.Phase == "boarding")) < (maxActive + 1) / 2;

    private IEnumerable<AirportModel.ParkingSpot> UsableSpots()
    {
        var gates = Apt.Spots.Where(s => s.IsGate).ToList();
        return gates.Count >= 3 ? gates : Apt.Spots.Where(s => s.RadiusM >= 14 && s.Type is not (1 or 2 or 11 or 12 or 13));
    }

    private bool SpotFree(AirportModel.ParkingSpot s) =>
        // The user's arrival gate is kept for them (user, 14 Dec: "LAIA can protect the user's arriving gate and not park
        // planes there"), and the stands overlapping it.
        !(ProtectedSpot is { } ps && (ps == s || s.Overlaps.Contains(ps) || ps.Overlaps.Contains(s))) &&
        !(OtherPilotGates.Count > 0 && (OtherPilotGates.Contains(s.Label) || s.Overlaps.Any(o => OtherPilotGates.Contains(o.Label)))) &&
        !Flights.Any(f => !f.Done && f.Spot is not null && (f.Spot == s || s.Overlaps.Contains(f.Spot))) &&
        // Not next to an aircraft bigger than its own stand (a freighter on a ramp stand): its wings cover the neighbours.
        !Flights.Any(f => !f.Done && f.Spot is { } o && o != s && o.RadiusM > 0 && f.P.SpanM / 2 > o.RadiusM + 2 && (o.P - s.P).Length < f.P.SpanM / 2 + Math.Max(s.RadiusM, 10)) &&
        !(UserPos is { } u && (u - s.P).Length < s.RadiusM + 25);

    /// <summary>All-cargo airlines (by ICAO code): they park on cargo ramps, not at passenger gates.</summary>
    private static readonly HashSet<string> CargoAirlines = new(StringComparer.OrdinalIgnoreCase)
    {
        "FDX", "UPS", "GTI", "ABX", "ATN", "CKS", "KYE", "PAC", "CLX", "GEC", "BOX", "AJT", "MPH", "NCA", "LCO", "LTC", "CKK", "SQC",
        "ICV", "CAO", "ABW", "QTR-C", "WGN", "SRR", "CWC", "MXY", "FTA", "AMF", "BCS", "DHK", "DHL", "DAE", "UCA", "SWQ", "TPA", "KFS", "RLB",
        "CJT", "KFA", "SOO", "NCR",
    };
    public static bool IsCargo(string? airline) => airline is { Length: > 0 } a && CargoAirlines.Contains(a);

    /// <summary>
    /// Freighters are left out of the traffic for now (user, 14 Nov: "for now yes, we'll add them at a later date"):
    /// passenger jets only, like the real tracks LAIA learns from. The cargo-ramp parking logic stays for when they return.
    /// </summary>
    public static bool PassengerOnly { get; set; } = true;
    public static bool LeaveOut(string? airline, string? op) => PassengerOnly && (IsCargo(airline) || IsCargo(op));

    private AirportModel.ParkingSpot? FindGate(Perf p, string airline, string? alsoAirline = null, string? callsign = null)
    {
        bool Fits(AirportModel.ParkingSpot s) => SpotFree(s) && s.Size >= p.GateSize && (s.RadiusM <= 0 || s.RadiusM >= p.SpanM / 2 * 0.85);
        // Freighters: the scenery's cargo ramps first, then other ramp stands no airline uses (not GA tie-downs),
        // then a passenger gate only if nothing else fits (the user saw a UPS 757 taxi to a passenger gate at MCO).
        if (IsCargo(airline) || IsCargo(alsoAirline))
        {
            // Ramp stands are drawn small in most sceneries (MCO's cargo ramps 15–17 m, medium ramps 12–18 m, too small
            // on paper for a 757): a freighter may use any cargo, large or medium ramp stand no airline uses, as long
            // as no aircraft is parked within its half-span (user: "allow them to park at medium ramps for cargo").
            bool Clear(AirportModel.ParkingSpot s) => SpotFree(s) && s.Airlines.Count == 0 &&
                !Flights.Any(o => !o.Done && o.Spot is { } os && os != s && (os.P - s.P).Length < p.SpanM / 2 + Math.Max(os.RadiusM, o.P.SpanM / 2) - 4);
            foreach (var types in new[] { new[] { 5, 6 }, new[] { 4, 14 }, new[] { 3 } })
            {
                var cargo = Apt.Spots.Where(s => types.Contains(s.Type) && Clear(s)).ToList();
                if (cargo.Count > 0) return cargo[Rng.Next(cargo.Count)];
            }
        }
        var free = UsableSpots().Where(Fits).ToList();
        if (free.Count == 0) return null;
        var plan = Plan;
        // Today's real gate of this very flight.
        if (plan is not null && callsign is not null && plan.ByFlight.TryGetValue(callsign, out var exact))
        {
            var hit = exact.FirstOrDefault(free.Contains);
            if (hit is not null) return hit;
        }
        // Where this very flight usually parks, from ADS-B.
        if (callsign is not null && AdsbGates is { } ag && ag.ByCallsign.TryGetValue(callsign, out var usual))
            foreach (var (st, _) in usual.OrderByDescending(kv => kv.Value))
                if (free.Contains(st)) return st;
        // The brand's own stands first (a Delta Connection flight at Delta's gates), then the operator's,
        // then stands next to the airline's real gates, then stands nobody uses; other airlines' stands last.
        var pools = new List<List<AirportModel.ParkingSpot>>();
        if (alsoAirline is not null && alsoAirline != airline) pools.Add(free.Where(s => AirlinesAt(s).Contains(alsoAirline)).ToList());
        pools.Add(free.Where(s => AirlinesAt(s).Contains(airline)).ToList());
        if (plan is not null || AdsbGates is not null)
        {
            var mine = new List<AirportModel.ParkingSpot>();
            foreach (var a in new[] { alsoAirline, airline })
            {
                if (a is not null && plan is not null && plan.ByAirline.TryGetValue(a, out var l)) mine.AddRange(l);
                if (a is not null && AdsbGates is { } ag2 && ag2.ByAirline.TryGetValue(a, out var l2)) mine.AddRange(l2.Keys);
            }
            if (mine.Count > 0)
                pools.Add(free.Where(s => AirlinesAt(s).Count == 0 && mine.Any(m => (m.P - s.P).Length < 150)).ToList());
        }
        pools.Add(free.Where(s => AirlinesAt(s).Count == 0).ToList());
        pools.Add(free);
        var pool = pools.First(x => x.Count > 0);
        // Not next to an aircraft that is pushing back or about to (it would meet the inbound head-on in the lane),
        // when another suitable stand is free.
        var calm = pool.Where(s => !Flights.Any(o => !o.Done && (o.Pos - s.P).Length < 130 &&
            (o.Phase is "pushback" or "engine start" || (o.Phase == "boarding" && o.Timer < 150) || (o.Phase == "taxi" && NearStands(o.Pos, 60))))).ToList();
        if (calm.Count > 0) pool = calm;
        // The smallest stand that fits, so the big ones stay free for the big aircraft.
        var minSize = pool.Min(s => s.Size);
        pool = pool.Where(s => s.Size == minSize).ToList();
        return pool[Rng.Next(pool.Count)];
    }

    /// <summary>Breadcrumbs of where each flight has been: every 2 s on the ground, every 5 s in the air, the last ~40 minutes.</summary>
    /// <summary>Every loop or unrealistic turn flown in this process (all airports) — for the tests and the scoreboard.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> AllUnrealistic = new();
    /// <summary>Loops and unrealistic turns flown at this airport.</summary>
    public int UnrealisticCount => _unrealCount;
    private int _unrealCount;

    /// <summary>
    /// The flown-path watch (user, 28 Nov: "Even one loop or unrealistic turn is a failure. That's the goal."). Every AI
    /// aircraft in the air, from what it actually flew (not the route it was given), every 5 s:
    /// - a loop: turning through 330° or more the same way within 15 minutes (no holds are ever given, and no real way
    ///   in — downwind, base, final — turns more than about 270° one way);
    /// - crossing its own track within 2,000 ft of the height it was at before;
    /// - a turn sharper than an airliner flies: over a quarter more than the rate of a 30° bank at its speed (about 35° of bank);
    /// - an intercept onto its final steeper than 45° (7110.65 5-9-2: 30°, 20° near the approach gate);
    /// - turning off its final once established on it (other than a go-around or a break-off).
    /// Each is logged once per flight as "UNREALISTIC" with where it was. A go-around or a break-off starts the watch
    /// afresh (a circuit back round is what it is: those are counted on their own).
    /// </summary>
    private void WatchFlown(Flight f)
    {
        if (f.OnGround || f.Done || f.Kind is not ("arrival" or "departure") || f.AglFt(Apt.ElevationFt) < 300)
        {
            // Landed (or nearly): the way in judged against real arrivals to the runway, before the track is let go.
            if (f.Kind == "arrival" && f.Flown.Count > 20 && f.AglFt(Apt.ElevationFt) < 300) JudgeShape(f);
            if (f.OnGround) { f.Flown.Clear(); f.FlownOnFinal = false; }
            return;
        }
        if (f.Flown.Count > 0 && Time - f.Flown[^1].t < 5) return;
        if (f.Flown.Count > 0 && (f.GoAroundCount > 0 && f.FlownFaults.Add($"_reset_ga{f.GoAroundCount}") || f.BreakOffs > 0 && f.FlownFaults.Add($"_reset_bo{f.BreakOffs}")))
        { f.Flown.Clear(); f.FlownOnFinal = false; f.FlownRearm = true; }
        var nm = Geo2.MPerNm;
        var cur = (t: Time, p: f.Pos, hdg: f.Heading, alt: f.AltFt);
        void Fault(string kind, string what) => FlownFault(f, kind, what);
        if (f.Flown.Count > 0) WatchFlownRules(f, cur, Fault);
        f.Flown.Add(cur);
        if (f.Flown.Count > 400) f.Flown.RemoveRange(0, f.Flown.Count - 400);
        // A departure 30 nm out: its way out judged against real departures off the runway.
        if (f.Kind == "departure" && f.Rwy is { } dr && (f.Pos - dr.Threshold).Length > TrackShape.RadiusNm * nm) JudgeShape(f);
    }

    private void FlownFault(Flight f, string kind, string what)
    {
        var nm = Geo2.MPerNm;
        var where = (f.Rwy is { } wr ? $"{(f.Pos - wr.Threshold).Length / nm:0} nm from {wr.Ident}" : $"{f.Pos.Length / nm:0} nm from {Apt.Icao}") + $" at {f.AltFt:N0} ft";
        {
            if (!f.FlownFaults.Add(kind)) return;
            Interlocked.Increment(ref _unrealCount);
            var line = $"{f.Callsign}: UNREALISTIC — {what} ({where})";
            Log(line);
            var before = _recentLog.Where(l => l.Contains(f.Callsign + ":") && !l.Contains("UNREALISTIC")).TakeLast(6);
            // The geometry, in the runway's frame (nm out along the final, nm left + / right −): the planned path's
            // points, and the last two minutes flown with headings.
            string Fr(V2 q) => f.Rwy is { } fr ? $"{-fr.Along(q) / nm:0.0}/{fr.Offset(q) / nm:+0.0;-0.0}" : $"{q.X / nm:0.0},{q.Y / nm:0.0}";
            var planned = f.Path is { } pp ? string.Join(" ", pp.Points.Take(40).Select(Fr)) : "";
            var flown = string.Join(" ", f.Flown.TakeLast(24).Select(q => $"{Fr(q.p)}@{q.hdg:000}"));
            while (AllUnrealistic.Count > 3000) AllUnrealistic.TryDequeue(out _);
            AllUnrealistic.Enqueue($"{Apt.Icao} {Time,6:0} {line}\n        route: {f.Route} (rwy {f.Rwy?.Ident} {f.Rwy?.Heading:000})\n        planned: {planned}\n        flown: {flown}\n        " + string.Join("\n        ", before));
        }
    }

    private void WatchFlownRules(Flight f, (double t, V2 p, double hdg, double alt) cur, Action<string, string> Fault)
    {
        var nm = Geo2.MPerNm;
        {
            var last = f.Flown[^1];
            var dh = Geo2.Diff(last.hdg, cur.hdg);
            var dt = cur.t - last.t;
            // Too sharp for an airliner: more than a quarter over a 30° bank's rate at its true airspeed (about 35° of bank).
            // At its groundspeed (13 Dec): a turn with a tailwind is flown over the ground faster, so it's drawn wider.
            var v = Math.Max(60, Math.Max(Wind.Tas(Math.Max(f.Ias, 120), f.AltFt), f.Gs)) * Kt;
            var maxRate = G * Math.Tan(30 * Math.PI / 180) / v * 180 / Math.PI;
            if (Math.Abs(dh) > 8 && Math.Abs(dh) / dt > 1.25 * maxRate)
                Fault("sharp", $"turned {Math.Abs(dh):0}° in {dt:0} s at {f.Ias:0} kt — {Math.Abs(dh) / dt:0.0}°/s, an airliner turns about {maxRate:0.0}°/s");
            // Flown wide of its path: the path turns tighter than an airliner can fly (more than 1 nm off).
            if (f.OffPath > Geo2.MPerNm) Fault("wide", $"flew {f.OffPath / nm:0.0} nm wide of its path — the path turns tighter than it can fly");
            // A loop: 330° the same way within 15 minutes.
            double sum = 0;
            for (var i = f.Flown.Count - 1; i > 0 && cur.t - f.Flown[i].t < 900; i--) sum += Geo2.Diff(f.Flown[i - 1].hdg, f.Flown[i].hdg);
            sum += dh;
            // After a go-around or a break-off the way back round to the final is one circuit (about 360°): more than that is a loop.
            // A loop is a full circle: 360° the same way (a way in from the far side can turn 270–330° without one).
            // Measured against what real traffic does here (user, 10 Dec, KEWR 04L: real departures to the southwest turn
            // 291° in all, half of them, about 7 nm north and 5 nm west of the field): never flagged for turning as much as
            // 98 in 100 real departures off this runway do (plus 30°).
            var loopAt = f.WentAround || f.BreakOffs > 0 ? 450.0 : 360.0;
            if (f.Kind == "departure" && f.Rwy is { } lr && ShapeReference("departure", lr) is { N: >= 30 } dref) loopAt = Math.Max(loopAt, dref.TurnP98 + 30);
            if (Math.Abs(sum) >= loopAt) Fault("loop", $"a loop: turned {Math.Abs(sum):0}° {(sum > 0 ? "right" : "left")} within 15 minutes");
            // Crossing its own track (segments a minute or more old, within 2,000 ft).
            for (var i = 1; i < f.Flown.Count - 12; i++)
            {
                var a = f.Flown[i - 1]; var b = f.Flown[i];
                if (Math.Abs(b.alt - cur.alt) > 2000) continue;
                if (SegmentsCross(a.p, b.p, last.p, cur.p)) { Fault("crosses", $"crossed its own track from {(cur.t - b.t) / 60:0} minutes before, {Math.Abs(b.alt - cur.alt):0} ft from the height it was at then"); break; }
            }
            // Live: an arrival outside the real-data cone for 1.5 nm or more is logged once, with what it was doing
            // (user, 6 Dec: "This should squash LAIA going rogue away from adsb data").
            if (f.Kind == "arrival" && f.Rwy is { } rc && f != UserArr && !f.WentAround && f.BreakOffs == 0 && ConeFor(rc) is { } lcone)
            {
                var rr = (cur.p - rc.Threshold).Length / nm;
                if (rr is > 2 and < 40 && (cur.p - last.p).Length > 50)
                {
                    if (lcone.Inside(cur.p, (cur.p - last.p).Bearing)) f.ConeOutM = 0;
                    else
                    {
                        f.ConeOutM += (cur.p - last.p).Length;
                        if (f.ConeOutM >= 1.5 * nm)
                        {
                            Fault("cone", $"outside the real cone {rr:0} nm from {rc.Ident} ({(f.Mgr.Length > 0 ? f.Mgr : "on its way in")}; {f.Route})");
                            // Put back on the real data (once): re-planned onto the real-data path from where it is.
                            if (!f.ConeReplanned && !f.AirCore && rr > 12 && f.Phase != "go-around") { f.ConeReplanned = true; lock (_par) _coneReplan.Add(f); }
                        }
                    }
                }
            }
            if (f.Kind == "arrival" && f.Rwy is { } r)
            {
                var along = r.Along(f.Pos) / nm; var off = Math.Abs(r.Offset(f.Pos)) / nm;
                var hd = Math.Abs(Geo2.Diff(r.Heading, f.Heading));
                // After a go-around or a break-off it counts as on its final again only once it's been away from it (more
                // than 1.5 nm off) — it is still on the line as the break-off turn starts.
                if (f.FlownRearm && off > 1.5) f.FlownRearm = false;
                if (!f.FlownOnFinal && !f.FlownRearm && along is > -20 and < -0.5 && off < 0.3 && hd < 20)
                {
                    f.FlownOnFinal = true;
                    // The intercept heading it was given (user, 8 Dec: the check is on the assigned heading, not the track
                    // mid-turn): its planned path's leg onto the final. 7110.65 5-9-2: 30° at most, 20° within 2 nm of the
                    // approach gate (taken as 5 nm out, so joins inside 7 nm).
                    var (cut, joinAt) = AssignedIntercept(f, r) ?? (0, -along);
                    var limit = joinAt < 7 ? 20 : 30;
                    // A published approach's own join (an RNAV transition onto the final at its intermediate fix may be
                    // designed at up to 90°) is the procedure; joins LAIA vectors are held to the controller's limit.
                    var published = !f.Route.Contains("vectors") && f.BreakOffs == 0 && f.GoAroundCount == 0;
                    if (cut > limit + 2 && cut < 135 && !published) Fault("intercept", $"given a {cut:0}° intercept to its final ({-along:0.0} nm out) — controllers give {limit}° at most there");
                }
                else if (f.FlownOnFinal && along < -0.3 && hd > 45 && !f.WentAround)
                    Fault("offfinal", $"turned off its final once established ({hd:0}° off the runway heading, {-along:0.0} nm out)");
            }
        }
    }

    /// <summary>
    /// Takes out the small sideways steps of a way in: an unnamed point with no restriction, not on the final and not
    /// the start of the intercept leg, that sits less than 0.6 nm off the line between its neighbours with one of its
    /// legs shorter than 1.2 nm — a jog an aircraft would fly as an S-turn. Indexes into the route are kept in step.
    /// </summary>
    internal static void Despike(List<V2> route, List<double> speeds, RunwayEnd rwy, Func<V2, bool> keep, ref int i0, ref int i1)
    {
        var nm = Geo2.MPerNm;
        bool OnFinal(V2 q) => Math.Abs(rwy.Offset(q)) < 0.3 * nm && rwy.Along(q) < 0;
        for (var guard = 0; guard < 50; guard++)
        {
            var removed = false;
            for (var i = 1; i + 1 < route.Count; i++)
            {
                var a = route[i - 1]; var b = route[i]; var c = route[i + 1];
                if (keep(b) || OnFinal(b) || OnFinal(c)) continue;   // c on the final: b starts the intercept leg
                if (i < speeds.Count && speeds[i] is >= 100 and < 400) continue;
                var ac = c - a;
                if (ac.Length < 1) continue;
                var dev = Math.Abs(V2.Cross(ac.Unit, b - a));
                if (dev >= 0.6 * nm || Math.Min((b - a).Length, (c - b).Length) >= 1.2 * nm) continue;
                route.RemoveAt(i);
                if (i < speeds.Count) speeds.RemoveAt(i);
                if (i0 > i) i0--;
                if (i1 > i) i1--;
                removed = true;
                break;
            }
            if (!removed) return;
        }
    }

    /// <summary>
    /// Holds a vectored join to the intercept a controller gives (user, 8 Dec: "enforce the 20-30 degree intercepts";
    /// 7110.65 5-9-2: 30°, 20° within 2 nm of the approach gate — joins inside 7 nm): the corner where the intercept leg
    /// starts is moved in towards the final, at the same distance out, until the leg meets the final at that angle.
    /// Published joins (an approach's own transition) are left as charted.
    /// </summary>
    private static void LimitIntercept(Flight f, List<V2> pts, RunwayEnd? rwy)
    {
        if (rwy is null || !(f.Route.Contains("vectors") || f.BreakOffs > 0 || f.GoAroundCount > 0)) return;
        var nm = Geo2.MPerNm;
        bool OnFinal(V2 q) => Math.Abs(rwy.Offset(q)) < 0.3 * nm && rwy.Along(q) < -0.5 * nm;
        bool OnLine(V2 q) => Math.Abs(rwy.Offset(q)) < 0.3 * nm && rwy.Along(q) < 0.6 * nm + rwy.LengthM;
        // The join is where the last stretch that stays on the final (down to the runway) starts — a way in that touches
        // the final's line earlier and leaves it again (a dogleg's rejoin point) isn't joining there.
        var k = pts.Count - 1;
        while (k > 0 && OnLine(pts[k])) k--;
        for (var i = k + 1; i < pts.Count && i == k + 1; i++)
        {
            if (!OnFinal(pts[i]) || OnFinal(pts[i - 1])) continue;
            var b = pts[i - 1]; var c = pts[i];
            var joinNm = -rwy.Along(c) / nm;
            var limit = joinNm < 7 ? 20.0 : 30.0;
            var dAlong = rwy.Along(c) - rwy.Along(b);
            if (dAlong < 0.3 * nm) return;   // coming from beyond the join: not an intercept leg
            var off = rwy.Offset(b);
            var maxOff = dAlong * Math.Tan(limit * Math.PI / 180);
            if (Math.Abs(off) <= maxOff + 10) return;
            var left = new V2(-rwy.Dir.Y, rwy.Dir.X);
            pts[i - 1] = b + left * (Math.Sign(off) * maxOff - off);
            return;
        }
    }

    /// <summary>
    /// A planned intercept steeper than controllers give is refused, not just logged (user, 13 Dec, KORD–KSEA: QXE2016 was
    /// given a 72° intercept 15 nm out and LAIA logged it as UNREALISTIC afterwards): each new way in is checked (7110.65
    /// 5-9-2: 30°, 20° for joins inside 7 nm); one LAIA vectored that's steeper is re-planned onto the real-data path
    /// from where it is — the way real arrivals join — through the planned traffic check. Published joins stand.
    /// </summary>
    private void CheckPlannedIntercept(Flight f)
    {
        if (f.Kind != "arrival" || f.OnGround || f.Done || f.Rwy is not { } r || f.Path is not { } path || ReferenceEquals(f.InterceptCheckedPath, path)) return;
        f.InterceptCheckedPath = path;
        var vectored = f.Route.Contains("vectors") || f.BreakOffs > 0 || f.GoAroundCount > 0 || f.Mgr is "vectored" or "vectored around" or "downwind extended" or "base turn early";
        if (f.AirCore || !vectored || AssignedIntercept(f, r) is not { } ai) return;
        var limit = ai.joinNm < 7 ? 20 : 30;
        if (ai.deg <= limit + 2 || ai.deg >= 135 || (f.ThrS - f.S) / Geo2.MPerNm < ai.joinNm + 2) return;
        bool queued; lock (_par) queued = _coneReplan.Contains(f);
        if (Time - f.InterceptReplanAt < 120 || queued) return;
        f.InterceptReplanAt = Time;
        Log($"{f.Callsign}: planned a {ai.deg:0}° intercept to {r.Ident} ({ai.joinNm:0.0} nm out; {limit}° at most there) — refused, re-planned onto the real-data path to join where real arrivals join");
        lock (_par) { _coneReplan.Add(f); _coneReplanAt[f] = Time; }
    }

    /// <summary>The angle of the planned leg onto the final (the intercept heading given): the last leg of its path that
    /// comes onto the final's line from more than 0.3 nm off it. Null without one.</summary>
    internal static (double deg, double joinNm)? AssignedIntercept(Flight f, RunwayEnd r)
    {
        if (f.Path is not { } path) return null;
        var pts = path.Points;
        var nm = Geo2.MPerNm;
        for (var i = pts.Count - 1; i > 0; i--)
        {
            if (Math.Abs(r.Offset(pts[i])) < 0.3 * nm && r.Along(pts[i]) < 0 && Math.Abs(r.Offset(pts[i - 1])) >= 0.3 * nm)
            {
                var leg = pts[i] - pts[i - 1];
                if (leg.Length < 50) return null;
                return (Math.Abs(Geo2.Diff(leg.Bearing, r.Heading)), -r.Along(pts[i]) / nm);
            }
        }
        return null;
    }

    // Real traffic's shape to each runway (TrackShape), from the real tracks LAIA learned here; rebuilt when they change.
    private AirportProfile? _shapeFor;
    private readonly Dictionary<string, TrackReference?> _shapeRef = new();
    public int ShapeJudged => _shapeJudged;
    private int _shapeJudged;

    public TrackReference? ShapeReference(string kind, RunwayEnd rwy)
    {
        var prof = Learned;
        if (prof is null) return null;
        var key = kind + "|" + rwy.Ident;
        lock (_shapeRef)
        {
            if (!ReferenceEquals(_shapeFor, prof)) { _shapeRef.Clear(); _shapeFor = prof; }
            if (_shapeRef.TryGetValue(key, out var hit)) return hit;
        }
        TrackReference? res = null;
        try
        {
            List<IReadOnlyList<V2>> Real(Func<string, bool> ok) => prof.Samples.Where(x => x.Kind == kind && ok(x.Runway))
                .Select(x => (IReadOnlyList<V2>)x.Points.Where(q => q.Length >= 2).Select(q => Apt.Map.ToXY(q[0], q[1])).ToList()).ToList();
            res = TrackReference.Build(kind, rwy.Ident, Real(x => x == rwy.Ident), rwy.Threshold);
            if (res is null)
            {
                // Too few to that runway alone: the runways of its flow (parallels) — the same way in or out.
                var flow = Apt.Ends.Where(e => Math.Abs(Geo2.Diff(e.Heading, rwy.Heading)) < 30).Select(e => e.Ident).ToHashSet();
                res = TrackReference.Build(kind, string.Join("/", flow.OrderBy(x => x)), Real(flow.Contains), rwy.Threshold);
            }
        }
        catch { res = null; }
        lock (_shapeRef) _shapeRef[key] = res;
        return res;
    }

    /// <summary>The whole way in (or out) flown, judged against real traffic to (or from) that runway — once a flight.</summary>
    private void JudgeShape(Flight f)
    {
        if (f.Rwy is not { } rwy || f.FlownFaults.Contains("_shape")) return;
        f.FlownFaults.Add("_shape");
        // After a go-around or a break-off the way back round is its own circuit (the loop rule watches that).
        if (f.WentAround || f.GoAroundCount > 0 || f.BreakOffs > 0) return;
        if (ShapeReference(f.Kind, rwy) is not { } refr) return;
        Interlocked.Increment(ref _shapeJudged);
        var pts = f.Flown.Select(q => q.p).ToList();
        if (f.Kind == "arrival") pts.Add(f.Pos);
        foreach (var fault in refr.Judge(pts, rwy.Threshold))
        {
            // A crooked way in says what added the turning (user, 16 Dec: 36 crooked arrivals to 24R at 318–561°, the
            // spacing doglegs already refused 360 times — what else turned them?).
            var why = fault;
            if (fault.StartsWith("crooked"))
            {
                var parts = new List<string>();
                if (f.RwySwitches > 0) parts.Add($"{f.RwySwitches} runway change{(f.RwySwitches > 1 ? "s" : "")}");
                if (f.LastOrbit > -999) parts.Add("a 360");
                if (f.TromboneAdd > 0 || f.LastTrombone > -999) parts.Add($"downwind extended{(f.TromboneAdd > 0 ? $" ({f.TromboneAdd / Geo2.MPerNm:0} nm)" : "")}");
                if (f.LastVector > -999) parts.Add("spacing vectors");
                if (f.DetourSec > 0) parts.Add($"a longer way in ({f.DetourSec:0} s)");
                why += parts.Count > 0 ? $" — turning added by: {string.Join(", ", parts)}" : " — the way in as built (no vectors, extensions or 360s)";
            }
            FlownFault(f, fault.StartsWith("crooked") ? "crooked" : "strayed", why);
        }
    }

    private void RecordTrail(Flight f)
    {
        if (f.Phase is "parked" or "boarding") return;
        var every = f.OnGround ? 2.0 : 5.0;
        if (f.Trail.Count > 0 && Time - f.Trail[^1].T < every) return;
        if (f.Trail.Count > 0 && (f.Trail[^1].P - f.Pos).Length < 1 && f.OnGround) return;
        f.Trail.Add((f.Pos, f.AltFt, Time));
        if (f.Trail.Count > 900) f.Trail.RemoveRange(0, f.Trail.Count - 900);
    }

    private string NewId() => $"{Apt.Icao}{_nextId++:000}";

    internal Flight SpawnParked(AirportModel.ParkingSpot s, ScheduleLeg? leg = null)
    {
        var id = leg is not null ? new AircraftIdentity(leg.Operator, leg.Type, leg.Callsign, leg.Arr)
            : Source.NewAircraft(Apt.Icao, s.Size, Rng, AirlinesAt(s) is { Count: > 0 } al ? al.ToList() : null);
        var f = new Flight
        {
            Id = NewId(), Callsign = id.Callsign, Airline = id.Airline, Type = id.Type, Other = id.Other, Kind = "parked", P = Perf.For(id.Type),
            Pos = s.P, Heading = s.Heading, AltFt = Apt.ElevationFt, Spot = s, Age = Rng.NextDouble() * 3000,
            Reg = leg?.Reg ?? "", Title = leg?.Title ?? "", Brand = leg?.Airline,
        };
        f.SetPhase("parked", Time);
        f.Lights = 0;
        if (leg is not null && WeekMinute >= 0) f.PushAt = Time + Until(leg.DepMin) * 60;
        Flights.Add(f);
        return f;
    }

    // ------------------------------------------------------------------ departures

    /// <summary>Starts a departure: an aircraft at a gate starts boarding and pushes back after <paramref name="boarding"/> seconds.</summary>
    public Flight? StartDeparture(Flight? pick, double boarding, ScheduleLeg? leg = null)
    {
        if (DepRwy is null) SelectRunways(true);
        if (DepRwy is null) return null;
        var f = pick ?? Flights.Where(x => x.Kind == "parked" && x.Phase == "parked" && x.Spot is not null && DepRwy.LengthM >= x.P.MinRunwayM)
            .OrderBy(_ => Rng.Next()).FirstOrDefault();
        if (f is null)
        {
            var id = Source.NewAircraft(Apt.Icao, 2, Rng);
            var perf = Perf.For(id.Type);
            var s = FindGate(perf, id.Airline);
            if (s is null) return null;
            f = SpawnParked(s);
        }
        if (leg is not null) { f.Callsign = leg.Callsign; f.Other = leg.Arr; }
        else
        {
            var (cs, other) = Source.NewFlight(Apt.Icao, f.Airline, true, Rng, f.Type);
            f.Callsign = cs;
            f.Other = other;
        }
        f.Kind = "departure";
        f.Rwy = DepartureRunwayFor(f);
        f.Timer = boarding;
        f.SetPhase("boarding", Time);
        return f;
    }

    private PushbackPlanner? _pushPlanner;

    /// <summary>
    /// The planned altitude bent to the procedure's restrictions ahead: never above an "at or below" (or "at") one,
    /// starting down in time to meet it at about 300 ft per nm; never below an "at or above" (or "at") one until its fix.
    /// </summary>
    private static double Restricted(Flight f, double plan, double atS = double.NaN) => Restricted(f, plan, out _, atS);

    /// <summary>As above; <paramref name="floor"/> is the published floor still ahead that holds it up (NaN when none).</summary>
    private static double Restricted(Flight f, double plan, out double floor, double atS = double.NaN)
    {
        var s0 = double.IsNaN(atS) ? f.S : atS;
        double hi = double.MaxValue, lo = double.MinValue, hiS = double.MaxValue, loS = double.MaxValue;
        foreach (var c in f.AltLimits)
        {
            var ahead = (c.S - s0) / Geo2.MPerNm;
            if (ahead < -0.3) continue;
            // With a speed limit at the same fix, get down a few miles early so there's level flight to slow in
            // (a jet can't slow and descend at once): about 1 nm per 10 kt below 250, plus a mile.
            var kt = f.SpeedLimits.Where(sl => Math.Abs(sl.S - c.S) < 100).Select(sl => sl.Kt).DefaultIfEmpty(0).Min();
            // Above 10,000 ft it's coming down at its descent speed (280 kt for jets), not 250: a "max 250 kt" fix up
            // there needs its level piece too (MCO WHOVL "9,000–14,000, max 250": taken over 12 nm before it at
            // 17,500 ft and 280 kt, WJA1272 crossed at 13,000–14,300 ft and 254–280 kt every session).
            var high = c.Max > 10500 || (c.Max <= 0 && c.Min > 10500);
            // Coming down from above 10,000 ft to a ceiling at or below it: 91.117's 250 kt applies there, so it needs
            // the same level piece to slow from its descent speed (Midway JILLZ "at 10,000" crossed at 10,460 ft and
            // 254 kt — still levelled at 10,000 slowing when it got there).
            if (kt == 0 && c.Max > 0 && c.Max <= 10500 && f.AltFt > 10500 && f.Kind == "arrival") { kt = 250; high = true; }
            var from = high ? (f.P.Family == "turboprop" ? 230 : 280) : 250;
            var slowNm = kt > 0 && kt < from ? (from - kt) / 10 + 1 : 0;
            if (c.Max > 0) { var h = c.Max + Math.Max(0, ahead - slowNm) * 300; if (h < hi) { hi = h; hiS = c.S; } }
            // On the final approach no floor is above the glidepath (a 3° path clears every step-down fix; a floor above
            // it is a misread intercept altitude, and it left every arrival 500 ft high at 1,000 ft — CYYC, MCO).
            var min = c.Min;
            if (min > 0 && f.Kind == "arrival" && f.Rwy is { } rw && f.ThrS > 0)
            {
                var dAt = (f.ThrS - c.S) / Geo2.MPerNm;
                // Only a floor well above it (CYYC ULBUD 6,500 against the glideslope's 4,890); one within 400 ft is the
                // published altitude and is kept (20 Nov, KLAS ILS 01L: CODNO "at or above 5,300" flown at 5,133).
                // And only a fix on the final approach course itself: one off it (a base or transition fix — 5 Dec, CYWG:
                // URVEV "at or above 4,900" north-east of the field on the RNAV 18 Y, lowered to 4,000) is a real floor.
                var onCourse = f.Path is { } fp && fp.At(Math.Clamp(c.S, 0, fp.Length)).p is var cp
                    && Math.Abs(rw.Offset(cp)) < 0.5 * Geo2.MPerNm && rw.Along(cp) < 0;
                // Lowered to the glidepath on purpose: not counted as a miss at the fix (9 Dec, KSLC: PRYES "at or above 7,500"
                // flown at the glidepath's 7,137 and logged as missed).
                if (dAt is >= 0 and < 12 && onCourse) { var gp = ProfileLow(rw, dAt) + 100; if (min > gp + 300) { min = gp; f.FloorsCancelled.Add(c.S); } }
            }
            if (min > 0 && min > lo) { lo = min; loS = c.S; }
        }
        var t = Math.Min(plan, hi);
        // A floor at a nearer fix wins over getting down early for a farther one: "at or above 9,000" at MIDDL, then
        // "at 2,000" 18 nm on — it stays at 9,000 until MIDDL and descends more steeply after (it used to start down
        // for the farther fix and cross MIDDL at 7,600 ft; MCO's DORII "at or above 8,000" before BRICE "at 5,000"
        // is the same pattern). Only a ceiling at the same or a nearer fix can take it below a floor.
        if (t < lo) t = hiS > loS + 50 ? lo : Math.Min(lo, hi);
        floor = lo > 0 && Math.Abs(t - lo) < 1 ? lo : double.NaN;
        return t;
    }

    private readonly List<double> _err30 = new(), _err10 = new(), _err5 = new();

    /// <summary>For the log at touchdown: how far off the landing time predicted 30, 10 and 5 minutes out was.</summary>
    private string PredictionReport(Flight f)
    {
        if (f.WentAround) return "";
        var parts = new List<string>();
        void One(double pred, List<double> errs, string label)
        {
            if (double.IsNaN(pred)) return;
            var err = Time - pred;          // + landed later than predicted
            errs.Add(err);
            if (errs.Count > 60) errs.RemoveAt(0);
            parts.Add($"{label} {err:+0;-0} s");
        }
        One(f.Pred30, _err30, "30 min out");
        One(f.Pred10, _err10, "10 min out");
        One(f.Pred5, _err5, "5 min out");
        return parts.Count == 0 ? "" : $" (landing time as predicted {string.Join(", ", parts)})";
    }

    /// <summary>How accurate the landing-time predictions have been (average miss, recent landings).</summary>
    public string? PredictionSummary
    {
        get
        {
            string One(List<double> e, string label) => e.Count == 0 ? "" : $"{label} ±{e.Average(Math.Abs):0} s (n={e.Count})";
            var s = string.Join(", ", new[] { One(_err30, "30 min out"), One(_err10, "10 min out"), One(_err5, "5 min out") }.Where(x => x.Length > 0));
            var fx = One(_errFix, "10 min out");
            var dp = string.Join(", ", new[] { One(_errDep10, "10 min out"), One(_errDep5, "5 min out") }.Where(x => x.Length > 0));
            var all = new List<string>();
            if (s.Length > 0) all.Add("landings " + s);
            if (fx.Length > 0) all.Add("times at the STAR/approach fixes " + fx);
            if (dp.Length > 0) all.Add("take-offs " + dp);
            return all.Count == 0 ? null : string.Join("; ", all);
        }
    }

    /// <summary>Degrees a flight's path turns through in its first nm miles.</summary>
    private static double Turned(Flight f, double nmAhead)
    {
        if (f.Path is null) return 0;
        double total = 0, prev = double.NaN;
        var max = Math.Min(f.Path.Length, f.S + nmAhead * Geo2.MPerNm);
        for (var s2 = f.S; s2 < max; s2 += 150)
        {
            var d = f.Path.At(s2).dir;
            if (!double.IsNaN(prev)) total += Math.Abs(Geo2.Diff(d, prev));
            prev = d;
        }
        return total;
    }

    /// <summary>
    /// For an arrival just taken over: the seconds its landing would have to lose beyond what speed can still take
    /// (about 2.2 s a mile beyond 20 nm, 80 % of it counted, and a minute more where it has a downwind to stretch) to fit
    /// between the landings already planned on its runway with the gap needed. 0 or less when it fits.
    /// </summary>
    private double SlotShort(Flight g)
    {
        if (g.Rwy is null || g.Path is null) return 0;
        var nm = Geo2.MPerNm;
        var dg = (g.ThrS - g.S) / nm;
        var eta = Time + EtaToThreshold(g, dg, nominal: true);
        var others = new List<(Flight o, double t)>();
        foreach (var o in Flights)
        {
            if (o == g || o.Done || o.Kind != "arrival" || o.OnGround || o.Rwy?.Runway != g.Rwy.Runway || o.Path is null || o.Phase == "go-around") continue;
            var t = o.Frozen && o.FrozenSlot > 0 ? o.FrozenSlot : Time + (double.IsNaN(o.EtaSec) ? EtaToThreshold(o, (o.ThrS - o.S) / nm) : o.EtaSec);
            others.Add((o, t));
        }
        if (UserArr is { } me && me.Rwy?.Runway == g.Rwy.Runway && !double.IsNaN(_userSlot)) others.Add((me, _userSlot));
        var slot = eta;
        foreach (var (o, t) in others.OrderBy(x => x.t))
        {
            var gapA = ThresholdGapNeeded(o, g, forDepartures: false);
            if (t <= slot - gapA) continue;                                    // lands well before
            if (t >= slot + ThresholdGapNeeded(g, o, forDepartures: false)) break;   // well after: it fits here
            slot = t + gapA;
        }
        var canLose = Math.Max(0, dg - 20) * 2.2 * 0.8 + (g.Fan is { Count: >= 3 } ? 60 : 0);
        return slot - eta - canLose;
    }

    /// <summary>For the log: a route that turns more than a full circle in its first 25 nm is a loop to look into.</summary>
    /// <summary>Total turning along a path in its first so many nm (150 m steps, as CheckLoops measures it).</summary>
    private static double PathTurn(PathGeom p, double nm)
    {
        double total = 0, prev = double.NaN;
        var max = Math.Min(p.Length, nm * Geo2.MPerNm);
        for (var s2 = 0.0; s2 < max; s2 += 150)
        {
            var d = p.At(s2).dir;
            if (!double.IsNaN(prev)) total += Math.Abs(Geo2.Diff(d, prev));
            prev = d;
        }
        return total;
    }

    private readonly Dictionary<DepRefSet, double> _depTurnP90 = new(ReferenceEqualityComparer.Instance as IEqualityComparer<DepRefSet>);

    /// <summary>How much 90% of the real departures in a reference set turn at most in their first 25 nm (their points
    /// half a mile apart or more, so ADS-B jitter isn't counted as turning); NaN with fewer than 10.</summary>
    private double DepTurnP90(DepRefSet set)
    {
        lock (_depTurnP90) if (_depTurnP90.TryGetValue(set, out var v)) return v;
        var turns = new List<double>();
        foreach (var t in set.Tracks)
        {
            var pts = t.Points.Select(q => Apt.Map.ToXY(q[0], q[1])).ToList();
            double tot = 0, prev = double.NaN; V2? last = null; var run = 0.0;
            foreach (var q in pts)
            {
                if (last is { } lq)
                {
                    var seg = q - lq;
                    if (seg.Length < 0.5 * Geo2.MPerNm) continue;
                    run += seg.Length;
                    if (run > 25 * Geo2.MPerNm) break;
                    if (!double.IsNaN(prev)) tot += Math.Abs(Geo2.Diff(seg.Bearing, prev));
                    prev = seg.Bearing;
                }
                last = q;
            }
            turns.Add(tot);
        }
        var res = double.NaN;
        if (turns.Count >= 10) { turns.Sort(); res = turns[(int)(turns.Count * 0.9)]; }
        lock (_depTurnP90) _depTurnP90[set] = res;
        return res;
    }

    private void CheckLoops(Flight f, string what)
    {
        if (f.Path is null || f.Test || f.Phase == "go-around") return;
        double total = 0, prev = double.NaN;
        var max = Math.Min(f.Path.Length, 25 * Geo2.MPerNm);
        for (var s2 = 0.0; s2 < max; s2 += 150)
        {
            var d = f.Path.At(s2).dir;
            if (!double.IsNaN(prev)) total += Math.Abs(Geo2.Diff(d, prev));
            prev = d;
        }
        if (total > 330) Log($"{f.Callsign}: {what} turns {total:0}° in its first {max / Geo2.MPerNm:0} nm ({f.Route}, runway {f.Rwy?.Ident}) — a loop to look into");
    }

    /// <summary>Seconds until a landing aircraft is off the runway: to its exit at its current deceleration, plus turning off.</summary>
    private double TimeToClear(Flight o)
    {
        if (o.OnRunway < 0) return 0;
        if (o.Path is null) return 99;
        // The exit is where the ground path leaves the runway.
        double exitS = double.NaN;
        for (var s2 = o.S; s2 < o.Path.Length; s2 += 10)
            if (!(o.Rwy?.Contains(o.Path.At(s2).p, 3) ?? false)) { exitS = s2; break; }
        if (double.IsNaN(exitS)) return 99;
        var v = Math.Max(4, o.Gs * Kt);
        return (exitS - o.S) / Math.Max(6, v * 0.6) + 4;
    }

    /// <summary>The real one-way flow of the taxilanes, where real ground tracks show it.</summary>
    private Func<int, int, bool>? FlowAgainst => _flow is { KnowsLines: true } fl ? fl.Against : null;

    private void StartPushback(Flight f)
    {
        var s = f.Spot!;
        var hold = PickRunwayEntry(f.Rwy!, out var entry, s.P);
        _pushPlanner ??= new PushbackPlanner(Apt);
        var plan = _pushPlanner.Plan(s, f.P, hold, FlowAgainst, PushRouteLen(f, hold));
        f.Path = new PathGeom(plan.Points, _ => plan.Radius, 0.5);
        f.PullPath = plan.Pull; f.PullRadius = plan.Radius;
        f.S = 0;
        f.Reverse = true;
        f.MaxKt = 3.5;                 // about 1.8 m/s, a real tug's pace
        f.HoldNode = hold;
        f.EntryNode = entry;
        f.StartNode = plan.EndNode >= 0 ? plan.EndNode : s.Access;
        f.Stops.Clear();
        f.Spot = null; // the gate is free once the aircraft leaves it
        f.Timer = 1.5; // brakes off, then the push starts
        f.SetPhase("pushback", Time);
        Log($"{f.Callsign}: pushing back from {s.Label} ({plan.Describe()})");
        f.PushEnd = plan.End; f.PushEndHdg = plan.EndHeading;
    }

    /// <summary>
    /// Ground control's one-way rule, as segment reservations: every taxiway segment another aircraft will still use
    /// (taxiing out, taxiing in), with its direction. A route that would use one of them the other way costs a lot more,
    /// so out- and inbound traffic take parallel taxiways instead of meeting head-on (the user's map: SWA438 out and
    /// AAL1660 in on the same line at MCO). Used when planning every taxi route.
    /// </summary>
    private Func<int, int, double, double> OpposingTraffic(Flight self)
    {
        var used = new HashSet<(int, int)>();
        var near = new HashSet<(int, int)>();
        foreach (var o in Flights)
        {
            if (o == self || o.Done || !o.OnGround || (o.Phase is "pushback" or "engine start" ? o.PushWay : o.TaxiRoute) is not { Count: > 1 } r || o.Phase is not ("taxi" or "taxi in" or "landing roll" or "engine start" or "pushback")) continue;
            // From the node it's nearest now onwards (the part still to be used).
            var k = 0; var best = double.MaxValue;
            for (var i = 0; i < r.Count; i++) { var d = (Apt.Nodes[r[i]] - o.Pos).Length; if (d < best) { best = d; k = i; } }
            double ahead = 0;
            for (var i = Math.Max(0, k - 1); i + 1 < r.Count; i++)
            {
                used.Add((r[i], r[i + 1]));
                // The stretch it's on now and the next 400 m: taken the other way only if there's no other way at all
                // (agreed 26 Dec, KLAX: six head-on meetings on single taxilanes, each "settled" by one driving through
                // the other) — a head-on meeting there can't be undone, aircraft don't reverse.
                // …and as far as it will taxi in the next few minutes (agreed 27 Dec, KSJC: SWA4085 was routed head-on into
                // QXE2129, 400 m away on the same parallel — only the next 400 m had been closed): 1,500 m.
                // One still pushing back, or about to: it can wait, so its way out only weighs (the full closure sent SWA2864 back across its own runway).
                if (ahead < 1500 && o.Phase is not ("pushback" or "engine start")) near.Add((r[i], r[i + 1]));
                if (i >= k) ahead += (Apt.Nodes[r[i + 1]] - Apt.Nodes[r[i]]).Length;
            }
        }
        var yours = new HashSet<(int, int)>();
        // The pilot too, along the route he was given (1 Jan, KMSP: SKW4129 was pushed back into his taxiway and sent out along it at him).
        if (self.Id != "user" && UserTaxier() is { } you)
        {
            double go = 0;
            for (var i = OnRoute(you.Route, you.Pos, you.Hdg, out _); i + 1 < you.Route.Count && go < 1500; i++)
            {
                yours.Add((you.Route[i], you.Route[i + 1]));
                go += (Apt.Nodes[you.Route[i + 1]] - Apt.Nodes[you.Route[i]]).Length;
            }
        }
        // (His way: worth a 3 km detour, not a taxi down a runway.)
        return (u, v, len) => near.Contains((v, u)) ? 100000 : yours.Contains((v, u)) ? 3000 + len * 5 : used.Contains((v, u)) ? 250 + len * 5 : 0;
    }

    // ------------------------------------------------------------------ taxi flow (TaxiFlow)
    private TaxiFlow? _flow;
    private string _flowKey = "";
    private string? _flowDay;
    private Task<TaxiFlow>? _flowTask;
    /// <summary>The taxi flow for the runways in use (null until the airport has ground data and runways).</summary>
    public TaxiFlow? Flow => _flow;
    /// <summary>The full taxi flow for the runways in use now is ready (or there's none to work out).</summary>
    public bool FlowReady => !UseTaxiFlow || !Apt.HasGround || RunwayOnly || (_flow is { Full: true } fl && fl.Key == _flowKey && _flowTask is null);
    /// <summary>Set false to keep the taxi flow from being worked out (tests that compare without it).</summary>
    public bool UseTaxiFlow { get; set; } = true;
    /// <summary>Tests: wait for the background work and take it now.</summary>
    public bool WaitForTaxiFlow { get; set; }

    /// <summary>
    /// When the runways in use change, the parallel-taxiway preference applies at once and the full flow (rehearsed
    /// routes and directions) is worked out in the background, then taken over and logged.
    /// </summary>
    private void UpdateTaxiFlow()
    {
        if (!UseTaxiFlow || !Apt.HasGround || RunwayOnly || ArrRwys.Count == 0 || DepRwys.Count == 0) return;
        if (_flowTask is { IsCompleted: true } t)
        {
            _flowTask = null;
            if (t.IsCompletedSuccessfully && t.Result.Key == _flowKey)
            {
                _flow = t.Result;
                Log($"{Apt.Icao}: taxi flow for {_flowKey}: {_flow.Summary}");
                if (_flow.Details.Length > 0) Log($"{Apt.Icao}: taxi flow, every one-way stretch (real aircraft that way:the other): {_flow.Details}");
            }
            else if (t.IsFaulted) Log($"{Apt.Icao}: taxi flow couldn't be worked out: {t.Exception?.InnerException?.Message}");
        }
        var key = $"landing {string.Join("/", ArrRwys.Select(r => r.Ident))}, departing {string.Join("/", DepRwys.Select(r => r.Ident))}";
        var learned = Learned is { Taxi.Count: > 0 } lp ? lp : null;
        if (key + learned?.Day == _flowKey + _flowDay) return;
        _flowDay = learned?.Day;
        _flowKey = key;
        _flow = TaxiFlow.Sides(Apt, ArrRwys.Concat(DepRwys).ToList(), key);
        // The hold-short node each departure runway would use from each stand, picked here (same as the real taxi out).
        var holds = new Dictionary<(AirportModel.ParkingSpot, RunwayEnd), int>();
        foreach (var sp in TaxiFlow.RehearsalStands(Apt))
            foreach (var d in DepRwys)
                holds[(sp, d)] = PickRunwayEntry(d, out _, sp.P);
        var arr = ArrRwys.ToList(); var dep = DepRwys.ToList(); var active = ActiveRunways();
        // Real taxi tracks (adsb.lol) for these runways: taxi-ins from the landing runways, taxi-outs to the departure ones.
        var real = new List<(bool arrival, List<(V2 p, double trk)> pts)>();
        if (learned is not null)
        {
            var arrIds = arr.Select(r => r.Ident).ToHashSet(); var depIds = dep.Select(r => r.Ident).ToHashSet();
            foreach (var tt in learned.Taxi)
            {
                var isArr = tt.Kind == "arrival";
                if (!(isArr ? arrIds : depIds).Contains(tt.Runway)) continue;
                real.Add((isArr, tt.Points.Where(q => q.Length >= 3).Select(q => (Apt.Map.ToXY(q[0], q[1]), q[2])).ToList()));
            }
        }
        var src = learned is null ? "" : $"{learned.Source} {learned.Day}";
        _flowTask = Task.Run(() => TaxiFlow.Build(Apt, arr, dep, active, (d, sp) => holds.GetValueOrDefault((sp, d), -1), key, real, src));
        if (WaitForTaxiFlow) { _flowTask.Wait(); UpdateTaxiFlow(); }
    }

    /// <summary>The taxi route's extra costs: traffic coming the other way, and the airport's taxi flow.</summary>
    private Func<int, int, double, double> TaxiCost(Flight f)
    {
        var opp = OpposingTraffic(f);
        var flow = _flow;
        if (flow is null) return opp;
        var inbound = f.Kind == "arrival";
        return (u, v, len) => opp(u, v, len) + flow.Cost(u, v, len, inbound);
    }

    /// <summary>A new taxi route from where the aircraft is, avoiding the area around another aircraft.</summary>
    private bool Reroute(Flight f, Flight other) => Reroute(f, other.Pos, other.Callsign);

    private bool Reroute(Flight f, V2 otherPos, string otherName, bool realOnly = false, Func<List<int>, bool>? ok = null)
    {
        string? said = null;
        int dest;
        if (f.Phase == "taxi") dest = f.HoldNode;
        else if (f.Phase == "taxi in" && f.Spot is not null) dest = f.Spot.Access;
        else return false;
        if (dest < 0) return false;
        var avoid = new HashSet<int>();
        for (var i = 0; i < Apt.TaxiPointCount; i++) if ((Apt.Nodes[i] - otherPos).Length < 70) avoid.Add(i);
        // Leave by the taxiways: from the next junction ahead on its own route (not across the grass to the nearest
        // point of another taxiway — the user's map: SWA1138 cutting off the pavement round SWA438).
        var from = -1; var best = double.MaxValue;
        if (f.TaxiRoute is { Count: > 0 } own)
        {
            var fwd0 = V2.FromBearing(f.Heading);
            foreach (var n in own)
            {
                if (avoid.Contains(n) || Apt.NodeRunway[n] >= 0) continue;
                var v = Apt.Nodes[n] - f.Pos;
                if (V2.Dot(v, fwd0) < -5 && v.Length > 15) continue;               // behind it
                if (v.Length < best && v.Length < 300) { best = v.Length; from = n; }
            }
        }
        var onOwn = from >= 0;
        // Along its own route to that junction (its taxiway's bends), not straight across the grass to it.
        var lead = new List<V2>();
        if (onOwn && f.TaxiRoute is { } own2)
        {
            var fi = own2.IndexOf(from);
            var fwdL = V2.FromBearing(f.Heading);
            var ci = -1;
            for (var i = 0; i < fi; i++) { var v = Apt.Nodes[own2[i]] - f.Pos; if (V2.Dot(v, fwdL) > 5) { ci = i; break; } }
            if (ci >= 0) for (var i = ci; i < fi; i++) lead.Add(Apt.Nodes[own2[i]]);
        }
        if (from < 0)
            for (var i = 0; i < Apt.TaxiPointCount; i++)
            {
                if (avoid.Contains(i) || Apt.Adj[i].Count == 0 || Apt.NodeRunway[i] >= 0) continue;
                var d = (Apt.Nodes[i] - f.Pos).Length;
                if (d < best) { best = d; from = i; }
            }
        if (from < 0 || best > (onOwn ? 300 : 40)) return false;
        var route = Apt.Route(from, dest, ActiveRunways(), avoid, TaxiCost(f));
        if (route is null || (ok is not null && !ok(route))) return false;
        // Only where real aircraft go (13 Dec: "I don't want … LAIA … crossing in places where they wouldn't in real life"):
        // every line of the new way not on its old route taken 20 or more times that way in the real ground tracks.
        if (realOnly)
        {
            var old = f.TaxiRoute is { } or ? new HashSet<(int, int)>(or.Zip(or.Skip(1))) : new HashSet<(int, int)>();
            var weakest = int.MaxValue;
            for (var i = 0; i + 1 < route.Count; i++)
                if (!old.Contains((route[i], route[i + 1]))) weakest = Math.Min(weakest, _flow?.RealUse(route[i], route[i + 1]) ?? 0);
            if (weakest < 20 || weakest == int.MaxValue) return false;
            said = ($"{f.Callsign}: sent round by the parallel to let {otherName} pass (its new lines each taken by {weakest}+ real aircraft that way)");
        }
        var pts = new List<V2> { f.Pos };
        pts.AddRange(lead);
        var fwd = V2.FromBearing(f.Heading);
        var toFirst = Apt.Nodes[route[0]] - f.Pos;
        if (lead.Count > 0) { }
        else if (V2.Dot(toFirst, fwd) < 0)
        {
            // No 180s on a taxiway (plan, Phase 3: "aircraft turn around only on a ramp, a holding pad or a wide apron"):
            // turning back needs the apron round the stands; on a taxiway it waits instead.
            if (!Apt.Spots.Any(sp => (sp.P - f.Pos).Length < 150))
            {
                if (!f.NoTurnLogged) { f.NoTurnLogged = true; Log($"{f.Callsign}: no room to turn round on the taxiway — waits for {otherName}"); }
                return false;
            }
            pts.Add(f.Pos + fwd * 20); pts.Add(f.Pos + fwd * 50 + fwd.Perp * 40);   // turn around in a wide teardrop, never on the spot
        }
        else if (toFirst.Length > 1 && V2.Dot(toFirst.Unit, fwd) < 0.85)
            pts.Add(f.Pos + fwd * 20);                  // roll ahead a little and turn in an arc, not on the spot
        var offset = pts.Count;
        if (f.Phase == "taxi")
        {
            var holdIndex = HoldShortIndex(route, route.Count - 1, f.Rwy!);
            f.LineupNodes = route.Skip(holdIndex + 1).ToList();
            route = route.Take(holdIndex + 1).ToList();
        }
        pts.AddRange(route.Select(n => Apt.Nodes[n]));
        if (f.Phase == "taxi in" && f.Spot is { } gate) LeadIntoGate(pts, route, offset, gate, f.P);
        // Only a way that really goes round: no point of it within 45 m of what it's avoiding (past the first 30 m).
        {
            var test = new PathGeom(pts, _ => 30, 1.0);
            for (var s2 = 30.0; s2 < test.Length; s2 += 10)
                if ((test.At(s2).p - otherPos).Length < 45) return false;
        }
        SetGroundPath(f, pts, route, offset);
        Log(said ?? $"{f.Callsign}: taking another way round {otherName}");
        return true;
    }

    /// <summary>
    /// The turn into a stand, as a pilot flies the lead-in line: the turn starts on the taxiway well before the stand,
    /// as one smooth arc sized for the aircraft (about 0.7 × wingspan, at least 20 m), and ends lined up with the
    /// stand with a short straight to the stop. Scenery often has only a short stub at a right angle from the
    /// taxiway to the stand (KLGA Parking 83: 15 m), which would otherwise mean turning almost on the spot.
    /// pts[i + offset] is the node route[i]; the route ends at the stand's access node.
    /// </summary>
    private void LeadIntoGate(List<V2> pts, List<int> route, int offset, AirportModel.ParkingSpot gate, Perf p)
    {
        void Plain()
        {
            pts.Add(gate.P - V2.FromBearing(gate.Heading) * Math.Min(40, Math.Max(15, (gate.P - Apt.Nodes[gate.Access]).Length * 0.5)));
            pts.Add(gate.P);
        }
        if (route.Count < 2 || pts.Count < offset + route.Count) { Plain(); return; }
        // The taxiway direction just before the stub: from the node before the junction to the junction.
        var junction = Apt.Nodes[route[^2]];
        var before = route.Count >= 3 ? Apt.Nodes[route[^3]] : pts[Math.Max(0, offset + route.Count - 3)];
        var u = junction - before;
        if (u.Length < 1) { Plain(); return; }
        u = u.Unit;
        var v = V2.FromBearing(gate.Heading);                 // into the stand, nose first
        var cross = V2.Cross(u, v);
        var turn = Math.Acos(Math.Clamp(V2.Dot(u, v), -1, 1));
        if (turn < 10 * Math.PI / 180 || turn > 150 * Math.PI / 180 || Math.Abs(cross) < 1e-6) { Plain(); return; }
        // Where the taxiway line meets the stand's centreline.
        var w = gate.P - junction;
        var a = V2.Cross(w, v) / cross;
        var x = junction + u * a;
        var toStand = V2.Dot(gate.P - x, v);
        if (toStand < 15 || a < -60) { Plain(); return; }
        var tanHalf = Math.Tan(turn / 2);
        var r = Math.Max(20, p.SpanM * 0.7);
        var straight = Math.Min(20, toStand * 0.3);
        r = Math.Min(r, (toStand - straight) / tanHalf);
        if (r < 12) { Plain(); return; }
        var t = r * tanHalf;
        var start = x - u * t;
        var end = x + v * t;
        // Drop the route's tail (junction and stub) from where the turn starts.
        var keep = route.Count;
        while (keep > 1 && V2.Dot(Apt.Nodes[route[keep - 1]] - start, u) > -2) keep--;
        if (keep < 1) { Plain(); return; }
        pts.RemoveRange(offset + keep, pts.Count - (offset + keep));
        route.RemoveRange(keep, route.Count - keep);
        pts.Add(start);
        var side = cross > 0 ? 1.0 : -1.0;                    // + : turning left
        var centre = start + new V2(-u.Y, u.X) * (r * side);
        var a0 = (start - centre).Bearing;
        var sweep = turn * 180 / Math.PI;
        for (var k = 1; k < 8; k++) pts.Add(centre + V2.FromBearing(a0 - side * sweep * k / 8, r));
        pts.Add(end);
        pts.Add(gate.P);
    }

    /// <summary>No pushback while another aircraft is taxiing or pushing right behind the gate.</summary>
    /// <summary>Another aircraft moving, or stuck, within 300 m of this one's gate.</summary>
    private bool GateAreaBusy(Flight f) => f.Spot is { } sp && Flights.Any(o => o != f && !o.Done && o.OnGround
        && o.Phase is "pushback" or "engine start" or "taxi" or "taxi in" && (o.Pos - sp.P).Length < 300);

    internal bool PushbackClear(Flight f)
    {
        var s = f.Spot;
        if (s is null) return true;
        // Two pushes starting together that would end facing each other (agreed 27 Dec, KATL: DAL1906 off E30 and FFT3215 off
        // E2 pushed in the same second and met nose to nose): the second waits until the first has gone (pushed and
        // taxiing away, or 150 m off).
        foreach (var o in Flights)
        {
            if (o == f || o.Done || !o.OnGround || o.Phase is not ("pushback" or "engine start") || double.IsNaN(o.PushEndHdg)) continue;
            if ((o.PushEnd - s.P).Length > 250) continue;
            var myEnd = s.P - V2.FromBearing(s.Heading) * Math.Max(30, f.P.LengthM);
            var toMe = myEnd - o.PushEnd;
            if (toMe.Length < 150 && (toMe.Length < 30 || V2.Dot(V2.FromBearing(o.PushEndHdg), toMe.Unit) > 0.5))
            {
                if (f.PushHoldNote != o.Callsign) { f.PushHoldNote = o.Callsign; if (double.IsNaN(f.PushHoldStart)) f.PushHoldStart = Time; Log($"{f.Callsign}: push held — {o.Callsign} is pushing back nearby, it would end facing it"); }
                return false;
            }
        }
        var behind = s.P - V2.FromBearing(s.Heading) * Math.Max(30, f.P.LengthM);
        if (Flights.Any(o => o != f && o.OnGround && !o.Done && o.Phase is "pushback" or "taxi" or "taxi in" && (o.Pos - behind).Length < 90)) return false;
        // Nobody about to pass through where the push goes (test airport, 16 Nov: DAL2568 pushed 126 m back out of A1
        // while UAL2601 taxied in behind it to A4 and came within 4 m): the push's whole way, against where each moving
        // aircraft will be along its own path over the next 400 m.
        if (f.Rwy is not null)
        {
            _pushPlanner ??= new PushbackPlanner(Apt);
            var ph = PickRunwayEntry(f.Rwy, out _, s.P);
            var plan = _pushPlanner.Plan(s, f.P, ph, FlowAgainst, PushRouteLen(f, ph));
            var pg = new PathGeom(plan.Points, _ => plan.Radius, 0.5);
            var pushPts = new List<V2>();
            for (var d = 0.0; d <= pg.Length; d += 10) pushPts.Add(pg.At(d).p);
            pushPts.Add(pg.At(pg.Length).p);
            if (PushWayHeld(f, plan, ph, pushPts, pg.Length)) return false;
            // Nor the user taxiing through it, or sitting in it (user, 16 Nov: give way on the ground — LAIA's push
            // waits for the user, as ground control would hold it).
            if (UserOnGround && UserPos is { } up)
            {
                var ufwd = V2.FromBearing(UserTrack);
                var ums = Math.Max(UserGs, 0) * 0.5144;
                for (var t = 0.0; t <= 30; t += 2)
                {
                    var q = up + ufwd * (ums * t);
                    if (pushPts.Any(pp => (pp - q).Length < 45)) return false;
                    if (ums < 0.5) break;
                }
            }
            // Arrivals on their way in look further ahead — the rest of their way to the gate (user, 16 Dec, KLAX: AAL27 pushed
            // into the lane AAL2690 was taxiing into for Gate 151 and the two ended nose to nose; "could LAIA hold the one
            // aircraft short of the alley if it knew it was gonna push someone back?"). Whoever would wait less goes first:
            // a push already held three minutes or more looks only 400 m ahead, and the arrival holds short instead.
            if (double.IsNaN(f.PushHeldSince)) f.PushHeldSince = Time;
            var longWait = Time - f.PushHeldSince > 180;
            foreach (var o in Flights)
            {
                if (o == f || o.Done || !o.OnGround || o.Path is null || !(o.Phase is "pushback" or "taxi" or "taxi in" or "landing roll")) continue;
                // Waiting for this one — or stuck, unless it's stuck right where the push goes (agreed 27 Dec, KATL: AAL2005
                // pushed into DAL836, stuck in the T alley after a standoff).
                if (o.BlockedBy == f || (o.Gs < 0.5 && o.StuckFor > 60 && !pushPts.Any(pp => (pp - o.Pos).Length < 60))) continue;
                // An arrival bound for a gate near this one (the same gate area) is looked at however far away it still is, along
                // the rest of its way (agreed 27 Dec, KATL: DAL836 pushed from T3 while DAL3157, more than 2.5 km off, taxied in to
                // T7 through the same dead-end alley; they met nose to nose).
                var sameArea = o.Kind == "arrival" && o.Spot is { } os && (os.P - s.P).Length < 300 && o.Phase is "taxi in" or "landing roll";
                if (!sameArea && (o.Pos - s.P).Length > 2500) continue;
                var look = sameArea ? o.Path.Length - o.S : o.Kind == "arrival" && !longWait ? Math.Min(2500, o.Path.Length - o.S) : 400;
                for (var d = 0.0; d <= look; d += 15)
                {
                    var q = o.Path.At(Math.Min(o.Path.Length, o.S + (o.Reverse ? -d : d))).p;
                    if (pushPts.Any(pp => (pp - q).Length < 45)) return false;
                }
            }
            // One about to taxi (starting engines after its own push) whose way out runs through where this push ends,
            // coming at its nose (agreed 26 Dec, KLAX: MSR984 was pushed into the lane ANA8407 was about to taxi along,
            // nose to nose): held until that one has gone by — at most 2 minutes, then it goes (and the ground rules
            // take it from there). Each hold is logged with how long it was.
            if (double.IsNaN(f.PushHoldStart) || Time - f.PushHoldStart <= 120)
            {
                var endH = V2.FromBearing(plan.EndHeading);
                foreach (var o in Flights)
                {
                    if (o == f || o.Done || !o.OnGround || o.Phase is not ("engine start" or "pushback") || o.TaxiRoute is not { Count: > 1 } tr) continue;
                    if ((o.Pos - plan.End).Length > 600) continue;
                    double run = 0;
                    for (var i = 0; i + 1 < tr.Count && run < 500; i++)
                    {
                        var a = Apt.Nodes[tr[i]]; var b = Apt.Nodes[tr[i + 1]];
                        run += (b - a).Length;
                        if (DistToSegment(plan.End, a, b) < 40 && V2.Dot((b - a).Unit, endH) < -0.5)
                        {
                            if (double.IsNaN(f.PushHoldStart)) f.PushHoldStart = Time;
                            if (f.PushHoldNote != o.Callsign) { f.PushHoldNote = o.Callsign; Log($"{f.Callsign}: push held — {o.Callsign} is about to taxi through where it would end, nose to nose"); }
                            return false;
                        }
                    }
                }
            }
            if (f.PushHoldNote is { } pn) { Log($"{f.Callsign}: push released after {Time - f.PushHoldStart:0} s (held for {pn})"); f.PushHoldNote = null; }
        }
        // Hold the push for an aircraft about to come into a gate next to this one (it would meet it head-on in the lane),
        // as ground control does: the inbound goes in first.
        return !Flights.Any(o => o != f && !o.Done && o.Kind == "arrival" && o.Phase is "taxi in" or "landing roll" && o.Spot is { } os
            && (os.P - s.P).Length < 150 && (o.Pos - s.P).Length < 900);
    }

    /// <summary>For the log: plans a pushback at every stand of this airport and summarises.</summary>
    public string PushbackSurvey()
    {
        if (DepRwy is null) SelectRunways(true);
        var hold = DepRwy is null ? -1 : PickRunwayEntry(DepRwy, out _);
        _pushPlanner ??= new PushbackPlanner(Apt);
        return _pushPlanner.Survey(Perf.Narrowbody, hold);
    }

    /// <summary>Where departures enter the runway: the connection nearest the threshold. Returns the hold node.</summary>
    /// <summary>
    /// Where departures enter the runway: the connection nearest the threshold on the aircraft's own side of the
    /// runway (never crossing the runway to line up from the far side), and one it can turn onto the runway from
    /// without a hairpin (not a high-speed exit used backwards). Returns the hold node.
    /// </summary>
    private int PickRunwayEntry(RunwayEnd rwy, out int entry, V2? from = null)
    {
        entry = -1;
        var links = Apt.RunwayLinks(rwy.Runway).Select(l => (l.on, l.off, along: rwy.Along(Apt.Nodes[l.on]))).ToList();
        if (links.Count == 0) return -1;
        var side = from is { } fp ? Math.Sign(rwy.Offset(fp)) : 0;
        bool SameSide((int on, int off, double along) l) => side == 0 || Math.Sign(rwy.Offset(Apt.Nodes[l.off])) == side;
        // Entering means driving off → on, then turning to the runway heading: more than ~120° is a hairpin.
        bool Turnable((int on, int off, double along) l) => V2.Dot((Apt.Nodes[l.on] - Apt.Nodes[l.off]).Unit, rwy.Dir) > -0.5;
        var near = links.Where(l => l.along > -80 && l.along < rwy.LengthM * 0.3)
            .OrderBy(l => SameSide(l) ? 0 : 1).ThenBy(l => Turnable(l) ? 0 : 1)
            .ThenBy(l => Math.Round(l.along / 60)).ThenByDescending(l => Apt.NodeHoldShort[l.off] ? 1 : 0).ToList();
        var pick = near.Count > 0 ? near[0] : links.OrderBy(l => Math.Abs(l.along)).First();
        entry = pick.on;
        return pick.off;
    }

    /// <summary>The length of the taxi route StartTaxiOut would take from a push end facing this way, on the way the nose
    /// points (the same search: nothing just behind, no doubling back from the first point, the same runways and costs) —
    /// null when there is none. The pushback planner judges each push by it.</summary>
    private Func<V2, double, int, double?> PushRouteLen(Flight f, int hold) => (end, hdg, endNode) =>
    {
        if (hold < 0) return null;
        var nose = V2.FromBearing(hdg);
        var from = TaxiStartNode(end, hdg, endNode);
        if (from < 0) return null;
        var behind = new HashSet<int>();
        for (var i = 0; i < Apt.TaxiPointCount; i++)
        {
            var v = Apt.Nodes[i] - end;
            if (v.Length < 40 && V2.Dot(v, nose) < -2 && i != from) behind.Add(i);
        }
        foreach (var e in Apt.Adj[from])
            // Close to the aircraft, nothing more than 90° off the nose (29 Dec flight tests: twelve taxi starts swung
            // 60–160° within 15 m — the route turned back at a point 15–50 m ahead, no room for that turn at walking pace).
            if (e.B != hold && V2.Dot((Apt.Nodes[e.B] - Apt.Nodes[from]).Unit, nose) < ((Apt.Nodes[from] - end).Length < 60 ? 0.0 : -0.5)) behind.Add(e.B);
        if (from == hold) return (Apt.Nodes[from] - end).Length;
        var cost = TaxiCost(f);
        var route = Apt.Route(from, hold, ActiveRunways(), behind, cost);
        if (route is null) return null;
        // The same check the taxi-out makes: a route that doubles back just ahead of the push's end is no way on (KATL
        // DAL2624: pushed facing north, then turned 146° within 15 m to go south).
        route = NoEarlyHairpin(route, end, nose, from, hold, behind, cost, out var hp);
        if (route is null || hp) return null;
        var len = (Apt.Nodes[from] - end).Length;
        for (var i = 1; i < route.Count; i++) len += (Apt.Nodes[route[i]] - Apt.Nodes[route[i - 1]]).Length;
        return len;
    };

    /// <summary>Where a taxi starts from a stopped aircraft: the given point if it isn't behind the nose, else the nearest taxi
    /// point ahead (within 90 m, within about 50° of the nose), else the given point or the nearest one.</summary>
    private int TaxiStartNode(V2 at, double hdg, int given)
    {
        var nose = V2.FromBearing(hdg);
        // Ahead within about 60° of the nose (or right under it): one ahead but well off to the side starts the taxi with a
        // sharp turn from a standstill (KATL DAL2624, 29 Dec: 146° in 10 s after its push).
        if (given >= 0 && ((Apt.Nodes[given] - at).Length < 6 || V2.Dot((Apt.Nodes[given] - at).Unit, nose) > 0.5)) return given;
        var from = -1; var bestD = double.MaxValue;
        for (var i = 0; i < Apt.TaxiPointCount; i++)
        {
            if (Apt.Adj[i].Count == 0) continue;
            var v = Apt.Nodes[i] - at; var d = v.Length;
            if (d < 3 || d > 90 || V2.Dot(v.Unit, nose) < 0.6) continue;
            if (d < bestD) { bestD = d; from = i; }
        }
        return from >= 0 ? from : given >= 0 ? given : Apt.NearestNode(at);
    }

    /// <summary>The route with no turn sharper than 100° in its first 80 m as flown from where the aircraft stands: such a
    /// point is left out and the route found again, up to 3 times. hairpin: one is still there (no other way).</summary>
    private List<int>? NoEarlyHairpin(List<int>? route, V2 start, V2 nose, int from, int hold, HashSet<int> behind, Func<int, int, double, double> opp, out bool hairpin)
    {
        hairpin = false;
        for (var tries = 0; route is not null && tries < 4; tries++)
        {
            var trimmed = route.SkipWhile(nd => V2.Dot(Apt.Nodes[nd] - start, nose) < 5).ToList();
            var p0 = new List<V2> { start }; p0.AddRange(trimmed.Select(nd => Apt.Nodes[nd]));
            var bad = -1; double run = 0;
            for (var k = 1; k + 1 < p0.Count && run < 80; k++)
            {
                run += (p0[k] - p0[k - 1]).Length;
                var a = p0[k] - p0[k - 1]; var b = p0[k + 1] - p0[k];
                if (a.Length < 1 || b.Length < 1) continue;
                if (Math.Abs(Geo2.Diff(a.Bearing, b.Bearing)) > 100 && trimmed[k] != hold) { bad = trimmed[k]; break; }
            }
            if (bad < 0) return route;
            if (tries == 3) break;
            behind.Add(bad);
            var again = Apt.Route(from, hold, ActiveRunways(), behind, opp);
            if (again is null) { behind.Remove(bad); break; }
            route = again;
        }
        hairpin = route is not null;
        return route;
    }

    private bool StartTaxiOut(Flight f)
    {
        var start = f.Pos;
        var from = TaxiStartNode(start, f.Heading, f.StartNode);
        if (f.HoldNode < 0 || from < 0) { Log($"{f.Callsign}: no taxi route to runway {f.Rwy?.Ident}"); return false; }
        // Carry on the way the nose points: don't plan back through the points just behind the aircraft.
        var nose = V2.FromBearing(f.Heading);
        var behind = new HashSet<int>();
        for (var i = 0; i < Apt.TaxiPointCount; i++)
        {
            var v = Apt.Nodes[i] - start;
            if (v.Length < 40 && V2.Dot(v, nose) < -2 && i != from) behind.Add(i);
        }
        // …and from the first taxi point, don't double straight back along the line the aircraft is on.
        foreach (var e in Apt.Adj[from])
            // Close to the aircraft, nothing more than 90° off the nose (29 Dec flight tests: twelve taxi starts swung
            // 60–160° within 15 m — the route turned back at a point 15–50 m ahead, no room for that turn at walking pace).
            if (e.B != f.HoldNode && V2.Dot((Apt.Nodes[e.B] - Apt.Nodes[from]).Unit, nose) < ((Apt.Nodes[from] - start).Length < 60 ? 0.0 : -0.5)) behind.Add(e.B);
        var opp = TaxiCost(f);
        var route = Apt.Route(from, f.HoldNode, ActiveRunways(), behind, opp);
        // No hairpin in the first 80 m of the path as flown (29 Dec flight tests, with the new detail: DAL2624 and eleven
        // others turned 60–160° 10–100 m into their taxi — the path itself doubled back at a point just ahead).
        route = NoEarlyHairpin(route, start, nose, from, f.HoldNode, behind, opp, out _);
        if (route is null)
        {
            route = Apt.Route(from, f.HoldNode, ActiveRunways(), null, opp);
            if (route is not null) Log($"{f.Callsign}: no way on to runway {f.Rwy?.Ident} the way its nose points (facing {f.Heading:000}°) — its taxi starts by turning back");
        }
        if (route is null) { Log($"{f.Callsign}: no taxi route to runway {f.Rwy!.Ident}"); return false; }
        // Stop at the painted hold-short line, not at the edge of the runway.
        var holdIndex = HoldShortIndex(route, route.Count - 1, f.Rwy!);
        f.LineupNodes = route.Skip(holdIndex + 1).ToList();
        route = route.Take(holdIndex + 1).ToList();
        // Don't drive backwards to a node that's behind the aircraft after pushback.
        var fwd = V2.FromBearing(f.Heading);
        while (route.Count > 1 && V2.Dot(Apt.Nodes[route[0]] - start, fwd) < 5) route.RemoveAt(0);
        var pts = new List<V2> { start };
        pts.AddRange(route.Select(n => Apt.Nodes[n]));
        SetGroundPath(f, pts, route, 1);
        f.Reverse = false;
        f.MaxKt = f.P.Heavy ? 16 : 20;
        f.SetPhase("taxi", Time);
        return true;
    }

    /// <summary>
    /// Index in the route where an aircraft should hold short of the runway reached after route[last]:
    /// the nearest marked hold-short point within 200 m, otherwise the first point at least 75 m from the centreline.
    /// </summary>
    private int HoldShortIndex(List<int> route, int last, RunwayEnd rwy)
    {
        double dist = 0;
        for (var k = last; k >= 0; k--)
        {
            if (k < last) dist += (Apt.Nodes[route[k]] - Apt.Nodes[route[k + 1]]).Length;
            if (dist > 200) break;
            if (Apt.NodeHoldShort[route[k]] && Apt.NodeRunway[route[k]] < 0) return k;
        }
        var minOff = rwy.WidthM / 2 + 55;
        for (var k = last; k >= 0; k--)
            if (Math.Abs(OffsetFrom(rwy.Runway, Apt.Nodes[route[k]])) >= minOff) return k;
        return last;
    }

    private double OffsetFrom(int runway, V2 p)
    {
        var e = Apt.Ends.First(x => x.Runway == runway);
        return e.Offset(p);
    }

    private HashSet<int> ActiveRunways()
    {
        var set = new HashSet<int>();
        foreach (var e in ArrRwys) set.Add(e.Runway);
        foreach (var e in DepRwys) set.Add(e.Runway);
        if (ArrRwy is not null) set.Add(ArrRwy.Runway);
        if (DepRwy is not null) set.Add(DepRwy.Runway);
        return set;
    }

    /// <summary>
    /// A ground path from a standing start begins the way the nose points (29 Dec flight tests: 18 "turned 60–175° in 10 s
    /// moving under 15 m" — after a push, at a line-up after holding short, at the start of a taxi-in: the path's first leg
    /// pointed elsewhere, so the aircraft swung round almost on the spot before rolling): when the first leg is more than
    /// 30° off the nose, a short straight along the nose comes first (about half the turn radius), so the turn is flown
    /// as a curve. Not for one pushed tail-first. LeadInAdded says how many points were put in front.
    /// </summary>
    private List<V2> LeadIn(Flight f, List<V2> pts, double turnR)
    {
        LeadInAdded = 0;
        if (pts.Count < 2 || f.Reverse) return pts;
        var first = pts[1] - pts[0];
        if (first.Length < 1) return pts;
        var off = Math.Abs(Geo2.Diff(first.Bearing, f.Heading));
        if (off <= 30 || off > 150) return pts;
        var lead = pts[0] + V2.FromBearing(f.Heading) * Math.Clamp(turnR * 0.5, 12, 25);
        LeadInAdded = 1;
        var res = new List<V2> { pts[0], lead };
        res.AddRange(pts.Skip(1));
        return res;
    }
    private int LeadInAdded;

    /// <summary>Builds a taxi path and its runway-crossing stops. route[i] is the node at pts[i + offset].</summary>
    private void SetGroundPath(Flight f, List<V2> pts, List<int>? route, int offset, double radius = 40)
    {
        // Taxi turns sized for the aircraft (about 1.1 × wingspan, 30–60 m) and eased in and out, as pilots steer.
        var turnR = Math.Clamp(Math.Max(radius * 0.75, f.P.SpanM * 1.1), 30, 60);
        f.Path = new PathGeom(pts, _ => turnR, 1.0, ease: true);
        f.S = 0;
        f.Stops.Clear();
        f.TaxiRoute = route is null ? null : new List<int>(route);
        if (route is null) return;
        for (var i = 0; i + 1 < route.Count; i++)
        {
            var a = route[i]; var b = route[i + 1];
            if (Apt.NodeRunway[a] >= 0 || Apt.NodeRunway[b] < 0) continue;
            var r = Apt.NodeRunway[b];
            var j = i + 1;
            while (j < route.Count && Apt.NodeRunway[route[j]] == r) j++;
            if (j >= route.Count) continue; // the route ends on that runway (a departure entering it): handled by line-up
            var hi = HoldShortIndex(route, i, Apt.Ends.First(x => x.Runway == r));
            var stopS = f.Path.PointS[hi + offset];
            var exitS = f.Path.PointS[j + offset] + 10;
            f.Stops.Add(new Stop { S = Math.Max(0, stopS - 2), Runway = r, ExitS = exitS });
        }
    }

    /// <summary>
    /// Seconds before this departure may start its roll, behind the previous departure from the same runway:
    /// wake turbulence time by CWT category (7110.65 3-9-6), and radar separation once airborne — 1 nm when the
    /// two courses diverge by 15° or more right after takeoff (5-8-3), else 3 nm.
    /// </summary>
    private double WakeRemaining(Flight f, bool plan = true) => Math.Max(SameRunwayWake(f, plan), OtherRunwayWake(f));

    /// <summary>
    /// Wake time behind a heavy, B757 or super on another runway (seconds still to wait): one departing a close parallel
    /// less than 2,500 ft away — one runway for wake (7110.65 3-9-6 f) — or departing a crossing runway (3-9-8: projected
    /// flight paths cross), counted from its lift-off; and one that landed on a crossing runway whose airborne path this
    /// departure will fly through (the intersection short of its touchdown), counted from its touchdown — 2 minutes (3).
    /// </summary>
    internal double OtherRunwayWake(Flight f)
    {
        if (f.Rwy is not { } d) return 0;
        var wait = 0.0;
        foreach (var e in Apt.Ends)
        {
            if (e.Runway == d.Runway) continue;
            var close = CloseParallel(d, e);
            var x = close ? null : Crossing(d, e);
            if (!close && x is null) continue;
            if (_lastDep.GetValueOrDefault(e.Runway) is { Done: false } l && l.Rwy?.Runway == e.Runway && Cwt.DepartureSeconds(l.Wake, f.Wake) is > 0 and var secs)
            {
                if (l.OnGround && l.Phase is "takeoff roll" or "lined up")
                {
                    var acc = Math.Max(0.5, l.P.RollAccel * 0.5144);
                    var toLift = Math.Max(0, ((l.P.Vr + 7) * 0.5144 - l.Gs * 0.5144) / acc) + (l.Phase == "takeoff roll" ? 0 : 10);
                    wait = Math.Max(wait, toLift + secs);
                }
                else if (!l.OnGround && !double.IsNaN(l.LiftoffTime)) wait = Math.Max(wait, secs - (Time - l.LiftoffTime));
            }
            if (x is { } xx && _lastLanding.TryGetValue(e.Runway, out var ll) && ll.f.Rwy is { } le && Cwt.DepartureSeconds(ll.f.Wake, f.Wake) is > 0 and var s2)
            {
                var alongOnArr = le == e ? xx.alongB : e.LengthM - xx.alongB;
                if (alongOnArr < 450) wait = Math.Max(wait, s2 - (Time - ll.t));
            }
        }
        return Math.Max(0, wait);
    }

    /// <summary>For the tests: the last departure from its runway.</summary>
    internal void NoteDeparture(Flight f) { if (f.Rwy is not null) _lastDep[f.Rwy.Runway] = f; }
    internal double SameRunwayWakeForTest(Flight f) => SameRunwayWake(f, false);

    /// <summary>
    /// Behind the last departure from this runway — and from a parallel going the same way (user, 8 Dec, KSEA: ASA378
    /// off 16C and SWA4519 off 16L, about 800 ft apart, took off 4 s apart and came within 0.6 nm): a close parallel
    /// (centrelines under 2,500 ft apart) is one runway for departures (7110.65 3-9-6 f, 5-8-3), everything below
    /// applies to it as to the same runway; a wider parallel may go at the same time only when the two courses diverge
    /// by 15° or more right after take-off (5-8-3), else the radar spacing below applies.
    /// </summary>
    private double SameRunwayWake(Flight f, bool plan)
    {
        if (f.Rwy is not { } d) return 0;
        var wait = LeaderWait(f, _lastDep.GetValueOrDefault(d.Runway), plan, 0);
        foreach (var e in Apt.Ends)
        {
            if (e.Runway == d.Runway || Math.Abs(Geo2.Diff(e.Heading, d.Heading)) >= 15) continue;
            var off = Math.Abs(d.Offset(e.Threshold));
            if (off > 2 * Geo2.MPerNm) continue;
            // Its last one airborne, and one rolling on it now (listed as departed only at lift-off).
            var how = CloseParallel(d, e) ? 1 : 2;
            foreach (var l in Flights.Where(o => !o.Done && o.Rwy?.Runway == e.Runway && o.OnGround && o.Phase == "takeoff roll")
                         .Append(_lastDep.GetValueOrDefault(e.Runway)))
            {
                if (l?.Rwy is null || l.Rwy.Runway != e.Runway || Math.Abs(Geo2.Diff(l.Rwy.Heading, d.Heading)) >= 15) continue;
                wait = Math.Max(wait, LeaderWait(f, l, plan, how));
            }
        }
        return wait;
    }

    /// <summary>The wait behind one leader: same runway (0), a close parallel (1, as the same runway), a wider parallel (2,
    /// radar spacing only unless the courses diverge by 15°).</summary>
    private double LeaderWait(Flight f, Flight? l, bool plan, int how)
    {
        if (l is null || l.Done || l.Rwy is null || f.Rwy is null || l == f) return 0;
        if (how == 0 && l.Rwy.Runway != f.Rwy.Runway) return 0;
        if (l.OnGround && how != 0 && l.Phase != "takeoff roll") return 0;
        if (l.OnGround)
        {
            // Still rolling: the time until it lifts off, then the wake time behind it from then (CYYZ, 17 Nov: WJA669
            // lined up behind ITY651's roll counting 30 s, waited the heavy's 2 minutes on the runway, and WJA660 had
            // to go around).
            if (how == 2)
            {
                if (plan) EnsureDeparturePlan(f);
                EnsureDeparturePlan(l);
                if (!double.IsNaN(l.DepCourse) && !double.IsNaN(f.DepCourse) && Math.Abs(Geo2.Diff(l.DepCourse, f.DepCourse)) >= 15) return 0;
            }
            var acc = Math.Max(0.5, l.P.RollAccel * 0.5144);
            var vLift = (l.P.Vr + 7) * 0.5144;
            var toLift = Math.Max(0, (vLift - l.Gs * 0.5144) / acc) + (l.Phase == "takeoff roll" ? 0 : 10);
            return Math.Max(30, toLift + (how == 2 ? 0 : Cwt.DepartureSeconds(l.Wake, f.Wake)));
        }
        var since = Time - l.LiftoffTime;
        var wake = how == 2 ? 0 : Cwt.DepartureSeconds(l.Wake, f.Wake) - since;
        if (plan) EnsureDeparturePlan(f);
        var diverging = !double.IsNaN(l.DepCourse) && !double.IsNaN(f.DepCourse) && Math.Abs(Geo2.Diff(l.DepCourse, f.DepCourse)) >= 15;
        if (how == 2 && diverging) return 0;
        // The follower gets airborne about 35 s after starting its roll, by when the leader has gained more distance.
        var needNm = diverging ? 0.4 : 2.0;
        var ahead = (l.Pos - f.Pos).Length / Geo2.MPerNm;
        var radar = ahead >= needNm ? 0 : (needNm - ahead) / Math.Max(2, l.Gs / 3600.0);
        if (how == 2) return Math.Max(0, radar);
        // Same runway (7110.65 3-9-6): the leader airborne and 6,000 ft down the runway, or past its end, or turned away
        // from it — and once it has, that's done with: where it goes next doesn't put it back (7 Dec, KMSP: EDV4906 on
        // TOTTZ1 turned back past the field, was never "6,000 ft down" again, and DAL2612 sat lined up 4½ minutes until
        // SCX392 had to go around). A close parallel's leader is measured along this runway.
        if (!l.DepClear && !l.OnGround)
        {
            var down0 = f.Rwy.Along(l.Pos) - f.Rwy.Along(f.Pos);
            if (down0 >= 1829 || f.Rwy.Along(l.Pos) > f.Rwy.LengthM || Math.Abs(Geo2.Diff(l.Heading, f.Rwy.Heading)) > 45) l.DepClear = true;
        }
        var runway = l.DepClear ? 0 : 5;
        return Math.Max(0, Math.Max(wake, Math.Max(radar, runway)));
    }

    private readonly Dictionary<int, Flight> _lastDep = new();
    private readonly Dictionary<(RunwayEnd, bool), double> _rot = new();
    private readonly Dictionary<RunwayEnd, double> _rotSeen = new();
    /// <summary>
    /// Speeds a landing aircraft turns off at (m/s): about 45 kt onto a high-speed (rapid exit) taxiway — designed for
    /// 50 kt wet (ICAO Annex 14 3.8.15, code 3–4) and up to 60 kt dry; crews typically enter at 40–60 kt and slow on
    /// it — and about 20 kt onto a 90° one. The exit's own curve still limits the speed (scenery arcs can be tight).
    /// </summary>
    private const double ExitSpeedFast = 25, ExitSpeedSquare = 10;

    /// <summary>
    /// Seconds a landing aircraft occupies this runway: braking at about 2 m/s² from touchdown (~400 m in) to the
    /// first usable exit, the roll to it and clearing the runway — so a long rollout to a far exit (Orlando 36L)
    /// gets more room than the 50 s of a runway with a high-speed exit in the right place.
    /// </summary>
    private double RunwayOccupancy(RunwayEnd rwy, Perf p)
    {
        var key = (rwy, p.Heavy);
        if (_rot.TryGetValue(key, out var t)) return t;
        var v0 = (p.Vapp - 5) * Kt;
        double Needed(double dot) { var vx = dot > 0.5 ? ExitSpeedFast : ExitSpeedSquare; return 500 + Math.Max(250, (v0 * v0 - vx * vx) / (2 * 2.4)); }
        var links = Apt.HasGround ? Apt.RunwayLinks(rwy.Runway)
            .Select(l => (along: rwy.Along(Apt.Nodes[l.on]), dot: V2.Dot((Apt.Nodes[l.off] - Apt.Nodes[l.on]).Unit, rwy.Dir)))
            .Where(l => l.dot > -0.2 && l.along < rwy.LengthM + 30).ToList() : new();
        var exit = links.Where(l => l.along >= Needed(l.dot)).OrderBy(l => l.along).Select(l => ((double, double)?)(l.along, l.dot)).FirstOrDefault();
        if (exit is not { } x) t = 50;
        else
        {
            var vx = x.Item2 > 0.5 ? ExitSpeedFast : ExitSpeedSquare;
            var brake = (v0 - vx) / 2.0;                                     // seconds braking
            var brakeDist = (v0 * v0 - vx * vx) / (2 * 2.0);
            var roll = Math.Max(0, x.Item1 - 400 - brakeDist) / vx;          // rolling on to the exit
            t = 3 + brake + roll + (x.Item2 > 0.5 ? 8 : 14);                 // touchdown, braking, roll, turning off
        }
        t = Math.Clamp(t, 40, 120);
        _rot[key] = t;
        return t;
    }

    /// <summary>
    /// The departure release (as a tower asks departure control before a take-off): no take-off into an arrival being
    /// vectored across the way out, when the climb couldn't be stopped below it. Departure control never levels a
    /// departure lower than 2,000 ft above the field, so at a high field with arrivals vectored low (CYYC, 14 Nov:
    /// field 3,557 ft, arrivals at 6,500 ft, departures off 17R came within 2.6–2.9 nm and 900 ft of them four times)
    /// the only way to keep them apart is to wait. The first 3½ minutes of the departure (line-up, roll, climb at
    /// about 2,500 ft/min along its route) are checked against each vectored arrival along its own path; at most 4
    /// minutes' wait, then it goes (logged).
    /// </summary>
    private bool Released(Flight f)
    {
        if (f.ReleaseWaitFor == "" || f.DepPlan is not { Count: > 0 } plan || f.Rwy is not { } rwy) return true;
        var pts = new List<V2> { rwy.Threshold + rwy.Dir * Math.Max(0, rwy.Along(f.Pos)) };
        pts.AddRange(plan.Select(p => p.P));
        V2 At(double dist)
        {
            for (var i = 1; i < pts.Count; i++)
            {
                var seg = (pts[i] - pts[i - 1]).Length;
                if (dist <= seg) return pts[i - 1] + (pts[i] - pts[i - 1]).Unit * dist;
                dist -= seg;
            }
            return pts[^1];
        }
        var floorLevel = Apt.ElevationFt + 2000;
        string? blocker = null;
        foreach (var a in Flights)
        {
            if (a.Kind != "arrival" || a.OnGround || a.Done || a.Path is null || a.Phase is "flare" or "landing roll" or "final" or "approach" or "go-around") continue;
            if ((a.Pos - f.Pos).Length > 20 * Geo2.MPerNm) continue;
            for (var t = 0.0; t <= 210; t += 15)
            {
                var air = Math.Max(0, t - 65);                       // line-up and take-off roll first
                var dist = 1500 + air * 170 * Geo2.MpsPerKt;
                var dAlt = rwy.ElevationFt + air * 2500 / 60;
                if (air <= 0) continue;
                var ap = a.Path.At(Math.Min(a.Path.Length, a.S + a.Gs * 0.5144 * t)).p;
                var aAlt = a.AltFt + Math.Min(0, a.Vs) * t / 60;
                if ((At(dist) - ap).Length < 3.5 * Geo2.MPerNm && Math.Abs(dAlt - aAlt) < 1000
                    && Math.Floor((aAlt - 1000) / 1000) * 1000 < floorLevel) { blocker = $"{a.Callsign} ({aAlt:N0} ft)"; break; }
            }
            if (blocker is not null) break;
        }
        if (blocker is null)
        {
            if (!double.IsNaN(f.ReleaseWaitSince)) Log($"{f.Callsign}: released after {(Time - f.ReleaseWaitSince) / 60:0.0} min");
            f.ReleaseWaitSince = double.NaN; f.ReleaseWaitFor = null;
            return true;
        }
        if (double.IsNaN(f.ReleaseWaitSince))
        {
            f.ReleaseWaitSince = Time;
            Log($"{f.Callsign}: waiting for its release at runway {rwy.Ident}: {blocker} being vectored across the way out, too low to climb under");
        }
        f.ReleaseWaitFor = blocker;
        if (Time - f.ReleaseWaitSince > 240)
        {
            Log($"{f.Callsign}: released after 4 min, {blocker} still near the way out");
            f.ReleaseWaitSince = double.NaN; f.ReleaseWaitFor = "";
            return true;
        }
        return false;
    }

    /// <summary>
    /// The tower has runway safety logic (ASDE-X or ASSC): line up and wait is allowed while another aircraft is cleared
    /// to land on the runway (7110.65 3-9-4 c), except when the ceiling is below 800 ft or the visibility below 2 miles.
    /// </summary>
    public bool SafetyLogic;
    /// <summary>Ceiling below 800 ft or visibility below 2 miles (the METAR): no line up and wait with landing traffic.</summary>
    public bool LowWeather;
    /// <summary>The METAR's lowest broken/overcast base (ft above the field) and temperature (°C); NaN when unknown.</summary>
    public double CloudBaseFt = double.NaN, SurfaceTempC = double.NaN;
    /// <summary>For tests: the time of day used for night lighting (else the real clock, as the sim's sky).</summary>
    public DateTime? LightClock { get; set; }

    /// <summary>The sun's elevation at the airport now (degrees).</summary>
    public double SunElevationDeg()
    {
        var t = LightClock ?? DateTime.UtcNow;
        var d = t.DayOfYear + (t.Hour + t.Minute / 60.0) / 24.0;
        var decl = -23.44 * Math.Cos(2 * Math.PI / 365 * (d + 10));
        var hourAngle = ((t.Hour + t.Minute / 60.0) * 15 + Apt.Data.Lon - 180);
        double R(double x) => x * Math.PI / 180;
        var sin = Math.Sin(R(Apt.Data.Lat)) * Math.Sin(R(decl)) + Math.Cos(R(Apt.Data.Lat)) * Math.Cos(R(decl)) * Math.Cos(R(hourAngle));
        return Math.Asin(Math.Clamp(sin, -1, 1)) * 180 / Math.PI;
    }

    private double _sunAt = double.NegativeInfinity; private bool _dark;
    /// <summary>Dark enough for night lighting (the sun more than 3° below the horizon), checked once a minute.</summary>
    public bool Dark { get { if (Time - _sunAt > 60 || LightClock is not null) { _sunAt = Time; _dark = SunElevationDeg() < -3; } return _dark; } }

    /// <summary>
    /// The lights shown in the sim (user, 24 Nov): parked aircraft are dark unless crewed — for 10 minutes after arriving,
    /// and from 30 minutes before push-back; all exterior lights while crossing a runway (AIM 4-3-23); wing (ice
    /// inspection) lights taxiing at night, and in the air in cloud near freezing (from the METAR's lowest broken or
    /// overcast base to 5,000 ft above it, colder than +5 °C there at 2 °C a thousand feet).
    /// </summary>
    public int ShownLights(Flight f)
    {
        var l = f.Lights;
        if (f.Phase == "parked")
        {
            var crewed = (!double.IsNaN(f.ArrivedAt) && Time - f.ArrivedAt < 600) || (!double.IsNaN(f.PushAt) && f.PushAt - Time < 1800);
            return crewed ? Nav | Logo | Cabin : 0;
        }
        if (f.OnGround && f.OnRunway >= 0 && f.Phase is "taxi" or "taxi in" or "holding short") l |= Strobes | Landing | Taxi;
        if (f.OnGround && Dark && f.Phase is "taxi" or "taxi in" or "pushback" or "holding short" or "lining up" or "lined up" or "takeoff roll" or "landing roll") l |= Wing;
        if (!f.OnGround && !double.IsNaN(CloudBaseFt) && !double.IsNaN(SurfaceTempC))
        {
            var agl = f.AltFt - Apt.ElevationFt;
            var temp = SurfaceTempC - 2 * agl / 1000;
            if (agl >= CloudBaseFt && agl <= CloudBaseFt + 5000 && temp <= 5) l |= Wing;
        }
        return l;
    }

    /// <summary>
    /// An aircraft on the runway a departure may line up and wait behind (7110.65 3-9-4; user, 16 Nov: "any method to help
    /// cut down that time while preserving realism"): a departure ahead already on its take-off roll, or — with runway
    /// safety logic, in fair weather — a landing aircraft rolling out ahead of the entry point, the same way.
    /// </summary>
    private bool MayLineUpBehind(Flight o, Flight f)
    {
        if (o.Rwy is not { } or || f.Rwy is not { } fr || or.Runway != fr.Runway || Math.Abs(Geo2.Diff(or.Heading, fr.Heading)) > 90) return false;
        var entry = f.EntryNode >= 0 ? fr.Along(Apt.Nodes[f.EntryNode]) : 0;
        var ahead = fr.Along(o.Pos) > entry + 300;
        if (o.Kind == "departure" && o.OnGround && o.Phase == "takeoff roll") return ahead;
        if (o.Kind == "arrival" && o.OnGround && o.Phase == "landing roll") return ahead && SafetyLogic && !LowWeather;
        return false;
    }

    /// <summary>
    /// Seconds from starting its roll until a departure is airborne and 6,000 ft down the runway — when the next arrival
    /// may cross the threshold behind it (7110.65 3-10-3, category III) — from where it lines up.
    /// </summary>
    private double TimeToClearForArrival(Flight f)
    {
        var rwy = f.Rwy!;
        var start = f.Phase is "lined up" or "takeoff roll" ? rwy.Along(f.Pos) : f.EntryNode >= 0 ? Math.Max(0, rwy.Along(Apt.Nodes[f.EntryNode])) : 0;
        var a = Math.Max(0.5, f.P.RollAccel * 0.5144);
        var liftoff = (f.P.Vr + 7) * 0.5144;
        var dLift = liftoff * liftoff / (2 * a);
        return RollTime(f, Math.Max(dLift, 1829 - start));
    }

    /// <summary>Seconds to line up from where it waits: to the hold line, onto the centreline and 90 m along, at about
    /// 4 m/s, and the few seconds the crew takes before the roll.</summary>
    private double LineUpSec(Flight f)
    {
        var rwy = f.Rwy!;
        var hold = f.HoldNode >= 0 ? Apt.Nodes[f.HoldNode] : f.Pos;
        var e = f.EntryNode >= 0 ? Apt.Nodes[f.EntryNode] : rwy.Threshold;
        var onCl = rwy.Threshold + rwy.Dir * Math.Max(rwy.Along(e), 20);
        return ((f.Pos - hold).Length + (hold - onCl).Length + 90) / 4.0 + 7;
    }

    /// <summary>An arrival still coming in the opposite way (on this runway or a parallel, within 30° of the reciprocal)
    /// within 30 nm: no departure lines up facing it — whoever puts it on the runway (1 Dec, KSNA: DAL2006, a neighbour
    /// field's departure that appears lined up, was put on 20R facing SWA3359 landing 02L 9 nm out; it went around).</summary>
    private Flight? OppositeArrival(RunwayEnd rwy) =>
        Flights.FirstOrDefault(a => a.Kind == "arrival" && !a.Done && !a.OnGround && a.Rwy is { } ar && Math.Abs(Geo2.Diff(ar.Heading, rwy.Heading)) > 150
            && (a.ThrS - a.S) < 30 * Geo2.MPerNm);

    private bool LineUpAllowed(Flight f)
    {
        var r = f.Rwy!.Runway;
        // First come, first served at the runway (user, 19 Nov: "it seemed to have no rhyme or reason who got lined up
        // next"): not while another departure for this runway has been holding short longer — unless that one is
        // waiting for its release (a departure route blocked), when the next may go.
        var first = Flights.Where(o => o.Kind == "departure" && !o.Done && o.Phase == "holding short" && o.Rwy?.Runway == r
                && double.IsNaN(o.ReleaseWaitSince))
            .OrderBy(o => o.PhaseTime).FirstOrDefault();
        if (first is not null && first != f && first.PhaseTime < f.PhaseTime - 0.5) { f.HoldWhy = $"{first.Callsign} is first in line"; return false; }
        // The user is in that line too (user, 13 Dec, KSEA): holding short of this runway since before this one got there.
        if (UserFirstAt(r, f.PhaseTime)) { f.HoldWhy = "your aircraft is first in line"; return false; }
        // Line up and wait behind a take-off roll, or behind a landing rolling out (safety logic, fair weather).
        var behind = Flights.Where(o => o != f && !o.Done && (o.Reserve == r || (o.OnRunway == r && !(o.Kind == "departure" && !o.OnGround)))).ToList();
        if (UserOnRunway(r)) { f.HoldWhy = "your aircraft on the runway"; return false; }
        if (GoAroundAhead(f) is { } ga) { f.HoldWhy = $"{ga.Callsign} going around over the runway"; return false; }
        if (behind.FirstOrDefault(o => !MayLineUpBehind(o, f)) is { } bo) { f.HoldWhy = $"{bo.Callsign} on the runway"; return false; }
        // Crossings are part of the runway's sequence (user, 6 Dec, KMSP: SCX1949 held short of 30L for 11 minutes
        // "letting SCX568 cross" while SCX568 waited at the hold line for a gap in the arrivals — each waiting for the
        // other). The order now is the controller's: the arrival lands, the departure lines up and waits, the crossers go
        // across behind the landing once it's past them, then the departure takes off. So aircraft waiting to cross
        // don't keep the departure off the runway; they add their crossing time to the gap it needs.
        // During a runway change, no departures the new way while arrivals still come in the old way (the opposite
        // direction) within 30 nm: the airport turns round once the last of them has landed.
        // Only the opposite way on this runway or a parallel (within 30° of the reciprocal): a crossing runway's
        // arrivals are the crossing rule's (20 Nov, KLAS landing 26L, departing 01R — 110° apart — every 01R departure
        // waited while any 26L arrival was within 30 nm).
        if (OppositeArrival(f.Rwy) is { } opp) { f.HoldWhy = $"{opp.Callsign} still landing the opposite way ({opp.Rwy!.Ident})"; return false; }
        if (!Released(f)) { f.HoldWhy = "waiting for its release (traffic on its departure route)"; return false; }
        // Only line up if the takeoff can follow without delaying the next arrival.
        var eta = ArrivalEta(r);
        // A close parallel (under 2,500 ft) where real traffic doesn't depart beside its arrivals: its arrivals count too.
        foreach (var cp in CloseParallels(f.Rwy))
            if (!DepArrTogether(f.Rwy, cp)) eta = Math.Min(eta, ArrivalEta(cp.Runway));
        // Lining up (its own way onto the centreline at about 4 m/s, and a few seconds before the roll), overlapping the
        // wait for a landing ahead to turn off or the wake behind a departure; then the roll until it's airborne and
        // 6,000 ft down the runway, before the next arrival crosses the threshold (3-10-3); and 10 s to spare.
        var rollOut = behind.Where(o => o.Kind == "arrival").Select(TimeToClear).DefaultIfEmpty(0).Max();
        // The pilot next to land here: more in hand (1 Jan, KRSW: SWA1283 went out with 103 s where 102 were needed, and he landed over it).
        var pilotNext = UserArr is { Rwy: { } pnr } pn && pnr.Runway == r && !double.IsNaN(pn.EtaSec) && pn.EtaSec <= eta + 1;
        var needed = Math.Max(Math.Max(LineUpSec(f), rollOut), WakeRemaining(f)) + TimeToClearForArrival(f) + (pilotNext ? 25 : 10);
        var crossers = CrossersWaiting(r).ToList();
        var crossSec = crossers.Select(c => CrossSec(c.f, c.st)).DefaultIfEmpty(0).Max();
        // Aircraft waiting to cross go before the departure when they can really go in this gap — nothing in their way
        // now, or only a landing that will have rolled past in time — and either the gap won't take both, or they were
        // at the hold line first (first come, first served). Not for a crosser stuck behind something that won't clear
        // in time (user, 13 Dec, KSEA: QXE2065 held 4 minutes "letting DAL1714 cross" while DAL1714 waited for a landing
        // that couldn't get off the runway — each waiting for the other).
        double ReadyIn((Flight f, Stop st) c)
        {
            var why = CrossingBlock(c.st, c.f);
            if (why is null) return 0;
            if (why.EndsWith(" on the runway") && Flights.FirstOrDefault(o => o.Callsign == why[..why.IndexOf(' ')] && o.Kind == "arrival" && o.Phase == "landing roll") is { } lander)
                return TimeToClear(lander);
            // The landing just turned off into its way on the far side, still moving: it'll be out of the way in about
            // half a minute (14 Dec test: DAL707 turned off right in front of SCX560, and DAL504 lined up meanwhile).
            if (why.EndsWith(" in the way on the far side") && Flights.FirstOrDefault(o => o.Callsign == why[..why.IndexOf(' ')]) is { Gs: > 3 } mover
                && mover.Phase is "landing roll" or "taxi in" or "taxi")
                return 30;
            return double.PositiveInfinity;
        }
        var canGo = crossers.Select(c => (c, t: ReadyIn(c))).Where(x => x.t + CrossSec(x.c.f, x.c.st) + 30 <= eta)
            .OrderBy(x => double.IsNaN(x.c.st.WaitSince) ? Time : x.c.st.WaitSince).Select(x => x.c).FirstOrDefault();
        // A crosser that has waited a minute and a half (through a landing and a departure, about) goes first now, even
        // behind a departure queue that was there before it (14 Dec test: SCX560 watched DAL504 and then DAL503 line up
        // and go ahead of it, one per gap).
        if (canGo.f is not null && (eta < needed + crossSec || (!double.IsNaN(canGo.st.WaitSince) && (canGo.st.WaitSince < f.PhaseTime || Time - canGo.st.WaitSince > 90))))
        { f.HoldWhy = $"letting {canGo.f.Callsign} cross"; return false; }
        if (eta < needed) { f.HoldWhy = $"an arrival {eta:0} s out (needs {needed:0} s)"; return false; }
        // Don't line up and wait on the runway while arrivals to a crossing runway keep the takeoff from happening:
        // only line up when the takeoff can follow the line-up (about 30 s later).
        if (!CrossingRunwayClearForTakeoff(f, extraSec: 30)) { f.HoldWhy = "arrivals to a crossing runway"; return false; }
        // With an arrival due it goes straight into its roll or not at all (user, 1 Jan: "did it really need to line up?"): what would keep it
        // standing on the runway — traffic its way out would meet, the pilot just off ahead of it — is asked here, not once it's out there.
        if (eta < needed + 90)
        {
            // The wake behind the one ahead, or a landing still rolling: waited for at the hold line, so that it lines up just in time to go.
            var stand = Math.Max(rollOut, WakeRemaining(f)) - LineUpSec(f);
            if (stand > 8) { f.HoldWhy = $"an arrival {eta:0} s out, and {stand:0} s to wait on the runway ({(rollOut >= WakeRemaining(f) ? "the landing ahead rolling out" : "spacing behind the departure ahead")})"; return false; }
            if (canGo.f is not null) { f.HoldWhy = $"letting {canGo.f.Callsign} cross first, an arrival {eta:0} s out"; return false; }
            if (UserJustOffAhead(f) is not null) { f.HoldWhy = $"{UserCallsign} (you), just off ahead of it"; return false; }
            if (DepartureConflict(f, rollingToo: true) is { } dcl) { f.HoldWhy = $"its way out would meet {dcl}'s, and an arrival {eta:0} s out"; return false; }
        }
        Log($"{f.Callsign}: lining up runway {f.Rwy.Ident} (next arrival {(double.IsInfinity(eta) ? "none" : eta.ToString("0") + " s")})");
        _lastLineUp[r] = Time;
        return true;
    }

    private readonly Dictionary<int, double> _lastLineUp = new();

    /// <summary>The runway the user is stopped at a hold line of, waiting to cross (-1: none), and since when.</summary>
    public int UserCrossRunway { get; private set; } = -1;
    public double UserCrossSince { get; private set; } = double.NaN;
    /// <summary>About how long the user takes to get across a runway from its hold line (a brisk crossing taxi).</summary>
    private const double UserCrossSec = 40;

    /// <summary>The user, waiting at a hold line of this runway, can cross now: no landing closer than the crossing takes
    /// (it crosses behind that one once it's past), none still rolling short of the user, no take-off roll short of the user.</summary>
    internal bool UserCrossReady(int runway)
    {
        if (UserCrossRunway != runway || double.IsNaN(UserCrossSince) || Time - UserCrossSince < 2 || UserPos is not { } u) return false;
        if (ArrivalEta(runway) < UserCrossSec + 15) return false;
        foreach (var o in Flights)
        {
            if (o.Done || o.Rwy?.Runway != runway || !o.OnGround) continue;
            if (o.Phase is "takeoff roll" or "landing roll" && o.Rwy.Along(o.Pos) < o.Rwy.Along(u) + 300) return false;
        }
        return true;
    }

    /// <summary>Aircraft stopped at a hold line of this runway, waiting to cross it.</summary>
    private IEnumerable<(Flight f, Stop st)> CrossersWaiting(int runway)
    {
        foreach (var o in Flights)
        {
            if (o.Done || !o.OnGround) continue;
            foreach (var st in o.Stops)
                if (st.Runway == runway && !st.Cleared && !double.IsNaN(st.WaitSince) && o.S >= st.S - 15) { yield return (o, st); break; }
        }
    }

    /// <summary>
    /// Seconds for an aircraft at (or rolling up to) a hold line to be across the runway and clear of it: a few seconds
    /// to get going, then accelerating at about 0.6 m/s² to a brisk crossing taxi (about 15 kt), to where it's clear.
    /// The old figure (all of the way at walking pace, 4 m/s) made a 150 m crossing need 70 s and more — longer than
    /// the gaps between arrivals left (6 Dec, KMSP 30L).
    /// </summary>
    internal static double CrossTime(double metres, double v0)
    {
        const double a = 0.6, vmax = 8;
        v0 = Math.Clamp(v0, 0, vmax);
        var tAcc = (vmax - v0) / a; var dAcc = (v0 + vmax) / 2 * tAcc;
        var t = metres <= dAcc ? (-v0 + Math.Sqrt(v0 * v0 + 2 * a * Math.Max(0, metres))) / a : tAcc + (metres - dAcc) / vmax;
        return t + (v0 < 1 ? 5 : 0);
    }

    private double CrossSec(Flight f, Stop st) =>
        f.Path is null ? 45 : CrossTime(Math.Max(0, st.ExitS + 20 - f.S), f.Gs * Kt);

    /// <summary>
    /// A departure lined up on the runway lets this crossing go first: the crossing and its take-off both fit before
    /// the next arrival, and the crosser was there (near enough) when it lined up, or it hasn't been waiting on the
    /// runway two minutes yet — a stream of new crossers doesn't keep it there for good.
    /// </summary>
    private bool DepartureYields(Flight dep, Flight f, Stop st)
    {
        if (dep.Phase != "lined up" || dep.Rwy is null) return false;
        var eta = ArrivalEta(dep.Rwy.Runway);
        if (eta < CrossSec(f, st) + TimeToClearForArrival(dep) + 10) return false;
        var waitingSince = double.IsNaN(st.WaitSince) ? Time : st.WaitSince;
        return Time - dep.PhaseTime < 120 || waitingSince < dep.PhaseTime + 15;
    }

    /// <summary>A departure already rolling past where this crossing is (300 m or more beyond it): the crossing can go
    /// behind it ("cross behind the departing traffic").</summary>
    /// <summary>Another aircraft crossing the same runway well apart from this one (300 m or more along it): both may
    /// cross at once, as controllers clear several crossings together (13 Dec).</summary>
    private bool CrossingElsewhere(Flight o, Flight f, Stop st, int runway)
    {
        if (!o.OnGround || o.Phase is not ("taxi" or "taxi in") || o.Kind == "arrival" && o.Phase == "landing roll") return false;
        if (f.Path is not { } path || Apt.Ends.FirstOrDefault(e => e.Runway == runway) is not { } rw) return false;
        var mine = rw.Along(path.At(st.S).p);
        return Math.Abs(rw.Along(o.Pos) - mine) > 300;
    }

    private bool PassedCrossing(Flight dep, Flight f, Stop st)
    {
        // A landing rolling out counts too, once it's 300 m past the crossing ("cross behind the landing traffic").
        if (dep.Phase is not ("takeoff roll" or "landing roll") || dep.Rwy is not { } rw || f.Path is not { } path) return false;
        var at = rw.Along(path.At(st.S).p);
        return rw.Along(dep.Pos) > at + 300;
    }

    /// <summary>
    /// A go-around still over or ahead of the departure runway, low (22 Nov, KJFK: DLH410 went around on 31L just as
    /// CPA831 lined up there; they came within 1.0 nm): no line-up or take-off until it has climbed through 3,000 ft
    /// above the field, or is more than 5 nm past the runway's end or 1.5 nm to either side of its line.
    /// </summary>
    private Flight? GoAroundAhead(Flight f)
    {
        var d = f.Rwy!;
        foreach (var o in Flights)
        {
            if (o.Done || o.OnGround || o.Phase != "go-around" || o == f) continue;
            if (o.AltFt - d.ElevationFt > 3000) continue;
            var along = d.Along(o.Pos); var off = Math.Abs(d.Offset(o.Pos));
            if (along > -2 * Geo2.MPerNm && along < d.LengthM + 5 * Geo2.MPerNm && off < 1.5 * Geo2.MPerNm) return o;
        }
        return null;
    }

    private bool TakeoffAllowed(Flight f)
    {
        var r = f.Rwy!.Runway;
        if (RunwayBusy(r, f)) return false;
        if (GoAroundAhead(f) is not null) return false;
        // Airborne and 6,000 ft down the runway before the next arrival crosses the threshold (3-10-3), a few seconds spare.
        if (ArrivalEta(r) < TimeToClearForArrival(f) + 5) return false;
        if (!CrossingRunwayClearForTakeoff(f)) return false;
        // Aircraft at the hold lines that can cross now go first; the take-off follows once they're across.
        if (f.Phase == "lined up" && CrossersWaiting(r).Any(c => CrossingBlock(c.st, c.f) is null)) return false;
        // …the user too, waiting at a hold line of this runway (agreed 26 Dec, KLAX: held short of 25R for 6 min 23 s while
        // six departures went — the user wasn't in the runway's sequence): the departure lined up holds in position and
        // the user crosses.
        if (f.Phase == "lined up" && UserCrossReady(r)) return false;
        if (WakeRemaining(f) > 0) return false;
        // The pilot just off this runway, or a close parallel, ahead of it (29 Dec flight test, KATL: DAL3193 rolled 50 s after
        // the pilot off 27R and climbed into him 2.9 nm on): not until the pilot is 5 nm past the runway's end (about two
        // minutes; 7110.65 5-8-3 needs only 1 nm diverging, but the pilot's way isn't known — a logged rule).
        if (UserJustOffAhead(f) is { } ud)
        {
            if (f.HoldWhy != "you") { f.HoldWhy = "you"; Log($"{f.Callsign}: waits on {f.Rwy.Ident} until {UserCallsign} (you), just off {ud.Ident} ahead of it, is 5 nm past the runway"); }
            return false;
        }
        return DepartureConflict(f) is null;
    }

    /// <summary>The runway the pilot has just taken off from, when it's this departure's or a close parallel and he isn't 5 nm past it yet.
    /// Never one he's landing on (1 Jan, KRSW: in the flare, 30 ft up, he read as just taken off).</summary>
    private RunwayEnd? UserJustOffAhead(Flight f) =>
        UserPos is { } u && !UserOnGround && !UserLandingNow(u) && UserAltFt - Apt.ElevationFt < 10000 && f.Rwy is { } fr && UserDepartedFrom(u) is { } ud
            && (ud.Runway == fr.Runway || CloseParallel(ud, fr)) && Math.Abs(Geo2.Diff(ud.Heading, fr.Heading)) < 10
            && (u - fr.FarEnd).Length < 5 * Geo2.MPerNm ? ud : null;

    private double _userShortAt = -1e9;
    /// <summary>The pilot is on the final of his runway, coming down to land: he's landing, not flying on over it (a go-around is).</summary>
    private bool UserLandingNow(V2 u) => !UserOnGround && UserVs < 500 && (Time - _userShortAt < 60
        || UserArr is { Rwy: { } r } && Math.Abs(r.Offset(u)) < 0.6 * Geo2.MPerNm && r.Along(u) < 0 && r.Along(u) > -15 * Geo2.MPerNm && Math.Abs(Geo2.Diff(UserTrack, r.Heading)) < 25);

    /// <summary>
    /// A departure ahead whose path this one would meet in its first 5 minutes (within 3 nm and 1,000 ft), both flown on
    /// their planned paths at their usual climb — checked before the take-off as departure control would before
    /// releasing it (9 Dec, KSLC: DAL50 and DAL1623, 2 min 43 s apart off 16L on different vectors, met at 5,000 ft,
    /// 1.8 nm apart). Null when clear.
    /// </summary>
    private double _userNextSince = double.NaN;
    private string? DepartureConflict(Flight f, bool rollingToo = false)
    {
        if (f.Kind != "departure" || f.Rwy is not { } rwy || f.Test) return null;
        EnsureDeparturePlan(f);
        if (f.DepPlan is not { Count: >= 2 } plan) return null;
        var nm = Geo2.MPerNm;
        var pts = new List<V2> { rwy.Threshold }; pts.AddRange(plan.Select(q => q.P));
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).Length;
        V2 At(double s)
        {
            if (s >= cum[^1]) return pts[^1] + (pts[^1] - pts[^2]).Unit * (s - cum[^1]);
            var i = Array.BinarySearch(cum, s); if (i < 0) i = ~i; i = Math.Clamp(i, 1, cum.Length - 1);
            var seg = cum[i] - cum[i - 1];
            return seg < 1 ? pts[i] : pts[i - 1] + (pts[i] - pts[i - 1]) * ((s - cum[i - 1]) / seg);
        }
        foreach (var o in Flights)
        {
            // The one just starting its roll too, when it's asked before lining up (1 Jan, KMSP: DAL1448 lined up 22 s behind DAL1657, was then held for its path, and
            // the pilot landed over it).
            var rolling = rollingToo && o.OnGround && o.Phase == "takeoff roll";
            // The one ahead off the same runway still rolling: how it climbs isn't known yet, so with an arrival due the next waits at the line until it's up
            // (flight tests, 1 Jan, KSLC AAL3263: lined up behind DAL905's roll, then stood 2 minutes for its path, and SKW473H went round).
            // Nor is it known just off the ground (the same pair: DAL905 was 2 s into its climb): until it's 2,000 ft up.
            if (rollingToo && o != f && !o.Done && o.Kind == "departure" && o.Rwy?.Runway == rwy.Runway && (rolling || !o.OnGround && o.AltFt - rwy.ElevationFt < 2000)) return o.Callsign;
            if (o == f || o.Done || (o.OnGround && !rolling) || o.Kind != "departure" || o.Path is null || o.Pos.Length > 30 * nm) continue;
            var oTop = o.ClimbReleased ? double.MaxValue : o.TopAltFt;
            if (!double.IsNaN(o.ClimbStop)) oTop = Math.Min(oTop, o.ClimbStop);
            for (var t = 40.0; t <= 300; t += 15)
            {
                var sf = 1800 + (t - 35) * 190 * Kt;
                var pf = At(sf);
                var zf = rwy.ElevationFt + (t - 35) * f.P.ClimbFpm * 0.8 / 60;
                var po = o.Path.At(Math.Min(o.Path.Length, o.S + Math.Max(150, o.Gs) * Kt * t)).p;
                var zo = Math.Min(o.AltFt + Math.Clamp(o.Vs, 0, 4000) * t / 60, double.IsNaN(oTop) ? double.MaxValue : oTop);
                if (rolling)
                {
                    po = o.Path.At(Math.Min(o.Path.Length, o.S + Math.Max(0, t - 15) * 150 * Kt)).p;
                    zo = Math.Min(rwy.ElevationFt + Math.Max(0, t - 35) * o.P.ClimbFpm * 0.8 / 60, double.IsNaN(oTop) || oTop <= 0 ? double.MaxValue : oTop);
                }
                if ((pf - po).Length < 3 * nm && Math.Abs(zf - zo) < (rollingToo ? 2000 : 1000)) return o.Callsign;   // asked before lining up: a margin for how they'll really climb
            }
        }
        // The pilot in the air (29 Dec flight tests: KATL DAL3193 off 27R and KLAX SKW3846 off 25R released into the pilot's
        // climb-out, 2.6–2.9 nm and 509–829 ft): flown straight on at their speed and vertical speed — the take-off waits.
        // …and the pilot rolling for take-off (KATL: DAL3193 was released with the pilot still rolling on 26L — not in the
        // air yet, so not looked at; both lifted off within a minute): flown as a departure from where they are.
        var userEnd = UserPos is { } ur0 ? UserLiningUpOn(ur0, onRunwayOnly: false) : null;
        var userRolling = userEnd is not null && UserGs > 40;
        // …and the pilot lined up or turning onto a runway (30 Dec, the recorded flights: KMSP DAL2558 off 12L, released as he
        // turned onto 17; KATL DAL3193 off 27R, 8 s before he took 26L): about to go, so a departure whose way would meet his
        // waits — for up to 2 minutes from when he got there, so one who sits at the hold line doesn't stop the airport.
        if (userEnd is null) _userNextSince = double.NaN; else if (double.IsNaN(_userNextSince)) _userNextSince = Time;
        var userNext = userEnd is not null && !userRolling && Time - _userNextSince < 120;
        // His way out as real departures off that runway to his destination fly it (30 Dec: KLAX KAI97 off 25R and KATL FFT3782 off
        // 27R were released as if he'd fly straight out; he turned toward them): when known, it's looked at even for side by
        // side departures, past the first 4 nm.
        var userWay = UserPos is { } uw0 && (userEnd ?? (UserOnGround ? null : UserDepartedFrom(uw0))) is { } uEnd && uw0.Length < 12 * nm ? UserWayOut(uEnd, uw0) : null;
        if (UserPos is { } up && (!UserOnGround || userRolling || userNext) && up.Length < 30 * nm && !UserLandingNow(up) && LegalDepartingBeside(f, up) is var beside && (!beside || userWay is not null))
        {
            var ground = userRolling || userNext;
            var uDir = ground ? userEnd!.Heading : UserTrack;
            var uv = V2.FromBearing(uDir) * (Math.Max(UserGs, ground ? 150 : 120) * Kt);
            var uClimb = ground ? Perf.For(string.IsNullOrEmpty(UserType) ? "B738" : UserType).ClimbFpm : Math.Clamp(UserVs, -3000, 4000);
            // When he goes isn't known while he's lining up: going at once, and half a minute or a minute later.
            foreach (var wait in userNext ? new[] { 15.0, 45, 75 } : new[] { 0.0 })
            for (var t = 40.0; t <= 300; t += 15)
            {
                var tu = Math.Max(0, t - wait);
                var pf = At(1800 + (t - 35) * 190 * Kt);
                var zf = rwy.ElevationFt + (t - 35) * f.P.ClimbFpm * 0.8 / 60;
                var zu = ground ? Apt.ElevationFt + Math.Max(0, tu - (userNext ? 35 : 20)) * uClimb / 60 : UserAltFt + uClimb * Math.Min(t, 120) / 60;
                // A climbing pilot levels where departures here level (the same initial altitude LAIA's own get), not
                // straight up at their vertical speed (KATL: the pilot climbing 3,000 ft/min looked 6,000 ft clear; he
                // levelled near 4,000 and DAL3193 met him there).
                if ((UserVs > 0 || ground) && !double.IsNaN(f.TopAltFt) && f.TopAltFt > 0) zu = Math.Min(zu, Math.Max(UserAltFt, f.TopAltFt));
                // How fast he'll climb is a guess, so height only counts as room when it's there for a slow climb as well (30 Dec,
                // KATL FFT3782 off 27R: let go beside him because a usual climb put him 1,000 ft above it; he stayed near 3,000 ft
                // for a minute and it came within 2.2 nm and 177 ft).
                var zuLow = uClimb <= 0 ? zu : Math.Min(zu, ground ? Apt.ElevationFt + Math.Max(0, tu - (userNext ? 35 : 20)) * uClimb * 0.4 / 60 : UserAltFt + uClimb * 0.4 * Math.Min(t, 120) / 60);
                if (zf > (double.IsNaN(f.TopAltFt) || f.TopAltFt <= 0 ? double.MaxValue : f.TopAltFt)) zf = f.TopAltFt;
                var pu = userWay is { } way ? way(Math.Max(UserGs, ground ? 150 : 170) * Kt * tu) : up + uv * tu;
                if (beside && pu.Length < 4 * nm) continue;
                if ((pf - pu).Length < 3 * nm && zf > zuLow - 1000 && zf < zu + 1000) return $"{UserCallsign} (you)";
            }
        }
        // The planned cross-check (user, 10 Dec): this airport's arrivals and missed approaches, the neighbouring fields'
        // traffic and the whole sky, over the same first 5 minutes. Traffic above it is passed under — the departure
        // levels off 1,000 ft below (its climb is stopped under arrivals in flight; the real crossing height) — unless
        // that would be lower than 2,000 ft above the field; then the take-off waits a little until it's clear.
        bool Meets(Func<double, (V2 p, double z)?> other, out double atT)
        {
            atT = 0;
            for (var t = 40.0; t <= 300; t += 15)
            {
                var pf = At(1800 + (t - 35) * 190 * Kt);
                var zf = rwy.ElevationFt + (t - 35) * f.P.ClimbFpm * 0.8 / 60;
                if (other(t) is not { } ot) continue;
                var (po, zo) = ot;
                if ((pf - po).Length >= 3 * nm) continue;
                // Passed under: the climb is stopped 1,000 ft below it (the climb stop covers this airport's, the neighbours'
                // and the whole sky's traffic) — wherever this one would otherwise have climbed to by then (user, 27 Dec, KSJC:
                // "swa4387 lined up and not departing" — held on 30R for ACA739, a KSFO arrival at 5,500 ft, because by
                // then it would have climbed past 4,500 ft, though it would have been levelled at 4,500).
                if (zo - 1000 >= rwy.ElevationFt + 2000 - 1) continue;
                if (zf >= zo + 1000) continue;
                atT = t; return true;
            }
            return false;
        }
        foreach (var o in Flights)
        {
            if (o == f || o.Done || o.OnGround || o.Kind != "arrival" || o.Path is null || o.Pos.Length > 30 * nm) continue;
            if (o.Rwy?.Runway == rwy.Runway && o.Phase != "go-around") continue;   // its own runway's arrivals: the runway rules
            var oo = o;
            // Landing by then (within 2 nm of its threshold): the runway rules (crossing runways, 3-9-8, 3-10-3) own it.
            if (Meets(t => oo.S + Math.Max(120, oo.Gs) * Kt * t >= oo.ThrS - 2 * nm && oo.Phase != "go-around" ? null
                    : (oo.Path.At(Math.Min(oo.Path.Length, oo.S + Math.Max(120, oo.Gs) * Kt * t)).p, Math.Max(oo.Rwy?.ElevationFt ?? 0, oo.AltFt + Math.Clamp(oo.Vs, -3000, 3000) * t / 60)), out _))
                return o.Callsign;
        }
        foreach (var o in Others)
        {
            if (o.Pos.Length > 35 * nm || o.Phase is "parked" or "taxi") continue;
            var oo = o;
            if (Meets(t => ((V2, double)?)(oo.Pos + V2.FromBearing(oo.Track, oo.GsKt * Kt * t), Math.Max(0, oo.AltFt + Math.Clamp(oo.Vs, -3000, 3000) * Math.Min(t, 120) / 60)), out _))
                return $"{o.Callsign} ({o.Airport})";
        }
        return null;
    }

    private readonly Dictionary<Flight, double> _coneReplanAt = new();

    /// <summary>
    /// The planned traffic check for a flight in the air on its (new) path: the first aircraft — this airport's, a
    /// neighbouring field's or the whole sky's — it would come within 3 nm and 1,000 ft of over the next 4 minutes, both
    /// flown as planned (its path at its speed, climbing or descending as now, towards its limits). Null when clear.
    /// </summary>
    internal string? PlannedMeet(Flight f, double seconds = 240, bool sameRunway = false)
    {
        if (f.Path is not { } path) return null;
        return PlannedMeetAlong(f, d => path.At(Math.Min(path.Length, f.S + d)).p, seconds, sameRunway);
    }

    /// <summary>The same check along a way not yet flown (points from where it is).</summary>
    internal string? PlannedMeet(Flight f, List<V2> pts, double seconds = 240)
    {
        if (pts.Count < 2) return null;
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).Length;
        V2 At(double d)
        {
            if (d >= cum[^1]) return pts[^1];
            var i = Array.BinarySearch(cum, d); if (i < 0) i = ~i; i = Math.Clamp(i, 1, cum.Length - 1);
            var seg = cum[i] - cum[i - 1];
            return seg < 1 ? pts[i] : pts[i - 1] + (pts[i] - pts[i - 1]) * ((d - cum[i - 1]) / seg);
        }
        return PlannedMeetAlong(f, At, seconds, false);
    }

    private string? PlannedMeetAlong(Flight f, Func<double, V2> along, double seconds, bool sameRunwayToo)
    {
        var nm = Geo2.MPerNm;
        var gs = Math.Max(140, f.Gs);
        double Z(Flight x, double t)
        {
            var z = x.AltFt + Math.Clamp(x.Vs, -3000, 3000) * t / 60;
            return Math.Max(x.Rwy?.ElevationFt ?? Apt.ElevationFt, z);
        }
        for (var t = 15.0; t <= seconds; t += 15)
        {
            var pf = along(gs * Kt * t);
            var zf = Z(f, t);
            foreach (var o in Flights)
            {
                if (o == f || o.Done || o.OnGround || o.Path is null) continue;
                if ((o.Pos - f.Pos).Length > 40 * nm) continue;
                // Two arrivals to the same runway count too, until both are lined up on the final in order (agreed 26 Dec,
                // KBOS: AAL469 was re-planned straight across JBU1922's way in, both for 22L — this check skipped them as
                // "spaced by the sequence" — and came within 1.0 nm and 311 ft). Near the user (within their drawing range,
                // or at the airport they're landing at): 10 nm on a STAR, 7 on downwind or vectors, 5 on the final, by
                // distance alone; elsewhere 3 nm or 1,000 ft.
                var sameRwy = o.Kind == "arrival" && f.Kind == "arrival" && f.Rwy is not null && o.Rwy?.Runway == f.Rwy.Runway;
                // (Elsewhere — vectors, break-offs, go-arounds, runway changes — the landing sequence spaces them.)
                if (sameRwy && !sameRunwayToo) continue;
                var so = o.S + Math.Max(120, o.Gs) * Kt * t;
                // An arrival to another runway on its final by then (15 nm or less to go): the runway rules own it —
                // side-by-side finals to parallel runways are normal, not a meeting.
                if (!sameRwy && o.Kind == "arrival" && o.Phase != "go-around" && o.ThrS - so < 15 * nm) continue;
                var po = o.Path.At(Math.Min(o.Path.Length, so)).p;
                if (sameRwy)
                {
                    var r = f.Rwy!;
                    bool Lined(V2 q) => Math.Abs(r.Offset(q)) < 0.6 * nm && r.Along(q) < 0 && r.Along(q) > -15 * nm;
                    if (o.Phase != "go-around" && Lined(pf) && Lined(po)) continue;
                    var nearUser = UserArr is not null || (UserPos is { } up0 && !UserOnGround && (up0 - pf).Length < 60 * nm);
                    var toGoNm = Math.Max(f.ThrS - f.S - gs * Kt * t, o.ThrS - so) / nm;
                    var appNm = double.IsNaN(f.AppNm) || f.AppNm <= 0 ? 20 : f.AppNm;
                    var needNm = !nearUser ? 3 : Lined(pf) || Lined(po) ? 5 : toGoNm <= appNm + 0.5 ? 7 : 10;
                    if ((pf - po).Length < needNm * nm && (nearUser || Math.Abs(zf - Z(o, t)) < 1000)) return $"{o.Callsign} in {t / 60:0.0} min";
                    continue;
                }
                if ((pf - po).Length < 3 * nm && Math.Abs(zf - Z(o, t)) < 1000) return $"{o.Callsign} in {t / 60:0.0} min";
            }
            // The user too, along their predicted way at their speed (user, 13 Dec, KORD–KSEA: QXE2016 vectored to 2.5 nm
            // behind him and given a 72° intercept across his final — nothing checked a way against where he'd be).
            if (f != UserArr && UserPos is { } up && !UserOnGround && (up - f.Pos).Length < 40 * nm
                && !(f.Kind == "arrival" && UserArr?.Rwy?.Runway == f.Rwy?.Runway && f.ThrS - f.S - gs * Kt * t < 8 * nm && UserArr is { } ua && ua.ThrS < 8 * nm)
                && !(f.Kind == "departure" && UserArr is { } ua2 && ua2.ThrS < 6 * nm))   // the user landing: the runway rules own it
            {
                var pu = UserAlong(UserGs * Kt * t);
                var zu = Math.Max(Apt.ElevationFt, UserAltFt + Math.Clamp(UserVs, -3000, 3000) * Math.Min(t, 120) / 60);
                if ((pf - pu).Length < 3 * nm && Math.Abs(zf - zu) < 1000) return $"{(UserCallsign.Length > 0 ? UserCallsign : "your aircraft")} (you) in {t / 60:0.0} min";
            }
            foreach (var o in Others)
            {
                if ((o.Pos - f.Pos).Length > 40 * nm) continue;
                var po = o.Pos + V2.FromBearing(o.Track, o.GsKt * Kt * t);
                var zo = Math.Max(0, o.AltFt + Math.Clamp(o.Vs, -3000, 3000) * Math.Min(t, 120) / 60);
                if ((pf - po).Length < 3 * nm && Math.Abs(zf - zo) < 1000) return $"{o.Callsign} ({o.Airport}) in {t / 60:0.0} min";
            }
        }
        return null;
    }

    /// <summary>The planned check against the user alone, along a way not yet flown (points from where it is).</summary>
    private string? PlannedMeetUser(Flight f, List<V2> pts, double seconds = 240)
    {
        if (f == UserArr || UserPos is not { } up || UserOnGround || pts.Count < 2) return null;
        var nm = Geo2.MPerNm;
        if ((up - f.Pos).Length > 40 * nm) return null;
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).Length;
        var gs = Math.Max(140, f.Gs);
        for (var t = 15.0; t <= seconds; t += 15)
        {
            var d = gs * Kt * t;
            V2 pf;
            if (d >= cum[^1]) pf = pts[^1];
            else { var i = Array.BinarySearch(cum, d); if (i < 0) i = ~i; i = Math.Clamp(i, 1, cum.Length - 1); var seg = cum[i] - cum[i - 1]; pf = seg < 1 ? pts[i] : pts[i - 1] + (pts[i] - pts[i - 1]) * ((d - cum[i - 1]) / seg); }
            var zf = Math.Max(Apt.ElevationFt, f.AltFt + Math.Clamp(f.Vs, -3000, 3000) * t / 60);
            var pu = UserAlong(UserGs * Kt * t);
            var zu = Math.Max(Apt.ElevationFt, UserAltFt + Math.Clamp(UserVs, -3000, 3000) * Math.Min(t, 120) / 60);
            if ((pf - pu).Length < 3 * nm && Math.Abs(zf - zu) < 1000) return $"{(UserCallsign.Length > 0 ? UserCallsign : "your aircraft")} (you) in {t / 60:0.0} min";
        }
        return null;
    }

    /// <summary>Where the user will be this far (m) along their predicted way (the real way worked out for them), or
    /// straight ahead on their track when there's none.</summary>
    private V2 UserAlong(double d)
    {
        var u = UserPos ?? new V2(0, 0);
        var way = _ptlWay is { } pw && Time - _ptlAt < 6 ? pw : _userWayPts;   // where he's pointing, when that leaves his expected way (his PTL)
        if (way.Count < 2) return u + V2.FromBearing(UserTrack, d);
        var run = 0.0; var prev = u;
        foreach (var q in way.Skip(1))
        {
            var seg = (q - prev).Length;
            if (run + seg >= d) return seg < 1 ? q : prev + (q - prev) * ((d - run) / seg);
            run += seg; prev = q;
        }
        return way[^1];
    }

    /// <summary>Seconds for a departure starting its roll here to pass a point this far down the runway.</summary>
    private static double RollTime(Flight f, double metres)
    {
        var a = Math.Max(0.5, f.P.RollAccel * 0.5144);
        var liftoff = (f.P.Vr + 7) * 0.5144;
        var tLift = liftoff / a; var dLift = 0.5 * a * tLift * tLift;
        return metres <= dLift ? Math.Sqrt(2 * Math.Max(0, metres) / a) : tLift + (metres - dLift) / (liftoff * 1.1);
    }

    /// <summary>
    /// A runway that crosses the departure runway (7110.65 3-9-8): don't start the roll if an arrival there would
    /// reach the intersection before this departure is through it, or if a landed aircraft hasn't passed it yet.
    /// </summary>
    /// <param name="extraSec">Extra time needed before the roll starts (lining up first: about 30 s).</param>
    /// <summary>
    /// Where a runway's final, within 2 nm of its threshold, passes over another runway: the distance along the departure
    /// runway and how far before the landing threshold. Null when it doesn't.
    /// </summary>
    private static (double alongDep, double beforeThr)? FinalOver(RunwayEnd dep, RunwayEnd land)
    {
        var a0 = dep.Threshold; var a1 = dep.Threshold + dep.Dir * dep.LengthM;
        var b0 = land.Threshold - land.Dir * (2 * Geo2.MPerNm); var b1 = land.Threshold;
        var r = a1 - a0; var q = b1 - b0;
        var den = V2.Cross(r, q);
        if (Math.Abs(den) < 1e-6) return null;
        var t = V2.Cross(b0 - a0, q) / den; var u = V2.Cross(b0 - a0, r) / den;
        if (t < 0 || t > 1 || u < 0 || u > 1) return null;
        return (t * dep.LengthM, (1 - u) * 2 * Geo2.MPerNm);
    }

    internal bool CrossingRunwayClearForTakeoff(Flight f, double extraSec = 0)
    {
        var d = f.Rwy!;
        foreach (var end in Apt.Ends)
        {
            if (end.Runway == d.Runway) continue;
            var x = Crossing(d, end);
            if (x is null)
            {
                // The runways don't cross, but the departure runway lies under that runway's final, inside 2 nm (7110.65
                // 3-9-8: runways whose flight paths intersect) — KORD, 19 Nov: UAL1583 rolled on 22L while UAL1813 passed
                // over it at about 500 ft on short final to 28C ("next arrival none"). Not until the arrival is past.
                if (FinalOver(d, end) is { } fo)
                {
                    var tPassF = RollTime(f, Math.Max(0, fo.alongDep - d.Along(f.Pos))) + 15 + extraSec;
                    foreach (var o in Flights)
                    {
                        if (o == f || o.Done || o.Kind != "arrival" || o.OnGround || o.Rwy?.Runway != end.Runway || o.Phase == "go-around") continue;
                        var toPoint = (o.ThrS - o.S - fo.beforeThr) / Math.Max(30, o.Gs * Kt);
                        if (toPoint > -5 && toPoint < tPassF) { f.CrossBlock = (o, end, Math.Max(0, toPoint) + 5); return false; }
                    }
                }
                continue;
            }
            // 25 s to spare: the roll can start a few seconds late, and the arrival shouldn't be on a half-mile final
            // as the departure goes through (24 Nov, test: UAL2717 through the intersection with AAL2736 1,250 m out).
            // 35 s to spare (28 Nov: 25 left AAL1284 through the intersection with SKW534 0.8 nm from the threshold —
            // the roll took 7 s longer than worked out).
            // (30 Nov: the roll's time with a sixth more for a slow start, then 25 s — 35 flat kept O'Hare's 22L
            // departures waiting minutes between the 27R and 28C arrivals.)
            var tPass = RollTime(f, x.Value.alongA - d.Along(f.Pos)) * 1.15 + 25 + extraSec;
            // The user landing on the crossing runway counts too (user, 24 Dec, KLGA: RPA4433's release named DAL2226 23 nm out
            // and not the user ~100 s from 22's threshold — it was fine, by luck).
            if (UserArr is { Rwy: { } uRw } uA && !UserOnGround && uRw.Runway == end.Runway && UserPos is { } uP && uRw.Along(uP) < 0)
            {
                var toThrU = (uP - uRw.Threshold).Length / Math.Max(30, UserGs * Kt);
                if (toThrU < tPass) { f.CrossBlock = (uA, end, toThrU + 10); return false; }
                if (extraSec == 0 && toThrU < f.CrossNoteT) { f.CrossNoteT = toThrU; f.CrossNote = $"; {UserCallsign} (you) {toThrU:0} s from the crossing runway's threshold, {tPass:0} s needed"; }
            }
            foreach (var o in Flights)
            {
                if (o == f || o.Done || o.Rwy is null || o.Rwy.Runway != end.Runway) continue;
                if (o.Kind == "arrival" && !o.OnGround && o.Phase != "go-around")
                {
                    // 7110.65 3-10-4: the arrival may not cross its landing threshold until this departure has passed
                    // the intersection, so the departure must be through it before the arrival reaches the threshold.
                    var toThr = (o.ThrS - o.S) / Math.Max(30, o.Gs * Kt);
                    if (toThr < tPass) { f.CrossBlock = (o, end, Math.Max(0, toThr) + Math.Max(0, (o.Rwy == end ? x.Value.alongB : end.LengthM - x.Value.alongB)) / 50); return false; }
                    if (extraSec == 0 && toThr < f.CrossNoteT) f.CrossNoteT = toThr;
                    if (extraSec == 0 && toThr <= f.CrossNoteT) f.CrossNote = $"; {o.Callsign} {toThr:0} s from the crossing runway's threshold ({(o.ThrS - o.S) / Geo2.MPerNm:0.0} nm along its path, {(o.Pos - end.Threshold).Length / Geo2.MPerNm:0.0} nm direct, {o.Gs:0} kt), {tPass:0} s needed";
                }
                // Landing or taking off on the crossing runway and not yet through the intersection — except a landed
                // aircraft that has finished its landing roll and is turning off before the intersection (3-9-8).
                var toX = (o.Rwy == end ? x.Value.alongB : end.LengthM - x.Value.alongB) - o.Rwy.Along(o.Pos);
                if (o.OnGround && o.OnRunway == end.Runway && o.Phase is "landing roll" or "takeoff roll" && toX > -30)
                {
                    var turningOffBefore = o.Phase == "landing roll" && o.Gs < 40 && toX > 300;
                    if (!turningOffBefore) { f.CrossBlock = (o, end, Math.Max(0, toX) / Math.Max(10, o.Gs * Kt)); return false; }
                }
            }
        }
        return true;
    }

    private int _rollingTakeoffs, _luaw;
    private double _rollLogAt = -1e9;
    private void StartLineUp(Flight f)
    {
        if (Time - _rollLogAt > 900 && _rollingTakeoffs + _luaw > 0)
        {
            _rollLogAt = Time;
            Log($"{Apt.Icao}: take-offs in the last 15 minutes — {_rollingTakeoffs} rolling straight from the line-up, {_luaw} lined up and waited");
            _rollingTakeoffs = 0; _luaw = 0;
        }
        var rwy = f.Rwy!;
        var hold = Apt.Nodes[f.HoldNode];
        var e = f.EntryNode >= 0 ? Apt.Nodes[f.EntryNode] : rwy.Threshold;
        var along = Math.Max(rwy.Along(e), 20);
        var onCl = rwy.Threshold + rwy.Dir * along;
        var end = rwy.Threshold + rwy.Dir * (along + 90);
        var pts = new List<V2> { f.Pos };
        pts.AddRange(f.LineupNodes.Where(n => Apt.NodeRunway[n] < 0).Select(n => Apt.Nodes[n]));
        pts.Add(hold);
        pts.Add(onCl);
        pts.Add(end);
        // No points on top of each other (29 Dec flight test, CYVR: JZA654 held short right on its hold point turned 109° on
        // the spot — the path started with a 1-m leg, so the turn onto the runway had no room): each at least 8 m on.
        var clean = new List<V2> { pts[0] };
        foreach (var q in pts.Skip(1)) if ((q - clean[^1]).Length >= 8) clean.Add(q);
        if (clean.Count < 2) clean.Add(end);
        f.Path = new PathGeom(clean, _ => 30, 1.0);
        f.S = 0;
        f.Stops.Clear();
        f.MaxKt = 15;   // turning onto the runway for a rolling take-off (was 10 kt: ~40 s from the hold line)
        f.Reserve = rwy.Runway;
        EnsureDeparturePlan(f);
        f.SetPhase("lining up", Time);
    }

    /// <summary>The learned typical departure path off a runway nearest a direction (bearing from the airport), in map metres.</summary>
    private List<V2>? LearnedDeparture(RunwayEnd rwy, double bearing)
    {
        if (!CopyRealTracks) return null;
        if (Learned?.Departures.TryGetValue(rwy.Ident, out var d) != true || d!.Paths.Count == 0) return null;
        var best = d.Paths.Where(p => p.Count >= 3).OrderBy(p => Math.Abs(Geo2.Diff(p.Bearing, bearing))).FirstOrDefault();
        if (best is null || Math.Abs(Geo2.Diff(best.Bearing, bearing)) > 60) return null;
        return best.Points.Select(x => Apt.Map.ToXY(x[0], x[1])).ToList();
    }

    /// <summary>
    /// How this airport's controllers vector departures off a runway towards a direction (user, 28 Nov: "It looked like
    /// departures didnt use ADSB learned routes either"), as numbers from the real departures' typical path, never the
    /// path itself: how far past the runway end they fly before the first turn, the heading they're then given, and how
    /// far from the airport they're turned on course. Null where there's no real path within 60° of the direction, or
    /// it doesn't show a clear turn (then the plain turn towards the destination).
    /// </summary>
    private (double turnAtNm, double heading, double onCourseNm, int n)? DepartureVectors(RunwayEnd rwy, double bearing)
    {
        if (Learned?.Departures.TryGetValue(rwy.Ident, out var d) != true || d!.Paths.Count == 0) return null;
        var best = d.Paths.Where(p => p.Count >= 3).OrderBy(p => Math.Abs(Geo2.Diff(p.Bearing, bearing))).FirstOrDefault();
        if (best is null || Math.Abs(Geo2.Diff(best.Bearing, bearing)) > 60) return null;
        var nm = Geo2.MPerNm;
        var pts = Simplify(best.Points.Select(x => Apt.Map.ToXY(x[0], x[1])).ToList(), 0.3 * nm)
            .Where(q => rwy.Along(q) > rwy.LengthM - 100 || (q - rwy.FarEnd).Length > 1500).ToList();
        if (pts.Count < 3 || TotalTurn(pts, 25 * nm) > 200) return null;
        // Tracks along the way, from the runway end: the first more than 15° off the runway heading is the first turn.
        var legs = new List<(double from, double to, double trk)>();
        var run = 0.0; var prev = rwy.FarEnd;
        foreach (var q in pts)
        {
            var seg = q - prev;
            if (seg.Length < 0.2 * nm) continue;
            legs.Add((run, run + seg.Length, seg.Bearing));
            run += seg.Length; prev = q;
        }
        var t = legs.FindIndex(l => Math.Abs(Geo2.Diff(l.trk, rwy.Heading)) > 15);
        if (t < 0) return null;
        var turnAt = Math.Clamp(legs[t].from / nm, 0.5, 10);
        // The heading given: the track over the next stretch after the turn (up to 6 nm of it).
        var after = legs.Skip(t).TakeWhile(l => l.from - legs[t].from < 6 * nm).ToList();
        var sx = after.Sum(l => Math.Sin(l.trk * Math.PI / 180) * (l.to - l.from)); var cx = after.Sum(l => Math.Cos(l.trk * Math.PI / 180) * (l.to - l.from));
        var hdg = Geo2.Norm(Math.Atan2(sx, cx) * 180 / Math.PI);
        // On course: where the track then turns more than 20° off that heading.
        var c = legs.FindIndex(t + 1, l => Math.Abs(Geo2.Diff(l.trk, hdg)) > 20 && l.from - legs[t].from > 2 * nm);
        var onCourse = c < 0 ? Math.Min(run / nm, 40) : legs[c].from / nm;
        onCourse = Math.Clamp(onCourse, turnAt + 3, 40);
        return (turnAt, Math.Round(hdg / 5) * 5, onCourse, best.Count);
    }

    /// <summary>The departure route: straight ahead past the runway end, then the SID (or a turn out). Also its course.</summary>
    /// <summary>
    /// The departure route planned off the runway it's actually using (CYYZ, 17 Nov: ACA836, planned off 24R, was moved
    /// to 23 by a runway change and took off from 23 straight across the airport towards 24R's far end).
    /// </summary>
    private void EnsureDeparturePlan(Flight f)
    {
        if (f.DepPlan is null || f.DepPlanRwy != f.Rwy || double.IsNaN(f.DepCourse)) PlanDeparture(f);
    }

    /// <summary>
    /// How a SID is flown, from its legs (ARINC 424 path terminators): "pilot-nav" — fixes from the runway (after any
    /// climb on a heading); "hybrid" — vectors first or in the middle (a VM/FM leg with fixes after it, or a SID that
    /// starts at a fix ATC vectors it to — KMSP's TOTTZ1: "expect radar vectors to HTDSH"); "vectors" — no fixes at all.
    /// </summary>
    /// <summary>The fixes a SID needs (legs to or from a fix) that have no position (9 Dec: LOUPE1's MLPTS, LOUPE,
    /// BMRNG at 0°/0° in the MSFS data). A SID with any is never half-flown: the real-data path is flown instead.</summary>
    internal static List<string> SidHoles(IEnumerable<ProcedureLeg> legs) =>
        legs.Where(l => l.Fix.Length > 0 && l.Type is 1 or 4 or 7 or 11 or 15 or 17 or 18 && Math.Abs(l.Lat) < 0.0001 && Math.Abs(l.Lon) < 0.0001)
            .Select(l => l.Fix).Distinct().ToList();

    internal static string SidKind(IReadOnlyList<ProcedureLeg> legs)
    {
        static bool NavFix(ProcedureLeg l) => l.Type is 1 or 4 or 7 or 15 or 17 or 18 && (Math.Abs(l.Lat) > 0.0001 || Math.Abs(l.Lon) > 0.0001);
        if (!legs.Any(NavFix)) return "vectors";
        if (legs.Count > 1 && legs[0].Type == 15) return "hybrid";
        var v = legs.ToList().FindIndex(l => l.Type is 11 or 22);
        return v >= 0 && legs.Skip(v + 1).Any(NavFix) ? "hybrid" : "pilot-nav";
    }

    /// <summary>
    /// A hybrid SID's parts on the map: the published points before the vectors (kept), the published rest from each
    /// fix it may be cleared direct to (the first fix after the vectors and the next two), and the published way.
    /// </summary>
    private static (List<AirPoint> pre, List<List<AirPoint>> tails, List<AirPoint> published)? HybridParts(IReadOnlyList<ProcedureLeg> legs, List<AirPoint> sp)
    {
        var v = legs.Count > 1 && legs[0].Type == 15 ? -1 : legs.ToList().FindIndex(l => l.Type is 11 or 22);
        var before = legs.Take(Math.Max(0, v)).Select(l => l.Fix).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var after = legs.Skip(v + 1).Select(l => l.Fix).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lastPre = sp.FindLastIndex(q => q.Fix.Length > 0 && before.Contains(q.Fix));
        var pre = sp.Take(lastPre + 1).ToList();
        var tails = new List<List<AirPoint>>();
        for (var k = lastPre + 1; k < sp.Count && tails.Count < 3; k++)
            if (sp[k].Fix.Length > 0 && after.Contains(sp[k].Fix)) tails.Add(sp.Skip(k).ToList());
        return tails.Count == 0 ? null : (pre, tails, sp.Skip(lastPre + 1).ToList());
    }

    /// <summary>The real departures a departure is flown like, with their path, heights and speeds every nm.</summary>
    internal sealed record DepRefSet(List<AirportProfile.DepartureTrack> Tracks, string How, double[] AltLo, double[] AltMid, double[] AltHi,
        double[] IasLo, double[] IasMid, double[] IasHi, ArrivalCone Cone, List<V2> Typical);
    private readonly Dictionary<string, DepRefSet?> _depRef = new();
    private object? _depRefFor;

    /// <summary>
    /// The real departures a departure off this runway to this destination is flown like (user, 12 Dec, KORD 22L:
    /// "look at the airport pair and use the entire flight path cone as a reference … it only needs the first 100 miles
    /// or so"; real departures had been picked by where their 45-nm tracks ended, so east-bound flights, still on their
    /// south-east first leg there, found none and flew north-north-west): their first 100 nm from the collector, chosen
    ///   1. to that destination (8 or more), else
    ///   2. going the same way — within 20° of the destination's bearing where they were last seen, about 100 nm out and on
    ///      course by then (15 or more), else
    ///   3. the nearest direction real departures off this runway go (within 20° of it, 8 or more) — turning the way they
    ///      turn.
    /// From them: the cone of their paths, the most typical one (most of its way in the travelled lanes), and every nm
    /// from the take-off the middle half and median of their heights and speeds (indicated, from their ground speed
    /// over many days and winds). Null without them (the older ways are used, logged).
    /// </summary>
    internal DepRefSet? DepReference(RunwayEnd rwy, string? dest, double? bearing)
    {
        if (Learned is not { Departures100.Count: > 0 } lp || bearing is not double bt) return null;
        var key = $"{rwy.Ident}|{dest}|{Math.Round(Geo2.Norm(bt) / 5)}";
        lock (_depRef)
        {
            if (!ReferenceEquals(_depRefFor, lp)) { _depRef.Clear(); _depRefFor = lp; }
            if (_depRef.TryGetValue(key, out var hit)) return hit;
        }
        var off = lp.Departures100.Where(d => d.Runway == rwy.Ident && d.Points.Count >= 10).ToList();
        List<AirportProfile.DepartureTrack>? set = null; string how = "";
        if (dest is { Length: > 0 })
        {
            var to = off.Where(d => d.To.Equals(dest, StringComparison.OrdinalIgnoreCase)).ToList();
            if (to.Count >= 8) { set = to; how = $"as {to.Count} real departures off {rwy.Ident} to {dest}"; }
        }
        if (set is null)
        {
            var way = off.Where(d => Math.Abs(Geo2.Diff(d.EndBearing, bt)) <= 20).ToList();
            if (way.Count >= 15) { set = way; how = $"as {way.Count} real departures off {rwy.Ident} going the same way (within 20° of {bt:000}° 100 nm out)"; }
        }
        if (set is null && off.Count >= 8)
        {
            var near = off.OrderBy(d => Math.Abs(Geo2.Diff(d.EndBearing, bt))).First().EndBearing;
            var grp = off.Where(d => Math.Abs(Geo2.Diff(d.EndBearing, near)) <= 20).ToList();
            if (grp.Count >= 8) { set = grp; how = $"as {grp.Count} real departures off {rwy.Ident} going the nearest way real ones go ({near:000}° 100 nm out; none toward {bt:000}°)"; }
        }
        DepRefSet? res = null;
        if (set is not null)
        {
            var tracks = set.Select(d => (IReadOnlyList<V2>)d.Points.Select(q => Apt.Map.ToXY(q[0], q[1])).ToList()).ToList();
            var cone = ArrivalCone.Build(tracks, rwy.Threshold);
            if (cone is not null)
            {
                var typical = tracks.Take(80).OrderByDescending(t => cone.ScoreFull(t, 100).typical).First().ToList();
                var n = set.Max(d => d.Points.Count);
                double[] Arr() { var a = new double[n]; Array.Fill(a, double.NaN); return a; }
                var (alo, amid, ahi, ilo, imid, ihi) = (Arr(), Arr(), Arr(), Arr(), Arr(), Arr());
                for (var k = 0; k < n; k++)
                {
                    var alts = set.Where(d => d.Points.Count > k).Select(d => d.Points[k][2]).OrderBy(x => x).ToList();
                    if (alts.Count >= 5) { alo[k] = alts[alts.Count / 4]; amid[k] = alts[alts.Count / 2]; ahi[k] = alts[alts.Count * 3 / 4]; }
                    var ias = new List<double>();
                    foreach (var d in set)
                    {
                        if (d.Points.Count <= k + 1) continue;
                        var dt = d.Points[k + 1][3] - d.Points[k][3];
                        if (dt < 4) continue;
                        var gs = 3600 / dt;   // a point every nm
                        var alt = (d.Points[k][2] + d.Points[k + 1][2]) / 2;
                        if (gs is < 100 or > 650) continue;
                        ias.Add(Wind.Cas(gs, Math.Max(0, alt)));
                    }
                    ias.Sort();
                    if (ias.Count >= 5) { ilo[k] = ias[ias.Count / 4]; imid[k] = ias[ias.Count / 2]; ihi[k] = ias[ias.Count * 3 / 4]; }
                }
                res = new DepRefSet(set, how, alo, amid, ahi, ilo, imid, ihi, cone, typical);
            }
        }
        lock (_depRef) _depRef[key] = res;
        return res;
    }

    /// <summary>
    /// The real-data cone of departures off this runway going this way: the real departures whose last seen point
    /// (about 30 nm out) is within 45° of the bearing — 20 or more needed, else null. The way a flight leaves depends on
    /// where it's going (7 Dec, KMSP 30R: only 23 of 500 real departures went south-east, too few to stand out in a
    /// cone of them all).
    /// </summary>
    internal ArrivalCone? DepCone(RunwayEnd rwy, double bearing)
    {
        if (Learned is not { } lp) return null;
        var key = $"{rwy.Ident}|{Math.Round(Geo2.Norm(bearing) / 15) % 24}";
        lock (_depCones)
        {
            if (!ReferenceEquals(_depConesFor, lp)) { _depCones.Clear(); _depConesFor = lp; }
            if (_depCones.TryGetValue(key, out var hit)) return hit;
        }
        var b0 = Math.Round(Geo2.Norm(bearing) / 15) * 15;
        var real = lp.Samples.Where(x => x.Kind == "departure" && x.Runway == rwy.Ident && x.Points.Count >= 4)
            .Select(x => (IReadOnlyList<V2>)x.Points.Select(q => Apt.Map.ToXY(q[0], q[1])).ToList())
            .Where(t => t[^1].Length > 10 * Geo2.MPerNm && Math.Abs(Geo2.Diff(t[^1].Bearing, b0)) <= 45).ToList();
        var cone = real.Count >= 20 ? ArrivalCone.Build(real, rwy.Threshold) : null;
        lock (_depCones) _depCones[key] = cone;
        return cone;
    }
    private readonly Dictionary<string, ArrivalCone?> _depCones = new();
    private object? _depConesFor;

    /// <summary>
    /// Vectors chosen against the real-data cone of departures, from the end of <paramref name="before"/> to one of the
    /// tails (direct to its first point): on the way it's going for 0, 1 or 3 nm, then straight there, or a heading
    /// (every 20°, up to 160° off the runway's) for 3 or 6 nm first. The one most inside the cone (its first 25 nm) wins;
    /// the published way (when given) unless a vectored one is clearly more inside; then the simplest and shortest.
    /// Kept for the same runway and procedure (null: nothing better than the published way, or no way at all).
    /// </summary>
    private (List<AirPoint> pts, string note)? ConeVectors(ArrivalCone cone, RunwayEnd rwy, List<AirPoint> before, List<List<AirPoint>> tails, string key, List<AirPoint>? published = null)
    {
        lock (_coneVec)
        {
            if (!ReferenceEquals(_coneVecFor, Learned)) { _coneVec.Clear(); _coneVecFor = Learned; }
            if (_coneVec.TryGetValue(key, out var hit)) return hit;
        }
        var nm = Geo2.MPerNm;
        var start = before[^1].P;
        var dir0 = before.Count >= 2 && (before[^1].P - before[^2].P).Length > 50 ? (before[^1].P - before[^2].P).Bearing : rwy.Heading;
        var head = before.Select(q => q.P).ToList();
        (double inside, double outNm) Fit(List<AirPoint> c)
        {
            var poly = head.Concat(c.Select(q => q.P)).ToList();
            var sc = cone.Score(poly, 25);
            return (sc.inside, sc.outsideNm);
        }
        double Len(List<AirPoint> c, int upto) { var l = 0.0; var a = start; foreach (var q in c.Take(upto)) { l += (q.P - a).Length; a = q.P; } return l / nm; }
        // No more turning in the first 25 nm than real departures off this runway do (98 in 100 of them), plus a little.
        var maxTurn = (ShapeReference("departure", rwy)?.TurnP98 ?? 200) + 20;
        bool TooTurny(List<AirPoint> c) => TotalTurn(head.Concat(c.Select(q => q.P)).ToList(), 25 * nm) > maxTurn;
        // Every candidate is judged and flown as the aircraft really turns (user, 15 Dec, KIAH: "heading 292 for 3 nm"
        // off 15R, a 140° turn from runway heading with only 1 nm before it, was drawn so tight it came out as a left turn
        // the long way round — about 350° of turning, crossing its own track 2 nm from the runway; real departures there
        // turn 150–180° in all, to the right): each corner is the arc the aircraft flies at the speed real departures fly
        // here (plus some wind), the shorter way round, re-aiming as it turns; what falls outside the cone that way loses.
        var turnR = DepTurnRadiusM(rwy);
        List<AirPoint> Fly(List<AirPoint> c) => Flyable(start, dir0, c, turnR);
        var best = (List<AirPoint>?)null; var bestKey = double.MinValue; var bestNote = ""; var bestIn = 0.0;
        var pubIn = double.NaN;
        if (published is { Count: > 0 })
        {
            var (pi, _) = Fit(published);
            pubIn = pi;
            best = published; bestKey = pi + 0.03; bestNote = ""; bestIn = pi;
        }
        var restricted = published?.Count(q => q.AltMinFt > 0 || q.AltMaxFt > 0) ?? 0;
        foreach (var tail in tails)
        {
            var to = tail[0].P;
            // Published "at or above"/"at or below" fixes left out by going direct further on: only when real traffic
            // clearly does (each costs 3% of the cone).
            var skipPen = 0.03 * Math.Max(0, restricted - tail.Count(q => q.AltMinFt > 0 || q.AltMaxFt > 0));
            var tailName = tail[0].Fix.Length > 0 ? tail[0].Fix : "on course";
            // Following the cone: 2 nm at a time on the heading (up to 60° either way) most real departures this way fly,
            // until straight on to the fix fits the cone (90%) or it's within 3 nm; then the path's corners as headings.
            {
                var p = start; var h = dir0; var trail = new List<V2>();
                for (var step = 0; step < 20; step++)
                {
                    if ((to - p).Length < 3 * nm || Fit(trail.Select(q => new AirPoint(q, "")).Concat(tail).ToList()).inside >= 0.9) break;
                    var bs = double.MinValue; var bh = h; var bq = p;
                    for (var dh = -60; dh <= 60; dh += 10)
                    {
                        var hh = Geo2.Norm(h + dh);
                        var q = p + V2.FromBearing(hh, 2 * nm);
                        var sup = cone.Support(q, hh) - 0.02 * Math.Abs(dh);
                        if (sup > bs) { bs = sup; bh = hh; bq = q; }
                    }
                    h = bh; p = bq; trail.Add(p);
                }
                if (trail.Count > 0)
                {
                    // Two or three headings, as a controller gives them (9 Dec, KSLC: DAL1623 given seven — 235, 285, 345,
                    // 318, 305, 335, 005 — following every wiggle of the cone's middle, 377° of turning): the path
                    // smoothed more until it has at most three corners.
                    var simple = Simplify(new[] { start }.Concat(trail).ToList(), 0.3 * nm).Skip(1).ToList();
                    foreach (var tol in new[] { 0.6, 1.0, 1.5, 2.5, 4.0 })
                    {
                        if (simple.Count <= 3) break;
                        simple = Simplify(new[] { start }.Concat(trail).ToList(), tol * nm).Skip(1).ToList();
                    }
                    var vec = simple.Select(q => new AirPoint(q, "")).ToList();
                    var c = Fly(vec.Concat(tail).ToList());
                    var (ins, outNm) = Fit(c);
                    var k = ins - skipPen - 0.004 * vec.Count - 0.0008 * Len(c, c.Count - tail.Count + 1) - 0.001 * outNm - (TooTurny(c) ? 0.5 : 0);
                    if (k > bestKey)
                    {
                        bestKey = k; best = c; bestIn = ins;
                        var hdgs = new List<string>(); var a0 = start;
                        foreach (var q in simple) { hdgs.Add($"{(q - a0).Bearing:000}"); a0 = q; }
                        bestNote = $"headings {string.Join(", ", hdgs)} as real departures this way fly, then direct {tailName}";
                    }
                }
            }
            foreach (var a in new[] { 0.0, 1.0, 3.0 })
            {
                var p1 = start + V2.FromBearing(dir0, a * nm);
                var lead = a > 0 ? new List<AirPoint> { new(p1, "") } : new List<AirPoint>();
                void Try(List<AirPoint> vec, int segs, string what)
                {
                    var c = Fly(lead.Concat(vec).Concat(tail).ToList());
                    var (ins, outNm) = Fit(c);
                    var k = ins - skipPen - 0.004 * segs - 0.0008 * Len(c, c.Count - tail.Count + 1) - 0.001 * outNm - (TooTurny(c) ? 0.5 : 0);
                    if (k > bestKey) { bestKey = k; best = c; bestIn = ins; bestNote = (a > 0 ? $"on {a:0} nm, " : "") + what; }
                }
                if ((to - p1).Length > nm) Try(new List<AirPoint>(), 0, $"direct {tailName}");
                for (var k = -8; k <= 8; k++)
                {
                    var h = Geo2.Norm(rwy.Heading + 20 * k);
                    if (Math.Abs(Geo2.Diff(h, dir0)) < 10) continue;
                    foreach (var b in new[] { 3.0, 6.0 })
                    {
                        var p2 = p1 + V2.FromBearing(h, b * nm);
                        if ((to - p2).Length < nm || Math.Abs(Geo2.Diff((to - p2).Bearing, h)) > 120) continue;
                        Try(new List<AirPoint> { new(p2, "") }, 1, $"heading {h:000} for {b:0} nm, then direct {tailName}");
                    }
                }
            }
        }
        (List<AirPoint>, string)? res = null;
        if (best is not null && !ReferenceEquals(best, published))
            res = (best, $"{bestNote} — {bestIn:0%} inside the real departures' cone{(double.IsNaN(pubIn) ? "" : $" (as published {pubIn:0%})")}");
        lock (_coneVec) _coneVec[key] = res;
        return res;
    }
    /// <summary>
    /// The points as an aircraft at this turn radius flies them from here on this heading: at each corner of more than
    /// 15° it turns the shorter way round, 5° at a time, re-aiming at the next point as it goes, then straight on. A
    /// point inside its turn is given up on after the turn it needed plus 45° (straight there from where it is).
    /// </summary>
    internal static List<AirPoint> Flyable(V2 start, double dir, List<AirPoint> pts, double r)
    {
        var res = new List<AirPoint>(pts.Count + 16);
        var p = start; var h = dir;
        var step = r * 5 * Math.PI / 180;
        foreach (var q in pts)
        {
            var to = q.P - p;
            if (to.Length < 30) { res.Add(q); continue; }
            var d0 = Geo2.Diff(h, to.Bearing);
            if (Math.Abs(d0) > 15)
            {
                var sign = Math.Sign(d0); var turned = 0.0;
                while (turned < Math.Abs(d0) + 45)
                {
                    var dd = Geo2.Diff(h, (q.P - p).Bearing);
                    if (Math.Abs(dd) <= 5 || Math.Sign(dd) != sign) break;
                    h = Geo2.Norm(h + 5 * sign); turned += 5;
                    p += V2.FromBearing(h, step);
                    res.Add(new AirPoint(p, ""));
                }
            }
            res.Add(q);
            if ((q.P - p).Length > 30) h = (q.P - p).Bearing;
            p = q.P;
        }
        return res;
    }

    /// <summary>
    /// A departure's turn radius off this runway: at the median ground speed real departures fly 2–8 nm out (their
    /// tracks' times; at least 200 kt, at most 280), plus 20 kt for the wind, at 25° of bank (user, 14 Dec, KK2: KIAH
    /// 33L departures turned about 3°/s at 219 kt because the corners were drawn for the type table's 190 kt).
    /// </summary>
    private double DepTurnRadiusM(RunwayEnd rwy)
    {
        lock (_depSpeed)
        {
            if (!ReferenceEquals(_depSpeedFor, Learned)) { _depSpeed.Clear(); _depSpeedFor = Learned; }
            if (_depSpeed.TryGetValue(rwy.Ident, out var hit)) return hit;
        }
        var speeds = new List<double>();
        if (Learned is { } lp)
            foreach (var smp in lp.Samples.Where(x => x.Kind == "departure" && x.Runway == rwy.Ident && x.Points.Count >= 4).Take(300))
                for (var i = 1; i < smp.Points.Count; i++)
                {
                    var a = smp.Points[i - 1]; var b = smp.Points[i];
                    if (a.Length < 4 || b.Length < 4 || b[3] - a[3] < 5) continue;
                    var dn = Apt.Map.ToXY(b[0], b[1]).Length / Geo2.MPerNm;
                    if (dn < 2 || dn > 8) continue;
                    speeds.Add(Geo2.DistanceNm(a[0], a[1], b[0], b[1]) / ((b[3] - a[3]) / 3600));
                }
        speeds.Sort();
        var kt = Math.Clamp(speeds.Count >= 20 ? speeds[speeds.Count / 2] : 220, 200, 280) + 20;
        var v = kt * Kt;
        var r = v * v / (G * Math.Tan(25 * Math.PI / 180));
        lock (_depSpeed) _depSpeed[rwy.Ident] = r;
        return r;
    }
    private readonly Dictionary<string, double> _depSpeed = new();
    private object? _depSpeedFor;

    private readonly Dictionary<string, (List<AirPoint> pts, string note)?> _coneVec = new();
    private object? _coneVecFor;

    /// <summary>The share of a departure's way, 1.5 to 40 nm along it, that's inside where real departures off this runway fly, going its way there
    /// (the real band; counted as far as the band goes that way). NaN without a band.</summary>
    private double SidInBand(RunwayEnd rwy, List<AirPoint> pts)
    {
        if (!UseAirCore || Bands?.For(rwy.Ident, false) is not { } band) return double.NaN;
        var nm = Geo2.MPerNm; double run = 0; int n = 0, ok = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var d = pts[i].P - pts[i - 1].P; var len = d.Length;
            if (len < 1) continue;
            for (var s = 0.25 * nm; s < len; s += 0.5 * nm)
            {
                var at = (run + s) / nm;
                if (at < 1.5 || at > 40) continue;
                n++;
                var p = pts[i - 1].P + d * (s / len);
                // A turn at a fix is flown inside the corner: the spot beside it counts too.
                if (RealBands.Look(band, p, d.Bearing).Inside || Math.Min(s, len - s) < 2.5 * nm && new[] { -25, 25 }.Any(x => RealBands.Look(band, p, Geo2.Norm(d.Bearing + x)).Inside)) ok++;
            }
            run += len;
        }
        return n < 10 ? double.NaN : (double)ok / n;
    }

    /// <summary>How far a way out turns one way in its first 150 nm (degrees).</summary>
    private static double ComesRound(PathGeom path)
    {
        var l = new List<V2>();
        for (var s = 0.0; s < Math.Min(path.Length, 150 * Geo2.MPerNm); s += 0.5 * Geo2.MPerNm) l.Add(path.At(s).p);
        return LoopGuard.Turning(l);
    }

    private void PlanDeparture(Flight f)
    {
        var rwy = f.Rwy!;
        f.DepPlanRwy = rwy;
        f.SidKind = ""; f.DepConeNote = ""; f.DepCharted = null;
        var pts = new List<AirPoint> { new(rwy.FarEnd, ""), new(rwy.FarEnd + rwy.Dir * Geo2.MPerNm, "") };
        f.DepRoute = "";
        var sid = PickSid(f, rwy, out var sidLegs);
        var vectors = sid is null;
        var holeNote = "";
        if (sid is not null && SidHoles(sidLegs) is { Count: > 0 } holes)
        {
            // Never half-flown (user, 9 Dec): a SID with fixes that have no position is flown as real departures fly it.
            holeNote = $"{sid.Name} has fixes with no position ({string.Join(", ", holes)}) — flying the real-data path instead";
            f.DepRoute = sid.Name + " (as real departures fly it)";
            sid = null; sidLegs = new(); vectors = true;
        }
        if (sid is not null && sidLegs.Count > 0)
        {
            var sp = Apt.LegsToPoints(sidLegs, rwy.FarEnd, rwy.ElevationFt + 400, out var endsInVectors, hybrid: true);
            // Ignore points behind the runway end (some SIDs begin with the runway fix).
            sp = sp.Where(p => rwy.Along(p.P) > rwy.LengthM + Geo2.MPerNm + 300 || (p.P - rwy.FarEnd).Length > 4000).ToList();
            // A SID that ends "fly heading, expect vectors" (LGA's): the made-up 5 nm on the heading goes, and the real
            // vectors learned for this runway and direction take over (below).
            if (endsInVectors && sp.Count > 0 && Learned is not null) { sp.RemoveAt(sp.Count - 1); vectors = true; }
            // How the SID is flown (user, 7 Dec: "Once in the air … adsb data on radar vector or hybrid SIDS AND/OR follow
            // the SID if its a pilot nav SID"; "Lets do SIDS as published for Pilot Nav SIDS, as they usually protect
            // STARS"): a pilot-nav SID exactly as published; a hybrid one's vectored part (to the fix where pilot
            // navigation starts, or a later one, as controllers clear them direct) chosen against where real departures
            // fly — the real-data cone — keeping the published fixes from there on.
            f.SidKind = SidKind(sidLegs);
            var charted0 = sp.ToList();
            if (f.SidKind == "hybrid" && sp.Count > 0 && DepCone(rwy, BearingTo(f.Other) ?? sp[^1].P.Bearing) is { } dcone && HybridParts(sidLegs, sp) is { } hp
                && ConeVectors(dcone, rwy, pts.Concat(hp.pre).ToList(), hp.tails,
                       $"{rwy.Ident}|{sid.Name}|{string.Join(",", sp.Select(q => q.Fix))}|{Math.Round(Geo2.Norm(BearingTo(f.Other) ?? sp[^1].P.Bearing) / 15) % 24}", hp.published) is { } cv)
            {
                sp = hp.pre.Concat(cv.pts).ToList();
                f.DepConeNote = cv.note;
            }
            f.DepCharted = charted0.Count == 0 ? null : pts.Concat(charted0).ToList();
            if (sp.Count > 0) { pts.AddRange(sp); f.DepRoute = sid.Name; }
            // The real-data safety net (option A, 70%): the departure as built is checked against where real departures
            // this way fly (its first 25 nm); less than 70% inside, it flies the real-data path instead — the vectors
            // real departures this way fly, chosen below.
            var sbWant = BearingTo(f.Other) ?? (pts.Count > 2 ? pts[^1].P.Bearing : (double?)null);
            if (sbWant is double sb && (DepReference(rwy, f.Other, BearingTo(f.Other))?.Cone ?? DepCone(rwy, sb)) is { } scone)
            {
                var ins = scone.Score(pts.Select(q => q.P).ToList(), 25).inside;
                // Not on the new core: real departures on other SIDs to the same place say nothing about this one; it's held to its own (below).
                // (KDEN SWA131, 1 Jan: EPKEE7 off 17L, flown by 90 real ones, "as built" left out for the vectors of the rest).
                if (ins < 0.70 && !(UseAirCore && f.SidKind is "pilot-nav" or "hybrid" && NamesFixes(sid, rwy)))
                {
                    holeNote = $"{sid.Name} as built was {ins:0%} inside real departures — flying the real-data path instead";
                    pts.RemoveRange(2, pts.Count - 2);
                    f.DepRoute = sid.Name + " (as real departures fly it)";
                    f.SidKind = ""; f.DepConeNote = "";
                    vectors = true;
                }
            }
        }
        // The real departures off this runway to this destination (user, 12 Dec): vectors chosen in their cone towards
        // where their typical path is 25 and 40 nm out, then that path on to 100 nm; the typical path itself if no
        // vectors fit.
        var dref = DepReference(rwy, f.Other, BearingTo(f.Other));
        f.DepRef = dref;
        if (vectors && dref is not null)
        {
            var from = pts[^1].P;
            var typ = dref.Typical;
            double Along(int k) { var d = 0.0; for (var m = 1; m <= k && m < typ.Count; m++) d += (typ[m] - typ[m - 1]).Length; return d; }
            var cum = Enumerable.Range(0, typ.Count).Select(Along).ToList();
            var targets = new List<List<AirPoint>>();
            foreach (var dNm in new[] { 25.0, 40.0 })
            {
                var k = cum.FindIndex(c => c >= dNm * Geo2.MPerNm);
                if (k > 0) targets.Add(typ.Skip(k).Select(q => new AirPoint(q, "")).ToList());
            }
            if (targets.Count > 0 && ConeVectors(dref.Cone, rwy, pts, targets.Select(t => t.Take(1).ToList()).ToList(), $"{rwy.Ident}|ref|{f.Other}|{pts.Count}") is { } rv)
            {
                pts.AddRange(rv.pts);
                var lastD = (rv.pts.Count > 0 ? rv.pts[^1].P : from);
                var kk = typ.Select((q, k) => (q, k)).OrderBy(x => (x.q - lastD).Length).First().k;
                pts.AddRange(typ.Skip(kk + 1).Where(q => q.Length > lastD.Length - 500).Select(q => new AirPoint(q, "")));
                f.DepConeNote = rv.note + " — " + dref.How + (holeNote.Length > 0 ? $" ({holeNote})" : "");
            }
            else
            {
                var simp = Simplify(typ, 0.3 * Geo2.MPerNm);
                pts.AddRange(simp.Where(q => rwy.Along(q) > rwy.LengthM + Geo2.MPerNm).Select(q => new AirPoint(q, "")));
                f.DepConeNote = "the typical real path — " + dref.How + (holeNote.Length > 0 ? $" ({holeNote})" : "");
            }
            if (f.DepRoute.Length == 0) f.DepRoute = "vectors";
            if (f.SidKind.Length == 0) f.SidKind = "vectors";
            vectors = false;
        }
        // Radar vectors (no SID, a radar-vector SID, or a SID that ends in vectors), chosen against the real-data cone:
        // from where the SID leaves off, the vectors real departures to this direction fly.
        if (vectors && BearingTo(f.Other) is double vb && DepCone(rwy, vb) is { } vcone)
        {
            var from = pts[^1].P;
            // Departures going the same general way get the same vectors (9 Dec, KSLC: DAL50 and DAL1623, 2 min 43 s
            // apart off 16L, given different ones that met at 5,000 ft): their direction in 30° steps.
            var bkt = Math.Round(vb / 30) * 30;
            var targets = new List<List<AirPoint>>();
            foreach (var dNm in new[] { 20.0, 30.0 })
            {
                var q = from + V2.FromBearing(bkt, dNm * Geo2.MPerNm);
                if (q.Length > from.Length) targets.Add(new List<AirPoint> { new(q, "") });
            }
            if (targets.Count > 0 && ConeVectors(vcone, rwy, pts, targets, $"{rwy.Ident}|vec|{(f.DepRoute.Length > 0 ? f.DepRoute : "-")}|{bkt}|{pts.Count}") is { } vv)
            {
                pts.AddRange(vv.pts);
                f.DepConeNote = vv.note + (holeNote.Length > 0 ? $" ({holeNote})" : "");
                if (f.DepRoute.Length == 0) f.DepRoute = "vectors";
                vectors = false;
                if (f.SidKind.Length == 0) f.SidKind = "vectors";
            }
        }
        // Radar-vector departures as the airport's controllers really give them (M6): the typical path off this
        // runway towards the flight's direction, learned from real tracks, from where the SID (if any) leaves off.
        if (vectors && LearnedDeparture(rwy, BearingTo(f.Other) ?? rwy.Heading) is { Count: > 2 } lp0)
        {
            // Smoothed: the learned path is a median position every nm, and a thin or mixed direction bin wiggles.
            var lp = Simplify(lp0, 0.3 * Geo2.MPerNm);
            var from = pts[^1].P;
            var k = 0; var best = double.MaxValue;
            for (var i = 0; i < lp.Count; i++) { var d = (lp[i] - from).Length; if (d < best && lp[i].Length > from.Length - 500) { best = d; k = i; } }
            var keep = pts.Count;
            foreach (var q in lp.Skip(k + 1)) if (q.Length > from.Length) pts.Add(new AirPoint(q, ""));
            // Never a loop (21 Nov, KORD: KAL233 off 27C for Seattle "turns 365° in its first 25 nm"): a learned path
            // that turns through more than 200° is dropped for the plain turn towards the destination below.
            if (TotalTurn(pts.Select(p => p.P).ToList(), 25 * Geo2.MPerNm) > 200) pts.RemoveRange(keep, pts.Count - keep);
            else if (f.DepRoute.Length == 0) f.DepRoute = "vectors";
        }
        // Vectors as this airport's controllers give them (learned numbers, LAIA's own path): straight on to where real
        // departures are first turned, the heading they're given, then on course towards the destination from where
        // real traffic is turned on course.
        if (vectors && pts.Count <= 2 && !CopyRealTracks && DepartureVectors(rwy, BearingTo(f.Other) ?? rwy.Heading) is { } dv)
        {
            var nm = Geo2.MPerNm;
            var turnPt = rwy.FarEnd + rwy.Dir * (dv.turnAtNm * nm);
            pts.Add(new AirPoint(turnPt, ""));
            var onPt = turnPt + V2.FromBearing(dv.heading, Math.Max(2 * nm, (dv.onCourseNm - dv.turnAtNm) * nm));
            pts.Add(new AirPoint(onPt, ""));
            var bt = BearingTo(f.Other) ?? dv.heading;
            var toward = Geo2.Norm(dv.heading + Math.Clamp(Geo2.Diff(dv.heading, bt), -90, 90));
            pts.Add(new AirPoint(onPt + V2.FromBearing(toward, 25 * nm), ""));
            f.DepRoute = $"vectors (runway heading {dv.turnAtNm:0.#} nm, heading {dv.heading:000}, on course {dv.onCourseNm:0} nm out — as {dv.n} real departures)";
        }
        // No real departures this way: the nearest direction that has them, turning the way they turn (user, 12 Dec).
        if (pts.Count <= 2 && BearingTo(f.Other) is double nb)
            foreach (var db in Enumerable.Range(1, 12).SelectMany(k => new[] { k * 15.0, -k * 15.0 }))
            {
                if (DepCone(rwy, nb + db) is not { } ncone) continue;
                var from = pts[^1].P;
                var tg = new List<List<AirPoint>> { new() { new AirPoint(from + V2.FromBearing(Geo2.Norm(nb + db), 25 * Geo2.MPerNm), "") } };
                if (ConeVectors(ncone, rwy, pts, tg, $"{rwy.Ident}|near|{Math.Round(Geo2.Norm(nb + db) / 15)}|{pts.Count}") is { } nv)
                {
                    pts.AddRange(nv.pts);
                    pts.Add(new AirPoint(pts[^1].P + V2.FromBearing(nb, 25 * Geo2.MPerNm), ""));
                    f.DepConeNote = nv.note + $" — the nearest way real departures off {rwy.Ident} go ({Geo2.Norm(nb + db):000}°; none toward {nb:000}°), then on course";
                    if (f.DepRoute.Length == 0) f.DepRoute = "vectors";
                    if (f.SidKind.Length == 0) f.SidKind = "vectors";
                }
                break;
            }
        if (pts.Count <= 2)
        {
            var straight = rwy.FarEnd + rwy.Dir * (4 * Geo2.MPerNm);
            pts.Add(new AirPoint(straight, ""));
            // Towards the destination (at most 120° each way off the runway heading), else a turn out of 30–90°. (Geo2.Diff(a, b)
            // is b − a: the turn from the runway heading to the destination is Diff(heading, destination) — 12 Dec, KORD 22L:
            // it was the other way round, so east-bound departures turned right to 341° instead of left to 101°.)
            var turn = BearingTo(f.Other) is { } bt
                ? Geo2.Norm(rwy.Heading + Math.Clamp(Geo2.Diff(rwy.Heading, bt), -120, 120))
                : Geo2.Norm(rwy.Heading + (Rng.NextDouble() < 0.5 ? -1 : 1) * (30 + Rng.NextDouble() * 60));
            pts.Add(new AirPoint(straight + V2.FromBearing(turn, 25 * Geo2.MPerNm), ""));
            if (f.DepRoute.Length == 0) f.DepRoute = "vectors";
            Log($"{f.Callsign}: no real departures off {rwy.Ident} to go by — runway heading 4 nm, then a turn to {turn:000}° toward {f.Other} (LAIA's own fallback)");
        }
        // Every departure checked against the real departures before it flies it (user, 12 Dec — the safety net had been
        // for SIDs only, so a way 13% in the real lanes took off): less than 70% of its first 25 nm in the lanes of the real
        // departures off this runway to this destination → their typical path instead, logged.
        if (dref is not null && pts.Count > 2)
        {
            var sc = dref.Cone.Score(pts.Select(q => q.P).ToList(), 25).inside;
            if (sc < 0.70)
            {
                var was = f.DepRoute;
                pts.RemoveRange(2, pts.Count - 2);
                pts.AddRange(Simplify(dref.Typical, 0.3 * Geo2.MPerNm).Where(q => rwy.Along(q) > rwy.LengthM + Geo2.MPerNm).Select(q => new AirPoint(q, "")));
                f.DepConeNote = $"the typical real path — {dref.How} (the way built was only {sc:0%} in their lanes{(was.Length > 0 ? $": {was}" : "")})";
                f.DepRoute = "vectors"; f.SidKind = "vectors";
            }
        }
        // The air core's real median way out where the runway has a band (step 2, 29 Dec) — planned here, before the release,
        // so the take-off checks (diverging from a parallel, the way clear) judge the way it will really fly (29 Dec, KMSP:
        // planned on the old way, DAL2558 was released off 12L beside the pilot on 12R and flew the air core's way at him).
        f.AirCore = false;
        // Its published SID first (user, 1 Jan: "departures out of DEN arent flying their assigned SIDS" — every one was given the median way of
        // all departures toward its destination, whatever its SID: EPKEE7 off 08 missed its fixes by 4–20 nm): flown as published where that's
        // where real departures off this runway fly, which it checks; the median way only for vectors, or a SID real traffic here doesn't fly.
        if (UseAirCore && !f.Test && sid is not null && f.DepRoute == sid.Name && f.SidKind is "pilot-nav" or "hybrid" && pts.Count > 2 && Bands?.For(rwy.Ident, false) is not null && NamesFixes(sid, rwy))   // radar-vector SIDs: the real way out
        {
            // Held to the real flights on this SID off this runway (ProcedureCone.cs); under 10 of them, as charted (user, 1 Jan: no data for the pairing —
            // a runway that uses that departure (DepartureRunwayFor), and "if that's not available then just fly the charted departure as depicted").
            var (sn, sin) = SidCone(rwy, sid.Name, pts);
            if (sn >= 10 && sin < 0.85 && SidTypical(rwy, sid.Name, pts) is { } typ)
            {
                var end = typ[^1];
                var rest = pts.Where(q => q.P.Length > end.Length + 2 * Geo2.MPerNm).ToList();
                var charted = pts;
                pts = pts.Take(2).Concat(Simplify(typ, 0.3 * Geo2.MPerNm).Where(q => rwy.Along(q) > rwy.LengthM + Geo2.MPerNm).Select(q => new AirPoint(q, ""))).Concat(rest).ToList();
                if (LoopGuard.Turning(pts.Select(q => q.P)) >= 300) pts = charted;   // joined up, it would come round: as charted
                else Log($"{f.Callsign}: {sid.Name} off {rwy.Ident} as published is {sin:0%} where the {sn} real departures on it fly — flown as the most usual of them");
                if (!ReferenceEquals(pts, charted)) f.DepConeNote = $"as the most usual of {sn} real departures on it";
            }
            {
                var fine = new List<V2> { pts[0].P };
                for (var i = 1; i < pts.Count; i++) { var d = pts[i].P - pts[i - 1].P; var n = Math.Max(1, (int)Math.Ceiling(d.Length / Geo2.MPerNm)); for (var k = 1; k <= n; k++) fine.Add(pts[i - 1].P + d * ((double)k / n)); }
                f.AirCoreWay = new AirCore.Way(fine, fine.Select(_ => double.NaN).ToList(), fine.Select(_ => double.NaN).ToList(), 0, 0, "its published SID");
                f.AirCore = true;
            }
        }
        if (!f.AirCore && UseAirCore && sid is not null && f.DepRoute == sid.Name && !NamesFixes(sid, rwy) && Bands?.For(rwy.Ident, false) is not null) { f.DepRoute = sid.Name + " (radar vectors, as real departures)"; f.SidKind = "vectors"; }
        if (!f.AirCore && AirCoreDeparture(f, rwy) is { } acPts) { pts = acPts; f.AirCore = true; f.DepRoute = (f.DepRoute.Length > 0 ? f.DepRoute + " " : "") + $"({(f.AirCoreWay?.How is { } wh && wh.Length > 0 ? wh : "as real departures")})"; }
        // Never a way out that turns more than real departures off this runway do (1 Jan, KMSP SKW3790, a zigzag of 400° in 25 nm): runway heading to a safe
        // height, then straight to the first fix it has left.
        if (UseAirCore && !f.Test && pts.Count > 3 && Bands?.For(rwy.Ident, false) is { } tb && f.AirCoreWay?.How != "its published SID" && f.SidKind is not "pilot-nav")
        {
            var most = AirCore.MostTurn(tb); var turns = AirCore.Turned(pts.Select(q => q.P));
            if (turns > most)
            {
                var last = pts.Skip(2).FirstOrDefault(q => q.P.Length > 20 * Geo2.MPerNm) is { P.Length: > 1 } fx ? fx : pts[^1];
                Log($"{f.Callsign}: its way out turned {turns:0}° in all, real departures off {rwy.Ident} no more than {most:0}° — not flown; runway heading, then direct");
                pts = new List<AirPoint> { pts[0], new(rwy.FarEnd + rwy.Dir * (4 * Geo2.MPerNm), ""), last };
                f.AirCore = false; f.AirCoreWay = null; f.DepRoute = "vectors"; f.SidKind = "vectors";
            }
        }
        f.DepPlan = pts;
        // The course about 4 nm after the runway end (for diverging-departure spacing).
        var want = 4 * Geo2.MPerNm; var run = 0.0; var course = rwy.Heading;
        for (var i = 0; i + 1 < pts.Count; i++)
        {
            var seg = pts[i + 1].P - pts[i].P;
            if (seg.Length < 1) continue;
            course = seg.Bearing;
            run += seg.Length;
            if (run >= want) break;
        }
        f.DepCourse = course;
    }

    /// <summary>For the tests: the departure's route and climb planned as at the start of its take-off roll.</summary>
    internal void PlanTakeoffForTest(Flight f) => StartTakeoff(f);

    private void StartTakeoff(Flight f)
    {
        var rwy = f.Rwy!;
        EnsureDeparturePlan(f);
        if (Math.Abs(rwy.Offset(f.Pos)) > 60 || rwy.Along(f.Pos) < -60 || rwy.Along(f.Pos) > rwy.LengthM * 0.6)
            Log($"{f.Callsign}: WARNING starting the take-off roll off runway {rwy.Ident}'s centreline ({rwy.Offset(f.Pos):0} m aside, {rwy.Along(f.Pos):0} m along)");
        var pts = new List<AirPoint> { new(f.Pos, "") };
        pts.AddRange(f.DepPlan!);
        f.Route = f.DepRoute;
        (f.TopAltFt, f.TopSource) = TopAltitude(f.DepRoute);
        // The arrivals'-floor guess never holds a departure lower than real ones off this runway fly (agreed 27 Dec, KSJC:
        // SWA4387 levelled at 2,000 ft "under the arrivals' lowest", where real 30R departures are at 2,100–2,700 ft by
        // 4 nm and 3,655–4,405 by 6): with real departures known, no corridor top below their lower edge 10 nm out.
        if (f.TopSource.StartsWith("under the arrivals") && f.DepRef is { } drTop && drTop.AltLo.Length > 10 && !double.IsNaN(drTop.AltLo[10])
            && drTop.AltLo[10] > f.TopAltFt + 500)
        {
            Log($"{f.Callsign}: no level-off at {f.TopAltFt:N0} ft under the arrivals — real departures here are at {drTop.AltLo[10]:N0} ft or more 10 nm out");
            f.TopAltFt = double.NaN; f.TopSource = "";
        }
        // An air-core departure never levels off lower than any real departure there (29 Dec, SJC: held under the arrivals,
        // a third of its points were below the real band): the level-off no lower than the band's lowest 10 nm out.
        if (f.AirCore && !double.IsNaN(f.TopAltFt) && f.AirCoreWay is { } aw && Bands?.For(rwy.Ident, false) is { } dband)
        {
            double run = 0; V2 at10 = aw.Pts[^1]; var d10 = rwy.Heading;
            for (var i = 1; i < aw.Pts.Count; i++) { run += (aw.Pts[i] - aw.Pts[i - 1]).Length / Geo2.MPerNm; if (run >= 10) { at10 = aw.Pts[i]; d10 = (aw.Pts[i] - aw.Pts[i - 1]).Bearing; break; } }
            var lb = RealBands.Look(dband, at10, d10);
            if (lb.Inside && !double.IsNaN(lb.AltLo) && lb.AltLo > f.TopAltFt + 300)
            {
                Log($"{f.Callsign}: no level-off at {f.TopAltFt:N0} ft ({f.TopSource}) — real departures here are at {lb.AltLo:N0} ft or more 10 nm out; {Math.Ceiling(lb.AltLo / 1000) * 1000:N0} ft instead");
                f.TopAltFt = Math.Ceiling(lb.AltLo / 1000) * 1000;
            }
        }
        f.ClimbReleased = double.IsNaN(f.TopAltFt);
        // Keep going 30 nm past the last point so the path never runs out before the aircraft is removed.
        var last = pts[^1].P; var prev = pts[^2].P;
        pts.Add(new AirPoint(last + (last - prev).Unit * (30 * Geo2.MPerNm), ""));
        f.Path = DeparturePath(pts.Select(p => p.P).ToList(), out var depMap, rwy);
        // The last look (1 Jan: five departures off KLAX 24L flew a full circle): a way out that comes round is flown as its SID is charted.
        if (f.AirCore && f.DepCharted is { Count: > 2 } ch && ComesRound(f.Path) is var cr && cr >= 240)
        {
            var cp = new List<AirPoint> { new(f.Pos, "") }; cp.AddRange(ch);
            var l3 = cp[^1].P; cp.Add(new AirPoint(l3 + (l3 - cp[^2].P).Unit * (30 * Geo2.MPerNm), ""));
            var cpath = DeparturePath(cp.Select(q => q.P).ToList(), out var cmap, rwy);
            if (ComesRound(cpath) < cr - 30)
            {
                Log($"{f.Callsign}: {f.DepRoute} as built turns {cr:0}° one way — flown as charted ({ComesRound(cpath):0}°)");
                f.Path = cpath; depMap = cmap; pts = cp;
            }
        }
        // A turning budget from the real departures it's flown like (user, 15 Dec, KEWR 04L: 16 of 17 departures turned
        // 312–612° in their first 25 nm and came back within 2–4.6 nm of the field at 7,500–10,700 ft; of 800 real 04L
        // departures the middle turned 195°, 90% under 318°, and 8% came back like that): turning more than 90% of them
        // do, it flies their typical path instead (logged); whichever turns less is kept.
        if (!f.AirCore && f.DepRef is { } drb && !f.Test && DepTurnP90(drb) is var p90 && !double.IsNaN(p90))
        {
            var built = PathTurn(f.Path, 25);
            if (built > Math.Max(p90, 200))
            {
                var tp = new List<AirPoint> { new(f.Pos, ""), new(rwy.FarEnd, ""), new(rwy.FarEnd + rwy.Dir * Geo2.MPerNm, "") };
                tp.AddRange(Simplify(drb.Typical, 0.3 * Geo2.MPerNm).Where(q => rwy.Along(q) > rwy.LengthM + Geo2.MPerNm).Select(q => new AirPoint(q, "")));
                if (tp.Count > 3)
                {
                    var l2 = tp[^1].P; var p2 = tp[^2].P;
                    tp.Add(new AirPoint(l2 + (l2 - p2).Unit * (30 * Geo2.MPerNm), ""));
                    var alt = DeparturePath(tp.Select(q => q.P).ToList(), out var altMap, rwy);
                    var altTurn = PathTurn(alt, 25);
                    if (altTurn < built)
                    {
                        Log($"{f.Callsign}: departure as built turns {built:0}° in its first 25 nm — more than 90% of real departures ({p90:0}°, {drb.How}); flying their typical path instead ({altTurn:0}°)");
                        f.Path = alt; depMap = altMap; pts = tp;
                        f.Route = f.DepRoute = (f.DepRoute.Length > 0 ? f.DepRoute + " " : "") + "(as real departures fly it)";
                    }
                }
            }
        }
        CheckLoops(f, "departure route");
        // How near its path goes to its SID's fixes (1 Jan: nothing showed they weren't flown).
        if (pts.Where(q => q.Fix.Length > 0 && q.P.Length < 60 * Geo2.MPerNm).ToList() is { Count: > 0 } fixes && f.Path is { } sp1)
            Log($"{f.Callsign}: {f.DepRoute} off {rwy.Ident} flown past {string.Join(", ", fixes.Select(q => $"{q.Fix} {(sp1.At(sp1.Project(q.P)).p - q.P).Length / Geo2.MPerNm:0.0}"))} nm");
        SetSpeedLimits(f, pts, depMap);
        if (f.AirCore) AirCoreClimbLimits(f, rwy);
        else if (f.DepRef is { } dr2) RealClimbBand(f, rwy, dr2); else RealClimbCeilings(f, rwy);
        f.DepRefS0 = f.Path.Project(rwy.FarEnd);
        f.S = 0;
        f.Stops.Clear();
        // A rolling take-off keeps the speed it turned onto the runway with (no stop and lurch).
        var rollingStart = f.Phase == "lining up" && f.Gs > 1;
        f.Ias = rollingStart ? f.Gs + Math.Max(0, Wind.Headwind(rwy.Heading)) : 0;
        f.Gs = rollingStart ? f.Gs : 0;
        f.SetPhase("takeoff roll", Time);
        f.DepReport = TakeoffReport(f);
        if (f.CrossNote.Length > 0) { Log($"{f.Callsign}: rolling on {f.Rwy!.Ident}{f.CrossNote}"); f.CrossNote = ""; f.CrossNoteT = double.MaxValue; }
    }

    /// <summary>
    /// Real traffic's heights along the whole way in (user, 10 Dec, KEWR: "even if LAIA couldn't read the chart, the descent
    /// profile should be evident in the ADS-B data" — real FQM3 arrivals cross 30 nm out at 6,500–6,850 ft, LAIA's at
    /// 10,600–11,800). Every 3 nm from where it is to 8 nm out, the middle half of the real arrivals to this runway near
    /// there going the same way: no higher than the higher-than-most (3 in 4 lower) + 300 ft, and — where at least ten
    /// passed — no lower than the lower-than-most (1 in 4 lower) − 300 ft. Published restrictions win: nothing within 2 nm
    /// of a published limit, no ceiling under a published floor still ahead, none so soon after a published floor that it
    /// couldn't be met at 300 ft per nm, and no floor above a published "at or below" ahead or above what a normal descent
    /// still allows for the miles left. Where the data is thin, LAIA's own descent (a logged fallback) decides.
    /// Close in (within 12 nm of the runway) a ceiling far under its own descent is still skipped (27 Nov, KJFK: a real
    /// downwind crossing the final 2 nm out became a ceiling 25 flying miles from landing).
    /// Applied after every plan and re-plan of an arrival's way in.
    /// </summary>
    private void RealDescentBand(Flight f, RunwayEnd rwy, double fromS = double.NaN)
    {
        if (Learned is not { Samples.Count: > 0 } || f.Path is null || f.AirCore) return;
        var published = f.AltLimits.ToList();
        var nmR = Geo2.MPerNm;
        int ceilings = 0, floors = 0, pairUsed = 0;
        // Every mile, aimed at the real median (user, 10 Dec, BGR–ORD: limits 300 ft outside the middle half were ridden at
        // their edges — 3,500 ft, the floor, was the commonest "too low" height — and checked only every 3 nm, late
        // descents stayed 600–900 ft high from 40 to 23 nm out): no higher than the median + 100–150 ft (never above the
        // middle half's top unless the band is narrower than that) and no lower than the middle half's bottom (or the
        // median − 100 ft on a level stretch).
        for (var sR = double.IsNaN(fromS) ? f.S : Math.Max(f.S, fromS); sR < f.ThrS - 8 * nmR; sR += 1 * nmR)
        {
            var at = f.Path.At(sR);
            var hi = RealAltAt(rwy, at.p, at.dir, "arrival", 0.75, 5);
            if (double.IsNaN(hi))
            {
                // Beyond the real arrivals (they're learned within 45 nm): the real flights between its two airports — their
                // median height along their route (user, 15 Dec, KEWR: UAL1659, taken over 310 nm out, came down by
                // LAIA's own 3-to-1 rule while the real FQM3 traffic starts down earlier). Their median ± a margin, only
                // where they're already coming down (at cruise its level is the direction level's); published limits win.
                var pmd = PairAltAt(f, at.p);
                if (double.IsNaN(pmd) || pmd > (f.CruiseFt > 0 ? f.CruiseFt : f.AltFt) - 500 || (at.p - rwy.Threshold).Length / nmR < 40) continue;
                if (published.Any(c => Math.Abs(c.S - sR) < 2 * nmR && (c.Max > 0 || c.Min > 0))) continue;
                var pceil = Math.Ceiling((pmd + 500) / 100) * 100;
                var pfloorAhead = published.Where(c => c.S >= sR && c.Min > 0).Select(c => c.Min).DefaultIfEmpty(0).Max();
                f.AltLimits.Add((sR, 0, Math.Max(pceil, pfloorAhead))); ceilings++; pairUsed++;
                var pfloor = Math.Floor((pmd - 1500) / 100) * 100;
                var pcap = published.Where(c => c.S >= sR && c.Max > 0).Select(c => c.Max + (c.S - sR) / nmR * 300).DefaultIfEmpty(double.MaxValue).Min();
                var preach = rwy.ElevationFt + (f.ThrS - sR) / nmR * 340 - 500;
                pfloor = Math.Min(pfloor, Math.Min(pcap, preach));
                if (pfloor > rwy.ElevationFt + 1500 && pfloor < f.AltFt + 100) { f.AltLimits.Add((sR, pfloor, 0)); floors++; }
                continue;
            }
            var md = RealAltAt(rwy, at.p, at.dir, "arrival", 0.5, 5);
            var lo = RealAltAt(rwy, at.p, at.dir, "arrival", 0.25, 10);
            if (!double.IsNaN(lo)) lo = Math.Min(lo, md - 100);
            var left = (f.ThrS - sR) / nmR;
            if (published.Any(c => Math.Abs(c.S - sR) < 2 * nmR && (c.Max > 0 || c.Min > 0))) continue;   // a published one right there
            var ceil = Math.Ceiling(Math.Max(md + 100, Math.Min(hi, md + 150)) / 100) * 100;
            var radialNm = (at.p - rwy.Threshold).Length / nmR;
            var skipCeil = radialNm < 12 && ceil < ProfileLow(rwy, left) - 1500;
            if (!skipCeil)
            {
                var floorAhead = published.Where(c => c.S >= sR && c.Min > 0).Select(c => c.Min).DefaultIfEmpty(0).Max();
                var behind = published.Where(c => c.S < sR && c.Min > 0).Select(c => c.Min - (sR - c.S) / nmR * 300).DefaultIfEmpty(0).Max();
                f.AltLimits.Add((sR, 0, Math.Max(Math.Max(ceil, floorAhead), behind)));
                ceilings++;
            }
            if (!double.IsNaN(lo))
            {
                var floor = Math.Floor(lo / 100) * 100;
                var capAhead = published.Where(c => c.S >= sR && c.Max > 0).Select(c => c.Max + (c.S - sR) / nmR * 300).DefaultIfEmpty(double.MaxValue).Min();
                // Within 15 nm a floor may sit just under the glidepath (user, 13 Dec, KSEA: LAIA's arrivals got onto the
                // glideslope 6.3 nm out at about 2,400 ft, real ones 7–13 nm out — they're level a little under the path
                // and meet it from below); further out the margin for a normal descent stays.
                var reachable = left <= 15 ? rwy.ElevationFt + 50 + left * 318 - 100 : rwy.ElevationFt + left * 340 - 500;   // (300 ft/nm until 13 Dec held floors 1,000–2,000 ft under real KSEA arrivals 30–45 nm out)
                floor = Math.Min(floor, Math.Min(capAhead, reachable));
                if (floor > rwy.ElevationFt + 1500 && floor < f.AltFt + 100) { f.AltLimits.Add((sR, floor, 0)); floors++; }
            }
        }
        f.AltLimits.Sort((x, y) => x.S.CompareTo(y.S));
        f.RealBandNote = ceilings + floors > 0 ? $"real heights: {ceilings} ceilings, {floors} floors{(pairUsed > 0 ? $" ({pairUsed} of the ceilings from the real flights {f.Other}–{Apt.Icao} beyond 40 nm)" : "")}"
            : f.ThrS - f.S < 9 * nmR ? "real heights: re-planned inside 8 nm — nothing left to apply them to"
            : "real heights: too few real arrivals here — LAIA's own descent";
    }

    /// <summary>The real flights between this arrival's two airports (the LAIA Collector's pair route): their median height
    /// at the route point nearest a place, when the route passes within 15 nm of it; NaN otherwise.</summary>
    private double PairAltAt(Flight f, V2 p)
    {
        if (string.IsNullOrEmpty(f.Other) || PairRoutes.Get(f.Other, Apt.Icao) is not { } rt || rt.Lat.Length < 3) return double.NaN;
        if (!_pairPts.TryGetValue(rt, out var pts))
        {
            pts = new V2[rt.Lat.Length];
            for (var i = 0; i < pts.Length; i++) pts[i] = Apt.Map.ToXY(rt.Lat[i], rt.Lon[i]);
            lock (_pairPts) _pairPts[rt] = pts;
        }
        var best = double.MaxValue; var bi = -1;
        for (var i = 0; i < pts.Length; i++) { var d = (pts[i] - p).Length; if (d < best) { best = d; bi = i; } }
        return bi >= 0 && best <= 15 * Geo2.MPerNm ? rt.Alt[bi] : double.NaN;
    }
    private readonly Dictionary<PairRoutes.Route, V2[]> _pairPts = new(ReferenceEqualityComparer.Instance as IEqualityComparer<PairRoutes.Route>);

    /// <summary>
    /// The real height band applied again to the way in as it now is (user, 13 Dec, KORD–KSEA: a downwind extension or
    /// hold kept the old heights, mapped onto the new, longer way): the published restrictions still ahead (the checks
    /// carry them) and the real band worked out afresh from where it is.
    /// </summary>
    private void ReapplyRealBand(Flight f, double fromS = double.NaN)
    {
        if (f.Kind != "arrival" || f.Rwy is not { } rwy || f.Path is null) return;
        f.AltLimits = f.Checks.Where(c => c.S > f.S && (c.Min > 0 || c.Max > 0)).Select(c => (c.S, c.Min, c.Max)).ToList();
        RealDescentBand(f, rwy, fromS);
    }

    /// <summary>
    /// Climbs as the real departures it's flown like (user, 10 and 12 Dec: real heights "for arrivals and departures"):
    /// every nm from 2 nm past the runway, no higher than their median + 150 ft (or the top of their middle half, if
    /// that's higher) and — where it can make it at a normal climb — no lower than the bottom of their middle half, so it
    /// levels where they level. Published restrictions win (none within 2 nm of one, no ceiling under a published floor
    /// ahead within 10 nm, no floor above a published "at or below" ahead).
    /// </summary>
    private void RealClimbBand(Flight f, RunwayEnd rwy, DepRefSet dr)
    {
        if (f.Path is not { } path) return;
        var nm = Geo2.MPerNm;
        var published = f.AltLimits.ToList();
        var s0 = path.Project(rwy.FarEnd);
        int c = 0, fl = 0;
        for (var k = 2; k < dr.AltMid.Length; k++)
        {
            var sR = s0 + k * nm;
            if (sR >= path.Length) break;
            if (double.IsNaN(dr.AltMid[k])) continue;
            if (published.Any(p => Math.Abs(p.S - sR) < 2 * nm && (p.Max > 0 || p.Min > 0))) continue;
            var ceil = Math.Ceiling(Math.Max(dr.AltMid[k] + 150, dr.AltHi[k]) / 100) * 100;
            var pubFloor = published.Where(p => p.Min > 0 && p.S >= sR - 1 && p.S < sR + 10 * nm).Select(p => p.Min).DefaultIfEmpty(0).Max();
            if (ceil >= pubFloor) { f.AltLimits.Add((sR, 0, ceil)); c++; }
            var floor = Math.Floor(dr.AltLo[k] / 100) * 100;
            // Reachable at the type's best climb at about 230 kt over the ground (13 Dec: 300 ft a nm threw away nearly every
            // real floor — real jets make more than twice that).
            var reach = rwy.ElevationFt + k * Math.Min(1200, MaxClimbFpm(f) / (230.0 / 60));
            var capAhead = published.Where(p => p.Max > 0 && p.S >= sR).Select(p => p.Max).DefaultIfEmpty(double.MaxValue).Min();
            if (floor > rwy.ElevationFt + 1500 && floor <= reach && floor <= capAhead) { f.AltLimits.Add((sR, floor, 0)); fl++; }
        }
        f.AltLimits.Sort((x, y) => x.S.CompareTo(y.S));
        f.RealBandNote = $"real heights: {c} ceilings, {fl} floors ({dr.How})";
    }

    /// <summary>
    /// Climbs no higher than real departures do where they go (7 Dec, KMSP: DAL1839 and SCX387 climbed into the
    /// arrivals' level, needed climb stops for SCX392 again and again, and DAL1839 still came within 2.5 nm / 830 ft of
    /// it): every 3 nm from 3 to 25 nm after the runway, the higher-than-most altitude (3 in 4 lower) of the real
    /// departures off this runway within about a mile going the same way (eight or more), plus 500 ft, as a ceiling —
    /// never lower than one before it. Published restrictions win: none under a published floor ahead within 10 nm or
    /// behind, none within 2 nm of a published limit. Unnamed, so not counted as a published restriction.
    /// </summary>
    private void RealClimbCeilings(Flight f, RunwayEnd rwy)
    {
        if (f.Path is not { } path) return;
        var nm = Geo2.MPerNm;
        var published = f.AltLimits.ToList();
        var s0 = path.Project(rwy.FarEnd);
        var run = 0.0;
        for (var d = 3.0; d <= 25; d += 3)
        {
            var sR = s0 + d * nm;
            if (sR >= path.Length) break;
            var at = path.At(sR);
            if (at.p.Length > 28 * nm) break;
            var alt = RealAltAt(rwy, at.p, at.dir, "departure", 0.75, 8);
            if (double.IsNaN(alt)) continue;
            var ceil = Math.Max(run, Math.Ceiling((alt + 500) / 100) * 100);
            if (published.Any(c => Math.Abs(c.S - sR) < 2 * nm && (c.Max > 0 || c.Min > 0))) continue;
            var floor = published.Where(c => c.Min > 0 && c.S < sR + 10 * nm).Select(c => c.Min).DefaultIfEmpty(0).Max();
            if (ceil < floor) continue;
            run = ceil;
            f.AltLimits.Add((sR, 0, ceil));
        }
        f.AltLimits.Sort((x, y) => x.S.CompareTo(y.S));
    }

    /// <summary>The published speed limits of the procedure points on the path (index i of pts is point i of the path).</summary>
    /// <param name="map">Where each of pts lies among the path's points, when the path has more (turns back flown as
    /// arcs add points: 7 Dec, KMSP TOTTZ1 off 30L — the turn back to HTDSH added arc points, so HTDSH's "at or above
    /// 3,900" was placed on an arc point 2 nm out and every departure "missed" it at about 3,000 ft).</param>
    private static void SetSpeedLimits(Flight f, List<AirPoint> pts, IReadOnlyList<int>? map = null)
    {
        f.SpeedLimits.Clear();
        f.AltLimits.Clear();
        if (f.Path is null) return;
        for (var i = 0; i < pts.Count; i++)
        {
            var j = map is not null && i < map.Count ? map[i] : i;
            if (j >= f.Path.PointS.Length) break;
            if (pts[i].SpeedKt >= 100 && pts[i].SpeedKt < 400) f.SpeedLimits.Add((f.Path.PointS[j], pts[i].SpeedKt));
            if (pts[i].AltMinFt > 0 || pts[i].AltMaxFt > 0) f.AltLimits.Add((f.Path.PointS[j], pts[i].AltMinFt, pts[i].AltMaxFt));
        }
        int J(int i) => map is not null && i < map.Count ? map[i] : i;
        SetChecks(f, pts.Select((p, i) => (p, i)).Where(x => x.p.Fix.Length > 0 && J(x.i) < f.Path.PointS.Length).Select(x => (f.Path.PointS[J(x.i)], x.p)));
    }

    /// <summary>The restricted fixes to check at crossing (altitude window and/or speed limit).</summary>
    private static void SetChecks(Flight f, IEnumerable<(double S, AirPoint p)> fixes)
    {
        f.Checks.Clear(); f.ChecksMet = 0; f.ChecksMissed.Clear();
        foreach (var (s, p) in fixes)
        {
            var kt = p.SpeedKt is >= 100 and < 400 ? p.SpeedKt : 0;
            if (p.AltMinFt > 0 || p.AltMaxFt > 0 || kt > 0) f.Checks.Add((s, p.Fix, p.AltMinFt, p.AltMaxFt, kt));
        }
        f.Checks.Sort((a, b) => a.S.CompareTo(b.S));
    }

    /// <summary>After the route is rebuilt with extra distance before the rest (a hold or 360 inserted at S), the
    /// restrictions still ahead move with it: they now lie at newStart + (old S - S).</summary>
    private static void ShiftRestrictions(Flight f, double oldS, double newStart)
    {
        f.AltLimits = f.AltLimits.Where(c => c.S > oldS).Select(c => (newStart + c.S - oldS, c.Min, c.Max)).ToList();
        f.Checks = f.Checks.Where(c => c.S > oldS).Select(c => (newStart + c.S - oldS, c.Fix, c.Min, c.Max, c.Kt)).ToList();
        f.Fixes = f.Fixes.Where(c => c.S > oldS).Select(c => (newStart + c.S - oldS, c.Fix)).ToList();
    }

    /// <summary>Fixes just crossed: the published altitude (±150 ft) and speed (+10 kt) met or not.</summary>
    private void CheckRestrictions(Flight f)
    {
        while (f.Checks.Count > 0 && f.S >= f.Checks[0].S)
        {
            var c = f.Checks[0]; f.Checks.RemoveAt(0);
            bool altOk = (c.Min <= 0 || f.AltFt >= c.Min - 150) && (c.Max <= 0 || f.AltFt <= c.Max + 150);   // ±150 ft (pilots hold assigned levels well within this)
            // An "at or above" cancelled by an ATC level-off below it (Climb): not a miss.
            if (!altOk && c.Min > 0 && f.AltFt < c.Min && f.FloorsCancelled.Any(x => Math.Abs(x - c.S) < 30)
                && (c.Max <= 0 || f.AltFt <= c.Max + 150) && (c.Kt <= 0 || f.Ias <= c.Kt + 10))
            { f.ChecksCancelled++; Interlocked.Increment(ref _checksTotal); Interlocked.Increment(ref _checksMet); continue; }
            bool spdOk = c.Kt <= 0 || f.Ias <= c.Kt + 10;
            Interlocked.Increment(ref _checksTotal);
            if (altOk && spdOk) { f.ChecksMet++; Interlocked.Increment(ref _checksMet); continue; }
            string Want()
            {
                var w = new List<string>();
                if (c.Min > 0 && c.Max > 0) w.Add(c.Min == c.Max ? $"at {c.Min:N0}" : $"between {c.Min:N0} and {c.Max:N0}");
                else if (c.Min > 0) w.Add($"at or above {c.Min:N0}");
                else if (c.Max > 0) w.Add($"at or below {c.Max:N0}");
                if (c.Kt > 0) w.Add($"max {c.Kt:0} kt");
                return string.Join(", ", w);
            }
            var why = altOk ? "" : $" [aiming for {f.DbgWant:N0}, plan {f.DbgPlan:N0}, floor {(double.IsNaN(f.DbgFloor) ? "none" : f.DbgFloor.ToString("N0"))}, {f.Vs:0} ft/min" +
                (double.IsNaN(f.DescentFloor) ? "" : $", kept above {f.DescentFloor:N0}") + (double.IsNaN(f.UserCeiling) ? "" : $", below the user {f.UserCeiling:N0}") + "]";
            var miss = $"{c.Fix} at {f.AltFt:N0} ft {f.Ias:0} kt (published {Want()}){why}";
            f.ChecksMissed.Add(miss);
            lock (_par) { _recentMisses.Add($"{f.Callsign} {miss}"); if (_recentMisses.Count > 5) _recentMisses.RemoveAt(0); }
        }
    }

    private int _checksTotal, _checksMet;
    private readonly List<string> _recentMisses = new();

    /// <summary>For the control page: how many published restrictions were met at their fixes, and the latest misses.</summary>
    public string? RestrictionSummary => _checksTotal == 0 ? null :
        $"{_checksMet} of {_checksTotal} met ({100.0 * _checksMet / _checksTotal:0}%)" + (_recentMisses.Count > 0 ? "; latest misses: " + string.Join("; ", _recentMisses) : "");

    /// <summary>Predicted crossing times at the named fixes still ahead (one pass along the path), and the prediction
    /// made about 10 minutes before each, kept to measure it.</summary>
    private void PredictFixes(Flight f, double dth)
    {
        f.FixEtas.Clear();
        if (f.Fixes.Count == 0 || f.WentAround) return;
        var ahead = f.Fixes.Where(x => x.S > f.S).ToList();
        if (ahead.Count == 0) return;
        var marks = ahead.Select(x => (f.ThrS - x.S) / Geo2.MPerNm).ToArray();     // largest first (fixes are in path order)
        var at = new double[marks.Length];
        EtaToThreshold(f, dth, marks: marks, at: at);
        for (var k = 0; k < ahead.Count; k++)
        {
            var when = Time + at[k];
            f.FixEtas.Add((ahead[k].Fix, when));
            if (at[k] is <= 600 and > 480 && !f.FixPred10.ContainsKey(ahead[k].Fix)) f.FixPred10[ahead[k].Fix] = when;
        }
    }

    /// <summary>Fixes just crossed: how far off the time predicted 10 minutes before was.</summary>
    private void CheckFixes(Flight f)
    {
        while (f.Fixes.Count > 0 && f.S >= f.Fixes[0].S)
        {
            var fx = f.Fixes[0].Fix; f.Fixes.RemoveAt(0);
            if (f.FixPred10.TryGetValue(fx, out var pred))
            {
                lock (_par) { _errFix.Add(Time - pred); if (_errFix.Count > 200) _errFix.RemoveAt(0); }
            }
        }
    }

    private readonly List<double> _errFix = new(), _errDep10 = new(), _errDep5 = new();

    /// <summary>
    /// Every departure's take-off time, predicted every 5 seconds per runway: when it will be ready at the runway
    /// (boarding, pushback, engine start and taxi still to go), then in queue order, a gap behind the departure
    /// ahead (more behind a heavy) and, on a runway also used for landing, not into the window of an arrival.
    /// </summary>
    private void PredictDepartures()
    {
        const double taxiMs = 7.5;   // about 15 kt average with the turns and stops
        foreach (var g in Flights.Where(f => f.Kind == "departure" && !f.Done && f.Rwy is not null && f.OnGround && f.Phase != "takeoff roll").GroupBy(f => f.Rwy!.Runway))
        {
            foreach (var f in g)
            {
                var hold = f.HoldNode >= 0 ? Apt.Nodes[f.HoldNode] : f.Rwy!.Threshold;
                double toGo = f.Phase switch
                {
                    "boarding" => Math.Max(0, f.Timer) + 30 + 35 + (f.Pos - hold).Length * 1.25 / taxiMs,   // (offline: was ~100 s pessimistic)
                    "pushback" => 25 + 35 + (f.Pos - hold).Length * 1.25 / taxiMs,
                    "engine start" => Math.Max(0, f.Timer) + (f.Pos - hold).Length * 1.25 / taxiMs,
                    "taxi" => f.Path is null ? 0 : Math.Max(0, f.Path.Length - f.S) / taxiMs,
                    _ => 0,
                };
                // Learned correction: how late this airport's departures have really been against the prediction.
                f.ReadyAt = Time + toGo + (f.Phase is "boarding" or "pushback" or "engine start" or "taxi" ? _depBias : 0);
            }
            var arrs = Flights.Where(a => a.Kind == "arrival" && !a.OnGround && !a.Done && a.Rwy?.Runway == g.Key && !double.IsNaN(a.EtaSec))
                .Select(a => Time + a.EtaSec - (Time - a.EtaAt))
                .Concat(UserArr is { Rwy: { } ur } me && ur.Runway == g.Key && !double.IsNaN(me.EtaSec) ? new[] { Time + me.EtaSec } : Array.Empty<double>())
                .OrderBy(x => x).ToList();
            var occ = _rotSeen.TryGetValue(g.First().Rwy!, out var seen) ? seen : 55;
            double prev = double.NegativeInfinity; Flight? prevF = null;
            var depN = 0;
            // A departure held at the gate keeps its place in the queue (when it was ready as the hold began): its own
            // ready time slides on while it waits, and ordered by that, every held one stayed behind the rest and was
            // only let go by the 15-minute limit (KORD, 15 Nov: 13 held, three pushed together after 15 minutes).
            foreach (var f in g.OrderBy(x => x.Phase is "lined up" or "lining up" ? 0 : x.Phase == "holding short" ? 1 : 2)
                         .ThenBy(x => !double.IsNaN(x.GateHeldSince) && !double.IsNaN(x.QueueReadyAt) ? x.QueueReadyAt : x.ReadyAt))
            {
                var gap = prevF is null ? 0 : prevF.P.Heavy ? 120 : 75;
                var t = Math.Max(f.ReadyAt + (f.Phase is "lined up" ? 5 : 35), prev + gap);   // lining up and rolling: ~35 s
                // Not into an arrival's window: it must be rolling ~45 s before the arrival and can't go while it's on the runway.
                foreach (var a in arrs) if (t > a - 45 && t < a + occ) t = a + occ;
                f.TakeoffAt = t;
                f.DepSeq = f.Phase is "lined up" or "lining up" or "holding short" or "taxi" ? ++depN : 0;
                if (double.IsNaN(f.TakeoffPred10) && t - Time is <= 600 and > 480) f.TakeoffPred10 = t;
                if (double.IsNaN(f.TakeoffPred5) && t - Time is <= 300 and > 240) f.TakeoffPred5 = t;
                prev = t; prevF = f;
            }
        }
    }

    /// <summary>For the log at take-off: how far off the predicted take-off time was.</summary>
    private string TakeoffReport(Flight f)
    {
        var parts = new List<string>();
        if (!double.IsNaN(f.TakeoffPred10)) { var e = Time - f.TakeoffPred10; _errDep10.Add(e); if (_errDep10.Count > 100) _errDep10.RemoveAt(0); parts.Add($"10 min out {e:+0;-0} s"); }
        if (!double.IsNaN(f.TakeoffPred5)) { var e = Time - f.TakeoffPred5; _errDep5.Add(e); if (_errDep5.Count > 100) _errDep5.RemoveAt(0); parts.Add($"5 min out {e:+0;-0} s"); _depBias = Math.Clamp(_depBias + 0.3 * e, -300, 300); }
        return parts.Count == 0 ? "" : $" (take-off time as predicted {string.Join(", ", parts)})";
    }

    /// <summary>
    /// Planned departures (departure metering, as real airports do): a departure ready to push whose predicted slot on
    /// the runway is more than 4 minutes after it could be there waits at the gate instead of in a queue at the runway,
    /// and pushes when the wait is down to 2 minutes (at most 15 minutes held). Fewer engines running in line, and the
    /// take-off time is planned from the slot, not from a queue's guess.
    /// </summary>
    private bool GateHold(Flight f)
    {
        if (f.Kind != "departure" || f.GateHoldDone || RunwayOnly || double.IsNaN(f.TakeoffAt) || double.IsNaN(f.ReadyAt)) return false;
        var wait = f.TakeoffAt - (f.ReadyAt + 35);
        if (double.IsNaN(f.GateHeldSince))
        {
            if (wait <= 240) return false;
            f.GateHeldSince = Time;
            f.QueueReadyAt = f.ReadyAt;
            Log($"{f.Callsign}: held at the gate for its departure slot (the wait at runway {f.Rwy?.Ident} would be {wait / 60:0.0} min)");
            return true;
        }
        if (wait > 120 && Time - f.GateHeldSince < 900) return true;
        f.GateHoldDone = true;
        Log($"{f.Callsign}: released from the gate hold after {(Time - f.GateHeldSince) / 60:0.0} min (wait now {Math.Max(0, wait) / 60:0.0} min)");
        return false;
    }

    /// <summary>No other departure on its way to this one's runway, and no wait predicted there.</summary>
    private bool RunwayQuiet(Flight f)
    {
        if (RunwayOnly || f.Rwy is not { } r) return false;
        if (Flights.Any(o => o != f && !o.Done && o.Kind == "departure" && o.Rwy?.Runway == r.Runway
                && (o.Phase is "pushback" or "engine start" or "taxi" or "holding short" or "lining up" or "lined up" || (o.Phase == "boarding" && o.Timer < 420)))) return false;   // nor others about to push for it
        return double.IsNaN(f.TakeoffAt) || double.IsNaN(f.ReadyAt) || f.TakeoffAt - (f.ReadyAt + 35) < 60;
    }

    private double _lastDepPredict = -999;
    /// <summary>Seconds added to departures' ready times, learned from how late (or early) take-offs have been.</summary>
    private double _depBias;

    /// <summary>For the log: the flight's own result ("restrictions 6 of 6 met" or the misses).</summary>
    private static string ChecksReport(Flight f)
    {
        var n = f.ChecksMet + f.ChecksMissed.Count;
        if (n == 0) return "";
        return f.ChecksMissed.Count == 0 ? $"; restrictions {n} of {n} met" : $"; restrictions {f.ChecksMet} of {n} met, missed {string.Join("; ", f.ChecksMissed)}";
    }

    /// <summary>
    /// The highest speed the procedure allows here: a limit ahead must be met at its fix (slowing about 5 kt per mile,
    /// at it 1½ nm before), and the last limit passed holds until the next one (or for 10 nm after the last).
    /// </summary>
    private static double ProcedureLimit(Flight f, bool before) => ProcedureLimitAt(f, f.S, before);

    /// <summary>The same limit at any point along its path (s, metres) — what the flight model will fly there, so the
    /// predictions fly the published speeds too (user, 24 Nov: "see if the restrictions on the STAR are enough").</summary>
    private static double ProcedureLimitAt(Flight f, double s, bool before)
    {
        var lim = double.PositiveInfinity;
        (double S, double Kt)? passed = null;
        foreach (var c in f.SpeedLimits)
        {
            var ahead = (c.S - s) / Geo2.MPerNm;
            // Slowing about 5 kt per nm, at the limit 1½ nm before the fix (16 Nov, KAUS: every WLEEE7 arrival crossed
            // MUSEC "max 230" at 241 kt — at the limit only half a mile before, descending as it slowed, it got there late).
            if (ahead >= 0) { lim = Math.Min(lim, before ? c.Kt : c.Kt + Math.Max(0, ahead - 1.5) * 5); }
            else passed = c;
        }
        if (!before && passed is { } p && (s - p.S) / Geo2.MPerNm < 10 && !f.SpeedLimits.Any(c => c.S > s)) lim = Math.Min(lim, p.Kt);
        else if (!before && passed is { } p2 && f.SpeedLimits.Any(c => c.S > s)) lim = Math.Min(lim, Math.Max(p2.Kt, f.SpeedLimits.Where(c => c.S > s).Min(c => c.Kt)));
        return lim;
    }

    private static bool Serves(Procedure p, RunwayEnd rwy) => p.RunwayTransitions.Count == 0 || p.RunwayTransitions.Any(t => t.Name == rwy.Ident);

    /// <summary>
    /// A STAR's runway transition for this runway — or, when it has none, a parallel's (user, 19 Nov: Midway's ENDEE8,
    /// FISSK7 and PANGG7 have transitions for 04R/13L/22L/31R only, so arrivals to 22R flew no STAR and none of its
    /// restrictions — the 6,000 ft at STKNY or HALIE). Controllers vector the arrival from the STAR to the parallel.
    /// </summary>
    private static Transition? StarTrans(Procedure p, RunwayEnd rwy)
    {
        var t = p.RunwayTransitions.FirstOrDefault(x => x.Name == rwy.Ident);
        if (t is not null) return t;
        static string Num(string id) => new string(id.Where(char.IsDigit).ToArray()).TrimStart('0');
        var n = Num(rwy.Ident);
        return n.Length == 0 ? null : p.RunwayTransitions.FirstOrDefault(x => Num(x.Name) == n);
    }
    private static bool ServesStar(Procedure p, RunwayEnd rwy) => p.RunwayTransitions.Count == 0 || StarTrans(p, rwy) is not null;

    /// <summary>The SID's outer fix: the last fix of its exit transition (or of the SID itself).</summary>
    private static ProcedureLeg? ExitFix(Procedure sid, Transition? t) =>
        t?.Legs.LastOrDefault(l => l.Lat != 0 || l.Lon != 0) ?? sid.Legs.LastOrDefault(l => l.Lat != 0 || l.Lon != 0)
        ?? sid.RunwayTransitions.SelectMany(r => r.Legs).LastOrDefault(l => l.Lat != 0 || l.Lon != 0);

    /// <summary>The STAR's entry fix: the first fix of its entry transition (or of the STAR itself).</summary>
    private static ProcedureLeg? EntryFix(Procedure star, Transition? t) =>
        t?.Legs.FirstOrDefault(l => l.Lat != 0 || l.Lon != 0) ?? star.Legs.FirstOrDefault(l => l.Lat != 0 || l.Lon != 0)
        ?? star.RunwayTransitions.SelectMany(r => r.Legs).FirstOrDefault(l => l.Lat != 0 || l.Lon != 0);

    /// <summary>The SID and exit (among those serving any of these runways) that best points at the destination.</summary>
    private (Procedure p, Transition? t)? ChooseSid(IEnumerable<RunwayEnd> rwys, string? dest, string? callsign = null)
    {
        var list = rwys.ToList();
        LastSidWhy = "";
        var cands = Apt.Data.Departures.Where(d => (d.RunwayTransitions.Count > 0 || d.Legs.Count > 0) && list.Any(r => Serves(d, r))).ToList();
        if (cands.Count == 0) return null;
        // Real departures first (user, 8 Dec: "SO why are we not using ADSB data?" — KAUS: the FAA's preferred route
        // named AUS7 without a transition, every AUS7 transition points west, and eastbound flights were sent north-west
        // to JASMO): the SID real departures like this one flew — the same airline to the same destination, else any
        // airline to it, else going the same way — read from which of each SID's fixes their tracks passed. "Vectors"
        // when most passed none. The FAA's preferred routes only where real data is short.
        if (RealDepsLike(dest, callsign, BearingTo(dest), r => list.Any(e => e.Ident == r.Rwy)) is { } rs)
        {
            var tally = rs.set.Where(r => r.Sid != "?").GroupBy(r => r.Sid).Select(g => (sid: g.Key, n: g.Count())).OrderByDescending(x => x.n).ToList();
            var tot = tally.Sum(x => x.n);
            if (tot >= 5)
            {
                var top = tally[0];
                LastSidWhy = $"{rs.why}: {string.Join(", ", tally.Take(3).Select(x => $"{x.sid} {100.0 * x.n / tot:0}%"))}";
                if (top.sid == "vectors") return null;
                if (cands.FirstOrDefault(c => c.Name == top.sid) is { } rsid) return (rsid, TransitionToward(rsid, BearingTo(dest)));
            }
        }
        // The FAA preferred route for this pair names the SID (and its exit) airlines file: use it when it's published here.
        if (Routes is not null && dest is not null && list.Count > 0 &&
            Routes.Departure(Apt.Icao, dest, ArrRwy?.Heading ?? list[0].Heading, true, tok => cands.Any(c => AirportRules.Base(c.Name) == AirportRules.Base(tok))) is { } pr)
        {
            var sid = cands.First(c => AirportRules.Base(c.Name) == AirportRules.Base(pr.sid));
            var tr = sid.EnrouteTransitions.FirstOrDefault(t => t.Name.Equals(pr.transition, StringComparison.OrdinalIgnoreCase));
            if (tr is not null || sid.EnrouteTransitions.Count == 0) { RoutesUsed++; return RnavInstead(sid, tr, cands, dest) ?? (sid, tr); }
        }
        if (Routes is not null && BearingTo(dest) is { } db && list.Count > 0 &&
            Routes.DepartureToDirection(Apt.Icao, db, ArrRwy?.Heading ?? list[0].Heading, FaaWhere, tok => cands.Any(c => AirportRules.Base(c.Name) == AirportRules.Base(tok))) is { } pd)
        {
            var sid = cands.First(c => AirportRules.Base(c.Name) == AirportRules.Base(pd.sid));
            var tr = sid.EnrouteTransitions.FirstOrDefault(t => t.Name.Equals(pd.transition, StringComparison.OrdinalIgnoreCase));
            if (tr is null && sid.EnrouteTransitions.Count > 0)
                tr = TransitionToward(sid, db);
            RoutesUsed++;
            return RnavInstead(sid, tr, cands, dest) ?? (sid, tr);
        }
        var want = BearingTo(dest);
        var options = new List<(Procedure p, Transition? t, double score)>();
        foreach (var sid in cands)
            foreach (var t in sid.EnrouteTransitions.Count > 0 ? sid.EnrouteTransitions.Select(t => (Transition?)t).ToList() : new List<Transition?> { null })
                options.Add((sid, t, Score(want, ExitFix(sid, t))));
        return Best(options);
    }

    /// <summary>
    /// A radar-vectors SID (no fix of its own: AUS7, ORD's OHARE9) named by the FAA's preferred routes gives way to a
    /// published RNAV SID whose exit points within 45° of the destination (user, 16 Nov, KAUS: "departures didn't seem
    /// to follow SIDs" — nearly every departure was given AUS7, while the real ones fly ELOEL3, ILEXY4, MUCKY3…: the
    /// preferred routes still name the old vectors departure). Null to keep the routes' choice.
    /// </summary>
    private (Procedure p, Transition? t)? RnavInstead(Procedure chosen, Transition? tr, List<Procedure> cands, string? dest)
    {
        if (ExitFix(chosen, tr) is not null || BearingTo(dest) is not { } want) return null;
        var options = new List<(Procedure p, Transition? t, double score)>();
        foreach (var sid in cands)
            foreach (var t in sid.EnrouteTransitions.Count > 0 ? sid.EnrouteTransitions.Select(t => (Transition?)t).ToList() : new List<Transition?> { null })
                if (ExitFix(sid, t) is not null) options.Add((sid, t, Score(want, ExitFix(sid, t))));
        options = options.Where(o => o.score <= 45).ToList();
        return options.Count == 0 ? null : Best(options);
    }

    /// <summary>The STAR and entry (among those serving any of these runways) that starts nearest the origin's direction.</summary>
    private (Procedure p, Transition? t)? ChooseStar(IEnumerable<RunwayEnd> rwys, string? origin, bool jet = true)
    {
        var list = rwys.ToList();
        var cands = Apt.Data.Arrivals.Where(a => list.Any(r => ServesStar(a, r))).ToList();
        // Never a propeller-only arrival for a jet (the FAA routes say which), when anything else serves.
        if (jet && Routes is not null && cands.Any(c => !Routes.PropsOnly(c.Name))) cands = cands.Where(c => !Routes.PropsOnly(c.Name)).ToList();
        if (cands.Count == 0) return null;
        // The FAA preferred route from this origin names the STAR (and the fix it's joined at) airlines file, by flow:
        // use it when that STAR is published here for a runway in use.
        if (Routes is not null && origin is not null && list.Count > 0 &&
            Routes.Arrival(origin, Apt.Icao, list[0].Heading, true, tok => cands.Any(c => AirportRules.Base(c.Name) == AirportRules.Base(tok))) is { } pr)
        {
            var star = cands.First(c => AirportRules.Base(c.Name) == AirportRules.Base(pr.star));
            var tr = star.EnrouteTransitions.FirstOrDefault(t => t.Name.Equals(pr.transition, StringComparison.OrdinalIgnoreCase))
                ?? star.EnrouteTransitions.FirstOrDefault(t => t.Legs.Any(l => l.Fix.Equals(pr.transition, StringComparison.OrdinalIgnoreCase)));
            if (tr is not null || star.EnrouteTransitions.Count == 0 || star.Legs.Any(l => l.Fix.Equals(pr.transition, StringComparison.OrdinalIgnoreCase)))
            { RoutesUsed++; return (star, tr); }
        }
        // Origin not in the database (international, or a pair it doesn't list): the STAR the database's routes from
        // airports in the same direction use, for this flow.
        if (Routes is not null && BearingTo(origin) is { } wb && list.Count > 0 &&
            Routes.ArrivalFromDirection(Apt.Icao, wb, list[0].Heading, FaaWhere, tok => cands.Any(c => AirportRules.Base(c.Name) == AirportRules.Base(tok))) is { } pd)
        {
            var star = cands.First(c => AirportRules.Base(c.Name) == AirportRules.Base(pd.star));
            var tr = star.EnrouteTransitions.FirstOrDefault(t => t.Name.Equals(pd.transition, StringComparison.OrdinalIgnoreCase))
                ?? star.EnrouteTransitions.FirstOrDefault(t => t.Legs.Any(l => l.Fix.Equals(pd.transition, StringComparison.OrdinalIgnoreCase)));
            if (tr is null && star.EnrouteTransitions.Count > 0)
                tr = star.EnrouteTransitions.OrderBy(t => Score(wb, EntryFix(star, t))).First();
            RoutesUsed++;
            return (star, tr);
        }
        var want = BearingTo(origin);
        var options = new List<(Procedure p, Transition? t, double score)>();
        // Stopgap until real filed routes: a STAR also published at a neighbouring field counts as 60° worse, so it's
        // only used when nothing of the airport's own fits. (Shared doesn't always mean satellite — MCO's ALYNA4 is for
        // weather and oceanic routings — so filed routes are the real answer.)
        foreach (var st in cands)
            foreach (var t in st.EnrouteTransitions.Count > 0 ? st.EnrouteTransitions.Select(t => (Transition?)t).ToList() : new List<Transition?> { null })
                options.Add((st, t, Score(want, EntryFix(st, t)) + (NeighbourStars.Contains(AirportRules.Base(st.Name)) ? 60 : 0)
                    // The FAA routes show which STARs end here and which only at nearby airports (JAFAR3 → ORL, BITHO7 → MLB).
                    + (Routes is null ? 0 : Routes.StarFamiliarity(st.Name, Apt.Icao) switch { 0 => 0, 1 => 30, _ => 90 })));
        return Best(options);
    }

    private Procedure? PickSid(Flight f, RunwayEnd rwy, out List<ProcedureLeg> legs)
    {
        legs = new List<ProcedureLeg>();
        var choice = f.SidPick is { } sp && Serves(sp.p, rwy) ? sp : ChooseSid(new[] { rwy }, f.Other, f.Callsign);
        if (choice is null) return null;
        var (pick, tr) = choice.Value;
        var rt = pick.RunwayTransitions.FirstOrDefault(t => t.Name == rwy.Ident);
        if (rt is not null) legs.AddRange(rt.Legs);
        legs.AddRange(pick.Legs);
        if (tr is not null) legs.AddRange(tr.Legs);
        return pick;
    }

    /// <summary>Where an airport named the FAA way ("BNA", or a full ICAO code) lies from here: bearing and distance.</summary>
    private (double bearing, double nm)? FaaWhere(string id)
    {
        if (Locate is null) return null;
        var p = (id.Length == 3 ? Locate("K" + id) : null) ?? Locate(id);
        if (p is not { } q) return null;
        return (Geo2.BearingDeg(Apt.Data.Lat, Apt.Data.Lon, q.lat, q.lon), Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, q.lat, q.lon));
    }

    /// <summary>Bearing from this airport to another (null if unknown or too close to matter).</summary>
    private double? BearingTo(string? icao)
    {
        if (string.IsNullOrEmpty(icao) || Locate?.Invoke(icao) is not { } p) return null;
        if (Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, p.lat, p.lon) < 25) return null;
        return Geo2.BearingDeg(Apt.Data.Lat, Apt.Data.Lon, p.lat, p.lon);
    }

    /// <summary>How far (degrees) a procedure's outer fix is from the wanted direction; 0 when the direction is unknown.</summary>
    /// <summary>
    /// The SID's transition that heads towards the destination (its exit within 45°), nearest first; none when every one
    /// points away (KAUS's AUS7 for an eastbound flight) — the flight is then vectored on towards its destination.
    /// </summary>
    private Transition? TransitionToward(Procedure sid, double? want)
    {
        if (sid.EnrouteTransitions.Count == 0 || want is null) return null;
        var best = sid.EnrouteTransitions.Select(t => (t, sc: Score(want, ExitFix(sid, t)))).OrderBy(x => x.sc).First();
        return best.sc <= 45 ? best.t : null;
    }

    /// <summary>Why the last ChooseSid picked what it did from real data (empty when real data didn't decide).</summary>
    internal string LastSidWhy { get; private set; } = "";

    /// <summary>A learned real departure: its runway, the bearing of its last seen point (about 30 nm out), who it was
    /// (callsign) and where it went (from the real flights), and which SID its track flew ("vectors": none; "?": no SID
    /// of its runway has a fix within 28 nm to tell by).</summary>
    internal sealed record RealDep(string Rwy, double Exit, string Callsign, string Dest, string Sid);

    internal List<RealDep> RealDeps()
    {
        if (Learned is not { } lp) return new();
        lock (_rdGate)
            if (_rd is not null && ReferenceEquals(_rdFor, lp) && _rdVer == RealFlights.Version) return _rd;
        var nm = Geo2.MPerNm;
        var res = new List<RealDep>();
        foreach (var smp in lp.Samples.Where(x => x.Kind == "departure" && x.Points.Count >= 3))
        {
            var pts = smp.Points.Select(q => Apt.Map.ToXY(q[0], q[1])).ToList();
            if (pts[^1].Length < 10 * nm) continue;
            var m = RealFlights.Find(Apt.Icao, smp.T, true);
            var rwy = Apt.Ends.FirstOrDefault(e => e.Ident == smp.Runway);
            res.Add(new RealDep(smp.Runway, pts[^1].Bearing, m?.Callsign ?? "", m?.Other ?? "", rwy is null ? "?" : RealSidOf(pts, rwy)));
        }
        lock (_rdGate) { _rd = res; _rdFor = lp; _rdVer = RealFlights.Version; }
        return res;
    }
    private readonly object _rdGate = new();
    private List<RealDep>? _rd; private object? _rdFor; private int _rdVer = -1;

    /// <summary>
    /// Which SID a real departure's track flew: of the SIDs off its runway, the one most of whose fixes within 28 nm
    /// (its runway transition and common route; else its transitions') the track passed within 2 nm of — 60% or more,
    /// and at least two of them or one within 1.5 nm. "vectors" when none fits; "?" when no SID has a fix to tell by.
    /// </summary>
    internal string RealSidOf(IReadOnlyList<V2> track, RunwayEnd rwy)
    {
        var nm = Geo2.MPerNm;
        double Dist(V2 q)
        {
            var best = double.MaxValue;
            for (var i = 1; i < track.Count; i++)
            {
                var a = track[i - 1]; var d = track[i] - a; var l2 = d.X * d.X + d.Y * d.Y;
                var t = l2 < 1 ? 0 : Math.Clamp(V2.Dot(q - a, d) / l2, 0, 1);
                best = Math.Min(best, (a + d * t - q).Length);
            }
            return best;
        }
        // Fixes on or by the field (within 3 nm: SJC's VOR, which every departure passes) tell nothing about which SID
        // was flown (9 Dec: LOUPE1, whose other fixes had no position, "matched" every KSJC departure by its SJC fix).
        List<V2> Fixes(IEnumerable<ProcedureLeg> legs) => legs.Where(l => l.Fix.Length > 0 && (Math.Abs(l.Lat) > 0.0001 || Math.Abs(l.Lon) > 0.0001))
            .DistinctBy(l => l.Fix).Select(l => Apt.Map.ToXY(l.Lat, l.Lon)).Where(q => q.Length < 28 * nm && q.Length >= 3 * nm).ToList();
        string best = "?"; double bf = -1; var bm = 0; var bmin = double.MaxValue; var any = false;
        foreach (var sid in Apt.Data.Departures.Where(d => Serves(d, rwy)))
        {
            var rt = sid.RunwayTransitions.FirstOrDefault(t => t.Name == rwy.Ident);
            if (SidHoles((rt?.Legs ?? new()).Concat(sid.Legs)).Count > 0) continue;   // can't tell (or fly) it
            var sets = new List<List<V2>> { Fixes((rt?.Legs ?? new()).Concat(sid.Legs)) };
            if (sets[0].Count == 0) sets = sid.EnrouteTransitions.Select(t => Fixes(t.Legs)).Where(x => x.Count > 0).ToList();
            foreach (var fx in sets)
            {
                if (fx.Count == 0) continue;
                any = true;
                var ds = fx.Select(Dist).ToList();
                var matched = ds.Count(d => d < 2 * nm);
                var frac = (double)matched / fx.Count;
                if (frac > bf || frac == bf && matched > bm) { bf = frac; bm = matched; bmin = ds.Min(); best = sid.Name; }
            }
        }
        if (!any) return "?";
        return bf >= 0.6 && (bm >= 2 || bmin < 1.5 * nm) ? best : "vectors";
    }

    /// <summary>
    /// The real departures like this flight (user, 8 Dec: "match destinations, arrival fields and airline trends"): the
    /// same airline (callsign's first three letters) to the same destination, 5 or more; else any airline to it, 5 or
    /// more; else going the same way (last seen within 30° of the bearing), 8 or more. Null when too few.
    /// </summary>
    internal (List<RealDep> set, string why)? RealDepsLike(string? dest, string? callsign, double? bearing, Func<RealDep, bool> where)
    {
        var all = RealDeps().Where(where).ToList();
        if (all.Count == 0) return null;
        var op = callsign is { Length: >= 4 } c && char.IsLetter(c[0]) && char.IsLetter(c[1]) && char.IsLetter(c[2]) ? c[..3] : "";
        if (op.Length == 3 && dest is { Length: > 0 })
        {
            var s1 = all.Where(r => r.Dest.Equals(dest, StringComparison.OrdinalIgnoreCase) && r.Callsign.StartsWith(op, StringComparison.OrdinalIgnoreCase)).ToList();
            if (s1.Count >= 5) return (s1, $"real {op} departures to {dest} ({s1.Count})");
        }
        if (dest is { Length: > 0 })
        {
            var s2 = all.Where(r => r.Dest.Equals(dest, StringComparison.OrdinalIgnoreCase)).ToList();
            if (s2.Count >= 5) return (s2, $"real departures to {dest} ({s2.Count})");
        }
        if (bearing is { } b)
        {
            var s3 = all.Where(r => Math.Abs(Geo2.Diff(r.Exit, b)) <= 30).ToList();
            // The airline's own runways going that way, where they clearly differ from everyone's (agreed 26 Dec, KLAX:
            // airlines use the side their terminals are on — departures as well as arrivals): 8 or more of its own
            // departures that way (20 or more, among 40 or more of everyone's) and a runway's share 25 points or more apart.
            if (op.Length == 3 && s3.Count >= 40)
            {
                var s3a = all.Where(r => r.Callsign.StartsWith(op, StringComparison.OrdinalIgnoreCase) && Math.Abs(Geo2.Diff(r.Exit, b)) <= 45).ToList();
                if (s3a.Count >= 20 && s3a.Count <= s3.Count * 0.8)
                {
                    var rwys = s3.Concat(s3a).Select(r => r.Rwy).Distinct().ToList();
                    if (rwys.Any(rw => Math.Abs(s3a.Count(r => r.Rwy == rw) / (double)s3a.Count - s3.Count(r => r.Rwy == rw) / (double)s3.Count) >= 0.25))
                        return (s3a, $"real {op} departures that way ({s3a.Count}; its runways differ from everyone's {s3.Count})");
                }
            }
            if (s3.Count >= 8) return (s3, $"real departures that way ({s3.Count})");
        }
        return null;
    }

    private double Score(double? want, ProcedureLeg? fix)
    {
        if (want is null) return 0;
        if (fix is null) return 90;   // radar-vector procedures (no fix to point anywhere): only when nothing points the right way
        var b = Geo2.BearingDeg(Apt.Data.Lat, Apt.Data.Lon, fix.Lat, fix.Lon);
        return Math.Abs(Geo2.Diff(b, want.Value));
    }

    /// <summary>The best-pointing option; a random one among those within 15° of the best (and all of them when the direction is unknown).</summary>
    private (Procedure p, Transition? t) Best(List<(Procedure p, Transition? t, double score)> options)
    {
        var min = options.Min(o => o.score);
        var good = options.Where(o => o.score <= min + 15).ToList();
        var o = good[Rng.Next(good.Count)];
        return (o.p, o.t);
    }

    private static string Compass(double deg) => new[] { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" }[(int)Math.Round(deg / 45) % 8];

    /// <summary>Where each runway sits across the airport, -1 … +1 between the outermost two.</summary>
    private static List<double> Across(List<RunwayEnd> list, out V2 axis)
    {
        axis = list[0].Dir;
        var ax = axis;
        var lat = list.Select(e => V2.Cross(ax, (e.Threshold + e.FarEnd) * 0.5)).ToList();
        var mid = (lat.Max() + lat.Min()) / 2;
        var half = Math.Max(1, (lat.Max() - lat.Min()) / 2);
        return lat.Select(x => (x - mid) / half).ToList();
    }

    /// <summary>Which side of the airport a fix is on, across the runways: -1 … +1 (0 straight ahead or behind).</summary>
    private double SideOf(V2 axis, ProcedureLeg? fix)
    {
        if (fix is null) return 0;
        var p = Apt.Map.ToXY(fix.Lat, fix.Lon);
        return p.Length < 1 ? 0 : V2.Cross(axis, p * (1 / p.Length));
    }

    /// <summary>
    /// The landing runway and STAR for an arrival from this origin. The STAR comes from the origin's direction, and
    /// the runway from the STAR's side of the airport, as real approach controls run it (Orlando: PRICY and GRNCH
    /// from the west land the western runway, SNFLD and MUNGI from the east the eastern one). Only a much longer
    /// queue on that side moves an arrival to the other runway — the exception, not the rule.
    /// </summary>
    public (RunwayEnd? rwy, (Procedure p, Transition? t)? star) PlanArrival(string? origin, string? type = null, string? callsign = null)
    {
        var jet = type is null || Perf.For(type).Family != "turboprop";
        if (ArrRwy is null) SelectRunways(true);
        var list = ArrRwys.Count > 0 ? ArrRwys : ArrRwy is null ? new() : new List<RunwayEnd> { ArrRwy };
        if (list.Count == 0) return (null, null);
        var star = ChooseStar(list, origin, jet);
        if (list.Count == 1) return (list[0], star);
        var pos = Across(list, out var axis).Select(x => Math.Abs(x) < 0.3 ? x : Math.Sign(x)).ToList();
        var serving = Enumerable.Range(0, list.Count).Where(i => star is null || ServesStar(star.Value.p, list[i])).ToList();
        if (serving.Count == 0) serving = Enumerable.Range(0, list.Count).ToList();
        // The airport's published rule for this STAR (its AAUP), when it names runways that are in use.
        if (star is { } srr && Rules?.ForStar(srr.p.Name, LocalMinuteNow) is { } rule)
        {
            var ruled = serving.Where(i => rule.Runways.Contains(list[i].Ident)).ToList();
            if (ruled.Count > 0) serving = ruled;
        }
        // A landing runway the ATIS lists but real traffic hardly lands on is left to the others (user, 19 Nov, KLAS
        // "landing 26L, 19L": 19L had 6 real arrivals in 7 days against 500+ on 26L, yet every arrival from the
        // north-west was sent to its RNAV approach — "the RNAV 19L arrivals were a real problem"): under 5% of the real
        // arrivals to the listed runways, with 30 or more learned, it isn't given arrivals while another one is in use.
        if (serving.Count > 1 && Learned is { Samples.Count: > 0 } lp)
        {
            var real = serving.ToDictionary(i => i, i => lp.Arrivals.TryGetValue(list[i].Ident, out var ra) ? ra.Count : 0);
            var tot = real.Values.Sum();
            if (tot >= 30)
            {
                var used = serving.Where(i => real[i] >= tot * 0.05).ToList();
                if (used.Count > 0) serving = used;
            }
        }
        // Which of these runways real arrivals from this direction land on (the learned tracks, counted by the
        // direction they came from): shared out in those proportions — a runway gets the next arrival when its queue is
        // shortest for its real share — when 8 or more real arrivals from about this direction landed on them.
        var fromBrg = star is { } st0 && EntryFix(st0.p, st0.t) is { } ef ? (double?)Apt.Map.ToXY(ef.Lat, ef.Lon).Bearing : BearingTo(origin);
        // By the STAR it flies first (real arrivals on that STAR), else by direction.
        if (serving.Count > 1 && RealWeights(serving.Select(i => list[i]).ToList(), star?.p.Name, fromBrg, callsign) is { } rwW)
        {
            var w = serving.ToDictionary(i => i, i => rwW.GetValueOrDefault(list[i]));
            var tw = w.Values.Sum();
            if (tw > 0)
            {
                var cand = serving.Where(i => w[i] >= tw * 0.05).ToList();
                var pickR = cand.OrderByDescending(i => w[i] / tw / (0.5 + Queue(list[i]))).ThenByDescending(i => w[i]).First();
                return (list[pickR], star);
            }
        }
        var side = star is { } st ? SideOf(axis, EntryFix(st.p, st.t)) : BearingTo(origin) is { } b ? V2.Cross(axis, V2.FromBearing(b)) : 0;
        // The STAR's side is a firm preference (user: SNFLD/MUNGI to the east runway, PRICY/GRNCH to the west "9 out of
        // 10 times"), even for a STAR that comes in only a little off the runway axis (SNFLD from the north-north-east
        // in north flow): only a clearly longer queue on that side moves an arrival across.
        side = Math.Abs(side) < 0.1 ? side / 0.1 : Math.Sign(side);
        int Queue(RunwayEnd e) => Flights.Count(o => !o.Done && o.Kind == "arrival" && !o.OnGround && o.Rwy?.Runway == e.Runway);
        var minQ = serving.Min(i => Queue(list[i]));
        // Three or more landing runways (Atlanta: 08L in the north, 09R and 10 in the south): every runway on the STAR's
        // side, or in the middle, shares that side's arrivals by queue — not all to the outermost one (user, 15 Nov:
        // "planes sequenced for 8L and 10, but none for 9R"). With two, it's the STAR's side as before.
        if (list.Count >= 3)
        {
            var raw = Across(list, out _);
            var sideSet = serving.Where(i => Math.Abs(side) < 0.3 || Math.Abs(raw[i]) < 0.3 || Math.Sign(raw[i]) == Math.Sign(side)).ToList();
            if (sideSet.Count > 0)
            {
                var pick = sideSet.OrderBy(i => Queue(list[i])).ThenBy(i => Math.Abs(raw[i] - side)).ThenByDescending(i => list[i].LengthM).First();
                // Only a clearly longer queue on that side moves an arrival across the airport.
                if (Queue(list[pick]) - minQ <= 4) return (list[pick], star);
            }
        }
        var best = serving.OrderByDescending(i => pos[i] * side * 2 - 0.25 * (Queue(list[i]) - minQ)).ThenByDescending(i => list[i].LengthM).First();
        return (list[best], star);
    }

    public RunwayEnd? ArrivalRunwayFor(string? origin) => PlanArrival(origin).rwy;

    /// <summary>
    /// The departure runway and SID for a flight: the SID towards its destination, and the runway on that SID's side
    /// (westbound departures off the western runway). A stand outside the runways (a cargo or FBO ramp on the west)
    /// uses the runway on its own side whatever the direction. A runway also used for landing is the second choice.
    /// </summary>
    private RunwayEnd? DepartureRunwayFor(Flight f)
    {
        var all = DepRwys.Count > 0 ? DepRwys : DepRwy is null ? new() : new List<RunwayEnd> { DepRwy };
        if (all.Count == 0) return DepRwy;
        var list = all.Where(e => e.LengthM >= f.P.MinRunwayM).ToList();
        if (list.Count == 0) list = all;
        var sid = ChooseSid(list, f.Other, f.Callsign);
        f.SidPick = sid;
        f.SidWhy = LastSidWhy;
        if (list.Count == 1) return list[0];
        var pos = Across(list, out var axis).Select(x => Math.Abs(x) < 0.3 ? x : Math.Sign(x)).ToList();
        var serving = Enumerable.Range(0, list.Count).Where(i => sid is null || Serves(sid.Value.p, list[i])).ToList();
        if (serving.Count == 0) serving = Enumerable.Range(0, list.Count).ToList();
        // The airport's own rule for this SID (its AAUP), when it names runways that are in use.
        // Order: the flow (ATIS, or the wind without one) decides the runways in use; the AAUP rule then narrows the
        // choice among them — if its runway isn't in use, or it's outside its hours, the ATIS wins.
        var ruleNote = "";
        var rule = sid is { } sr ? Rules?.ForSid(sr.p.Name, LocalMinuteNow) : null;
        if (rule is null && sid is { } sr0 && Rules?.ForSid(sr0.p.Name) is { } off) ruleNote = $"its AAUP rule applies only{off.HoursText}";
        if (rule is not null)
        {
            var ruled = serving.Where(i => rule.Runways.Contains(list[i].Ident)).ToList();
            if (ruled.Count > 0) serving = ruled;
            else { ruleNote = $"its AAUP runway ({string.Join("/", rule.Runways)}) isn't in use, so the ATIS wins"; rule = null; }
        }
        // A runway real departures on its SID use, when there is one in use (user, 1 Jan): EPKEE7 off 25 at KDEN, which nobody flies, goes off 17L or 08.
        if (UseAirCore && !f.Test && serving.Count > 1 && sid is { } su && NamesFixes(su.p, list[serving[0]]))
        {
            var used = serving.Where(i => SidTracks(list[i].Ident, su.p.Name).Count >= 3).ToList();
            if (used.Count > 0 && used.Count < serving.Count)
            {
                ruleNote += (ruleNote.Length > 0 ? "; " : "") + $"real departures on {su.p.Name} use {string.Join(", ", used.Select(i => $"{list[i].Ident} ({SidTracks(list[i].Ident, su.p.Name).Count})"))}, not {string.Join("/", serving.Except(used).Select(i => list[i].Ident))}";
                serving = used;
            }
        }
        // Real departures second (user, 7 Dec: "AAUP should be factor 1, ADSB data should be factor two. the ATIS is a
        // cross reference for both"): among the runways in use (the ATIS's, else live traffic's or the wind's) and the
        // AAUP's, the runway real departures like this one used most — the same airline to the same destination, else any
        // to it, else the same way (RealDepsLike) — and the other only when the main one's queue is 2 or more longer
        // (user, 8 Dec: "B"; KCMH: counting aircraft still at their gates as queued flipped quiet-time choices). Queued:
        // pushed back and on the way to the runway.
        var exitBrg = BearingTo(f.Other) ?? (sid is { } sx && ExitFix(sx.p, sx.t) is { } xf ? Apt.Map.ToXY(xf.Lat, xf.Lon).Bearing : null);
        if (serving.Count > 1 && RealDepsLike(f.Other, f.Callsign, exitBrg, r => serving.Any(i => list[i].Ident == r.Rwy)) is { } rr)
        {
            int QueueD(RunwayEnd e) => Flights.Count(o => !o.Done && o != f && o.Kind == "departure" && o.OnGround && o.Rwy?.Runway == e.Runway
                && o.Phase is "pushback" or "engine start" or "taxi" or "holding short" or "lining up" or "lined up" or "takeoff roll");
            var w = serving.ToDictionary(i => i, i => rr.set.Count(r => r.Rwy == list[i].Ident));
            var tw = Math.Max(1, w.Values.Sum());
            var main = serving.OrderByDescending(i => w[i]).ThenBy(i => QueueD(list[i])).First();
            var pickD = main;
            var alt = serving.Where(i => i != main && w[i] >= tw * 0.1).OrderBy(i => QueueD(list[i])).Select(i => (int?)i).FirstOrDefault();
            var whyD = new List<string>();
            if (rule is not null) whyD.Add(rule.Source + rule.HoursText);
            else if (ruleNote.Length > 0) whyD.Add(ruleNote);
            if (sid is { } sd3) whyD.Add($"{sd3.p.Name}{(sd3.t is { } t3 ? "." + t3.Name : "")}{(f.SidWhy.Length > 0 ? $" ({f.SidWhy})" : "")}");
            else if (f.SidWhy.Length > 0) whyD.Add($"vectors ({f.SidWhy})");
            whyD.Add($"{rr.why} used {string.Join(", ", serving.Where(i => w[i] > 0).OrderByDescending(i => w[i]).Select(i => $"{list[i].Ident} {100.0 * w[i] / tw:0}%"))}");
            if (alt is { } ai && QueueD(list[main]) - QueueD(list[ai]) >= 2)
            {
                pickD = ai;
                whyD.Add($"{list[main].Ident} has {QueueD(list[main]) - QueueD(list[ai])} more waiting");
            }
            Log($"{f.Callsign}: departing runway {list[pickD].Ident} of {string.Join("/", list.Select(e => e.Ident))} — {string.Join("; ", whyD)}");
            return list[pickD];
        }
        var side = sid is { } sd ? SideOf(axis, ExitFix(sd.p, sd.t)) : BearingTo(f.Other) is { } b ? V2.Cross(axis, V2.FromBearing(b)) : 0;
        // A stand beyond the outermost runway on one side: that side's runway (no crossing the airport to depart).
        var gate = f.Spot?.P ?? f.Pos;
        var lats = list.Select(e => V2.Cross(axis, (e.Threshold + e.FarEnd) * 0.5)).ToList();
        var g = V2.Cross(axis, gate);
        var ramp = g < lats.Min() - 150 ? -1.0 : g > lats.Max() + 150 ? 1.0 : 0.0;
        // Where the stand sits across the field (-1 … +1 between the outermost runways): for a departure going
        // straight out, the runway on the terminal's side (no crossing the field to depart).
        var mid = (lats.Max() + lats.Min()) / 2; var half = Math.Max(1, (lats.Max() - lats.Min()) / 2);
        var gatePos = Math.Clamp((g - mid) / half, -1, 1);
        var straight = Math.Abs(side) < 0.4;
        int Queue(RunwayEnd e) => Flights.Count(o => !o.Done && o.Kind == "departure" && o.OnGround && o.Rwy?.Runway == e.Runway);
        var minQ = serving.Min(i => Queue(list[i]));
        var best = serving.OrderByDescending(i => pos[i] * side * 2 + pos[i] * ramp * 4 + (straight ? pos[i] * gatePos * 1.5 : 0)
                - (ArrRwys.Any(a => a.Runway == list[i].Runway) ? 1.0 : 0) - 0.25 * (Queue(list[i]) - minQ))
            .ThenByDescending(i => list[i].LengthM).First();
        // For the log: why this runway, in compass terms (the side of the field the SID heads for).
        string Side(double v) => Math.Abs(v) < 0.25 ? "straight out" : "to the " + Compass(Geo2.Norm(axis.Bearing + (v > 0 ? -90 : 90)));
        var why = new List<string>();
        if (rule is not null) why.Add(rule.Source + rule.HoursText);
        else if (ruleNote.Length > 0) why.Add(ruleNote);
        if (sid is { } sd2) why.Add($"{sd2.p.Name}{(sd2.t is { } tt ? "." + tt.Name : "")} towards {f.Other} exits {Side(side)}");
        else why.Add($"no SID; {f.Other} lies {Side(side)}");
        if (straight && ramp == 0 && Math.Abs(gatePos) > 0.2) why.Add($"its stand is on the {Compass(Geo2.Norm(axis.Bearing + (gatePos > 0 ? -90 : 90)))} side of the field");
        if (ramp != 0) why.Add($"its stand is outside the runways, {(ramp * pos[best] > 0 ? "on this runway's side" : "on the other side")}");
        var q = Queue(list[best]) - minQ;
        if (q > 0) why.Add($"{q} more waiting here than on the least busy runway");
        if (ArrRwys.Any(a => a.Runway == list[best].Runway)) why.Add("also a landing runway");
        Log($"{f.Callsign}: departing runway {list[best].Ident} of {string.Join("/", list.Select(e => e.Ident))} — {string.Join("; ", why)}");
        return list[best];
    }

    /// <summary>An air route with corners sized for the speed flown there (25° bank).</summary>
    /// <param name="from">The aircraft it's for, when it's already flying: the new path begins with the turn it can
    /// fly from the way it's going now, at its speed (25° of bank) — never a swing round on the spot.</param>
    private PathGeom AirPath(List<V2> pts, Func<int, double> plannedIas, double altFt, Flight? from = null, Func<int, double>? altAt = null, double? fromDir = null)
    {
        double? startDir = null; double startR = 0;
        if (from is { OnGround: false, Path: { } old } && pts.Count > 0 && (pts[0] - from.Pos).Length < 100)
        {
            var d = fromDir ?? old.At(Math.Clamp(from.S, 0, old.Length)).dir;
            startDir = from.Reverse && fromDir is null ? Geo2.Norm(d + 180) : d;
            var v0 = Wind.Tas(Math.Max(from.Ias, 140), from.AltFt) * Kt;
            startR = Math.Max(600, v0 * v0 / (G * Math.Tan(25 * Math.PI / 180)));
        }
        // Corners it reaches in the next 3 minutes are sized for at least the speed it's flying now (8 Dec, KBOS: ENY444G
        // and UAL1598 "flew 1.0–1.2 nm wide of its path — the path turns tighter than it can fly": new ways in planned for
        // 180–210 kt while still at 250, so they fell behind their plan and the ones behind caught up).
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).Length;
        var nowIas = from is { OnGround: false } fr ? fr.Ias : 0;
        var soonM = nowIas * Kt * 180;
        return new PathGeom(pts, i =>
        {
            var ias = plannedIas(i);
            if (ias <= 1) return 30;
            if (i < cum.Length && cum[i] < soonM) ias = Math.Max(ias, nowIas);
            // Still cruising there (more than 100 nm from the end of the way, high up): at the speed it flies now — at
            // FL310–390 a jet's true airspeed is 400 kt and more (user, 10 Dec, SLC–EWR: 33 "turned 10° in 5 s at 240 kt"
            // high up, corners drawn for the slower speed it would only have once descending).
            else if (i < cum.Length && nowIas > 0 && altFt > 18000 && cum[^1] - cum[i] > 100 * Geo2.MPerNm) ias = Math.Max(ias, nowIas);
            // Further on, the speed it can have slowed to by then (about 15 kt a minute, descending and slowing): every
            // corner flyable at the speed it will really be doing there (9 Dec, KSFO: ASA33 "flew 1.1 nm wide" of a
            // corner 4 minutes ahead drawn for its planned speed, which started the break-off chain).
            else if (i < cum.Length && nowIas > 0) ias = Math.Max(ias, nowIas - 15 * (cum[i] / Math.Max(1, nowIas * Kt * 60)));
            var hAlt = altAt?.Invoke(i) ?? altFt;
            var tas = Wind.Tas(ias, hAlt);
            // At the speed it goes round over the ground (user, 13 Dec, KSEA–KIAD: with a 90–100 kt tailwind at FL350
            // the corners, drawn for the true airspeed, were flown about 20% sharper): the tailwind on either leg added.
            var tail = 0.0;
            if (i > 0 && i + 1 < pts.Count)
            {
                var w = WindAt(hAlt);
                tail = Math.Max(0, Math.Max(-w.Headwind((pts[i] - pts[i - 1]).Bearing), -w.Headwind((pts[i + 1] - pts[i]).Bearing)));
            }
            var v = (tas + tail) * Kt;
            return Math.Max(600, v * v / (G * Math.Tan(25 * Math.PI / 180)));
        }, G * Math.Tan(25 * Math.PI / 180), startDir: startDir, startRadius: startR, flyBy: true);
    }

    /// <summary>
    /// A departure's corners sized for the speed it will really be flying there (user, 28 Nov: "Even one loop or
    /// unrealistic turn is a failure" — the SID's corners were sized for 190 kt, and at 13 nm a jet is doing 250):
    /// about 190 kt in the first 3 nm, 230 to 8 nm, 250 below 10,000 ft and 290 above, the height from a normal climb
    /// (about 800 ft per nm), each at 25° of bank.
    /// </summary>
    private PathGeom DeparturePath(List<V2> pts, out List<int> map, RunwayEnd? rwy = null)
    {
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).Length / Geo2.MPerNm;
        // Within 10 nm, corners never tighter than real departures off this runway fly them (their real speed there,
        // plus wind — KK2, 14 Dec: KIAH 33L departures turned ~3°/s at 219 kt on corners drawn for 190 kt).
        var realR = rwy is not null ? DepTurnRadiusM(rwy) : 0;
        double R(int i)
        {
            if (i <= 1) return 30;
            var dNm = cum[Math.Clamp(i, 0, cum.Length - 1)];
            var alt = Math.Min(Apt.ElevationFt + 800 * dNm, 18000);
            var ias = dNm < 3 ? 190 : dNm < 8 ? 230 : alt < 10000 ? 250 : 290;
            var v = Wind.Tas(ias, alt) * Kt;
            var r = Math.Max(600, v * v / (G * Math.Tan(25 * Math.PI / 180)));
            return dNm >= 1.5 && dNm < 10 ? Math.Max(r, realR) : r;
        }
        var radii = Enumerable.Range(0, pts.Count).Select(R).ToList();
        var (p2, r2) = TurnBacks(pts, radii, out map);
        return new PathGeom(p2, i => r2[Math.Clamp(i, 0, r2.Count - 1)], G * Math.Tan(25 * Math.PI / 180), flyBy: true);
    }

    /// <summary>
    /// A corner that turns back on itself (more than 110°) flown as a pilot flies it: the turn at its own radius towards
    /// the side the route goes on to, then direct to the next point (1 Dec, KONT: POM1 climbs ahead to 2.8 nm east of
    /// 08L, then goes direct to a fix 6.6 nm west on the same line — a 180° corner no radius fits, so the path folded
    /// into a hairpin and every departure flew more than a mile wide of it).
    /// </summary>
    internal static (List<V2> pts, List<double> radii) TurnBacks(List<V2> pts, List<double> radii) => TurnBacks(pts, radii, out _);
    /// <param name="map">Index in the result of each of the given points (arc points are added between them).</param>
    internal static (List<V2> pts, List<double> radii) TurnBacks(List<V2> pts, List<double> radii, out List<int> map)
    {
        var op = new List<V2>(); var or = new List<double>();
        map = new List<int>();
        for (var i = 0; i < pts.Count; i++)
        {
            map.Add(op.Count);
            op.Add(pts[i]); or.Add(radii[i]);
            if (i < 1 || i + 1 >= pts.Count) continue;
            var inLeg = pts[i] - (op.Count >= 2 ? op[op.Count - 2] : pts[i - 1]);
            var outLeg = pts[i + 1] - pts[i];
            if (inLeg.Length < 50 || outLeg.Length < 50) continue;
            var turn = Geo2.Diff(outLeg.Bearing, inLeg.Bearing);
            if (Math.Abs(turn) <= 110) continue;
            // Which way: towards where the route goes on to (the point after next), else the shorter way.
            var ahead = pts[Math.Min(i + 2, pts.Count - 1)] - pts[i];
            var cross = V2.Cross(inLeg.Unit, ahead);
            var side = Math.Abs(cross) > 100 ? Math.Sign(cross) : Math.Sign(turn);   // +1: left (counter-clockwise); Diff(out, in) > 0 is a left turn
            var r = Math.Max(600, radii[i]);
            var hdg = inLeg.Bearing;
            var pos = pts[i];
            // Bearing grows clockwise: a left turn takes it down.
            for (var k = 0; k < 24; k++)
            {
                var toNext = (pts[i + 1] - pos).Bearing;
                if (Math.Abs(Geo2.Diff(toNext, hdg)) < 15) break;
                var step = 15.0;
                var newHdg = Geo2.Norm(hdg - side * step);
                // Chord of the arc for a 15° change of heading.
                var chord = 2 * r * Math.Sin(step / 2 * Math.PI / 180);
                pos = pos + V2.FromBearing(Geo2.Norm(hdg - side * step / 2)) * chord;
                hdg = newHdg;
                if ((pts[i + 1] - pos).Length < r) break;   // the point is inside the turn: no closer to aim from
                op.Add(pos); or.Add(r);
            }
        }
        return (op, or);
    }

    // ------------------------------------------------------------------ arrivals

    /// <summary>Spawns an arrival <paramref name="distNm"/> track miles from touchdown.</summary>
    public Flight? SpawnArrival(double distNm, bool test, ScheduleLeg? leg = null, (RunwayEnd? rwy, (Procedure p, Transition? t)? star)? planned = null,
        (V2 pos, double altFt, double cruiseFt)? entry = null, List<V2>? via = null)
    {
        if (ArrRwy is null) SelectRunways(true);
        var plan = planned ?? (leg is not null ? PlanArrival(leg.Dep, leg.Type, leg.Callsign) : (ArrRwy, null));
        var rwy = plan.Item1;
        if (rwy is null) return null;
        AircraftIdentity id;
        Perf perf;
        var tries = 0;
        string cs, other;
        if (leg is not null)
        {
            id = new AircraftIdentity(leg.Operator, leg.Type, leg.Callsign, leg.Dep);
            perf = Perf.For(leg.Type);
            cs = leg.Callsign;
            other = leg.Dep;
        }
        else
        {
            do
            {
                id = Source.NewAircraft(Apt.Icao, 2, Rng);
                perf = Perf.For(id.Type);
            } while (rwy.LengthM < perf.MinRunwayM && ++tries < 6);
            (cs, other) = Source.NewFlight(Apt.Icao, id.Airline, false, Rng, id.Type);
            plan = PlanArrival(other);
            if (plan.Item1 is { } r2 && r2.LengthM >= perf.MinRunwayM) rwy = r2;
        }
        var f = new Flight { Id = NewId(), Callsign = cs, Airline = id.Airline, Type = id.Type, Other = other, Kind = "arrival", P = perf, Rwy = rwy, Test = test,
            Reg = leg?.Reg ?? "", Title = leg?.Title ?? "", Brand = leg?.Airline };
        f.StarPick = plan.Item2;
        f.Via = via;
        f.OnGround = false;
        f.Gear = false;
        if (entry is { } en)
        {
            // Its height first (user, 13 Dec, KORD–KSEA: built at 0 ft, the real band dropped every floor as above it —
            // "48 ceilings, 0 floors" — so nothing kept it from going under the real heights).
            f.AltFt = en.altFt;
            BuildArrivalPath(f, null, en.pos);
            f.S = 0;
            var (ep, edir, _) = f.Path!.At(0);
            f.Pos = ep; f.Heading = edir;
            f.CruiseFt = Math.Max(en.cruiseFt, en.altFt);
            // Never start above what the procedure ahead allows: at the start of a session flights appear wherever the
            // schedule has them, some already on the STAR (SWA2236 29 nm out at 11,270 ft, 5 nm before "at 7,000" at
            // BUNIE) — they'd have been brought down to it already.
            f.AltFt = Math.Min(en.altFt, Restricted(f, en.altFt));
            // And no higher than a 3:1 descent along the way it will fly, +1,000 ft (22 Nov: as an airport or neighbour
            // starts, arrivals appear where the whole sky had them — UAL2036 74 nm out at 30,850 ft, SWA2463 52 nm out
            // at 24,640 ft — the whole sky's own descent for an airport not yet run in detail).
            var dth0 = f.ThrS / Geo2.MPerNm;
            f.AltFt = Math.Max(Math.Min(f.AltFt, rwy.ElevationFt + 1000 + 300 * dth0), Math.Min(en.altFt, rwy.ElevationFt + 3000));
            f.Ias = ArrivalSpeed(f, dth0);
            f.Gs = Wind.Tas(f.Ias, f.AltFt);
            ReapplyRealBand(f);   // the floors against the height it actually starts at
            f.SetPhase("arriving", Time);
            Flights.Add(f);
            return f;
        }
        f.AltFt = rwy.ElevationFt + 11000;   // about where it will start, until the way in says (13 Dec)
        BuildArrivalPath(f, null);
        f.S = Math.Max(0, f.ThrS - distNm * Geo2.MPerNm);
        var (p, dir, _) = f.Path!.At(f.S);
        f.Pos = p;
        f.Heading = dir;
        var dth = (f.ThrS - f.S) / Geo2.MPerNm;
        f.AltFt = Restricted(f, Math.Min(rwy.ElevationFt + 11000, Profile(rwy, dth)));
        // Restrictions already behind where it starts aren't its to meet.
        f.Checks.RemoveAll(c => c.S <= f.S + 50);
        ReapplyRealBand(f);   // the floors against the height it starts at (13 Dec)
        f.Ias = ArrivalSpeed(f, dth);
        f.Gs = f.Ias;
        f.Gear = dth < 6.5;
        f.SetPhase(dth < 12 ? "approach" : "arriving", Time);
        Flights.Add(f);
        return f;
    }

    /// <summary>
    /// The planned descent (energy model): about 318 ft per nm (3°, the pilots' 3:1), except level pieces where the
    /// aircraft slows down, because a jet can't slow while descending on a normal path (Airbus / FSF: clean on a 3°
    /// path it can't decelerate at all). Slowing in level flight takes about 1 nm per 10 kt clean and 12.5 kt per nm
    /// with approach flaps, so 250→210 levels off for 4 nm at 20 nm out, 210→180 for 2.4 nm at 12 nm and 180→170
    /// for 0.8 nm at 7 nm; the glidepath is then joined at about 2,000 ft, 6 nm out.
    /// </summary>
    private static double Profile(RunwayEnd rwy, double dthNm)
    {
        // Above 10,000 ft: a descent path with a 4 nm level piece at 10,000 ft to slow to 250 kt (14 CFR 91.117).
        var d10 = D10(rwy);
        // A slightly shallower plan above it (about 290 ft per nm) puts the top of descent a little early, so the
        // aircraft reaches 10,000 ft on the path with room to slow, as crews plan (3:1 plus a margin).
        if (dthNm > d10 + 4) return 10000 + (dthNm - d10 - 4) * 290;
        if (dthNm > d10) return 10000;   // 4 nm level: 280 → 250 kt at about 10 kt per nm
        return ProfileLow(rwy, dthNm);
    }

    /// <summary>Distance from the runway where the planned descent reaches 10,000 ft.</summary>
    private static double D10(RunwayEnd rwy)
    {
        var level = SlowSteps.Sum(st => (st.fromKt - st.toKt) / (st.fromKt > 210 ? 10.0 : 12.5));
        return (10000 - rwy.ElevationFt - 50) / 318.4 + level;
    }

    private static double ProfileLow(RunwayEnd rwy, double dthNm)
    {
        var d = Math.Max(0, dthNm);
        var level = 0.0;
        foreach (var (at, from, to) in SlowSteps)
        {
            var len = (from - to) / (from > 210 ? 10.0 : 12.5);
            level += Math.Clamp(d - (at - len), 0, len);
        }
        return rwy.ElevationFt + 50 + (d - level) * 318.4;
    }

    private static readonly (double atNm, double fromKt, double toKt)[] SlowSteps = { (20, 250, 210), (12, 210, 180), (7, 180, 170) };

    /// <summary>
    /// How fast the aircraft can slow down right now (kt per second), from its configuration and how steeply it is
    /// descending: in level flight about 10 kt per nm clean, 12.5 with approach flaps, 25 with gear and landing
    /// flaps (Airbus Flight Operations Briefing Note / FSF ALAR 4.2), minus about 1 kt per nm for every 32 ft per nm
    /// of descent (a 3° path takes ~10, so clean on a 3° path ≈ 0), plus a little for speedbrakes when in a hurry.
    /// </summary>
    private static double DecelRate(Flight f, double targetKt, double aglFt)
    {
        double cfg = f.Gear ? 25 : f.Ias <= f.P.MinClean + 2 ? 12.5 : 10;
        var gs = Math.Max(60, f.Gs);
        var gradient = -f.Vs * 60 / gs;   // ft per nm of descent (negative when climbing)
        var brakes = !f.Gear && aglFt > 1000 && f.Ias - targetKt > 10 ? (f.Ias > 250 ? 3.0 : 1.5) : 0;
        var perNm = cfg + brakes - gradient / 32;
        return Math.Clamp(perNm * gs / 3600, 0, 1.5);
    }

    /// <summary>The arrival route: STAR, then the approach (or vectors to final), then the runway.</summary>
    /// <summary>
    /// The filed-route points still ahead of a position: those after the leg it is on (the leg nearest to it, the leg
    /// into the first point counting from the position itself), and none within 3 nm. The old test (is the next point
    /// nearer than the one before it?) kept every point once it was well past several (22–23 Nov, KBOS: a longer real
    /// track for JBU734 rebuilt its route back to airway points 100+ nm behind — 155 nm to go became 488 — and it turned
    /// round; the whole stream behind it was torn up).
    /// </summary>
    public static List<V2> ViaAhead(List<V2> fv, V2 pos)
    {
        if (fv.Count == 0) return new();
        // The leg (k-1 → k) nearest the position; leg 0 is the one into the first point.
        var bestK = 0; var bestD = double.MaxValue;
        for (var k = 1; k < fv.Count; k++)
        {
            var d = SegDist(pos, fv[k - 1], fv[k]);
            if (d < bestD - 1) { bestD = d; bestK = k; }
        }
        // Beyond the last point (closer to it, and past it along the last leg): nothing left.
        if (fv.Count >= 2)
        {
            var last = fv[^1]; var legDir = (last - fv[^2]);
            if (legDir.Length > 1 && V2.Dot(pos - last, legDir) > 0 && (pos - last).Length < bestD + 1) return new();
        }
        if (fv.Count == 1 || (bestK == 1 && (pos - fv[0]).Length <= bestD + 1 && V2.Dot(pos - fv[0], fv[1] - fv[0]) < 0)) bestK = 0;
        var res = fv.Skip(bestK).ToList();
        while (res.Count > 0 && (res[0] - pos).Length < 3 * Geo2.MPerNm) res.RemoveAt(0);
        return res;
    }

    private void BuildArrivalPath(Flight f, V2? from, V2? entry = null)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { BuildArrivalPathCore(f, from, entry); }
        finally { Interlocked.Increment(ref _builds); Interlocked.Add(ref _buildTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0); }
    }

    private void BuildArrivalPathCore(Flight f, V2? from, V2? entry = null)
    {
        f.VectorRejoinS = double.NegativeInfinity;
        f.DetourSec = 0;
        var altFixes = new List<AirPoint>();
        var named = new List<AirPoint>();
        var rwy = f.Rwy!;
        // The air core first where the runway has a real band (step 2, 29 Dec); else LAIA's own rules below.
        // (Not during a go-around: its way back round is the go-around's — 29 Dec, KLAX: the air core put SWA756 straight back
        // onto the final it had just gone around from, and it went around again every second.)
        if (UseAirCore && !f.Test && f.Phase != "go-around" && !f.WentAround && (from ?? entry) is { } acStart && TryAirCorePath(f, rwy, acStart)) return;
        f.AirCore = false;
        var route = new List<V2>();
        var speeds = new List<double>();
        var names = new List<string>();
        int starIdx0 = -1, starIdx1 = -1;
        var usedModel = false; var modelNote = "";
        // Each stage timed for the take-over line (agreed 26 Dec, KLAX: take-overs took 105–300 ms building the way in,
        // and the real-track search blamed before was never used — measured now, stage by stage).
        var tStage = System.Diagnostics.Stopwatch.GetTimestamp();
        void Mark(int k) { var now = System.Diagnostics.Stopwatch.GetTimestamp(); Interlocked.Add(ref _stg[k], now - tStage); tStage = now; }
        // A sector measured from another way of landing (the airport turned round) means nothing for this runway.
        if (f.FlowSector is not null && !(Math.Abs(Geo2.Diff(f.FlowHdg, rwy.Heading)) < 30)) f.FlowSector = null;
        f.FlowHdg = rwy.Heading;
        _flowSector = f.FlowSector;
        if (from is { } start)
        {
            route.Add(start);
            _flowSector = f.FlowSector ??= EntrySector(rwy, new[] { start });
            route.AddRange(Vectors(start, rwy, ShapeFor(rwy, sector: _flowSector)));
        }
        else
        {
            var star = PickStar(f, rwy, out var starLegs);
            var starPts = star is null ? new List<AirPoint>() : Apt.LegsToPoints(starLegs, entry ?? V2.FromBearing(Rng.Next(360), 40 * Geo2.MPerNm), 11000, out _);
            // A STAR shared with another airport (MLB's BITHO7 is MCO's too): where this copy has no restriction at a fix
            // and the other airport's copy does, that one applies.
            if (star is not null && SharedArrivals is { } shared)
                for (var k = 0; k < starPts.Count; k++)
                {
                    var sp = starPts[k];
                    if (sp.Fix.Length == 0 || sp.AltMinFt > 0 || sp.AltMaxFt > 0) continue;
                    var other = shared.Where(a => AirportRules.Base(a.Name) == AirportRules.Base(star.Name))
                        .SelectMany(a => a.Legs.Concat(a.RunwayTransitions.SelectMany(t => t.Legs)).Concat(a.EnrouteTransitions.SelectMany(t => t.Legs)))
                        .FirstOrDefault(l => l.Fix.Equals(sp.Fix, StringComparison.OrdinalIgnoreCase) && l.AltDesc > 0);
                    if (other is null) continue;
                    double mn = 0, mx = 0;
                    switch (other.AltDesc) { case 1: mn = mx = other.Alt1Ft; break; case 2: mn = other.Alt1Ft; break; case 3: mx = other.Alt1Ft; break; case 4: mx = other.Alt1Ft; mn = other.Alt2Ft; break; }
                    starPts[k] = sp with { AltMinFt = mn, AltMaxFt = mx, SpeedKt = sp.SpeedKt is > 0 and < 400 ? sp.SpeedKt : other.SpeedKt };
                }
            // The chart's "expect" altitudes and speeds are restrictions too (user, 13 Nov), where the procedure data
            // has none at that fix.
            if (star is not null && StarExpects is { } se && se.TryGetValue(star.Name, out var exps))
                for (var k = 0; k < starPts.Count; k++)
                {
                    var sp = starPts[k];
                    if (sp.Fix.Length == 0) continue;
                    // All that apply to this arrival (BITHO7's LAMMA: 12,000 ft landing Orlando, and 250 kt when
                    // Orlando lands south); one for this runway or flow first.
                    foreach (var ex in exps.Where(e => e.fix.Equals(sp.Fix, StringComparison.OrdinalIgnoreCase) && ExpectApplies(e.when, rwy.Ident, rwy.Heading))
                                 .OrderBy(e => e.when.Length == 0))
                    {
                        if (sp.AltMinFt <= 0 && sp.AltMaxFt <= 0 && (ex.min > 0 || ex.max > 0)) sp = sp with { AltMinFt = ex.min, AltMaxFt = ex.max };
                        if (sp.SpeedKt is <= 0 or >= 400 && ex.kt > 0) sp = sp with { SpeedKt = ex.kt };
                    }
                    starPts[k] = sp;
                }
            // Handed over from the whole sky: direct to the STAR, joining it at the first fix that isn't further out
            // than the aircraft already is.
            // The fix it's cleared direct to must be ahead: not behind it on the way in (heading away from the airport),
            // and not one it would have to pass and then turn back from by more than 90° to follow the STAR. The whole sky
            // flies the great circle, so an arrival can be beside its STAR's first fix (JBU228 from San Juan, east of
            // MUNGI): it then goes direct to the next fix (HIJON) instead of flying back to MUNGI and looping round.
            // Many STARs run on to a fix at or near the airport and end in "expect radar vectors" (LaGuardia's VADDR1
            // ends right over the field). Real controllers turn the traffic off them well before that, onto a downwind
            // or base, so the STAR is only flown until it's about 8 nm from the airport.
            // With the real-data cone (user, 6 Dec: "the ADSB data should be the main source of truth"), the STAR is kept
            // whole: where real traffic leaves it, the cone shows it, and the way in is chosen against the cone below.
            var cone = !_noRealWay && f != UserArr ? ConeFor(rwy) : null;
            // The cone's candidates start from the whole STAR; the cut one below is only the fallback when none of them
            // can be flown (7 Dec, UAL2298: with no candidate, the uncut STAR was flown — 311 nm from 117 nm out — and
            // refused, 36 times).
            var starNoCut = starPts.ToList();
            var near0 = starPts.FindIndex(p => p.P.Length < 8 * Geo2.MPerNm);
            if (near0 >= 0) starPts.RemoveRange(near0, starPts.Count - near0);
            // The chart's "Expect radar vectors to final approach course after PAPPI" (WYNDE3 landing west, user 21 Nov):
            // without real tracks for this STAR and runway to follow, the STAR is flown to that fix and the vectors
            // start there, not at the STAR's last fix.
            if (star is not null && StarExpects is { } se2 && se2.TryGetValue(star.Name, out var vexp)
                && vexp.Where(e => e.how == "vectors after" && ExpectApplies(e.when, rwy.Ident, rwy.Heading)).OrderBy(e => e.when.Length == 0).ToList() is [var vAfter, ..])
            {
                var vi = starPts.FindIndex(p => p.Fix.Equals(vAfter.fix, StringComparison.OrdinalIgnoreCase));
                if (vi >= 0 && vi < starPts.Count - 1 && RealFan(rwy, starPts) is not { Count: >= 3 })
                {
                    starPts.RemoveRange(vi + 1, starPts.Count - vi - 1);
                    if (_vecNoteLogged.Add($"{star.Name}|{rwy.Ident}")) Log($"{star.Name} for {rwy.Ident}: vectors to final after {vAfter.fix} (the chart), no real tracks to follow");
                }
            }
            var fullStar = starPts.ToList();
            var trimmed = 0;
            // Still on its filed route (airways) to the STAR: those points first, dropping the ones it has passed; the
            // STAR is joined from the last of them.
            var via = new List<V2>();
            if (entry is { } env && f.Via is { Count: > 0 } fv)
            {
                via = ViaAhead(fv, env);
                f.Via = via.Count > 0 ? via : null;
            }
            if ((via.Count > 0 ? via[^1] : entry) is { } en0)
            {
                bool Ahead(int k)
                {
                    var p = starPts[k].P;
                    if (p.Length > en0.Length + 5 * Geo2.MPerNm) return false;
                    var to = p - en0;
                    if (to.Length < 2 * Geo2.MPerNm) return k + 1 >= starPts.Count;             // practically there: the next one, if any
                    if (Math.Abs(Geo2.Diff(to.Bearing, (new V2(0, 0) - en0).Bearing)) > 90) return false;     // behind, away from the airport
                    if (k + 1 >= starPts.Count) return true;
                    var outb = starPts[k + 1].P - p;
                    return outb.Length < 1 || Math.Abs(Geo2.Diff(to.Bearing, outb.Bearing)) <= 90;
                }
                var k0 = Enumerable.Range(0, starPts.Count).FirstOrDefault(Ahead, -1);
                if (k0 > 0) { starPts.RemoveRange(0, k0); trimmed = k0; }
                else if (k0 < 0) { trimmed = starPts.Count; starPts.Clear(); }
            }
            // Where real traffic is turned off this STAR and how it's vectored onto final (adsb.lol): the STAR up to
            // there, then the way a real arrival on it flew to the final (user, 15 Nov, KORD: arrivals from the
            // northwest "blindly following the STAR and not taking into consideration the ADSB data on vectors to final").
            (int cut, List<V2> pts)? realVec = null;
            // The fan comes from the whole STAR (as far as 8 nm out), so an arrival that starts part-way along it, or
            // already past where real traffic turns off it, still flies the real tracks.
            var fan = fullStar.Count >= 2 && !_noRealWay ? RealFan(rwy, fullStar) : null;
            var fanKey = $"{rwy.Ident}|{star?.Name}";
            f.Fan = null;
            if (fan is { Count: >= 3 })
            {
                if (f.FanKey != fanKey) { f.FanKey = fanKey; f.FanIdx = _fanQuiet; }
                f.FanIdx = Math.Clamp(f.FanIdx, 0, fan.Count - 1);
                var cutT = fan[f.FanIdx].cut - trimmed;
                if (cutT >= 0 && cutT < starPts.Count)
                {
                    realVec = (cutT, fan[f.FanIdx].pts);
                    f.Fan = fan;
                    f.FanLeave = fan[f.FanIdx].pts[0];
                }
                else if (entry is { } en2)
                {
                    // Already past where real traffic turns off (user, 19 Nov, UAL1664 put on a made-up downwind when
                    // traffic started close in): join the real track that passes nearest, from the point after the
                    // nearest one, if one passes within 5 nm.
                    var bestD = 5 * Geo2.MPerNm; int bi = -1, bj = -1;
                    for (var t = 0; t < fan.Count; t++)
                    {
                        var tp = fan[t].pts;
                        for (var j = 0; j + 3 < tp.Count; j++)
                        {
                            var d = (tp[j] - en2).Length;
                            if (d < bestD) { bestD = d; bi = t; bj = j; }
                        }
                    }
                    if (bi >= 0)
                    {
                        f.FanIdx = bi; f.Fan = fan; f.FanLeave = fan[bi].pts[0];
                        starPts.Clear();
                        starPts.AddRange(fan[bi].pts.Skip(bj + 1).Select(q => new AirPoint(q, "")));
                        realVec = (starPts.Count - 1, new List<V2>());
                    }
                }
            }
            if (f.Fan is null) f.FanKey = null;
            // The learned way in (Step 6, part 2): from where the arrival comes within 45 nm of the runway — the STAR
            // up to there, or where it is when it's already inside — the way the model says real traffic flies to this
            // runway from there, in this wind and this busy. It replaces the real-track pieces above; the final, the
            // route check (with the next candidate, then the standard way in, if it's refused) and the spacing tools
            // all work on it as on any way in.
            if (LearnedRoutes is { } model && !_noRealWay && f != UserArr && _routeModelTry < model.K)
            {
                var nm45 = 45 * Geo2.MPerNm;
                V2 mAt; double mTrack; var keepStar = -1;
                if (entry is { } enm && (enm - rwy.Threshold).Length <= nm45)
                {
                    mAt = enm;
                    var nxt = via.Count > 0 ? via[0] : starPts.Count > 0 ? starPts[0].P : rwy.Threshold;
                    mTrack = (nxt - enm).Length > 100 ? (nxt - enm).Bearing : f.Heading;
                }
                else
                {
                    var k = starPts.FindIndex(q => (q.P - rwy.Threshold).Length <= nm45);
                    if (k < 0 && starPts.Count > 0) k = starPts.Count - 1;
                    if (k < 0) { mAt = default; mTrack = double.NaN; }
                    else
                    {
                        mAt = starPts[k].P; keepStar = k - 1;
                        var prev = k > 0 ? starPts[k - 1].P : entry ?? starPts[k].P - V2.FromBearing(f.Heading, 1000);
                        mTrack = (mAt - prev).Length > 100 ? (mAt - prev).Bearing : f.Heading;
                    }
                }
                if (!double.IsNaN(mTrack))
                {
                    var distNm = (mAt - rwy.Threshold).Length / Geo2.MPerNm;
                    var altEst = rwy.ElevationFt + Math.Min(16000, 330 * distNm);
                    var myEta = Time + distNm * 3600 / 250;
                    var arrs = Flights.Where(o => o != f && !o.Done && o.Kind == "arrival" && !o.OnGround && !double.IsNaN(o.EtaNominal) && Math.Abs(o.EtaNominal - myEta) < 1800).ToList();
                    var feats = RouteModel.Features(rwy, mAt, altEst, mTrack, Wind, arrs.Count(o => o.Rwy?.Runway == rwy.Runway), arrs.Count);
                    var ways = model.Predict(Apt.Icao, rwy, feats);
                    if (_routeModelTry < ways.Count)
                    {
                        var way = ways[_routeModelTry];
                        // Up to where it's lined up on the final (inside 12 nm, within 0.3 nm of the centreline, going the
                        // runway's way): the approach takes over from there.
                        // (Starting at the entry itself: the route already begins there.)
                        var mp = keepStar < 0 && entry is not null ? new List<V2>() : new List<V2> { mAt };
                        for (var i = 0; i < way.Points.Count; i++)
                        {
                            var q = way.Points[i];
                            var outNm = -rwy.Along(q) / Geo2.MPerNm;
                            if (outNm < 2.5) break;
                            mp.Add(q);
                            var lined = i > 0 && Math.Abs(rwy.Offset(q)) < 0.3 * Geo2.MPerNm && outNm < 12
                                && Math.Abs(Geo2.Diff((q - way.Points[i - 1]).Bearing, rwy.Heading)) < 20;
                            if (lined) break;
                        }
                        if (mp.Count == 0 && keepStar < 0) mp.Add(mAt + (rwy.Threshold - mAt).Unit * 100);
                        realVec = (keepStar, mp);
                        if (keepStar < 0) via.Clear();
                        f.Fan = null; f.FanKey = null;
                        usedModel = true;
                        modelNote = $"the learned way in (LAIA's model, {100 * way.Prob:0}% likely{(_routeModelTry > 0 ? $", choice {_routeModelTry + 1}" : "")})";
                    }
                }
            }
            // The way in chosen against the real-data cone: the STAR as charted into the approach, off the STAR after each
            // of its points with vectors to the final joined at a range of distances, and the learned model's way — the one
            // inside the cone (the charted one when it is), else the one most inside.
            ConeWay? coneWay = null;
            if (cone is not null)
            {
                {
                    var way0 = new List<V2>();
                    if (f.Pos.Length > 1) way0.Add(f.Pos);
                    if (entry is { } enw0) { way0.Add(enw0); way0.AddRange(via); }
                    way0.AddRange(starPts.Select(p => p.P));
                    _flowSector = f.FlowSector = EntrySector(rwy, way0) ?? f.FlowSector;
                }
                coneWay = ConeWayIn(f, rwy, starNoCut.Skip(Math.Min(trimmed, starNoCut.Count)).ToList(), realVec, entry, via, cone);
                if (coneWay is not null)
                {
                    starPts = coneWay.Star.ToList();
                    realVec = null;
                }
            }
            var starOnly = coneWay?.StarOnly ?? starPts.Count;
            if (coneWay is null && realVec is { } rv)
            {
                starOnly = rv.pts.Count == 0 ? 0 : rv.cut + 1;   // joined a real track: no STAR left
                starPts.RemoveRange(rv.cut + 1, starPts.Count - rv.cut - 1);
                starPts.AddRange(rv.pts.Select(q => new AirPoint(q, "")));
            }
            // No real tracks off this STAR to this runway (user, 19 Nov, AAL2867 on SHAIN2 for 27C sent straight across
            // the field to the approach's first fix): from where the STAR ends, the way real arrivals to this runway
            // that passed there flew on — whichever STAR they came by.
            // Real traffic often leaves a STAR long before its end (20 Nov, KLAS: every CRESO5 arrival to 01L flew the
            // STAR round the east side and a built pattern back — SWA2522's loop — while real arrivals from there are
            // turned straight in): from the STAR's end back towards its start, the first point real arrivals to this
            // runway passed going its way, and the STAR is left there.
            if (coneWay is null && realVec is null && starPts.Count > 0 && !_noRealWay)
            {
                for (var k = starPts.Count - 1; k >= 0; k--)
                {
                    // At the STAR's end any way on (as before); earlier along it, only traffic going the STAR's way.
                    var dir = k == starPts.Count - 1 ? double.NaN : k > 0 ? (starPts[k].P - starPts[k - 1].P).Bearing : (starPts[1].P - starPts[0].P).Bearing;
                    if (DirectionTrack(rwy, starPts[k].P, dir) is not { } dtr) continue;
                    starPts.RemoveRange(k + 1, starPts.Count - k - 1);
                    starPts.AddRange(dtr.Select(q => new AirPoint(q, "")));
                    realVec = (starPts.Count - 1, new List<V2>());
                    break;
                }
            }
            // Where real controllers turn traffic off this STAR (user, 28 Nov: "LAIA didnt turn anyone off the WYNDE
            // arrivals" — at O'Hare real WYNDE3 arrivals are vectored off after FIYER): the STAR is flown to the last
            // fix real arrivals on it still pass, then vectors to the final from there — LAIA's own downwind, base and
            // intercept, never the real tracks themselves. Only where enough real arrivals flew it (8 or more).
            var turnOffNote = coneWay?.Note ?? "";
            if (coneWay is null && realVec is null && star is not null && starPts.Count > 1 && StarTurnOff(star, rwy) is { } to)
            {
                var k = starPts.FindLastIndex(q => q.Fix == to.lastFix);
                if (k >= 0 && k < starPts.Count - 1)
                {
                    starPts.RemoveRange(k + 1, starPts.Count - k - 1);
                    turnOffNote = $" (vectored off after {to.lastFix}, as {to.n} real arrivals were)";
                }
                else if (k < 0 && fullStar.FindLastIndex(q => q.Fix == to.lastFix) is var kf and >= 0 && fullStar.IndexOf(starPts[0]) > kf)
                {
                    // Taken over already past the turn-off fix (30 Nov, KORD: ENY3575 picked up after FIYER flew the rest
                    // of WYNDE3 past the field and back): vectors from where it is.
                    starPts.Clear();
                    turnOffNote = $" (vectored off after {to.lastFix}, as {to.n} real arrivals were)";
                }
            }
            // A STAR whose end runs on past the airport the landing way (built for the other flow: a downwind for the
            // opposite runway) when vectors take it from there: the part beside and beyond the field going that way is
            // left out — a controller turns it off before, never past the field and back (30 Nov, KORD: ENY3575 flew
            // WYNDE3 22 nm beyond O'Hare, then reversed onto its downwind).
            if (coneWay is null && realVec is null && starPts.Count >= 2 && rwy.Along(starPts[^1].P) > 0 && Math.Abs(rwy.Offset(starPts[^1].P)) > 1 * Geo2.MPerNm)
            {
                var baseOut = ShapeFor(rwy, sector: _flowSector).BaseNm * Geo2.MPerNm;
                var cut = starPts.Count;
                while (cut > 1)
                {
                    var q = starPts[cut - 1].P; var leg = q - starPts[cut - 2].P;
                    if (leg.Length < 1 || rwy.Along(q) < -baseOut || V2.Dot(leg.Unit, rwy.Dir) < 0.3) break;
                    cut--;
                }
                if (cut < starPts.Count)
                {
                    starPts.RemoveRange(cut, starPts.Count - cut);
                    if (turnOffNote.Length == 0) turnOffNote = " (vectored off before it runs past the field)";
                }
            }
            if (star is not null && starPts.Count > 0) names.Add(star.Name + turnOffNote);
            else if (coneWay is not null && coneWay.Note.Contains("real-data path")) names.Add("vectors" + turnOffNote);
            // The STAR's restrictions, kept before the approach join trims the STAR (the joining fix keeps its restriction).
            altFixes.AddRange(starPts.Where(p => p.AltMinFt > 0 || p.AltMaxFt > 0 || p.SpeedKt is >= 100 and < 400));
            named.AddRange(starPts.Where(p => p.Fix.Length > 0));
            // Its real flow: where its way in crosses 40 nm (from where it is, through its STAR).
            {
                var way = new List<V2>();
                if (f.Pos.Length > 1) way.Add(f.Pos);   // not yet placed (a new arrival): its route alone
                if (entry is { } enw) { way.Add(enw); way.AddRange(via); }
                way.AddRange(starPts.Select(p => p.P));
                _flowSector = f.FlowSector = EntrySector(rwy, way) ?? f.FlowSector;
            }
            var (appName, appPts) = coneWay is { } cwy ? (cwy.AppName, cwy.App) : realVec is not null ? FinalFrom(rwy, starPts[^1].P) : ApproachPoints(rwy, starPts);
            if (usedModel) appName = appName.Replace("vectors as real traffic flies them (adsb.lol)", modelNote);
            // The published way onto the final, judged against real traffic (TrackShape): where the airport's real arrivals
            // don't fly it like that (1 Dec, KLAX: HLYWD1 into the RNAV 24R Y and the ILS 25L from the south-east, 3 to 13 nm
            // from anywhere real arrivals flew; IRNMN2 vectored to MERCE, a 180° swing onto the final), vectors in its real
            // flow's technique instead — when those judge better. The yardstick is the airport's own real tracks.
            if (coneWay is null && realVec is null && appPts.Count > 0 && starPts.Count > 0 && !appName.StartsWith("vectors to the ") && ShapeReference("arrival", rwy) is { } jref)
            {
                var nmJ = Geo2.MPerNm;
                List<V2> Whole(IEnumerable<V2> app) => starPts.Select(p => p.P).Concat(app).Append(rwy.Threshold).ToList();
                double Turn(List<V2> w) => TrackShape.Turning(TrackShape.Resample(TrackShape.Inside(w, rwy.Threshold, true)));
                var pub = Whole(appPts.Select(p => p.P));
                var pubF = jref.Judge(pub, rwy.Threshold);
                if (pubF.Count > 0)
                {
                    var vecJ = Vectors(starPts[^1].P, rwy, ShapeFor(rwy, sector: _flowSector));
                    if (vecJ.Count > 0)
                    {
                        var joinAlong = rwy.Along(vecJ[^1]);
                        var alt = vecJ.Select(v => new AirPoint(v, "")).ToList();
                        alt.AddRange(appPts.Where(q => rwy.Along(q.P) > joinAlong + 0.5 * nmJ && rwy.Along(q.P) < -MinFinalNm * nmJ && Math.Abs(rwy.Offset(q.P)) < 0.3 * nmJ));
                        var altW = Whole(alt.Select(p => p.P));
                        var altF = jref.Judge(altW, rwy.Threshold);
                        if (altF.Count < pubF.Count || (altF.Count == pubF.Count && Turn(altW) < Turn(pub) - 45))
                        {
                            appName = $"vectors to the final, not the {appName} (real arrivals here don't fly that: {pubF[0].Split(" — ")[0]})";
                            appPts = alt;
                        }
                    }
                }
            }
            // A way in with no approach of its own is named for what it is (6 Dec, KSLC: "JAZZZ1 →  (as 175 real arrivals…)").
            if (appName.Length == 0) appName = "vectors to final";
            if (coneWay is null && realVec is null && FlowFor(rwy, _flowSector) is { } flw && (appPts.Count == 0 || appName.StartsWith("vectors")))
                appName += $" (as {flw.Count} real arrivals from the {Compass(Geo2.Norm(rwy.Heading + 180 + flw.SectorDeg))} were: joined about {flw.JoinP50:0} nm out" +
                           (double.IsNaN(flw.BaseNm) ? "" : $", base {flw.BaseNm:0} nm, downwind {flw.DownwindNm:0.0} nm off") + ")";
            if (appName.Length > 0) names.Add(appName);
            if (entry is { } en1)
            {
                route.Add(en1);
                speeds.Add(0);
                foreach (var v in via) { route.Add(v); speeds.Add(0); }
            }
            else if (starPts.Count == 0)
            {
                var bearing = Rng.Next(360);
                if (appPts.Count > 0)
                {
                    // Come from the side the approach starts on.
                    bearing = (int)appPts[0].P.Bearing;
                }
                var s0 = V2.FromBearing(bearing, 45 * Geo2.MPerNm);
                starPts.Add(new AirPoint(s0, ""));
            }
            altFixes.AddRange(appPts.Where(p => p.AltMinFt > 0 || p.AltMaxFt > 0 || p.SpeedKt is >= 100 and < 400));
            named.AddRange(appPts.Where(p => p.Fix.Length > 0));
            starIdx0 = route.Count; starIdx1 = route.Count + Math.Min(starOnly, starPts.Count);
            route.AddRange(starPts.Select(p => p.P));
            speeds.AddRange(starPts.Select(p => p.SpeedKt));
            if (appPts.Count > 0) { route.AddRange(appPts.Select(p => p.P)); speeds.AddRange(appPts.Select(p => p.SpeedKt)); }
            else route.AddRange(Vectors(route[^1], rwy, ShapeFor(rwy, sector: _flowSector)));
            while (speeds.Count < route.Count) speeds.Add(0);
            // Real vectors are flown as real traffic flew them; a way in chosen against the cone is left as chosen (the
            // fixed "far-out join" reshaping overruled real traffic — 6 Dec, KSLC 34R).
            if (realVec is null && coneWay is null) ShapeFinal(route, speeds, rwy, ShapeFor(rwy, sector: _flowSector));
        }
        // No small sideways steps where pieces of the way in meet (user, 8 Dec, KAUS: AAL1207's downwind stepped half a
        // mile sideways and back where the real-data way in met LAIA's downwind — "crooked: turned 350°").
        {
            var keepPts = altFixes.Select(q => q.P).Concat(named.Select(q => q.P)).ToList();
            Despike(route, speeds, rwy, q => keepPts.Any(k => (k - q).Length < 1), ref starIdx0, ref starIdx1);
        }
        Mark(0);
        var thrIndex = route.Count;
        route.Add(rwy.Threshold);
        route.Add(rwy.FarEnd);
        // The route check: a real-track way in that fails it is dropped for the standard one (published arrival, then
        // a downwind, base and final), and that's logged.
        if (!_noRealWay) _realWayRefused = false;
        if (from is null && !_noRealWay && RouteProblem(route, thrIndex, rwy) is { } why)
        {
            _routesRefused++;
            if (usedModel && LearnedRoutes is { } lm && _routeModelTry + 1 < lm.K)
            {
                Log($"{f.Callsign}: route refused — {why}; the learned way's next choice instead");
                _routeModelTry++;
                try { BuildArrivalPath(f, from, entry); } finally { _routeModelTry = 0; }
                return;
            }
            // Taken over part-way in (9 Dec: 54 "crosses its own track" refusals when KSFO was set up with flights
            // already 26 nm out): the real-data path from where it is, before the old standard way.
            if (!f.ConeFollow && ConeFor(rwy) is not null && f.Pos.Length > 1)
            {
                f.ConeFollow = true;
                var was = f.Route;
                try { BuildArrivalPath(f, from, entry); } finally { f.ConeFollow = false; }
                if (f.Route.Contains("real-data path")) { Log($"{f.Callsign}: route refused — {why}; joins the real-data path from where it is instead"); return; }
            }
            Log($"{f.Callsign}: route refused — {why}; flies the standard way in instead");
            _noRealWay = true;
            try { BuildArrivalPath(f, from, entry); } finally { _noRealWay = false; }
            _realWayRefused = true;
            return;
        }
        Mark(1);
        // Remove points that would make the aircraft double back near the runway.
        f.Route = string.Join(" → ", names);
        var temp = AirPath(route, _ => 200, 5000);
        var thrS = temp.PointS[thrIndex];
        LimitIntercept(f, route, rwy);
        f.Path = AirPath(route, i =>
        {
            if (i >= thrIndex) return 1;
            // Sized for the speed it will really fly there (28 Nov: real STAR corners turned at 35–40° of bank at
            // 240–280 kt): 280 kt above 10,000 ft (the descent speed), 250 below, then the approach's steps — at the
            // height of its descent there (its true airspeed), with 10 % to spare.
            var d = (thrS - temp.PointS[i]) / Geo2.MPerNm;
            var ias = d > D10(rwy) + 4 ? 280 : d > 20 ? 250 : d > 12 ? 210 : d > 7 ? 180 : 160;
            return ias * 1.05;
        }, 6000, from: f, altAt: i => i >= thrIndex ? 0 : Math.Clamp(Profile(rwy, (thrS - temp.PointS[i]) / Geo2.MPerNm), rwy.ElevationFt + 1500,
            // Up to its cruise level, not 24,000 ft (user, 13 Dec, KSEA–KIAD: corners at FL350 were drawn for the true
            // airspeed at 24,000 — about 80 kt slower — and flown at 1.8°/s).
            Math.Max(24000, f.CruiseFt > 0 ? f.CruiseFt : f.AltFt)));
        f.ThrS = f.Path.PointS[thrIndex];
        f.StarNm = starIdx0 >= 0 && starIdx1 > starIdx0 ? (f.ThrS - f.Path.PointS[starIdx0]) / Geo2.MPerNm : 0;
        f.AppNm = starIdx1 >= 0 && starIdx1 < thrIndex ? (f.ThrS - f.Path.PointS[starIdx1]) / Geo2.MPerNm : f.ThrS / Geo2.MPerNm;
        if (f.StarNm < f.AppNm) f.StarNm = f.AppNm;
        Mark(2);
        CheckLoops(f, "arrival route");
        Mark(3);
        f.LandingChecked = false;
        f.StableChecked = false;
        // A STAR fix's speed limit stays when the approach joins there (the approach's own copy of the fix often has none).
        foreach (var c in altFixes.Where(c => c.SpeedKt is >= 100 and < 400))
        {
            var i = route.FindIndex(q => (q - c.P).Length < 1);
            if (i >= 0 && i < speeds.Count && speeds[i] < 100) speeds[i] = c.SpeedKt;
        }
        f.SpeedLimits.Clear();
        for (var i = 0; i < speeds.Count && i < f.Path.PointS.Length; i++)
            if (speeds[i] >= 100 && speeds[i] < 400) f.SpeedLimits.Add((f.Path.PointS[i], speeds[i]));
        // The STAR's and approach's altitude restrictions, at the fixes still on the route (vectors may have cut some).
        f.AltLimits.Clear();
        var onRoute = new List<(double, AirPoint)>();
        foreach (var c in altFixes)
        {
            var i = route.FindIndex(q => (q - c.P).Length < 1);
            if (i < 0 || i >= thrIndex) continue;
            if (c.AltMinFt > 0 || c.AltMaxFt > 0) f.AltLimits.Add((f.Path.PointS[i], c.AltMinFt, c.AltMaxFt));
            if (c.Fix.Length > 0 && !onRoute.Any(x => x.Item2.Fix == c.Fix)) onRoute.Add((f.Path.PointS[i], c));
        }
        RealDescentBand(f, rwy);
        SetChecks(f, onRoute);
        // Every named fix still on the route (for the predicted times at the fixes).
        f.Fixes.Clear(); f.FixEtas.Clear(); f.FixPred10.Clear();
        foreach (var c in named)
        {
            var i = route.FindIndex(q => (q - c.P).Length < 1);
            if (i >= 0 && i < thrIndex && !f.Fixes.Any(x => x.Fix == c.Fix)) f.Fixes.Add((f.Path.PointS[i], c.Fix));
        }
        f.Fixes.Sort((a, b) => a.S.CompareTo(b.S));
        Mark(4);
    }
    private readonly long[] _stg = new long[5];
    private static readonly string[] StageNames = { "path from the STAR/real tracks", "route check", "smoothing (speeds, turns, heights)", "loop check", "limits and descent" };

    /// <summary>
    /// The STAR (and its entry transition) that starts on the side of the airport the flight comes from: an arrival
    /// from San Juan comes in on a STAR from the southeast, not one from the north.
    /// </summary>
    private Procedure? PickStar(Flight f, RunwayEnd rwy, out List<ProcedureLeg> legs)
    {
        legs = new List<ProcedureLeg>();
        var choice = f.StarPick is { } sp && ServesStar(sp.p, rwy) ? sp : ChooseStar(new[] { rwy }, f.Other, f.P.Family != "turboprop");
        if (choice is null) return null;
        var (star, tr) = choice.Value;
        if (tr is not null) legs.AddRange(tr.Legs);
        legs.AddRange(star.Legs);
        var rt = StarTrans(star, rwy);
        if (rt is not null) legs.AddRange(rt.Legs);
        return star;
    }

    /// <summary>
    /// Real traffic's vectors off a STAR (adsb.lol tracks learned for the airport): of the real arrivals to this runway
    /// that flew this STAR (within 2 nm of it for at least 5 nm), where they were turned off it (more than 2 nm away from
    /// it and staying away), and the path the typical one flew from there until established on final (within 0.3 nm of
    /// the centreline). The typical one is the one turned off at the median distance from the airport. Null when fewer
    /// than three real arrivals flew the STAR, or they stayed on it to its end (then the STAR and the usual vectors apply).
    /// </summary>
    private (int cut, List<V2> pts)? RealVectors(RunwayEnd rwy, List<AirPoint> starPts)
    {
        if (Learned is not { Samples.Count: > 0 } prof0) return null;
        // Remembered per runway, STAR and departure runways in use (agreed 26 Dec, KBOS: take-overs took 200–400 ms, nearly
        // all of it building the way in — this went through every learned real track, point by point, for every aircraft):
        // worked out again only when one of those or the learned tracks change. Timed, first try and remembered, for the
        // take-over line.
        var deps = (DepRwys.Count > 0 ? DepRwys : DepRwy is null ? new List<RunwayEnd>() : new() { DepRwy }).Select(d => d.Ident).OrderBy(x => x);
        var key = $"{rwy.Ident}|{starPts.Count}|{(starPts.Count > 0 ? $"{starPts[0].P.X:0},{starPts[0].P.Y:0},{starPts[^1].P.X:0},{starPts[^1].P.Y:0},{starPts[starPts.Count / 2].P.X:0}" : "")}|{string.Join(",", deps)}";
        lock (_rvCache)
        {
            if (!ReferenceEquals(_rvFor, prof0)) { _rvCache.Clear(); _rvFor = prof0; }
            if (_rvCache.TryGetValue(key, out var hit))
            {
                Interlocked.Increment(ref _rvHits);
                _fanFound = hit.fan;
                _depIdsNow = deps.ToHashSet();
                return hit.res;
            }
        }
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        (int cut, List<V2> pts)? res = null;
        try { res = RealVectorsCore(rwy, starPts); }
        finally
        {
            Interlocked.Increment(ref _rvMisses); Interlocked.Add(ref _rvTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
            lock (_rvCache) if (ReferenceEquals(_rvFor, prof0)) _rvCache[key] = (res, res is null ? null : _fanFound);
        }
        return res;
    }
    private readonly Dictionary<string, ((int cut, List<V2> pts)? res, List<(double leaveNm, V2 leave, List<V2> rest)>? fan)> _rvCache = new();
    private object? _rvFor;
    private int _rvHits, _rvMisses;
    private long _rvTicks;

    private (int cut, List<V2> pts)? RealVectorsCore(RunwayEnd rwy, List<AirPoint> starPts)
    {
        if (Learned is not { Samples.Count: > 0 } prof) return null;
        var nm = Geo2.MPerNm;
        var star = starPts.Select(p => p.P).ToList();
        double ToStar(V2 p) { var d = double.MaxValue; for (var i = 0; i + 1 < star.Count; i++) d = Math.Min(d, DistToSegment(p, star[i], star[i + 1])); return d; }
        // How far along the STAR (m from its first point) the nearest point to p is.
        double Progress(V2 p)
        {
            double best = double.MaxValue, at = 0, run = 0;
            for (var i = 0; i + 1 < star.Count; i++)
            {
                var seg = star[i + 1] - star[i]; var len = seg.Length;
                var t = len < 1 ? 0 : Math.Clamp(V2.Dot(p - star[i], seg) / (len * len), 0, 1);
                var d = (star[i] + seg * t - p).Length;
                if (d < best) { best = d; at = run + t * len; }
                run += len;
            }
            return at;
        }
        var found = new List<(double leaveNm, V2 leave, List<V2> rest, List<double> alts, HashSet<string>? deps)>();
        _depIdsNow = (DepRwys.Count > 0 ? DepRwys : DepRwy is null ? new List<RunwayEnd>() : new() { DepRwy }).Select(d => d.Ident).ToHashSet();
        foreach (var smp in prof.Samples)
        {
            if (smp.Kind != "arrival" || smp.Runway != rwy.Ident || smp.Points.Count < 6) continue;
            var pq = smp.Points.Where(q => q.Length >= 2).ToList();
            var pts = pq.Select(q => Apt.Map.ToXY(q[0], q[1])).ToList();
            // Flew the STAR: within 2 nm of it for 5 nm or more.
            int i = 0; double onFor = 0; int lastOn = -1;
            for (; i < pts.Count; i++)
            {
                if (ToStar(pts[i]) < 2 * nm) { if (lastOn >= 0) onFor += (pts[i] - pts[lastOn]).Length; lastOn = i; }
                else if (lastOn >= 0 && onFor >= 5 * nm)
                {
                    // Left it: and stays more than 2 nm away from here on (not a wiggle).
                    var stays = true;
                    for (var j = i; j < Math.Min(pts.Count, i + 4); j++) if (ToStar(pts[j]) < 2 * nm) { stays = false; break; }
                    if (stays) break;
                }
            }
            if (lastOn < 0 || onFor < 5 * nm || i >= pts.Count) continue;
            // Came in on this STAR, not across it (user, 19 Nov, DAL2646 on WYNDE3: "no ADS-B track even comes close"):
            // traffic from another arrival running beside a piece of the STAR for 5 nm — a downwind passing over its
            // last leg — counted as having flown it, and its downwind became a "WYNDE3" track. The track must be on the
            // STAR within its first 20 nm (it starts 45 nm out, on its way in) and move along it in the STAR's direction.
            int first = -1; double flown = 0;
            for (var k = 0; k < pts.Count; k++)
            {
                if (k > 0) flown += (pts[k] - pts[k - 1]).Length;
                if (flown > 20 * nm) break;
                if (ToStar(pts[k]) < 2 * nm) { first = k; break; }
            }
            if (first < 0 || Progress(pts[lastOn]) - Progress(pts[first]) < 4 * nm) continue;
            // From the turn off the STAR until established on final.
            var rest = new List<V2>();
            var alts = new List<double>();
            for (var j = lastOn; j < pts.Count; j++)
            {
                rest.Add(pts[j]);
                alts.Add(pq[j].Length >= 3 ? pq[j][2] : double.NaN);
                if (Math.Abs(rwy.Offset(pts[j])) < 0.3 * nm && rwy.Along(pts[j]) < -2 * nm && rwy.Along(pts[j]) > -20 * nm) break;
            }
            if (rest.Count < 2 || Math.Abs(rwy.Offset(rest[^1])) >= 0.3 * nm) continue;
            found.Add((pts[lastOn].Length / nm, pts[lastOn], rest, alts, DepsAround(prof, smp.T)));
            _fanBusy[rest] = Busy(prof, smp.T);
        }
        // Only the ordinary ways in (user, 19 Nov: WYNDE3 arrivals put on downwinds "no ADS-B track even comes close to
        // doing"; the fan ran from 41 to 113 nm): no track that loops (a hold, a 360, a go-around: turning through more
        // than 300° in all), and none much shorter or longer than the usual one.
        static double Len(List<V2> p) { double l = 0; for (var k = 1; k < p.Count; k++) l += (p[k] - p[k - 1]).Length; return l; }
        static double Turned(List<V2> p)
        {
            double t = 0; double? prev = null;
            for (var k = 1; k < p.Count; k++)
            {
                var seg = p[k] - p[k - 1];
                if (seg.Length < 300) continue;
                var b = seg.Bearing;
                if (prev is { } pb) t += Math.Abs(Geo2.Diff(b, pb));
                prev = b;
            }
            return t;
        }
        found = found.Where(x => Turned(x.rest) <= 300).ToList();
        if (found.Count < 3) return null;
        // Never through the departures (user, 24 Nov, KMSP: DAL2654 for 12R on a real track northwest at 10,000–5,000 ft
        // through the fan of runway 17's departures — "absolutely not, it's in the departure corridor"; on the replay 0–2
        // of 1,000 real 12R arrivals passed within a mile and 2,500 ft of it, and up to 41 of 500 real runway-17
        // departures). Each track's whole low part is compared with the real flow: where real departures from the
        // runways in use now are many and real arrivals to this runway few, for 2 nm or more, it isn't used.
        if (CorridorGrids(prof, rwy) is { } grids)
        {
            var kept = found.Where(x => !InDepartureCorridor(x.rest, x.alts, grids)).ToList();
            if (kept.Count >= 3) found = kept;
        }
        // Flown in the same runway configuration where enough were (the departure runways in use then, from the learned
        // take-offs around its landing): a night-time shortcut flown when today's departure runway was quiet isn't one
        // to copy with it busy.
        if (_depIdsNow.Count > 0)
        {
            var same = found.Where(x => x.deps is { } dset && _depIdsNow.All(dset.Contains)).ToList();
            if (same.Count >= 3) found = same;
        }
        var lens = found.Select(x => Len(x.rest)).OrderBy(x => x).ToList();
        var med = lens[lens.Count / 2];
        // Much longer than usual is a hold or a loop; short is kept down to a third of the usual — at a busy airport most
        // real tracks are rush-hour ones, and the quiet-time shortcuts are what an empty sky should get (the repeat check
        // below takes out one-offs).
        found = found.Where(x => Len(x.rest) is var lx && lx >= med * 0.35 && lx <= med * 1.35).ToList();
        // Patterns real controllers used again and again, not one aircraft's one-off (user, 21 Nov: "not just any route
        // it sees willy nilly"): with six or more, each needs another that left the STAR within 3 nm of it and was
        // within 10% of its length.
        if (found.Count >= 6)
        {
            var all = found;
            found = found.Where(x => all.Any(o => !ReferenceEquals(o.rest, x.rest) && (o.leave - x.leave).Length < 3 * nm
                && Math.Abs(Len(o.rest) - Len(x.rest)) < 0.1 * Len(x.rest))).ToList();
        }
        if (found.Count < 3) return null;
        _fanFound = found.OrderBy(x => x.leaveNm).Select(x => (x.leaveNm, x.leave, x.rest)).ToList();
        var typical = _fanFound[_fanFound.Count / 2];
        return Fanned(typical, star);
    }
    private List<(double leaveNm, V2 leave, List<V2> rest)>? _fanFound;
    private HashSet<string> _depIdsNow = new();

    /// <summary>The departure runways real traffic used within 20 minutes of a time (learned take-offs), or null.</summary>
    private HashSet<string>? DepsAround(AirportProfile prof, double t)
    {
        if (t <= 0) return null;
        if (!ReferenceEquals(_depTFor, prof))
        {
            _depTFor = prof;
            _depT = prof.Samples.Where(x => x.Kind == "departure" && x.T > 0).Select(x => (x.T, x.Runway)).OrderBy(x => x.T).ToArray();
        }
        if (_depT.Length == 0) return null;
        int lo = 0, hi = _depT.Length; while (lo < hi) { var m = (lo + hi) / 2; if (_depT[m].T < t - 1200) lo = m + 1; else hi = m; }
        var res = new HashSet<string>();
        for (var i = lo; i < _depT.Length && _depT[i].T <= t + 1200; i++) res.Add(_depT[i].Runway);
        return res.Count == 0 ? null : res;
    }
    private object? _depTFor; private (double T, string Runway)[] _depT = Array.Empty<(double, string)>();

    /// <summary>
    /// Where real traffic flies, on a grid of 1-nm squares and 2,500-ft layers: the real departures from the runways in
    /// use now, and the real arrivals to this runway (each counted once a square). Cached per runway configuration.
    /// </summary>
    private (Dictionary<(int, int, int), int> dep, Dictionary<(int, int, int), int> arr)? CorridorGrids(AirportProfile prof, RunwayEnd rwy)
    {
        if (_depIdsNow.Count == 0) return null;
        var key = $"{rwy.Ident}|{string.Join(",", _depIdsNow.OrderBy(x => x))}";
        if (ReferenceEquals(_gridFor, prof) && _grids.TryGetValue(key, out var g)) return g;
        if (!ReferenceEquals(_gridFor, prof)) { _gridFor = prof; _grids.Clear(); }
        var dep = new Dictionary<(int, int, int), int>(); var arr = new Dictionary<(int, int, int), int>();
        var seen = new HashSet<(int, int, int)>();
        foreach (var smp in prof.Samples)
        {
            var d = smp.Kind == "departure" && _depIdsNow.Contains(smp.Runway);
            var a = smp.Kind == "arrival" && smp.Runway == rwy.Ident;
            if (!d && !a) continue;
            seen.Clear();
            foreach (var q in smp.Points)
            {
                if (q.Length < 3 || q[2] > 15000) continue;
                var c = Cell(Apt.Map.ToXY(q[0], q[1]), q[2]);
                if (seen.Add(c)) { var m = d ? dep : arr; m[c] = m.GetValueOrDefault(c) + 1; }
            }
        }
        var res = (dep, arr);
        _grids[key] = res;
        return res;
    }
    private object? _gridFor;
    private readonly Dictionary<string, (Dictionary<(int, int, int), int> dep, Dictionary<(int, int, int), int> arr)> _grids = new();
    private static (int, int, int) Cell(V2 p, double altFt) => ((int)Math.Floor(p.X / Geo2.MPerNm), (int)Math.Floor(p.Y / Geo2.MPerNm), (int)Math.Floor(altFt / 2500));

    /// <summary>
    /// A real track's low part (below 12,000 ft, beyond 4 nm from the field) runs through where the active departures
    /// fly and the arrivals to its runway don't — 10 or more real departures around a point (a mile and a layer either
    /// way) and fewer than a fifth as many arrivals — for 2 nm or more of it.
    /// </summary>
    private static bool InDepartureCorridor(List<V2> rest, List<double> alts, (Dictionary<(int, int, int), int> dep, Dictionary<(int, int, int), int> arr) g)
    {
        int Around(Dictionary<(int, int, int), int> m, (int x, int y, int z) c)
        {
            var n = 0;
            for (var dx = -1; dx <= 1; dx++) for (var dy = -1; dy <= 1; dy++) for (var dz = -1; dz <= 1; dz++)
                n += m.GetValueOrDefault((c.x + dx, c.y + dy, c.z + dz));
            return n;
        }
        double bad = 0;
        for (var i = 1; i < rest.Count && i < alts.Count; i++)
        {
            var alt = alts[i];
            if (double.IsNaN(alt) || alt > 12000 || rest[i].Length < 4 * Geo2.MPerNm) continue;
            var c = Cell(rest[i], alt);
            var dn = Around(g.dep, c); var an = Around(g.arr, c);
            if (dn >= 10 && an * 5 < dn) { bad += (rest[i] - rest[i - 1]).Length; if (bad >= 2 * Geo2.MPerNm) return true; }
        }
        return false;
    }
    private readonly Dictionary<List<V2>, int> _fanBusy = new(ReferenceEqualityComparer.Instance);
    private object? _busyFor; private double[] _busyT = Array.Empty<double>();

    /// <summary>How busy it was when a real arrival landed: the real arrivals (any runway) within 15 minutes of it.</summary>
    private int Busy(AirportProfile prof, double t)
    {
        if (!ReferenceEquals(_busyFor, prof))
        {
            _busyFor = prof;
            _busyT = prof.Samples.Where(x => x.Kind == "arrival" && x.T > 0).Select(x => x.T).OrderBy(x => x).ToArray();
        }
        if (t <= 0 || _busyT.Length == 0) return 0;
        int Lower(double v) { int lo = 0, hi = _busyT.Length; while (lo < hi) { var m = (lo + hi) / 2; if (_busyT[m] < v) lo = m + 1; else hi = m; } return lo; }
        return Math.Max(0, Lower(t + 900.001) - Lower(t - 900) - 1);
    }

    /// <summary>The fan track to start an arrival on when nothing yet asks for delay: the shortest of those flown when
    /// real traffic was quiet (the lower half by how busy it was) — the way in controllers give when the sky is empty
    /// (user, 21 Nov, AMZ3838 at 3 am on the typical daytime downwind). Longer tracks come from the sequence's need.</summary>
    private int _fanQuiet;

    /// <summary>
    /// A point on a real track, with no higher than real traffic to this runway flies there as its ceiling (user, 19 Nov:
    /// Midway arrivals taken over above where real traffic is — off the STAR on real vectors, the STAR's own "6,000 at
    /// STKNY" no longer applied): the median altitude of the real arrivals to the runway within about a mile of it, plus
    /// 500 ft, when five or more passed there. Unnamed, so it isn't counted as a published restriction.
    /// </summary>
    private AirPoint RealPoint(RunwayEnd rwy, V2 q)
    {
        var ceil = RealAltAt(rwy, q);
        return new AirPoint(q, "", 0, double.IsNaN(ceil) ? 0 : Math.Ceiling((ceil + 500) / 100) * 100);
    }
    private AirportProfile? _altGridFor;
    private readonly Dictionary<string, Dictionary<(int, int), List<(double alt, double brg)>>> _altGrid = new();
    /// <summary>
    /// The median altitude of real arrivals to this runway within about a mile of <paramref name="q"/> (five or more) —
    /// only those going the same way (within 60°) when <paramref name="dir"/> is given: a path that crosses the final
    /// on its downwind isn't flying the final there.
    /// </summary>
    private double RealAltAt(RunwayEnd rwy, V2 q, double dir = double.NaN, string kind = "arrival", double pct = 0.5, int min = 5)
    {
        if (Learned is not { Samples.Count: > 0 } prof) return double.NaN;
        var nm = Geo2.MPerNm;
        Dictionary<(int, int), List<(double alt, double brg)>>? grid;
        lock (_altGrid)
        {
            if (!ReferenceEquals(_altGridFor, prof)) { _altGrid.Clear(); _altGridFor = prof; }
            _altGrid.TryGetValue(kind + "|" + rwy.Ident, out grid);
        }
        if (grid is null)
        {
            grid = new();
            foreach (var smp in prof.Samples)
            {
                if (smp.Kind != kind || smp.Runway != rwy.Ident) continue;
                var seen = new HashSet<(int, int)>();
                V2? prevXy = null;
                foreach (var pt in smp.Points)
                {
                    if (pt.Length < 3 || pt[2] <= 0) continue;
                    var xy = Apt.Map.ToXY(pt[0], pt[1]);
                    var brg = prevXy is { } pv && (xy - pv).Length > 50 ? (xy - pv).Bearing : double.NaN;
                    prevXy = xy;
                    var key = ((int)Math.Floor(xy.X / nm), (int)Math.Floor(xy.Y / nm));
                    if (!seen.Add(key)) continue;   // each real aircraft once per cell
                    if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<(double, double)>();
                    l.Add((pt[2], brg));
                }
            }
            lock (_altGrid) _altGrid[kind + "|" + rwy.Ident] = grid;
        }
        var c = ((int)Math.Floor(q.X / nm), (int)Math.Floor(q.Y / nm));
        var alts = new List<double>();
        for (var dx = -1; dx <= 1; dx++) for (var dy = -1; dy <= 1; dy++)
            if (grid.TryGetValue((c.Item1 + dx, c.Item2 + dy), out var l))
                alts.AddRange(l.Where(x => double.IsNaN(dir) || double.IsNaN(x.brg) || Math.Abs(Geo2.Diff(x.brg, dir)) <= 60).Select(x => x.alt));
        if (alts.Count < min) return double.NaN;
        alts.Sort();
        return alts[Math.Min(alts.Count - 1, (int)(alts.Count * pct))];
    }

    /// <summary>
    /// The typical real way to this runway's final from a point (the end of a STAR no real track was matched to): real
    /// arrivals to the runway that passed within 5 nm of it, from there until established on final — the one of
    /// middling length among them (three or more needed; no loops). Points about 1 nm apart. Null when there aren't
    /// enough.
    /// </summary>
    private List<V2>? DirectionTrack(RunwayEnd rwy, V2 from, double dir = double.NaN)
    {
        if (!CopyRealTracks) return null;
        if (Learned is not { Samples.Count: > 0 } prof) return null;
        var nm = Geo2.MPerNm;
        // Each runway's real arrivals in this airport's frame, worked out once per learned profile.
        if (!ReferenceEquals(_dirXyFor, prof)) { _dirXyFor = prof; _dirXy.Clear(); }
        if (!_dirXy.TryGetValue(rwy.Ident, out var tracks))
            _dirXy[rwy.Ident] = tracks = prof.Samples.Where(smp => smp.Kind == "arrival" && smp.Runway == rwy.Ident && smp.Points.Count >= 6)
                .Select(smp => smp.Points.Where(q => q.Length >= 2).Select(q => Apt.Map.ToXY(q[0], q[1])).ToList()).ToList();
        var cands = new List<(double len, List<V2> rest)>();
        foreach (var pts in tracks)
        {
            int bi = -1; var bd = 5 * nm;
            for (var i = 0; i < pts.Count; i++) { var d = (pts[i] - from).Length; if (d < bd) { bd = d; bi = i; } }
            if (bi < 0) continue;
            // Going the STAR's way there, not across it.
            if (!double.IsNaN(dir) && bi + 1 < pts.Count && Math.Abs(Geo2.Diff((pts[bi + 1] - pts[bi]).Bearing, dir)) > 60) continue;
            var rest = new List<V2>();
            for (var j = bi + 1; j < pts.Count; j++)
            {
                if (rest.Count == 0 || (pts[j] - rest[^1]).Length >= 1 * nm) rest.Add(pts[j]);
                if (Math.Abs(rwy.Offset(pts[j])) < 0.3 * nm && rwy.Along(pts[j]) < -2 * nm && rwy.Along(pts[j]) > -20 * nm) { if (rest[^1] != pts[j]) rest.Add(pts[j]); break; }
            }
            if (rest.Count < 2 || Math.Abs(rwy.Offset(rest[^1])) >= 0.3 * nm) continue;
            double len = (rest[0] - from).Length, turned = 0; double? pb = null;
            for (var k = 1; k < rest.Count; k++)
            {
                var seg = rest[k] - rest[k - 1]; len += seg.Length;
                if (seg.Length < 300) continue;
                if (pb is { } b0) turned += Math.Abs(Geo2.Diff(b0, seg.Bearing));
                pb = seg.Bearing;
            }
            if (turned > 300) continue;
            cands.Add((len, rest));
        }
        if (cands.Count < 3) return null;
        return Simplify(cands.OrderBy(c => c.len).ElementAt(cands.Count / 2).rest, 0.25 * nm);
    }

    private object? _dirXyFor;
    private readonly Dictionary<string, List<List<V2>>> _dirXy = new();

    /// <summary>One real track off the STAR as a path piece: where on the STAR it turned off, and its points 1 nm apart.</summary>
    private (int cut, List<V2> pts) Fanned((double leaveNm, V2 leave, List<V2> rest) tr, List<V2> star)
    {
        var nm = Geo2.MPerNm;
        int cut = 0; double best = double.MaxValue;
        for (var k = 0; k + 1 < star.Count; k++) { var d = DistToSegment(tr.leave, star[k], star[k + 1]); if (d < best) { best = d; cut = k; } }
        // Thin the real track to points at least 1 nm apart (the radar positions are dense and a little noisy).
        var thin = new List<V2>();
        foreach (var q in tr.rest) if (thin.Count == 0 || (q - thin[^1]).Length >= 1 * nm) thin.Add(q);
        if ((tr.rest[^1] - thin[^1]).Length > 1) thin.Add(tr.rest[^1]);
        // Clean legs (user, 21 Nov, AMZ3838's winding base-to-final): one real aircraft's small heading changes and the
        // radar noise taken out — the shape stays (downwind, base, intercept), turns are flown at the aircraft's radius.
        return (cut, Simplify(thin, 0.25 * nm));
    }

    /// <summary>
    /// The real tracks off this STAR, as path pieces, each with its length from the STAR's first point to established
    /// on final (nm) — the fan real controllers spread arrivals across (user, 18 Nov: "not following the real world
    /// tracks close enough on the STAR, downwind or approach"). Up to 15, from the shortest to the longest way round.
    /// </summary>
    private List<(int cut, List<V2> pts, double lenNm)>? RealFan(RunwayEnd rwy, List<AirPoint> starPts)
    {
        if (!CopyRealTracks) return null;
        if (RealVectors(rwy, starPts) is null || _fanFound is not { Count: >= 3 } found) return null;
        var star = starPts.Select(p => p.P).ToList();
        var nm = Geo2.MPerNm;
        var res = new List<(int cut, List<V2> pts, double lenNm, int busy)>();
        var n = Math.Min(15, found.Count);
        for (var i = 0; i < n; i++)
        {
            var tr = found[(int)Math.Round(i * (found.Count - 1) / (double)Math.Max(1, n - 1))];
            var (cut, pts) = Fanned(tr, star);
            // Real tracks that loop or were vectored round (crossing themselves, leaving the final) aren't ways in to
            // copy: the route check applies to them before they're offered.
            {
                var whole = star.Take(Math.Min(cut + 1, star.Count)).Concat(pts).ToList();
                var ti = whole.Count; whole.Add(rwy.Threshold);
                if (RouteProblem(whole, ti, rwy) is not null) continue;
            }
            double len = 0;
            for (var k = 0; k < cut && k + 1 < star.Count; k++) len += (star[k + 1] - star[k]).Length;
            var prev = star[Math.Min(cut, star.Count - 1)];
            foreach (var q in pts) { len += (q - prev).Length; prev = q; }
            len += -rwy.Along(prev);
            res.Add((cut, pts, len / nm, _fanBusy.TryGetValue(tr.rest, out var bz) ? bz : 0));
        }
        if (res.Count < 3) return null;
        res = res.OrderBy(x => x.lenNm).ToList();
        var medB = res.Select(x => x.busy).OrderBy(x => x).ElementAt(res.Count / 2);
        _fanQuiet = Math.Max(0, res.FindIndex(x => x.busy <= medB));
        return res.Select(x => (x.cut, x.pts, x.lenNm)).ToList();
    }

    /// <summary>The final approach from where a real-vectors path is established on it: the runway's approach points
    /// closer in than that (with their restrictions), or straight down the centreline.</summary>
    private (string name, List<AirPoint> pts) FinalFrom(RunwayEnd rwy, V2 established)
    {
        var app = ApproachFor(rwy) ?? Apt.Data.Approaches.Where(a => a.Runway == rwy.Ident && a.FinalLegs.Count > 0).OrderBy(a => ApproachPref(a.Type)).FirstOrDefault();
        var at = rwy.Along(established);
        if (app is null) return ("vectors as real traffic flies them (adsb.lol)", new List<AirPoint>());
        var pts = Apt.LegsToPoints(app.FinalLegs, established, 3000, out _);
        TrimAtRunway(pts, rwy);
        var keep = pts.Where(p => rwy.Along(p.P) > at + 0.3 * Geo2.MPerNm && Math.Abs(rwy.Offset(p.P)) < 0.5 * Geo2.MPerNm).ToList();
        var typeLabel = app.Type switch { 4 => "ILS", 10 => "RNAV", 1 => "GPS", 5 => "LOC", 2 => "VOR", 7 => "LDA", _ => "approach" };
        return ($"vectors as real traffic flies them (adsb.lol) to the {typeLabel} {rwy.Ident}{(app.Suffix.Length > 0 ? " " + app.Suffix : "")}", keep);
    }

    /// <summary>The approach to the runway, joined to the STAR where they share a fix. Empty if it doesn't line up.</summary>
    private (string name, List<AirPoint> pts) ApproachPoints(RunwayEnd rwy, List<AirPoint> starPts)
    {
        // One approach at a time for the runway (the ATIS's, or a fixed choice): never a mix of, say, LGA's RNAV X and Y 31.
        var chosen = ApproachFor(rwy);
        var apps = chosen is not null ? new List<Approach> { chosen }
            : Apt.Data.Approaches.Where(a => a.Runway == rwy.Ident && a.FinalLegs.Count > 0).OrderBy(a => ApproachPref(a.Type)).ToList();
        foreach (var app in apps)
        {
            var legs = new List<ProcedureLeg>();
            Transition? join = null;
            var joinIndex = -1;
            foreach (var t in app.Transitions)
            {
                var first = t.Legs.FirstOrDefault(l => l.Fix.Length > 0)?.Fix;
                if (first is null) continue;
                var k = starPts.FindIndex(p => p.Fix == first);
                if (k >= 0) { join = t; joinIndex = k; break; }
            }
            var keep = join is not null ? joinIndex : starPts.Count;
            var typeLabel = app.Type switch { 4 => "ILS", 10 => "RNAV", 1 => "GPS", 5 => "LOC", 2 => "VOR", 7 => "LDA", _ => "approach" };
            // The STAR doesn't lead into this approach: real controllers vector the arrival from the end of the
            // STAR onto final (downwind, base, intercept) rather than sending it straight across to the approach's
            // first fix, which could mean flying over the airport.
            // A localizer approach (ILS, LOC, LDA) the STAR doesn't lead into: vectors to intercept the localizer, the
            // way it's flown far more often than to a fix (user, 28 Nov: "specially with ILS, its more common for
            // aircraft to join the ils and intercept the LOC course than at a fix unless a star goes right into the
            // approach") — from the end of the STAR a downwind, base and an intercept heading of 30° or less onto the
            // course, joined where the airport's real traffic joins it (or 10 nm out), then the approach's own fixes
            // inside that (the final approach fix and its altitude). Not flown to the approach's first fix: at Calgary
            // that was its final approach fix, turned onto at 48° 6 nm out.
            if (join is null && starPts.Count > 0 && app.Type is 4 or 5 or 7)
            {
                var lbl = $"{typeLabel} {rwy.Ident}{(app.Suffix.Length > 0 ? " " + app.Suffix : "")}";
                var sh = ShapeFor(rwy, sector: _flowSector);
                var vec = Vectors(starPts[^1].P, rwy, sh);
                if (vec.Count > 0)
                {
                    var joinAlong = rwy.Along(vec[^1]);
                    var fin = Apt.LegsToPoints(app.FinalLegs, vec[^1], 3000, out _);
                    TrimAtRunway(fin, rwy);
                    var inside = fin.Where(q => rwy.Along(q.P) > joinAlong + 0.5 * Geo2.MPerNm && rwy.Along(q.P) < -MinFinalNm * Geo2.MPerNm
                                                && Math.Abs(rwy.Offset(q.P)) < 0.3 * Geo2.MPerNm).ToList();
                    var vr = vec.Select(v => new AirPoint(v, "")).ToList();
                    vr.AddRange(inside);
                    return ($"vectors to the {lbl}", vr);
                }
            }
            if (join is null && starPts.Count > 0)
            {
                var firstFix = app.FinalLegs.FirstOrDefault(l => l.Lat != 0 || l.Lon != 0);
                var gap = firstFix is null ? double.MaxValue : (Apt.ToXY(firstFix.Lat, firstFix.Lon) - starPts[^1].P).Length;
                if (gap > 5 * Geo2.MPerNm)
                {
                    // Vector the arrival to the approach's own first fix, lined up with its inbound course, then fly
                    // the real approach — not a generic straight-in final on the extended centreline, which can run
                    // through a neighbour's airspace (LGA's RNAV Y 31 curves in from GEMKE in the east, clear of JFK;
                    // a straight 10-nm final to 31 points right at JFK).
                    // First choice: the approach's published transition that starts closest to where the STAR ends
                    // (within about 12 nm), flown exactly as published — e.g. LGA's RNAV Y 31 from the southwest STARs
                    // (ending at PROUD) via FEDEM, crossing the field at 4,000 ft and round to the east.
                    var label0 = $"{typeLabel} {rwy.Ident}{(app.Suffix.Length > 0 ? " " + app.Suffix : "")}";
                    var e0 = starPts[^1].P;
                    Transition? bestT = null; var bestD = double.MaxValue;
                    foreach (var tr in app.Transitions)
                    {
                        var first = tr.Legs.FirstOrDefault(l => l.Lat != 0 || l.Lon != 0);
                        if (first is null) continue;
                        var dd = (Apt.ToXY(first.Lat, first.Lon) - e0).Length;
                        if (dd < bestD) { bestD = dd; bestT = tr; }
                    }
                    if (bestT is not null && bestD <= 12 * Geo2.MPerNm)
                    {
                        var tl = new List<ProcedureLeg>(bestT.Legs);
                        tl.AddRange(app.FinalLegs);
                        var tp = Apt.LegsToPoints(tl, e0, 4000, out _);
                        TrimAtRunway(tp, rwy);
                        if (tp.Count >= 2)
                        {
                            var lt = tp[^1].P;
                            var at = rwy.Along(lt);
                            if (at <= -MinFinalNm * Geo2.MPerNm && Math.Abs(rwy.Offset(lt)) <= Math.Abs(at) * Math.Tan(25 * Math.PI / 180))
                                return ($"{label0} via {bestT.Name}", tp);
                        }
                    }
                    // Otherwise: vectors to the approach's first fix.
                    var app1 = Apt.LegsToPoints(app.FinalLegs, starPts[^1].P, 3000, out _);
                    TrimAtRunway(app1, rwy);
                    var label = $"{typeLabel} {rwy.Ident}{(app.Suffix.Length > 0 ? " " + app.Suffix : "")}";
                    if (app1.Count >= 2)
                    {
                        var last1 = app1[^1].P;
                        var along1 = rwy.Along(last1);
                        if (along1 <= -MinFinalNm * Geo2.MPerNm && Math.Abs(rwy.Offset(last1)) <= Math.Abs(along1) * Math.Tan(25 * Math.PI / 180))
                        {
                            var fix = app1[0];
                            var inbound = (app1[1].P - fix.P).Unit;
                            // Joined at least 8 nm out (3 nm before the fix, further when the fix is close in), so the
                            // final is intercepted at a controller's angle (30° at most, 7110.65 5-9-2) — never turned
                            // onto from the side 6 nm out (28 Nov: DAL500–DAL510 joined the ILS 27 at 68–83°).
                            var fixOut = -rwy.Along(fix.P) / Geo2.MPerNm;
                            var lead = fix.P - inbound * (Math.Max(3, 8 - fixOut) * Geo2.MPerNm);
                            var route1 = new List<AirPoint>();
                            // Keep clear of the airport on the way there: go round its side, not over it.
                            var e = starPts[^1].P;
                            if (DistToSegment(new V2(0, 0), e, lead) < 4 * Geo2.MPerNm)
                            {
                                var mid = (e + lead) * 0.5;
                                var away = mid.Length > Geo2.MPerNm ? mid.Unit : (lead - e).Unit.Perp;
                                route1.Add(new AirPoint(away * (6 * Geo2.MPerNm), ""));
                            }
                            route1.Add(new AirPoint(lead, ""));
                            route1.AddRange(app1);
                            return ($"vectors to {(fix.Fix.Length > 0 ? fix.Fix : "the approach")} for the {label}", route1);
                        }
                    }
                    return ($"vectors to the {label}", new List<AirPoint>());
                }
            }
            if (join is not null) legs.AddRange(join.Legs);
            legs.AddRange(app.FinalLegs);
            var start = keep > 0 ? starPts[keep - 1].P : rwy.Threshold - rwy.Dir * (15 * Geo2.MPerNm);
            var pts = Apt.LegsToPoints(legs, start, 4000, out _);
            // Keep only the part before the runway, and stop at the runway fix.
            TrimAtRunway(pts, rwy);
            if (pts.Count == 0) continue;
            // The last point must be on the extended centreline (within 25°, at least 2 nm out).
            var lastP = pts[^1].P;
            var along = rwy.Along(lastP);
            if (along > -MinFinalNm * Geo2.MPerNm || Math.Abs(rwy.Offset(lastP)) > Math.Abs(along) * Math.Tan(25 * Math.PI / 180)) continue;
            if (keep < starPts.Count) starPts.RemoveRange(keep, starPts.Count - keep);
            var typeName = app.Type switch { 4 => "ILS", 10 => "RNAV", 1 => "GPS", 5 => "LOC", 2 => "VOR", 7 => "LDA", _ => "approach" };
            return ($"{typeName} {rwy.Ident}{(app.Suffix.Length > 0 ? " " + app.Suffix : "")}", pts);
        }
        return ("", new List<AirPoint>());
    }

    private static int ApproachPref(int t) => t switch { 4 => 0, 10 => 1, 1 => 2, 5 => 3, _ => 4 };

    public static string ApproachLabel(Approach a) =>
        $"{(a.Type switch { 4 => "ILS", 10 => "RNAV", 1 => "GPS", 5 => "LOC", 2 => "VOR", 7 => "LDA", _ => "approach" })}{(a.Suffix.Length > 0 ? " " + a.Suffix : "")} {a.Runway}";

    private static bool KindMatches(int type, string kind) => kind switch
    {
        "ILS" => type == 4, "LOC" => type == 5, "VOR" => type == 2, "LDA" => type == 7,
        "RNAV" or "RNP" or "GPS" => type is 10 or 1, _ => false,
    };

    /// <summary>Whether the approach's final ends lined up with the runway, so it can actually be flown to a landing.</summary>
    private bool Flyable(Approach a, RunwayEnd rwy)
    {
        var pts = Apt.LegsToPoints(a.FinalLegs, rwy.Threshold - rwy.Dir * (15 * Geo2.MPerNm), 4000, out _);
        TrimAtRunway(pts, rwy);
        if (pts.Count == 0) return false;
        var last = pts[^1].P;
        var along = rwy.Along(last);
        return along <= -MinFinalNm * Geo2.MPerNm && Math.Abs(rwy.Offset(last)) <= Math.Abs(along) * Math.Tan(25 * Math.PI / 180);
    }

    /// <summary>
    /// The approach in use on the landing runway: the one the real ATIS names; otherwise a fixed choice (an ILS
    /// first, else the RNAV with the most published transitions, so the most arrivals join it the published way).
    /// It changes only when the runway or the ATIS changes. Picking it from the neighbours' flows comes with M4.
    /// </summary>
    private Approach? ApproachFor(RunwayEnd rwy)
    {
        var key = string.Join(";", AtisApproaches.Select(x => $"{x.kind}|{x.suffix}|{x.runway}")) + "#" + string.Join(";", NeighbourFinals.Select(n => n.who));
        if (_apps.TryGetValue(rwy, out var had) && had.key == key) return had.app;
        var apps = Apt.Data.Approaches.Where(a => a.Runway == rwy.Ident && a.FinalLegs.Count > 0 && Flyable(a, rwy)).ToList();
        Approach? pick = null;
        var why = "";
        foreach (var (kind, suffix, runway) in AtisApproaches)
        {
            if (runway != rwy.Ident) continue;
            pick = apps.FirstOrDefault(a => KindMatches(a.Type, kind) && (suffix.Length == 0 || a.Suffix == suffix))
                ?? (suffix.Length == 0 ? null : apps.FirstOrDefault(a => KindMatches(a.Type, kind)));
            if (pick is not null) { why = "as the real ATIS says"; break; }
        }
        if (pick is null)
        {
            pick = apps.OrderBy(a => ApproachPref(a.Type)).ThenByDescending(a => a.Transitions.Count).ThenBy(a => a.Suffix).FirstOrDefault();
            why = AtisApproaches.Count > 0 ? "the ATIS names none LAIA can fly here, so the standard choice" : "no ATIS approach known, so the standard choice";
            // Tied to the neighbours' flow (plan, Phase 4): where the standard choice runs through a neighbouring
            // airport's final in use (a mile or more of it within 2 nm of that centreline), the approach that keeps
            // clearest of them is used instead.
            if (pick is not null && NeighbourConflict(pick, rwy, out var whoStd) is var cStd && cStd > Geo2.MPerNm)
            {
                var alt = apps.Select(a => (a, c: NeighbourConflict(a, rwy, out _))).OrderBy(x => x.c).ThenBy(x => ApproachPref(x.a.Type)).First();
                if (alt.a != pick && alt.c < cStd * 0.5)
                {
                    why = $"the standard {ApproachLabel(pick)} runs through {whoStd}'s final in use ({cStd / Geo2.MPerNm:0.0} nm of it), this one {alt.c / Geo2.MPerNm:0.0} nm";
                    pick = alt.a;
                }
            }
        }
        var label = pick is null ? null : ApproachLabel(pick);
        if (!_apps.ContainsKey(rwy) || had.label != label) Log($"Approach in use at {Apt.Icao}: {label ?? "none (vectors to final)"} for runway {rwy.Ident} ({why})");
        _apps[rwy] = (pick, key, label);
        ApproachInUse = string.Join(", ", (ArrRwys.Count > 0 ? ArrRwys : new List<RunwayEnd> { rwy }).Select(r => _apps.TryGetValue(r, out var x) ? x.label ?? $"vectors {r.Ident}" : null).Where(x => x is not null));
        return pick;
    }

    /// <summary>
    /// The approaches a D-ATIS text says are in use: "ILS RWY 22 APCH IN USE", "EXPECT RNAV Y RWY 31 APPROACH",
    /// "RNAV (RNP) Z RY 13". Approaches mentioned as out of service are ignored; visual approaches aren't flown yet.
    /// </summary>
    /// <summary>
    /// Ends an approach's points before the runway: at the runway fix (RWxx) if it has one, else drops the trailing
    /// points that lie past the threshold. Points past the threshold earlier in the route are kept — a transition can
    /// start on the far side of the field (LGA's FEDEM for the RNAV Y 31 is 3 nm beyond runway 31's threshold).
    /// </summary>
    private static void TrimAtRunway(List<AirPoint> pts, RunwayEnd rwy)
    {
        var rw = pts.FindIndex(p => p.Fix.StartsWith("RW"));
        if (rw >= 0) pts.RemoveRange(rw, pts.Count - rw);
        while (pts.Count > 0 && rwy.Along(pts[^1].P) > -200) pts.RemoveAt(pts.Count - 1);
    }

    /// <summary>
    /// Each SID and STAR for the runways in use, as LAIA will fly it, against the real tracks learned for the airport
    /// (airline passenger jets only). Departures: every real take-off from the runway is matched to the SID whose path it
    /// stays closest to (on average within 2 nm, over its first 25 nm); then, every half mile along LAIA's path, the
    /// median distance to those real tracks — the largest is how far LAIA's version is from what's really flown
    /// (flagged over 0.5 nm: MCO's FATHE4 off 35L was 0.9 nm west of the real tracks 3–4 nm out, a "heading to intercept"
    /// leg flown as 3 nm straight ahead). Arrivals: for each STAR fix, the median distance real arrivals to that runway
    /// pass from it (more than 2 nm: real traffic is usually vectored off by there). A report, nothing is changed.
    /// </summary>
    private readonly Dictionary<string, (string lastFix, int n, string leaveFix)?> _turnOff = new();

    /// <summary>
    /// Where real arrivals that flew this STAR (into this runway's flow: runways within 30° of its heading) are turned
    /// off it: the last of its fixes they still pass (median within 2 nm), when the next two are further off — from the
    /// real tracks of arrivals that passed within 2 nm of one of its first two fixes, 8 or more. Null when they fly it to
    /// its end, or there aren't enough. A number from the real traffic, never its track.
    /// </summary>
    private (string lastFix, int n, string leaveFix)? StarTurnOff(Procedure star, RunwayEnd rwy)
    {
        var key = star.Name + "|" + rwy.Ident;
        lock (_turnOff) if (_turnOff.TryGetValue(key, out var hit)) return hit;
        (string, int, string)? res = null;
        try
        {
            var prof = Learned;
            var nm = Geo2.MPerNm;
            var rt = StarTrans(star, rwy);
            var fixes = star.Legs.Concat(rt?.Legs ?? new List<ProcedureLeg>())
                .Where(l => l.Fix.Length > 0 && (Math.Abs(l.Lat) > 0.0001 || Math.Abs(l.Lon) > 0.0001))
                .Select(l => (l.Fix, p: Apt.Map.ToXY(l.Lat, l.Lon))).Where(x => x.p.Length < 80 * nm).DistinctBy(x => x.Fix).ToList();
            if (prof is not null && fixes.Count >= 3)
            {
                static double ToLine(V2 p, List<V2> line)
                {
                    var d = double.MaxValue;
                    for (var i = 0; i + 1 < line.Count; i++) d = Math.Min(d, DistToSegment(p, line[i], line[i + 1]));
                    return line.Count == 1 ? (p - line[0]).Length : d;
                }
                var flow = Apt.Ends.Where(e => Math.Abs(Geo2.Diff(e.Heading, rwy.Heading)) < 30).Select(e => e.Ident).ToHashSet();
                var trs = prof.Samples.Where(x => x.Kind == "arrival" && flow.Contains(x.Runway))
                    .Select(x => x.Points.Where(q => q.Length >= 2).Select(q => Apt.Map.ToXY(q[0], q[1])).ToList())
                    .Where(t => t.Count >= 4 && (ToLine(fixes[0].p, t) < 2 * nm || ToLine(fixes[1].p, t) < 2 * nm)).ToList();
                if (trs.Count >= 8)
                {
                    var med = fixes.Select(f => { var d = trs.Select(t => ToLine(f.p, t)).OrderBy(x => x).ToList(); return d[d.Count / 2]; }).ToList();
                    for (var k = 1; k + 1 < fixes.Count; k++)
                        if (med[k] > 2 * nm && med[k + 1] > 1.5 * nm && med[k - 1] <= 2 * nm)
                        {
                            res = (fixes[k - 1].Fix, trs.Count, fixes[k].Fix);
                            Log($"{star.Name} to {rwy.Ident}: real arrivals are vectored off after {fixes[k - 1].Fix} ({trs.Count} of them; median {med[k] / nm:0.0} nm from {fixes[k].Fix}) — LAIA turns them off there too");
                            break;
                        }
                }
            }
        }
        catch { res = null; }
        if (Learned is not null) lock (_turnOff) _turnOff[key] = res;   // not until the real tracks are in
        return res;
    }

    public (string summary, List<string> lines) RouteCheck()
    {
        var lines = new List<string>();
        var prof = Learned;
        if (prof is null || prof.Samples.Count == 0) return ("no real tracks to compare", lines);
        var nm = Geo2.MPerNm;
        int checkedN = 0, differ = 0;
        var worst = "";
        double worstNm = 0;
        List<V2> Track(AirportProfile.SampleTrack x) => x.Points.Where(q => q.Length >= 2).Select(q => Apt.Map.ToXY(q[0], q[1])).ToList();
        static double ToLine(V2 p, List<V2> line)
        {
            var d = double.MaxValue;
            for (var i = 0; i + 1 < line.Count; i++) d = Math.Min(d, DistToSegment(p, line[i], line[i + 1]));
            return line.Count == 1 ? (p - line[0]).Length : d;
        }
        static List<V2> Dense(List<V2> pts, double step, double maxFromOrigin)
        {
            var res = new List<V2>();
            for (var i = 0; i + 1 < pts.Count; i++)
            {
                var a = pts[i]; var b = pts[i + 1]; var len = (b - a).Length;
                for (double s = 0; s < len; s += step)
                {
                    var q = a + (b - a) * (s / len);
                    if (q.Length > maxFromOrigin) return res;
                    res.Add(q);
                }
            }
            return res;
        }
        static double Median(List<double> v) { v.Sort(); return v.Count == 0 ? double.NaN : v[v.Count / 2]; }

        // ---- departures
        foreach (var rwy in DepRwys.DistinctBy(r => r.Ident))
        {
            var real = prof.Samples.Where(x => x.Kind == "departure" && x.Runway == rwy.Ident).Select(Track).Where(l => l.Count >= 4).ToList();
            if (real.Count < 3) continue;
            var paths = new List<(string name, List<V2> pts)>();
            foreach (var sid in Apt.Data.Departures)
            {
                var rt = sid.RunwayTransitions.FirstOrDefault(t => t.Name == rwy.Ident);
                if (rt is null && sid.RunwayTransitions.Count > 0) continue;
                var legs = new List<ProcedureLeg>();
                if (rt is not null) legs.AddRange(rt.Legs);
                legs.AddRange(sid.Legs);
                var sp = Apt.LegsToPoints(legs, rwy.FarEnd, rwy.ElevationFt + 400, out _, hybrid: true).Select(q => q.P).ToList();
                sp.RemoveAll(q => rwy.Along(q) < rwy.LengthM - 50 && Math.Abs(rwy.Offset(q)) < 200);   // points behind the runway end
                sp.Insert(0, rwy.FarEnd);
                var dense = Dense(sp, 0.5 * nm, 25 * nm);
                if (dense.Count >= 4) paths.Add((sid.Name, dense));
            }
            if (paths.Count == 0) continue;
            var mine = paths.ToDictionary(x => x.name, _ => new List<List<V2>>());
            foreach (var tr in real)
            {
                var near = tr.Where(q => q.Length < 25 * nm).ToList();
                if (near.Count < 3) continue;
                var best = paths.Select(x => (x.name, avg: near.Average(q => ToLine(q, x.pts)))).OrderBy(x => x.avg).First();
                if (best.avg < 2 * nm) mine[best.name].Add(near);
            }
            foreach (var (name, pts) in paths)
            {
                var trs = mine[name];
                if (trs.Count < 3) continue;
                checkedN++;
                // Along LAIA's path, the median distance to the real departures. Real traffic is cleared direct and
                // leaves the SID somewhere: from where it's more than 1.5 nm off and stays off, it's no longer the
                // procedure being compared — only the part before that counts, and where they leave is reported.
                var devs = new List<(double along, double dev, V2 p)>();
                double along = 0;
                for (var i = 0; i < pts.Count; i++)
                {
                    if (i > 0) along += (pts[i] - pts[i - 1]).Length;
                    devs.Add((along, Median(trs.Select(t => ToLine(pts[i], t)).ToList()), pts[i]));
                }
                var leave = -1;
                for (var i = 0; i + 2 < devs.Count; i++)
                    if (devs[i].dev > 1.5 * nm && devs[i + 1].dev > 1.0 * nm && devs[i + 2].dev > 1.0 * nm) { leave = i; break; }
                var flown = leave < 0 ? devs : devs.Take(leave).ToList();
                if (flown.Count == 0) continue;
                var mx = flown.MaxBy(x => x.dev);
                var ok = mx.dev <= 0.5 * nm;
                if (!ok) differ++;
                if (!ok && mx.dev > worstNm) { worstNm = mx.dev; worst = $"{name} {rwy.Ident} up to {mx.dev / nm:0.0} nm off {mx.along / nm:0.0} nm after the runway"; }
                var leaveFix = leave < 0 ? null : Apt.Data.Departures.First(d => d.Name == name).Legs
                    .Concat(Apt.Data.Departures.First(d => d.Name == name).RunwayTransitions.Where(t => t.Name == rwy.Ident).SelectMany(t => t.Legs))
                    .Where(l => l.Fix.Length > 0 && (Math.Abs(l.Lat) > 0.0001 || Math.Abs(l.Lon) > 0.0001))
                    .OrderBy(l => (Apt.Map.ToXY(l.Lat, l.Lon) - devs[leave].p).Length).Select(l => l.Fix).FirstOrDefault();
                lines.Add($"{name} off {rwy.Ident}: {(ok ? "matches" : "DIFFERS from")} {trs.Count} real departures — LAIA's path is at most {mx.dev / nm:0.0} nm from them ({mx.along / nm:0.0} nm after the runway)"
                    + (leave < 0 ? "; flown as published as far as compared" : $"; real traffic leaves the SID about {devs[leave].along / nm:0} nm out{(leaveFix is null ? "" : $", near {leaveFix}")}, cleared direct"));
            }
        }

        // ---- arrivals: where real traffic leaves each STAR
        foreach (var rwy in ArrRwys.DistinctBy(r => r.Ident))
        {
            var real = prof.Samples.Where(x => x.Kind == "arrival" && x.Runway == rwy.Ident).Select(Track).Where(l => l.Count >= 4).ToList();
            if (real.Count < 3) continue;
            foreach (var star in Apt.Data.Arrivals)
            {
                var rt = StarTrans(star, rwy);
                if (rt is null && star.RunwayTransitions.Count > 0) continue;
                var fixes = star.Legs.Concat(rt?.Legs ?? new List<ProcedureLeg>())
                    .Where(l => l.Fix.Length > 0 && (Math.Abs(l.Lat) > 0.0001 || Math.Abs(l.Lon) > 0.0001))
                    .Select(l => (l.Fix, p: Apt.Map.ToXY(l.Lat, l.Lon))).Where(x => x.p.Length < 60 * nm).DistinctBy(x => x.Fix).ToList();
                if (fixes.Count < 2) continue;
                // Real arrivals that came this way: within 2 nm of at least two of its fixes.
                var trs = real.Where(t => fixes.Count(f => ToLine(f.p, t) < 2 * nm) >= 2).ToList();
                if (trs.Count < 3) continue;
                checkedN++;
                var devs = fixes.Select(f => (f.Fix, d: Median(trs.Select(t => ToLine(f.p, t)).ToList()))).ToList();
                var off = devs.FirstOrDefault(x => x.d > 2 * nm);
                lines.Add($"{star.Name} to {rwy.Ident}: {trs.Count} real arrivals — " + string.Join(", ", devs.Select(x => $"{x.Fix} {x.d / nm:0.0}")) + " nm"
                    + (off.Fix is { } of ? $"; real traffic is vectored off before {of}" : "; flown as published"));
            }
        }
        var summary = checkedN == 0 ? "not enough real tracks for the runways in use"
            : $"{checkedN} SIDs/STARs checked; {differ} SID{(differ == 1 ? "" : "s")} more than 0.5 nm from the real tracks" + (worst.Length > 0 ? $" (worst: {worst})" : "");
        return (summary, lines);
    }

    /// <summary>A line simplified (Ramer–Douglas–Peucker): points within tol of the straight line between their
    /// neighbours dropped, the ends kept. Takes the wiggles out of real tracks so they fly as clean legs.</summary>
    public static List<V2> Simplify(List<V2> pts, double tol)
    {
        if (pts.Count < 3) return new List<V2>(pts);
        var keep = new bool[pts.Count]; keep[0] = keep[^1] = true;
        var stack = new Stack<(int a, int b)>(); stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            int idx = -1; double md = tol;
            for (var i = a + 1; i < b; i++) { var d = DistToSegment(pts[i], pts[a], pts[b]); if (d > md) { md = d; idx = i; } }
            if (idx < 0) continue;
            keep[idx] = true; stack.Push((a, idx)); stack.Push((idx, b));
        }
        return pts.Where((_, i) => keep[i]).ToList();
    }

    /// <summary>How far a line turns in all (degrees) over its first lenM metres.</summary>
    public static double TotalTurn(List<V2> pts, double lenM)
    {
        double t = 0, run = 0; double? prev = null;
        for (var i = 1; i < pts.Count && run < lenM; i++)
        {
            var seg = pts[i] - pts[i - 1];
            run += seg.Length;
            if (seg.Length < 300) continue;
            if (prev is { } pb) t += Math.Abs(Geo2.Diff(seg.Bearing, pb));
            prev = seg.Bearing;
        }
        return t;
    }

    private static double DistToSegment(V2 p, V2 a, V2 b)
    {
        var ab = b - a;
        var t = ab.Length < 1e-6 ? 0 : Math.Clamp(V2.Dot(p - a, ab) / V2.Dot(ab, ab), 0, 1);
        return (a + ab * t - p).Length;
    }

    /// <summary>Where vectored arrivals join the final: about 9.5 nm out (best practice 8–10 nm).</summary>
    private const double JoinNm = 9.5;

    /// <summary>Real tracks learned for this airport (M6), or null until it has been learned.</summary>
    public AirportProfile? Learned { get; set; }

    /// <summary>How real controllers space this airport's arrival streams (from ADS-B, <see cref="StreamMiner"/>), or null.</summary>
    public StreamMiner.AirportStreams? Streams { get; set; }

    /// <summary>The in-trail gap real controllers leave at this distance from the runway (nm): the closest tenth of real pairs
    /// landing one after the other on it, between the measured distances (40 down to 10 nm; the 40 nm figure further out);
    /// NaN where it isn't learned (fewer than 20 pairs) or inside 10 nm (the runway's own rules there).</summary>
    internal double LearnedGapNm(RunwayEnd r, double dtgNm)
    {
        if (Streams?.Runways.FirstOrDefault(x => x.Runway == r.Ident) is not { } rs || dtgNm < 10) return double.NaN;
        var pts = new List<(double d, double g)>();
        for (var k = 0; k < StreamMiner.Dists.Length; k++)
            if (StreamMiner.Dists[k] >= 10 && rs.N[k] >= 20 && !double.IsNaN(rs.GapNmP10[k])) pts.Add((StreamMiner.Dists[k], rs.GapNmP10[k]));
        if (pts.Count == 0) return double.NaN;
        pts.Sort((a, b) => a.d.CompareTo(b.d));
        if (dtgNm >= pts[^1].d) return pts[^1].g;
        if (dtgNm <= pts[0].d) return pts[0].g;
        for (var i = 1; i < pts.Count; i++)
            if (dtgNm <= pts[i].d) { var k = (dtgNm - pts[i - 1].d) / (pts[i].d - pts[i - 1].d); return pts[i - 1].g + (pts[i].g - pts[i - 1].g) * k; }
        return pts[^1].g;
    }

    /// <summary>
    /// The vectors-to-final shape for a runway: what the airport's real controllers do, learned from real tracks (where
    /// they join the final — a different place for each flight, within the middle half of the real spread — the base
    /// turn, the downwind's distance and the intercept angle), or the generic numbers until the airport is learned.
    /// </summary>
    private VectorShape ShapeFor(RunwayEnd rwy, double? fixedJoin = null, int? sector = null)
    {
        if (Learned?.Arrivals.TryGetValue(rwy.Ident, out var a) != true || a!.Count < 5 || double.IsNaN(a.JoinP50))
        {
            var g = GeneralShape ?? VectorShape.Default;
            return fixedJoin is { } fj0 ? g with { JoinNm = fj0, BaseNm = Math.Max(g.BaseNm, fj0 + 2) } : g;
        }
        // The flow it comes in with, when the airport's real traffic from that direction is known: that flow's own
        // technique; what the flow doesn't show (no downwinds seen in it, say) from the runway's as a whole.
        var fl = FlowFor(rwy, sector);
        double P(double flowV, double rwyV) => fl is not null && !double.IsNaN(flowV) ? flowV : rwyV;
        var j25 = P(fl?.JoinP25 ?? double.NaN, a.JoinP25); var j75 = P(fl?.JoinP75 ?? double.NaN, a.JoinP75);
        var join = fixedJoin ?? Math.Clamp(j25 + (j75 - j25) * Rng.NextDouble(), 7, fl is null ? 16 : 25);
        var baseNm = P(fl?.BaseNm ?? double.NaN, a.BaseNm);
        var bas = double.IsNaN(baseNm) ? join + 3 : Math.Clamp(baseNm, join + 1.5, join + 10);
        var dwNm = P(fl?.DownwindNm ?? double.NaN, a.DownwindNm);
        var dw = double.IsNaN(dwNm) ? double.NaN : Math.Clamp(dwNm, 2, 10);
        var icNm = P(fl?.InterceptDeg ?? double.NaN, a.InterceptDeg);
        // The intercept heading controllers assign (user, 8 Dec: "enforce the 20-30 degree intercepts"; 7110.65 5-9-2:
        // at most 30°, 20° within 2 nm of the approach gate — at least 5 nm from the threshold): the real tracks' join
        // angle is measured mid-turn and runs steeper (KAUS 36L median 44°), so it only picks within 20–30°.
        var icpt = double.IsNaN(icNm) ? 28 : Math.Clamp(icNm, 20, 30);
        if (join < 7) icpt = 20;
        return new VectorShape(join, bas, dw, icpt);
    }

    /// <summary>How many nm of a way in (to the threshold; any points after it are left out) are outside the cone.</summary>
    private static double ConeOut(ArrivalCone cone, IReadOnlyList<V2> pts, RunwayEnd rwy)
    {
        var k = -1;
        for (var i = 0; i < pts.Count; i++) if ((pts[i] - rwy.Threshold).Length < 5) { k = i; break; }
        var way = k >= 0 ? pts.Take(k + 1).ToList() : pts.ToList();
        return cone.Score(way).outsideNm;
    }

    /// <summary>The real-data cone for arrivals to this runway: 30 or more real tracks (its own, or its parallels'), else null.</summary>
    internal ArrivalCone? ConeFor(RunwayEnd rwy) => ShapeReference("arrival", rwy) is { N: >= 30, Cone: { } c } ? c : null;

    /// <summary>A way in to choose from: the STAR part (and any vectors after it), the approach, and how it fits the cone.</summary>
    internal sealed record ConeWay(List<AirPoint> Star, int StarOnly, string Note, string AppName, List<AirPoint> App,
                                   double Inside, double OutNm, double FirstOutNm, double LenNm, string Kind, double JoinNm);

    /// <summary>The approach in use from just inside a join on its final: its own fixes there (with their restrictions).</summary>
    private (string label, List<AirPoint> pts) ApproachInside(RunwayEnd rwy, V2 join)
    {
        var nm = Geo2.MPerNm;
        var app = ApproachFor(rwy);
        if (app is null) return ($"vectors to final", new List<AirPoint>());
        var joinAlong = rwy.Along(join);
        var fin = Apt.LegsToPoints(app.FinalLegs, join, 3000, out _);
        TrimAtRunway(fin, rwy);
        var typeLabel = app.Type switch { 4 => "ILS", 10 => "RNAV", 1 => "GPS", 5 => "LOC", 2 => "VOR", 7 => "LDA", _ => "approach" };
        var inside = fin.Where(q => rwy.Along(q.P) > joinAlong + 0.5 * nm && rwy.Along(q.P) < -MinFinalNm * nm && Math.Abs(rwy.Offset(q.P)) < 0.3 * nm).ToList();
        return ($"vectors to the {typeLabel} {rwy.Ident}{(app.Suffix.Length > 0 ? " " + app.Suffix : "")}", inside);
    }

    /// <summary>
    /// The way in, chosen against the real-data cone (user, 6 Dec: "What i expect is flights to follow the ADSB data cone.
    /// It doesnt have to pick a specific line of the ADSB data. In most cases ADSB data follows charted STARs anyways. So
    /// if real data vectors off a star for a given operation at an airport, LAIA should too"). The candidates: the STAR
    /// as charted into the approach; off the STAR after each of its points within 60 nm (or from where the aircraft is),
    /// with vectors to the final joined at a range of distances (the airport's own spread, and 6–25 nm); the learned
    /// model's way. Each must be flyable (no loop, no crossing itself, not leaving its final). The one most inside the
    /// cone is used — the charted one when it's as far inside as any, else the typical one among those inside (the
    /// middle length): the shorter and longer ones inside are what spacing may switch to. All of them are kept on the
    /// flight for that.
    /// </summary>
    private readonly HashSet<string> _curvedSaid = new();
    /// <summary>Judge the vectored ways in on all cores (off only to compare in tests).</summary>
    public static bool ParallelWays { get; set; } = true;
    private long _coneTicks; private int _coneWays;
    private ConeWay? ConeWayIn(Flight f, RunwayEnd rwy, List<AirPoint> starPts, (int cut, List<V2> pts)? model, V2? entry, List<V2> via, ArrivalCone cone)
    {
        var nm = Geo2.MPerNm;
        var lead = new List<V2>();
        if (f.Pos.Length > 1) lead.Add(f.Pos);
        // Put back on the real data in flight: from where it is (user, 10 Dec, BGR–ORD: UAL2426 re-planned 28 nm out went
        // back to where it had joined its STAR, northeast, level at 6,714 ft for 20+ minutes).
        if (entry is { } en && !(f.ConeFollow && f.Pos.Length > 1)) { lead.Add(en); lead.AddRange(via); }
        var cands = new List<ConeWay>();
        // Never a way that takes it away from the airport (user, 10 Dec): no point more than 5 nm further from the runway
        // than it is now (or than 40 nm, whichever is more).
        var farLimit = Math.Max((f.Pos - rwy.Threshold).Length, 40 * nm) + 5 * nm;
        var awayRefused = 0;
        var coneSw = System.Diagnostics.Stopwatch.StartNew();
        var fPos = f.Pos; var fAir = f.Pos.Length > 1 && !f.OnGround;
        // One way in judged: null when it's refused (away from the airport: away = true; or not flyable). Reads only — so the
        // many vectored ways can be judged on all the processor's cores at once (agreed 26 Dec, LAX–SJC: take-overs took
        // 100–370 ms each, nearly all of it here).
        (ConeWay? way, bool away) Judge(List<AirPoint> star, int starOnly, string note, string appName, List<AirPoint> app, string kind, double joinNm)
        {
            var pts = lead.Concat(star.Select(p => p.P)).Concat(app.Select(p => p.P)).ToList();
            for (var i = pts.Count - 1; i > 0; i--) if ((pts[i] - pts[i - 1]).Length < 1) pts.RemoveAt(i);
            if (pts.Count == 0) return (null, false);
            if (fAir && pts.Any(q => (q - rwy.Threshold).Length > farLimit)) return (null, true);
            var thrIndex = pts.Count;
            pts.Add(rwy.Threshold);
            if (pts.Count >= 3 && RouteProblem(pts, thrIndex, rwy) is not null) return (null, false);
            var (inside, outNm, firstOut) = cone.Score(pts);
            double len = 0;
            for (var i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length;
            return (new ConeWay(star, starOnly, note, appName, app, inside, outNm, firstOut, len / nm, kind, joinNm), false);
        }
        void Take((ConeWay? way, bool away) r) { if (r.away) awayRefused++; else if (r.way is not null) cands.Add(r.way); }
        void Add(List<AirPoint> star, int starOnly, string note, string appName, List<AirPoint> app, string kind, double joinNm)
            => Take(Judge(star, starOnly, note, appName, app, kind, joinNm));
        // 1. As charted: the STAR into the approach (joined where they share a fix, else as ApproachPoints does it).
        if (starPts.Count > 0)
        {
            var sp = starPts.ToList();
            var (an, ap) = ApproachPoints(rwy, sp);
            if (ap.Count > 0) Add(sp, sp.Count, "", an, ap, "charted", double.NaN);
        }
        // Curved finals (user, 10 Dec, JFK 13L; LGA, DCA 19 too): where most real arrivals line up less than 5 nm out, the
        // final is a published curve (an RNAV/RNP or visual approach), not a vectored intercept — vectored to the start of
        // the published approach and flown as published. The 7 nm / 20–30° intercept rule is only for straight-in
        // vectored joins.
        if (Learned?.Arrivals.TryGetValue(rwy.Ident, out var lcv) == true && !double.IsNaN(lcv!.JoinP50) && lcv.JoinP50 < 5)
        {
            if (cands.Count == 0 && lead.Count > 0)
            {
                var (an0, ap0) = ApproachPoints(rwy, new List<AirPoint> { new(lead[^1], "") });
                if (ap0.Count > 0) Add(new List<AirPoint>(), 0, " (vectors to the start of the published approach)", an0, ap0, "charted", double.NaN);
            }
            if (cands.FirstOrDefault(c => c.Kind == "charted") is { } cc)
            {
                if (_curvedSaid.Add(f.Callsign + "|" + rwy.Ident))
                    Log($"{f.Callsign}: {rwy.Ident} has a curved final (real arrivals line up {lcv.JoinP50:0.0} nm out, half of them) — flying {cc.AppName} as published, not a vectored intercept");
                f.ConeWays = new List<ConeWay> { cc };
                f.ConeInside = cc.Inside;
                return cc;
            }
        }
        // 2. Off the STAR after one of its points (or straight from where it is), vectors to the final.
        // Joined at least 2 nm outside the approach gate (7110.65 5-9-1: the gate is at least 5 nm out), so the intercept
        // can be the usual 30° (20° only within 2 nm of the gate).
        var joins = new List<double> { 7, 8, 10, 13, 16, 20, 25 };
        if (Learned?.Arrivals.TryGetValue(rwy.Ident, out var la) == true && !double.IsNaN(la!.JoinP50))
            joins.AddRange(new[] { la.JoinP25, la.JoinP50, la.JoinP75 }.Where(j => j is >= 4 and <= 30));
        if (FlowFor(rwy, _flowSector) is { } fl0 && !double.IsNaN(fl0.JoinP50)) joins.AddRange(new[] { fl0.JoinP25, fl0.JoinP50, fl0.JoinP75 }.Where(j => j is >= 4 and <= 30));
        joins = joins.Select(j => Math.Max(7, Math.Round(j * 2) / 2)).Distinct().OrderBy(j => j).ToList();
        // Turn-off points: every point of the STAR, and along its longer legs every 5 nm — wherever it is (no distance
        // limit: 7 Dec, UAL2298 at 117 nm out had no candidates under the old 60 nm one) — and straight from where it is.
        var offs = new List<(List<AirPoint> star, V2 from, string note)>();
        for (var k = 0; k < starPts.Count; k++)
        {
            var name = starPts[k].Fix.Length > 0 ? starPts[k].Fix : "";
            var note = k == starPts.Count - 1 ? "" : $" (vectored off {(name.Length > 0 ? "after " + name : "along it")}, as real traffic is)";
            offs.Add((starPts.Take(k + 1).ToList(), starPts[k].P, note));
            if (k + 1 < starPts.Count)
            {
                var a = starPts[k].P; var b = starPts[k + 1].P; var legNm = (b - a).Length / nm;
                for (var d = 5.0; d < legNm - 2; d += 5)
                {
                    var q = a + (b - a) * (d / legNm);
                    var st0 = starPts.Take(k + 1).ToList(); st0.Add(new AirPoint(q, ""));
                    offs.Add((st0, q, $" (vectored off {(name.Length > 0 ? $"{d:0} nm after " + name : "along it")}, as real traffic is)"));
                }
            }
        }
        if (lead.Count > 0) offs.Add((new List<AirPoint>(), lead[^1], starPts.Count > 0 ? " (vectored before it, as real traffic is)" : ""));
        {
            var jobs = offs.SelectMany(o => joins.Select(j => (o.star, o.from, o.note, j))).ToList();
            var shapes = joins.ToDictionary(j => j, j => ShapeFor(rwy, fixedJoin: j, sector: _flowSector));
            ApproachFor(rwy);   // its choice remembered here, so the cores below only read it
            var res = new (ConeWay? way, bool away)[jobs.Count];
            void One(int i)
            {
                var (stOff, from, note, j) = jobs[i];
                var vec = Vectors(from, rwy, shapes[j]);
                if (vec.Count == 0) return;
                var (lbl, inside) = ApproachInside(rwy, vec[^1]);
                var st = stOff.ToList();
                st.AddRange(vec.Select(v => new AirPoint(v, "")));
                res[i] = Judge(st, stOff.Count, note, lbl, inside, "vectors", j);
            }
            if (jobs.Count >= 24 && ParallelWays) Parallel.For(0, jobs.Count, One); else for (var i = 0; i < jobs.Count; i++) One(i);
            foreach (var r in res) Take(r);   // in order, so the choice is the same as one at a time
            _coneWays += jobs.Count;
        }
        // 3. The learned model's way (Step 6), finished down the final.
        if (model is { } rv && rv.pts.Count > 0)
        {
            var st = starPts.Take(Math.Max(0, rv.cut + 1)).ToList();
            st.AddRange(rv.pts.Select(q => new AirPoint(q, "")));
            var (an, ap) = FinalFrom(rwy, st[^1].P);
            Add(st, Math.Max(0, rv.cut + 1), " (the learned way)", an, ap, "model", double.NaN);
        }
        // The real-data safety net (user, 9 Dec: "We have the data for the love of god use it" — option A, 70%): when no
        // way built from the procedures and LAIA's own vectors is at least 70% inside where real arrivals fly — or the
        // flight is being put back on the real data in flight, or taken over where nothing built fits — the real-data
        // path: following where real arrivals to this runway fly, from where it is (or from where it's turned off its
        // STAR), until it's lined up on the final as they are.
        var builtBest = cands.Count == 0 ? 0 : cands.Max(c => c.Inside);
        if (f.ConeFollow) cands.Clear();
        // Tried every time now, not only when nothing built reaches 70% (user, 15 Dec, KLAX: SADDE8 arrivals to 24R left
        // VTU where real traffic does, then flew LAIA's own downwind shape 15–20° south of the real lane and 2,000–5,000 ft
        // low — 73% inside, so the real-data path was never looked at; every one left the cone about 30 nm out): the way
        // real arrivals fly from where it leaves its STAR wins whenever it's more inside; LAIA's own vectors are left
        // for the sequencing (a longer or shorter way when time has to be made up or lost).
        if (f.ConeFollow || builtBest < 0.70 || cone is not null)
        {
            var froms = new List<(List<AirPoint> star, V2 from, double hdg)>();
            if (f.ConeFollow && f.Pos.Length > 1) froms.Add((new List<AirPoint>(), f.Pos, f.Heading));
            else if (lead.Count > 0) froms.Add((new List<AirPoint>(), lead[^1], lead.Count > 1 ? (lead[^1] - lead[^2]).Bearing : f.Heading));
            if (!f.ConeFollow)
                for (var k = 0; k < starPts.Count; k++)
                {
                    var r = (starPts[k].P - rwy.Threshold).Length / nm;
                    if (r is > 45 or < 12) continue;
                    if (builtBest >= 0.70 && froms.Count >= 3) break;   // a built way already fits: a few starting points are enough
                    var h = k > 0 ? (starPts[k].P - starPts[k - 1].P).Bearing : (rwy.Threshold - starPts[k].P).Bearing;
                    froms.Add((starPts.Take(k + 1).ToList(), starPts[k].P, h));
                }
            foreach (var (stOff, from, hdg) in froms)
            {
                if (ConeFollowIn(cone, rwy, from, hdg) is not { } fol) continue;
                var (lbl, inside) = ApproachInside(rwy, fol[^1]);
                var st = stOff.ToList();
                st.AddRange(fol.Select(v => new AirPoint(v, "")));
                Add(st, stOff.Count, $" (the real-data path: where real arrivals to {rwy.Ident} fly{(builtBest < 0.70 && !f.ConeFollow ? $"; the built ways were only {builtBest:0%} inside" : "")})", lbl, inside, "vectors", double.NaN);
            }
        }
        // A built way that fits as well keeps priority (the STAR turn-off where real traffic turns off, the charted way):
        // the real-data path replaces it only when it's clearly more inside (more than 2%).
        if (!f.ConeFollow && builtBest >= 0.70) cands.RemoveAll(c => c.Note.Contains("real-data path") && c.Inside <= builtBest + 0.02);
        if (awayRefused > 0 && cands.Count == 0) Log($"{f.Callsign}: {awayRefused} way(s) in to {rwy.Ident} refused — they'd take it more than 5 nm further from the runway than it is");
        _coneTicks += coneSw.ElapsedTicks;
        if (cands.Count == 0) return null;
        var best = cands.Max(c => c.Inside);
        if (builtBest < 0.70 && best >= 0.70 && cands.FirstOrDefault(c => c.Inside == best && c.Note.Contains("real-data path")) is { } rd)
            Log($"{f.Callsign}: way in to {rwy.Ident} as built was {builtBest:0%} inside real arrivals — flying the real-data path instead ({rd.Inside:0%} inside)");
        var ok = cands.Where(c => c.Inside >= best - 0.02).ToList();
        ConeWay pick;
        if (!double.IsNaN(f.ConeWantNm)) pick = ok.OrderBy(c => Math.Abs(c.LenNm - f.ConeWantNm)).First();
        else if (ok.FirstOrDefault(c => c.Kind == "charted") is { } ch) pick = ch;
        else
        {
            var byLen = ok.OrderBy(c => c.LenNm).ToList();
            pick = byLen[byLen.Count / 2];
        }
        f.ConeWays = ok.OrderBy(c => c.LenNm).ToList();
        f.ConeInside = pick.Inside;
        if (pick.Inside < 0.9)
            Log($"{f.Callsign}: no way in to {rwy.Ident} fully inside the real cone — the best is {pick.Inside:0%} inside (outside {pick.OutNm:0.0} nm, from {pick.FirstOutNm:0} nm out); flies that");
        return pick;
    }

    /// <summary>
    /// Where real arrivals to the runway fly, from a point and heading: 2 nm at a time on the heading (within 60° of the
    /// last) most real arrivals there fly, until it's lined up on the final (within 0.3 nm of the centreline, within
    /// 20° of the runway heading, 7–14 nm out) — the turn onto it then kept to 20–30° by the intercept rules. Null if
    /// it doesn't get there inside 90 nm, or leaves the cone for more than 3 nm.
    /// </summary>
    internal List<V2>? ConeFollowIn(ArrivalCone cone, RunwayEnd rwy, V2 from, double hdg)
    {
        var nm = Geo2.MPerNm;
        var p = from; var h = hdg; var trail = new List<V2>(); var outNm = 0.0;
        for (var step = 0; step < 45; step++)
        {
            var along = -rwy.Along(p) / nm;
            if (step > 0 && along is >= 7 and <= 14 && Math.Abs(rwy.Offset(p)) < 0.3 * nm && Math.Abs(Geo2.Diff(h, rwy.Heading)) < 20)
                return Simplify(new[] { from }.Concat(trail).ToList(), 0.3 * nm).Skip(1).ToList();
            // Near the final (within 4 nm of it, 8–20 nm out): joined with a 30° (or 20°) intercept where real arrivals
            // fly that way, the join 7–16 nm out.
            var o = rwy.Offset(p);
            if (step > 0 && Math.Abs(o) < 4 * nm && along is >= 8 and <= 20 && Math.Abs(Geo2.Diff(h, rwy.Heading)) <= 100 && Math.Abs(o) >= 0.3 * nm)
                foreach (var ic in new[] { 30.0, 20.0 })
                {
                    var jo = along - Math.Abs(o) / Math.Tan(ic * Math.PI / 180) / nm;
                    if (jo is < 7 or > 16) continue;
                    var jp = rwy.Threshold - rwy.Dir * (jo * nm);
                    var seg = jp - p; var sh = seg.Bearing;
                    if (Math.Abs(Geo2.Diff(h, sh)) > 90) continue;
                    if (cone.Support(p + seg * 0.5, sh) < cone.MinSupport || cone.Support(jp, rwy.Heading) < cone.MinSupport) continue;
                    var res = Simplify(new[] { from }.Concat(trail).ToList(), 0.3 * nm).Skip(1).ToList();
                    res.Add(jp);
                    return res;
                }
            var d0 = (p - rwy.Threshold).Length;
            var bs = double.MinValue; var bh = h; var bq = p; var bIn = false;
            bool Allowed(V2 q, double hh) =>
                !((q - rwy.Threshold).Length < 14 * nm && -rwy.Along(q) > 0 && Math.Abs(Geo2.Diff(hh, rwy.Heading)) > 30 && Math.Abs(rwy.Offset(q)) < 0.5 * nm)
                && !(-rwy.Along(q) < 6 * nm && Math.Abs(rwy.Offset(q)) > 0.3 * nm);
            for (var dh = -60; dh <= 60; dh += 10)
            {
                var hh = Geo2.Norm(h + dh);
                var q = p + V2.FromBearing(hh, 2 * nm);
                // Closer than 14 nm: the final is where it has to end up (no more than 30° onto it).
                if (!Allowed(q, hh)) continue;
                var sup = cone.Support(q, hh);
                // One step ahead too, so it doesn't follow real traffic into a dead end (past where they turned).
                var ahead = 0;
                if (sup >= cone.MinSupport)
                    for (var dh2 = -60; dh2 <= 60; dh2 += 20)
                    {
                        var h2 = Geo2.Norm(hh + dh2); var q2 = q + V2.FromBearing(h2, 2 * nm);
                        if (Allowed(q2, h2)) ahead = Math.Max(ahead, cone.Support(q2, h2));
                    }
                var progress = (d0 - (q - rwy.Threshold).Length) / (2 * nm);
                var n0 = (double)Math.Max(1, cone.N);
                var sc = sup / n0 + 0.5 * ahead / n0 + 0.04 * progress - 0.001 * Math.Abs(dh);
                if (sc > bs) { bs = sc; bh = hh; bq = q; bIn = sup >= cone.MinSupport; }
            }
            if (!bIn) { outNm += 2; if (outNm > 3) return null; } else outNm = 0;
            h = bh; p = bq; trail.Add(p);
        }
        return null;
    }

    /// <summary>The airport's real arrivals to a runway from the sector given (or the next one, if that has more), with
    /// at least 8 of them; null if none.</summary>
    internal AirportProfile.ArrivalFlow? FlowFor(RunwayEnd rwy, int? sector)
    {
        if (sector is not { } sc || Learned?.Arrivals.TryGetValue(rwy.Ident, out var a) != true || a!.Flows is not { Count: > 0 } fl) return null;
        var exact = fl.FirstOrDefault(x => x.SectorDeg == sc && x.Count >= 8);
        if (exact is not null) return exact;
        return fl.Where(x => x.Count >= 8 && Math.Abs(Geo2.Diff(x.SectorDeg, sc)) <= 30.5).OrderByDescending(x => x.Count).FirstOrDefault();
    }

    /// <summary>The flow sector of a way in: where it crosses 40 nm from the threshold (or its first point, if that's
    /// between 15 and 40 nm out) — as the learner measures real arrivals. Null if it's never seen beyond 15 nm.</summary>
    internal static int? EntrySector(RunwayEnd rwy, IReadOnlyList<V2> way)
    {
        // Where the way in first comes inside 40 nm (2 Dec, KBOS: a new arrival's route was built before it was put
        // where it is, so its first point was the airport itself — inside 15 nm, and no flow was found for any of them);
        // a way that starts inside 40 nm: its farthest point out, if beyond 15 nm.
        var r40 = 40 * Geo2.MPerNm;
        if (way.Count == 0) return null;
        double D(V2 p) => (p - rwy.Threshold).Length;
        for (var i = 1; i < way.Count; i++)
        {
            if (!(D(way[i - 1]) > r40 && D(way[i]) <= r40)) continue;
            V2 a = way[i - 1], b = way[i];
            for (var k = 0; k < 30; k++) { var m = (a + b) * 0.5; if (D(m) > r40) a = m; else b = m; }
            return AirportProfile.Sector(AirportProfile.FromDeg(rwy, b));
        }
        var far = way.Where(p => D(p) <= r40).OrderByDescending(D).FirstOrDefault();
        return way.Any(p => D(p) <= r40) && D(far) > 15 * Geo2.MPerNm ? AirportProfile.Sector(AirportProfile.FromDeg(rwy, far)) : null;
    }
    private int? _flowSector;

    /// <summary>
    /// Radar vectors to final the way a controller gives them (7110.65 5-9-2): a downwind, a base leg at right angles
    /// to the final, then an intercept heading about 25° to the final approach course, joining about 9.5 nm out
    /// (at least 2 nm outside the approach gate). From behind, inside a 30° cone, it's a straight-in to the join point.
    /// Coming from beyond the airport, it goes round the side rather than over the field.
    /// </summary>
    private static List<V2> Vectors(V2 from, RunwayEnd rwy, VectorShape? shape = null)
    {
        var sh = shape ?? VectorShape.Default;
        // The intercept a controller gives (7110.65 5-9-2; user, 8 Dec): at most 30°, 20° within 2 nm of the approach
        // gate (at least 5 nm out, so joins inside 7 nm).
        sh = sh with { InterceptDeg = Math.Min(sh.InterceptDeg, sh.JoinNm < 7 ? 20 : 30) };
        var JoinNm = sh.JoinNm;
        var nm = Geo2.MPerNm;
        var dir = rwy.Dir;
        var left = new V2(-dir.Y, dir.X);
        var along = rwy.Along(from);
        var off = rwy.Offset(from);
        var side = off >= 0 ? 1.0 : -1.0;
        var thr = rwy.Threshold;
        var join = thr - dir * (JoinNm * nm);
        var pts = new List<V2>();
        // Straight in: behind the join point and inside a 30° intercept cone.
        if (along < -(JoinNm + 2) * nm && Math.Abs(off) <= (-along - JoinNm * nm) * Math.Tan(30 * Math.PI / 180))
        {
            pts.Add(join);
            return pts;
        }
        // Generic: base 12.5 nm out, turning to intercept 1.6 nm from the course (≈ 28°); learned: the airport's own.
        var baseNm = sh.BaseNm;
        var endOfBaseNm = Math.Clamp((baseNm - JoinNm) * Math.Tan(sh.InterceptDeg * Math.PI / 180), 0.8, 4);
        // Room on the base leg for the two turns an airliner flies at about 200 kt (25° of bank, about 1.4 nm radius):
        // onto the base, and from it onto the intercept heading (user, 28 Nov: "Even one loop or unrealistic turn is a
        // failure" — a 1.4 nm base between a 3 nm downwind and a 1.6 nm intercept couldn't be flown).
        const double turnNm = 1.45;
        var baseRoom = turnNm * (1 + Math.Tan((90 - sh.InterceptDeg) * Math.PI / 360));
        if (along > -baseNm * nm)
        {
            var dw = double.IsNaN(sh.DownwindNm) ? Math.Clamp(Math.Abs(off), 3 * nm, 6 * nm) : sh.DownwindNm * nm;
            dw = Math.Max(dw, (endOfBaseNm + baseRoom) * nm);
            // From beyond the airport, close to its extended centreline: go round its side first — out to the downwind
            // itself, not further out and back in.
            if (along > 3 * nm && Math.Abs(off) < 5 * nm)
                pts.Add(thr + left * (side * dw) + dir * Math.Min(along, 12 * nm));
            if (along > -6 * nm) pts.Add(thr + left * (side * dw) + dir * Math.Min(along, 2 * nm));   // on the downwind
            pts.Add(thr + left * (side * dw) - dir * (baseNm * nm));                        // turn base
        }
        else
        {
            // Beyond the base turn but off to the side: a base from about where it is.
            // Never inside the base turn itself (30 Nov, KORD: a learned base 17.6 nm out and this point at 16 nm sent
            // WYNDE3 arrivals in, then back out to the base turn — a zigzag).
            pts.Add(thr + left * (side * Math.Clamp(Math.Abs(off), (endOfBaseNm + baseRoom) * nm, 8 * nm)) - dir * (Math.Min(-along, Math.Max(16, baseNm) * nm)));
        }
        pts.Add(thr + left * (side * endOfBaseNm * nm) - dir * (baseNm * nm));             // end of base: intercept heading
        pts.Add(join);
        return pts;
    }

    /// <summary>
    /// Fixes how a route joins the final approach course: a published transition that hooks onto the final with a
    /// hairpin, or joins it far out from the side (Orlando's ILS 36L "via EXBAN" turning 180° onto a 13 nm final), is
    /// replaced by a downwind, base and an intercept heading about 25° to the course 8–10 nm out — what a controller
    /// does when the arrival doesn't feed straight into the approach. Straight-in joins are left alone.
    /// </summary>
    internal static void ShapeFinal(List<V2> route, List<double> speeds, RunwayEnd rwy, VectorShape? shape = null)
    {
        var JoinNm = (shape ?? VectorShape.Default).JoinNm;
        var nm = Geo2.MPerNm;
        if (route.Count < 3) return;
        bool OnFinal(V2 p) => Math.Abs(rwy.Offset(p)) < 0.3 * nm && rwy.Along(p) < -0.3 * nm;
        if (!OnFinal(route[^1])) return;                       // a curved final (LGA's RNAV X): leave it as published
        var k = route.Count - 1;
        while (k > 0 && OnFinal(route[k - 1])) k--;
        if (k == 0) return;
        var joinNm = -rwy.Along(route[k]) / nm;
        var inc = route[k] - route[k - 1];
        if (inc.Length < 1) return;
        var angle = Math.Abs(Geo2.Diff(inc.Bearing, rwy.Heading));
        // A short final joined from the side by design (LGA's RNAV Y 31 at MANLL, 4 nm out) is the procedure: keep it.
        if (joinNm < 6) return;
        if (angle <= 35 && !(joinNm > 11.5 && angle > 15)) return;
        // Keep the route up to where it's still out on its own (not yet in the hook beyond the base turn).
        var m = k - 1;
        while (m > 0)
        {
            var a = rwy.Along(route[m]); var o = Math.Abs(rwy.Offset(route[m]));
            if (!(a < -11 * nm && o < 7 * nm) && o >= 1 * nm) break;
            m--;
        }
        var vec = Vectors(route[m], rwy, shape);
        // No zigzag: a route that cuts in towards the final just before (the keep-clear point beside the airport, or a
        // fix inside the downwind) and would then be sent back out to the downwind starts its vectors from the point
        // before instead (MCO GRNCH5 for 36L: DORII → a point 1 nm inside the downwind → straight back out to it).
        while (m > 0 && vec.Count > 0)
        {
            var o0 = Math.Abs(rwy.Offset(route[m]));
            if (!(Math.Abs(rwy.Offset(vec[0])) > o0 + 0.5 * nm && Math.Abs(rwy.Offset(route[m - 1])) > o0 + 0.3 * nm)) break;
            m--;
            vec = Vectors(route[m], rwy, shape);
        }
        var tail = new List<(V2 p, double kt)>();
        for (var i = k; i < route.Count; i++)
            if (-rwy.Along(route[i]) < JoinNm * nm - 300) tail.Add((route[i], i < speeds.Count ? speeds[i] : 0));
        var newRoute = route.Take(m + 1).Concat(vec).Concat(tail.Select(t => t.p)).ToList();
        var newSpeeds = speeds.Take(Math.Min(m + 1, speeds.Count)).ToList();
        while (newSpeeds.Count < m + 1) newSpeeds.Add(0);
        newSpeeds.AddRange(vec.Select(_ => 0.0));
        newSpeeds.AddRange(tail.Select(t => t.kt));
        route.Clear(); route.AddRange(newRoute);
        speeds.Clear(); speeds.AddRange(newSpeeds);
    }

    private double ArrivalSpeed(Flight f, double d)
    {
        // Typical controller speeds (250 → 210 → 180 → 170 to a 5-mile final), then the aircraft slows to its
        // approach speed on its own: no speed is assigned inside 5 miles (7110.65 5-7-2).
        var t = PlannedSpeed(f, d);
        if (f.WentAround) t = Math.Min(t, 200);
        // Published speed limits on the STAR and approach, and 250 knots below 10,000 ft (14 CFR 91.117(a)).
        t = Math.Min(t, ProcedureLimit(f, false));
        if (f.AltFt < 11500) t = Math.Min(t, 250);   // slowing for 250 kt by 10,000 ft
        // Asked to keep its speed up to a 5-mile final for the one behind ("maintain 170 knots to a 5-mile final"), a
        // controller's way to open a small gap rather than break the one behind off.
        if (f.KeepSpeedTo5 && d > 5) t = Math.Max(t, Math.Min(Math.Max(170, f.P.Vapp + 20), f.Ias + 1));
        // In trail on the same STAR, slowed for the one ahead.
        if (!double.IsNaN(f.TrailKt) && Time < f.TrailUntil && d > 8) t = Math.Min(t, f.TrailKt);
        if (!double.IsNaN(f.BoostKt) && Time < f.BoostUntil && d > 8 && (double.IsNaN(f.TrailKt) || Time >= f.TrailUntil)) t = Math.Max(t, Math.Min(f.BoostKt, f.AltFt < 11500 ? 250 : f.BoostKt));
        // Kept ahead of a pilot (the shared picture): only given when it has room in front of it, so it wins over the in-trail one.
        if (!double.IsNaN(f.UserBoostKt) && Time < f.UserBoostUntil && d > 8) t = Math.Max(t, Math.Min(f.UserBoostKt, f.AltFt < 11500 ? 250 : f.UserBoostKt));
        // Above the crossover, its Mach (user, 15 Dec: 280–300 kt indicated at FL370 is M.85–.91).
        t = Math.Min(t, IasCap(f));
        return Math.Max(t, f.P.Vapp);
    }

    /// <summary>
    /// The fastest indicated speed it flies at its height: its normal cruise Mach above the crossover (where that Mach
    /// is less than the indicated speed) — the type's maximum Mach, a little under, while sped up for spacing (user,
    /// 15 Dec, KLAX–KEWR: AMX410 (737 MAX 8) at 624 kt and JBU1506 (A320) at 621 kt over the ground at FL350–370 —
    /// LAIA held 280–300 kt indicated all the way up; "I have to question if they are going beyond the rated speed of
    /// their aircraft"). Turboprops have no Mach limit here (their indicated speeds keep them well under).
    /// </summary>
    private double IasCap(Flight f, bool max = false)
    {
        if (f.P.CruiseMach <= 0 || f.OnGround) return 999;
        var boosted = !double.IsNaN(f.BoostKt) && Time < f.BoostUntil || !double.IsNaN(f.UserBoostKt) && Time < f.UserBoostUntil;
        var m = max || boosted ? f.P.MaxMach - 0.01 : f.P.CruiseMach;
        return Wind.CasFromMach(m, Math.Max(0, f.AltFt));
    }

    /// <summary>
    /// The planned speed at a distance from the runway: typical controller speeds, and never faster than the
    /// aircraft can still slow from in time — approach speed + 10 kt per nm beyond 3 nm (FSF / Airbus: about 10 kt
    /// per nm on the glidepath, stable by 1,000 ft about 3 nm out). "170 to a 5-mile final" only fits jets whose
    /// approach speed is 150 kt or more.
    /// </summary>
    private double PlannedSpeed(Flight f, double d, bool nominal = false)
    {
        // Descent speed above 10,000 ft (about 280 kt for jets), slowing to 250 kt on the level piece at 10,000 ft.
        var high = f.Rwy is not null && d > D10(f.Rwy) + 4;
        double t = high ? (f.P.Family == "turboprop" ? 230 : 280) : d > 20 ? 250 : d > 12 ? 210 : d > 7 ? 180 : d > 5 ? 170 : f.P.Vapp;
        // Real traffic's speed here (user, 10 Dec: "can we also incorporate avg speed data from ADS-B data too?"): the
        // median indicated speed of the real arrivals to this runway with this many track miles to go (ground speed
        // over many days, so the winds average out, turned into indicated for the height they flew). Jets only, within
        // 30 kt of the standard speed; the rules (250 below 10,000, published limits) and the spacing still win below.
        if (f.Rwy is { } rr && f.P.Family != "turboprop" && d > 12 && RealIasBand(rr, d) is { } band)
            t = Math.Clamp(band.p50, t - 30, high ? t + 20 : Math.Min(250, t + 30));
        // The learned way (Release 4b): below 10,000 ft, the speed real controllers have this kind of aircraft fly at
        // this distance to go when nothing's in the way — within 40 kt of the standard steps, never over 250 kt.
        if (!high && Atc is { } atc && d >= AtcModel.NomFrom)
        {
            var ls = atc.NominalIas(AtcAirport, AtcModel.Class(f.P), d);
            if (!double.IsNaN(ls)) t = Math.Clamp(ls, Math.Max(f.P.Vapp, t - 40), Math.Min(250, t + 40));
        }
        // Losing time for its slot (arrival manager): slower in the cruise and descent and 210 kt below 10,000 ft until
        // 20 nm — the controller's speed control far out (7110.65 5-7) instead of a hold.
        // The reduction is graded (5-kt steps, as much as the delay needs), never below 240 kt high / 210 kt low for
        // jets (200 / 180 for turboprops).
        if (f.SlowDv > 0 && !nominal && d > 20)
        {
            var tp = f.P.Family == "turboprop";
            // Learned: where along the way real controllers take the speed off (more of it far out, or close in),
            // for this much delay — the same floors.
            var dv = f.SlowDv * SlowShare(f, d);
            // Never slower than a controller may assign (user, 24 Dec: "slowing to 200 kts this high is not realistic" —
            // 7110.65 5-7-2: jets at or above 10,000 ft not below 250 kt, below it not below 210, 170 only within 20 nm)
            // nor than the slowest real arrivals here (their 10th percentile, where ADS-B has them): any delay left over is
            // taken by a longer way in, vectors or a hold, not by flying slower.
            var unslowed = t;
            // (The real floor above 10,000 ft only for now: below it, applied too, the CI rushes broke two off — the delay it
            // can no longer take by speed there isn't yet taken by vectors far enough out.)
            var realFloor = high && f.Rwy is { } rf && RealIasBand(rf, d) is { } rb ? Math.Min(rb.p10, unslowed) : 0;
            t = high ? Math.Max(Math.Max(tp ? 200 : f.AltFt < 28000 ? 250 : 240, realFloor), t - dv) : Math.Max(Math.Max(tp ? 180 : 210, realFloor), Math.Min(t, (Atc is null ? 250 : t) - dv));
        }
        if (f.P.Family == "turboprop" && d <= 20) t = Math.Min(t, d > 5 ? 170 : f.P.Vapp);
        if (d < 12) t = Math.Min(t, f.P.Vapp + 10 * Math.Max(0, d - 3));
        return Math.Max(t, f.P.Vapp);
    }

    private AirportProfile? _iasFor;
    private readonly Dictionary<string, SortedDictionary<int, List<double>>> _ias = new();
    /// <summary>
    /// The real arrivals' indicated speed with <paramref name="toGoNm"/> track miles to go to this runway: the middle half
    /// and the median (ten or more needed in the 2-nm band). From the learned tracks: ground speed between points (their
    /// seconds to landing), over many days and winds, made indicated for the height flown (2% per 1,000 ft).
    /// </summary>
    internal (double p25, double p50, double p75, int n, double p10)? RealIasBand(RunwayEnd rwy, double toGoNm)
    {
        if (Learned is not { Samples.Count: > 0 } prof) return null;
        Dictionary<string, SortedDictionary<int, List<double>>> map;
        lock (_ias)
        {
            if (!ReferenceEquals(_iasFor, prof)) { _ias.Clear(); _iasFor = prof; }
            if (!_ias.TryGetValue(rwy.Ident, out var bands))
            {
                bands = new();
                foreach (var smp in prof.Samples)
                {
                    if (smp.Kind != "arrival" || smp.Runway != rwy.Ident || smp.Points.Count < 3) continue;
                    var pts = smp.Points.Where(q => q.Length >= 4).ToList();
                    var toGo = 0.0;
                    for (var i = pts.Count - 1; i > 0; i--)
                    {
                        var a = pts[i - 1]; var b = pts[i];
                        var dNm = Geo2.DistanceNm(a[0], a[1], b[0], b[1]);
                        var dt = Math.Abs(a[3] - b[3]);
                        toGo += dNm;
                        if (dt < 5 || dNm < 0.2) continue;
                        var gs = dNm / dt * 3600;
                        var alt = (a[2] + b[2]) / 2;
                        if (gs < 100 || gs > 650 || alt <= 0) continue;
                        var ias = Wind.Cas(gs, alt);
                        var key = (int)(toGo / 2);
                        if (!bands.TryGetValue(key, out var l)) bands[key] = l = new();
                        l.Add(ias);
                    }
                }
                foreach (var l in bands.Values) l.Sort();
                _ias[rwy.Ident] = bands;
            }
            map = _ias;
        }
        if (!map[rwy.Ident].TryGetValue((int)(toGoNm / 2), out var v) || v.Count < 10) return null;
        return (v[v.Count / 4], v[v.Count / 2], v[v.Count * 3 / 4], v.Count, v[v.Count / 10]);
    }

    /// <summary>Predicted seconds until this arrival crosses the threshold, flying its planned speeds (and the wind on final).</summary>
    private double EtaToThreshold(Flight f, double dth, bool nominal = false, double[]? marks = null, double[]? at = null)
    {
        if (dth <= 0) return 0;
        var hw = f.Rwy is null ? 0 : Wind.Headwind(f.Rwy.Heading);
        double t = 0;
        const double step = 0.25;
        var mk = 0;
        var real = AirCoreEtaSpeeds(f, nominal);
        for (var d = dth; d > 0; d -= step)
        {
            // Times at points on the way (marks: distances to the threshold, largest first).
            while (marks is not null && mk < marks.Length && marks[mk] >= d - 1e-9) { at![mk] = t; mk++; }
            var v = PlannedSpeed(f, d, nominal);
            // The published speed limits along the way (a STAR's "max 230", the approach's 210 at the IAF): flown by
            // the flight model, so counted here — speed is assigned only for what the procedure doesn't already do.
            if (f.SpeedLimits.Count > 0 && f.Path is not null) v = Math.Max(f.P.Vapp, Math.Min(v, ProcedureLimitAt(f, f.ThrS - d * Geo2.MPerNm, false)));
            if (d > dth - 1.5 && !nominal) v = Math.Min(v, Math.Max(f.Ias, f.P.Vapp));      // it can't be faster than it is now right away
            if (f.WentAround) v = Math.Min(v, 200);
            var alt = Profile(f.Rwy!, d);
            if (f.CruiseFt > 0) alt = Math.Min(alt, f.CruiseFt);
            // Its Mach above the crossover, as it's flown (user, 16 Dec — predictions at 280 kt indicated high up, flown at
            // M.75–.77): at the height the profile has it there, never above where it is now.
            if (f.P.CruiseMach > 0) v = Math.Min(v, Wind.CasFromMach(f.P.CruiseMach, Math.Max(0, Math.Min(alt, f.AltFt))));
            double gs;
            if (Aloft is not null && f.Path is { } fp && f.Rwy is not null)
            {
                // In the wind at the altitude it'll be there, along the way it'll be going there.
                var dir = d < 0.3 ? f.Rwy.Heading : fp.At(Math.Clamp(f.ThrS - d * Geo2.MPerNm, 0, fp.Length)).dir;
                gs = WindAt(alt).Solve(dir, Wind.Tas(v, alt)).groundSpeed;
            }
            else gs = Wind.Tas(v, alt) - (d < 15 ? hw : hw * 0.5);
            // As it's flown (AirCoreSpeed): the real speed there, or what the procedure and its own slowing down allow when that's less, never
            // under the band's slowest (30 Dec: the real speed alone had them landing 17–20 s late, ten minutes out).
            if (real is not null && d > 8 && real(d) is var (rg, rlo) && !double.IsNaN(rg)) gs = Math.Max(rlo, Math.Min(gs, rg));
            t += Math.Min(step, d) / Math.Max(60, gs) * 3600;
        }
        while (marks is not null && mk < marks.Length) { at![mk] = t; mk++; }
        return t;
    }

    /// <summary>
    /// The gap needed at the threshold behind the leader (seconds): the wake or radar spacing at this aircraft's
    /// final approach groundspeed, or the leader's runway occupancy (about 50 s to land and turn off) plus a margin,
    /// whichever is larger; more when departures are waiting to go between the arrivals.
    /// </summary>
    /// <summary>
    /// The gap a departure needs between two arrivals on its runway: the first one off the runway (occupancy) — the
    /// departure lining up and waiting behind it as it rolls out, where the tower has runway safety logic and the
    /// weather is fair (3-9-4), else lining up after it (about 45 s) — then the roll until it's airborne and 6,000 ft
    /// down the runway (about 40 s for a jet, 3-10-3), and 10 s to spare: about 110 s (4 nm at 140 kt), or 150 s.
    /// </summary>
    /// <summary>Departures waiting to go across arrivals on another runway: the window planned for each (from, to — when
    /// arrivals to a runway crossing its own don't land), by callsign.</summary>
    private readonly Dictionary<string, (double t0, double t1, RunwayEnd? depRwy)> _xWin = new();
    /// <summary>The user held at a runway by a crossing runway's arrivals: since when (and last seen so), which runway.</summary>
    private (double since, RunwayEnd rwy)? _userXWait;
    private double _userXWaitSeen;

    /// <summary>
    /// A departure held (holding short first in line, or lined up) more than a minute only by arrivals to a runway that
    /// crosses its own gets a gap planned in those arrivals two and a half minutes ahead: from when the arrival before
    /// it has rolled through the intersection to when it has rolled through it itself (its roll, 25 s to spare, and
    /// lining up if it's still holding short). Dropped once it's rolling, or a minute after the window.
    /// </summary>
    private void UpdateCrossWindows()
    {
        foreach (var k in _xWin.Keys.ToList())
        {
            if (k == "you") { if (Time > _xWin[k].t1 + 60) _xWin.Remove(k); continue; }
            var d = Flights.FirstOrDefault(o => o.Callsign == k && !o.Done);
            if (d is null || d.Phase is not ("holding short" or "lined up" or "lining up") || Time > _xWin[k].t1 + 60) _xWin.Remove(k);
        }
        // The user too: held at a runway by a crossing runway's arrivals for a minute.
        if (_userXWait is { } uw && Time - uw.since > 60 && !_xWin.ContainsKey("you") && !_xWin.Values.Any(w => w.depRwy?.Runway == uw.rwy.Runway))
        {
            var t0u = Time + 150;
            _xWin["you"] = (t0u, t0u + 30 + 45 + 25 + 35, uw.rwy);
            Log($"Your departure from {uw.rwy.Ident}: a gap planned in the arrivals to the crossing runway in 2.5 min");
        }
        if (_userXWait is not null && Time - _userXWaitSeen > 10) _userXWait = null;   // the window itself stays until it's past
        foreach (var d in Flights)
        {
            if (d.Kind != "departure" || d.Done || d.Rwy is not { } dr || _xWin.ContainsKey(d.Callsign) || _xWin.Values.Any(w => w.depRwy?.Runway == dr.Runway)) continue;
            var held = d.Phase == "lined up" ? Time - d.PhaseTime > 40 && !CrossingRunwayClearForTakeoff(d)
                     : d.Phase == "holding short" && Time - d.PhaseTime > 60 && d.HoldWhy?.Contains("crossing runway") == true;
            if (!held) continue;
            var tPass = 0.0;
            foreach (var e in Apt.Ends)
                if (e.Runway != dr.Runway && Crossing(dr, e) is { } x) tPass = Math.Max(tPass, RollTime(d, Math.Max(0, x.alongA - dr.Along(d.Pos))));
            var t0 = Time + 150;
            var t1 = t0 + 30 + tPass + 25 + (d.Phase == "holding short" ? 35 : 5);
            _xWin[d.Callsign] = (t0, t1, dr);
            Log($"{d.Callsign}: waiting to depart {dr.Ident} across the arrivals to a crossing runway — a gap planned in them in 2.5 min ({t1 - t0:0} s)");
        }
    }

    private double DepartureGap(double occupancy) => SafetyLogic && !LowWeather ? Math.Max(occupancy, 45) + 40 + 10 : occupancy + 45 + 40 + 10;

    /// <summary>Departures for this runway still to go: taxiing, waiting at it, or due off the gate within 20 minutes.</summary>
    private int PendingDepartures(int runway) => Flights.Count(o => o.Kind == "departure" && !o.Done && o.OnGround && o.Rwy is not null && o.Rwy.Runway == runway
        && (!(o.Phase is "parked" or "boarding" or "at gate") || (!double.IsNaN(o.ReadyAt) && o.ReadyAt - Time < 1200)));

    /// <summary>
    /// How much of the speed reduction is taken at this distance to go (Release 4b): the learned controller's slowing
    /// at each nm from 20 to 45 out, for the delay this arrival has, against its slowing at 30 nm (0.5–1.5); 1 without
    /// the learned way.
    /// </summary>
    private double SlowShare(Flight f, double d)
    {
        if (Atc is not { } atc) return 1;
        var lose = Math.Round(Math.Max(30, f.Delay) / 30) * 30;
        if (f.AtcSlowShape is null || f.AtcSlowShapeFor != lose)
        {
            var cls = AtcModel.Class(f.P);
            var sh = new double[26];
            double Cut(int nm) => 1 - atc.SpeedRatio(AtcAirport, cls, nm, f.Rwy is null ? 10000 : Math.Min(Profile(f.Rwy, nm), 18000) - f.Rwy.ElevationFt, lose, Flights.Count(o => o.Kind == "arrival" && !o.Done));
            var refCut = Cut(30);
            for (var k = 0; k < sh.Length; k++) sh[k] = refCut <= 0.01 ? 1 : Math.Clamp(Cut(20 + k) / refCut, 0.5, 1.5);
            f.AtcSlowShape = sh; f.AtcSlowShapeFor = lose;
        }
        return f.AtcSlowShape[Math.Clamp((int)Math.Round(d - 20), 0, f.AtcSlowShape.Length - 1)];
    }

    /// <summary>
    /// The learned landing order (Release 4b): seconds added to (or taken from) an arrival's own landing time when the
    /// order is set, the way real controllers order arrivals level with each other — from where it is (distance to go,
    /// height, speed, the side it comes from, how far off the final's line) and what it is. Between −4 and +4 minutes;
    /// 0 without the learned way.
    /// </summary>
    private double LearnedOrderOffset(Flight f, int load)
    {
        if (Atc is not { } atc || f.Rwy is not { } r || f.Path is null) return 0;
        var nm = Geo2.MPerNm;
        var dtg = (f.ThrS - f.S) / nm;
        if (dtg > 60) return 0;
        var side = Geo2.Diff(r.Heading + 180, (f.Pos - r.Threshold).Bearing) * Math.PI / 180;
        return atc.OrderOffset(AtcAirport, AtcModel.Class(f.P), dtg, f.AltFt - r.ElevationFt, f.Gs, Math.Sin(side), Math.Cos(side), r.Offset(f.Pos) / nm, load);
    }

    private double ThresholdGapNeeded(Flight leader, Flight f, bool forDepartures = true)
    {
        var gs = Math.Max(90, f.P.Vapp - WindAt(f.Rwy!.ElevationFt + 1000).Headwind(f.Rwy.Heading));
        var wake = Cwt.MilesBehind(leader.Wake, f.Wake) / gs * 3600;
        var occupancy = Math.Max(RunwayOccupancy(f.Rwy!, leader.P), _rotSeen.GetValueOrDefault(f.Rwy!)) + 10;
        var deps = DepRwys.Count > 0 ? DepRwys : DepRwy is null ? new List<RunwayEnd>() : new() { DepRwy };
        var mixed = deps.Count == 0 || deps.Any(d => d.Runway == f.Rwy.Runway);
        var crossing = deps.Any(d => Crossing(f.Rwy, d) is not null);
        // Room for a departure between arrivals only when one is waiting for, or due at, this runway (or one that
        // crosses it) — not because some other runway has a queue.
        var mine = forDepartures && mixed && DeparturesFor(r => r == f.Rwy.Runway);
        var cross = forDepartures && !mine && crossing && DeparturesFor(r => deps.Any(d => d.Runway == r && Crossing(f.Rwy, d) is not null));
        var need = mine ? Math.Max(Math.Max(wake, occupancy) + 10, DepartureGap(occupancy)) : Math.Max(wake, occupancy) + 10 + (cross ? 30 : 0);
        // Aircraft waiting to cross this runway for more than a minute and a half get a gap made for them, as controllers
        // do (13 Dec: with landings every two minutes, a crosser could wait through four of them while each landing's
        // roll-out took the room).
        if (CrossersWaiting(f.Rwy.Runway).Where(c => !double.IsNaN(c.st.WaitSince) && Time - c.st.WaitSince > 90).ToList() is { Count: > 0 } cw)
        {
            need = Math.Max(need, occupancy + cw.Max(c => CrossSec(c.f, c.st)) + 60);
        }
        if (UserCrossRunway == f.Rwy.Runway && Time - UserCrossSince > 90) need = Math.Max(need, occupancy + UserCrossSec + 60);
        // A departure that has held short four minutes or more gets a gap made for it — with room for anyone waiting to
        // cross as well, so the two don't take turns one per gap (CI, 26 Dec: DAL501 held short over ten minutes).
        if (forDepartures && mixed && Flights.Any(o => o.Kind == "departure" && !o.Done && o.Phase == "holding short" && o.Rwy?.Runway == f.Rwy.Runway && Time - o.PhaseTime > 240))
            need = Math.Max(need, DepartureGap(occupancy) + 30 + CrossersWaiting(f.Rwy.Runway).Select(c => CrossSec(c.f, c.st)).DefaultIfEmpty(0).Max());
        // The gap real controllers leave behind this kind of leader when the queue is pressed (Release 4b) — more than
        // the minimums only, and at most a minute more.
        if (Atc is { } atc && leader != UserArr && f != UserArr)
        {
            var lg = atc.TargetGap(AtcAirport, AtcModel.Class(leader.P), AtcModel.Class(f.P));
            if (!double.IsNaN(lg)) need = Math.Max(need, Math.Min(lg, need + 60));
        }
        // The human gets a generous gap behind the traffic they follow (about 10–12 nm). Behind the human, the usual
        // spacing with 20 s more, for an approach LAIA can't predict as well (user, 7 Dec, KMSP: UAL2298 was broken off
        // 3.7 nm behind him on final, "57 s short" of the 10–12 nm, where slowing down would have kept it about 3 nm
        // behind — "if it just slowed down, i think it would have been in the sequence just fine").
        if (f == UserArr) return Math.Max(need, UserSideGapSec);
        // And never planned closer than 4 nm behind the user at its approach speed (user, 13 Dec, KORD–KSEA: QXE2016 was
        // vectored to 2.5 nm behind him).
        if (leader == UserArr) return Math.Max(need + 20 + _userSlowSlack - _userFasterSlack, 4.0 / gs * 3600);
        return need;
    }

    /// <summary>
    /// Breaking off an approach early (5–12 nm out) when the gap at the threshold is predicted to be too small and
    /// speed can no longer fix it (no speed adjustments inside 5 nm, 7110.65 5-7-2): a turn away from final at the
    /// same altitude, then vectors back around — calmer and more realistic than a go-around at half a mile.
    /// </summary>
    private double _lastBreakoffAt = -999, _lastBreakoffSide;
    /// <summary>
    /// A real turn at the start of a new path (user, 19 Nov, UAL415: "a sharp turn that's not even possible"): a path
    /// built from the aircraft's position straight to a point off its heading made it swing round on the spot. Now the
    /// path starts with the arc it can fly — its speed's radius at 25° of bank, in 10° steps — from its heading until it
    /// points at the next point far enough beyond the turn; points it can no longer reach are dropped. Returns the full
    /// list (p first) and how many points were added in front of <paramref name="rest"/>'s first kept one.
    /// </summary>
    private (List<V2> pts, int added, int dropped) WithTurn(V2 p, double dir, List<V2> rest, double ias, double altFt)
    {
        var v = Wind.Tas(Math.Max(ias, 140), altFt) * Kt;
        // Drawn at 22° of bank, a little wider than the 25° it can fly: rolling in and the wind need the margin (2 Dec, CI:
        // DAL515's turn round after a break-off, drawn at exactly what it could bank, flown a mile wide).
        var r = Math.Max(1200, v * v / (G * Math.Tan(22 * Math.PI / 180)));
        var res = new List<V2> { p };
        var drop = 0;
        // A point inside the circle it turns on can't be pointed at: go on to the next.
        bool Inside(V2 t) { var tn = Geo2.Diff(dir, (t - p).Bearing); var c = p + V2.FromBearing(dir + (tn >= 0 ? 90 : -90), r); return (t - c).Length < 1.1 * r || (t - p).Length < 0.5 * r; }
        while (drop < rest.Count - 1 && Inside(rest[drop])) drop++;
        var target = rest[drop];
        var turn = Geo2.Diff(dir, (target - p).Bearing);       // + clockwise (right)
        if (Math.Abs(turn) > 2)
        {
            var h = dir; var q = p;
            for (var k = 0; k < 80; k++)
            {
                var left = Geo2.Diff(h, (target - q).Bearing);
                if (Math.Abs(left) <= 2) break;
                var step = Math.Sign(turn) * Math.Min(5, Math.Abs(left));
                q += V2.FromBearing(h + step / 2, r * Math.Abs(step) * Math.PI / 180); h += step;
                res.Add(q);
            }
        }
        var added = res.Count - 1;
        for (var i = drop; i < rest.Count; i++) res.Add(rest[i]);
        return (res, added, drop);
    }

    /// <summary>
    /// Close in, short of room behind the one ahead: another landing runway whose final it's nearer to than its own,
    /// where it lands sooner than it can on its own runway (30 s or more) — vectored straight there instead of being
    /// vectored off or broken off. Re-sequenced on that runway behind the arrivals nearer to it.
    /// </summary>
    /// <summary>The landing-time predictions worked out again at once, for a new runway or path. The sequence pass runs
    /// straight after a runway change, and with the old runway's time it put the arrival in the wrong place on the new
    /// runway's order (offline rush, 20 Nov: DAL602 moved to 27R went around behind DAL600).</summary>
    private void RefreshEta(Flight f)
    {
        if (f.Path is null || f.Rwy is null) return;
        var dth = (f.ThrS - f.S) / Geo2.MPerNm;
        f.EtaAt = Time;
        f.EtaSec = EtaToThreshold(f, dth);
        f.EtaNominal = Time + (f.Slowed || (f.AirCore && f.AirCoreScale != 1) ? EtaToThreshold(f, dth, nominal: true) : f.EtaSec);
    }

    private bool OtherRunway(Flight f, double shortSec, string why)
    {
        // Not once it's in the landing sequence (user, 10 Dec, BGR–ORD: SKW6271 moved to 28C "128 s sooner" after being broken off 15 nm out).
        // And the planner's limits (user, 14 Dec): its one change, outside the sequence zone, never one ahead of the user on
        // the user's runway, and its new way checked against everyone first.
        if (f.Rwy is not { } cur || f.Path is null || f.Test || f == UserArr || f.InSeq || ArrRwys.Count < 2 || Time - f.RwySwitchAt < 300) return false;
        if (f.RwySwitches >= 1 || !OutsideSequenceZone(f) || AheadOfUserOnItsRunway(f)) return false;
        var nm = Geo2.MPerNm;
        var (p, dir, _) = f.Path.At(f.S);
        var dth = (f.ThrS - f.S) / nm;
        var mine = Time + EtaToThreshold(f, dth) + shortSec;
        var kt = Math.Max(170, Math.Min(f.Gs, 250) * 0.85 + f.P.Vapp * 0.15);
        RunwayEnd? best = null; List<V2>? bestPts = null; var bestAt = mine - 30;
        foreach (var r in ArrRwys)
        {
            if (r.Runway == cur.Runway || r.LengthM < f.P.MinRunwayM || RarelyLanded(r)) continue;
            // Nearer that final than its own, and still outside it (not turning back to it).
            if (Math.Abs(r.Offset(p)) >= Math.Abs(cur.Offset(p)) || r.Along(p) > -6 * nm) continue;
            var after = Vectors(p, r, ShapeFor(r, sector: f.FlowSector));
            if (after.Count == 0) continue;
            var pts = WithTurn(p, dir, after, f.Ias, f.AltFt).pts;
            double len = 0; for (var k = 1; k < pts.Count; k++) len += (pts[k] - pts[k - 1]).Length;
            len += (r.Threshold - pts[^1]).Length;
            var at = Time + len / (kt * Kt);
            var slot = EarliestSlot(r.Runway, at, f);
            if (slot - at > 20 || slot >= bestAt) continue;
            if (PlannedMeet(f, pts) is { } nm2 && nm2.Split(" in ")[0] != (PlannedMeet(f)?.Split(" in ")[0] ?? "")) continue;
            best = r; bestPts = pts; bestAt = slot;
        }
        if (best is null || bestPts is null) return false;
        var thrIndex = bestPts.Count;
        bestPts.Add(best.Threshold); bestPts.Add(best.FarEnd);
        f.Rwy = best; f.Fan = null; f.FanKey = null;
        f.Path = AirPath(bestPts, i => i >= thrIndex ? 1 : 200, f.AltFt, from: f);
        f.ThrS = f.Path.PointS[thrIndex];
        f.S = 0;
        f.SpeedLimits.Clear();
        f.AltLimits.Clear(); f.Checks.Clear(); f.Fixes.Clear(); f.FixEtas.Clear();
        RealDescentBand(f, best);
        f.LandingChecked = false; f.StableChecked = false;
        if (f.Phase == "final") f.SetPhase("approach", Time);
        f.Frozen = false; f.Rejoin = true; f.SlowDv = 0; f.EtaAt = -99;
        f.RwySwitchAt = Time; f.LastVector = Time; f.LastTrombone = Time; f.RwySwitches++; f.LeftRunways.Add(cur.Runway);
        RefreshEta(f);
        f.Mgr = "vectored";
        _rwySwitches++;
        var far = bestPts.FirstOrDefault(q => (q - p).Length > 2 * nm, bestPts[^1]);
        var hdg = (far - p).Bearing;
        Log($"{f.Callsign}: runway {best.Ident} instead of {cur.Ident} ({why}): lands about {(mine - bestAt):0} s sooner there — vectors for {best.Ident}, turn {(Geo2.Diff(dir, hdg) < 0 ? "left" : "right")} heading {Geo2.Norm(hdg):000}");
        return true;
    }

    /// <summary>
    /// A neighbouring field's arrival never goes around (user, 16 Dec: "no go around either, but i dont want to see two
    /// plane less than 2nm apart into a neighboring field"): it lands whatever is on the runway; only if it would be under
    /// 2 nm behind the arrival ahead is it quietly removed (the user: "most users will be focused on their own landing").
    /// Returns true when the go-around (or a break-off on the final) is replaced.
    /// </summary>
    private bool NeighbourKeepsLanding(Flight f, string why)
    {
        if (f.Rwy is not { } r || f.Path is null) return false;
        var ahead = Flights.Where(o => o != f && !o.Done && o.Kind == "arrival" && !o.OnGround && o.Rwy?.Runway == r.Runway && o.Path is not null
                && o.ThrS - o.S < f.ThrS - f.S && o.Phase != "go-around")
            .OrderByDescending(o => o.ThrS - o.S).FirstOrDefault();
        var gap = ahead is null ? double.PositiveInfinity : (ahead.Pos - f.Pos).Length / Geo2.MPerNm;
        if (gap < 2)
        {
            f.Done = true;
            Log($"{f.Callsign}: removed on the final to {r.Ident} — {gap:0.0} nm behind {ahead!.Callsign} (a neighbouring field: no go-arounds; under 2 nm it's taken away) [{why}]");
        }
        else Log($"{f.Callsign}: lands on {r.Ident} instead of going around (a neighbouring field: runway occupancy and stability aren't checked) [{why}]");
        return true;
    }

    private void BreakOff(Flight f, string why)
    {
        var rwy = f.Rwy!;
        // A neighbouring field: break-offs only before the final (outside 10 nm); on it, it lands (or, under 2 nm behind
        // the one ahead, is removed).
        if (RunwayOnly && !f.Test && f.Path is not null && -rwy.Along(f.Path.At(f.S).p) < 10 * Geo2.MPerNm && NeighbourKeepsLanding(f, why)) return;
        if (RealBreakOff(f, rwy, why)) return;
        var (p, dir, _) = f.Path!.At(f.S);
        var nm = Geo2.MPerNm;
        var left = new V2(-rwy.Dir.Y, rwy.Dir.X);
        var side = rwy.Offset(p) >= 0 ? 1.0 : -1.0;              // break off to the side it's already on
        // Never across another final in use (user, 14 Dec, KATL: DAL3195, DAL2026, SWA4717 broken off left onto 149–169°,
        // across 27L's and 28's finals): to the side with no parallel final; with finals on both sides (a middle runway),
        // a go-around — straight ahead, climbing, turning once clear.
        // A final lies in the way when its centreline is between where it is now and 5 nm further out that side (one it
        // is already beyond isn't crossed — CI, 14 Dec: DAL615, 3.2 nm out on the far side of 27R's final, was sent back
        // across both finals).
        var offP = rwy.Offset(p);
        bool FinalOn(double sd) => ArrRwys.Any(o => o.Runway != rwy.Runway && Math.Abs(Geo2.Diff(o.Heading, rwy.Heading)) < 10
            && rwy.Offset(o.Threshold) is var oo && (sd > 0 ? oo > offP && oo < offP + 5.5 * nm : oo < offP && oo > offP - 5.5 * nm));
        if (FinalOn(side))
        {
            // Inside 15 nm: straight ahead and climbing, like a go-around — a circuit on the far side of its own final
            // crossed its earlier way in at the same height (CI, 14 Dec: DAL613). Further out, the side with no final.
            if (-rwy.Along(p) < 15 * nm) { GoAround(f, why + (FinalOn(-side) ? " — finals on both sides" : $" — {(side > 0 ? "left" : "right")} is another final") + ", so straight ahead"); return; }
            if (!FinalOn(-side)) side = -side;
        }
        // A second break-off soon after another on the same side goes wider and further out, not to the same spot.
        var wide = Time - _lastBreakoffAt < 120 && _lastBreakoffSide == side;
        _lastBreakoffAt = Time; _lastBreakoffSide = side;
        // Out at about right angles to the final (a controller's "turn right heading 360" off a 270 final), not back
        // the way it came: the way round to the final again is then one circuit, about 360° in all.
        // 5 nm out to the side (4 until 13 Dec: the base between a 4 nm downwind and the intercept was too short for its
        // two turns at circuit speed — SWA1366 flew a mile wide of it in the offline KPIT case).
        var outPt = p + left * (side * (wide ? 7 : 5) * nm) - rwy.Dir * ((wide ? 3 : 1) * nm);
        var heading = (outPt - p).Bearing;
        _breakoffs++; f.BreakOffs++; f.Mgr = "vectored around"; f.Frozen = false; f.Rejoin = true;   // re-sequenced behind those nearer in
        Log($"{f.Callsign}: breaking off the approach for spacing ({why}): turn {(V2.Cross(V2.FromBearing(dir), outPt - p) > 0 ? "left" : "right")} heading {heading:000}, vectors back around");
        f.LastOrbit = Time; f.LastVector = Time; f.LastTrombone = Time;   // nothing else for it straight away
        // A real turn out to the break-off point, then another from there onto the vectors back round (the corner at
        // the point itself was too tight to fly: 12°/s in the offline check).
        var first = WithTurn(p, dir, new List<V2> { outPt }, f.Ias, f.AltFt).pts;
        var dirOut = first.Count >= 2 ? (first[^1] - first[^2]).Bearing : (outPt - p).Bearing;
        // Back round to the final well behind where it broke off — a circuit out to a base 5 nm further out and an
        // intercept 3 nm further out, not straight back to the spot it left (28 Nov: break-offs 10 nm out turned back
        // onto the final at 10 nm, crossing their own track).
        var sh0 = ShapeFor(rwy, sector: f.FlowSector);
        var outNm = -rwy.Along(p) / Geo2.MPerNm;
        // Its turns at the speed it's flying, not less (2 Dec, CI: DAL515's turn round drawn for 200 kt, flown faster, a
        // mile wide).
        // And at least 230 kt (13 Dec, CI: SWA1366 broken off at 170 kt flew its circuit faster than the 200 kt its turns
        // were drawn for, and a mile wide of the base turn — 20 nm out it flies up to 250).
        var kB = Math.Max(230, f.Ias);
        // Back into the first gap big enough (user, 8 Dec: "option A" — KBOS: UAL1598, broken off, was brought back just
        // 29 s ahead of DAL2570, which then had to break off too): the circuit's base pushed out 0, 3, 6 … 15 nm further
        // until it lands where the runway's timeline has room for it; failing that, the widest.
        // The rejoin (user, 9 Dec, KSFO: UAL195 came back round in front of UAL638, which broke off too, then ACA743):
        // each way back round is built, its landing time predicted on that path at the speeds it will fly, and it's
        // checked against every arrival on the runway and on the runways that depend on it (close parallels, crossing
        // runways) — the ones behind as well as ahead. The first that fits a real gap is flown; ways back that leave where
        // real arrivals fly (the real-data cone) aren't used. When none fits, the one that waits least: it's put behind
        // those close in, and the arrivals further out make the room with speed.
        List<V2> pts = first;
        var joinB = Math.Max(sh0.JoinNm, outNm + 3);
        var cone = ConeFor(rwy);
        (List<V2> pts, double wait, double extra)? fallback = null;
        string? meetNote = null; List<V2>? meetWay = null;
        var fitted = false;
        foreach (var extra in new[] { 0.0, 3, 6, 9, 12, 15 })
        {
            var jB = joinB + extra;
            var shB = sh0 with { JoinNm = jB, BaseNm = Math.Max(sh0.BaseNm, jB + Math.Max(2, sh0.BaseNm - sh0.JoinNm)) };
            var back = Vectors(outPt, rwy, shB);
            var cand = back.Count > 0 ? first.Concat(WithTurn(outPt, dirOut, back, kB, f.AltFt).pts.Skip(1)).ToList() : first;
            if (cone is not null && extra > 0)
            {
                var way = cand.ToList(); way.Add(rwy.Threshold);
                if (cone.Score(way).inside < 0.6) continue;
            }
            // The planned traffic check (user, 10 Dec): a way back round that would meet someone — this airport's
            // departures and arrivals, a neighbouring field's, the whole sky's — within 3 nm and 1,000 ft in the next
            // 4 minutes isn't flown while another is clear.
            if (PlannedMeet(f, cand) is { } bm) { meetNote ??= bm; meetWay ??= cand; continue; }
            var at = PredictLanding(f, cand, rwy);
            var wait = Math.Max(EarliestSlot(rwy.Runway, at, f), DependentWait(f, at)) - at;
            if (fallback is null || wait < fallback.Value.wait - 1) fallback = (cand, wait, extra);
            if (wait <= 15)
            {
                pts = cand; fitted = true;
                if (extra > 0) Log($"{f.Callsign}: back round {extra:0} nm further out, into a gap in the landing order (checked ahead and behind)");
                break;
            }
        }
        if (meetNote is not null) Log($"{f.Callsign}: a way back round passed over — it would meet {meetNote}{(fallback is null ? "; none was clear, so the way round as planned (the separation watch has it)" : "")}");
        if (!fitted && fallback is null && meetWay is not null) pts = meetWay;
        if (!fitted && fallback is { } fb)
        {
            pts = fb.pts;
            Log($"{f.Callsign}: no gap fits on the way back round — {(fb.extra > 0 ? $"{fb.extra:0} nm further out, " : "")}{fb.wait:0} s to find behind those close in; the arrivals further out make room with speed");
        }
        // A corner of the way back round that turns back on itself, flown as a turn at its own radius (2 Dec, CI: DAL515
        // broken off to the north-east, then round 127° onto its base — flown more than a mile wide of the folded corner).
        {
            var vb = Wind.Tas(kB, f.AltFt) * Kt;
            var rb = vb * vb / (G * Math.Tan(25 * Math.PI / 180));
            pts = TurnBacks(pts, pts.Select(_ => rb).ToList()).pts;
        }
        var thrIndex = pts.Count;
        pts.Add(rwy.Threshold);
        pts.Add(rwy.FarEnd);
        f.Path = AirPath(pts, i => i >= thrIndex ? 1 : kB, f.AltFt, from: f);   // its corners at the circuit's speed (13 Dec; was 200)
        f.ThrS = f.Path.PointS[thrIndex];
        f.S = 0;
        f.SpeedLimits.Clear();
        f.AltLimits.Clear(); f.Checks.Clear(); f.Fixes.Clear(); f.FixEtas.Clear();   // vectored: ATC's altitudes now
        RealDescentBand(f, rwy);   // …within the real arrivals' heights
        f.LandingChecked = false;
        f.StableChecked = false;
        if (f.Phase == "final") f.SetPhase("approach", Time);
    }

    /// <summary>When a flight would land flying these points from where it is (its path built, at the speeds it flies).</summary>
    private double PredictLanding(Flight f, List<V2> pts0, RunwayEnd rwy)
    {
        var pts = pts0.ToList(); var thrIndex = pts.Count; pts.Add(rwy.Threshold); pts.Add(rwy.FarEnd);
        var path = AirPath(pts, i => i >= thrIndex ? 1 : 200, f.AltFt, from: f);
        var (op, ot, os) = (f.Path, f.ThrS, f.S);
        var sl = f.SpeedLimits.ToList();
        try
        {
            f.Path = path; f.ThrS = path.PointS[thrIndex]; f.S = 0; f.SpeedLimits.Clear();
            return Time + EtaToThreshold(f, f.ThrS / Geo2.MPerNm);
        }
        finally { f.Path = op; f.ThrS = ot; f.S = os; f.SpeedLimits.Clear(); f.SpeedLimits.AddRange(sl); }
    }

    /// <summary>The earliest landing time at or after <paramref name="at"/> clear of the arrivals on runways that
    /// depend on this one (close parallels, crossing runways), ahead and behind.</summary>
    private double DependentWait(Flight f, double at)
    {
        if (f.Rwy is not { } me) return at;
        var placed = new List<(RunwayEnd end, double slot, Flight f)>();
        foreach (var o in UserArr is { } ua ? Flights.Append(ua) : Flights)
        {
            if (o == f || o.Done || o.OnGround || o.Kind != "arrival" || o.Rwy is not { } oe || oe.Runway == me.Runway || o.Phase == "go-around") continue;
            if (Crossing(me, oe) is null && !CloseParallel(me, oe)) continue;
            var od = (o.ThrS - o.S) / Geo2.MPerNm;
            var tO = o == UserArr ? (double.IsNaN(o.EtaSec) ? double.NaN : Time + o.EtaSec) : Time + EtaToThreshold(o, od);
            if (!double.IsNaN(tO)) placed.Add((oe, tO, o));
        }
        return DependentSlot(f, at, placed);
    }

    internal void GoAround(Flight f, string why)
    {
        if (RunwayOnly && f.Kind == "arrival" && !f.Test && NeighbourKeepsLanding(f, why)) return;
        Log($"{f.Callsign}: going around ({why})");
        var rwy = f.Rwy!;
        f.Frozen = false; f.Rejoin = true;   // re-sequenced behind those nearer in: the arrivals behind no longer space on it
        f.SetPhase("go-around", Time);
        f.WentAround = true;
        f.GoAroundCount++;
        if (FlyRealGoAround(f, rwy)) return;
        var p = f.Pos;
        var climbOut = p + rwy.Dir * (4 * Geo2.MPerNm);
        // A departure rolling or just off this runway (or one crossing ahead): the go-around turns 25° away from where it
        // goes, as the tower would ("turn left heading …"), instead of climbing out straight behind or into it.
        var dep = Flights.Where(o => o != f && !o.Done && o.Kind == "departure" && o.Rwy is { } dr
                && (dr.Runway == rwy.Runway || Crossing(rwy, dr) is not null)
                && (o.Phase is "takeoff roll" or "lined up" || (!o.OnGround && o.AltFt - rwy.ElevationFt < 4000 && (o.Pos - p).Length < 8 * Geo2.MPerNm)))
            .OrderBy(o => (o.Pos - p).Length).FirstOrDefault();
        if (dep is not null)
        {
            // Which side of the go-around's line the departure is or will be (its route 3 nm on).
            var dp = dep.Path is { } dpath ? dpath.At(Math.Min(dpath.Length, dep.S + 3 * Geo2.MPerNm)).p : dep.Pos;
            var side = V2.Cross(rwy.Dir, dp - p);
            var turn = Math.Abs(side) < 300 ? 25 : side > 0 ? 25 : -25;   // V2.Cross > 0: to the left; turn right then
            var hdg = Geo2.Norm(rwy.Heading + turn);
            climbOut = p + rwy.Dir * (0.5 * Geo2.MPerNm) + V2.FromBearing(hdg) * (3.5 * Geo2.MPerNm);
            Log($"{f.Callsign}: go-around turns {(turn > 0 ? "right" : "left")} heading {hdg:000} away from {dep.Callsign} departing");
        }
        var dirNow = f.Path!.At(Math.Clamp(f.S, 0, f.Path.Length)).dir;   // before the path is built again
        void Build(V2 co)
        {
            BuildArrivalPath(f, co);
            // Prepend the current position so the path starts where the aircraft is.
            var pts0 = new List<V2> { p };
            pts0.AddRange(f.Path!.Points);
            var thr0 = pts0.Count - 2;
            f.Path = AirPath(pts0, i => i >= thr0 ? 1 : 180, 3000, from: f, fromDir: dirNow);
            f.ThrS = f.Path.PointS[thr0];
            f.S = 0;
        }
        Build(climbOut);
        // The planned traffic check (user, 10 Dec: "the go-around has to be within the normal traffic patterns of the
        // airport — key in congested areas like NorCal, SoCal and N90"): the climb-out the tower gives — runway heading,
        // as published missed approaches begin — unless it would meet someone (this airport's departures, a neighbouring
        // field's traffic, the whole sky) within 3 nm and 1,000 ft in the next 4 minutes; then 25° either way, the first
        // that's clear.
        if (PlannedMeet(f) is { } gm)
        {
            var fixedIt = false;
            foreach (var turn in new[] { 25.0, -25.0 })
            {
                var hdg = Geo2.Norm(rwy.Heading + turn);
                var co = p + rwy.Dir * (0.5 * Geo2.MPerNm) + V2.FromBearing(hdg) * (3.5 * Geo2.MPerNm);
                Build(co);
                if (PlannedMeet(f) is null) { Log($"{f.Callsign}: go-around turns {(turn > 0 ? "right" : "left")} heading {hdg:000} — straight out it would meet {gm}"); fixedIt = true; break; }
            }
            if (!fixedIt) { Build(climbOut); Log($"{f.Callsign}: go-around straight out — it would meet {gm}, and no 25° turn is clear either (the separation watch has it)"); }
        }
        f.LandingChecked = false;
        f.StableChecked = false;
        f.SpeedLimits.Clear(); // radar vectors back around: no procedure limits
        var pre = f.Path.PointS.Length > 1 ? f.Path.PointS[1] : 0;
        f.AltLimits = f.AltLimits.Select(c => (c.S + pre, c.Min, c.Max)).ToList();
        f.Checks.Clear(); f.Fixes.Clear(); f.FixEtas.Clear();
    }

    /// <summary>A full circle from the current position, then the rest of the route.</summary>
    /// <summary>
    /// Speed control for the sequence (7110.65 5-7): the reduction, in 5-kt steps, that loses the arrival's delay before
    /// 20 nm out — worked out on its own predicted path — and logged when it changes by 10 kt or more, like a
    /// controller's "reduce speed to 250".
    /// </summary>
    /// <summary>Each runway's landing order from the last pass: (slot, flight).</summary>
    private readonly Dictionary<int, List<(double slot, Flight f)>> _timeline = new();

    /// <summary>The earliest slot on a runway at or after a time that keeps the gaps needed to the arrivals either side.</summary>
    private double EarliestSlot(int r, double eta, Flight f)
    {
        if (!_timeline.TryGetValue(r, out var tl) || tl.Count == 0) return eta;
        var list = tl.Where(x => x.f != f && !x.f.Done && !x.f.OnGround).OrderBy(x => x.slot).ToList();
        var t = eta;
        for (var i = 0; i <= list.Count; i++)
        {
            if (i > 0) t = Math.Max(t, list[i - 1].slot + ThresholdGapNeeded(list[i - 1].f, f, forDepartures: false) + 15);
            if (i == list.Count || t + ThresholdGapNeeded(f, list[i].f, forDepartures: false) + 15 <= list[i].slot) return t;
        }
        return t;
    }

    /// <summary>
    /// Planning the runway (user, 18 Nov: "planning runway sequencing"): an arrival still 50 nm or more out with two
    /// minutes or more of delay on its runway moves to another landing runway its STAR serves when that one has a slot
    /// at least 90 s sooner — as the arrival manager balances parallel runways — at most once every 10 minutes.
    /// </summary>
    private double _lastPlan = -999;
    public bool Planner { get; set; } = true;

    /// <summary>
    /// The runway planner. The real split decides (user, 14 Dec, TIST–KATL: "ADSB data is the heavier weighted source of
    /// truth, but give LAIA an out if a runway has room, 1 runway change max, but only when absolutely needed, and not
    /// after entering the sequence zone"). On 0.1.373 the real share was only a capped tie-breaker, with nothing at all
    /// within a quarter of the busiest runway's share (JJEDI4: 28 55 % / 27L 45 % — no weight), and arrivals were swapped
    /// 51 times in 23 minutes for 0–15 s each, emptying 28 in front of the user for 15 minutes and moving DAL1757 onto
    /// 28 right under him. Now, every 30 s:
    /// - an arrival's first runway is the one its stream (STAR, else direction) is furthest behind on against the real
    ///   split — counting the stream's landings in the last hour and the arrivals already on their way — unless another
    ///   runway real traffic from there also uses has room two minutes or more sooner (and isn't past twice its real share);
    /// - after that at most one change, only to save two minutes or more of delay, only on a runway real traffic from
    ///   there uses, only outside the sequence zone (40 nm straight and 8,000 ft above the field — not both inside), never
    ///   an arrival ahead of the user on the user's runway, and only when its new way in is clear of everyone (the user
    ///   included) for the next four minutes.
    /// Without real data for the stream: the least delay, with the same limits.
    /// </summary>
    private readonly Dictionary<(string id, int rwy), double> _rwyNo = new();

    private void PlanRunways()
    {
        // A neighbouring field is there for the look of its traffic (user, 24 Dec, KMIA on the NAS: its runway planning took
        // ~0.5 s a run): its arrivals keep the runway they were given when taken over — the one real traffic is using —
        // with no re-planning.
        if (RunwayOnly) { foreach (var f in Flights) if (f.Kind == "arrival") f.Planned = true; return; }
        if (!Planner || ArrRwys.Count < 2) return;
        var nm = Geo2.MPerNm;
        var arrs = Flights.Where(f => f.Kind == "arrival" && !f.OnGround && !f.Done && f.Rwy is not null && f.Path is not null
            && f.Phase != "go-around" && !double.IsNaN(f.EtaNominal)).ToList();
        if (arrs.Count == 0) return;
        // Planned while 40 nm or more to fly (one taken over closer keeps the runway it was given); after the first plan,
        // changes only outside the sequence zone and never one ahead of the user on the user's runway.
        bool Movable(Flight f) => f != UserArr && !f.Test && f.Phase == "arriving" && (f.ThrS - f.S) / nm >= 40 && (!f.Planned
            || (OutsideSequenceZone(f) && !AheadOfUserOnItsRunway(f) && f.DetourSec <= 0));
        var book = ArrRwys.ToDictionary(r => r.Runway, _ => new List<(double slot, Flight f)>());
        var endOf = ArrRwys.GroupBy(r => r.Runway).ToDictionary(g => g.Key, g => g.First());
        // Close parallels are one runway for the landing order (wake, 7110.65 3-9-6 f): "room" on one is only room if the
        // other is free too (CI, 14 Dec: a rush split 8/8 between 27 and 27R, 300 m apart, came in alternating and two
        // were broken off).
        double Earliest(int r, double eta, Flight f)
        {
            if (!book.ContainsKey(r)) return eta;
            var list = book.Where(kv => kv.Key == r || (endOf.TryGetValue(kv.Key, out var ek) && endOf.TryGetValue(r, out var er) && CloseParallel(ek, er)))
                .SelectMany(kv => kv.Value).OrderBy(x => x.slot).ToList();
            var t = eta;
            for (var i = 0; i <= list.Count; i++)
            {
                if (i > 0) t = Math.Max(t, list[i - 1].slot + ThresholdGapNeeded(list[i - 1].f, f, forDepartures: false) + 15);
                if (i == list.Count || t + ThresholdGapNeeded(f, list[i].f, forDepartures: false) + 15 <= list[i].slot) return t;
            }
            return t;
        }
        void Book(Flight f, int r, double eta) => book[r].Add((Earliest(r, eta, f), f));
        foreach (var f in arrs.Where(x => !Movable(x)).OrderBy(x => x.EtaNominal))
            if (book.ContainsKey(f.Rwy!.Runway)) Book(f, f.Rwy.Runway, f.EtaNominal);
        if (UserArr is { Rwy: { } urw } u && book.ContainsKey(urw.Runway) && !double.IsNaN(u.EtaNominal)) Book(u, urw.Runway, u.EtaNominal);
        var firstPlan = arrs.Where(x => !x.Planned).ToHashSet();
        foreach (var f in arrs) f.Planned = true;
        // Path building is the costly part (user, 16 Dec, NAS Peak at KLAX: runway planning averaged ~600 ms when it showed,
        // up to 1.9 s — each move builds the new way in, and a rejected one builds the old one again). Live, one move per
        // run: the rest wait for the next update (a first plan) or the next run (a change).
        var builds = 0;
        foreach (var f in arrs.Where(Movable).OrderBy(x => x.EtaNominal - x.DetourSec))
        {
            var isFirst = firstPlan.Contains(f);
            f.ReplanFree = false;
            if (!isFirst && f.RwySwitches >= 1) { Book(f, f.Rwy!.Runway, f.EtaNominal); continue; }
            var cur = f.Rwy!;
            var nominal = f.EtaNominal - f.DetourSec;
            var star = f.StarPick?.p;
            var opts = ArrRwys.Where(r => r.LengthM >= f.P.MinRunwayM && (star is null || ServesStar(star, r)) && !RarelyLanded(r)).ToList();
            if (!opts.Contains(cur)) opts.Add(cur);
            var share = RealShare(opts, f);
            double Used(RunwayEnd r) => share is null ? 1 : share.GetValueOrDefault(r.Runway) / Math.Max(1e-6, share.Values.Sum());
            double Delay(RunwayEnd r, out double eta)
            {
                eta = r.Runway == cur.Runway ? f.EtaNominal : nominal + ((f.Pos - r.Threshold).Length - (f.Pos - cur.Threshold).Length) / (220 * Kt);
                return Earliest(r.Runway, Math.Max(eta, nominal), f) - nominal;
            }
            RunwayEnd pick = cur; string why;
            // Room now first, the real split among the runways that have it (user, 15 Dec, NAS Peak at KLAX: DAL2438 and
            // UAL556, side by side on SEAVU2, were both moved to 24R at once because 24R was behind its real share — no
            // room to space them there, they merged and DAL2438 went around; "shouldn't the assessment be what's actually
            // available in our environment weighted higher than the real split?"): a runway has room when the delay its
            // landing slot needs can be taken by speed on the way in (about 2.5 s for each mile to go, at least 30 s).
            var absorb = Math.Max(30, 1.5 * (f.ThrS - f.S) / nm);
            // …and not beside one of its own stream already going there (within 3 nm — side by side, no room to space the two;
            // one in trail further back is the sequence's ordinary work).
            var fKey = StreamKey(f);
            bool Crowded(RunwayEnd r) => arrs.Any(o => o != f && o.Rwy is { } orr && orr.Runway == r.Runway && StreamKey(o) == fKey
                && (o.Pos - f.Pos).Length < 3 * nm);
            if (isFirst)
            {
                string RoomOf(RunwayEnd o, double d) => d > absorb ? $"no room ({d:0} s to lose)" : o.Runway != cur.Runway && Crowded(o) ? "no room (one of its stream beside it is going there)" : "room";
                bool HasRoom(RunwayEnd o, double d) => d <= absorb && (o.Runway == cur.Runway || !Crowded(o) || Crowded(cur));
                if (share is not null && share.Values.Sum() > 0)
                {
                    // The stream's runway furthest behind its real share (this hour's landings and those on their way).
                    var key = StreamKey(f);
                    var counts = StreamCounts(key, f);
                    var n = counts.Values.Sum() + 1;
                    double Behind(RunwayEnd r) => Used(r) * n - counts.GetValueOrDefault(r.Runway);
                    pick = opts.Where(r => Used(r) > 0).OrderByDescending(Behind).ThenByDescending(Used).FirstOrDefault() ?? cur;
                    // The runway it was given stays when it's within one landing of the split (no swapping for the count).
                    if (pick != cur && Used(cur) > 0 && Behind(cur) >= Behind(pick) - 1) pick = cur;
                    why = $"real split for {key}: {string.Join(", ", opts.Select(o => $"{o.Ident} {100 * Used(o):0}%"))}; this hour {string.Join(", ", opts.Select(o => $"{o.Ident} {counts.GetValueOrDefault(o.Runway)}"))}";
                    // LAIA's out ("if a runway has room"): another runway real traffic from there uses, with room two minutes or more
                    // sooner — the first plan isn't a change (changes need two minutes).
                    var dPick = Delay(pick, out _);
                    // An out, not a new split: a runway already at twice its real share this hour isn't "room" (CI, 14 Dec: a
                    // rush from the north, real split 90/10, went 8/8 through the out and two were broken off).
                    bool NotOver(RunwayEnd r) => Used(r) >= 0.05 && counts.GetValueOrDefault(r.Runway) < Used(r) * n * 2 + 1;
                    var room = opts.Where(r => r.Runway != pick.Runway && NotOver(r))
                        .Select(r => (r, d: Delay(r, out _))).Where(x => x.d <= dPick - 120).OrderBy(x => x.d).FirstOrDefault();
                    if (room.r is not null) { why += $"; {room.r.Ident} has room {dPick - room.d:0} s sooner"; pick = room.r; dPick = room.d; }
                    // Room now before the split (user, 15 Dec, NAS Peak at KLAX: DAL2438 and UAL556, side by side on SEAVU2, were
                    // both put on 24R for the split — no room to space them there; "shouldn't the assessment be what's actually
                    // available in our environment weighted higher than the real split?"): when the split's runway has no room
                    // (its delay more than speed on the way in can take — about 1.5 s a mile, 30 s at least — or one of its
                    // stream beside it is going there) and another runway real traffic from there uses has, that one. When
                    // none has room, the split stands (the sequence takes the delay as before).
                    // Judged within 60 nm only: further out the delay is still the metering's and the speeds' to take, and a
                    // guess at "room" there only scatters the stream (CI, 15 Dec: the 230 nm rush went 12/4 and broke one off).
                    // HELD BACK in 0.1.378 (CI, 15 Dec): moving the first plan off the split's runway for room made the 110 nm
                    // rush break two off (DAL613, DAL615 behind DAL612) — the side-by-side guard and the 2-minute out stand.
                    if (RoomFirstOnFirstPlan && (f.ThrS - f.S) / nm <= 60 && !HasRoom(pick, dPick))
                    {
                        var p0 = pick;
                        var alt = opts.Where(r => r.Runway != p0.Runway && NotOver(r)).Select(r => (r, d: Delay(r, out _)))
                            .Where(x => HasRoom(x.r, x.d) && x.d <= dPick - 60).OrderByDescending(x => Behind(x.r)).ThenBy(x => x.d).FirstOrDefault();
                        if (alt.r is not null) { why += $"; room now: {p0.Ident} {RoomOf(p0, dPick)}, {alt.r.Ident} room"; pick = alt.r; }
                        else why += $"; no runway has room now ({p0.Ident} {RoomOf(p0, dPick)}) — the split stands";
                    }
                }
                else
                {
                    // The quickest (the runway it was given on a tie) — LAIA's own rule, logged as such.
                    var dc = Delay(cur, out _);
                    var alt = opts.Where(r => r.Runway != cur.Runway).Select(r => (r, d: Delay(r, out _))).OrderBy(x => x.d).FirstOrDefault();
                    pick = alt.r is not null && alt.d < dc ? alt.r : cur;
                    why = "least delay (too few real arrivals from its direction to follow)";
                }
            }
            else
            {
                // At most one change, only for two minutes or more, only to a runway real traffic from there uses.
                var dCur = Delay(cur, out _);
                var alt = opts.Where(r => r.Runway != cur.Runway && Used(r) >= 0.05 && !f.LeftRunways.Contains(r.Runway))
                    .Select(r => (r, d: Delay(r, out _))).Where(x => x.d <= dCur - 120 && !(Crowded(x.r) && !Crowded(cur))).OrderBy(x => x.d).FirstOrDefault();
                if (alt.r is null) { Book(f, cur.Runway, f.EtaNominal); continue; }
                pick = alt.r;
                why = $"{dCur - alt.d:0} s less delay there; real arrivals from its direction: {string.Join(", ", opts.Select(o => $"{o.Ident} {100 * Used(o):0}%"))}";
            }
            if (pick.Runway == cur.Runway) { Book(f, cur.Runway, f.EtaNominal); continue; }
            // A move found wrong in the last two minutes isn't built again.
            if (_rwyNo.TryGetValue((f.Id, pick.Runway), out var noAt) && Time - noAt < 120) { Book(f, cur.Runway, f.EtaNominal); continue; }
            if (SpreadWork && builds >= 1) { if (isFirst) f.Planned = false; Book(f, cur.Runway, f.EtaNominal); continue; }
            builds++;
            var oldMeet = isFirst ? null : PlannedMeet(f);
            var curInside = f.ConeInside;
            f.Rwy = pick;
            BuildArrivalPath(f, null, f.Pos);
            f.S = 0;
            // Only a runway it has a real way into (user, 15 Dec, KLAX: ASA934 on SADDE8 was given 25L for the split — its
            // best way in was 27% inside the real cone against 65% for 24R; its roundabout way cut in ahead of UAL2368,
            // which was broken off and sent on a loop): under 70% inside, and the runway it had fits better, it stays.
            if (!double.IsNaN(f.ConeInside) && !double.IsNaN(curInside) && f.ConeInside < 0.70 && curInside > f.ConeInside)
            {
                var pIn = f.ConeInside;
                _rwyNo[(f.Id, pick.Runway)] = Time;
                f.Rwy = cur; BuildArrivalPath(f, null, f.Pos); f.S = 0; RefreshEta(f);
                Log($"{f.Callsign}: stays on {cur.Ident} — its way in to {pick.Ident} would be only {pIn:0%} inside where real arrivals fly ({cur.Ident}: {curInside:0%})");
                Book(f, cur.Runway, f.EtaNominal);
                continue;
            }
            // Checked before it's moved: its new way in clear of everyone, the user included, for four minutes (user, 14 Dec:
            // the planner put DAL1757 onto 28 1.3 nm under him and only the separation alarm noticed).
            // Only someone it wouldn't have met anyway (aircraft in a stream are already a few miles apart).
            static string Who(string? m) => m is null ? "" : m.Split(" in ")[0];
            if (!isFirst && PlannedMeet(f) is { } meet && Who(meet) != Who(oldMeet))
            {
                _rwyNo[(f.Id, pick.Runway)] = Time;
                f.Rwy = cur; BuildArrivalPath(f, null, f.Pos); f.S = 0; RefreshEta(f);
                Log($"{f.Callsign}: stays on {cur.Ident} — runway {pick.Ident} would meet {meet}");
                Book(f, cur.Runway, f.EtaNominal);
                continue;
            }
            f.Frozen = false; f.SlowDv = 0; f.EtaAt = -99;
            if (!isFirst) { f.RwySwitchAt = Time; f.RwySwitches++; _rwySwitches++; f.LeftRunways.Add(cur.Runway); }
            RefreshEta(f);
            Log($"{f.Callsign}: runway {pick.Ident}{(isFirst ? "" : " instead of " + cur.Ident)} ({(isFirst ? "first plan" : "its one change")}: {why})");
            Book(f, pick.Runway, f.EtaNominal);
        }
    }

    /// <summary>Outside the landing-sequence zone: not both within 40 nm (straight) of its runway and 8,000 ft above the field.</summary>
    private bool OutsideSequenceZone(Flight f) =>
        !f.InSeq && (f.Rwy is not { } r || (f.Pos - r.Threshold).Length > 40 * Geo2.MPerNm || f.AltFt - Apt.ElevationFt > 8000);

    /// <summary>An arrival on the user's runway landing before them: it stays there (user, 14 Dec: "a sequence is a sequence").</summary>
    private bool AheadOfUserOnItsRunway(Flight f) =>
        UserArr is { Rwy: { } ur } u && f.Rwy?.Runway == ur.Runway && !double.IsNaN(u.EtaNominal) && !double.IsNaN(f.EtaNominal) && f.EtaNominal < u.EtaNominal;

    /// <summary>An arrival's stream: its STAR, else its direction from the field in 45° sectors.</summary>
    internal string StreamKey(Flight f)
    {
        if (f.StarPick?.p.Name is { Length: > 0 } st) return st;
        // The user's arrival is the STAR in their SimBrief plan (user, 24 Dec, KLGA: both on PROUD2, the user was "from
        // 225°" by direction and DAL869 "PROUD2", so the catching notice never fired — "I had to slow myself, I got zero
        // notices"); by direction only when the plan's STAR isn't one of this airport's.
        if (f == UserArr && UserStar is { Length: > 0 } us
            && Apt.Data.Arrivals.Concat(SharedArrivals ?? new()).FirstOrDefault(p => p.Name.Equals(us, StringComparison.OrdinalIgnoreCase)) is { } up) return up.Name;
        var b = BearingTo(f.Other) ?? f.Pos.Bearing;
        return $"from {(int)Math.Round(((b % 360) + 360) % 360 / 45) % 8 * 45:000}°";
    }

    private readonly List<(double t, string key, int rwy)> _streamLandings = new();

    /// <summary>The stream's runway use: its landings in the last hour, plus its arrivals on their way (not this one).</summary>
    private Dictionary<int, int> StreamCounts(string key, Flight self)
    {
        var d = new Dictionary<int, int>();
        _streamLandings.RemoveAll(x => Time - x.t > 3600);
        foreach (var x in _streamLandings) if (x.key == key) d[x.rwy] = d.GetValueOrDefault(x.rwy) + 1;
        foreach (var o in Flights)
            if (o != self && o.Kind == "arrival" && !o.Done && !o.OnGround && o.Rwy is { } r && o.Planned && StreamKey(o) == key) d[r.Runway] = d.GetValueOrDefault(r.Runway) + 1;
        return d;
    }

    /// <summary>How real arrivals shared these runways: those that flew this flight's STAR (counted from the real tracks
    /// on it), else those from about its direction; null when fewer than 8 landed on them.</summary>
    private Dictionary<int, double>? RealShare(List<RunwayEnd> rws, Flight f)
    {
        var star = f.StarPick;
        double? brg = star is { } st0 && EntryFix(st0.p, st0.t) is { } ef ? Apt.Map.ToXY(ef.Lat, ef.Lon).Bearing : BearingTo(f.Other);
        return RealWeights(rws, star?.p.Name, brg, f.Callsign)?.ToDictionary(kv => kv.Key.Runway, kv => kv.Value);
    }

    /// <summary>
    /// Real arrivals' runways by STAR (user, 21 Nov: "I would bet a lot of STARs go into certain runways than others";
    /// KATL's 14 days: OZZZI2/CHPPR1/ONDRE1 from the north ~80% to 26R/08L, GNDLF3 ~98% to 10/09R, JJEDI4 ~93% to
    /// 27L/28). Each real arrival track is put on the STAR it followed (5 or more of its first points within 2 nm of
    /// the STAR's legs, the STAR it followed longest), weighted by its runway's full count over the samples kept (the
    /// samples are capped per runway). With fewer than 8 on the given runways from that STAR, by direction as before.
    /// </summary>
    private Dictionary<RunwayEnd, double>? RealWeights(IReadOnlyList<RunwayEnd> rws, string? star, double? fromBearing, string? callsign = null)
    {
        var w = RealWeightsCore(rws, star, fromBearing);
        if (w is null || callsign is null || AirlineShare("arrival", callsign, rws) is not { } aw) return w;
        // The airline's own runways where they clearly differ (agreed 26 Dec, KLAX: Southwest 79% and Delta 61% to the
        // north side, United 73% and American 84% to the south — the side their terminals are on): its share times the
        // STAR's (or direction's), so a STAR that all but always goes to one runway still does.
        var tw = w.Values.Sum();
        var res = rws.ToDictionary(r => r, r => w.GetValueOrDefault(r) / tw * aw.GetValueOrDefault(r.Ident));
        var ts = res.Values.Sum();
        return ts > 0 ? res.ToDictionary(kv => kv.Key, kv => kv.Value / ts * tw) : w;
    }

    private Dictionary<RunwayEnd, double>? RealWeightsCore(IReadOnlyList<RunwayEnd> rws, string? star, double? fromBearing)
    {
        if (Learned is not { } lp || rws.Count == 0) return null;
        if (star is not null && StarRunways(lp).TryGetValue(star, out var byRw))
        {
            var raw = rws.Sum(r => byRw.raw.GetValueOrDefault(r.Ident));
            if (raw >= 8) return rws.ToDictionary(r => r, r => byRw.w.GetValueOrDefault(r.Ident));
        }
        if (fromBearing is not { } fb) return null;
        var bin = (int)Math.Floor(Geo2.Norm(fb) / 30) % 12;
        var w = rws.ToDictionary(r => r, r => lp.Arrivals.TryGetValue(r.Ident, out var ra) && ra.FromBearing is { Length: 12 } fbs
            ? fbs[bin] + 0.5 * fbs[(bin + 11) % 12] + 0.5 * fbs[(bin + 1) % 12] : 0);
        return w.Values.Sum() >= 8 ? w : null;
    }

    /// <summary>
    /// An airline's real runway split among these runways (learned tracks with its callsign: the first three letters),
    /// when it clearly differs from every airline's together there — 20 or more of its flights, and a runway's share 25
    /// points or more apart; null otherwise (most airports: the STAR decides, user 26 Dec).
    /// </summary>
    internal Dictionary<string, double>? AirlineShare(string kind, string callsign, IReadOnlyList<RunwayEnd> rws)
    {
        if (Learned is not { Samples.Count: > 0 } lp || callsign.Length < 4 || !char.IsLetter(callsign[2])) return null;
        var op = callsign[..3].ToUpperInvariant();
        var key = $"{kind}|{op}|{string.Join(",", rws.Select(r => r.Ident).OrderBy(x => x))}";
        lock (_airlineShare)
        {
            if (!ReferenceEquals(_airlineShareFor, lp)) { _airlineShare.Clear(); _airlineShareFor = lp; }
            if (_airlineShare.TryGetValue(key, out var hit)) return hit;
            var ids = rws.Select(r => r.Ident).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var mine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var everyone = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var smp in lp.Samples)
            {
                if (smp.Kind != kind || !ids.Contains(smp.Runway) || smp.Cs is not { Length: >= 4 } cs) continue;
                everyone[smp.Runway] = everyone.GetValueOrDefault(smp.Runway) + 1;
                if (cs.StartsWith(op, StringComparison.OrdinalIgnoreCase)) mine[smp.Runway] = mine.GetValueOrDefault(smp.Runway) + 1;
            }
            Dictionary<string, double>? res = null;
            double nm = mine.Values.Sum(), ne = everyone.Values.Sum();
            if (nm >= 20 && ne >= 40 && ids.Any(i => Math.Abs(mine.GetValueOrDefault(i) / nm - everyone.GetValueOrDefault(i) / ne) >= 0.25))
                res = ids.ToDictionary(i => i, i => (mine.GetValueOrDefault(i) + 0.5) / (nm + 0.5 * ids.Count), StringComparer.OrdinalIgnoreCase);
            _airlineShare[key] = res;
            return res;
        }
    }
    private readonly Dictionary<string, Dictionary<string, double>?> _airlineShare = new();
    private object? _airlineShareFor;

    /// <summary>
    /// Real departures per runway heading about this way (their last seen point within 30° of the bearing, from the
    /// airport), from the learned tracks; null under 8 in all.
    /// </summary>
    internal Dictionary<RunwayEnd, double>? RealDepWeights(IReadOnlyList<RunwayEnd> rws, double bearing)
    {
        if (Learned is not { } lp) return null;
        if (!ReferenceEquals(_depExitFor, lp))
        {
            _depExitFor = lp; _depExits.Clear();
            foreach (var smp in lp.Samples.Where(x => x.Kind == "departure" && x.Points.Count >= 3))
            {
                var last = smp.Points[^1];
                var q = Apt.Map.ToXY(last[0], last[1]);
                if (q.Length < 10 * Geo2.MPerNm) continue;
                if (!_depExits.TryGetValue(smp.Runway, out var l)) _depExits[smp.Runway] = l = new List<double>();
                l.Add(q.Bearing);
            }
        }
        var w = rws.ToDictionary(r => r, r => _depExits.TryGetValue(r.Ident, out var l) ? (double)l.Count(b => Math.Abs(Geo2.Diff(b, bearing)) <= 30) : 0);
        return w.Values.Sum() >= 8 ? w : null;
    }
    private object? _depExitFor;
    private readonly Dictionary<string, List<double>> _depExits = new();

    private object? _starRwFor;
    private Dictionary<string, (Dictionary<string, double> w, Dictionary<string, int> raw)> _starRw = new();

    private Dictionary<string, (Dictionary<string, double> w, Dictionary<string, int> raw)> StarRunways(AirportProfile lp)
    {
        if (ReferenceEquals(_starRwFor, lp)) return _starRw;
        _starRwFor = lp;
        var res = new Dictionary<string, (Dictionary<string, double> w, Dictionary<string, int> raw)>();
        var nm = Geo2.MPerNm;
        // Each STAR's legs (every transition) as segments in this airport's frame.
        var stars = new List<(string name, List<(V2 a, V2 b)> segs)>();
        foreach (var p in Apt.Data.Arrivals)
        {
            var segs = new List<(V2, V2)>();
            void Add(IEnumerable<Laia.Common.Airports.ProcedureLeg> legs)
            {
                var pts = legs.Where(l => l.Lat != 0 || l.Lon != 0).Select(l => Apt.Map.ToXY(l.Lat, l.Lon)).ToList();
                for (var i = 1; i < pts.Count; i++) if ((pts[i] - pts[i - 1]).Length > 1) segs.Add((pts[i - 1], pts[i]));
            }
            foreach (var t in p.EnrouteTransitions) Add(t.Legs);
            Add(p.Legs);
            foreach (var t in p.RunwayTransitions) Add(t.Legs);
            if (segs.Count > 0) stars.Add((p.Name, segs));
        }
        if (stars.Count == 0) { _starRw = res; return res; }
        var kept = lp.Samples.Where(x => x.Kind == "arrival").GroupBy(x => x.Runway).ToDictionary(g => g.Key, g => g.Count());
        foreach (var smp in lp.Samples)
        {
            if (smp.Kind != "arrival" || smp.Points.Count < 6) continue;
            var pts = smp.Points.Take(40).Where(q => q.Length >= 2).Select(q => Apt.Map.ToXY(q[0], q[1])).ToList();
            string? best = null; var bestN = 4;
            foreach (var (name, segs) in stars)
            {
                var n = 0;
                foreach (var q in pts) { foreach (var (a, b) in segs) if (DistToSegment(q, a, b) < 2 * nm) { n++; break; } }
                if (n > bestN) { bestN = n; best = name; }
            }
            if (best is null) continue;
            var weight = lp.Arrivals.TryGetValue(smp.Runway, out var ra) && kept.TryGetValue(smp.Runway, out var k) && k > 0 ? Math.Max(1.0, (double)ra.Count / k) : 1.0;
            if (!res.TryGetValue(best, out var e)) res[best] = e = (new(), new());
            e.w[smp.Runway] = e.w.GetValueOrDefault(smp.Runway) + weight;
            e.raw[smp.Runway] = e.raw.GetValueOrDefault(smp.Runway) + 1;
        }
        _starRw = res;
        Log("Real arrivals' runways by STAR (adsb.lol): " + string.Join("; ", res.OrderBy(kv => kv.Key).Select(kv =>
        {
            var tot = kv.Value.w.Values.Sum();
            return $"{kv.Key} {string.Join(" ", kv.Value.w.OrderByDescending(x => x.Value).Where(x => x.Value / tot >= 0.05).Select(x => $"{x.Key} {100 * x.Value / tot:0}%"))}";
        })));
        return res;
    }

    /// <summary>A landing runway in use that real traffic hardly lands on (under 5% of the real arrivals to the runways in use).</summary>
    private bool RarelyLanded(RunwayEnd r)
    {
        if (Learned is not { Samples.Count: > 0 } lp || ArrRwys.Count < 2) return false;
        // The full counts, not the samples (kept up to 500 a runway, so a busy runway's share was understated).
        int N(RunwayEnd e) => lp.Arrivals.TryGetValue(e.Ident, out var ra) ? ra.Count : 0;
        var tot = ArrRwys.Sum(N);
        return tot >= 30 && N(r) < tot * 0.05;
    }

    private void BalanceRunway(Flight f)
    {
        if (f.Rwy is not { } cur || f.Path is null || f.Phase != "arriving" || f.Test || f.InSeq) return;
        var dth = (f.ThrS - f.S) / Geo2.MPerNm;
        // When first sequenced, any runway with a slot 45 s sooner (the first choice is by STAR and a count of the queue,
        // not by time); after that, two minutes or more of delay and 90 s gained, at most every 10 minutes.
        var first = !f.Frozen;
        // Never back and forth (19 Nov, the first 400 nm hand-over: 40,699 switches in five hours, AAL814 alone 9,408 —
        // not yet frozen, it was "first sequenced" again every pass and each runway looked better than the one it was on
        // once it had left it): two minutes between switches, ten after the first, and at most three in all.
        // Same limits as the planner (user, 14 Dec): one change at most, two minutes or more, outside the sequence zone,
        // never one ahead of the user on the user's runway, and the new way in checked against everyone.
        if (f.RwySwitches >= 1 || !OutsideSequenceZone(f) || AheadOfUserOnItsRunway(f)) return;
        if (dth < 50 || f.Delay < 120 || ArrRwys.Count < 2 || double.IsNaN(f.EtaNominal)) return;
        var star = f.StarPick?.p;
        double best = f.Delay; RunwayEnd? pick = null;
        foreach (var r in ArrRwys)
        {
            if (r.Runway == cur.Runway || r.LengthM < f.P.MinRunwayM) continue;
            if (star is not null && !ServesStar(star, r)) continue;
            if (RarelyLanded(r)) continue;
            // Its time to that runway instead: the difference in distance at about 220 kt.
            var eta = f.EtaNominal + ((f.Pos - r.Threshold).Length - (f.Pos - cur.Threshold).Length) / (220 * Kt);
            var d = EarliestSlot(r.Runway, eta, f) - f.EtaNominal;
            if (d < best - 120) { best = d; pick = r; }
        }
        if (pick is null) return;
        var was = f.Delay;
        var oldMeet = PlannedMeet(f);
        f.Rwy = pick;
        BuildArrivalPath(f, null, f.Pos);
        f.S = 0;
        if (PlannedMeet(f) is { } meet && meet.Split(" in ")[0] != (oldMeet?.Split(" in ")[0] ?? "")) { f.Rwy = cur; BuildArrivalPath(f, null, f.Pos); f.S = 0; RefreshEta(f); Log($"{f.Callsign}: stays on {cur.Ident} — runway {pick.Ident} would meet {meet}"); return; }
        f.S = 0; f.Frozen = false; f.SlowDv = 0; f.RwySwitchAt = Time; f.EtaAt = -99; f.RwySwitches++;
        RefreshEta(f);
        _rwySwitches++;
        Log($"{f.Callsign}: runway {pick.Ident} instead of {cur.Ident} for less delay ({best:0} s instead of {was:0} s)");
    }
    private int _rwySwitches, _leftOut, _fanMoves;
    private readonly List<Flight> _coneReplan = new();
    private bool _speedCatchUp;
    private int _farPicks;

    /// <summary>
    /// Spacing along the real tracks (user, 18 Nov): while still on its STAR before it's turned off, an arrival is moved
    /// to the real track in the fan whose length gains (or saves) the time needed — turned off later for a longer way
    /// round, earlier for a shorter one — so it flies the way real arrivals were actually vectored. Returns the seconds it
    /// couldn't absorb (0 when it fits); NaN when it's past the turn-off (or has no fan).
    /// </summary>
    private double FanPick(Flight f, double addSec, string why)
    {
        if (f.AirCore) return double.NaN;
        if (f.Fan is not { Count: >= 3 } fan || f.Path is null || f.Rwy is null) return double.NaN;
        // Past the turn-off (within 3 nm of it, or beyond it towards the runway): nothing left to choose.
        double FromLeave(List<V2> pts) { double l = 0; for (var k = 1; k < pts.Count; k++) l += (pts[k] - pts[k - 1]).Length; return (l - f.Rwy.Along(pts[^1])) / Geo2.MPerNm; }
        var toGo = (f.ThrS - f.S) / Geo2.MPerNm;
        var curPts = fan[Math.Clamp(f.FanIdx, 0, fan.Count - 1)].pts;
        if ((f.Pos - f.FanLeave).Length < 3 * Geo2.MPerNm || toGo < FromLeave(curPts) + 3) return double.NaN;
        if (Math.Abs(addSec) < 1) return 0;
        var gs = Math.Max(160, Math.Min(f.Gs, 260));
        var cur = fan[Math.Clamp(f.FanIdx, 0, fan.Count - 1)].lenNm;
        var wantNm = cur + addSec * gs / 3600;
        // One step at a time: at most 12 nm longer or shorter per change (the next look can go further).
        wantNm = Math.Clamp(wantNm, cur - 12, cur + 12);
        var best = Enumerable.Range(0, fan.Count).OrderBy(i => Math.Abs(fan[i].lenNm - wantNm)).First();
        // Its turn-off must still be ahead.
        if (best == f.FanIdx || (f.Pos - fan[best].pts[0]).Length < 3 * Geo2.MPerNm || toGo < FromLeave(fan[best].pts) + 3) return (wantNm - cur) * 3600 / gs;
        var was = f.FanIdx;
        var (oldPath, oldS, oldThr, oldVia, oldFan) = (f.Path, f.S, f.ThrS, f.Via, f.Fan);
        var (oldLeave, oldKey, oldRoute, oldStarNm, oldAppNm, oldRejoin, oldDetour) = (f.FanLeave, f.FanKey, f.Route, f.StarNm, f.AppNm, f.VectorRejoinS, f.DetourSec);
        f.FanIdx = best;
        BuildArrivalPath(f, null, f.Pos);
        f.S = 0;
        if (_realWayRefused)
        {
            f.FanIdx = was; f.Path = oldPath; f.S = oldS; f.ThrS = oldThr; f.Via = oldVia; f.Fan = oldFan; f.FanAt = Time;
            (f.FanLeave, f.FanKey, f.Route, f.StarNm, f.AppNm, f.VectorRejoinS, f.DetourSec) = (oldLeave, oldKey, oldRoute, oldStarNm, oldAppNm, oldRejoin, oldDetour);
            return double.NaN;
        }
        // A rebuild that makes its way in much longer than the track change asked for, or that starts by turning
        // back, is thrown away (the old way is kept).
        var grown = (f.ThrS - f.S) / Geo2.MPerNm - toGo - (fan[best].lenNm - cur);
        double firstTurn = 0, firstLeg = 0;
        if (f.Path is { Points.Count: > 1 } np) { var d0 = np.Points[1] - np.Points[0]; firstTurn = Math.Abs(Geo2.Diff(d0.Bearing, f.Heading)); firstLeg = d0.Length; }
        if (grown > 20 || (firstTurn > 100 && firstLeg > 2 * Geo2.MPerNm))
        {
            Log($"{f.Callsign}: real track change not made — the new way would have been {grown:0} nm longer than asked for{(firstTurn > 100 ? $", turning back {firstTurn:0}°" : "")}");
            f.FanIdx = was; f.Path = oldPath; f.S = oldS; f.ThrS = oldThr; f.Via = oldVia; f.Fan = oldFan; f.FanAt = Time;
            (f.FanLeave, f.FanKey, f.Route, f.StarNm, f.AppNm, f.VectorRejoinS, f.DetourSec) = (oldLeave, oldKey, oldRoute, oldStarNm, oldAppNm, oldRejoin, oldDetour);
            return double.NaN;
        }
        f.EtaAt = -99; f.LastTrombone = Time; f.FanAt = Time;
        _fanMoves++;
        f.Mgr = fan[best].lenNm > fan[was].lenNm ? "longer real track" : "shorter real track";
        Log($"{f.Callsign}: {(fan[best].lenNm > cur ? "a longer" : "a shorter")} real track off its STAR ({fan[best].lenNm:0} nm instead of {cur:0}) — {why}");
        return (wantNm - fan[best].lenNm) * 3600 / gs;
    }

    /// <summary>
    /// Spacing along the real-data cone (user, 6 Dec: the cone "can also be used to create spacing if need be … LAIA can
    /// short cut the AI traffic to make space"): while it has 25 nm or more to go, an arrival's way in is chosen again
    /// from where it is, the one inside the cone whose length gains (or saves) the time needed — turned off its STAR
    /// later or earlier, a longer or shorter way round, as real controllers do. Never outside the cone; at most 12 nm
    /// longer or shorter per change. Returns the seconds it couldn't absorb; NaN when nothing could change.
    /// </summary>
    private double ConePick(Flight f, double addSec, string why)
    {
        if (f.AirCore) return double.NaN;
        if (f.ConeWays is null || f.Path is null || f.Rwy is null || Math.Abs(addSec) < 1) return double.NaN;
        var toGo = (f.ThrS - f.S) / Geo2.MPerNm;
        if (toGo < 25 || Time - f.FanAt < 20) return double.NaN;
        var gs = Math.Max(160, Math.Min(f.Gs, 260));
        var wantNm = Math.Clamp(toGo + addSec * gs / 3600, toGo - 12, toGo + 12);
        var (oldPath, oldS, oldThr, oldVia, oldWays, oldInside) = (f.Path, f.S, f.ThrS, f.Via, f.ConeWays, f.ConeInside);
        var (oldRoute, oldStarNm, oldAppNm, oldRejoin, oldDetour) = (f.Route, f.StarNm, f.AppNm, f.VectorRejoinS, f.DetourSec);
        var (oldSpd, oldAlt, oldChecks, oldFixes) = (f.SpeedLimits.ToList(), f.AltLimits.ToList(), f.Checks.ToList(), f.Fixes.ToList());
        void Undo()
        {
            f.Path = oldPath; f.S = oldS; f.ThrS = oldThr; f.Via = oldVia; f.ConeWays = oldWays; f.ConeInside = oldInside;
            (f.Route, f.StarNm, f.AppNm, f.VectorRejoinS, f.DetourSec) = (oldRoute, oldStarNm, oldAppNm, oldRejoin, oldDetour);
            (f.SpeedLimits, f.AltLimits, f.Checks, f.Fixes) = (oldSpd, oldAlt, oldChecks, oldFixes);
        }
        f.ConeWantNm = wantNm;
        try { BuildArrivalPath(f, null, f.Pos); }
        finally { f.ConeWantNm = double.NaN; }
        f.S = 0;
        f.FanAt = Time;
        var newNm = (f.ThrS - f.S) / Geo2.MPerNm;
        double firstTurn = 0, firstLeg = 0;
        if (f.Path is { Points.Count: > 1 } np) { var d0 = np.Points[1] - np.Points[0]; firstTurn = Math.Abs(Geo2.Diff(d0.Bearing, f.Heading)); firstLeg = d0.Length; }
        // Not a change at all, the wrong way, or a way that starts by turning back: the old way is kept.
        if (_realWayRefused || Math.Abs(newNm - toGo) < 1 || Math.Sign(newNm - toGo) != Math.Sign(addSec) || (firstTurn > 100 && firstLeg > 2 * Geo2.MPerNm)
            || f.ConeInside < oldInside - 0.05)
        {
            Undo();
            // Not tried again for a couple of minutes (7 Dec, UAL2298: every 20 s, 36 refusals in a row).
            f.FanAt = Time + 120;
            return double.NaN;
        }
        f.EtaAt = -99; f.LastTrombone = Time;
        _fanMoves++;
        f.Mgr = newNm > toGo ? "longer way in" : "shorter way in";
        // Much less than asked for: the cone has little more to give — not asked again for 5 minutes for about the same.
        f.ConeAskedSec = addSec;
        if (Math.Abs(newNm - toGo) < Math.Abs(wantNm - toGo) * 0.5) f.ConeHoldUntil = Time + 300;
        Log($"{f.Callsign}: {(newNm > toGo ? "a longer" : "a shorter")} way in inside the real cone ({newNm:0} nm to go instead of {toGo:0}; {f.Route}) — {why}");
        return (wantNm - newNm) * 3600 / gs;
    }

    /// <summary>
    /// Constant traffic manager (plan: "target times at points along each route with small early corrections"): every
    /// pass, each arrival's predicted landing against its slot — the target time — and that difference kept as it passes
    /// 100, 40 and 20 nm to go, so the landing line, the map and the self-test show how early the flow was set up: a
    /// small difference far out, nothing left by 20 nm, rather than a big one fixed late with vectors.
    /// </summary>
    private void TrackSlot(Flight f, double slot)
    {
        if (double.IsNaN(f.EtaSec)) return;
        f.SlotDev = Time + f.EtaSec - slot;
        var togo = (f.ThrS - f.S) / Geo2.MPerNm;
        if (togo <= 100 && double.IsNaN(f.Dev100) && togo > 90) f.Dev100 = f.SlotDev;
        if (togo <= 40 && double.IsNaN(f.Dev40) && togo > 35) f.Dev40 = f.SlotDev;
        if (togo <= 20 && double.IsNaN(f.Dev20) && togo > 17) f.Dev20 = f.SlotDev;
    }

    private readonly List<double> _dev40 = new(), _dev20 = new();

    /// <summary>For the landing line: against its slot at 100, 40 and 20 nm.</summary>
    private string SlotReport(Flight f)
    {
        if (double.IsNaN(f.Dev100) && double.IsNaN(f.Dev40) && double.IsNaN(f.Dev20)) return "";
        if (!double.IsNaN(f.Dev40)) { _dev40.Add(Math.Abs(f.Dev40)); if (_dev40.Count > 200) _dev40.RemoveAt(0); }
        if (!double.IsNaN(f.Dev20)) { _dev20.Add(Math.Abs(f.Dev20)); if (_dev20.Count > 200) _dev20.RemoveAt(0); }
        string D(double d) => double.IsNaN(d) ? "–" : d.ToString("+0;-0;0");
        return $"; against its slot at 100/40/20 nm: {D(f.Dev100)}/{D(f.Dev40)}/{D(f.Dev20)} s";
    }

    /// <summary>For the control page and self-test: share of arrivals within 30 s of their slot at 40 and 20 nm.</summary>
    public string? SlotSummary => _dev40.Count == 0 && _dev20.Count == 0 ? null
        : $"on their slot (±30 s) at 40 nm {(_dev40.Count == 0 ? 0 : 100.0 * _dev40.Count(d => d <= 30) / _dev40.Count):0}%, at 20 nm {(_dev20.Count == 0 ? 0 : 100.0 * _dev20.Count(d => d <= 30) / _dev20.Count):0}% (last {Math.Max(_dev40.Count, _dev20.Count)} landings)";

    /// <summary>
    /// Traffic management (user, 26 Nov: "how could LAIA talk to LAIA that maybe it needs more MIT into a TRACON?" —
    /// and "how can we make it so LAIA doesn't abuse it?"). Every minute, per landing runway: the delay the approach is
    /// actually absorbing (its sequenced arrivals) and the arrivals due in the next 25 minutes against the slots the runway
    /// has. Only when both say "too much" for 5 minutes are miles-in-trail set on the streams feeding it — 10 nm, then up
    /// 5 nm at most every 20 minutes, never past 25 — and each step lapses 30 minutes after the evidence stops. None by
    /// default; set and lifted in the log and counted for the self-test.
    /// </summary>
    private void TrafficManagement()
    {
        foreach (var rw in ArrRwys)
        {
            var st = _mit.TryGetValue(rw.Runway, out var x) ? x : (nm: 0.0, setAt: double.NegativeInfinity, evidSince: double.NaN, lastEvid: double.NegativeInfinity);
            var seq = Flights.Where(f => f.Kind == "arrival" && !f.Done && !f.OnGround && f.InSeq && f.Rwy?.Runway == rw.Runway).ToList();
            var approachDelay = seq.Count == 0 ? 0 : seq.Average(f => Math.Max(0, f.Delay));
            var gap = 95.0;
            var demand = Flights.Count(f => f.Kind == "arrival" && !f.Done && !f.OnGround && !f.InSeq && f.Rwy?.Runway == rw.Runway && f.EtaNominal - Time is > 0 and < 1500);
            var slots = 1500 / gap;
            var evidence = approachDelay >= 120 && demand > slots;
            if (evidence)
            {
                if (double.IsNaN(st.evidSince)) st.evidSince = Time;
                st.lastEvid = Time;
                if (Time - st.evidSince >= 300 && st.nm < 25 && Time - st.setAt >= 1200)
                {
                    st.nm = st.nm == 0 ? 10 : st.nm + 5; st.setAt = Time; TmiSet++;
                    Log($"Traffic management: {st.nm:0} MIT for {rw.Ident} on every stream feeding it — the approach is absorbing {approachDelay / 60:0.0} min of delay, {demand} arrivals due in the next 25 min for {slots:0} slots");
                }
            }
            else
            {
                st.evidSince = double.NaN;
                if (st.nm > 0 && Time - st.lastEvid >= 1800 && Time - st.setAt >= 1800)
                {
                    st.nm = st.nm <= 10 ? 0 : st.nm - 5; st.setAt = Time;
                    Log(st.nm == 0 ? $"Traffic management: miles-in-trail for {rw.Ident} lifted (quiet for 30 minutes)" : $"Traffic management: {st.nm:0} MIT for {rw.Ident} (eased: quiet for 30 minutes)");
                }
            }
            _mit[rw.Runway] = st;
        }
    }
    private readonly Dictionary<int, (double nm, double setAt, double evidSince, double lastEvid)> _mit = new();
    private double _lastTmi;
    public int TmiSet;

    /// <summary>The miles-in-trail on an arrival's stream (its STAR to its runway), and the gap to the one ahead of it there.</summary>
    private (double nm, double gapNm, string ahead)? MitFor(Flight f)
    {
        if (f.Rwy is null || f.Path is null || !_mit.TryGetValue(f.Rwy.Runway, out var st) || st.nm <= 0) return null;
        var star = f.StarPick?.p.Name ?? "";
        var mine = (f.ThrS - f.S) / Geo2.MPerNm;
        Flight? best = null; var bestGap = double.PositiveInfinity;
        foreach (var o in Flights)
        {
            if (o == f || o.Done || o.OnGround || o.Kind != "arrival" || o.Rwy?.Runway != f.Rwy.Runway || o.Path is null || (o.StarPick?.p.Name ?? "") != star) continue;
            var gap = mine - (o.ThrS - o.S) / Geo2.MPerNm;
            if (gap > 0 && gap < bestGap) { bestGap = gap; best = o; }
        }
        return best is null ? null : (st.nm, bestGap, best.Callsign);
    }

    /// <summary>Whether an arrival has reached the point its landing sequence starts (and why), or null.</summary>
    internal string? SequencePoint(Flight f)
    {
        if (f.Rwy is not { } r) return null;
        var d = (f.Pos - r.Threshold).Length / Geo2.MPerNm;
        if (d > 40) return null;
        var elev = Apt.ElevationFt;
        var floorAhead = f.AltLimits.Where(c => c.S > f.S && c.Min > 0).Select(c => c.Min).DefaultIfEmpty(0).Max();
        var limit = Math.Max(elev + 8000, floorAhead + 500);
        if (f.AltFt > limit + 50) return null;
        return $"{d:0} nm from the runway, {f.AltFt - elev:N0} ft above the field" + (limit > elev + 8000 ? $" — its procedure keeps it at {floorAhead:N0} ft or above" : "");
    }

    /// <summary>
    /// The user among LAIA's arrivals to their runway (user, 24 Nov, KIAH–KMSP: DAL2654 and the user abreast 150 nm out
    /// on routes that merge; the order flipped as the user crossed 150 nm, so DAL2654 stayed slowed for the user and the
    /// user was told to slow behind it — both lost the time; later the user was clearly ahead of DAL2654 and still
    /// sequenced behind it). LAIA's own aircraft do the fine-tuning, the user's part stays simple:
    /// - one directly ahead of the user that the user will reach the runway with or before (by flying miles at the
    ///   speeds each will fly, published limits included), and that can still lose the time by speed, goes behind them;
    /// - one behind the user stays behind (it takes the delay) — a few seconds of estimate either way never flips it —
    ///   until the user is clearly later than it would land on its own (3 minutes) or it's much nearer the runway.
    /// </summary>
    private readonly HashSet<string> _userHeldBehind = new();
    private bool _userBase;
    /// <summary>The pilot has turned base (or is on his final, or coming straight in): from here the order is his — nobody is put in front of him.</summary>
    private bool UserTurnedBase(Flight me, double du, bool meFinal)
    {
        if (me.Rwy is not { } r || UserOnGround || du > 30) return _userBase = false;
        var off = Math.Abs(Geo2.Diff(me.Heading, r.Heading));
        if (off > 150) return _userBase = false;
        if (!_userBase && (meFinal || (du < 18 && off < 125 && Math.Abs(r.Offset(me.Pos)) < 8 * Geo2.MPerNm)))
        {
            _userBase = true;
            Log($"{me.Callsign} (you): turned in for {r.Ident}, {du:0} nm to fly — the landing order around you stays as it is");
        }
        return _userBase;
    }
    private void UserAmongArrivals(Flight me, List<Flight> g)
    {
        var meEta = me.EtaSec;
        if (double.IsNaN(meEta)) return;
        var du = me.ThrS / Geo2.MPerNm;
        // Like for like (user, 10 Dec, BGR–ORD: "DAL2513: now behind you — you're ahead of it (34 against 24 flying nm)",
        // then "Number 1, nobody ahead" while DAL2513 landed ahead of him; the AI were placed by times with their planned
        // delay, the user by his without): who is ahead of whom is decided by flying miles to go along the real lanes.
        // More than 5 nm closer to the runway: ahead of the user — never put behind them, and the user's place is moved
        // behind it if the times said otherwise (a contradiction, logged). More than 5 nm further out: behind. Within
        // 5 nm and within 2 minutes at the runway: a tie, and a tie goes to the user (10 Dec, KEWR: RPA3662) — the AI
        // goes behind. A decision holds at least a minute.
        // Sticky (user, 13 Dec, KORD–KSEA: two rules took turns — the far-out one by predicted times put ASA1593 behind the
        // user, the distance one moved it back a minute later, about ten times in 20 minutes, each time new speeds; at
        // the end it was put behind as a "tie" 8 s before it landed, the user's miles to go reading 0): one measure, the
        // flying miles to go (times only say how much to slow). The first decision: more than 5 nm closer, ahead; more
        // than 5 nm further out, behind; a tie stays as the order already had it. From then on it changes only when the miles clearly say
        // the other side — more than 10 nm — for a whole minute, and never once either is within 20 nm of the runway
        // (speed and, in a real conflict, the break-off then). Each change logged with its distances.
        // By time, not miles (user, 31 Dec: "The order goes by landing time, never miles"; KDEN, 30 Dec: SWA1863, 12 miles nearer but
        // landing 9 minutes later, was kept ahead of him for 12 minutes and told to speed up). The time is when LAIA expects each to
        // land, its delay included — never the timetable. The pilot's place comes first and is protected: within 40 nm of either's
        // landing it changes only for what's plain to see — one he has passed, one in front of him on the final — or a go-around.
        const double TieSec = 45, SwapBy = 90, SwapSec = 60, FrozenNm = 40;
        var ux = V2.FromBearing(me.Heading);
        var meFinal = me.Rwy is { } mfr && du < 25 && Math.Abs(mfr.Offset(me.Pos)) < 0.6 * Geo2.MPerNm && mfr.Along(me.Pos) < 0 && Math.Abs(Geo2.Diff(me.Heading, mfr.Heading)) < 30;
        var baseTurned = UserTurnedBase(me, du, meFinal);
        foreach (var o in g)
        {
            if (o == me || o.Path is null) continue;
            var d = (o.ThrS - o.S) / Geo2.MPerNm;
            var own = Math.Max(o.EtaNominal - Time, double.IsNaN(o.EtaSec) ? 0 : o.EtaSec);
            var eO = double.IsNaN(o.EtaSec) || o.EtaSec <= 0 ? own : o.EtaSec;
            // Its own delay included: ahead of him in the order, but with a landing time behind those before it that is later than his (31 Dec
            // flight test, KDEN: SKW5430, 4 minutes to lose behind others and kept from slowing because he was behind it, met him at the merge).
            // Only while there's still the distance to take it behind him (nearer in it's who really gets there first).
            if (!o.BehindUser && o.UserSideKnown && o.FrozenSlot > Time && d > 80) eO = Math.Max(eO, o.FrozenSlot - Time);
            var oFinal = d < 25 && o.Rwy is { } orw && Math.Abs(orw.Offset(o.Pos)) < 0.6 * Geo2.MPerNm && orw.Along(o.Pos) < 0 && Math.Abs(Geo2.Diff(o.Heading, orw.Heading)) < 30;
            if (o.Rejoin || o.WentAround)
            {
                if (o.BehindUser && o.Rejoin)
                {
                    o.BehindUser = false; o.OrderKey = o.EtaNominal; o.BehindUserReleased = Time;
                    Log($"{o.Callsign}: no longer kept behind {me.Callsign} (you) — coming back round");
                }
                // One that went round has lost its place: never ahead of the pilot unless it would really land a minute or more before.
                o.UserSideKnown = false; o.UserSwapSince = double.NaN;
                if (!o.BehindUser && eO > meEta - 60 && me.Rwy?.Runway == o.Rwy?.Runway)
                {
                    o.UserSideKnown = true; o.BehindUser = true; o.BehindUserAt = Time; o.KeepSpeedTo5 = false; o.OrderKey = Math.Max(o.OrderKey, me.OrderKey + 1);
                    Log($"{o.Callsign}: behind {me.Callsign} (you) for {me.Rwy?.Ident} — it's coming back round");
                }
                continue;
            }
            // In front of him on his own way, near: it stays ahead whatever the times say (KORD–KSEA, 13 Dec).
            bool InFront() { var v = o.Pos - me.Pos; return v.Length < 30 * Geo2.MPerNm && V2.Dot(v, ux) > Math.Max(1.5 * Geo2.MPerNm, 0.3 * v.Length) && Math.Abs(Geo2.Diff(o.Heading, me.Heading)) < 75; }
            var behind = o.BehindUser;
            void Behind(string why)
            {
                o.UserSwapSince = double.NaN; o.UserPlainSince = double.NaN; if (o.UserSideKnown) o.UserSwaps++;
                o.UserSideKnown = true; o.BehindUser = true; o.BehindUserAt = Time; o.KeepSpeedTo5 = false; o.OrderKey = Math.Max(o.OrderKey, me.OrderKey + 1);
                Log($"{o.Callsign}: now behind {me.Callsign} (you) for {me.Rwy?.Ident} — {why}");
            }
            void Ahead(string why)
            {
                o.UserSwapSince = double.NaN; o.UserPlainSince = double.NaN; if (o.UserSideKnown) o.UserSwaps++;
                if (o.BehindUser) o.BehindUserReleased = Time;
                o.UserSideKnown = true; o.BehindUser = false; o.OrderKey = Math.Min(o.OrderKey, me.OrderKey - 0.5);
                Log($"{o.Callsign}: ahead of {me.Callsign} (you) for {me.Rwy?.Ident} — {why}");
            }
            string T(double sec) => $"{sec / 60:0.0} min";
            if (!o.UserSideKnown && baseTurned && me.Rwy?.Runway == o.Rwy?.Runway && !oFinal && d > du - 1) { Behind("you've turned base: nobody goes in front of you now"); continue; }
            if (!o.UserSideKnown)
            {
                // The pilot's place comes first (agreed 31 Dec): one still far out that would land less than a minute before him goes behind him
                // (KDEN SKW5849, "ahead" by a tie 300 nm out, was still level with him at the merge). Nearer in, a tie at the runway:
                // whoever was already ahead in the order stays ahead (user, 13 Dec).
                if (!oFinal && d > 60 && eO > meEta - 60 && !InFront())
                    Behind($"it lands in {T(eO)}, you in {T(meEta)}: no room for it in front of you");
                else if (!oFinal && (eO > meEta + TieSec || (Math.Abs(eO - meEta) <= TieSec && o.OrderKey > me.OrderKey)))
                    Behind($"it lands in {T(eO)}, you in {T(meEta)}; it takes {Math.Max(0, meEta + ThresholdGapNeeded(me, o, forDepartures: false) - own):0} s");
                else Ahead(oFinal ? "already on its final" : $"it lands in {T(eO)}, you in {T(meEta)}");
                continue;
            }
            var sameRwy = me.Rwy is { } mr && o.Rwy is { } orr && mr.Runway == orr.Runway;
            var rel = o.Pos - me.Pos;
            var along = V2.Dot(rel, ux) / Geo2.MPerNm;
            var side = Math.Abs(rel.X * ux.Y - rel.Y * ux.X) / Geo2.MPerNm;
            var sameWay = Math.Abs(Geo2.Diff(o.Heading, me.Heading)) < 30;
            // (Never one with fewer miles to fly than him: on a downwind the traffic on the base and final goes by the other way — 1 Jan, KMSP SCX356, 8 flying
            // miles against his 17, "you've passed it", and back ahead of him 40 s later.)
            // One he has passed is behind him, at once (user, 31 Dec: "told to follow planes behind me still"; KDEN: "follow SKW5430" with
            // it at his 7 o'clock, "follow UAL566" at his 6 o'clock, 4 nm): not on the final in front of him, and behind his wings
            // near the field, or simply not on the final when he is and further out than he is.
            // No room for it behind him by any real way, both still on their way to base: it goes first, on its normal way, and he's told now — not once
            // he's on the base (user, 1 Jan, KMSP SWA2378: "SWA should have just gone in front of me and told me to resequence behind SWA").
            if (behind && sameRwy && !baseTurned && Time - o.NoFitAt < 12 && o.NoFitBehind == me.Callsign && !o.AheadNoFit && d < 45 && d <= du + 4)
            {
                var front = g.Where(x => x != o && x != me && !x.BehindUser && x.Rwy?.Runway == o.Rwy!.Runway && !x.Rejoin && !x.WentAround && x.OrderKey <= me.OrderKey && !double.IsNaN(x.EtaSec))
                    .Select(x => x.EtaSec + ThresholdGapNeeded(x, o, forDepartures: false)).DefaultIfEmpty(0).Max();
                if (eO >= front - 20)
                {
                    o.AheadNoFit = true;
                    Ahead($"{o.NoFitNm:0.0} nm short of the room behind you and no real way round to make it: it goes first, you follow it");
                    continue;
                }
            }
            if (!behind && sameRwy && du < 45 && d > 3 && !(o.AheadNoFit && !meFinal))
            {
                var inFront = oFinal && me.Rwy!.Along(o.Pos) > me.Rwy!.Along(me.Pos);
                var passed = !inFront && d > du - 1 && ((along < -0.5 && (sameWay && side < 3 || meFinal || du < 25)) || (meFinal && !oFinal && d > du + 2));
                if (!passed) o.UserPlainSince = double.NaN;
                else if (double.IsNaN(o.UserPlainSince)) o.UserPlainSince = Time;
                else if (Time - o.UserPlainSince >= 5)
                {
                    Behind(along < 0 ? $"you've passed it: it's {rel.Length / Geo2.MPerNm:0.0} nm behind you" : $"you're on the final and it isn't ({d:0} flying nm against {du:0})");
                    continue;
                }
            }
            // The mirror: plainly in front of him on his own way, or on the final in front of him.
            if (behind && sameRwy && du < 45)
            {
                var plain = along > 1 && ((side < 1.5 && sameWay && d < du - 0.5) || (oFinal && d < du - 3)) || (oFinal && d < 15 && eO < meEta - 30 && !meFinal);
                if (!plain) o.UserPlainSince = double.NaN;
                else if (double.IsNaN(o.UserPlainSince)) o.UserPlainSince = Time;
                else if (Time - o.UserPlainSince >= 15)
                {
                    Ahead($"it's {rel.Length / Geo2.MPerNm:0.0} nm in front of you ({d:0} flying nm against {du:0}); you follow it");
                    continue;
                }
            }
            var frozen = d < FrozenNm || du < FrozenNm || baseTurned;
            // Far out, one that has drifted level with him gives way (no room for it in front).
            var other = behind ? eO < meEta - (Time - o.BehindUserAt < 900 ? 300 : 180) :   // behind stays behind: slowed for him, or held up by others, its own time says little (it went behind, ahead and behind again)
                 eO > meEta + (InFront() ? 300 : d > 80 && du > 60 && sameRwy && o.UserSwaps == 0 && d > du - 10 ? -30
                     // Coming together inside 60 miles with less than a minute and a half between them, from different sides: no room for it in front
                     // of him (KSJC ASA839, 31 Dec: a longer way round for others, then 0.8 min ahead of him at the merge, 1.9 nm on the final).
                     : UseAirCore && o.AirCore && sameRwy && !oFinal && du < 60 && d > 22 && !sameWay ? -90 : SwapBy);
            // One kept behind has been slowed for him: only on its own, undelayed, time does it ever go ahead again.
            if (!other || frozen) o.UserSwapSince = double.NaN;
            else if (double.IsNaN(o.UserSwapSince)) o.UserSwapSince = Time;
            else if (Time - o.UserSwapSince >= SwapSec)
            {
                if (behind) Ahead($"it lands in {T(eO)}, you in {T(meEta)}, for a minute"); else Behind($"it lands in {T(eO)}, you in {T(meEta)}, for a minute");
            }
        }
        // The order follows the decisions: the user behind every one decided ahead, every one decided behind after the user.
        foreach (var o in g) if (o != me && o.UserSideKnown && !o.BehindUser && !o.Rejoin && !o.WentAround && o.Path is not null && o.OrderKey > me.OrderKey) me.OrderKey = o.OrderKey + 0.5;
        // Those behind you keep their own order behind you (user, 24 Dec, KFLL: JBU579, SWA3115 and JBU326 were all given the
        // same place, "just after you", every update — tied, they swapped back and forth every few seconds, 26 "now ahead of"
        // lines in 17 minutes, each swap new speeds and turns): in their order (then the nearer the runway first), each
        // at least a place after the one before.
        {
            var prevKey = me.OrderKey;
            foreach (var o in g.Where(o => o != me && o.BehindUser).OrderBy(o => o.OrderKey).ThenBy(o => o.ThrS - o.S))
            {
                if (o.OrderKey <= prevKey) o.OrderKey = prevKey + 1;
                prevKey = o.OrderKey;
            }
        }
        // The one directly ahead.
        var ahead = g.Where(o => o != me && !o.BehindUser && o.OrderKey <= me.OrderKey && o.Path is not null && !o.Rejoin && !o.WentAround)
            .OrderByDescending(o => o.OrderKey).FirstOrDefault();
        if (ahead is null) return;
        var da = (ahead.ThrS - ahead.S) / Geo2.MPerNm;
        var ownA = Math.Max(ahead.EtaNominal - Time, double.IsNaN(ahead.EtaSec) ? 0 : ahead.EtaSec);
        var onFinal = da < 15 && ahead.Rwy is { } ar && Math.Abs(ar.Offset(ahead.Pos)) < 0.6 * Geo2.MPerNm && ar.Along(ahead.Pos) < 0;
        KeepAheadOfUser(me, ahead, da, du, ownA, g);
        if (onFinal || da < 25) return;
        if (ahead.Rwy is { } aRw && me.Rwy is { } mRw && aRw.Runway == mRw.Runway && Time - ahead.FanAt > 60 && Time - ahead.LastTrombone > 30)
        {
            // You behind it and closing on it, with nobody in front of it (user, 6 Dec: "Maybe the user is behind an AI
            // traffic, and no one in front of the AI traffic, LAIA can short cut the AI traffic to make space"): it's given
            // a shorter way in — an earlier base turn, or a shorter way inside the real cone — as much as the room ahead of
            // it allows. Nobody is held for you; the gap is made by not wasting the space in front of it.
            var need = ThresholdGapNeeded(ahead, me, forDepartures: false);
            var shortBy = ownA + need - meEta;
            if (shortBy > 20)
            {
                var front = g.Where(o => o != ahead && o != me && o.Rwy?.Runway == aRw.Runway && o.OrderKey < ahead.OrderKey && !double.IsNaN(o.EtaSec))
                    .Select(o => o.EtaSec + ThresholdGapNeeded(o, ahead, forDepartures: false)).DefaultIfEmpty(0).Max();
                var gain = Math.Min(shortBy, ownA - front - 15);
                if (gain > 20)
                {
                    var why = $"{me.Callsign} (you) would be {shortBy:0} s too close behind it, nobody in front of it";
                    var left = Trombone(ahead, -gain, why);
                    if (double.IsNaN(left) && ahead.ConeWays is not null) ConePick(ahead, -gain, why);
                    ahead.FanAt = Time;
                }
            }
        }
    }

    /// <summary>
    /// An AI arrival sequenced ahead of the user is kept ahead (user, 10 Dec: nothing kept RPA3662 ahead of the user —
    /// spacing is only ever worked from the back, and the one behind was the user): the gap the user needs behind it
    /// (their generous gap) is checked continuously against where both really are. Short of it, the AI is kept fast —
    /// "maintain 170 knots to a 5-mile final" — and given no slowing; inside 3 nm of the user and closing (or the
    /// prediction half the gap needed close in), the last resort: it's broken off like a go-around (flying the airport's
    /// normal pattern back round) and re-sequenced behind the user.
    /// </summary>
    private void KeepAheadOfUser(Flight me, Flight ahead, double da, double du, double ownA, List<Flight> g)
    {
        if (ahead.Done || ahead.OnGround || ahead.Path is null || ahead.Phase is "flare" or "landing roll" or "go-around") return;
        var need = Math.Max(ThresholdGapNeeded(ahead, me, forDepartures: false), UserSideGapSec);
        var gapNow = me.EtaSec - ownA;
        var apartNm = (ahead.Pos - me.Pos).Length / Geo2.MPerNm;
        var vert = Math.Abs(ahead.AltFt - me.AltFt);
        if (gapNow < need - 10 && da > 5)
        {
            ahead.SlowDv = 0;
            if (!ahead.KeepSpeedTo5)
            {
                ahead.KeepSpeedTo5 = true;
                Log($"{ahead.Callsign}: maintain {Math.Max(170, ahead.P.Vapp + 20):0} knots to a 5-mile final — ahead of {me.Callsign} (you), {gapNow:0} s ahead at the runway, {need:0} wanted");
            }
        }
        var closing = _userApart.TryGetValue(ahead.Id, out var was) && apartNm < was.nm - 0.05 && Time - was.t < 10;
        _userApart[ahead.Id] = (apartNm, Time);
        // Never broken off because the user is fast (user, 10 Dec, BGR–ORD: SKW6271, 20 nm ahead of the user and 15 nm
        // from the runway, broken off 17 s after the user was told to slow — "the aircraft behind slows, nobody pulls the
        // one ahead off its final"): the user gets the speed notices. Only a real conflict breaks it off (within 3 nm and
        // 1,000 ft and closing).
        var conflict = apartNm < 3 && vert < 1000 && closing;
        // Far out (more than 20 nm to fly), not a break-off: turned off its way and back on further on, as a controller
        // would (user, 14 Dec: DAL1757, broken off 60 nm out at 15,900 ft, flew loops — the break-off is a final-approach
        // tool).
        if (conflict && da > 20)
        {
            if (Time - ahead.LastVector > 30 && Vector(ahead, 60, $"separation with {me.Callsign} (you)", rejoinNm: 15, maxOffDeg: 30))
                Log($"{ahead.Callsign}: turned off its way for {me.Callsign} (you), {apartNm:0.0} nm and {vert:0} ft apart — {da:0} nm out, vectors, not a break-off");
        }
        else if (conflict && da > 4 && ahead.BreakOffs < 2 && Time - ahead.LastOrbit > 120)
        {
            BreakOff(ahead, $"too close ahead of {me.Callsign} (you): {apartNm:0.0} nm, {vert:0} ft and closing");
            ahead.BehindUser = true; ahead.BehindUserAt = Time; ahead.UserSideKnown = true; ahead.UserSwaps++;
            ahead.OrderKey = me.OrderKey + 1;
        }
        // (The far-out re-sequencing by predicted times is gone, 13 Dec: who is ahead is the flying miles' decision in
        // UserAmongArrivals; the times only set the speeds.)
    }
    private readonly Dictionary<string, (double nm, double t)> _userApart = new();

    private void AssignSequenceSpeed(Flight f)
    {
        if (f.Rwy is null || f.Path is null) return;
        var dth = (f.ThrS - f.S) / Geo2.MPerNm;
        // On the new core as on the old: small steady speed steps against its slot, looked at every 5 s, as a share of the real speeds and
        // never under the real slowest (31 Dec flight test, KDEN: its planner's once-a-minute 5% steps left arrivals up to 4 minutes off
        // their slot at 100 nm, where these leave most within 5 s). Its planner far out only picks the way.
        // Inside 45 miles approach works live (ApproachControl.cs): spacing behind the one ahead, not a time.
        if (LiveApproach(f)) { f.SlowDv = 0; f.Mgr = f.Phase == "holding" ? "holding" : "sequenced"; return; }
        var most = UseAirCore && f.AirCore && !f.InSeq ? 70.0 : 40.0;
        var old = f.SlowDv;
        // One decision per arrival close in (KMSP, 24 Nov, SWA696: its base turn was brought in for a gap too big
        // behind DAL2078, and three seconds later speed control slowed it 40 kt for its slot — then vectors and a
        // break-off; it landed 319 s behind where 88 were needed). Once the tactical spacing has a leader and a
        // downwind/base to move (inside 45 nm), the base turn and the speed come from the same prediction — the gap
        // behind the one ahead: speed takes only what the trombone can't, and no delay vectors on top.
        // (Only where the two disagree: the base turn being brought in to close a gap that's too big means no speed
        // reduction for the slot at the same time; otherwise the slot's delay stands — merging streams need it.)
        var tactical = dth <= 45 && f.LeaderCs is not null && Time - f.LastTrombone < 20 && !double.IsNaN(f.TromboneLeft) && f.TromboneAdd < -25;
        var delay = tactical ? Math.Max(0, f.TromboneLeft) : f.Delay;
        // Before its sequence: miles-in-trail in its stream (its STAR to its runway) when traffic management has set
        // them — taken by speed like any delay.
        if (!f.InSeq && MitFor(f) is { } mit && mit.gapNm < mit.nm)
        {
            var mitDelay = (mit.nm - mit.gapNm) * 3600 / Math.Max(200, f.Gs);
            if (mitDelay > delay) { delay = mitDelay; f.MitBehind = mit.ahead; }
        }
        else f.MitBehind = null;
        if (dth <= 22 || delay < 10) { if (delay < 5 || dth <= 22) f.SlowDv = 0; }
        else
        {
            var keep = f.SlowDv;
            f.SlowDv = 0;
            var base0 = EtaToThreshold(f, dth);
            var dv = 0.0;
            for (var c = 5.0; c <= most; c += 5)   // 40 kt at most (250 → 210, 280 → 240)
            {
                f.SlowDv = c;
                dv = c;
                if (EtaToThreshold(f, dth) - base0 >= delay) break;
            }
            // Few, steady speed instructions (7110.65 5-7-1: the minimum necessary, no alternating; 20 Nov, CYUL: ACA336
            // and ACA376 got 12–14 each): a change of less than 10 kt is never given, and within 2½ minutes of the last
            // one only a change of 20 kt or more.
            // Kept only when the speed it has is the slower one (a little early to its slot is fixed by the trombone; too
            // fast for it, by nothing short of a break-off): any further reduction it needs is given.
            f.SlowDv = keep > 0 && keep >= dv && (keep - dv < 10 || (Time - f.SpeedAt < 150 && keep - dv < 20)) ? keep : dv;
            // More delay than speed (40 kt slower) and the trombone near the runway can take: delay vectors on the way
            // in, far out (beyond 40 nm), a few minutes at a time — never a hold.
            // Far out, the delay speed can't take is planned onto a longer real track (the way real controllers stretch
            // arrivals: a longer downwind, a wider base) before any delay vectors — one plan, made by the arrival
            // manager from the slot; close in (45 nm) the tactical spacing adjusts it from the aircraft ahead.
            if (!tactical && dv >= 40 && dth > 45 && (f.Fan is { Count: >= 3 } || f.ConeWays is { Count: >= 2 }) && Time - f.FanAt > 20)
            {
                var bySpeed0 = EtaToThreshold(f, dth) - base0;
                var whyF = $"{f.Delay:0} s delay for the sequence (number {f.Seq} for {f.Rwy.Ident}), {bySpeed0:0} s of it by speed";
                // At most two of these rebuilds in one update (25 Dec, KBOS: ten in three seconds), and none again for an
                // arrival that just got all the cone had, unless its delay grew by a minute or more.
                var want0 = f.Delay - bySpeed0;
                if (want0 > 20 && _farPicks < 2 && (Time >= f.ConeHoldUntil || double.IsNaN(f.ConeAskedSec) || want0 - f.ConeAskedSec >= 60))
                { _farPicks++; if (f.Fan is not null) FanPick(f, want0, whyF); else ConePick(f, want0, whyF); }
            }
            // At most three delay vectors for one arrival (UAL2211, 19 Nov: six in 18 minutes). Waiting for each to
            // rejoin before the next left too much delay for close in (offline rush: 23 min and 2 break-offs, not 18 and 0).
            // With the runway planner on, only straight after a planning pass (it runs just before), so the runway is the
            // one the plan has just confirmed — the planner won't move it once it's on a delay vector.
            var planOk = !Planner || ArrRwys.Count < 2 || Time == _lastPlan;
            // Not while it's still on one: a second, the other way, three minutes into the first is no controller's
            // technique (2 Dec, KBOS: DAL1608 right heading 066, then left heading 039 three minutes later).
            var onOne = f.DelayVectors > 0 && f.S < f.VectorRejoinS;
            if (!tactical && !f.InSeq && dv >= 40 && dth > 40 && Time - f.LastVector > 180 && f.DelayVectors < 2 && planOk && !onOne)   // before its sequence only, two at most (user, 25 Nov: vectors "way over used")
            {
                var bySpeed = EtaToThreshold(f, dth) - base0;
                var tromb = Trombone(f, 0, "");
                var byTrombone = double.IsNaN(tromb) || double.IsNaN(f.BaseTurnNm) ? 0 : Math.Max(0, 25 - f.BaseTurnNm) * 2 * Geo2.MPerNm / (200 * Kt) * 0.6;
                // What the longest real track would still add, at about 200 kt.
                var byFan = f.Fan is { Count: >= 3 } fn ? Math.Max(0, fn.Max(x => x.lenNm) - fn[Math.Clamp(f.FanIdx, 0, fn.Count - 1)].lenNm) * 3600 / 200 : 0;
                var left = f.Delay - bySpeed - byTrombone - byFan;
                if (left > 90)
                {
                    // Far out, as a controller stretches traffic there: 30° off course when a dogleg that wide over a
                    // longer leg covers it, else 45° (2 Dec, KBOS: four arrivals 150 nm out turned up to 57° off course
                    // at once for 60-nm doglegs, for delays a gentler one would have taken).
                    var legNm = Math.Clamp(dth - 30, 25, 80);
                    double By(double deg) => legNm * (1 / Math.Cos(deg * Math.PI / 180) - 1) * 3600 / Math.Max(200, f.Gs);
                    var needV = Math.Min(left, 300) * 0.8;
                    // With no holds, a big delay still needs the wide dogleg: 60° only when nothing gentler covers it.
                    var offDeg = needV <= By(30) ? 30 : needV <= By(45) ? 45 : 60;
                    if (Vector(f, Math.Min(left, 300), rejoinNm: legNm, maxOffDeg: offDeg, why: $"{f.Delay:0} s delay for the sequence (number {f.Seq} for {f.Rwy.Ident}), {bySpeed:0} s of it by speed")) f.DelayVectors++;
                }
            }
        }
        // Not slowed again for a small delay just after being let go (a delay wavering around 5–10 s turned it off and on).
        if (old == 0 && f.SlowDv > 0 && delay < 30 && Time - f.SpeedAt < 300) f.SlowDv = 0;
        if (f.SlowDv != old) f.SpeedAt = Time;
        if (f.SlowDv > 0 && (old == 0 || Math.Abs(f.SlowDv - old) >= 10))
        {
            _speedAssigns++;
            if (Time - f.SpeedLogAt >= 60 || Math.Abs(f.SlowDv - f.SpeedLogDv) >= 15) { f.SpeedLogAt = Time; f.SpeedLogDv = f.SlowDv; Log(f.InSeq
                ? $"{f.Callsign}: reduce speed {f.SlowDv:0} kt for the sequence (number {f.Seq} for {f.Rwy.Ident}, {delay:0} s to lose{(tactical ? $", behind {f.LeaderCs} after the base turn's share" : "")})"
                : $"{f.Callsign}: reduce speed {f.SlowDv:0} kt for spacing ({delay:0} s to lose for {f.Rwy.Ident}{(f.MitBehind is { } mb && _mit.TryGetValue(f.Rwy.Runway, out var mt) ? $", {mt.nm:0} nm in trail behind {mb}" : "")})"); }
        }
        f.Mgr = f.Phase == "holding" ? "holding" : f.SlowDv > 0 ? $"slowed {f.SlowDv:0} kt" : f.Frozen ? "sequenced" : "";
    }

    /// <summary>
    /// Path stretching (vectors): when speed can't make the gap, the arrival is turned off its route on a heading and
    /// brought back to a point further along it (its STAR, or the downwind/base it's on), the detour as long as the
    /// time it must lose — the controller's tool before a hold. Turned away from the airport side, never more than
    /// 70° off, rejoining at least 9.5 nm from the runway. False when there's not enough route left to do it.
    /// </summary>
    /// <param name="forUser">For separation from the pilot — a hard rule (the ADS-B principle: hard rules frame everything,
    /// real data decides inside them; 28 Dec flight test, KLAX: DAL508 sat 0.8–2 nm behind the pilot for ten minutes,
    /// its vectors refused as "would leave the real cone" and "would meet you" on the one side tried): the dogleg goes to
    /// the side away from the pilot, else the other side, and the real cone and turning budget don't stop it (logged).</param>
    private bool Vector(Flight f, double addSec, string why, double rejoinNm = 25, double maxOffDeg = 60, int smaller = 0, bool forUser = false, int side = 0)
    {
        // Never off the real band (the hard rule, 29 Dec): an air-core arrival is spaced by speed and the other real ways.
        if (f.AirCore) { if (_airCoreNoted.Add("novec" + f.Callsign)) Log($"{f.Callsign}: no vectors off its way ({why}) — the air core keeps it inside the real band; speed and the other real ways space it"); return false; }
        if (forUser && side == 0 && UserPos is { } up && f.Path is { } fp)
        {
            var at0 = fp.At(f.S);
            var awayRight = V2.Cross(V2.FromBearing(at0.dir), up - at0.p) > 0;   // the pilot on its left (cross > 0): away is right
            var first = awayRight ? 1 : -1;
            return Vector(f, addSec, why, rejoinNm, maxOffDeg, smaller, true, first) || Vector(f, addSec, why, rejoinNm, maxOffDeg, smaller, true, -first);
        }
        var path = f.Path!;
        var (p, dir, _) = path.At(f.S);
        var gs = Math.Max(120, f.Gs) * Kt;
        var addM = addSec * gs;
        var keptS = path.KeptS;
        var latest = f.ThrS - 9.5 * Geo2.MPerNm;
        var wantS = Math.Min(f.S + rejoinNm * Geo2.MPerNm, latest);
        // At least 8 nm of route to stretch: shorter detours are a string of little turns, not vectors.
        if (wantS - f.S < 8 * Geo2.MPerNm) return false;
        var j = -1;
        for (var i = 0; i < path.Points.Count; i++) if (keptS[i] >= wantS - 1) { j = i; break; }
        if (j < 0 || keptS[j] > latest + 1) { for (var i = path.Points.Count - 1; i >= 0; i--) if (keptS[i] <= latest && keptS[i] > f.S + 4 * Geo2.MPerNm) { j = i; break; } }
        if (j < 0) return false;
        var rj = path.Points[j];
        var L = (rj - p).Length;
        var axis = (rj - p).Unit;
        // Away from the airport as seen along the dogleg's own line (where it goes from here to where it rejoins), not
        // along the heading it has now: an arrival heading in toward the final had its dogleg thrown across the final's
        // line (13 Dec test, DAL514: out to 0.8 nm the far side at 16.7 nm, then back across to 3.3 nm this side and a
        // 90° turn in at 8.5 nm — turning off the final once established).
        // side 1: to the right of its way to the rejoin point, -1 the left (axis.Perp is the right-hand side).
        var right = side != 0 ? side > 0 : V2.Cross(axis, f.Rwy!.Threshold - p) > 0;
        var pSide = Math.Sign(f.Rwy.Offset(p));
        // A real vector: no more than 60° off the way it's flying now (user, 19 Nov: DAL1084 on WYNDE3 given headings
        // 175, 189, 232 and 010 in turn) — when the time wanted needs more than that, the most a 60° turn gives.
        V2 mid = default; var ok = false;
        for (var tries = 0; tries < 6 && addM > 20 * gs; tries++, addM *= 0.7)
        {
            var d = Math.Sqrt(Math.Pow((L + addM) / 2, 2) - Math.Pow(L / 2, 2));
            if (Math.Atan2(d, L / 2) * 180 / Math.PI > 70) continue;
            var m = p + (rj - p) * 0.5 + axis.Perp * (right ? 1 : -1) * d;
            if (Math.Abs(Geo2.Diff((m - p).Bearing, dir)) > maxOffDeg) continue;
            // Never across the final's extended line from where it is (in front of the runway), off to the far side and back.
            if (pSide != 0 && Math.Abs(f.Rwy.Offset(p)) > 0.3 * Geo2.MPerNm && f.Rwy.Along(m) < 0 && Math.Sign(f.Rwy.Offset(m)) != pSide) continue;
            // Flyable: the turn back at the dogleg's corner, and the turn onto its route again, each fit their legs at
            // the speed it flies (25° of bank) — not a turn squeezed tighter (28 Nov: DAL509 41° in 5 s at 210 kt).
            var vt = Wind.Tas(Math.Max(f.Ias, 230), f.AltFt) * Kt;
            var rt = vt * vt / (G * Math.Tan(25 * Math.PI / 180));
            var thMid = Math.Abs(Geo2.Diff((m - p).Bearing, (rj - m).Bearing)) * Math.PI / 180;
            var nextPt = j + 1 < path.Points.Count ? path.Points[j + 1] : rj + (rj - m);
            var thRj = Math.Abs(Geo2.Diff((rj - m).Bearing, (nextPt - rj).Bearing)) * Math.PI / 180;
            if (rt * Math.Tan(thMid / 2) > 0.45 * Math.Min((m - p).Length, (rj - m).Length) || rt * Math.Tan(thMid / 2) + rt * Math.Tan(thRj / 2) > 0.9 * (rj - m).Length) continue;
            mid = m; ok = true; break;
        }
        if (!ok) return false;
        addSec = addM / gs;
        var after = new List<V2> { mid, rj };
        var oldS = keptS[j];
        for (var i = j + 1; i < path.Points.Count; i++) after.Add(path.Points[i]);
        var (pts, added, dropped) = WithTurn(p, dir, after, f.Ias, f.AltFt);
        if (dropped > 0) return false;   // the dogleg's corner is inside the turn: not a vector it can fly
        // Checked against where the user will be before it's given (13 Dec: QXE2016's dogleg put it 2.5 nm behind him).
        if (PlannedMeetUser(f, pts) is { } vm)
        {
            if (f.RefusedNote != "vmeet") { f.RefusedNote = "vmeet"; Log($"{f.Callsign}: vectors held ({why}) — the dogleg would meet {vm}"); }
            return false;
        }
        var rjIdx = 2 + added;
        var oldLimits = f.SpeedLimits.Where(l => l.S > oldS).Select(l => (off: l.S - oldS, l.Kt)).ToList();
        var thrIndex = pts.Count - 2;
        // Delay vectors only where real traffic is vectored (user, 6 Dec: inside the real-data cone).
        if (f != UserArr && !forUser && ConeFor(f.Rwy!) is { } vcone)
        {
            var cur = new List<V2> { p };
            for (var qi = 0; qi < path.Points.Count; qi++) if (path.KeptS[qi] > f.S) cur.Add(path.Points[qi]);
            if (ConeOut(vcone, pts, f.Rwy!) > ConeOut(vcone, cur, f.Rwy!) + 0.5)
            {
                // A smaller dogleg may stay inside (user, 8 Dec: close in — slow down, extend the downwind, a dogleg
                // inside the cone, and only then break off): down to 40% of the time wanted, in steps.
                if (smaller < 2 && addSec > 40) return Vector(f, addSec * 0.65, why, rejoinNm, maxOffDeg, smaller + 1, forUser, side);
                if (f.RefusedNote != "cone") { f.RefusedNote = "cone"; Log($"{f.Callsign}: no vectors for spacing — the dogleg would leave the real cone; speed and the way in take the delay"); }
                f.LastVector = Time;
                return false;
            }
        }
        // A turning budget (user, 15 Dec, NAS Peak at KLAX: arrivals to 24R from the northwest fly the real downwind
        // pattern — about 230° of turning — and then got spacing doglegs on top, 360–400° in all against 258° at most
        // for real arrivals): not past what real arrivals to this runway turn within 30 nm (98 in 100); speed and a
        // longer downwind take the delay instead, and the order the rest.
        if (f != UserArr && !forUser && ShapeReference("arrival", f.Rwy!) is { N: >= 30 } tref)
        {
            var flown = f.Flown.Where(q => (q.p - f.Rwy!.Threshold).Length < TrackShape.RadiusNm * Geo2.MPerNm).Select(q => q.p).ToList();
            var whole = flown.Concat(pts.Take(thrIndex + 1)).ToList();
            var turn = whole.Count >= 3 ? TrackShape.Turning(TrackShape.Resample(TrackShape.Inside(whole, f.Rwy!.Threshold, true))) : 0;
            if (turn > tref.TurnP98)
            {
                if (f.RefusedNote != "turns") { f.RefusedNote = "turns"; Log($"{f.Callsign}: no vectors for spacing — it would turn {turn:0}° in all, more than real arrivals to {f.Rwy!.Ident} do ({tref.TurnP98:0}° at most); speed and a longer downwind take the delay"); }
                f.LastVector = Time;
                return false;
            }
        }
        if (RouteProblem(pts, thrIndex, f.Rwy!) is { } bad)
        {
            _routesRefused++;
            if (f.RefusedNote != "vectors") { f.RefusedNote = "vectors"; Log($"{f.Callsign}: route refused — vectors for spacing: {bad}; keeps its way in"); }
            f.LastVector = Time;
            return false;
        }
        f.Path = AirPath(pts, i => i >= thrIndex ? 1 : i <= rjIdx ? f.Ias : 180, f.AltFt, from: f);
        f.ThrS = f.Path.PointS[thrIndex];
        var at = f.Path.PointS[rjIdx];
        f.VectorRejoinS = at;
        f.DetourSec += addSec;
        f.SpeedLimits = oldLimits.Select(l => (at + l.off, l.Kt)).ToList();
        ShiftRestrictions(f, oldS, at);
        f.S = 0;
        ReapplyRealBand(f, at);   // the real heights afresh from where it rejoins (13 Dec)
        f.LastVector = Time;
        f.Mgr = "vectored";   // keeps its place in the landing order (the detour is how it gets there)
        _vectors++;
        var hdg = (mid - p).Bearing;
        var back = f.Fixes.FirstOrDefault(x => Math.Abs(x.S - at) < 300).Fix;
        Log($"{f.Callsign}: vectors for spacing ({why}): turn {(V2.Cross(V2.FromBearing(dir), mid - p) > 0 ? "left" : "right")} heading {Geo2.Norm(hdg):000}, back {(back is { Length: > 0 } ? "direct " + back : "on course")} in {(at / Geo2.MPerNm):0} nm (+{addSec:0} s)");
        return true;
    }


    /// <summary>
    /// The trombone (user, 17 Nov: "a downwind to final is very fluid and dynamic … LAIA has to use more of its forms of
    /// creating separation and adjust better"): an arrival with a downwind and base still ahead has its base turn moved
    /// all the time — further out to lose time behind the aircraft ahead, earlier to close up a gap that's too big —
    /// rather than being held or vectored off. The downwind and the final each get longer (or shorter) by the same
    /// amount; the base stays at right angles to the final, the intercept angle as before, the join on the final where it
    /// was. The base turn stays at least 1 nm ahead of the aircraft, beyond the join, and no more than 25 nm out.
    /// Returns the seconds it could NOT absorb (0 when done; NaN when there's no downwind and base ahead).
    /// </summary>
    private double Trombone(Flight f, double addSec, string why)
    {
        if (f.AirCore) return AirCoreRetime(f, addSec, why);
        var path = f.Path!; var rwy = f.Rwy!;
        var nm = Geo2.MPerNm;
        var pts0 = path.Points; var keptS = path.KeptS;
        var first = -1;
        for (var i = 0; i < pts0.Count; i++) if (keptS[i] > f.S + 1) { first = i; break; }
        if (first < 0) return double.NaN;
        // The base leg ahead: turn base (A), end of base (B), the join on the final (C).
        var ia = -1;
        for (var i = first; i + 2 < pts0.Count; i++)
        {
            V2 A = pts0[i], B = pts0[i + 1], C = pts0[i + 2];
            double aA = rwy.Along(A), aB = rwy.Along(B), aC = rwy.Along(C), oA = rwy.Offset(A), oB = rwy.Offset(B);
            if (Math.Abs(rwy.Offset(C)) > 0.3 * nm || aC > -1 * nm) continue;
            if (Math.Abs(aA - aB) > 0.6 * nm || Math.Abs(oA) - Math.Abs(oB) < 0.8 * nm || Math.Sign(oA) != Math.Sign(oB) || aA > aC) continue;
            // Reached along a downwind: the leg into the base turn runs away from the runway, beside it.
            var prev = i > first ? pts0[i - 1] : f.Pos;
            var leg = A - prev;
            if (leg.Length > 300 && V2.Dot(leg.Unit, rwy.Dir) > -0.5) continue;
            ia = i; break;
        }
        if (ia < 0) { f.BaseTurnNm = double.NaN; return CurvedTrombone(f, addSec, why); }
        V2 pA = pts0[ia], pB = pts0[ia + 1], pC = pts0[ia + 2];
        var side = Math.Sign(rwy.Offset(pA));
        var dw = Math.Abs(rwy.Offset(pA));
        var baseNm = -rwy.Along(pA) / nm;
        var joinNm = -rwy.Along(pC) / nm;
        var tanI = Math.Abs(rwy.Offset(pB)) / Math.Max(0.5 * nm, rwy.Along(pC) - rwy.Along(pB));
        f.BaseTurnNm = baseNm;
        // Ground speed over the stretch it changes: downwind and final speeds.
        var gs = Math.Max(140, (Math.Min(f.Gs, 230) + f.P.Vapp + 20) / 2) * Kt;
        var minNm = Math.Max(joinNm + 1.5, -rwy.Along(f.Pos) / nm + 1.0);
        // As far as controllers really stretch this flow's base (its 90th percentile, and a little more), when known;
        // else 25 nm.
        var maxNm = f != UserArr && ConeFor(rwy) is not null ? 30.0
            : FlowFor(rwy, f.FlowSector) is { BaseP90: var p90 } && !double.IsNaN(p90) ? Math.Clamp(p90 + 2, 12, 30) : 20.0;   // with no real data, no further out than 20 nm (CI, 26 Dec: a 24 nm base turn flown 1 nm wide)
        var wantNm = baseNm + addSec * gs / 2 / nm;
        if (minNm > maxNm) return double.NaN;   // still further out than any base turn could be: nothing to move yet
        // Out a step at a time (4 nm an update, every 8 s or more) — a single odd reading can't throw an aircraft 12 nm
        // out at once.
        if (wantNm > baseNm + 4) wantNm = baseNm + 4;
        // Once it is turning base or about to (within 1.5 nm of the turn along its path), the base turn isn't brought in:
        // speed does the rest (22 Nov, KMSP: SWA4367 turned base, then a base turn moved behind it sent it round a loop
        // to rejoin). Further out it may still be pushed out (a downwind is extended until the turn).
        var newNm = Math.Clamp(wantNm, minNm, maxNm);
        // ... and never brought in once it is that close: a base turn moved in behind it means a turn back.
        if (newNm < baseNm && keptS[ia] - f.S < 1.5 * nm) return addSec;
        // Never pushed out when it isn't short: an aircraft already near its base turn turns there (it would otherwise
        // ride the "1 nm ahead" limit down an endless downwind).
        if (addSec <= 0 && newNm > baseNm) newNm = baseNm;
        if (addSec > 0 && newNm < baseNm) newNm = baseNm;
        if (Math.Abs(newNm - baseNm) < 0.3) return Math.Abs(wantNm - newNm) * 2 * nm / gs * Math.Sign(addSec);
        var left = new V2(-rwy.Dir.Y, rwy.Dir.X);
        var thr = rwy.Threshold;
        // The base leg keeps room for its two turns (onto the base, then onto the intercept) at about 200 kt — as the
        // first build of the way in does (30 Nov: the end of the base moved out with the base turn until the base was
        // 0.9 nm long, and the aircraft flew a mile wide of it).
        var icptDeg = Math.Atan(tanI) * 180 / Math.PI;
        // The turns' size as the path will draw them: 200 kt at its height with any tailwind on the downwind, base or
        // final added (14 Dec test, AAL505: a 2.4 nm base at 4,000 ft with a tailwind, two turns of 1.8 nm, flown a
        // mile wide).
        var bw = WindAt(f.AltFt);
        var bTail = new[] { rwy.Heading + 180, rwy.Heading + 90, rwy.Heading - 90, rwy.Heading }.Max(h => Math.Max(0, -bw.Headwind(h)));
        var bv = (Wind.Tas(200, f.AltFt) + bTail) * Kt;
        var bR = Math.Max(1.45 * nm, bv * bv / (G * Math.Tan(25 * Math.PI / 180)));
        var baseRoom = bR * (1 + Math.Tan((90 - icptDeg) * Math.PI / 360));
        (List<V2> pts, int newA) Build(double atNm)
        {
            var eOff = Math.Clamp(Math.Min((atNm - joinNm) * nm * tanI, dw - baseRoom), 0.8 * nm, 4 * nm);
            var a = thr + left * (side * dw) - rwy.Dir * (atNm * nm);
            var b = thr + left * (side * eOff) - rwy.Dir * (atNm * nm);
            var l = new List<V2> { f.Pos };
            for (var i = first; i < ia; i++)
                if (rwy.Along(pts0[i]) > rwy.Along(a) + 200) l.Add(pts0[i]);   // downwind points beyond the new base turn go
            var k = l.Count;
            l.Add(a); l.Add(b);
            for (var i = ia + 2; i < pts0.Count; i++) l.Add(pts0[i]);
            return (l, k);
        }
        // The turn onto the leg to the base turn (from the leg it's on, or its heading).
        double TurnInto(List<V2> l, int k)
        {
            var p = l[k - 1];
            if ((l[k] - p).Length < 300) return 0;
            var inb = k >= 2 && (p - l[k - 2]).Length > 300 ? (p - l[k - 2]).Bearing : f.Heading;
            return Math.Abs(Geo2.Diff((l[k] - p).Bearing, inb));
        }
        var (pts, newA) = Build(newNm);
        // A base turn moved out behind where the way in already turns towards the final (30 Nov, KORD: WYNDE3 arrivals
        // turned off at FIYER, 16 nm out, had their base turn put at 24.8 nm — in to 16, back out to 25, in again): it
        // goes out only as far as a turn of 80° or less onto the way there allows — a wider base, as a controller gives
        // — and speed does the rest.
        if (newNm > baseNm && TurnInto(pts, newA) > 80)
        {
            var at = newNm;
            var floorNm = Math.Max(baseNm + 0.3, minNm);
            while (at - 0.25 >= floorNm && TurnInto(Build(at).pts, Build(at).newA) > 80) at -= 0.25;
            if (TurnInto(Build(at).pts, Build(at).newA) > 80) return addSec;
            newNm = at;
            (pts, newA) = Build(newNm);
        }
        // Only as far as the real-data cone allows (user, 6 Dec): a base turn moved out (or in) beyond where real traffic
        // is turned goes back towards where it was, half a mile at a time, until it's inside — else speed does the rest.
        if (f != UserArr && ConeFor(rwy) is { } tcone)
        {
            var cur = new List<V2> { f.Pos };
            for (var i = first; i < pts0.Count; i++) cur.Add(pts0[i]);
            var oldOut = ConeOut(tcone, cur, rwy);
            if (ConeOut(tcone, pts, rwy) > oldOut + 0.5)
            {
                var at = newNm; var step = newNm > baseNm ? -0.5 : 0.5; var found = false;
                while (Math.Abs(at - baseNm) > 0.4)
                {
                    at += step;
                    var b = Build(at);
                    if (ConeOut(tcone, b.pts, rwy) <= oldOut + 0.5) { newNm = at; (pts, newA) = b; found = true; break; }
                }
                if (!found) { f.LastTrombone = Time; return addSec; }
            }
        }
        var nA = pts[newA];
        // Never a new way that starts by turning back (more than 100° from where it's heading) or loops (more than 300°
        // of turning in its next 15 nm): that change isn't made.
        if (newNm < baseNm && pts.Count > 1 && (pts[1] - pts[0]).Length > 300 && Math.Abs(Geo2.Diff((pts[1] - pts[0]).Bearing, f.Heading)) > 100) return addSec;
        var oldAS = keptS[ia];
        var thrIndex = pts.Count - 2;
        if (RouteProblem(pts, thrIndex, rwy) is { } bad)
        {
            _routesRefused++;
            // Once per arrival (the next look at its downwind comes 8 s later and would say the same).
            if (f.RefusedNote != "base") { f.RefusedNote = "base"; Log($"{f.Callsign}: route refused — base turn at {newNm:0.0} nm: {bad}; keeps its way in"); }
            f.LastTrombone = Time;
            return double.NaN;
        }
        var oldS = f.S;
        var oldLimits = f.SpeedLimits.Where(l => l.S > oldS).ToList();
        var oldAlt = f.AltLimits.Where(c => c.S > oldS).ToList();
        var oldChecks = f.Checks.Where(c => c.S > oldS).ToList();
        var oldFixes = f.Fixes.Where(c => c.S > oldS).ToList();
        f.Path = AirPath(pts, i => i >= thrIndex ? 1 : i == 0 ? Math.Max(f.Ias, 160) : Math.Clamp(f.Ias, 200, 250), f.AltFt, from: f);   // turns planned at the speed it flies out there (CI, 26 Dec: a base turn 24 nm out flown 1 nm wide)
        var newAS = f.Path.PointS[newA];   // by the point given (the path may add or merge points of its own)
        double Map(double sOld) => sOld <= oldAS ? sOld - oldS : sOld - oldAS + newAS;
        f.SpeedLimits = oldLimits.Select(l => (Map(l.S), l.Kt)).ToList();
        f.AltLimits = oldAlt.Select(c => (Map(c.S), c.Min, c.Max)).ToList();
        f.Checks = oldChecks.Select(c => (Map(c.S), c.Fix, c.Min, c.Max, c.Kt)).ToList();
        f.Fixes = oldFixes.Select(c => (Map(c.S), c.Fix)).ToList();
        f.ThrS = f.Path.PointS[thrIndex];
        f.S = 0;
        ReapplyRealBand(f);   // the real heights for the new, longer way in, not the old ones mapped onto it (13 Dec)
        f.EtaAt = -99;
        f.LastTrombone = Time;
        f.BaseTurnNm = newNm;
        f.Mgr = newNm > baseNm ? "downwind extended" : "base turn early";
        if (Math.Abs(newNm - f.TromboneLoggedNm) >= 1.5 || double.IsNaN(f.TromboneLoggedNm))
        {
            f.TromboneLoggedNm = newNm;
            _trombones++;
            Log($"{f.Callsign}: {(newNm > baseNm ? "downwind extended" : "turn base earlier")}, base turn now {newNm:0.0} nm out (was {baseNm:0.0}) — {why}");
        }
        return (wantNm - newNm) * 2 * nm / gs;
    }
    private int _trombones;

    /// <summary>The closest two arrivals to the same runway come in the next 2 minutes, both flown as planned (nm), and
    /// whether that's inside 3 nm and 1,000 ft — positions where both are lined up on the final in order don't count.</summary>
    private (double nm, bool loss) PredictedGap(Flight f, Flight leader, double dth)
    {
        var nm = Geo2.MPerNm; var r = f.Rwy!;
        bool Lined(V2 q) => Math.Abs(r.Offset(q)) < 0.6 * nm && r.Along(q) < 0 && r.Along(q) > -15 * nm;
        double best = double.PositiveInfinity; var loss = false;
        var gf = Math.Max(120, f.Gs) * Kt; var gl = Math.Max(120, leader.Gs) * Kt;
        for (var t = 10.0; t <= 120; t += 10)
        {
            var sf = f.S + gf * t; var sl = leader.S + gl * t;
            if (sf >= f.ThrS || sl >= leader.ThrS) break;
            var pf = f.Path!.At(Math.Min(f.Path.Length, sf)).p; var pl = leader.Path!.At(Math.Min(leader.Path.Length, sl)).p;
            if (Lined(pf) && Lined(pl)) continue;
            var d = (pf - pl).Length / nm;
            var zf = f.AltFt + Math.Clamp(f.Vs, -3000, 3000) * t / 60; var zl = leader.AltFt + Math.Clamp(leader.Vs, -3000, 3000) * t / 60;
            if (d < best) best = d;
            if (d < 3 && Math.Abs(zf - zl) < 1000) loss = true;
        }
        return (best, loss);
    }

    /// <summary>
    /// The downwind extended on a curved way in (agreed 26 Dec, KBOS: AAL469, 49 s short on a real-track path north beside
    /// the airport, got a dogleg instead — the trombone only knew a square downwind/base corner, and real-track paths turn
    /// in on a curve): the point where the way in stops heading out beside the runway and turns in is found; the aircraft
    /// keeps going out that way for longer and turns in along the same curve, moved further out, onto a longer final —
    /// half the time to lose each way, 4 nm at a time, no further out than controllers really turn this flow, inside the
    /// real-data cone. NaN when the way ahead has no such outbound leg beside the runway (or nothing to lose).
    /// </summary>
    private double CurvedTrombone(Flight f, double addSec, string why)
    {
        if (addSec <= 10 || f.Path is not { } path || f.Rwy is not { } rwy) return double.NaN;
        var nm = Geo2.MPerNm;
        var pts0 = path.Points; var keptS = path.KeptS;
        var first = -1;
        for (var i = 0; i < pts0.Count; i++) if (keptS[i] > f.S + 1) { first = i; break; }
        var thrIndex0 = pts0.Count - 2;
        if (first < 0 || thrIndex0 <= first + 1) return double.NaN;
        // Where it joins the final (within 0.3 nm of the centreline, more than a mile out).
        var j = -1;
        for (var i = first; i < thrIndex0; i++) if (Math.Abs(rwy.Offset(pts0[i])) < 0.3 * nm && rwy.Along(pts0[i]) < -1 * nm) { j = i; break; }
        if (j <= first) return double.NaN;
        // The turn-in point: the furthest out along the runway's line before the join.
        var k = first;
        for (var i = first; i < j; i++) if (rwy.Along(pts0[i]) < rwy.Along(pts0[k])) k = i;
        if (k <= first || keptS[k] - f.S < 1.5 * nm) return double.NaN;   // already turning in: speed does the rest
        // Reached along a downwind: beside the runway (a mile or more off its line), heading out, at least 1.5 nm of it.
        var into = pts0[k] - pts0[k - 1];
        if (Math.Abs(rwy.Offset(pts0[k])) < 1.0 * nm || into.Length < 50 || V2.Dot(into.Unit, rwy.Dir) > -0.5) return double.NaN;
        // A curve, not a corner: a sharp turn at the turn-in point (a drawn hairpin, not a real track) is left to the
        // square-pattern trombone and speed — moving a hairpin out makes a loop.
        var outOf = pts0[k + 1] - pts0[k];
        if (outOf.Length < 50 || Math.Abs(Geo2.Diff(outOf.Bearing, into.Bearing)) > 60) return double.NaN;
        var outFrom = Math.Max(rwy.Along(f.Pos), rwy.Along(pts0[first]));
        if (outFrom - rwy.Along(pts0[k]) < 1.5 * nm) return double.NaN;
        var gs = Math.Max(140, (Math.Min(f.Gs, 230) + f.P.Vapp + 20) / 2) * Kt;
        var baseNm = -rwy.Along(pts0[k]) / nm;
        var maxNm = f != UserArr && ConeFor(rwy) is not null ? 30.0
            : FlowFor(rwy, f.FlowSector) is { BaseP90: var p90 } && !double.IsNaN(p90) ? Math.Clamp(p90 + 2, 12, 30) : 20.0;
        var wantNm = addSec * gs / 2 / nm;
        var dNm = Math.Min(Math.Min(wantNm, 4), maxNm - baseNm);
        if (dNm < 0.3) return addSec;
        var outDir = rwy.Dir * -1;
        (List<V2> pts, int kNew, int thr) Build(double d)
        {
            var l = new List<V2> { f.Pos };
            for (var i = first; i <= k; i++) l.Add(pts0[i]);
            var kn = l.Count;
            for (var i = k; i <= j; i++) l.Add(pts0[i] + outDir * (d * nm));
            for (var i = j; i < pts0.Count; i++) l.Add(pts0[i]);
            return (l, kn, l.Count - 2);
        }
        var b = Build(dNm);
        if (f != UserArr && ConeFor(rwy) is { } tcone)
        {
            var cur = new List<V2> { f.Pos };
            for (var i = first; i < pts0.Count; i++) cur.Add(pts0[i]);
            var oldOut = ConeOut(tcone, cur, rwy);
            while (ConeOut(tcone, b.pts, rwy) > oldOut + 0.5)
            {
                dNm -= 0.5;
                if (dNm < 0.3) { f.LastTrombone = Time; return addSec; }
                b = Build(dNm);
            }
        }
        if (TotalTurn(b.pts, 25 * nm) > 300) { f.LastTrombone = Time; return double.NaN; }
        if (RouteProblem(b.pts, b.thr, rwy) is { } bad)
        {
            _routesRefused++;
            if (f.RefusedNote != "cbase") { f.RefusedNote = "cbase"; Log($"{f.Callsign}: route refused — downwind extended {dNm:0.0} nm on its curved way in: {bad}; keeps its way in"); }
            f.LastTrombone = Time;
            return double.NaN;
        }
        var oldS = f.S; var oldKS = keptS[k];
        var oldLimits = f.SpeedLimits.Where(l => l.S > oldS).ToList();
        var oldAlt = f.AltLimits.Where(c => c.S > oldS).ToList();
        var oldChecks = f.Checks.Where(c => c.S > oldS).ToList();
        var oldFixes = f.Fixes.Where(c => c.S > oldS).ToList();
        f.Path = AirPath(b.pts, i => i >= b.thr ? 1 : i == 0 ? Math.Max(f.Ias, 160) : Math.Clamp(f.Ias, 200, 250), f.AltFt, from: f);
        var newKS = f.Path.PointS[b.kNew];
        double Map(double sOld) => sOld <= oldKS ? sOld - oldS : sOld - oldKS + newKS;
        f.SpeedLimits = oldLimits.Select(l => (Map(l.S), l.Kt)).ToList();
        f.AltLimits = oldAlt.Select(c => (Map(c.S), c.Min, c.Max)).ToList();
        f.Checks = oldChecks.Select(c => (Map(c.S), c.Fix, c.Min, c.Max, c.Kt)).ToList();
        f.Fixes = oldFixes.Select(c => (Map(c.S), c.Fix)).ToList();
        f.ThrS = f.Path.PointS[b.thr];
        f.S = 0;
        ReapplyRealBand(f);
        f.EtaAt = -99;
        f.LastTrombone = Time;
        f.BaseTurnNm = baseNm + dNm;
        f.Mgr = "downwind extended";
        _trombones++;
        Log($"{f.Callsign}: downwind extended {dNm:0.0} nm on its curved way in, turning in {baseNm + dNm:0.0} nm out (was {baseNm:0.0}) — {why}");
        return Math.Max(0, (wantNm - dNm) * 2 * nm / gs);
    }

    private int _vectors, _speedAssigns, _breakoffs;
    private readonly Dictionary<int, (Flight f, double t)> _lastLanding = new();
    private readonly List<double> _gapExcess = new();
    private int _gapsShort;

    /// <summary>At touchdown: the gap behind the previous landing on the same runway against the gap needed.</summary>
    private string LandingGapReport(Flight f)
    {
        if (f.Rwy is null) return "";
        var key = f.Rwy.Runway;
        var res = "";
        if (_lastLanding.TryGetValue(key, out var prev) && Time - prev.t < 600)
        {
            var gap = Time - prev.t;
            var need = ThresholdGapNeeded(prev.f, f, forDepartures: false);
            _gapExcess.Add(gap - need); if (_gapExcess.Count > 200) _gapExcess.RemoveAt(0);
            if (gap < need - 5) _gapsShort++;
            res = $"; {gap:0} s behind {prev.f.Callsign} (needed {need:0})";
        }
        _lastLanding[key] = (f, Time);
        return res;
    }

    private string _rwySig = "";

    /// <summary>
    /// The runways in use changed (the real ATIS turned the airport round, or the wind): as controllers do, arrivals
    /// close in (25 nm or less) finish on the runway they were given; the others get a runway now in use, with the
    /// STAR ending and approach for it, from where they are. Departures not yet lining up get a departure runway now
    /// in use and taxi to it from where they are (those still at the gate simply get the new runway).
    /// </summary>
    private void FlowChanged()
    {
        int arr = 0, dep = 0, replan = 0;
        foreach (var f in Flights.ToList())
        {
            if (f.Done || f.Rwy is null) continue;
            // Still on a runway in use, 25 nm or more out: planned again with the others on the new set — a runway just
            // opened takes its share (21 Nov, KATL: 09R and 10 opened at 15:23 behind a 30-deep queue for 08L, but those
            // on delay vectors kept 08L — 29 landed on 08L afterwards against 6 and 4). Its first plan again: free.
            if (f.Kind == "arrival" && !f.OnGround && f.Phase == "arriving" && ArrRwys.Contains(f.Rwy) && (f.ThrS - f.S) / Geo2.MPerNm > 25 && !f.InSeq && f != UserArr && !f.Test)
            { f.ReplanFree = true; f.Planned = false; replan++; }
            if (f.Kind == "arrival" && !f.OnGround && f.Phase == "arriving" && !ArrRwys.Contains(f.Rwy) && (f.ThrS - f.S) / Geo2.MPerNm > 25 && !f.InSeq && f.Path is not null)
            {
                var plan = PlanArrival(f.Other, f.Type, f.Callsign);
                if (plan.Item1 is null) continue;
                f.Rwy = plan.Item1; f.StarPick = plan.Item2;
                f.Frozen = false; f.SlowDv = 0;
                BuildArrivalPath(f, null, f.Pos);
                f.S = 0;
                arr++;
            }
            else if (f.Kind == "departure" && f.OnGround && !DepRwys.Contains(f.Rwy) && f.Phase is "boarding" or "pushback" or "engine start" or "taxi" or "holding short")
            {
                var r = DepartureRunwayFor(f);
                if (r is null || r == f.Rwy) continue;
                f.Rwy = r;
                f.DepPlan = null; f.DepCourse = double.NaN;
                if (f.Phase is "taxi" or "holding short")
                {
                    var hold = PickRunwayEntry(r, out var entry, f.Pos);
                    f.HoldNode = hold; f.EntryNode = entry; f.StartNode = -1;
                    if (StartTaxiOut(f)) dep++;
                }
                else
                {
                    // Still at the gate or pushing back: its hold line moves to the new runway too (it would otherwise
                    // taxi to the old one and roll from there).
                    var hold = PickRunwayEntry(r, out var entry, f.Pos);
                    if (hold >= 0) { f.HoldNode = hold; f.EntryNode = entry; }
                    dep++;
                }
            }
        }
        Log($"Runway change at {Apt.Icao}: landing {string.Join(", ", ArrRwys.Select(e => e.Ident))}, departing {string.Join(", ", DepRwys.Select(e => e.Ident))} — {arr} arrival{(arr == 1 ? "" : "s")} and {dep} departure{(dep == 1 ? "" : "s")} given the new runways{(replan > 0 && ArrRwys.Count > 1 ? $", {replan} planned again across the runways now in use" : "")}; arrivals in the landing sequence (40 nm / 8,000 ft) or within 25 nm keep their runway");
        // The planned changeover (plan, Phase 4): the last arrival to the old runways and the first to the new.
        var lastOld = Flights.Where(f => !f.Done && f.Kind == "arrival" && !f.OnGround && f.Rwy is not null && !ArrRwys.Contains(f.Rwy) && f != UserArr)
            .OrderByDescending(f => f.ThrS - f.S).FirstOrDefault();
        var firstNew = Flights.Where(f => !f.Done && f.Kind == "arrival" && !f.OnGround && f.Rwy is not null && ArrRwys.Contains(f.Rwy) && f != UserArr)
            .OrderBy(f => f.ThrS - f.S).FirstOrDefault();
        if (lastOld is not null || firstNew is not null)
            Log($"Runway change at {Apt.Icao}: the last arrival to the old runway{(lastOld is null ? " — none, it's clear" : $" is {lastOld.Callsign} on {lastOld.Rwy!.Ident} ({(lastOld.ThrS - lastOld.S) / Geo2.MPerNm:0} nm out)")}; the first to the new {(firstNew is null ? "— none yet" : $"is {firstNew.Callsign} on {firstNew.Rwy!.Ident} ({(firstNew.ThrS - firstNew.S) / Geo2.MPerNm:0} nm out)")}");
        _changeNote = (Time, string.Join("/", ArrRwys.Select(e => e.Ident)), string.Join("/", DepRwys.Select(e => e.Ident)), lastOld?.Callsign);
    }

    /// <summary>The last runway change, for the user's notice: when, landing, departing, the last arrival the old way.</summary>
    private (double at, string land, string dep, string? lastOld)? _changeNote;

    /// <summary>For the control page: what the arrival manager has done and how well the landings were spaced.</summary>
    public string? ArrivalManagerSummary
    {
        get
        {
            var gaps = _gapExcess.Count == 0 ? "" : $"landings {_gapExcess.Average():+0;-0} s on average beyond the gap needed ({_gapsShort} short)";
            var acts = $"{_speedAssigns} speed reductions, {_trombones} downwind changes, {_rwySwitches} runway moves, {_vectors} vectors, {_breakoffs} break-offs";
            return gaps.Length == 0 && _speedAssigns + _vectors + _trombones + _rwySwitches + _breakoffs == 0 ? null : (gaps.Length > 0 ? gaps + "; " : "") + acts + (SlotSummary is { } ss ? "; " + ss : "");
        }
    }

    /// <summary>Departures waiting to go: at the hold line for a while, or lined up and kept waiting.</summary>
    /// <summary>Departures waiting at, or predicted ready within 3 minutes for, a runway that matches.</summary>
    private bool DeparturesFor(Func<int, bool> runway) => Flights.Any(o => o.Kind == "departure" && !o.Done && o.OnGround && o.Rwy is not null && runway(o.Rwy.Runway)
        && ((o.Phase == "holding short" && Time - o.PhaseTime > 40) || (o.Phase is "lined up" or "lining up" && Time - o.PhaseTime > 20)
            || (o.Phase == "taxi" && !double.IsNaN(o.ReadyAt) && o.ReadyAt - Time < 180)));


    private bool RunwayBusy(int runway, Flight self) =>
        UserOnRunway(runway) || Flights.Any(o => o != self && !o.Done && (o.Reserve == runway || (o.OnRunway == runway && !(o.Kind == "departure" && !o.OnGround))));

    /// <summary>The user is on this runway (on the ground, on the strip): nobody lines up, takes off or lands on it.</summary>
    private bool UserOnRunway(int runway)
    {
        if (!UserOnGround || UserPos is not { } u) return false;
        foreach (var r in Apt.Ends)
        {
            if (r.Runway != runway) continue;
            var along = r.Along(u);
            // On the runway itself (its half width + 10 m, between its ends): a box 45 m either side and 60 m past each
            // end also caught the user holding short at a runway's end (20 Nov, KLAS: no 01R departure for 7 minutes
            // while the user waited near its end; SWA2617 lined up the moment the user moved).
            if (Math.Abs(r.Offset(u)) < r.WidthM / 2 + 10 && along > -10 && along < r.LengthM + 10) return true;
        }
        return false;
    }

    /// <summary>Seconds until the next arrival reaches this runway (infinity if none).</summary>
    private double ArrivalEta(int runway)
    {
        var best = double.PositiveInfinity;
        foreach (var o in Flights)
        {
            if (o.Kind != "arrival" || o.OnGround || o.Rwy is null || o.Rwy.Runway != runway || o.Phase == "go-around") continue;
            var d = o.ThrS - o.S;
            if (d < -300) continue;
            best = Math.Min(best, Math.Max(0, d) / Math.Max(30, o.Gs * Kt));
        }
        // The user, landing on this runway (user, 13 Nov: LAIA "sent a plane right at me like I wasn't there").
        if (UserArr is { Rwy: { } ur } me && ur.Runway == runway && !double.IsNaN(me.EtaSec)) best = Math.Min(best, Math.Max(0, me.EtaSec));
        return best;
    }

    private readonly HashSet<string> _vecNoteLogged = new();
    private object? _rexFor;
    private readonly Dictionary<string, Dictionary<int, int>> _rex = new();

    /// <summary>Real turn-offs from a runway: each learned taxi-in's first position off it, put on the nearest of the
    /// runway's exits (within 250 m of where the exit leaves it), counted per exit; null with fewer than 20.</summary>
    public Dictionary<int, int>? RealExits(RunwayEnd rwy)
    {
        if (Learned is not { Taxi.Count: > 0 } lp) return null;
        if (!ReferenceEquals(_rexFor, lp)) { _rexFor = lp; _rex.Clear(); }
        var key = rwy.Ident;
        if (!_rex.TryGetValue(key, out var res))
        {
            res = new Dictionary<int, int>();
            var offs = Apt.RunwayLinks(rwy.Runway).Select(l => l.off).Distinct().ToList();
            foreach (var t in lp.Taxi)
            {
                if (t.Kind != "arrival" || t.Runway != rwy.Ident || t.Points.Count == 0) continue;
                var p0 = Apt.ToXY(t.Points[0][0], t.Points[0][1]);
                var best = -1; var bd = 250.0;
                foreach (var o in offs) { var d = (Apt.Nodes[o] - p0).Length; if (d < bd) { bd = d; best = o; } }
                if (best >= 0) res[best] = res.GetValueOrDefault(best) + 1;
            }
            _rex[key] = res;
        }
        return res.Values.Sum() >= 20 ? res : null;
    }

    /// <summary>The last landings (runway number, callsign, type, time), for the user's own landing line.</summary>
    internal readonly List<(int rwy, string cs, Flight f, double t)> RecentLandings = new();
    private void StartRollout(Flight f)
    {
        var rwy = f.Rwy!;
        f.OnGround = true;
        f.Vs = 0;
        f.SetPhase("landing roll", Time);
        RecentLandings.Add((rwy.Runway, f.Callsign, f, Time));
        if (RecentLandings.Count > 50) RecentLandings.RemoveAt(0);
        var tdAlong = rwy.Along(f.Pos);
        var v0 = f.Gs * Kt;
        var pts = new List<V2> { f.Pos };
        List<int>? route = null;
        var offset = 0;
        AirportModel.ParkingSpot? gate = null;
        if (Apt.HasGround && !RunwayOnly)
        {
            gate = FindGate(f.P, f.Airline, f.Brand, f.Callsign);
            // Exits on the terminal side (where the gate is) first, then the first one the aircraft can make
            // with normal braking (about 2 m/s²): a high-speed exit is taken at about 45 kt, a 90° one at about 20 kt.
            var side = gate is null ? 0 : Math.Sign(rwy.Offset(gate.P));
            // Not every landing brakes the same (user, 21 Nov, KATL: "a lot exiting the runway at the same spot … a bit
            // too frequent"): most at about 2.4 m/s², about one in six gently (the next exit or so), one in thirty a
            // long roll; heavies a little gentler.
            // Only with room behind (21 Nov, KPHL: DAL2703 went around 90 s behind SWA2463 still on its long roll-out —
            // the spacing assumes a normal one): the next arrival to this runway 2½ minutes or more out (3 for a long
            // roll), as pilots expedite with traffic close behind.
            var u0 = Rng.NextDouble();
            var nextIn = Flights.Where(o => o != f && o.Kind == "arrival" && !o.Done && !o.OnGround && o.Rwy?.Runway == rwy.Runway && !double.IsNaN(o.EtaSec))
                .Select(o => o.EtaSec).DefaultIfEmpty(double.MaxValue).Min();
            if (UserArr is { Done: false, OnGround: false } ua && ua.Rwy?.Runway == rwy.Runway && !double.IsNaN(ua.EtaSec)) nextIn = Math.Min(nextIn, ua.EtaSec);
            if (u0 >= 0.97 && nextIn < 180) u0 = 0.9;
            if (u0 >= 0.80 && nextIn < 150) u0 = 0.5;
            var decel = 2.4 * (u0 < 0.80 ? 0.9 + 0.2 * Rng.NextDouble() : u0 < 0.97 ? 0.65 + 0.15 * Rng.NextDouble() : 0.5 + 0.1 * Rng.NextDouble()) * (u0 >= 0.80 && f.P.Heavy ? 0.9 : 1.0);
            double Needed(double dot) { var vx = dot > 0.5 ? ExitSpeedFast : ExitSpeedSquare; return tdAlong + Math.Max(250, (v0 * v0 - vx * vx) / (2 * decel)); }
            var links = Apt.RunwayLinks(rwy.Runway)
                .Select(l => (l.on, l.off, along: rwy.Along(Apt.Nodes[l.on]), dir: (Apt.Nodes[l.off] - Apt.Nodes[l.on]).Unit))
                .Where(l => V2.Dot(l.dir, rwy.Dir) > -0.2 && l.along < rwy.LengthM + 30) // never turn back
                .ToList();
            bool WrongSide((int on, int off, double along, V2 dir) l) => side != 0 && Math.Sign(rwy.Offset(Apt.Nodes[l.off])) != side;
            var cands = links.Where(l => l.along >= Needed(V2.Dot(l.dir, rwy.Dir)))
                .OrderBy(l => WrongSide(l) ? 1 : 0).ThenBy(l => l.along).ToList();
            if (cands.Count == 0) cands = links.OrderByDescending(l => l.along).ToList();
            // Where real aircraft turned off this runway (the learned taxi-ins' first positions off it): among the exits
            // it can make, one picked in proportion to real use (user, 21 Nov: "a lot exiting the runway at the same
            // spot"); with traffic close behind, only the first two it can make (expedite).
            else if (RealExits(rwy) is { } rex)
            {
                var right = cands.Where(l => !WrongSide(l)).ToList();
                var pool = (nextIn < 150 ? (right.Count > 0 ? right : cands).OrderBy(l => l.along).Take(2) : right.Count > 0 ? right : cands).ToList();
                var w = pool.Select(l => (double)rex.GetValueOrDefault(l.off)).ToList();
                if (w.Sum() >= 10)
                {
                    var pick = Rng.NextDouble() * w.Sum(); var k = 0;
                    while (k < w.Count - 1 && pick >= w[k]) { pick -= w[k]; k++; }
                    var chosen = pool[k];
                    cands.Remove(chosen); cands.Insert(0, chosen);
                }
            }
            List<int>? taxi = null;
            (int on, int off, double along, V2 dir)? exit = null;
            foreach (var c in cands.Take(5))
            {
                exit ??= c;
                if (gate is null) break;
                taxi = Apt.Route(c.off, gate.Access, ActiveRunways(), null, TaxiCost(f));
                if (taxi is not null) { exit = c; break; }
            }
            if (taxi is null) gate = null;
            if (exit is { } x)
            {
                var exName = Apt.Adj[x.off].FirstOrDefault(e => e.Type == 1 && e.Name.Length > 0)?.Name;
                f.ExitNote = $"; turning off {(exName is null ? "" : "at " + exName + " ")}{x.along:N0} m down{(nextIn < 600 ? $" (next arrival {nextIn:0} s behind)" : "")}";
                pts.Add(rwy.Threshold + rwy.Dir * x.along);
                route = new List<int> { x.on };
                route.AddRange(taxi ?? new List<int> { x.off });
                offset = 2;
                pts.AddRange(route.Select(n => Apt.Nodes[n]));
                if (gate is not null) LeadIntoGate(pts, route, offset, gate, f.P);
            }
        }
        if (pts.Count == 1) pts.Add(rwy.FarEnd);
        SetGroundPath(f, pts, route, offset, 45);
        f.Spot = gate;
        f.MaxKt = 30;
        f.Reverse = false;
    }

    // ------------------------------------------------------------------ per-flight update

    private void Advance(Flight f, double dt)
    {
        switch (f.Phase)
        {
            case "parked":
                if (f.Kind == "arrival") f.Kind = "parked";
                break;
            case "at gate":
                f.Lights = Nav | Beacon | Logo;
                if (Time - f.PhaseTime > 25) { f.Kind = "parked"; f.SetPhase("parked", Time); f.Lights = Nav | Logo | Cabin; f.ArrivedAt = Time; f.Overnight = NightNow; }
                break;
            case "boarding":
                f.Lights = Nav | Logo | Cabin;
                f.Timer -= dt;
                if (f.Timer <= 0 && GateHold(f)) break;
                if (f.Timer <= 0 && PushbackClear(f)) StartPushback(f);
                // Up to 5 minutes early when its runway is quiet (user, 23 Nov: traffic "doesn't have to be beholden to
                // strict schedules" — departures as efficient as possible): nobody else on the way to it, no wait there.
                // Not into a busy gate area (agreed 27 Dec, KATL: AAL2005 pushed 5 min early from T15 straight at DAL836): nobody
                // moving or stuck within 300 m of the gate.
                else if (f.Timer > 0 && f.Timer <= 300 && RunwayQuiet(f) && !GateAreaBusy(f) && PushbackClear(f))
                {
                    Log($"{f.Callsign}: pushing back {f.Timer / 60:0.0} min early — runway {f.Rwy?.Ident} is quiet");
                    f.Timer = 0; f.GateHoldDone = true;
                    StartPushback(f);
                }
                break;
            case "pushback":
                f.Lights = Nav | Beacon | Logo;
                if (f.Timer > 0) { f.Timer -= dt; break; }
                if (MoveGround(f, dt))
                {
                    // Push then pull: the tug now tows it forward onto the open side, a few seconds after stopping.
                    if (f.PullPath is { } pull) { f.Path = new PathGeom(pull, _ => f.PullRadius, 0.5); f.PullPath = null; f.S = 0; f.Reverse = false; f.Gs = 0; f.Timer = 4; break; }
                    f.SetPhase("engine start", Time); f.Timer = 25 + Rng.NextDouble() * 20; f.Gs = 0;
                }
                break;
            case "engine start":
                f.Lights = Nav | Beacon | Logo;
                f.Timer -= dt;
                if (f.Timer <= 0 && !StartTaxiOut(f)) f.Done = true;
                break;
            case "taxi":
                f.Lights = Nav | Beacon | Logo | Taxi;
                if (MoveGround(f, dt)) { f.SetPhase("holding short", Time); f.Gs = 0; }
                else Unstick(f, dt);
                break;
            case "holding short":
                f.Lights = Nav | Beacon | Logo | Taxi;
                if (f.EntryNode >= 0 && f.Rwy is { } hr && hr.Along(Apt.Nodes[f.EntryNode]) > hr.LengthM * 0.5)
                {
                    // Holding short near the far end of its runway (the runway changed under it): taxi to the right end.
                    var hold = PickRunwayEntry(hr, out var entry, f.Pos);
                    if (hold >= 0 && hold != f.HoldNode)
                    {
                        f.HoldNode = hold; f.EntryNode = entry; f.StartNode = -1;
                        Log($"{f.Callsign}: at the far end of runway {hr.Ident}, taxiing to its departure end");
                        StartTaxiOut(f);
                        break;
                    }
                }
                if (LineUpAllowed(f)) StartLineUp(f);
                // A departure waiting at its runway says why (20 Nov, KLAS: SWA2617 held short of 01R with nothing logged).
                else if (Time - f.PhaseTime > 90 && !f.HoldWhyLogged && f.HoldWhy is { } hw)
                {
                    f.HoldWhyLogged = true;
                    Log($"{f.Callsign}: holding short of {f.Rwy?.Ident} for departure for {Time - f.PhaseTime:0} s: {hw}");
                }
                break;
            case "lining up":
                f.Lights = Nav | Beacon | Logo | Taxi | Strobes | Landing;
                if (MoveGround(f, dt))
                {
                    // A rolling take-off when nothing needs it to wait (user, 24 Dec: "line-up may be used too often … LUAW should
                    // be used when you are pushing out compressed departures, or maybe crossing traffic downfield"; at KLGA all
                    // 24 departures lined up with no arrival due and sat a median 47 s): onto the centreline and straight into
                    // the roll. Line up and wait only for a reason — wake or spacing behind the departure ahead, a landing still
                    // on the runway, crossing traffic, an arrival, its departure route.
                    if (!RunwayOnly && !f.Test && TakeoffAllowed(f) && !CrossersWaiting(f.Rwy!.Runway).Any(c => CrossingBlock(c.st, c.f) is null))
                    {
                        _rollingTakeoffs++;
                        StartTakeoff(f);
                    }
                    else { f.SetPhase("lined up", Time); f.Gs = 0; f.Timer = 3 + Rng.NextDouble() * 4; _luaw++; }
                }
                break;
            case "lined up":
                f.Lights = Nav | Beacon | Logo | Taxi | Strobes | Landing;
                f.Timer -= dt;
                if (RunwayOnly && f.Timer <= 0)
                {
                    // A neighbouring field: only the illusion matters (user, 16 Dec: "besides the final and departure into a
                    // non destination or arrival field, i dont care about runway incursions"). It rolls now if the air
                    // allows it — the next arrival 2 nm out or more, its way clear — or it goes back into the hidden
                    // queue unseen: never left standing on the runway in front of an arrival.
                    if (f.Test || NeighbourMayRoll(f)) StartTakeoff(f);
                    else
                    {
                        f.Done = true;
                        _depQueue.Add((new Flight
                        {
                            Id = NewId(), Callsign = f.Callsign, Airline = f.Airline, Type = f.Type, Other = f.Other, Kind = "departure",
                            P = f.P, Reg = f.Reg, Title = f.Title, Brand = f.Brand, Rwy = f.Rwy,
                        }, Time - 1));
                    }
                    break;
                }
                if (f.Timer <= 0 && (f.Test || TakeoffAllowed(f))) StartTakeoff(f);
                else if (f.Timer <= 0 && Time - f.PhaseTime > 45 && (!f.LinedUpWaitLogged || Time - f.LinedUpWaitAt > 90))
                {
                    // Again every 90 s while it waits (30 Nov: AAL698's one line said "wake, 5 s more", then nothing for six minutes).
                    f.LinedUpWaitLogged = true; f.LinedUpWaitAt = Time;
                    var r = f.Rwy!.Runway;
                    var why = new List<string>();
                    if (UserOnRunway(r)) why.Add("you're on the runway");
                    foreach (var o in Flights.Where(o => o != f && !o.Done && (o.Reserve == r || (o.OnRunway == r && !(o.Kind == "departure" && !o.OnGround)))))
                        why.Add($"{o.Callsign} on the runway ({o.Phase})");
                    var eta = ArrivalEta(r);
                    if (eta < TimeToClearForArrival(f) + 5) why.Add($"the next arrival {eta:0} s out (needs {TimeToClearForArrival(f) + 5:0})");
                    if (!CrossingRunwayClearForTakeoff(f)) why.Add("traffic on a crossing runway");
                    foreach (var c in CrossersWaiting(r).Where(c => CrossingBlock(c.st, c.f) is null)) why.Add($"{c.f.Callsign} crossing first");
                    if (UserCrossReady(r)) why.Add("your aircraft crossing first");
                    var wk = WakeRemaining(f);
                    if (wk > 0) why.Add($"wake/spacing behind {_lastDep.GetValueOrDefault(r)?.Callsign} ({wk:0} s more)");
                    if (DepartureConflict(f) is { } dc) why.Add($"its path would meet {dc}'s in the first minutes");
                    Log($"{f.Callsign}: lined up on {f.Rwy.Ident} for {Time - f.PhaseTime:0} s, waiting: {(why.Count > 0 ? string.Join("; ", why) : "nothing found")}");
                }
                break;
            case "takeoff roll":
                f.Lights = Nav | Beacon | Logo | Strobes | Landing;
                TakeoffRoll(f, dt);
                break;
            case "climbing":
                Climb(f, dt);
                break;
            case "arriving" or "approach" or "final" or "flare" or "go-around":
                Arrive(f, dt);
                break;
            case "landing roll":
            case "taxi in":
                f.Lights = f.Phase == "landing roll" && f.Gs > 60 ? Nav | Beacon | Logo | Strobes | Landing : Nav | Beacon | Logo | Taxi;
                var done = MoveGround(f, dt);
                if (!done && f.Phase == "taxi in") Unstick(f, dt);
                if (f.Phase == "landing roll" && f.OnRunway < 0 && f.Gs < 45)
                {
                    // How long it really took to clear: spacing on this runway learns from it.
                    var rot = Time - f.PhaseTime;
                    if (f.Rwy is not null && rot is > 20 and < 300)
                    {
                        _rotSeen[f.Rwy] = _rotSeen.TryGetValue(f.Rwy, out var old) ? old * 0.7 + rot * 0.3 : rot;
                        if (rot > 60) Log($"{f.Callsign}: off runway {f.Rwy.Ident} {rot:0} s after touchdown (runway {f.Rwy.Ident} now averages {_rotSeen[f.Rwy]:0} s)");
                    }
                    f.SetPhase("taxi in", Time); f.MaxKt = f.P.Heavy ? 16 : 20;
                }
                if (f.Phase == "landing roll" && f.Gs < 35) f.MaxKt = Math.Min(f.MaxKt, 30);
                if ((!Apt.HasGround || RunwayOnly) && f.Phase == "landing roll" && f.Gs < 30) { f.Done = true; break; }
                if (done)
                {
                    if (f.Spot is not null && (f.Pos - f.Spot.P).Length < 5) { f.Heading = f.Spot.Heading; f.SetPhase("at gate", Time); f.Gs = 0; }
                    else if (f.OnRunway < 0) f.Done = true; // nowhere to park: leave once clear of the runway
                    else f.Done = f.Gs < 1;
                }
                break;
        }
        if (f.OnGround)
        {
            f.AltFt = f.OnRunway >= 0 && f.Rwy is not null ? f.Rwy.ElevationFt : Apt.ElevationFt;
            f.Vs = 0;
            f.Bank = 0;
            // Nose comes down: on the ground generally, and 1.5 s after touchdown on the landing roll.
            if (f.Phase != "takeoff roll" && !(f.Phase == "landing roll" && Time - f.PhaseTime < 1.5)) f.Pitch += Math.Clamp(0 - f.Pitch, -2.5 * dt, 2.5 * dt);
        }
        if (f.Reserve >= 0 && f.Phase is "taxi" or "taxi in")
        {
            // Crossing: release the runway once past the far side.
            var st = f.Stops.FirstOrDefault(s => s.Runway == f.Reserve && s.Cleared);
            if (st is not null && f.OnRunway == f.Reserve) st.Entered = true;
            if (st is null || f.S > st.ExitS) f.Reserve = -1;
            // Across and off the runway: it's the runway's no longer, even if it stops just past it (KORD, 15 Nov: an
            // aircraft that had crossed 9R stopped in the queue for 9C, short of where 9R counted as clear, and kept 9R
            // reserved — a line of departures held short of 9R behind it).
            else if (st.Entered && f.OnRunway != f.Reserve) f.Reserve = -1;
            // Cleared but not moving on (stopped before the runway behind something): give the runway back and wait
            // at the hold line again, rather than keeping every other crossing waiting.
            else if (!double.IsNaN(st.ClearedAt) && Time - st.ClearedAt > 30 && f.S < st.S + 5 && f.Gs < 1 && f.OnRunway != f.Reserve)
            {
                st.Cleared = false; st.ClearedAt = double.NaN; f.Reserve = -1;
            }
        }
    }

    private bool NearStands(V2 p, double margin)
    {
        foreach (var s in Apt.Spots)
            if ((s.P - p).Length < Math.Max(15, s.RadiusM) + margin) return true;
        return false;
    }

    /// <summary>Moves along the ground path. Returns true when the end of the path is reached.</summary>
    private bool MoveGround(Flight f, double dt)
    {
        var path = f.Path!;
        var v = f.Gs * Kt;
        var brake = f.Phase == "landing roll" ? 2.4 : 1.0;
        var vmax = f.MaxKt * Kt;
        if (f.Phase == "landing roll") vmax = Math.Max(vmax, v); // decelerate gently from touchdown speed
        // Taxi speeds (airline practice, AIM 4-3): up to 20 kt on straight taxiways (16 for heavies), slower in
        // turns (sideways acceleration limit), and about 10 kt on the ramp among the gates.
        if (f.Phase is "taxi" or "taxi in" && NearStands(f.Pos, 60)) vmax = Math.Min(vmax, 10 * Kt);
        var target = path.CurveLimit(f.S, f.Phase == "landing roll" ? 2.0 : 1.0, vmax);
        if (f.Phase == "landing roll")
        {
            // Brake to a fast taxi (about 40 kt) and keep it to the exit; the exit's curve sets the turn-off speed.
            // Crawling the rest of the way at 30 kt kept Orlando's 36L arrivals on the runway for 70 s.
            var roll = f.OnRunway >= 0 ? Math.Max(f.MaxKt * Kt, ExitSpeedFast) : f.MaxKt * Kt;
            target = Math.Min(target, Math.Max(roll, v - 2.0 * dt));
        }
        // Runway crossings: ask for clearance on the way, stop at the hold line if not given.
        Stop? hold = null;
        foreach (var st in f.Stops)
        {
            if (st.Cleared || st.S < f.S - 1) continue;
            if (st.S - f.S < 80)
            {
                var why = CrossingBlock(st, f);
                if (why is null) { st.Cleared = true; st.ClearedAt = Time; st.ClearedS = f.S; f.Reserve = st.Runway; st.WaitSince = double.NaN; continue; }
                if (f.S >= st.S - 3) WaitAtCrossing(f, st, why);
            }
            hold = st;
            break;
        }
        if (hold is not null) target = Math.Min(target, Math.Sqrt(2 * 0.8 * Math.Max(0, hold.S - f.S)));
        // Ease into stops (a sudden stop rocks the aircraft on its nose gear).
        target = Math.Min(target, Math.Sqrt(2 * (f.Phase == "landing roll" ? 1.2 : f.Reverse ? 0.3 : 0.7) * Math.Max(0, path.Length - f.S)) + 0.12);
        if ((f.Phase is not ("landing roll" or "lining up") || (f.Phase == "landing roll" && f.OnRunway < 0)) && Blocked(f, v)) target = 0;
        // Blocked() may have given the aircraft a new route round the other one: carry on along it next step,
        // not along the old one (which would put it back where the old route started for a moment).
        if (!ReferenceEquals(path, f.Path)) { var (np, nd, _) = f.Path!.At(f.S); f.Pos = np; f.Heading = f.Reverse ? Geo2.Norm(nd + 180) : nd; return false; }
        var accel = f.Reverse ? 0.25 : 0.6;
        v += Math.Clamp(target - v, -brake * dt, accel * dt);
        v = Math.Max(0, v);
        var ns = f.S + v * dt;
        if (hold is not null && ns > hold.S) { ns = hold.S; v = 0; }
        if (ns >= path.Length) { ns = path.Length; v = 0; }
        f.S = ns;
        var (p, dir, _) = path.At(f.S);
        // The main gear on the line, not the nose (user: big jets' main gear cut the corners): the aircraft's
        // reference point sits ahead of its main gear, so the gear follows the path a little behind it, the aircraft
        // points the way the gear is rolling, and the reference point swings wide in a turn — the "judgmental
        // oversteer" taxi pilots of long aircraft use. On a straight line nothing changes.
        var gearBack = f.Reverse ? 0 : Math.Clamp(0.2 * f.P.LengthM - 4, 0, 12);
        if (gearBack > 0 && f.S > gearBack)
        {
            var (gp, gdir, _) = path.At(f.S - gearBack);
            p = gp + V2.FromBearing(gdir) * gearBack;
            dir = gdir;
        }
        f.Pos = p;
        f.Heading = f.Reverse ? Geo2.Norm(dir + 180) : dir;
        f.Gs = v / Kt;
        f.Ias = f.Gs;
        return f.S >= path.Length - 0.3 && v < 0.3;
    }

    /// <summary>
    /// Never leave an aircraft stuck on the ground (at any airport): blocked by the user's aircraft → find another way;
    /// still stuck after 2 minutes on the way in → another gate; after 5 minutes it's removed rather than sitting forever.
    /// Waiting at a hold line for a runway crossing doesn't count.
    /// </summary>
    private void Unstick(Flight f, double dt)
    {
        // Never stopped on a runway while taxiing (a crossing, a turn-off): after 45 s it moves on past everything on
        // the ground in its way, and the log says so.
        if (f.OnGround && f.OnRunway >= 0 && f.Gs < 0.5 && f.Phase is "taxi in" or "taxi")
        {
            f.RunwayStopFor += dt;
            if (f.RunwayStopFor > 45 && Time > f.IgnoreUntil)
            {
                f.IgnoreAll = Flights.Where(o => o != f && o.OnGround && !o.Done).ToHashSet();
                f.IgnoreUntil = Time + 60;
                Log($"{f.Callsign}: WARNING stopped on runway {Apt.Ends.FirstOrDefault(e => e.Runway == f.OnRunway)?.Ident} for {f.RunwayStopFor:0} s{(f.BlockedBy is { } bb ? $" behind {bb.Callsign}" : "")}; moving on off it");
                f.RunwayStopFor = 0;
            }
        }
        else f.RunwayStopFor = 0;
        var atHold = f.Stops.Any(st => !st.Cleared && Math.Abs(st.S - f.S) < 3);
        if (f.Gs > 0.5) { f.GoFirstAt = -1; f.GoFirstFailed = false; }
        if (f.Gs > 0.5 || atHold || f.JunctionHeld || InQueue(f)) { f.StuckFor = 0; return; }
        f.StuckFor += dt;
        // After 2 minutes on the way in, another gate comes first (it used to wait for a minute without a reroute,
        // which the reroutes every minute never allowed: DAL2225 was removed at MCO instead of going elsewhere).
        if (f.StuckFor > 120 && f.Phase == "taxi in" && Time - f.GateTryTime > 60) { f.GateTryTime = Time; if (TryOtherGate(f)) { f.StuckFor = 0; return; } }
        // Round the user only when the user is parked (hasn't moved for 3 minutes): taxiing or waiting in line, the user
        // keeps their place and LAIA's traffic waits behind (21 Nov, KORD: UAL2142 "took another way round" the user
        // waiting in the departure queue — across the grass, and ahead of the user in the sequence).
        if (f.StuckFor > 20 && f.BlockedByUser && Time - _userMovedAt > 180 && UserPos is { } u && Time - f.RerouteTime > 60)
        {
            f.RerouteTime = Time;
            // A new way doesn't reset the clock: only moving does (DAL1885 rerouted every minute for 10 minutes,
            // never reaching the "another gate" step, while the user's aircraft sat in its way).
            if (Reroute(f, u, "your aircraft")) return;
        }
        // Waiting behind the user isn't stuck: the user will move (20 Nov, KLAS: SWA2107 removed behind the user in the
        // departure queue). The user can remove one from the map if it's really stuck.
        // ... while the user is moving: a user parked at a gate for the night is a fixed obstacle (21 Nov, KATL: DAL2978
        // waited an hour behind the parked user, and six behind it were removed).
        if (f.StuckFor > 300 && !(f.BlockedByUser && Time - _userMovedAt < 180))
        {
            Log($"{f.Callsign}: stuck for 5 minutes at ({f.Pos.X:0}, {f.Pos.Y:0}), blocked by {f.BlockedBy?.Callsign ?? (f.BlockedByUser ? "your aircraft" : "nothing")}; removed");
            f.Done = true;
        }
    }

    /// <summary>Removed by the user from the map (user, 20 Nov: "we need a way for a user to remove stuck aircraft like
    /// SWA2617"), with what it was doing logged so the cause can be found.</summary>
    public string? RemoveByUser(Flight f)
    {
        if (f == UserArr || f.Done) return null;
        var why = f.HoldWhy is { } hw && f.Phase == "holding short" ? $", waiting: {hw}" : "";
        var blk = f.BlockedBy is { } b ? $", blocked by {b.Callsign}" : f.BlockedByUser ? ", blocked by your aircraft" : "";
        Log($"{f.Callsign}: removed by the user — {f.Kind} {f.Phase} for {Time - f.PhaseTime:0} s at ({f.Pos.X:0}, {f.Pos.Y:0}){(f.Rwy is { } rr ? ", runway " + rr.Ident : "")}{blk}{why}{(f.StuckFor > 0 ? $", not moving for {f.StuckFor:0} s" : "")}");
        f.Done = true;
        return f.Callsign;
    }

    /// <summary>An arriving aircraft that can't get to its gate takes another free gate it can reach.</summary>
    /// <summary>
    /// The user's aircraft in this one's way: along the route it will taxi (not straight ahead of its nose — 22 Nov,
    /// KLGA: the taxilane behind gate 48 points straight at the gate before it bends off to 45–47, so ten Uniteds stopped
    /// 78 m short of the user parked on 48, though their route passed 30–48 m from the user's nose, and were removed).
    /// The user's aircraft is its fuselage (from the stand's heading when parked on one) and wings; parked on a stand
    /// for a minute it is part of the scenery like LAIA's parked aircraft (a small margin), otherwise a wider one.
    /// </summary>
    private bool UserInTheWay(Flight f, V2 u, double v)
    {
        var up = Perf.For(string.IsNullOrEmpty(UserType) ? "B738" : UserType);
        var parked = Time - _userMovedAt > 60 ? Apt.Spots.Where(sp => (sp.P - u).Length < sp.RadiusM + 5).OrderBy(sp => (sp.P - u).Length).FirstOrDefault() : null;
        var udir = V2.FromBearing(parked?.Heading ?? UserTrack);
        var nose = u + udir * (up.LengthM * 0.45); var tail = u - udir * (up.LengthM * 0.55);
        var margin = parked is not null ? 4.0 : 12.0;
        var look = f.P.LengthM / 2 + 60 + v * v / 2.0;
        if (f.Path is not { } path)
        {
            var r = u - f.Pos; var mdir = V2.FromBearing(f.Reverse ? Geo2.Norm(f.Heading + 180) : f.Heading);
            return V2.Dot(r, mdir) > 0 && V2.Dot(r, mdir) < look && Math.Abs(V2.Cross(mdir, r)) < f.P.SpanM / 2 + up.SpanM / 2 + margin;
        }
        for (var d = 5.0; d <= look; d += 5)
        {
            var sp = Math.Min(f.S + d, path.Length);
            var p = path.At(sp).p;
            // Its wing past the user's fuselage, or wing to wing where the user's wings are.
            if (SegDist(p, tail, nose) < f.P.SpanM / 2 + margin || (p - u).Length < (f.P.SpanM + up.SpanM) / 2 + margin) return true;
            if (sp >= path.Length) break;
        }
        return false;
    }

    /// <summary>
    /// Giving way to the user on the taxiways, as a ground controller would (user, 13 Dec, KSEA: UAL2279 pushed back nose
    /// to nose 90 m in front of him on the lane beside B and taxied at him — he sidestepped onto B; SKW3052 pushed back and
    /// joined the taxiway ahead of him while he was stopped): a LAIA aircraft starting to taxi after its push-back, or
    /// taxiing, whose route in the next 300 m joins or runs against the user's way ahead (the next minute at their speed,
    /// 300 m at least) waits — on its stand, at the end of its push-back, or before the shared stretch — until the user has
    /// gone by. When it's already taxiing toward the user on the same stretch, it is sent round by the parallel instead if
    /// a way real aircraft use exists (every line of it taken 20+ times that way in the real ground tracks; never at an
    /// airport with too few) — the user is never the one moved.
    /// </summary>
    private bool GiveWayToUser(Flight f, V2 u)
    {
        var wasHolding = f.HeadOnHold;
        f.HeadOnHold = false;
        if (f.Phase is not ("engine start" or "taxi" or "taxi in") || f.Path is not { } path || f.Reverse) { f.HeadOnSince = double.NaN; return false; }
        // Both waiting for each other (user, 24 Dec, CYUL: TSC45 held for him while he was told to give way to it, ~2 minutes
        // until he removed it): after 30 s with the user stopped too, it goes round another way if it can, else it goes
        // first (the user is told to give way), and doesn't hold for the user again for 2 minutes.
        if (Time - f.UserGoFirstAt < 120) { f.HeadOnSince = double.NaN; return false; }
        if (wasHolding && !double.IsNaN(f.HeadOnSince) && Time - f.HeadOnSince > 30 && UserGs < 1)
        {
            f.HeadOnSince = double.NaN; f.UserGoFirstAt = Time; f.HeadOnLogged = false;
            if (Time - f.RerouteTime > 30 && !AheadOnUserRoute(f)) { f.RerouteTime = Time; if (Reroute(f, u, "your aircraft (both waiting)")) { Log($"{f.Callsign}: you and it both waited 30 s — it goes round another way"); return false; } }
            Log($"{f.Callsign}: you and it both waited 30 s — it goes first");
            return false;
        }
        if ((u - f.Pos).Length > 700) return false;
        // Ahead of the pilot on their route, going their way: traffic they follow, never one that holds for them (27 Dec,
        // KSJC: SWA4387; 28 Dec, KLAX: AAL274 mid-turn onto L — decided along the pilot's route now, the shared picture).
        if (AheadOnUserRoute(f)) { f.HeadOnSince = double.NaN; return false; }
        // The user parked on a stand is part of the scenery (UserInTheWay covers it).
        if (UserGs < 2 && Apt.Spots.Any(sp => (sp.P - u).Length < sp.RadiusM + 5)) return false;
        var ufwd = V2.FromBearing(UserTrack);
        var uLen = Math.Max(300, Math.Max(UserGs, 8) * Kt * 60);
        for (var d = 0.0; d <= 300; d += 10)
        {
            var sp = Math.Min(f.S + d, path.Length);
            var at = path.At(sp);
            var r = at.p - u;
            var along = V2.Dot(r, ufwd);
            if (along < 20 || along > uLen) { if (sp >= path.Length) break; continue; }
            if (Math.Abs(r.X * ufwd.Y - r.Y * ufwd.X) > 35) { if (sp >= path.Length) break; continue; }
            // On the user's way ahead: against them, or joining it ahead of them before they've passed.
            var against = Math.Abs(Geo2.Diff(at.dir, UserTrack)) > 120;
            var userThere = along / Math.Max(UserGs * Kt, 4);
            var mineThere = d / Math.Max(f.Gs * Kt, 3);
            if (!against && mineThere > userThere + 20) break;   // it would get there well after the user: fine
            // It would join well ahead of the pilot (flight tests, 28 Dec: KMYR DAL3182, KSJC SCX8773 and SWA4387, KLAX — each
            // held "for your aircraft" 44–400 m ahead of the pilot, going his way): where it joins, the pilot would still be
            // at least 150 m behind it (taking it at taxi speed, 10 kt, from a stop) — it goes, and the pilot follows it, as
            // ground controllers do ("follow the Delta"). A join closer than that in front of him still waits (13 Dec, KSEA:
            // SKW3052 joined just ahead of him). A logged rule until the real ground tracks give the gap.
            var mineGo = d / Math.Max(f.Gs * Kt, 10 * Kt);
            if (!against && along - Math.Max(UserGs, 0) * Kt * mineGo >= 150) break;
            // Already rolling toward the user on that stretch: round by a real parallel if there is one.
            if (against && d < 60 && f.Phase is "taxi" or "taxi in" && Time - f.RerouteTime > 60 && _flow is { KnowsLines: true })
            {
                f.RerouteTime = Time;
                if (Reroute(f, at.p, $"your aircraft coming the other way", realOnly: true)) return false;
            }
            f.HeadOnHold = true;
            if (double.IsNaN(f.HeadOnSince)) f.HeadOnSince = Time;
            if (!f.HeadOnLogged) { f.HeadOnLogged = true; Log($"{f.Callsign}: holding for your aircraft — its way ahead {(against ? "runs against" : "joins")} yours {d:0} m on ({f.Phase})"); }
            return true;
        }
        f.HeadOnLogged = false; f.HeadOnSince = double.NaN;
        return false;
    }

    /// <summary>Getting off a runway: on it, or its tail still within the runway's protected area (about 80 m from the
    /// centreline). Only that far: once its tail is past the hold line it is ordinary taxi traffic (user, 22 Nov: "Traffic
    /// coming immediately off a runway should be given priority. But just immediately off a runway").</summary>
    private bool Vacating(Flight x)
    {
        if (!x.OnGround || x.Phase is "parked" or "boarding" or "pushback") return false;
        if (x.OnRunway >= 0 && x.Phase is "taxi" or "taxi in" or "landing roll") return true;
        if (x.Phase != "taxi in" && x.Phase != "landing roll") return false;
        var tail = x.Pos - V2.FromBearing(x.Heading) * (x.P.LengthM / 2);
        return Apt.Ends.Any(e => e.Contains(tail, 60));
    }

    /// <summary>
    /// Hold short of the next taxiway junction on its route when the aircraft ahead beyond it, stopped or crawling,
    /// would leave it across the junction: the room past the junction (to that aircraft's tail) must take its whole
    /// length plus 10 m. Not for one getting off a runway, or one already in the junction. Checked once a second.
    /// </summary>
    private (string name, Flight ahead)? JunctionHold(Flight f, double v)
    {
        if (f.Phase is not ("taxi" or "taxi in") || f.Reverse || f.Path is not { } path || f.TaxiRoute is not { Count: > 1 } route) return null;
        if (Vacating(f)) return null;
        if (Time - f.JhCheckAt < 1) return f.JhLast;
        f.JhCheckAt = Time; f.JhLast = null;
        var nose = f.S + f.P.LengthM / 2;
        var lead = 30 + v * v / 2.0;
        // The next junction ahead: a node on its route where three or more taxi lines meet, off the runways.
        var ne = NextEdge(f);
        var start = ne is { } e0 ? Math.Max(0, route.IndexOf(e0.v)) : 0;
        for (var i = start; i < route.Count && i < start + 12; i++)
        {
            var n = route[i];
            if (Apt.NodeRunway[n] >= 0) continue;
            if (Apt.Adj[n].Count(x => x.B < Apt.TaxiPointCount && x.Type is 1 or 4) < 3) continue;
            var jp = Apt.Nodes[n];
            if ((jp - f.Pos).Length > nose - f.S + lead + 40) return null;
            // Where it is along the path.
            double sJ = double.NaN; var bd = 12.0;
            for (var sp = f.S; sp <= Math.Min(path.Length, f.S + 200); sp += 4) { var d = (path.At(sp).p - jp).Length; if (d < bd) { bd = d; sJ = sp; } }
            if (double.IsNaN(sJ)) return null;
            var edgeIn = sJ - 15;
            if (nose > edgeIn) continue;                 // already in it: through it
            if (edgeIn - nose > lead) return null;       // not yet
            // The nearest aircraft on its path beyond the junction.
            Flight? ahead = null; double sAhead = double.MaxValue;
            foreach (var o in Flights)
            {
                if (o == f || o.Done || !o.OnGround || o.Phase is "parked" or "boarding" or "pushback") continue;
                if ((o.Pos - jp).Length > f.P.LengthM + o.P.LengthM + 60) continue;
                for (var sp = sJ; sp <= Math.Min(path.Length, sJ + f.P.LengthM + o.P.LengthM + 40); sp += 4)
                {
                    var (pp, pd, _) = path.At(sp);
                    if ((pp - o.Pos).Length >= o.P.SpanM * 0.25 + 6) continue;
                    // Only one going the same way — the line it would join — never one coming the other way (22 Nov, KMSP:
                    // DAL2151 and DAL258 each held short of B for the other, nose to nose, and nothing moved for an hour).
                    if (Math.Abs(Geo2.Diff(o.Heading, pd)) < 60 && sp < sAhead) { sAhead = sp; ahead = o; }
                    break;
                }
            }
            // Not when that one is waiting for this one (it would never move up), nor for it rolling along.
            if (ahead is null || ahead.Gs > 3 || ahead.BlockedBy == f) return null;
            var room = sAhead - ahead.P.LengthM / 2 - (sJ + 15);
            if (room >= f.P.LengthM + 10) return null;
            var name = Apt.Adj[n].Where(x => x.Name.Length > 0 && !route.Contains(x.B)).Select(x => x.Name).FirstOrDefault()
                       ?? Apt.Adj[n].Where(x => x.Name.Length > 0).Select(x => x.Name).FirstOrDefault() ?? "the junction";
            f.JhLast = (name, ahead);
            return f.JhLast;
        }
        return null;
    }

    private static double SegDist(V2 p, V2 a, V2 b)
    {
        var ab = b - a; var l2 = V2.Dot(ab, ab);
        var t = l2 < 1e-9 ? 0 : Math.Clamp(V2.Dot(p - a, ab) / l2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    private bool TryOtherGate(Flight f)
    {
        var old = f.Spot;
        f.Spot = null;
        var gate = FindGate(f.P, f.Airline, f.Brand, f.Callsign);
        if (gate is not null && gate != old)
        {
            f.Spot = gate;
            // Round what is in the way: the user's aircraft when it's the user (22 Nov, KLGA: the point 40 m ahead was the
            // taxilane itself, so no new way was found and ten were removed instead).
            var avoid = f.BlockedByUser && UserPos is { } uu ? uu : f.Pos + V2.FromBearing(f.Heading) * 40;
            if (Reroute(f, avoid, f.BlockedByUser ? "your aircraft" : "the blockage")) { Log($"{f.Callsign}: going to {gate.Label} instead"); return true; }
        }
        f.Spot = old;
        return false;
    }

    private bool CrossingAllowed(int runway, Flight f) => CrossingBlock(new Stop { Runway = runway, S = f.S, ExitS = f.S }, f) is null;

    private string RunwayName(int runway) => string.Join("/", Apt.Ends.Where(e => e.Runway == runway).Select(e => e.Ident));

    /// <summary>
    /// Why it may not cross the runway now (null: it may). Besides the runway itself (an aircraft or the user on it, an
    /// arrival within a minute, a departure lined up), the far side must be clear: it doesn't go onto a runway it
    /// can't get off again (KORD, 15 Nov: "everyone seems to be holding short of 9R" — one crossing could stop
    /// half-way, on the runway, behind an aircraft waiting on the far side, keeping the runway reserved and every other
    /// crossing waiting behind it).
    /// </summary>
    private bool _crossOrderCheck;
    private string? CrossingBlock(Stop st, Flight f)
    {
        var runway = st.Runway;
        if (UserOnRunway(runway)) return "your aircraft on the runway";
        foreach (var o in Flights)
            if (o != f && !o.Done && (o.Reserve == runway || (o.OnRunway == runway && !(o.Kind == "departure" && !o.OnGround))) && !PassedCrossing(o, f, st)
                && !DepartureYields(o, f, st) && !CrossingElsewhere(o, f, st, runway))
                return $"{o.Callsign} {(o.Reserve == runway && o.OnRunway != runway ? "crossing" : "on the runway")}";
        // Time to be across and clear of it, plus 30 s.
        var crossSec = CrossSec(f, st);
        if (ArrivalEta(runway) is var eta && eta < Math.Max(60, crossSec + 30)) return $"an arrival {eta:0} s out";
        if (Flights.FirstOrDefault(o => o != f && o.Rwy?.Runway == runway && o.Phase is "lined up" or "takeoff roll" && !PassedCrossing(o, f, st) && !DepartureYields(o, f, st)) is { } dep) return $"{dep.Callsign} departing";
        // Just airborne isn't past (user, 27 Dec, KSJC: "review swa4085's runway crossing" — SWA4085 crossed 30R as SWA8503
        // lifted off 450 m short of the crossing, and went over it at 354 ft): a departure off this runway still low and not
        // yet 300 m past the crossing keeps it shut, as real controllers wait for it to pass.
        if (f.Path is { } cp && Flights.FirstOrDefault(o => o != f && !o.Done && !o.OnGround && o.Kind == "departure" && o.Rwy is { } orw && orw.Runway == runway
                && o.AltFt - orw.ElevationFt < 1500 && orw.Along(o.Pos) < orw.Along(cp.At(st.S).p) + 300
                && orw.Along(o.Pos) > -300 && Math.Abs(orw.Offset(o.Pos)) < 600) is { } air)
            return $"{air.Callsign} just airborne, not past the crossing yet";
        // First come, first served at the same runway (14 Dec test: SCX560 at the hold line first watched DAL504 and then
        // DAL503, both arriving there after it, take the gaps in turn): one that has waited longer and could go now —
        // not at a crossing well apart, which may go at the same time — goes first.
        if (!_crossOrderCheck)
        {
            var mySince = double.IsNaN(st.WaitSince) ? Time : st.WaitSince;   // just rolling up to it: it's the newest
            _crossOrderCheck = true;
            try
            {
                foreach (var (o, ost) in CrossersWaiting(runway))
                    if (o != f && (ost.WaitSince < mySince - 1 || (Math.Abs(ost.WaitSince - mySince) <= 1 && string.CompareOrdinal(o.Callsign, f.Callsign) < 0))
                        && !CrossingElsewhere(o, f, st, runway) && CrossingBlock(ost, o) is null)
                        return $"{o.Callsign} waiting longer";
            }
            finally { _crossOrderCheck = false; }
        }
        // Room on the far side: nobody on its way between the runway and 60 m past where it's clear of it.
        if (f.Path is { } path && st.ExitS > st.S)
        {
            // Room for all of it past the runway, and the gap to the one ahead (20 Nov, KLAS: crossing 26R/8L behind the
            // queue for 01R, aircraft stopped with their tails over the runway).
            var end = Math.Min(path.Length, st.ExitS + f.P.LengthM + 60);
            foreach (var o in Flights)
            {
                if (o == f || o.Done || !o.OnGround || o.Phase is "parked" or "boarding") continue;
                for (var d = st.S; d <= end; d += 15)
                    if ((path.At(d).p - o.Pos).Length < 25) return $"{o.Callsign} in the way on the far side";
            }
        }
        return null;
    }

    /// <summary>
    /// Waiting at a hold line: logged after a minute with the reason. Two aircraft waiting for each other across the
    /// same runway (each in the other's way on the far side) can't both wait: after a minute the one waiting longer
    /// takes another way round.
    /// </summary>
    private void WaitAtCrossing(Flight f, Stop st, string why)
    {
        if (double.IsNaN(st.WaitSince)) st.WaitSince = Time;
        f.CrossWhy = why;
        var waited = Time - st.WaitSince;
        // Again every 2 minutes while it waits, with the reason then (6 Dec, KMSP: SCX568's one line, then 15 minutes of nothing).
        if (waited > 60 && (!st.WaitLogged || Time - st.WaitLoggedAt > 120))
        {
            st.WaitLogged = true; st.WaitLoggedAt = Time;
            Log($"{f.Callsign}: holding short of {RunwayName(st.Runway)} for {waited:0} s: {why}");
        }
        if (waited > 60 && !st.Rerouted && why.EndsWith("in the way on the far side"))
        {
            var name = why[..why.IndexOf(' ')];
            if (Flights.FirstOrDefault(o => o.Callsign == name && !o.Done) is { } other
                && other.Stops.Any(s2 => s2.Runway == st.Runway && !s2.Cleared && !double.IsNaN(s2.WaitSince) && s2.WaitSince >= st.WaitSince))
            {
                st.Rerouted = true;
                if (Reroute(f, other)) Log($"{f.Callsign}: {other.Callsign} waiting across {RunwayName(st.Runway)} the other way: taking another way round");
            }
        }
    }

    /// <summary>Another aircraft (or the user) ahead and close: wait. Breaks head-on standoffs after a while.</summary>
    /// <summary>The taxi edge the aircraft is on or about to enter (from node u to node v) and how far it is to u.</summary>
    private (int u, int v, double toU)? NextEdge(Flight f)
    {
        if (f.TaxiRoute is not { Count: > 1 } r) return null;
        var fwd = V2.FromBearing(f.Heading);
        for (var i = 0; i + 1 < r.Count; i++)
        {
            var a = Apt.Nodes[r[i]]; var b = Apt.Nodes[r[i + 1]];
            var ab = b - a; var len = ab.Length;
            if (len < 1) continue;
            var t = V2.Dot(f.Pos - a, ab) / (len * len);
            var off = (f.Pos - (a + ab * Math.Clamp(t, 0, 1))).Length;
            if (off < 30 && t is >= -0.2 and < 1) return t < 0 ? (r[i], r[i + 1], (a - f.Pos).Length) : (r[i], r[i + 1], 0);
        }
        return null;
    }

    /// <summary>
    /// A taxiway with no parallel: an aircraft about to enter a segment that another is already on, coming the other
    /// way, waits at the junction until it's through, rather than meeting it nose to nose (user, MCO).
    /// </summary>
    private Flight? SingleLaneTraffic(Flight f)
    {
        if (f.Phase is not ("taxi" or "taxi in") || NextEdge(f) is not { } me || me.toU <= 0 || me.toU > 90) return null;
        foreach (var o in Flights)
        {
            if (o == f || o.Done || !o.OnGround || o.Phase is not ("taxi" or "taxi in")) continue;
            if ((f.Ignore == o || f.IgnoreAll?.Contains(o) == true) && Time < f.IgnoreUntil) continue;   // a standoff this one was told to go first in
            if (NextEdge(o) is not { } it) continue;
            // It's on (or entering first) the same segment the other way round.
            if (it.u == me.v && it.v == me.u && it.toU < me.toU) return o;
        }
        return null;
    }

    /// <summary>Which line of its route it's on, and how far into it (m); -1: on none.</summary>
    private int LaneIndex(Flight f, out double into)
    {
        into = 0; var r = f.TaxiRoute!; var best = -1; var bd = 30.0; var fwd = V2.FromBearing(f.Heading);
        for (var i = 0; i + 1 < r.Count; i++)
        {
            var a = Apt.Nodes[r[i]]; var ab = Apt.Nodes[r[i + 1]] - a; var len = ab.Length;
            if (len < 1) continue;
            var t = Math.Clamp(V2.Dot(f.Pos - a, ab) / (len * len), 0, 1); var off = (f.Pos - (a + ab * t)).Length;
            if (off < bd && V2.Dot(ab.Unit, fwd) > 0.3) { bd = off; best = i; into = t * len; }
        }
        return best;
    }

    /// <summary>
    /// An arrival taxiing in holds short of a push-back in its way (user, 16 Dec: "could LAIA hold the one aircraft short
    /// of the alley if it knew it was gonna push someone back?"): an aircraft pushing back, or just pushed and still near
    /// its stand, within 45 m of the arrival's way 60–350 m ahead — it waits there, before the lane, until that one is
    /// moving away. Not when it's already within 60 m (then the usual nose-to-nose rules apply).
    /// </summary>
    private Flight? PushInTheWay(Flight f)
    {
        if (f.Phase != "taxi in" || f.Path is null) return null;
        foreach (var o in Flights)
        {
            if (o == f || o.Done || !o.OnGround || o.Kind != "departure") continue;
            var pushing = o.Phase == "pushback" || (o.Phase is "taxi" or "engine start" or "pushed" && Time - o.PhaseTime < 90 && o.Gs < 3);
            if (!pushing || (o.Pos - f.Pos).Length > 500 || (o.Pos - f.Pos).Length < 60) continue;
            for (var d = 60.0; d <= 350; d += 15)
            {
                var q = f.Path.At(Math.Min(f.Path.Length, f.S + d)).p;
                if ((q - o.Pos).Length < 45) return o;
            }
        }
        return null;
    }

    private bool Blocked(Flight f, double v)
    {
        var mdir = V2.FromBearing(f.Reverse ? Geo2.Norm(f.Heading + 180) : f.Heading);
        Flight? by = null;
        var userBlock = false;
        if (PushInTheWay(f) is { } pw)
        {
            if (f.AlleyHoldFor != pw.Callsign) { f.AlleyHoldFor = pw.Callsign; Log($"{f.Callsign}: holding short — {pw.Callsign} pushing back ahead"); }
            f.BlockedBy = null; f.BlockedFor = 0;
            return true;
        }
        f.AlleyHoldFor = null;
        // Two stopped nose to nose for long (the safety net): logged by name; the arrival looks for another way, and after
        // two minutes, with none, it's taken to its gate.
        if (f.Phase == "taxi in" && f.Gs < 0.5)
        {
            var face = Flights.FirstOrDefault(o => o != f && !o.Done && o.OnGround && o.Gs < 0.5 && (o.Pos - f.Pos).Length < 120
                && Math.Abs(Geo2.Diff(o.Heading, f.Heading)) > 135 && V2.Dot(o.Pos - f.Pos, V2.FromBearing(f.Heading)) > 0);
            if (face is null) f.NoseSince = double.NaN;
            else
            {
                if (double.IsNaN(f.NoseSince)) f.NoseSince = Time;
                var held = Time - f.NoseSince;
                if (held > 30 && !f.NoseLogged) { f.NoseLogged = true; Log($"{f.Callsign}: nose to nose with {face.Callsign} for {held:0} s — looking for another way"); f.RerouteTime = Time; if (Reroute(f, face)) { f.NoseSince = double.NaN; f.NoseLogged = false; return false; } }
                if (held > 120)
                {
                    Log($"{f.Callsign}: still nose to nose with {face.Callsign} after {held:0} s and no other way — taken to its gate");
                    if (f.Spot is { } sp) { f.Pos = sp.P; f.Heading = sp.Heading; f.Gs = 0; f.SetPhase("at gate", Time); }
                    else f.Done = true;
                    f.NoseSince = double.NaN; f.NoseLogged = false;
                    return true;
                }
            }
        }
        // Waiting at a junction for traffic on a single taxiway: a block like any other, so a ring of aircraft waiting
        // for each other is found and broken (MCO: SWA6325 waited for ASA301 to come off the single lane while ASA301
        // waited behind SWA6325 — both sat 5 minutes until SWA6325 was removed).
        if (LaneWait(f, out by)) { if (by is null) userBlock = true; }
        else by = SingleLaneTraffic(f);
        if (by is null)
        foreach (var o in Flights)
        {
            if (o == f || !o.OnGround || o.Done || o.Phase is "parked" or "boarding" or "takeoff roll") continue;
            if ((f.Ignore == o || f.IgnoreAll?.Contains(o) == true) && Time < f.IgnoreUntil) continue;
            // A pushback has the right of way over taxiing traffic (the taxiing aircraft holds for it), so the two
            // never wait for each other.
            if (f.Phase == "pushback" && o.Phase is "taxi" or "taxi in") continue;
            var r = o.Pos - f.Pos;
            var dist = r.Length;
            if (dist > 250) continue;
            var ahead = V2.Dot(r, mdir);
            var lat = Math.Abs(V2.Cross(mdir, r));
            var need = f.P.LengthM / 2 + o.P.LengthM / 2 + 25 + v * v / 2.0;
            if (ahead > 0 && ahead < need && lat < (f.P.SpanM + o.P.SpanM) / 2 * 0.6 + 6) { by = o; break; }
            // Paths crossing (intersections): look a few seconds ahead; whoever gets there second waits — except that an
            // aircraft on a runway (crossing it, or turning off it) always goes first, to clear it (KORD, 18 Nov: four
            // arrivals went around for aircraft that stopped on a runway they were crossing).
            if (ahead > -10 && dist < 160 && !(Vacating(f) && !Vacating(o)))
            {
                var odir = V2.FromBearing(o.Reverse ? Geo2.Norm(o.Heading + 180) : o.Heading);
                var ov = o.Gs * Kt;
                var minD = (f.P.SpanM + o.P.SpanM) / 2 * 0.7 + 12;
                for (var t = 2.0; t <= 8; t += 2)
                {
                    var mine = f.Pos + mdir * (Math.Max(v, 3) * t);
                    var theirs = o.Pos + odir * (ov * t);
                    if ((mine - theirs).Length >= minD) continue;
                    // The one closer to the meeting point goes first.
                    var meet = (mine + theirs) * 0.5;
                    if ((o.Pos - meet).Length < (f.Pos - meet).Length || (Vacating(o) && !Vacating(f))) { by = o; }
                    break;
                }
                if (by is not null) break;
            }
        }
        if (by is null && !userBlock && UserOnGround && UserPos is { } u && UserInTheWay(f, u, v)) userBlock = true;
        if (by is null && !userBlock && UserOnGround && UserPos is { } u2 && GiveWayToUser(f, u2)) userBlock = true;
        f.BlockedByUser = userBlock;
        // Don't block the intersection (user, 22 Nov: "have traffic hold short of a taxiway if traffic before it would
        // make it block an intersection — a tactic real ATC use"): KLGA 07:23, three aircraft each stopped part-way
        // through a junction another needed, a ring that never cleared.
        // At most 90 s, then it goes on for 3 minutes whatever is ahead (the line may not move for a long time).
        if (f.JunctionHeld && Time - f.JunctionHeldSince > 90) { f.JunctionHeld = false; f.JunctionFreeUntil = Time + 180; }
        if (by is null && !userBlock && Time > f.JunctionFreeUntil && JunctionHold(f, v) is { } jh)
        {
            if (!f.JunctionHeld) f.JunctionHeldSince = Time;
            if (!f.JunctionHeld && Time - f.JunctionHeldSince < 1) Log($"{f.Callsign}: holding short of {jh.name} — {jh.ahead.Callsign} ahead would leave it stopped across the junction");
            f.JunctionHeld = true; f.BlockedBy = null; f.BlockedFor = 0;
            return true;
        }
        f.JunctionHeld = false;
        if (by is null) { f.BlockedBy = null; f.BlockedFor = 0; return userBlock; }
        if (f.BlockedBy == by) f.BlockedFor += 0.25; else { f.BlockedBy = by; f.BlockedFor = 0; }
        // Standoff: aircraft all waiting for each other — two head-on on a taxilane, or three or four in a ring at an
        // intersection (Orlando: a long pushback into the taxiway jammed three 737s). The newer flights look for
        // another way round; if there is none, the oldest one in the ring eventually goes.
        var ring = Ring(f);
        if (ring is not null)
        {
            // One on a runway always goes first (21 Nov, KATL: DAL330 crossing 08R after landing and DAL2952 waiting to
            // depart from it each waited for the other; DAL2952, the older, "went first" but couldn't line up with DAL330
            // on the runway — 08R had no departures for nearly three hours).
            // ... and one that was given the go but couldn't move for a minute hands it on to the next (KLGA, 22 Nov: DAL969
            // "going first" every 20 s for six minutes without moving; ACA713 and AAL1608 were removed).
            if (ring.All(x => x.GoFirstFailed)) foreach (var x in ring) x.GoFirstFailed = false;
            var able = ring.Where(x => !x.GoFirstFailed).ToList();
            var oldest = able.FirstOrDefault(Vacating) ?? able.FirstOrDefault(x => x.OnRunway >= 0) ?? able.OrderBy(x => x.Id, StringComparer.Ordinal).First();
            if (f != oldest && f.BlockedFor > 8 && Time - f.RerouteTime > 60)
            {
                f.RerouteTime = Time;
                if (Reroute(f, by)) { f.BlockedBy = null; f.BlockedFor = 0; return false; }
            }
            if (f == oldest && f.BlockedFor > 20)
            {
                if (f.GoFirstAt < 0) f.GoFirstAt = Time;
                else if (Time - f.GoFirstAt > 60)
                {
                    f.GoFirstFailed = true; f.GoFirstAt = -1;
                    Log($"{f.Callsign}: can't go first in the standoff with {string.Join(", ", ring.Where(x => x != f).Select(x => x.Callsign))}; looking for another way, the next one goes");
                    f.RerouteTime = Time;
                    if (Reroute(f, by)) { f.BlockedBy = null; f.BlockedFor = 0; return false; }
                    return true;
                }
                // Going first only where it can really get past (agreed 26 Dec, KLAX: "going first" meant ignoring the
                // others for 45 s, and on a single taxilane it drove straight through them — six times in an hour): every
                // one of them far enough to the side that the wingtips clear by 6 m. Otherwise another way round (both
                // try), and after a minute nose to nose with none, the newer one is removed — logged — unless it's
                // within 2 nm of the user on the ground, where it waits for a way out rather than vanishing in view.
                var dirF = V2.FromBearing(f.Reverse ? Geo2.Norm(f.Heading + 180) : f.Heading);
                var noRoom = ring.Where(x => x != f && Math.Abs(V2.Cross(dirF, x.Pos - f.Pos)) - (f.P.SpanM + x.P.SpanM) / 2 < 6).ToList();
                if (noRoom.Count == 0)
                {
                    if (f.BlockedFor < 20.3) Log($"{f.Callsign}: standoff with {string.Join(", ", ring.Where(x => x != f).Select(x => x.Callsign))}; going first (room to pass)");
                    // Past every one of them, not just the one it saw first (KORD, 19 Nov: UAL590 between UAL2059 and AAL2636).
                    f.Ignore = by;
                    f.IgnoreAll = ring.Where(x => x != f).ToHashSet();
                    f.IgnoreUntil = Time + 45;
                    return userBlock;
                }
                if (f.BlockedFor < 20.3) Log($"{f.Callsign}: standoff with {string.Join(", ", noRoom.Select(x => x.Callsign))} — no room to pass; looking for another way round");
                if (Time - f.RerouteTime > 20)
                {
                    f.RerouteTime = Time;
                    if (Reroute(f, by)) { f.BlockedBy = null; f.BlockedFor = 0; f.GoFirstAt = -1; return false; }
                }
                if (Time - f.GoFirstAt > 50)   // before the 60 s hand-on above, which would only pass the jam round the ring
                {
                    var newer = noRoom.OrderByDescending(x => x.Id, StringComparer.Ordinal).First();
                    var nearUser = UserOnGround && UserPos is { } up && (up - newer.Pos).Length < 2 * Geo2.MPerNm;
                    if (!nearUser)
                    {
                        Log($"{newer.Callsign}: nose to nose with {f.Callsign} for a minute, no room to pass and no other way for either; removed");
                        newer.Done = true;
                        f.GoFirstAt = -1; f.BlockedBy = null; f.BlockedFor = 0;
                        return false;
                    }
                }
                return true;
            }
        }
        return true;
    }

    /// <summary>
    /// This airport's own arrivals kept apart en route, whatever runway they're for (user, 19 Nov: DAL2879 and UAL2211
    /// both at FL360 a few miles apart on VEECK5, one for 28C and one for 27C — the landing sequence only spaces arrivals
    /// to the same runway). Beyond 30 nm and above 10,000 ft, every 2 s each pair is projected 5 minutes ahead along
    /// their routes; where they'd come within 5 nm and 1,000 ft, the one later in its landing order is given the level
    /// 1,000 ft under the other (whole thousands) — an early descent, as en-route ATC would give — until clear.
    /// </summary>
    private void SeparateOwnArrivals()
    {
        var nm = Geo2.MPerNm;
        var arr = Flights.Where(f => f.Kind == "arrival" && !f.Done && !f.OnGround && f.Path is not null && f.Rwy is not null
            && f != UserArr && (f.ThrS - f.S) > 30 * nm && f.AltFt > 10000 && f.Phase != "go-around").ToList();
        foreach (var f in arr) if (!double.IsNaN(f.SepCeiling) && Time > f.SepUntil) { f.SepCeiling = double.NaN; f.SepFrom = null; }
        for (var i = 0; i < arr.Count; i++)
            for (var j = i + 1; j < arr.Count; j++)
            {
                var a = arr[i]; var b = arr[j];
                // Arrivals to the same runway are already spaced in its landing sequence (speed, real tracks).
                if (a.Rwy!.Runway == b.Rwy!.Runway) continue;
                if ((a.Pos - b.Pos).Length > 60 * nm || Math.Abs(a.AltFt - b.AltFt) >= 1000 && Math.Sign(a.Vs) == Math.Sign(b.Vs)) continue;
                var meet = false;
                for (var t = 0.0; t <= 300 && !meet; t += 20)
                {
                    var pa = a.Path!.At(Math.Min(a.Path.Length, a.S + a.Gs * Kt * t)).p;
                    var pb = b.Path!.At(Math.Min(b.Path.Length, b.S + b.Gs * Kt * t)).p;
                    var za = a.AltFt + Math.Clamp(a.Vs, -3000, 3000) * Math.Min(t, 120) / 60;
                    var zb = b.AltFt + Math.Clamp(b.Vs, -3000, 3000) * Math.Min(t, 120) / 60;
                    meet = (pa - pb).Length < 5 * nm && Math.Abs(za - zb) < 1000;
                }
                if (!meet) continue;
                // The later one in the landing order (by its unhindered landing time) goes under.
                var (lead, under) = (double.IsNaN(a.EtaNominal) ? double.MaxValue : a.EtaNominal) <= (double.IsNaN(b.EtaNominal) ? double.MaxValue : b.EtaNominal) ? (a, b) : (b, a);
                // In trail on the same arrival (the same STAR, going the same way): speed first, as a controller would —
                // "reduce speed to …" for the one behind — and an early descent only when speed can't do it (user, 9 Dec:
                // UAL889 and UAL448 sent down under BDEGA4's BGGLO "19,000–23,000" for traffic ahead on the same STAR).
                if (a.StarPick?.p.Name is { } sa && sa == b.StarPick?.p.Name && Math.Abs(Geo2.Diff(a.Heading, b.Heading)) < 45)
                {
                    var slower = Math.Max(under.P.Family == "turboprop" ? 200 : 240, Math.Min(under.Ias, lead.Ias) - 30);
                    var k = slower / Math.Max(1, under.Ias);
                    var still = false;
                    for (var t = 0.0; t <= 300 && !still; t += 20)
                    {
                        var pl = lead.Path!.At(Math.Min(lead.Path.Length, lead.S + lead.Gs * Kt * t)).p;
                        var pu = under.Path!.At(Math.Min(under.Path.Length, under.S + under.Gs * k * Kt * t)).p;
                        var zl = lead.AltFt + Math.Clamp(lead.Vs, -3000, 3000) * Math.Min(t, 120) / 60;
                        var zu = under.AltFt + Math.Clamp(under.Vs, -3000, 3000) * Math.Min(t, 120) / 60;
                        still = (pl - pu).Length < 5 * nm && Math.Abs(zl - zu) < 1000;
                    }
                    if (!still)
                    {
                        if (double.IsNaN(under.TrailKt) || Time > under.TrailUntil)
                            Log($"{under.Callsign}: reduce speed to {slower:0} knots, in trail behind {lead.Callsign} on {sa} (both for {Apt.Icao}, {(a.Pos - b.Pos).Length / nm:0} nm apart)");
                        under.TrailKt = slower; under.TrailUntil = Time + 60;
                        continue;
                    }
                }
                var level = DirectionLevelBelow(lead.AltFt, under.Heading);
                if (level < 11000) continue;
                // Sent below a published window ahead by ATC: not the pilot's miss.
                foreach (var c in under.AltLimits.Where(c => c.Min > level && c.S > under.S && c.S - under.S < 60 * nm)) under.FloorsCancelled.Add(c.S);
                if (double.IsNaN(under.SepCeiling) || level < under.SepCeiling)
                {
                    if (under.SepFrom != lead.Callsign) Log($"{under.Callsign}: descending early to {level:N0} ft below {lead.Callsign} (en route, both for {Apt.Icao}, {(a.Pos - b.Pos).Length / nm:0} nm apart)");
                    under.SepCeiling = level; under.SepFrom = lead.Callsign;
                }
                under.SepUntil = Time + 30;
            }
    }

    /// <summary>The runway whose final the user is lined up on (within 0.4 nm of its centreline, heading along it, 25 nm or closer).</summary>
    internal RunwayEnd? UserLinedUpOn()
    {
        if (UserPos is not { } u || UserOnGround) return null;
        foreach (var r in Apt.Ends)
            if (r.Along(u) < 0 && -r.Along(u) < 25 * Geo2.MPerNm && Math.Abs(r.Offset(u)) < 0.4 * Geo2.MPerNm && Math.Abs(Geo2.Diff(UserTrack, r.Heading)) < 20)
                return r;
        return null;
    }

    private readonly Dictionary<(int, int), bool> _sideBySide = new();
    private readonly Dictionary<(string, string), bool> _depArr = new();

    /// <summary>
    /// Departures off one runway lifting off while arrivals land on a parallel beside it (user, 15 Dec, KEWR: UAL1784 off
    /// 04L 1.9 nm from the user at 485 ft on 04R final — logged as a loss; of 500 real 04L departures, about 1 in 3 lifted
    /// off with a 04R arrival 2–3 nm out, the timings spread evenly — the two run side by side): 2,500 ft or more apart,
    /// always; closer, where real departures off the one lifted off within 30 s of real arrivals reaching the other's short
    /// final twenty times or more (one in twenty of the departures or more). Logged once per pair.
    /// </summary>
    internal bool DepArrTogether(RunwayEnd dep, RunwayEnd arr)
    {
        if (Math.Abs(dep.Offset(arr.Threshold)) >= 762) return true;
        var key = (dep.Ident, arr.Ident);
        if (_depArr.TryGetValue(key, out var known)) return known;
        int pairs = 0, deps = 0;
        if (Learned is { Samples.Count: > 0 } lp)
        {
            var at = lp.Samples.Where(x => x.Kind == "arrival" && x.Runway == arr.Ident).Select(x => x.T).OrderBy(t => t).ToList();
            var dt = lp.Samples.Where(x => x.Kind == "departure" && x.Runway == dep.Ident).Select(x => x.T).ToList();
            deps = dt.Count;
            foreach (var t in dt)
            {
                var i = at.BinarySearch(t - 30); if (i < 0) i = ~i;
                if (i < at.Count && at[i] <= t + 30) pairs++;
            }
        }
        // Too few real departures there to tell: as before (side by side), logged as LAIA's fallback.
        var thin = deps < 40;
        var ok = thin || (pairs >= 20 && pairs * 20 >= deps);
        lock (_depArr) _depArr[key] = ok;
        Log($"{dep.Ident} departures with {arr.Ident} arrivals: {Math.Abs(dep.Offset(arr.Threshold)) * 3.281:N0} ft apart — {(thin ? $"too few real departures to tell ({deps}) — side by side as before (LAIA's fallback)" : ok ? $"allowed together ({pairs} of {deps} real departures lifted off within 30 s of a real arrival's short final)" : $"not together ({pairs} of {deps} real departures did) — a departure waits for that runway's arrivals too")}");
        return ok;
    }

    /// <summary>The departure's way 3 nm on is no nearer the other runway's centreline than it is now.</summary>
    private bool TurnsAwayFrom(Flight d, RunwayEnd other)
    {
        if (d.Path is null) return false;
        var ahead = d.Path.At(Math.Min(d.Path.Length, d.S + 3 * Geo2.MPerNm)).p;
        return Math.Abs(other.Offset(ahead)) >= Math.Abs(other.Offset(d.Pos)) - 50;
    }

    /// <summary>The runways parallel to this one (within 10°) closer than 2,500 ft — run as one unless real traffic shows otherwise.</summary>
    private IEnumerable<RunwayEnd> CloseParallels(RunwayEnd r) =>
        Apt.Ends.Where(e => e.Runway != r.Runway && Math.Abs(Geo2.Diff(e.Heading, r.Heading)) < 10 && Math.Abs(r.Offset(e.Threshold)) < 762);

    /// <summary>
    /// Side-by-side finals allowed (user, 14 Dec: "side by side arrivals aren't a conflict, IF the runways are greater than
    /// 2,500 feet apart, and/or the airport has a waiver, like SFO"; "no stagger for 2,500–3,600, preferred but not
    /// mandatory"): 2,500 ft (762 m) or more between the centrelines; closer, only where real arrivals to the two runways
    /// were seen side by side (both lined up, under 1.5 nm apart, five times or more) — the real data standing in for the
    /// approval LAIA can't read.
    /// </summary>
    internal bool ParallelFinalsAllowed(RunwayEnd a, RunwayEnd b)
    {
        if (Math.Abs(a.Offset(b.Threshold)) >= 762 || ExemptPair(Apt.Icao, a.Ident, b.Ident)) return true;
        var key = (Math.Min(a.Runway, b.Runway), Math.Max(a.Runway, b.Runway));
        if (_sideBySide.TryGetValue(key, out var known)) return known;
        var seen = 0;
        if (Learned is { Samples.Count: > 0 } lp)
        {
            List<(double t, V2 p)> Lined(RunwayEnd r) => lp.Samples.Where(x => x.Kind == "arrival" && x.Runway == r.Ident)
                .SelectMany(x => x.Points.Select(q => (t: x.T - q[3], p: Apt.Map.ToXY(q[0], q[1]))))
                .Where(z => r.Along(z.p) < 0 && Math.Abs(r.Offset(z.p)) < 0.4 * Geo2.MPerNm).OrderBy(z => z.t).ToList();
            var la = Lined(a); var lb = Lined(b);
            int j = 0;
            foreach (var x in la)
            {
                while (j < lb.Count && lb[j].t < x.t - 10) j++;
                for (var k = j; k < lb.Count && lb[k].t <= x.t + 10; k++)
                    if ((lb[k].p - x.p).Length < 1.5 * Geo2.MPerNm) { seen++; break; }
                if (seen >= 5) break;
            }
        }
        _sideBySide[key] = seen >= 5;
        Log($"{a.Ident} and {b.Ident}: {Math.Abs(a.Offset(b.Threshold)) * 3.281:N0} ft apart — side-by-side finals {(seen >= 5 ? "allowed (real arrivals seen side by side there)" : "not allowed (no real side-by-side arrivals seen): in trail")}");
        return seen >= 5;
    }

    /// <summary>
    /// An arrival joining its own final beside the user joining theirs (user, 15 Dec, KLAX: DAL1131 for 24R was stopped
    /// at 6,000 ft and then held level 400 ft above the user, who was joining 25L 3 nm away — it reached the runway 940 ft
    /// high and went around; of 3,102 pairs of real 24R/25L arrivals in the air together, 285 came within 3 nm and
    /// 1,000 ft, mostly 6–10 nm out at about 3,000 ft while joining): both within 16 nm of their own runways, heading
    /// within 60° of them, parallel runways 2,500 ft or more apart, and real arrivals to the two seen that close while
    /// joining five times or more. Then it isn't a conflict; elsewhere the 3 nm / 1,000 ft rule stands.
    /// </summary>
    internal bool JoiningBesideUser(Flight o)
    {
        if (o.Kind != "arrival" || o.Rwy is not { } r1 || UserPos is not { } u || UserOnGround || UserArr is not { Rwy: { } r2 }) return false;
        if (!string.Equals(UserDestination, Apt.Icao, StringComparison.OrdinalIgnoreCase) || r1.Runway == r2.Runway) return false;
        if (Math.Abs(Geo2.Diff(r1.Heading, r2.Heading)) >= 10) return false;
        bool Joining(V2 p, double trk, RunwayEnd r) => (p - r.Threshold).Length < 16 * Geo2.MPerNm && r.Along(p) < 0 && Math.Abs(Geo2.Diff(trk, r.Heading)) < 60;
        if (!Joining(o.Pos, o.Heading, r1) || !Joining(u, UserTrack, r2)) return false;
        // Both established on their own finals: side by side is how parallels work, no height needed between them (1 Jan, KMSP JIA5302: kept 1,000 ft over the
        // pilot on the next final until 5 miles out, 750 ft too high to land, and went around beside him).
        static bool On(V2 p, double trk, RunwayEnd r) => Math.Abs(r.Offset(p)) < 0.35 * Geo2.MPerNm && Math.Abs(Geo2.Diff(trk, r.Heading)) < 15;
        if (On(o.Pos, o.Heading, r1) && On(u, UserTrack, r2)) return ParallelFinalsAllowed(r1, r2);
        return Math.Abs(r2.Offset(r1.Threshold)) >= 762 && JoinSeen(r1, r2);
    }

    /// <summary>Real arrivals to these two runways within 3 nm and 1,000 ft of each other while both within 16 nm of their runways, five times or more.</summary>
    private bool JoinSeen(RunwayEnd a, RunwayEnd b)
    {
        var key = (Math.Min(a.Runway, b.Runway), Math.Max(a.Runway, b.Runway));
        lock (_joinSeen) if (_joinSeen.TryGetValue(key, out var known)) return known;
        var seen = 0;
        if (Learned is { Samples.Count: > 0 } lp)
        {
            List<(double t, V2 p, double alt)> Near(RunwayEnd r) => lp.Samples.Where(x => x.Kind == "arrival" && x.Runway == r.Ident)
                .SelectMany(x => x.Points.Where(q => q.Length >= 4).Select(q => (t: x.T - q[3], p: Apt.Map.ToXY(q[0], q[1]), alt: q[2])))
                .Where(z => (z.p - r.Threshold).Length < 16 * Geo2.MPerNm).OrderBy(z => z.t).ToList();
            var la = Near(a); var lb = Near(b);
            var j = 0;
            foreach (var x in la)
            {
                while (j < lb.Count && lb[j].t < x.t - 10) j++;
                for (var k = j; k < lb.Count && lb[k].t <= x.t + 10; k++)
                    if ((lb[k].p - x.p).Length < 3 * Geo2.MPerNm && Math.Abs(lb[k].alt - x.alt) < 1000) { seen++; break; }
                if (seen >= 5) break;
            }
        }
        lock (_joinSeen) _joinSeen[key] = seen >= 5;
        Log($"{a.Ident} and {b.Ident}: aircraft joining their own finals side by side {(seen >= 5 ? "allowed (real arrivals seen within 3 nm and 1,000 ft while joining)" : "not allowed (not seen in real traffic): 3 nm / 1,000 ft")}");
        return seen >= 5;
    }
    private readonly Dictionary<(int, int), bool> _joinSeen = new();

    /// <summary>The runway the user took off from: past its threshold, near its line and going its way (null if none fits).</summary>
    internal RunwayEnd? UserDepartedFrom(V2 u) => _userDepOn && _userDepRwy is { } known && known.Along(u) > 0 && u.Length < 12 * Geo2.MPerNm ? known   // the one he really took off from
        : Apt.Ends
        .Where(r => r.Along(u) > 0 && Math.Abs(Geo2.Diff(r.Heading, UserTrack)) < 45 && Math.Abs(r.Offset(u)) < 2 * Geo2.MPerNm)
        .OrderBy(r => Math.Abs(r.Offset(u))).FirstOrDefault();

    /// <summary>Lined up on its own final: behind its runway, within 0.4 nm of the centreline, heading along it, 25 nm or closer.</summary>
    internal bool LinedUp(Flight f) => f.Rwy is { } r && r.Along(f.Pos) < 0 && Math.Abs(r.Offset(f.Pos)) < 0.4 * Geo2.MPerNm
        && Math.Abs(Geo2.Diff(f.Heading, r.Heading)) < 20 && -r.Along(f.Pos) < 25 * Geo2.MPerNm;

    /// <summary>For the user's notices: catching up traffic on the same arrival (text), until.</summary>
    internal (string text, double until)? StreamAdvice;
    private readonly HashSet<string> _streamLogged = new();

    /// <summary>
    /// One in-trail line per arrival stream, whatever runway each is for (user, 14 Dec, TIST–KATL: "separation on an
    /// arrival or downwind must be maintained until the final turn to final regardless of runway assignment. On a STAR or
    /// even on vectors for the approach to a field with no STAR that horizontal separation must be kept" — he closed from
    /// 9 nm to 1.3 nm on DAL1757, both on JJEDI4, it for 27L and he for 28; nothing slowed either). The real data agrees:
    /// of 313 real arrivals from the southeast into ATL, the next one ahead from the same direction was under 5 nm only
    /// 1–6 % of the time and under 3 nm once in about 630, same runway or not (10 % under about 6 nm). Every 2 s, for
    /// arrivals on the same stream (STAR, else direction) not yet lined up on their own finals — LAIA's pairs for
    /// different runways (the landing sequence spaces those for the same one), and the user with any of LAIA's: where the
    /// one behind would be closer than the stream's spacing (6 nm, 7 above 18,000 ft) within 5 minutes, the one ahead
    /// is sped up first when nobody is close ahead of it, then the one behind slowed — for the user, a notice with the
    /// speed that keeps the gap ("You're catching DAL1757 on JJEDI4, 9 nm ahead — slowing to 280 kt, its speed, keeps
    /// about 6 nm behind it").
    /// </summary>
    private void StreamSpacing()
    {
        var nm = Geo2.MPerNm;
        var arr = Flights.Where(f => f.Kind == "arrival" && !f.Done && !f.OnGround && f.Path is not null && f.Rwy is not null
            && f != UserArr && f.Phase is "arriving" or "approach" && !LinedUp(f)).ToList();
        double Target(double altA, double altB) => Math.Max(altA, altB) > 18000 ? 7 : 6;
        bool SameStream(Flight a, Flight b) => StreamKey(a) == StreamKey(b) && Math.Abs(Geo2.Diff(a.Heading, b.Heading)) < 60;
        V2 AtT(Flight f, double t, double k = 1) => f.Path!.At(Math.Min(f.Path.Length, f.S + f.Gs * k * Kt * t)).p;
        // Until either turns onto its own final (12 nm or less to fly): after that their own runways' rules apply, and two
        // finals that cross or run side by side meet near the field by design (CI, 14 Dec: arrivals for crossing runways 27
        // and 36 slowed in trail 19 nm apart because their projections met at the airport).
        bool BeforeFinal(Flight f, double t, double k) => f.ThrS - (f.S + f.Gs * k * Kt * t) > 12 * nm;
        double MinGap(Flight a, double ka, Flight b, double kb)
        {
            var m = double.MaxValue;
            for (var t = 0.0; t <= 300 && BeforeFinal(a, t, ka) && BeforeFinal(b, t, kb); t += 20) m = Math.Min(m, (AtT(a, t, ka) - AtT(b, t, kb)).Length);
            return m / nm;
        }
        // LAIA's own, for different runways.
        for (var i = 0; i < arr.Count; i++)
            for (var j = i + 1; j < arr.Count; j++)
            {
                var a = arr[i]; var b = arr[j];
                // Runways sequenced together already (close parallels, crossing runways) are the landing sequence's.
                if (a.Rwy!.Runway == b.Rwy!.Runway || CloseParallel(a.Rwy, b.Rwy!) || Crossing(a.Rwy, b.Rwy!) is not null || !SameStream(a, b) || (a.Pos - b.Pos).Length > 25 * nm) continue;
                var (lead, back) = V2.Dot(b.Pos - a.Pos, V2.FromBearing(a.Heading)) > 0 ? (b, a) : (a, b);
                // The 19 Nov gaps by where they are (user, 14 Dec: "aircraft need to be spaced properly ... 10 nm before the
                // STAR, 7 on it, 5 on the approach"); 7 above 18,000 ft at the least.
                // Within reach of the user (in or near their drawing range, or going where they're going) the 19 Nov gaps;
                // elsewhere 6 nm (7 above 18,000 ft), above the FAA minimum (user, 14 Dec: "aircraft far away still need
                // standard FAA spacing at a minimum").
                var forUser = NearUser(lead) || NearUser(back) || UserArr is not null;
                var target = !forUser ? Target(lead.AltFt, back.AltFt) : Math.Max(Math.Max(lead.AltFt, back.AltFt) > 18000 ? 7 : 0,
                    Math.Max(InjectGap(back.AppNm, back.StarNm)((back.ThrS - back.S) / nm), InjectGap(lead.AppNm, lead.StarNm)((lead.ThrS - lead.S) / nm)));
                // Never under what real controllers leave in-trail at that distance (learned from ADS-B, 28 Dec).
                var learnedGap = LearnedGapNm(back.Rwy!, (back.Pos - back.Rwy!.Threshold).Length / nm);
                if (!double.IsNaN(learnedGap)) target = Math.Max(target, learnedGap);
                // Acts when it's closing up, and also when it's already inside the gap even if opening (KLAX, 14 Dec: JBU2501
                // and AAL2902 side by side on SEAVU2 were left alone because the faster one was pulling ahead); a stream
                // steady at the gap or more is left alone (CI, 14 Dec: a rush 3 nm apart was slowed to 210 kt all round).
                var gapNow = (lead.Pos - back.Pos).Length / nm;
                var minGap = MinGap(lead, 1, back, 1);
                if (minGap >= target || (minGap > gapNow - 0.5 && (gapNow >= 3 || !forUser))) continue;
                var limit = lead.AltFt < 11500 ? 250.0 : 300.0;
                var faster = Math.Min(lead.Ias + 20, limit);
                var clearAhead = !Flights.Any(o => o != lead && o != back && !o.OnGround && !o.Done && o.Kind == "arrival" && Math.Abs(o.AltFt - lead.AltFt) < 1500
                    && (o.Pos - lead.Pos).Length < 10 * nm && V2.Dot(o.Pos - lead.Pos, V2.FromBearing(lead.Heading)) > 0);
                var key = lead.Callsign + ">" + back.Callsign;
                // Not sped up once in its landing sequence: the sequence owns its speed there.
                // Nor one being slowed for its own runway's sequence (CI, 14 Dec: DAL607, losing 298 s for 27, sped up to
                // 237 kt to stay ahead of DAL614 for 27R — its slot was lost, vectors followed and DAL609 broke off).
                if (!lead.InSeq && lead.SlowDv <= 0 && lead.Delay < 30 && faster > lead.Ias + 5 && clearAhead && MinGap(lead, faster / Math.Max(1, lead.Ias), back, 1) >= target)
                {
                    if (_streamLogged.Add(key + "+")) Log($"{lead.Callsign}: increase speed to {faster:0} knots, staying ahead of {back.Callsign} on {StreamKey(lead)} ({lead.Rwy.Ident} and {back.Rwy.Ident}, {(lead.Pos - back.Pos).Length / nm:0.0} nm apart)");
                    lead.BoostKt = faster; lead.BoostUntil = Time + 60;
                    continue;
                }
                var slower = Math.Max(back.P.Family == "turboprop" ? 180 : back.AltFt < 11500 ? 220 : 250, Math.Min(back.Ias, lead.Ias) - 10);
                if (slower < back.Ias - 3)
                {
                    if (_streamLogged.Add(key + "-")) Log($"{back.Callsign}: reduce speed to {slower:0} knots, in trail behind {lead.Callsign} on {StreamKey(back)} ({back.Rwy.Ident} and {lead.Rwy.Ident}, {(lead.Pos - back.Pos).Length / nm:0.0} nm apart)");
                    back.TrailKt = slower; back.TrailUntil = Time + 60;
                }
            }
        // The user and LAIA's arrivals on the user's stream: the shared picture's now (UserSpacing, 28 Dec), for every way
        // in, not just the pilot's own STAR.
        StreamAdvice = null;
        if (PictureSpacesUser) return;
        if (UserArr is not { } ua || UserOnGround || UserPos is not { } up || LinedUp(ua) || (ua.Rwy is { } urw && (up - urw.Threshold).Length < 4 * nm)) { StreamAdvice = null; return; }
        var uKey = StreamKey(ua);
        string? advice = null;
        foreach (var o in arr)
        {
            // From further out (40 nm), so the speed comes early (user, 24 Dec: slowed to 230 then 200 kt high up behind DAL869).
            if (StreamKey(o) != uKey || Math.Abs(Geo2.Diff(o.Heading, UserTrack)) > 60 || (o.Pos - up).Length > 40 * nm) continue;
            var ahead = V2.Dot(o.Pos - up, V2.FromBearing(UserTrack)) > 0;
            var target = Target(o.AltFt, UserAltFt);
            double Gap(double ko, double ku)
            {
                var m = double.MaxValue;
                for (var t = 0.0; t <= 300 && BeforeFinal(o, t, ko); t += 20) m = Math.Min(m, (AtT(o, t, ko) - (up + V2.FromBearing(UserTrack) * (UserGs * ku * Kt * t))).Length);
                return m / nm;
            }
            var nowGap = (o.Pos - up).Length / nm;
            var g0 = Gap(1, 1);
            if (g0 >= target || g0 > nowGap - 0.5) continue;   // not closing up
            if (ahead)
            {
                // The one ahead sped up first, when nobody is close ahead of it.
                var limit = o.AltFt < 11500 ? 250.0 : 300.0;
                var faster = Math.Min(o.Ias + 20, limit);
                var clearAhead = !Flights.Any(x => x != o && !x.OnGround && !x.Done && x.Kind == "arrival" && Math.Abs(x.AltFt - o.AltFt) < 1500
                    && (x.Pos - o.Pos).Length < 10 * nm && V2.Dot(x.Pos - o.Pos, V2.FromBearing(o.Heading)) > 0);
                var k = faster / Math.Max(1, o.Ias);
                if (!o.InSeq && !o.BehindUser && o.SlowDv <= 0 && o.Delay < 30 && faster > o.Ias + 5 && clearAhead)
                {
                    if (_streamLogged.Add(o.Callsign + ">you+")) Log($"{o.Callsign}: increase speed to {faster:0} knots, staying ahead of {UserCallsign} (you) on {uKey} ({(o.Pos - up).Length / nm:0.0} nm)");
                    o.BoostKt = faster; o.BoostUntil = Time + 60;
                }
                else k = 1;
                if (Gap(k, 1) >= target) continue;
                // Then the user: its speed, or 20 kt under it if already close.
                var now = (o.Pos - up).Length / nm;
                var ias = Math.Round((now < target ? o.Ias * k - 20 : o.Ias * k) / 10) * 10;
                ias = Math.Max(ias, UserAltFt < 10500 ? 210 : 250);
                // At cruise as a Mach number, with the descent speed after it (user, 24 Dec: the delay spread over the descent).
                var spd = UserAltFt >= 28000 ? $"Mach {Wind.MachFromCas(ias, UserAltFt):.00}, then {Math.Max(250, ias):0} kt in the descent," : $"{ias:0} kt";
                advice = $"You're catching {o.Callsign} ({o.Type}) on {uKey}, {now:0} nm ahead{(o.Rwy!.Runway != ua.Rwy?.Runway ? $" (for {o.Rwy.Ident})" : "")} — slowing to {spd}{(now < target ? "" : " its speed,")} keeps about {target:0} nm behind it";
                if (_streamLogged.Add(o.Callsign + ">you-advice")) Log($"{UserCallsign} (you): catching {o.Callsign} on {uKey} ({now:0.0} nm, you {UserGs:0} kt, it {o.Gs:0} kt over the ground) — advised {ias:0} kt");
            }
            else
            {
                var slower = Math.Max(o.P.Family == "turboprop" ? 180 : o.AltFt < 11500 ? 220 : 250, Math.Min(o.Ias - 10, UserGs > 0 ? o.Ias - 20 : o.Ias));
                if (slower < o.Ias - 3)
                {
                    if (_streamLogged.Add("you>" + o.Callsign + "-")) Log($"{o.Callsign}: reduce speed to {slower:0} knots, in trail behind {UserCallsign} (you) on {uKey} ({(o.Pos - up).Length / nm:0.0} nm)");
                    o.TrailKt = slower; o.TrailUntil = Time + 60;
                }
            }
        }
        StreamAdvice = advice is null ? (StreamAdvice is { } sa && Time < sa.until ? sa : null) : (advice, Time + 60);
    }

    /// <summary>Already inside the hard minimum (7110.65 5-5-4: 3 nm inside 40 nm of the field below FL180, else 5; and 1,000
    /// ft) of another aircraft in the air — LAIA's or another airport's: its callsign, else null.</summary>
    private string? FloorClash(Flight f)
    {
        var floor = FloorNm(f.Pos, f.AltFt) * Geo2.MPerNm;
        foreach (var x in Flights)
            if (x != f && !x.Done && !x.OnGround && (x.Pos - f.Pos).Length < floor && Math.Abs(x.AltFt - f.AltFt) < 1000) return x.Callsign;
        foreach (var o in Others)
            if (o.AltFt > 500 && (o.Pos - f.Pos).Length < floor && Math.Abs(o.AltFt - f.AltFt) < 1000) return $"{o.Callsign} ({o.Airport})";
        return null;
    }

    /// <summary>The pilot's spacing is the shared picture's (UserSpacing).</summary>
    private static bool PictureSpacesUser => true;

    private static bool tooCloseNow(double gapNm, double needNm) => gapNm < needNm - 0.5;

    /// <summary>
    /// The highest level at least 1,000 ft below <paramref name="aboveFt"/> that suits a course (user, 10 Dec: "odd
    /// altitudes go east, even altitudes go west — if you descend only 1,000 ft, it's head on with opposite-direction
    /// traffic"): eastbound (000–179°) odd thousands, westbound even — so 2,000 ft below same-direction traffic.
    /// </summary>
    internal static double DirectionLevelBelow(double aboveFt, double course)
    {
        var east = Geo2.Norm(course) < 180;
        var level = Math.Floor((aboveFt - 1000) / 1000) * 1000;
        while (level > 0 && ((int)Math.Round(level / 1000) % 2 == 1) != east) level -= 1000;
        return level;
    }

    /// <summary>
    /// A neighbouring field's arrival over the main airport's traffic (user, 13 Nov: MLB's arrivals on BITHO7 cross
    /// MCO's east side): the satellite's traffic is kept clear of the primary's, as an approach control would — where,
    /// in the next 2 minutes, descending would bring it within 3.5 nm and 1,000 ft of the main airport's traffic below,
    /// it stops 1,000 ft above the highest that traffic gets while near (in whole thousands). NaN when nothing's there.
    /// </summary>
    private double ProbeDescent(Flight f)
    {
        if (f.Path is null || f.Phase is "final" or "flare" or "landing roll" or "go-around" || (f.ThrS - f.S) / Geo2.MPerNm < 8) return double.NaN;
        double floor = double.NaN; string? who = null;
        foreach (var o in OthersAndUser())
        {
            // A neighbour's arrival over the main airport's traffic; and (22 Nov, KLGA/KJFK) the main airport's arrival
            // over a neighbour's departure climbing below it — LaGuardia's arrivals kept descending onto JFK's departures
            // whose climbs had been stopped (JBU625 at 4,829 ft, DAL2140 down through 5,204 ft 2.9 nm away).
            if (!(o.Main || (!RunwayOnly && o.Kind == "departure")) || o.AltFt > f.AltFt + 500 || (o.Pos - f.Pos).Length > 20 * Geo2.MPerNm) continue;
            // An arrival behind the user in the same runway's sequence is spaced by distance, not kept above (KATL,
            // 15 Nov: DAL2266, behind the user for 08L, "descent stopped at 5,000 ft for DAL1196 (you) below" — it would
            // end up high on the approach).
            if (o.Phase == "user" && UserArr is { Rwy: { } ur } && f.Rwy?.Runway == ur.Runway && string.Equals(UserDestination, Apt.Icao, StringComparison.OrdinalIgnoreCase)) continue;
            // Nor one joining its own parallel final beside the user joining theirs, where real traffic does (KL5).
            if (o.Phase == "user" && JoiningBesideUser(f)) continue;
            double highest = double.MinValue; var conflict = false;
            for (var t = 0.0; t <= 120; t += 10)
            {
                var fp = f.Path.At(Math.Min(f.Path.Length, f.S + f.Gs * 0.5144 * t)).p;
                var op = Ahead(o, t);
                var oAlt = o.AltFt + (o.Kind == "departure" ? Math.Max(0, o.Vs) : Math.Min(0, o.Vs)) * t / 60;
                var fAlt = f.AltFt + Math.Min(0, f.Vs) * t / 60;
                var lat = (fp - op).Length;
                if (lat < 5 * Geo2.MPerNm) highest = Math.Max(highest, Math.Max(o.AltFt, oAlt));
                if (lat < 3.5 * Geo2.MPerNm && Math.Abs(fAlt - oAlt) < 1000) conflict = true;
            }
            if (!conflict || highest == double.MinValue) continue;
            var level = Math.Ceiling((highest + 1000) / 1000) * 1000;
            if (level > f.AltFt + 200) continue;   // it's below already: the other side's rules keep them apart
            if (double.IsNaN(floor) || level > floor) { floor = level; who = $"{o.Callsign} ({o.Airport})"; }
        }
        // This airport's own departures climbing out below (KORD, 18 Nov: departures stopped their climb 1,000 ft
        // below an arrival, which then kept descending onto them — 0.7 nm and 860 ft apart). The same probe along
        // both paths: it stops 1,000 ft above the highest the departure gets while near.
        foreach (var o in Flights)
        {
            if (o.Kind != "departure" || o.OnGround || o.Done || o.Path is null || o.AltFt > f.AltFt + 500 || (o.Pos - f.Pos).Length > 20 * Geo2.MPerNm) continue;
            double highest = double.MinValue; var conflict = false;
            for (var t = 0.0; t <= 120; t += 10)
            {
                var fp = f.Path.At(Math.Min(f.Path.Length, f.S + f.Gs * 0.5144 * t)).p;
                var op = o.Path.At(Math.Min(o.Path.Length, o.S + o.Gs * 0.5144 * t)).p;
                var cap = !double.IsNaN(o.ClimbStop) ? o.ClimbStop : 40000;
                var oAlt = Math.Min(cap, o.AltFt + Math.Max(0, o.Vs) * t / 60);
                var fAlt = f.AltFt + Math.Min(0, f.Vs) * t / 60;
                var lat = (fp - op).Length;
                if (lat < 5 * Geo2.MPerNm) highest = Math.Max(highest, Math.Max(o.AltFt, oAlt));
                if (lat < 3.5 * Geo2.MPerNm && Math.Abs(fAlt - oAlt) < 1000) conflict = true;
            }
            if (!conflict || highest == double.MinValue) continue;
            var level = Math.Ceiling((highest + 1000) / 1000) * 1000;
            if (level > f.AltFt + 200) continue;   // already below it: the departure's climb stop keeps them apart
            if (double.IsNaN(floor) || level > floor) { floor = level; who = o.Callsign; }
        }
        // Another airport's airspace (user, 24 Dec, CSN699 over LaGuardia): where its way in the next 5 minutes passes within
        // 6 nm of another airport LAIA runs, not below the height real arrivals here keep there.
        if (f.Kind == "arrival" && NearFields.Count > 0)
            foreach (var nf in NearFields)
            {
                var fl = AreaFloor(nf.icao, nf.lat, nf.lon);
                if (double.IsNaN(fl) || f.AltFt < fl - 200 || (fl <= floor)) continue;
                for (var t = 0.0; t <= 300; t += 15)
                {
                    var fp = f.Path.At(Math.Min(f.Path.Length, f.S + f.Gs * 0.5144 * t)).p;
                    if ((fp - nf.pos).Length < 6 * Geo2.MPerNm) { floor = fl; who = $"{nf.icao}'s airspace (real arrivals here stay above it)"; break; }
                }
            }
        if (who is not null && f.FloorFor != who)
        {
            f.FloorFor = who; _descentStops++;
            Log($"{f.Callsign}: descent stopped at {floor:N0} ft for {who} below");
        }
        if (who is null) f.FloorFor = null;
        return floor;
    }

    /// <summary>
    /// Waiting in a line, not stuck (KORD, 16 Nov: UAL416, UAL938 and UAL1819 were removed after 5 minutes in the queue
    /// behind UAL1779, which was waiting its turn for runway 10C): the aircraft it's waiting for — or the one that one
    /// waits for, and so on — is moving, holding short, lining up or at a hold line for a crossing. A ring of aircraft
    /// each waiting for the next is a real jam and still counts.
    /// </summary>
    private bool InQueue(Flight f)
    {
        var seen = new HashSet<Flight> { f };
        var x = f.BlockedBy;
        for (var i = 0; i < 12 && x is not null; i++)
        {
            if (!seen.Add(x) || x.Done) return false;
            if (!x.OnGround || x.Gs > 0.5 || x.Phase is "holding short" or "lining up" or "lined up" or "takeoff roll" or "landing roll") return true;
            if (x.Stops.Any(st => !st.Cleared && Math.Abs(st.S - x.S) < 3)) return true;
            x = x.BlockedBy;
        }
        return false;
    }

    /// <summary>The ring of ground aircraft each waiting for the next, back to this one (null if there's no ring).</summary>
    private static List<Flight>? Ring(Flight f)
    {
        var ring = new List<Flight> { f };
        var x = f.BlockedBy;
        for (var i = 0; i < 5 && x is not null; i++)
        {
            if (x == f) return ring;
            if (ring.Contains(x)) return null;
            ring.Add(x);
            x = x.BlockedBy;
        }
        return null;
    }

    private void TakeoffRoll(Flight f, double dt)
    {
        var headwind = Wind.Headwind(f.Heading);
        f.Ias += f.P.RollAccel * dt * (f.Ias < 40 ? 0.7 : 1.0);
        f.Gs = Math.Max(0, f.Ias - headwind);
        if (f.Ias < 25) f.Gs = Math.Min(f.Gs, f.Ias); // early in the roll
        f.S += f.Gs * Kt * dt;
        var (p, dir, _) = f.Path!.At(f.S);
        f.Pos = p;
        f.Heading = dir;
        if (f.Ias >= f.P.Vr) f.Pitch = Math.Min(f.Pitch + 3 * dt, 9);
        if (f.Ias >= f.P.Vr + 7)
        {
            f.OnGround = false;
            f.LiftoffTime = Time;
            if (f.Rwy is not null) _lastDep[f.Rwy.Runway] = f;
            f.Reserve = -1;
            f.Vs = 600;
            f.SetPhase("climbing", Time);
            if (!f.Test) _leftHere[f.Callsign] = Time;
            Log($"{f.Callsign}: airborne from runway {f.Rwy!.Ident}{(f.Route.Length > 0 ? " on the " + f.Route + " departure" : "")}{(f.DepConeNote.Length > 0 ? $" ({(f.SidKind == "hybrid" ? "hybrid SID, vectors: " : "vectors: ")}{f.DepConeNote})" : f.SidKind == "pilot-nav" ? " (pilot-nav SID, as published)" : "")}{f.DepReport}");
        }
    }

    /// <summary>The most a type can climb at this height: about 1.8× its table initial rate below 10,000 ft, 1.4× to
    /// 20,000, 1.1× above (a light airliner low down climbs 3,500–4,500 ft/min; near its ceiling a few hundred).</summary>
    private static double MaxClimbFpm(Flight f) => f.P.ClimbFpm * (f.AltFt < 10000 ? 1.8 : f.AltFt < 20000 ? 1.4 : f.AltFt < 30000 ? 1.1 : 0.7);

    private void Climb(Flight f, double dt)
    {
        var rwy = f.Rwy!;
        var agl = f.AltFt - rwy.ElevationFt;
        f.Lights = Nav | Beacon | Logo | Strobes | (f.AltFt < 10000 ? Landing : 0);
        if (agl > 100 && Time - f.LiftoffTime > 3) f.Gear = false;
        double targetIas = agl < 1500 ? f.P.V2 + 15 : f.AltFt < 10000 ? 250 : 290;
        // As fast as the real departures it's flown like are here (user, 12 Dec — the speeds had been a fixed 250/290):
        // their median indicated speed this many nm from the runway, never above 250 below 10,000 ft.
        if (agl >= 1500 && f.DepRef is { } dsr)
        {
            var kNm = (int)Math.Round((f.S - f.DepRefS0) / Geo2.MPerNm);
            if (kNm >= 0 && kNm < dsr.IasMid.Length && !double.IsNaN(dsr.IasMid[kNm]))
                targetIas = Math.Max(f.P.V2 + 20, f.AltFt < 10000 ? Math.Min(250, dsr.IasMid[kNm]) : Math.Min(340, dsr.IasMid[kNm]));
        }
        if (!double.IsNaN(f.DepSpeedCap) && agl > 1500) targetIas = Math.Min(targetIas, Math.Max(f.P.V2 + 20, f.DepSpeedCap));
        // Never slower than the user closing in behind on the same way out (agreed 27 Dec, KSJC: the user, 1½ min behind
        // SWA4387 at 230–240 kt, caught it — 0.9–1.1 nm and about 550 ft for minutes): it gets the speed it needs, within
        // 250 kt below 10,000 ft.
        f.UserCatchIas = double.NaN;
        // Really on his departure: he took off from here, it's ahead of him and not miles off to the side, and both are still climbing out
        // (1 Jan: said of SWA2865 42 nm away, and of JZA824 off KDCA while he was arriving at KIAD).
        if (agl > 1500 && UserTraffic() is { } me && me.Phase == "user" && Math.Abs(Geo2.Diff(me.Track, f.Heading)) < 60
            && (UserOrigin is not { Length: > 0 } uog || uog.Equals(Apt.Icao, StringComparison.OrdinalIgnoreCase)) && UserArr is null
            && me.Pos.Length < 60 * Geo2.MPerNm && me.AltFt < 18000 && Math.Abs(V2.Cross(V2.FromBearing(me.Track), f.Pos - me.Pos)) < 3 * Geo2.MPerNm)
        {
            var rel = f.Pos - me.Pos;
            var behind = V2.Dot(rel, V2.FromBearing(me.Track));
            if (behind > 0 && behind < 8 * Geo2.MPerNm && Math.Abs(me.AltFt - f.AltFt) < 2500 && me.GsKt > f.Gs + 5)
            {
                var want = f.Ias + (me.GsKt - f.Gs) + 10;
                targetIas = Math.Max(targetIas, Math.Min(f.AltFt < 10000 ? 250 : IasCap(f), want));
                f.UserCatchIas = targetIas;
            }
        }
        // 91.117(b): 200 knots at or below 2,500 ft within 4 nm of a Class C or D airport.
        if (agl <= 2500 && f.Pos.Length < 4 * Geo2.MPerNm && Airspace.Has200KnotArea(Apt.Icao)) targetIas = Math.Min(targetIas, 200);
        // The SID's published speed limits.
        targetIas = Math.Max(f.P.V2 + 10, Math.Min(targetIas, ProcedureLimit(f, true)));
        // Climbing through the crossover: its Mach from there on (user, 15 Dec: UAL2202 at 582 kt through FL350).
        targetIas = Math.Min(targetIas, IasCap(f));
        // The SID's "at or above" restrictions ahead, planned for (5 Dec, MDPC ASIV3N: DAL1919 climbed at its usual rate
        // and crossed PC801 "at or above 9,000" at 7,423 ft and PC802 "at or above 10,000" at 8,767 — nothing aimed for
        // them): the climb rate each one needs, from the distance to its fix; climbing harder for it (up to about a third
        // more than usual), and slower (a steeper climb) when even that isn't enough.
        var needFpm = 0.0; var needFt = double.NaN;
        foreach (var c in f.AltLimits)
        {
            if (c.Min <= 0 || c.S <= f.S || f.AltFt >= c.Min - 50 || f.FloorsCancelled.Contains(c.S)) continue;
            var sec = (c.S - f.S) / Math.Max(60, f.Gs * Kt);
            var req = (c.Min - f.AltFt) / sec * 60;
            if (req > needFpm) { needFpm = req; needFt = c.Min; }
        }
        if (needFpm > f.P.ClimbFpm * 0.9 && agl > 1000) targetIas = Math.Min(targetIas, Math.Max(f.P.V2 + 20, 220));
        if (agl > 1000) targetIas = AirCoreSpeed(f, targetIas, 99);
        f.Ias += targetIas > f.Ias ? Math.Max(0, Math.Min(Math.Min(targetIas, CurveCapIas(f)) - f.Ias, 1.6 * dt)) : Math.Max(targetIas - f.Ias, -1.0 * dt);
        var targetVs = agl < 1500 ? f.P.ClimbFpm : f.P.ClimbFpm * (f.Ias < targetIas - 5 ? 0.7 : 0.9);
        // Copy the real climb mile by mile (user, 13 Dec, KSEA–KIAD: departures were in the real departures' height band
        // only half the time, 264 times too low and 12 too high — the climb rate was LAIA's fixed table, 2,500 ft/min for
        // every narrowbody, flown at 70–90%): the rate that puts it at the real departures' median height 2 nm ahead, at
        // the speed it's flying. LAIA's table only caps it at what the type can physically do (about 1.8× its table
        // initial rate low down, less higher up).
        if (agl >= 800 && f.DepRef is { } drc && !double.IsNaN(f.DepRefS0))
        {
            var kNow = (f.S - f.DepRefS0) / Geo2.MPerNm;
            var kAim = (int)Math.Ceiling(kNow + 2);
            if (kNow >= 0 && kAim < drc.AltMid.Length && !double.IsNaN(drc.AltMid[kAim]))
            {
                var gsKt = Math.Max(120, f.Gs);
                var minutes = (kAim - kNow) / gsKt * 60;
                var want = (drc.AltMid[kAim] - f.AltFt) / Math.Max(0.2, minutes);
                targetVs = Math.Clamp(want, 500, MaxClimbFpm(f));
                f.RealClimbFollowed = true;
            }
        }
        if (agl >= 800) AirCoreClimbRate(f, ref targetVs);
        if (needFpm > targetVs && agl > 400) targetVs = Math.Min(Math.Max(f.P.ClimbFpm * 1.35, f.RealClimbFollowed ? MaxClimbFpm(f) : 0), needFpm * 1.1);
        if (Time < f.UserClimbUntil) targetVs = Math.Max(targetVs, MaxClimbFpm(f));   // above the pilot climbing out beside it: out of his way
        f.DbgWant = needFt; f.DbgFloor = needFt; f.DbgPlan = double.NaN;
        // The SID's "at or below" restrictions ahead: level off at them until the fix is passed.
        var cap = f.AltLimits.Where(c => c.Max > 0 && c.S > f.S - 0.2 * Geo2.MPerNm).Select(c => c.Max).DefaultIfEmpty(double.MaxValue).Min();
        // Kept under the pilot climbing out beside it (UserPicture.cs).
        if (Time < f.UserCapUntil) cap = Math.Min(cap, Math.Max(f.UserCapFt, f.AltFt));
        // Departure control: stop the climb below an arrival it would otherwise climb into (radar vectors or not).
        if (Time - f.ProbeAt >= 2) { f.ProbeAt = Time; f.ClimbStop = ProbeArrivals(f, f.P.ClimbFpm * 0.8); }
        // A stop below where it already is holds the altitude it had when the stop came — not "where it is now" every
        // 2 s, which crept up with the climb still easing off (22 Nov, KLGA: UAL2485 "climb stopped at" 3,852, 3,973,
        // 4,053, 4,075 ft while UAL1499 and UAL1826 came down to 778 ft above it).
        if (double.IsNaN(f.ClimbStop)) f.ClimbHoldFt = double.NaN;
        else
        {
            if (f.ClimbStop < f.AltFt && double.IsNaN(f.ClimbHoldFt)) f.ClimbHoldFt = f.AltFt;
            cap = Math.Min(cap, Math.Max(f.ClimbStop, double.IsNaN(f.ClimbHoldFt) ? Math.Min(f.AltFt, cap) : f.ClimbHoldFt));
        }
        // The SID's top altitude (MCO: 7,000 ft, under the arrivals' "at or above 8,000"): level there; the climb is
        // given early once it's clear of the arrivals, and in any case 10 minutes after take-off.
        if (!f.ClimbReleased)
        {
            if (f.AltFt > f.TopAltFt - 1500 && Time - f.ReleaseAt >= 4)
            {
                f.ReleaseAt = Time;
                if (double.IsNaN(f.TopReachedAt) && f.AltFt > f.TopAltFt - 100) f.TopReachedAt = Time;
                var clear = ClearToClimb(f, f.P.ClimbFpm * 0.8);
                if (clear || Time - f.LiftoffTime > 600)
                {
                    f.ClimbReleased = true;
                    _releases++;
                    var held = double.IsNaN(f.TopReachedAt) ? 0 : Time - f.TopReachedAt;
                    if (held > 20) { _heldAtTop++; _heldSec += held; }
                    Log($"{f.Callsign}: climb above {f.TopAltFt:N0} ft ({f.TopSource}) given at {f.AltFt:N0} ft, {f.Pos.Length / Geo2.MPerNm:0.0} nm out" +
                        (clear ? held > 20 ? $", clear of the arrivals after {held:0} s level" : ", nothing in the way" : ", 10 minutes after take-off"));
                }
            }
            if (!f.ClimbReleased) cap = Math.Min(cap, f.TopAltFt);
        }
        if (f.Rwy is { } dr) TechLevel(f, dr, false, 0);
        if (!double.IsNaN(f.TechLevelUntil) && Time < f.TechLevelUntil) cap = Math.Min(cap, Math.Max(f.TechLevelFt, Math.Min(f.AltFt, f.TechLevelFt)));
        // Never above its cruise (9 Dec: departures kept flying near the user climbed on past 60,000 ft): the level real
        // flights to its destination cruise at, else one for the distance; never above FL410.
        cap = Math.Min(cap, DepCruiseFt(f));
        // A level-off given by ATC (a stop for traffic, the SID's top altitude, a learned technique) cancels the "at or
        // above" restrictions above it that it then can't make — as "climb via SID except maintain 5,000" does: they're
        // not misses, and not climbed for once the climb is given again.
        var atcCap = Math.Min(!double.IsNaN(f.ClimbStop) ? Math.Max(f.ClimbStop, double.IsNaN(f.ClimbHoldFt) ? f.AltFt : f.ClimbHoldFt) : double.MaxValue,
            Math.Min(!f.ClimbReleased ? f.TopAltFt : double.MaxValue, !double.IsNaN(f.TechLevelUntil) && Time < f.TechLevelUntil ? f.TechLevelFt : double.MaxValue));
        if (atcCap < double.MaxValue && f.AltFt >= atcCap - 300)
            foreach (var c in f.AltLimits)
            {
                if (c.Min <= atcCap + 100 || c.S <= f.S || f.FloorsCancelled.Contains(c.S)) continue;
                // Still makeable at the best climb once released 30 s from now? Then it stands.
                var sec = (c.S - f.S) / Math.Max(60, f.Gs * Kt) - 30;
                if (sec > 0 && f.AltFt + f.P.ClimbFpm * 1.35 * sec / 60 >= c.Min) continue;
                f.FloorsCancelled.Add(c.S);
            }
        if (cap < double.MaxValue) targetVs = Math.Min(targetVs, Math.Max(0, (cap - f.AltFt) * 3));
        f.Vs += Math.Clamp(targetVs - f.Vs, -500 * dt, 600 * dt);
        f.AltFt += f.Vs / 60 * dt;
        MoveAir(f, dt);
        var fpa = Math.Atan2(f.Vs, Math.Max(60, f.Gs) * 101.27) * 180 / Math.PI;
        var alpha = Math.Clamp(2.5 + (250 - f.Ias) / 30, 2.5, 6.5);
        f.Pitch += Math.Clamp(fpa + alpha - f.Pitch, -2 * dt, 2 * dt);
        if (f.Pos.Length > 28 * Geo2.MPerNm || f.AltFt > 14000)
        {
            var (cla, clo) = Apt.Map.ToLatLon(f.Pos);
            // Kept flying here, by the full engine, while it's in your drawing range (user, 14 Dec, KIAH: three departures
            // handed to the whole sky's simpler model within 3 minutes, all a few miles from the user's climb — slowed in
            // jumps and levelled in front of them: "anything near the user has to be smooth"). Handed over once it's out of
            // the range (60 nm and 10,000 ft, with the drawing's own margin), or 250 nm from here, or after an hour.
            if (NearUser(f) && f.Pos.Length < 250 * Geo2.MPerNm && (double.IsNaN(f.HandOffHeldAt) || Time - f.HandOffHeldAt < 3600))
            {
                if (!f.HandOffHeld)
                {
                    f.HandOffHeld = true; f.HandOffHeldAt = Time;
                    Log($"{f.Callsign}: kept flying by {Apt.Icao} while it's near you (in your drawing range) — climbing on to {DepCruiseFt(f):N0} ft; handed to the whole sky once it's out of the range");
                    if (f.DepRef is { } drh && f.DepBandN > 0)
                        Log($"{f.Callsign}: climbed out toward {f.Other} — against real departures ({drh.How}): height in their middle half {f.DepBandN - f.DepBandHigh - f.DepBandLow} of {f.DepBandN} times ({f.DepBandHigh} above, {f.DepBandLow} below), speed {f.DepSpdN - f.DepSpdFast - f.DepSpdSlow} of {f.DepSpdN} ({f.DepSpdFast} faster, {f.DepSpdSlow} slower)");
                    f.DepBandN = 0;
                }
                KeepGoing(f);
                return;
            }
            f.HandOffHeld = false;
            f.Done = true;
            lock (ClimbedOut) ClimbedOut.Add((f.Callsign, cla, clo, f.AltFt));
            if (f.ChecksMissed.Count > 0) Log($"{f.Callsign}: climbed out on {f.Route}{ChecksReport(f)}");
            // Reviewed against the real departures it was flown like (user, 12 Dec: reviews compare departures too).
            if (f.DepRef is { } drr && f.DepBandN > 0)
                Log($"{f.Callsign}: climbed out toward {f.Other} — against real departures ({drr.How}): height in their middle half {f.DepBandN - f.DepBandHigh - f.DepBandLow} of {f.DepBandN} times ({f.DepBandHigh} above, {f.DepBandLow} below), speed {f.DepSpdN - f.DepSpdFast - f.DepSpdSlow} of {f.DepSpdN} ({f.DepSpdFast} faster, {f.DepSpdSlow} slower)");
        }
    }

    /// <summary>
    /// Inside the user's drawing range: within 63 nm and 11,000 ft of them (the 60 nm and 10,000 ft LAIA draws in, with
    /// the margin an aircraft already drawn gets). False with no user (the self-tests).
    /// </summary>
    internal bool NearUser(Flight f) => UserPos is { } up && (up - f.Pos).Length < 63 * Geo2.MPerNm && Math.Abs(f.AltFt - UserAltFt) < 11000;

    /// <summary>
    /// A departure kept flying past its hand-off: when its path is nearly used up, it goes on from where it is, turning
    /// smoothly toward its destination, 150 nm at a time. Its route's restrictions are behind it by then.
    /// </summary>
    private void KeepGoing(Flight f)
    {
        if (f.Path is not { } gp || gp.Length - f.S > 15 * Geo2.MPerNm) return;
        var brg = BearingTo(f.Other) ?? f.Heading;
        var nm = Geo2.MPerNm;
        var v = Wind.Tas(Math.Max(f.Ias, 250), f.AltFt) * Kt;
        var r = Math.Max(1500, v * v / (G * Math.Tan(25 * Math.PI / 180)));
        var dir = gp.At(f.S).dir;
        var pts = new List<V2> { f.Pos, f.Pos + V2.FromBearing(dir, 3 * nm), f.Pos + V2.FromBearing(dir, 3 * nm) + V2.FromBearing(brg, 150 * nm) };
        f.Path = new PathGeom(pts, _ => r, G * Math.Tan(25 * Math.PI / 180), flyBy: true);
        f.S = 0;
        f.AltLimits.Clear(); f.SpeedLimits.Clear(); f.Stops.Clear(); f.FloorsCancelled.Clear();
        f.Checks.Clear(); f.DepRef = null; f.ClimbReleased = true;
    }

    /// <summary>A departure's cruise level: the one real flights to its destination cruise at (PairRoutes), else one
    /// for the distance and type (as the whole sky's), on its semicircle; never above FL410.</summary>
    internal double DepCruiseFt(Flight f)
    {
        if (!double.IsNaN(f.CruiseCapFt)) return f.CruiseCapFt;
        var dest = Locate?.Invoke(f.Other);
        var course = dest is { } d ? Geo2.BearingDeg(Apt.Data.Lat, Apt.Data.Lon, d.lat, d.lon) : f.Heading;
        var nmTo = dest is { } d2 ? Geo2.DistanceNm(Apt.Data.Lat, Apt.Data.Lon, d2.lat, d2.lon) : 500;
        double want;
        if (f.P.Family != "turboprop" && PairRoutes.Get(Apt.Icao, f.Other) is { CruiseFt: >= 9000 } pr) want = pr.CruiseFt;
        else
        {
            var capF = f.P.Family switch { "turboprop" => 25000, "widebody" or "heavy" => 39000, _ => 37000 };
            want = Math.Clamp((f.P.Family == "turboprop" ? 6000 + nmTo * 80 : 8000 + nmTo * 100), 9000, capF);
        }
        return f.CruiseCapFt = Math.Max(Apt.ElevationFt + 3000, PairRoutes.DirectionLevel(want, course));
    }

    /// <summary>
    /// Where a climbing departure must stop so it never climbs into an arrival: both are projected along their routes
    /// for the next 2 minutes (every 15 s); if they'd come within 3.5 nm and 1,000 ft, the departure is told to
    /// maintain 1,000 ft below the lowest the arrival will be (in whole thousands), as departure control would —
    /// whatever its SID, radar vectors included. NaN when nothing's in the way.
    /// </summary>
    /// <summary>The lower edge of real departures' heights off this runway over the next 2 nm (NaN: no real data).</summary>
    private static double RealLowEdge(Flight d)
    {
        if (d.DepRef is not { } dr || double.IsNaN(d.DepRefS0)) return double.NaN;
        var k = (int)Math.Round((d.S - d.DepRefS0) / Geo2.MPerNm);
        var best = double.NaN;
        for (var i = Math.Max(0, k); i <= k + 2 && i < dr.AltLo.Length; i++)
            if (!double.IsNaN(dr.AltLo[i])) best = double.IsNaN(best) ? dr.AltLo[i] : Math.Max(best, dr.AltLo[i]);
        return best;
    }

    private double ProbeArrivals(Flight d, double climbFpm)
    {
        if (d.Path is null) return double.NaN;
        double stop = double.NaN; string? who = null; double whoAlt = 0, whoNm = 0;
        void Stop(double level, string name, double alt, V2 pos)
        {
            if (level < Apt.ElevationFt + 2000) return;
            if (double.IsNaN(stop) || level < stop) { stop = level; who = name; whoAlt = alt; whoNm = (pos - d.Pos).Length / Geo2.MPerNm; }
        }
        foreach (var a in Flights)
        {
            // Arrivals on the approach or final are the runway's business (landing behind a departure is normal),
            // not a reason to stop a climb; arrivals still being vectored (downwind, base) are (CYUL: departures off 06R
            // climbed through 2,200 ft 1.9 nm from arrivals at 3,100 ft being vectored for 06L).
            if (a.Kind != "arrival" || a.OnGround || a.Done || a.Path is null || a.Phase is "flare" or "landing roll" or "final" or "approach" or "go-around") continue;
            if ((a.Pos - d.Pos).Length > 20 * Geo2.MPerNm || a.AltFt < d.AltFt - 1500) continue;
            for (var t = 0.0; t <= 120; t += 15)
            {
                var dp = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t)).p;
                var ap = a.Path.At(Math.Min(a.Path.Length, a.S + a.Gs * 0.5144 * t)).p;
                var dAlt = d.AltFt + climbFpm * t / 60;
                var aAlt = Math.Max(a.AltFt + Math.Min(0, a.Vs) * t / 60, (a.Rwy?.ElevationFt ?? 0));
                if ((dp - ap).Length < 3.5 * Geo2.MPerNm && Math.Abs(dAlt - aAlt) < 1000 && d.AltFt < aAlt)
                {
                    // The lowest the arrival gets while it's still near (it keeps descending after the first conflict:
                    // MCO, DAL328 descending through 9,100 ft 3 nm from SWA660 stopped at 8,177 ft).
                    var lowest = Math.Min(a.AltFt, aAlt);
                    for (var t2 = t; t2 <= 120; t2 += 15)
                    {
                        var dp2 = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t2)).p;
                        var ap2 = a.Path.At(Math.Min(a.Path.Length, a.S + a.Gs * 0.5144 * t2)).p;
                        if ((dp2 - ap2).Length < 5 * Geo2.MPerNm)
                            lowest = Math.Min(lowest, Math.Max(a.AltFt + Math.Min(0, a.Vs) * t2 / 60, a.Rwy?.ElevationFt ?? 0));
                    }
                    var level = Math.Floor((lowest - 1000) / 1000) * 1000;
                    // Never raised while the same arrival is still in the way (a level-off isn't lifted early).
                    if (d.StoppedFor == a.Callsign && !double.IsNaN(d.ClimbStop)) level = Math.Min(level, d.ClimbStop);
                    // Never stopped below 2,000 ft above the field (departure control's lowest level-off); below that
                    // it's the arrival that must be kept clear.
                    Stop(level, a.Callsign, a.AltFt, a.Pos);
                    break;
                }
            }
        }
        // The departure ahead (same airport, earlier take-off), along both routes: a follower climbing faster or
        // flying faster stays 1,000 ft below it, and no faster than it while closing in behind (FATHE4 from 36L and
        // 36R, 25 s apart, came within 1.7 nm and 900 ft).
        d.DepSpeedCap = double.NaN;
        foreach (var o in Flights)
        {
            if (o == d || o.Kind != "departure" || o.OnGround || o.Done || o.Path is null || o.LiftoffTime < 0 || o.LiftoffTime > d.LiftoffTime) continue;
            if ((o.Pos - d.Pos).Length > 15 * Geo2.MPerNm || d.AltFt > o.AltFt + 500) continue;
            var oClimb = Math.Max(0, o.Vs);
            double lowest = double.MaxValue; var conflict = false; double minLat = double.MaxValue;
            for (var t = 0.0; t <= 120; t += 10)
            {
                var dp = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t)).p;
                var op = o.Path.At(Math.Min(o.Path.Length, o.S + o.Gs * 0.5144 * t)).p;
                var lat = (dp - op).Length;
                minLat = Math.Min(minLat, lat);
                var oAlt = Math.Min(o.CruiseFt > 0 ? o.CruiseFt : 40000, o.AltFt + oClimb * t / 60);
                if (lat < 5 * Geo2.MPerNm) lowest = Math.Min(lowest, Math.Min(o.AltFt, oAlt));
                if (lat < 3.5 * Geo2.MPerNm && Math.Abs(d.AltFt + climbFpm * t / 60 - oAlt) < 1000) conflict = true;
            }
            if (conflict && lowest < double.MaxValue) Stop(Math.Floor((lowest - 1000) / 1000) * 1000, o.Callsign, o.AltFt, o.Pos);
            // Closing in behind on the same way out: no faster than the one ahead.
            if (minLat < 5 * Geo2.MPerNm && Math.Abs(Geo2.Diff(o.Heading, d.Heading)) < 60 && (o.Pos - d.Pos).Length < 6 * Geo2.MPerNm)
                d.DepSpeedCap = double.IsNaN(d.DepSpeedCap) ? o.Ias : Math.Min(d.DepSpeedCap, o.Ias);
        }
        // Another airport's traffic (MCO's arrivals for an MLB departure, MLB's for MCO's), and the user: projected straight ahead.
        foreach (var o in OthersAndUser())
        {
            if (o.AltFt < d.AltFt - 1500 || (o.Pos - d.Pos).Length > 20 * Geo2.MPerNm || o.Phase is "flare" or "landing roll") continue;
            // Traffic below and climbing (the user behind it, climbing faster): stopping this one's climb holds it in that
            // traffic's way — the conflict is the climber's to solve, and climbing on keeps this one clear of it (5 Dec, MDPC:
            // DAL1919 held at 4,878 ft "for ACA1196 (you) (4,081 ft, 4.4 nm)", the user climbing up behind it).
            // Level with it too (29 Dec flight test, KSJC: SWA4387 "climb stopped at 5,002 ft for DAL1196 (you) (4,957 ft)" —
            // held at the pilot's own height, 2.9 nm): stopping only holds it there; it climbs on out of the way.
            if (o.AltFt < d.AltFt + 200 && (o.Vs > 300 || o.Phase == "user")) continue;
            // Another airport's traffic is only known where it is now and projected straight on — its turns aren't — so
            // looked at further ahead (3 minutes) and wider (5 nm) than this airport's own (22 Nov, KLGA/KJFK: ten losses,
            // 2.1–3.0 nm and 850–950 ft, most with the climb stopped only once the other was 3 nm away).
            double lowest = double.MaxValue; var conflict = false;
            for (var t = 0.0; t <= 180; t += 10)
            {
                var dp = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t)).p;
                var op = Ahead(o, t);
                var oAlt = Math.Max(o.AltFt + (o.Phase == "user" ? o.Vs * Math.Min(t, o.Vs < 0 ? 180 : 60) / 60 : (o.Kind == "arrival" ? Math.Min(0, o.Vs) : Math.Max(0, o.Vs)) * t / 60), 0);
                var lat = (dp - op).Length;
                if (lat < 6 * Geo2.MPerNm) lowest = Math.Min(lowest, Math.Min(o.AltFt, oAlt));
                if (lat < 5 * Geo2.MPerNm && Math.Abs(d.AltFt + climbFpm * t / 60 - oAlt) < 1000 && d.AltFt < oAlt) conflict = true;
            }
            if (conflict && lowest < double.MaxValue)
            {
                var lvl = Math.Floor((lowest - 1000) / 1000) * 1000;
                // Another airport's traffic (not the user, not the whole sky) above it is kept above by its own airport —
                // its descent is stopped for this one — so this one isn't also stopped below where real departures off this
                // runway are (agreed 27 Dec, KSJC: SWA4387 stopped at 3,000–4,000 ft eight times for KSFO arrivals up to 15 nm
                // away while their descents were stopped for it; only one of the pair is limited).
                if (o.Phase != "user" && o.Airport != "en route" && o.Kind == "arrival" && o.AltFt > d.AltFt && RealLowEdge(d) is var lo && !double.IsNaN(lo) && lvl < lo - 200)
                {
                    if (d.RealFloorSaid != o.Callsign) { d.RealFloorSaid = o.Callsign; Log($"{d.Callsign}: climbs on past {o.Callsign} ({o.Airport}) — kept above by {o.Airport}; real departures here are at {lo:N0} ft or more by now"); }
                    continue;
                }
                Stop(lvl, $"{o.Callsign} ({o.Airport})", o.AltFt, o.Pos);
            }
        }
        if (who is not null && d.StoppedFor != who)
        {
            d.StoppedFor = who;
            _climbStops++;
            Log($"{d.Callsign}: climb stopped at {Math.Max(stop, d.AltFt):N0} ft for {who} ({whoAlt:N0} ft, {whoNm:0.0} nm)");
        }
        // A stop isn't lifted while the one it was for is still close above (agreed 27 Dec, KATL: DAL2716 was stopped at
        // 6,000 ft for FFT4435; FFT4435 was re-planned onto a new path, the projection no longer met, the stop lifted and
        // DAL2716 climbed to within 2.6 nm and 880 ft of it): kept until that one is 6 nm or more away or no longer above.
        if (who is null && d.StoppedFor is { } was && !double.IsNaN(d.ClimbStop))
        {
            var name = was.Split(' ')[0];
            var still = Flights.FirstOrDefault(a => a.Callsign == name && !a.Done && !a.OnGround) is { } af
                ? (af.Pos - d.Pos).Length < 6 * Geo2.MPerNm && af.AltFt > d.AltFt - 300
                : Others.FirstOrDefault(o => o.Callsign == name) is { } of && (of.Pos - d.Pos).Length < 6 * Geo2.MPerNm && of.AltFt > d.AltFt - 300;
            if (still) return d.ClimbStop;
        }
        if (who is null) d.StoppedFor = null;
        return stop;
    }

    /// <summary>Another airport's airborne traffic, in this airport's frame (set by the server every second): the main
    /// airport's for a neighbour, a neighbour's for the main airport. Projected on a straight line.</summary>
    public sealed record Foreign(string Callsign, string Airport, string Kind, V2 Pos, double AltFt, double Vs, double GsKt, double Track, string Phase, bool Main);
    public List<Foreign> Others { get; set; } = new();
    /// <summary>Departures that have just left this airport's care (callsign, where, how high): the whole sky carries them on.</summary>
    public readonly List<(string Callsign, double Lat, double Lon, double AltFt)> ClimbedOut = new();
    /// <summary>How far (nm) the whole sky's flight of this callsign would be from here, at its best fit (null: not in its
    /// schedules); set by the traffic engine.</summary>
    public Func<string, double, double, double?>? HandOffFit { get; set; }
    /// <summary>How far off (nm) a climbed-out departure may be from its whole-sky flight's way and still be carried on
    /// by the whole sky from where it is (15 until 13 Dec).</summary>
    public const double HandOffAdoptNm = 60;
    /// <summary>Neighbouring airports' landing runways in use (threshold in this frame, heading), for the approach choice.</summary>
    public List<(V2 thr, double hdg, string who)> NeighbourFinals { get; set; } = new();

    /// <summary>
    /// How much of an approach (its transitions and final, below 6,000 ft) runs through a neighbour's final in use —
    /// within 2 nm of its extended centreline from 1 to 15 nm out: metres of the approach in there. 0: clear of them.
    /// </summary>
    private double NeighbourConflict(Approach a, RunwayEnd rwy, out string who)
    {
        who = "";
        if (NeighbourFinals.Count == 0) return 0;
        var legs = a.Transitions.SelectMany(t => t.Legs).Concat(a.FinalLegs).ToList();
        var pts = Apt.LegsToPoints(a.FinalLegs, rwy.Threshold - rwy.Dir * (15 * Geo2.MPerNm), 4000, out _).Select(q => q.P).ToList();
        foreach (var t in a.Transitions)
            pts.AddRange(Apt.LegsToPoints(t.Legs, rwy.Threshold - rwy.Dir * (20 * Geo2.MPerNm), 6000, out _).Select(q => q.P));
        double total = 0; var worst = 0.0;
        foreach (var (thr, hdg, name) in NeighbourFinals)
        {
            var dir = V2.FromBearing(hdg);
            double m = 0;
            for (var i = 1; i < pts.Count; i++)
            {
                var seg = pts[i] - pts[i - 1]; var len = seg.Length;
                for (var d = 0.0; d < len; d += 200)
                {
                    var p = pts[i - 1] + seg * (d / Math.Max(1, len));
                    var along = -V2.Dot(p - thr, dir);                      // miles out on its final
                    var off = Math.Abs(V2.Dot(p - thr, dir.Perp));
                    if (along > 1 * Geo2.MPerNm && along < 15 * Geo2.MPerNm && off < 2 * Geo2.MPerNm) m += Math.Min(200, len - d);
                }
            }
            total += m;
            if (m > worst) { worst = m; who = name; }
        }
        return total;
    }
    private static V2 Ahead(Foreign o, double t) => o.Pos + V2.FromBearing(o.Track) * (o.GsKt * 0.5144 * t);

    /// <summary>
    /// The user, as traffic LAIA's aircraft keep clear of (user, 14 Nov: after a TA/RA at cruise, "when is that fix
    /// scheduled?" for the airports' own traffic): departures stop their climb 1,000 ft below the user, arrivals stop
    /// their descent 1,000 ft above, and an arrival level with the user starts down early — the same rules as for
    /// another airport's traffic. Not on the ground, and not while the user is on this airport's final (then it's the
    /// runway's business, as for LAIA's own arrivals).
    /// </summary>
    private Foreign? UserTraffic()
    {
        if (UserOnGround || UserPos is not { } u) return null;
        if (UserArr is { } ua && ua.Rwy is not null && (ua.ThrS - ua.S) / Geo2.MPerNm < 8) return null;
        var cs = UserCallsign.Length > 0 ? UserCallsign : "your aircraft";
        return new Foreign(cs, "you", UserVs < -300 ? "arrival" : "departure", u, UserAltFt, UserVs, UserGs, UserTrack, "user", true);
    }

    /// <summary>Other airports' traffic and the user.</summary>
    private IEnumerable<Foreign> OthersAndUser() => UserTraffic() is { } me ? Others.Append(me) : Others;

    /// <summary>
    /// An arrival level with the user, closing (cruise, or the early descent): it starts down to 1,000 ft below the
    /// user's level before they meet, as ATC would give one of them a lower level. NaN when not needed.
    /// </summary>
    private double ProbeUserLevel(Flight f)
    {
        if (UserTraffic() is not { } me || f.Path is null) return double.NaN;
        // Only up high (cruise, early descent): lower down the departures' climb stops and the descent probes keep
        // arrivals and the user apart (16 Nov: UAL12 on a 5 nm final was told to descend "early to 0 ft" below the user
        // climbing out at 1,211 ft).
        // En route only (user, 13 Dec, KORD–KSEA: QXE2016 sent "early to 10,000, then 8,000 below you — a level for its
        // direction" 36 and 32 nm from Seattle, then vectored into him): above 18,000 ft and more than 40 nm from the
        // airport. Closer in, its height is the real arrivals' band and the landing order keeps them apart.
        if (me.AltFt < 18000 || f.AltFt < 18000) return double.NaN;
        if (f.Pos.Length < 40 * Geo2.MPerNm) return double.NaN;
        if ((me.Pos - f.Pos).Length > 60 * Geo2.MPerNm) return double.NaN;
        // A level given is kept until it's reached (user, 10 Dec, BGR–ORD: UAL2426 sent down to 35,000 under the user
        // lost it 425 ft below him — "already below" — and sat at 35,575 ft for 8 minutes, 6–7 nm away).
        if (!double.IsNaN(f.UserCeiling) && f.AltFt > f.UserCeiling + 100) return f.UserCeiling;
        if (Math.Abs(f.AltFt - me.AltFt) >= 1000) return double.NaN;
        bool Meets(double k)
        {
            for (var t = 0.0; t <= 300; t += 15)
            {
                var fp = f.Path.At(Math.Min(f.Path.Length, f.S + f.Gs * k * 0.5144 * t)).p;
                if ((fp - Ahead(me, t)).Length < 6 * Geo2.MPerNm) return true;
            }
            return false;
        }
        if (!Meets(1)) return double.NaN;
        // Speed first (user, 10 Dec: "en route spacing can also be solved by speed control … speed the aircraft ahead as
        // long as it doesn't cause conflict with traffic ahead of it, or slow the one behind"): behind the user, slowed
        // 30 kt; ahead of them, sped up 20 kt when nobody is close ahead of it — if that keeps them 6 nm apart for 5
        // minutes. Only then a lower level.
        var behindUser = V2.Dot(f.Pos - me.Pos, V2.FromBearing(me.Track)) < 0;
        if (behindUser)
        {
            var slower = Math.Max(f.P.Family == "turboprop" ? 200 : 240, f.Ias - 30);
            if (slower < f.Ias - 5 && !Meets(slower / Math.Max(1, f.Ias)))
            {
                if (double.IsNaN(f.TrailKt) || Time > f.TrailUntil) Log($"{f.Callsign}: reduce speed to {slower:0} knots, in trail behind {me.Callsign} (you, {(me.Pos - f.Pos).Length / Geo2.MPerNm:0} nm)");
                f.TrailKt = slower; f.TrailUntil = Time + 60;
                return double.NaN;
            }
        }
        else
        {
            var faster = Math.Min(f.Ias + 20, f.AltFt > 28000 ? 320 : f.AltFt > 10500 ? 340 : 250);
            var clearAhead = !Flights.Any(o => o != f && !o.OnGround && !o.Done && o.Kind == "arrival" && Math.Abs(o.AltFt - f.AltFt) < 1500
                && (o.Pos - f.Pos).Length < 15 * Geo2.MPerNm && V2.Dot(o.Pos - f.Pos, V2.FromBearing(f.Heading)) > 0);
            if (!f.BehindUser && faster > f.Ias + 5 && clearAhead && !Meets(faster / Math.Max(1, f.Ias)))
            {
                if (double.IsNaN(f.BoostKt) || Time > f.BoostUntil) Log($"{f.Callsign}: increase speed to {faster:0} knots, staying ahead of {me.Callsign} (you, {(me.Pos - f.Pos).Length / Geo2.MPerNm:0} nm)");
                f.BoostKt = faster; f.BoostUntil = Time + 60;
                return double.NaN;
            }
        }
        var level = DirectionLevelBelow(me.AltFt, f.Heading);
        if (f.UserCeiling != level) Log($"{f.Callsign}: descending early to {level:N0} ft below {me.Callsign} (you, {me.AltFt:N0} ft, {(me.Pos - f.Pos).Length / Geo2.MPerNm:0} nm) — a level for its direction");
        return level;
    }

    private int _climbStops, _losCount, _releases, _heldAtTop, _descentStops, _losBetween;
    private double _heldSec;

    /// <summary>Whether a callsign is flying at another airport LAIA runs (set by the server).</summary>
    public Func<string, bool>? CallsignInUse { get; set; }

    /// <summary>
    /// A callsign already in use (user: never two aircraft called JBU1728 at once — AIG gives one flight number to
    /// several legs, and two airframes could fly it at the same time): the next leg waits until the first is done.
    /// </summary>
    /// <summary>
    /// Safety net against a flight being flown twice the same day (user, 13 Dec, KSEA–KIAD: JZA620 landed at KIAD and
    /// another JZA620 was taken over 256 nm out 16 minutes later; SCX3019 the same at KBWI): nothing with a callsign that
    /// landed here in the last 6 hours is taken over toward this airport, and nothing that left here in the last 6 hours
    /// is started from it again. Logged once per flight.
    /// </summary>
    private bool FlownHere(string cs, char kind)
    {
        if (cs.Length == 0 || Level == TrafficLevel.Peak) return false;   // the peak test replays its hours on purpose
        var map = kind == 'A' ? _landedHere : _leftHere;
        if (!map.TryGetValue(cs, out var at) || Time - at > 6 * 3600) return false;
        if (_flownHereLogged.Add(kind + cs)) Log($"{cs}: kept off — it already {(kind == 'A' ? "landed" : "left")} here {(Time - at) / 60:0} min ago");
        return true;
    }
    private readonly Dictionary<string, double> _landedHere = new(), _leftHere = new();
    private readonly HashSet<string> _flownHereLogged = new();

    /// <summary>The user's own flight — the SimBrief callsign between the same two airports (user, 14 Dec: "the user
    /// aircraft stays, the AI one is removed"); the same callsign on another city pair is another leg and stays.</summary>
    private bool IsUsersFlight(string cs, string? dep, string? arr) => UserCallsign.Length > 0 && cs.Equals(UserCallsign, StringComparison.OrdinalIgnoreCase)
        && UserOrigin is { Length: > 0 } uo && UserDestination is { Length: > 0 } ud
        && string.Equals(dep, uo, StringComparison.OrdinalIgnoreCase) && string.Equals(arr, ud, StringComparison.OrdinalIgnoreCase);
    private readonly HashSet<string> _usersFlightLogged = new();

    /// <summary>LAIA's copy of the user's own flight, if any is here: removed (logged once).</summary>
    private void DropUsersFlightCopy()
    {
        foreach (var f in Flights)
        {
            if (f.Done || f == UserArr || f.Test) continue;
            var (dep, arr) = f.Kind == "arrival" ? (f.Other, Apt.Icao) : f.Kind is "departure" or "parked" ? (Apt.Icao, f.Other) : ((string?)null, (string?)null);
            if (dep is null || !IsUsersFlight(f.Callsign, dep, arr)) continue;
            f.Done = true;
            if (_usersFlightLogged.Add(f.Callsign)) Log($"{f.Callsign}: removed — you're flying {f.Callsign} {dep}–{arr} yourself (the same flight)");
        }
    }

    private bool CallsignBusy(string cs) => cs.Length > 0 && (Flights.Any(f => !f.Done && f.Kind != "parked" && f.Callsign == cs) || (CallsignInUse?.Invoke(cs) ?? false));

    /// <summary>For a neighbouring field: the main airport's STARs, whose restrictions apply to a shared STAR's fixes.</summary>
    public List<Procedure>? SharedArrivals { get; set; }

    /// <summary>The other airports LAIA runs within 40 nm (set by the engine): their position in this airport's frame.</summary>
    public List<(string icao, double lat, double lon, V2 pos)> NearFields { get; set; } = new();

    private readonly Dictionary<string, double> _areaFloor = new();
    private AirportProfile? _areaFloorFor;
    /// <summary>
    /// How low this airport's real arrivals come within 6 nm of another airport (user, 24 Dec: CSN699 for JFK 22L crossed
    /// 0.8 nm over LaGuardia at 8,000 ft and then down to 3,900 ft through its 22 arrivals; of 146 real JFK 22L arrivals
    /// from the northwest, none came within 6 nm of LGA below 9,000 ft — they pass it at 14,500–17,000 ft). The 5th
    /// percentile of the lowest each real track was there (10 tracks or more needed); NaN when real arrivals don't go there
    /// enough to tell. This is the "real crossing heights between airports" agreed on 10 Dec.
    /// </summary>
    internal double AreaFloor(string icao, double lat, double lon)
    {
        if (Learned is not { Samples.Count: > 0 } prof) return double.NaN;
        lock (_areaFloor)
        {
            if (!ReferenceEquals(_areaFloorFor, prof)) { _areaFloor.Clear(); _areaFloorFor = prof; }
            if (_areaFloor.TryGetValue(icao, out var c)) return c;
            var mins = new List<double>();
            foreach (var smp in prof.Samples)
            {
                if (smp.Kind != "arrival") continue;
                var low = double.MaxValue;
                foreach (var q in smp.Points)
                    if (q.Length >= 3 && Geo2.DistanceNm(q[0], q[1], lat, lon) < 6) low = Math.Min(low, q[2]);
                if (low < double.MaxValue) mins.Add(low);
            }
            mins.Sort();
            var floor = mins.Count >= 10 ? Math.Floor(mins[mins.Count * 5 / 100] / 500) * 500 : double.NaN;
            // Its own field's arrivals pass low near a close neighbour by design: no floor under 3,000 ft above the field.
            if (!double.IsNaN(floor) && floor < Apt.ElevationFt + 3000) floor = double.NaN;
            _areaFloor[icao] = floor;
            if (!double.IsNaN(floor)) Log($"{Apt.Icao}: real arrivals stay above {floor:N0} ft within 6 nm of {icao} ({mins.Count} real tracks) — kept as a floor there");
            return floor;
        }
    }

    /// <summary>A way in that would have to be below another airport's floor near it (not enough miles left after it to get
    /// down at about 320 ft a mile): which airport, else null.</summary>
    internal string? AreaConflict(Flight f)
    {
        if (f.Path is not { } path || f.Rwy is not { } r || NearFields.Count == 0) return null;
        foreach (var nf in NearFields)
        {
            var fl = AreaFloor(nf.icao, nf.lat, nf.lon);
            if (double.IsNaN(fl)) continue;
            for (var sp = f.S; sp < f.ThrS; sp += 0.5 * Geo2.MPerNm)
            {
                if ((path.At(Math.Min(path.Length, sp)).p - nf.pos).Length >= 6 * Geo2.MPerNm) continue;
                var left = (f.ThrS - sp) / Geo2.MPerNm;
                if (left < (fl - r.ElevationFt) / 320) return $"{nf.icao} (real arrivals stay above {fl:N0} ft there; {left:0} nm left from there)";
            }
        }
        return null;
    }

    private readonly Dictionary<(string dep, string arr), List<double>> _crossPairs = new();
    /// <summary>
    /// Real departures off one runway lifting off while an arrival to a crossing runway was on final: how far out that arrival
    /// was, for each (user, 24 Dec, KLGA: of 171 real 13 departures with a 22 arrival coming, half lifted off with it within
    /// 2.0 nm, a quarter within 1.4). From the learned tracks (departures' take-off time, arrivals' seconds to landing).
    /// </summary>
    internal int CrossPairsSeen(RunwayEnd dep, RunwayEnd arr, double withinNm)
    {
        if (Learned is not { Samples.Count: > 0 } prof) return 0;
        List<double> list;
        lock (_crossPairs)
        {
            if (!_crossPairs.TryGetValue((dep.Ident, arr.Ident), out list!))
            {
                list = new();
                var (tla, tlo) = Apt.Map.ToLatLon(arr.Threshold);
                var arrs = prof.Samples.Where(x => x.Kind == "arrival" && x.Runway == arr.Ident && x.Points.Count > 1).ToList();
                foreach (var d in prof.Samples.Where(x => x.Kind == "departure" && x.Runway == dep.Ident))
                {
                    var td = d.T; var best = double.MaxValue;
                    foreach (var a in arrs)
                    {
                        if (td > a.T || td < a.T - a.Points[0][3]) continue;   // not on its way in then
                        var toGo = a.T - td;                                     // seconds to its landing
                        double dist;
                        var last = a.Points[^1];
                        if (toGo <= last[3]) dist = Geo2.DistanceNm(last[0], last[1], tla, tlo) * toGo / Math.Max(1, last[3]);
                        else
                        {
                            var i = a.Points.FindIndex(q => q[3] <= toGo);
                            var q = i < 0 ? a.Points[0] : a.Points[i];
                            dist = Geo2.DistanceNm(q[0], q[1], tla, tlo);
                        }
                        best = Math.Min(best, dist);
                    }
                    if (best < 15) list.Add(best);
                }
                _crossPairs[(dep.Ident, arr.Ident)] = list;
            }
        }
        return list.Count(x => x <= withinNm);
    }

    /// <summary>The "expect" restrictions from the FAA STAR charts, by STAR name: fix, at or above, at or below, speed.</summary>
    /// <summary>Whether a chart's "expect" applies to an arrival landing this runway (ident, true heading): when is ""
    /// (always), "rwy:18" (18, 18L, 18C, 18R) or "dir:S" (landing within 60° of south; N, E, W alike).</summary>
    public static bool ExpectApplies(string when, string rwyIdent, double rwyHeading)
    {
        if (string.IsNullOrEmpty(when)) return true;
        if (when.StartsWith("rwy:"))
        {
            var r = when[4..];
            return rwyIdent.Equals(r, StringComparison.OrdinalIgnoreCase) || (r.All(char.IsDigit) && rwyIdent.StartsWith(r) && (rwyIdent.Length == r.Length || !char.IsDigit(rwyIdent[r.Length])));
        }
        if (when.StartsWith("dir:"))
        {
            var h = when[4..] switch { "N" => 0.0, "E" => 90.0, "S" => 180.0, _ => 270.0 };
            return Math.Abs(Geo2.Diff(rwyHeading, h)) < 60;
        }
        return true;
    }

    /// <summary>The STAR charts' "expect" restrictions, by STAR: when is "" (always), "dir:S" (landing south) or "rwy:18".</summary>
    public Dictionary<string, List<(string fix, double min, double max, double kt, string when, string how)>>? StarExpects { get; set; }

    /// <summary>The SID top altitudes from the FAA departure charts, by SID name (set by the server; null: none known).</summary>
    public Dictionary<string, int>? SidTops { get; set; }
    private double? _corridor;

    /// <summary>
    /// A departure's top altitude: its SID chart's ("maintain 7,000"), else 1,000 ft below the lowest "at or above"
    /// on the airport's STARs within 35 nm (the arrivals' floor over the departure corridor: MCO's DORII "at or above
    /// 8,000" → 7,000). NaN when neither is known.
    /// </summary>
    private (double ft, string source) TopAltitude(string route)
    {
        var sid = route.Split('.')[0];
        if (SidTops is { } t && t.TryGetValue(sid, out var ft)) return (ft, $"{sid} top altitude, chart");
        _corridor ??= CorridorTop();
        return double.IsNaN(_corridor.Value) ? (double.NaN, "") : (_corridor.Value, "under the arrivals' lowest \"at or above\"");
    }

    private double CorridorTop()
    {
        var lowest = double.MaxValue;
        foreach (var star in Apt.Data.Arrivals)
            foreach (var l in star.Legs.Concat(star.RunwayTransitions.SelectMany(x => x.Legs)).Concat(star.EnrouteTransitions.SelectMany(x => x.Legs)))
            {
                var floor = l.AltDesc == 2 ? l.Alt1Ft : l.AltDesc == 4 ? Math.Min(l.Alt1Ft, l.Alt2Ft) : 0;
                if (floor < Apt.ElevationFt + 3000 || floor > 12000 || (l.Lat == 0 && l.Lon == 0)) continue;
                if (Apt.Map.ToXY(l.Lat, l.Lon).Length > 35 * Geo2.MPerNm) continue;
                lowest = Math.Min(lowest, floor);
            }
        return lowest == double.MaxValue ? double.NaN : Math.Floor((lowest - 1000) / 1000) * 1000;
    }

    /// <summary>
    /// Can a departure levelled at its top altitude be given its climb now? It must not come within 5 nm and 1,000 ft
    /// of an arrival, nor climb through one within 5 nm, in the next 4 minutes (both projected along their routes).
    /// </summary>
    private bool ClearToClimb(Flight d, double climbFpm)
    {
        if (d.Path is null) return true;
        // The pilot too (29 Dec flight test, KATL: DAL3193 off 27R ahead of the pilot was given its climb at 2,505 ft with the
        // pilot, departing behind it and climbing faster, 3 nm away and above — it climbed up into him, 2.9 nm / 829 ft):
        // flown straight on at their speed and vertical speed.
        if (UserPos is { } up && !UserOnGround && (up - d.Pos).Length < 30 * Geo2.MPerNm)
        {
            var uv = V2.FromBearing(UserTrack) * (Math.Max(UserGs, 120) * Kt);
            var below0 = d.AltFt < UserAltFt;
            for (var t = 0.0; t <= 240; t += 10)
            {
                var dp = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t)).p;
                var uAlt = UserAltFt + Math.Clamp(UserVs, -3000, 4000) * Math.Min(t, 120) / 60;
                var dAlt = d.AltFt + climbFpm * t / 60;
                if ((dp - (up + uv * t)).Length < 5 * Geo2.MPerNm && (Math.Abs(dAlt - uAlt) < 1000 || (below0 && dAlt > uAlt))) return false;
                below0 = dAlt < uAlt;
            }
        }
        // Another airport's traffic too (straight ahead), and the departure ahead of it on its way out.
        foreach (var o in Others)
        {
            if ((o.Pos - d.Pos).Length > 30 * Geo2.MPerNm || o.AltFt < d.AltFt - 500 || o.Phase is "flare" or "landing roll") continue;
            var below0 = d.AltFt < o.AltFt;
            for (var t = 0.0; t <= 240; t += 10)
            {
                var dp = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t)).p;
                var oAlt = o.AltFt + o.Vs * t / 60;
                var dAlt = d.AltFt + climbFpm * t / 60;
                if ((dp - Ahead(o, t)).Length < 5 * Geo2.MPerNm && (Math.Abs(dAlt - oAlt) < 1000 || (below0 && dAlt > oAlt))) return false;
                below0 = dAlt < oAlt;
            }
        }
        foreach (var o in Flights)
        {
            if (o == d || o.Kind != "departure" || o.OnGround || o.Done || o.Path is null || o.LiftoffTime > d.LiftoffTime || d.AltFt > o.AltFt + 500) continue;
            for (var t = 0.0; t <= 240; t += 10)
            {
                var dp = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t)).p;
                var op = o.Path.At(Math.Min(o.Path.Length, o.S + o.Gs * 0.5144 * t)).p;
                if ((dp - op).Length < 5 * Geo2.MPerNm && Math.Abs(d.AltFt + climbFpm * t / 60 - (o.AltFt + Math.Max(0, o.Vs) * t / 60)) < 1000) return false;
            }
        }
        foreach (var a in Flights)
        {
            if (a.Kind != "arrival" || a.OnGround || a.Done || a.Path is null || a.Phase is "flare" or "landing roll" or "final" or "approach" or "go-around") continue;
            if ((a.Pos - d.Pos).Length > 30 * Geo2.MPerNm || a.AltFt < d.AltFt - 500) continue;
            var below = d.AltFt < a.AltFt;
            for (var t = 0.0; t <= 240; t += 10)
            {
                var dp = d.Path.At(Math.Min(d.Path.Length, d.S + d.Gs * 0.5144 * t)).p;
                var ap = a.Path.At(Math.Min(a.Path.Length, a.S + a.Gs * 0.5144 * t)).p;
                var dAlt = d.AltFt + climbFpm * t / 60;
                var aAlt = Math.Max(a.AltFt + Math.Min(0, a.Vs) * t / 60, a.Rwy?.ElevationFt ?? 0);
                var near = (dp - ap).Length < 5 * Geo2.MPerNm;
                if (near && (Math.Abs(dAlt - aAlt) < 1000 || (below && dAlt > aAlt))) return false;
                below = dAlt < aAlt;
            }
        }
        return true;
    }

    /// <summary>Departures held at their top altitude and given the climb (for the status page).</summary>
    public string TopAltitudeSummary => _releases == 0 ? "" :
        $"{_releases} departures given the climb above their top altitude, {_heldAtTop} after waiting level for arrivals (average {(_heldAtTop == 0 ? 0 : _heldSec / _heldAtTop):0} s)";
    private readonly Dictionary<(string, string), double> _losSeen = new();

    /// <summary>
    /// A loss of separation with the user acts at once (user, 13 Dec, KORD–KSEA: QXE2016 2.8 nm / 494 ft from the user got
    /// a small dogleg "back on course in 7 nm", 1.6 nm / 361 ft two minutes later, and was broken off only 3 minutes after
    /// the first alarm). An arrival: within seconds held 1,000 ft below the user (published floors still win) or level
    /// where it is when above them, and — with room before its final — a turn off its way; if separation still isn't back
    /// a minute later, it's broken off and goes behind the user. Each step logged.
    /// </summary>
    private void ActOnUserLoss(Flight o, V2 up, string? ahead = null)
    {
        if (o.Kind != "arrival" || o.Path is null || o.Rwy is null || o.Phase is "go-around" || o == UserArr || JoiningBesideUser(o)) return;
        var da = (o.ThrS - o.S) / Geo2.MPerNm;
        if (da < 4 && o.Phase is "final" or "approach") return;   // landing: the runway rules own it
        var apart = (o.Pos - up).Length / Geo2.MPerNm;
        if (double.IsNaN(o.UserSepActAt) || Time - o.UserSepActAt > 240) o.UserSepSteps = 0;
        if (o.UserSepSteps == 0)
        {
            o.UserSepSteps = 1; o.UserSepActAt = Time; o.UserSepUntil = Time + 180;
            string what;
            if (o.AltFt <= UserAltFt) { o.UserSepCeil = Math.Max(Apt.ElevationFt + 1500, UserAltFt - 1000); o.UserSepFloor = double.NaN; what = $"descend to {o.UserSepCeil:N0} ft, 1,000 ft below you"; }
            // Above the pilot: kept 1,000 ft above them — "level where it is" left it 180 ft above (28 Dec flight test, KBOS:
            // FFT3058, JBU1492, AAL1595 and JBU8596 each "level at 3,017 ft above you" with the pilot at 2,840 ft).
            else
            {
                o.UserSepFloor = Math.Max(o.AltFt, Math.Ceiling((UserAltFt + 1000) / 100) * 100); o.UserSepCeil = double.NaN;
                what = o.UserSepFloor > o.AltFt + 50 ? $"climb to {o.UserSepFloor:N0} ft, 1,000 ft above you" : $"level at {o.AltFt:N0} ft, 1,000 ft or more above you";
            }
            var turned = da > 12 && Time - o.LastVector > 30 && Vector(o, 60, $"separation with {UserCallsign} (you)", rejoinNm: 15, maxOffDeg: 30, forUser: true);
            Log(ahead is null
                ? $"SEPARATION ACTION (you): {o.Callsign} {apart:0.0} nm and {Math.Abs(o.AltFt - UserAltFt):0} ft from you — {what}{(turned ? ", and turned off its way" : "")}"
                : $"CONFLICT AHEAD (you): {o.Callsign} {ahead} — {what}{(turned ? ", and turned off its way" : "")}, before it's a loss");
        }
        // The first step checked after 30 s (the shared picture, P5, 28 Dec: SWA1399 was told "1,000 ft below you" and four
        // minutes later was above him — its procedure kept it up): not working, the next step now.
        else if (o.UserSepSteps == 1 && Time - o.UserSepActAt >= 30)
        {
            o.UserSepSteps = 2;
            if (da > 20)
            {
                var turned2 = Time - o.LastVector > 30 && Vector(o, 90, $"separation with {UserCallsign} (you)", rejoinNm: 15, maxOffDeg: 40, forUser: true);
                Log($"SEPARATION ACTION (you): {o.Callsign} still {apart:0.0} nm from you a minute on — {da:0} nm to fly, {(turned2 ? "turned further off its way" : "held below/level")} (vectors far out, not a break-off)");
            }
            else if (da > 4 && o.BreakOffs < 2 && Time - o.LastOrbit > 120 && UserArr is { } me)
            {
                BreakOff(o, $"separation with {UserCallsign} (you) not back a minute after the first action ({apart:0.0} nm, {Math.Abs(o.AltFt - UserAltFt):0} ft)");
                o.BehindUser = true; o.BehindUserAt = Time; o.UserSideKnown = true; o.UserSwaps++;
                o.OrderKey = me.OrderKey + 1;
            }
            else Log($"SEPARATION ACTION (you): {o.Callsign} still {apart:0.0} nm from you a minute on — {(da <= 4 ? $"too close to its runway to break off ({da:0.0} nm to fly)" : o.BreakOffs >= 2 ? "broken off twice already" : "broken off under two minutes ago")}; held below/level");
        }
    }

    /// <summary>
    /// A LAIA aircraft within 3 nm and 1,000 ft of the pilot that isn't a loss under the FAA's runway rules (each the user
    /// agreed and the real data shows: the last mile to the pilot's own runway, parallel runways near the field, side by side
    /// on parallel finals, departures and arrivals on parallels, crossing runways, departing side by side). One definition —
    /// the live watch and the flight tests both use it (29 Dec: the flight tests had their own, shorter list and counted
    /// parallel-runway pairs at 140–700 ft above the field as losses).
    /// </summary>
    /// <summary>Each on the centreline of its own parallel runway, one of them over it already (SKW5430 touching down on 16R with the pilot on the 16L
    /// final, KDEN 30 Dec): not a loss.</summary>
    internal bool OwnParallels(Flight o, V2 u)
    {
        if (o.Kind != "arrival" || o.Rwy is not { } a || UserArr?.Rwy is not { } b || a.Runway == b.Runway || Math.Abs(Geo2.Diff(a.Heading, b.Heading)) > 10) return false;
        var close = 0.15 * Geo2.MPerNm;
        return Math.Abs(a.Offset(o.Pos)) < close && Math.Abs(b.Offset(u)) < close && a.Along(o.Pos) > -5 * Geo2.MPerNm && b.Along(u) > -10 * Geo2.MPerNm
            && Math.Abs(Geo2.Diff(o.Heading, a.Heading)) < 15 && Math.Abs(Geo2.Diff(UserTrack, b.Heading)) < 15 && ParallelFinalsAllowed(b, a);
    }

    /// <summary>Departing side by side with the pilot off parallel runways 2,500 ft or more apart, diverging (the KK1 rule
    /// in <see cref="LegalBesideUser"/>), judged for a departure about to take off.</summary>
    private bool LegalDepartingBeside(Flight d, V2 up) =>
        d.Rwy is { } dr && UserDepartedFrom(up) is { } ur && ur.Runway != dr.Runway && Math.Abs(Geo2.Diff(ur.Heading, dr.Heading)) < 10
        && Math.Abs(ur.Offset(dr.Threshold)) >= 762 && up.Length < 8 * Geo2.MPerNm
        // Diverging all through its first 8 nm, not just its first leg (29 Dec flight test, KATL: DAL3193's HAALO3 off 27R
        // turned north across the pilot climbing off 26L — its first points still looked parallel).
        && (d.DepPlan is not { Count: >= 2 } pl || pl.Where(q => (q.P - dr.FarEnd).Length < 8 * Geo2.MPerNm)
            .All(q => Math.Abs(ur.Offset(q.P)) >= Math.Abs(ur.Offset(dr.Threshold)) - 100 && Math.Sign(ur.Offset(q.P)) == Math.Sign(ur.Offset(dr.Threshold))));

    internal bool LegalBesideUser(Flight o, V2 up0)
    {
                if (o.Rwy is { } orw && orw.Runway == UserArr?.Rwy?.Runway && (o.ThrS - o.S) / Geo2.MPerNm < 1) return true;
                // Parallel-runway operations (user, 13 Dec, KSEA: taking off from 16L while UAL1062 landed 16R, 2.3 nm and
                // 110 ft apart — normal and legal, each over its own runway): the same rule as for LAIA's own aircraft —
                // within about 3 nm of the field and below 1,500 ft above it, an aircraft using a parallel runway (its
                // centreline 300 m or more to the side of the user) isn't counted.
                if (o.Rwy is { } prw && o.Pos.Length < 3.5 * Geo2.MPerNm && up0.Length < 3.5 * Geo2.MPerNm
                    && o.AltFt - Apt.ElevationFt < 1500 && UserAltFt - Apt.ElevationFt < 1500
                    && Math.Abs(Geo2.Diff(prw.Heading, UserTrack)) is < 25 or > 155 && Math.Abs(prw.Offset(up0)) > 300) return true;
                // Side by side on their own finals (user, 14 Dec, TIST–KATL: DAL3195 on 26R, DAL2026 and SWA4717 on 27L broken
                // off 9–5 nm out beside him on 28; of ~1,900 pairs of real ATL arrivals lined up side by side, a third came
                // within 3 nm, almost all under 1,000 ft apart, up to 21 nm out): not a loss when both are lined up on their
                // own finals to parallel runways 2,500 ft or more apart — or closer where real arrivals are seen side by
                // side there (an approved procedure, e.g. SFO's paired approaches; LAIA can't read waivers).
                if (o.Kind == "arrival" && o.Rwy is { } pr2 && LinedUp(o) && UserLinedUpOn() is { } ur2 && ur2.Runway != pr2.Runway
                    && Math.Abs(Geo2.Diff(ur2.Heading, pr2.Heading)) < 10 && ParallelFinalsAllowed(ur2, pr2)) return true;
                if (JoiningBesideUser(o)) return true;
                // A departure off a close parallel while the user lands (or the user departing while an arrival lands on the
                // parallel): where real traffic does exactly that, and the departure's way turns away from the other
                // runway, it isn't a loss.
                {
                    var userLand = UserArr?.Rwy ?? UserLinedUpOn();
                    var userDep = UserDepartedFrom(up0);
                    if (o.Kind == "departure" && o.Rwy is { } dr1 && userLand is { } ul && ul.Runway != dr1.Runway && Math.Abs(Geo2.Diff(ul.Heading, dr1.Heading)) < 10
                        && o.Pos.Length < 4 * Geo2.MPerNm && up0.Length < 4 * Geo2.MPerNm && DepArrTogether(dr1, ul) && TurnsAwayFrom(o, ul)) return true;
                    if (o.Kind == "arrival" && o.Rwy is { } ar1 && userDep is { } ud && ud.Runway != ar1.Runway && Math.Abs(Geo2.Diff(ud.Heading, ar1.Heading)) < 10
                        && o.Pos.Length < 4 * Geo2.MPerNm && up0.Length < 4 * Geo2.MPerNm && DepArrTogether(ud, ar1)
                        // (Flying the runway heading, within 4°, counts as not turning toward it: KLAX, off 24L beside a landing on 24R.)
                        && (Math.Abs(Geo2.Diff(UserTrack, ud.Heading)) <= 4 || Math.Abs(ar1.Offset(up0 + V2.FromBearing(UserTrack, 2 * Geo2.MPerNm))) >= Math.Abs(ar1.Offset(up0)) - 50)) return true;
                }
                // Crossing runways (user, 24 Dec, KLGA: RPA4433 lifted off 13 with the user at 646 ft, 2.3 nm out on 22 —
                // "SEPARATION (you)"; real LGA does exactly this, half of its 13 departures lifting off with the 22 arrival
                // within 2 nm): a departure off a runway crossing the user's landing runway (or the user departing across an
                // arrival's), near the field, where real traffic is seen doing it that close (10 times or more), isn't a loss.
                {
                    var userLand2 = UserArr?.Rwy ?? UserLinedUpOn();
                    var userDep2 = UserDepartedFrom(up0);
                    if (o.Kind == "departure" && o.Rwy is { } cd && userLand2 is { } cl && Crossing(cd, cl) is not null && o.Pos.Length < 4 * Geo2.MPerNm
                        && CrossPairsSeen(cd, cl, (up0 - cl.Threshold).Length / Geo2.MPerNm + 0.5) >= 10) return true;
                    if (o.Kind == "arrival" && o.Rwy is { } ca && userDep2 is { } cu && Crossing(cu, ca) is not null && up0.Length < 4 * Geo2.MPerNm
                        && CrossPairsSeen(cu, ca, (o.Pos - ca.Threshold).Length / Geo2.MPerNm + 0.5) >= 10) return true;
                }
                // Departing beside an arrival to a runway that points away and doesn't cross (7110.65 5-8-5; 30 Dec, KMSP: the pilot
                // off 17 with EDV5285 a mile out on 12L, 2.1 nm — how KMSP lands 12L/12R and departs 17 all day): the runways don't
                // touch and point 15° or more apart, the departure heads 30° or more away from the missed approach, the ways out of
                // the two don't meet, and the arrival is lined up on its final near the field.
                {
                    var landing = o.Kind == "arrival" && LinedUp(o) ? o.Rwy : o.Kind == "departure" ? UserArr?.Rwy ?? UserLinedUpOn() : null;
                    var leaving = o.Kind == "arrival" ? UserDepartedFrom(up0) : o.Kind == "departure" ? o.Rwy : null;
                    var course = o.Kind == "arrival" ? UserTrack : o.Heading;
                    if (landing is { } lr && leaving is { } vr && lr.Runway != vr.Runway && Crossing(lr, vr) is null
                        && Math.Abs(Geo2.Diff(lr.Heading, vr.Heading)) is >= 15 and < 120 && Math.Abs(Geo2.Diff(course, lr.Heading)) >= 30
                        && up0.Length < 4 * Geo2.MPerNm && o.Pos.Length < 4 * Geo2.MPerNm
                        && !SegmentsCross(vr.Threshold, vr.Threshold + vr.Dir * (8 * Geo2.MPerNm), lr.Threshold - lr.Dir * (0.5 * Geo2.MPerNm), lr.Threshold + lr.Dir * (8 * Geo2.MPerNm))) return true;
                }
                // Departing side by side (KK1, user, 14 Dec, KATL: DAL1348 off 27R and the user off 26L 2.8 nm apart; of real
                // 26L/27R departures, 324 pairs came within 3 nm and 1,000 ft, half within 1.2 nm of the field): each off its
                // own runway, parallel and 2,500 ft or more apart, within about 5 nm of the field and not converging — as
                // LAIA's own departures already are (6 nm). Beyond that, or closing in on each other, the normal minimum.
                // Out to 8 nm (29 Dec flight test, KATL: the pilot off 26L turning right to 288°, DAL3193 off 27R heading west
                // before its turn south — 2.9 nm apart and opening at 4.8 nm from the field, a normal ATL dual departure that the
                // 5 nm limit called a loss).
                if (o.Kind == "departure" && o.Rwy is { } odr && up0.Length < 8 * Geo2.MPerNm && o.Pos.Length < 8 * Geo2.MPerNm
                    && UserDepartedFrom(up0) is { } udr && udr.Runway != odr.Runway && Math.Abs(Geo2.Diff(udr.Heading, odr.Heading)) < 10
                    && Math.Abs(udr.Offset(odr.Threshold)) >= 762)
                {
                    var now = (o.Pos - up0).Length;
                    var later = (o.Pos + V2.FromBearing(o.Heading, Math.Max(100, o.Gs) * Kt * 30) - (up0 + V2.FromBearing(UserTrack, Math.Max(100, UserGs) * Kt * 30))).Length;
                    if (later >= now - 0.15 * Geo2.MPerNm) return true;
                }
        return false;
    }

    /// <summary>
    /// Watches separation in the air between departures and everything else (3 nm / 1,000 ft, the terminal radar
    /// minimum), logging each loss once — to show whether the rules above work. Arrivals following each other to the
    /// same or parallel runways are the arrival manager's (and parallel approaches are legal), so not counted here.
    /// </summary>
    private void WatchSeparation()
    {
        var air = Flights.Where(x => !x.OnGround && !x.Done && x.Kind is "arrival" or "departure" && x.AltFt - Apt.ElevationFt > 800).ToList();
        // The user is watched too (user, 10 Dec: RPA3662 0.7 nm and 70 ft from the user never logged): any of LAIA's
        // aircraft within 3 nm and 1,000 ft of the user, outside the runway's last mile.
        if (UserPos is { } up0 && !UserOnGround && UserAltFt - Apt.ElevationFt > 300)
            foreach (var o in Flights)
            {
                if (o.Done || o.OnGround || o.Phase is "flare" or "landing roll" || o.Test) continue;
                // 5 nm en route (above 18,000 ft or more than 40 nm from the field), 3 nm in the terminal area.
                var latNm = UserAltFt > 18000 || o.AltFt > 18000 || up0.Length > 40 * Geo2.MPerNm ? 5 : 3;
                if ((o.Pos - up0).Length >= latNm * Geo2.MPerNm || Math.Abs(o.AltFt - UserAltFt) >= 1000) continue;
                if (LegalBesideUser(o, up0)) continue;
                ActOnUserLoss(o, up0);
                var key = (o.Callsign, "you");
                if (_losSeen.TryGetValue(key, out var at0) && Time - at0 < 120) continue;
                _losSeen[key] = Time; _losCount++;
                Log($"SEPARATION (you): {o.Callsign} ({o.AltFt:N0} ft, {o.Phase}) and {UserCallsign} (you, {UserAltFt:N0} ft) {(o.Pos - up0).Length / Geo2.MPerNm:0.0} nm apart");
            }
        foreach (var d in air.Where(x => x.Kind == "departure"))
            foreach (var o in air)
            {
                if (o == d || (o.Kind == "departure" && string.CompareOrdinal(o.Id, d.Id) < 0)) continue;
                if ((o.Pos - d.Pos).Length >= 3 * Geo2.MPerNm || Math.Abs(o.AltFt - d.AltFt) >= 900) continue;
                // A departure off one parallel while an arrival is on final to another, near the field, is legal.
                if (o.Kind == "arrival" && o.Phase is "final" or "approach" && d.Pos.Length < 6 * Geo2.MPerNm) continue;
                // …whatever its phase is called, once it's within 10 nm of a parallel runway's threshold (agreed 27 Dec, KATL:
                // DAL2341 off 26L and DAL360 on its way in to 26R, 1.9 nm and 460 ft — ATL's normal close pair).
                if (o.Kind == "arrival" && o.Rwy is { } oar && d.Rwy is { } ddr && oar.Runway != ddr.Runway && Math.Abs(Geo2.Diff(oar.Heading, ddr.Heading)) < 10
                    && o.ThrS - o.S < 10 * Geo2.MPerNm && d.Pos.Length < 6 * Geo2.MPerNm) continue;
                // Two departures off different parallel runways at once, near the field: legal (diverging SIDs).
                if (o.Kind == "departure" && o.Rwy is not null && d.Rwy is not null && o.Rwy.Runway != d.Rwy.Runway && d.Pos.Length < 6 * Geo2.MPerNm && o.Pos.Length < 6 * Geo2.MPerNm) continue;
                var key = (d.Callsign, o.Callsign);
                if (_losSeen.TryGetValue(key, out var at) && Time - at < 120) continue;
                _losSeen[key] = Time; _losCount++;
                Log($"SEPARATION: {d.Callsign} ({d.AltFt:N0} ft) and {o.Callsign} ({o.AltFt:N0} ft) {(o.Pos - d.Pos).Length / Geo2.MPerNm:0.0} nm apart");
            }
        // Between airports (logged by the one whose name comes first, so once): any of this airport's airborne traffic
        // against another's, outside the last few miles of either's final.
        foreach (var f in air)
            foreach (var o in Others)
            {
                if (string.CompareOrdinal(Apt.Icao, o.Airport) > 0 || o.AltFt < 800 || o.Phase is "final" or "flare" or "landing roll") continue;
                if (f.Phase is "final" or "flare") continue;
                if ((o.Pos - f.Pos).Length >= 3 * Geo2.MPerNm || Math.Abs(o.AltFt - f.AltFt) >= 900) continue;
                var key = (f.Callsign, o.Callsign);
                if (_losSeen.TryGetValue(key, out var at) && Time - at < 120) continue;
                _losSeen[key] = Time; _losBetween++;
                Log($"SEPARATION (between airports): {f.Callsign} {Apt.Icao} ({f.AltFt:N0} ft) and {o.Callsign} {o.Airport} ({o.AltFt:N0} ft) {(o.Pos - f.Pos).Length / Geo2.MPerNm:0.0} nm apart");
            }
    }

    /// <summary>For the control page.</summary>
    public string SeparationSummary => $"{_climbStops} departure climb{(_climbStops == 1 ? "" : "s")} stopped below traffic; {_descentStops} neighbouring-field descent{(_descentStops == 1 ? "" : "s")} stopped above the main airport's; {_losCount} loss{(_losCount == 1 ? "" : "es")} of separation involving departures; {_losBetween} between airports";

    private double _lastSepWatch = -99;

    private void Arrive(Flight f, double dt)
    {
        var rwy = f.Rwy!;
        var dth = (f.ThrS - f.S) / Geo2.MPerNm;
        var agl = f.AltFt - rwy.ElevationFt;
        f.Lights = Nav | Beacon | Logo | Strobes | (f.AltFt < 10000 ? Landing : 0);
        if (f.Phase == "go-around")
        {
            f.Ias += Math.Clamp(185 - f.Ias, -1 * dt, 2 * dt);
            f.Vs += Math.Clamp(2000 - f.Vs, -500 * dt, 500 * dt);
            if (Time - f.PhaseTime > 6) f.Gear = false;
            if (agl >= 3000) { f.AltFt = rwy.ElevationFt + 3000; f.Vs = 0; f.SetPhase("arriving", Time); }
            f.AltFt += f.Vs / 60 * dt;
        }
        else
        {
            if (dth < 12 && f.Phase == "arriving") f.SetPhase("approach", Time);
            // Predict the landing time all the time (every 5 s), and keep what was predicted 30, 10 and 5 minutes out.
            if (Time - f.EtaAt >= 5)
            {
                f.EtaAt = Time;
                f.EtaSec = EtaToThreshold(f, dth);
                f.EtaNominal = Time + (f.Slowed || (f.AirCore && f.AirCoreScale != 1) ? EtaToThreshold(f, dth, nominal: true) : f.EtaSec);
                PredictFixes(f, dth);
                var land = Time + f.EtaSec;
                if (!f.WentAround)
                {
                    if (double.IsNaN(f.Pred30) && f.EtaSec is <= 1800 and > 1500) f.Pred30 = land;
                    if (double.IsNaN(f.Pred10) && f.EtaSec is <= 600 and > 480) f.Pred10 = land;
                    if (double.IsNaN(f.Pred5) && f.EtaSec is <= 300 and > 240) f.Pred5 = land;
                }
            }
            if (dth < 5 && f.Phase == "approach") f.SetPhase("final", Time);
            var target = ArrivalSpeed(f, dth);
            // Speed restrictions on the procedure just ahead.
            // Spacing behind the arrival ahead on the same runway.
            Flight? leader = null;
            var leaderD = double.MinValue;
            // The one ahead in the landing order (the arrival manager's sequence), not merely the one nearer the
            // runway along its path: once a downwind is extended, the aircraft on it is further from the runway along
            // its path than the one behind it, and it must stay ahead (the trombone would otherwise swap them).
            var pool = UserArr is { } uaf0 ? Flights.Append(uaf0) : Flights;
            if (f.Seq > 1)
            {
                leader = pool.FirstOrDefault(o => o != f && o.Kind == "arrival" && o.Rwy?.Runway == rwy.Runway && o.Seq == f.Seq - 1 && !o.OnGround && !o.Done && o.Phase != "go-around");
                if (leader is not null && !double.IsNaN(leader.EtaSec) && !double.IsNaN(f.EtaSec) && leader.EtaSec > f.EtaSec + 240) leader = null;
                if (leader is not null) leaderD = (leader.ThrS - leader.S) / Geo2.MPerNm;
            }
            if (leader is null)
            foreach (var o in pool)
            {
                if (o == f || o.Kind != "arrival" || o.Rwy?.Runway != rwy.Runway || o.Phase == "go-around") continue;
                // Never one that's after it in the landing order (user, 19 Nov, UAL538 and DAL1390 each spacing on the
                // other: DAL1390, first of the two, took UAL538 as its leader because it was nearer along its path).
                if (f.Seq > 0 && o.Seq > f.Seq && !o.OnGround) continue;
                var od = o.OnGround ? -1 : (o.ThrS - o.S) / Geo2.MPerNm;
                if (od < dth && od > leaderD) { leaderD = od; leader = o; }
            }
            // Arrivals to a crossing runway or a close parallel (sequenced together; user, 27 Nov: "crossing runways needs
            // proper approach sequencing as well"): close in, the base turn and speed also keep the stagger with the one
            // this arrival lands after there — from both aircraft's live predicted times, as for the one ahead.
            var (depAdd, depWho) = dth > 4 && dth < 45 && Time - f.LastTrombone > 8 ? DependentAdd(f, dth) : (0.0, (string?)null);
            if (depAdd > 15 && dth > 5)
            {
                var jet = f.P.Family != "turboprop";
                var floor = dth > 20 ? (jet ? 210 : 200) : (jet ? 170 : 150);
                target = Math.Min(target, Math.Round(Math.Max(floor, f.P.Vapp) / 5) * 5);
            }
            if (depAdd > 10 && (leader is null || leader.OnGround || dth >= 45) && Time - f.LastVector > 30)
            {
                f.LastTrombone = Time;
                f.TromboneAdd = depAdd;
                f.TromboneLeft = Trombone(f, depAdd, $"landing after {depWho}, {depAdd:0} s to lose");
                if (double.IsNaN(f.TromboneLeft) && f.Fan is not null) f.TromboneLeft = FanPick(f, depAdd, $"landing after {depWho}, {depAdd:0} s to lose");
                else if (double.IsNaN(f.TromboneLeft) && f.ConeWays is not null) f.TromboneLeft = ConePick(f, depAdd, $"landing after {depWho}, {depAdd:0} s to lose");
                // Nothing to stretch (straight in): vectors while there's room, else an early break-off rather than a
                // go-around at half a mile.
                if (double.IsNaN(f.TromboneLeft) || f.TromboneLeft > 40)
                {
                    var onFin = Math.Abs(rwy.Offset(f.Pos)) < 0.6 * Geo2.MPerNm && rwy.Along(f.Pos) < 0;
                    if (dth > 13 && depAdd > 30 && Time - f.LastVector > 240 && Vector(f, depAdd + 15, $"landing after {depWho}, {depAdd:0} s short")) return;
                    // A break-off is the last resort (user, 9 Dec, KSFO: UAL195 broken off 20 s short of ASA33's stagger,
                    // which started a chain of three): under 45 s, speed (the one behind slowed, the other kept fast) does it.
                    if (dth is > 5 and <= 12 && depAdd > 45 && onFin && Time - f.LastOrbit > 240) { BreakOff(f, $"landing after {depWho}, {depAdd:0} s short"); return; }
                    // Behind the user on a crossing runway nobody can be kept fast — the user flies as they fly: still short
                    // 5–8 nm out after speed, broken off there rather than a go-around at the threshold (13 Dec, offline
                    // KPIT case: SWA1366 17 s short after its vectors went around over the threshold).
                    if (dth is > 5 and <= 8 && depAdd > 15 && depWho is { } dw && dw.Contains("(you)") && Time - f.LastOrbit > 240) { BreakOff(f, $"landing after {depWho}, {depAdd:0} s short — the user can't be sped up"); return; }
                }
            }
            f.LeaderCs = leader?.Callsign;
            if (leader is not null && !leader.OnGround && dth < 45)
            {
                // Measured and predicted all the time: the gap now, and the predicted gap when each crosses the
                // threshold (compression: the leader slows to its approach speed first), against the gap needed there.
                // The gap in miles: along the final when both are on it; otherwise how far apart they really are (on
                // different routes the difference in miles to go says nothing about radar separation).
                bool OnFinal(Flight x, double d) => d < 15 && x.Rwy is { } xr && Math.Abs(xr.Offset(x.Pos)) < 0.6 * Geo2.MPerNm && xr.Along(x.Pos) < 0;
                var gap = OnFinal(f, dth) && OnFinal(leader, leaderD) ? dth - leaderD
                    : Math.Abs(f.AltFt - leader.AltFt) >= 1000 ? double.PositiveInfinity : (f.Pos - leader.Pos).Length / Geo2.MPerNm;
                var gapText = double.IsInfinity(gap) ? $"1,000 ft or more from {leader.Callsign}" : $"{gap:0.0} nm behind {leader.Callsign}";
                var gapSec = EtaToThreshold(f, dth) - (leader == UserArr ? leader.EtaSec : EtaToThreshold(leader, leaderD));
                var needSec = ThresholdGapNeeded(leader, f);
                var needNm = OnFinal(f, dth) && OnFinal(leader, leaderD) ? Cwt.MilesBehind(leader.Wake, f.Wake) : 3;
                // Speed first (7110.65 5-7-1), never below what a controller may assign (5-7-3: jets 210 kt below
                // 10,000 ft, 170 kt within 20 miles; turboprops 200 / 150), never inside 5 miles (5-7-2), in 5-kt steps.
                if ((gapSec < needSec || gap < needNm + 0.5) && dth > 5)
                {
                    var jet = f.P.Family != "turboprop";
                    var floor = dth > 20 ? (jet ? 210 : 200) : (jet ? 170 : 150);
                    var want = Math.Max(Math.Max(floor, f.P.Vapp), Math.Min(target, leader.Ias - 10));
                    target = Math.Min(target, Math.Round(want / 5) * 5);
                }
                // Speed can't make it: hold (far out), a 360 (12–15 nm) or an early break-off (5–12 nm), as a controller would.
                // Only for real spacing (wake, radar, runway occupancy): gaps for departures are made with speed, never
                // by breaking someone off.
                var short_ = ThresholdGapNeeded(leader, f, forDepartures: false) - gapSec;
                // The stagger with an arrival to a crossing runway or close parallel counts as spacing too.
                if (depAdd > 0) short_ = Math.Max(short_, depAdd);
                // What speed control can still absorb before 20 nm (250 → 210 kt) and inside it (down to the 170 kt
                // floor): a hold only when the shortfall is more than that.
                if (!(gap > 0 && tooCloseNow(gap, needNm))) short_ -= Math.Max(0, dth - 20) * (3600 / 210.0 - 3600 / 250.0) + (dth > 12 ? 10 : 0);
                var tooClose = gap > 0 && tooCloseNow(gap, needNm);
                // Heading for too close within 2 minutes, both flown as planned (agreed 26 Dec, KBOS: AAL469 closed on
                // JBU1922 from 5.5 to 1.0 nm in under two minutes and was only broken off at 1.1 nm): not both lined up on
                // the final in order. Near the user 10 nm on a STAR, 7 on downwind or vectors, 5 on the final — speed and
                // the downwind take that; under 3 nm and 1,000 ft (radar separation about to go) vectors or a break-off
                // come now, not at 1 nm.
                var (predNm, predLoss) = leader != UserArr && leader.Path is not null && f.Path is not null ? PredictedGap(f, leader, dth) : (double.PositiveInfinity, false);
                var nearU = UserArr is not null || (UserPos is { } upz && !UserOnGround && (upz - f.Pos).Length < 60 * Geo2.MPerNm);
                var predNeed = !nearU ? 3 : OnFinal(f, dth) || OnFinal(leader, leaderD) ? 5 : dth <= (double.IsNaN(f.AppNm) || f.AppNm <= 0 ? 20 : f.AppNm) + 0.5 ? 7 : 10;
                var predClose = !tooClose && predLoss;
                if (predClose && f.PredLogAt < Time - 60)
                {
                    f.PredLogAt = Time;
                    Log($"{f.Callsign}: closing on {leader.Callsign} — {predNm:0.0} nm apart within 2 minutes, both as planned: radar separation would go (watched)");
                }
                // The "one ahead" predicted to land well after this one is a mix-up in the order for the sequence to sort
                // out, not a reason to stretch, vector or break off (22 Nov, KMSP: one pass put the user on final 279 s
                // behind SWA4367 as its leader; its downwind went from a 10.6 to a 22.2 nm base turn, then back, and it
                // looped). Radar spacing still counts.
                // (Two minutes or more: a little less is a faster follower catching up, which is real spacing work.)
                var inverted = gapSec < -120 && !tooClose;
                if (inverted) short_ = 0;
                f.GapNm = double.IsInfinity(gap) ? double.NaN : gap; f.GapSec = gapSec;
                // The trombone first: with a downwind and base ahead, the base turn moves so it lands the gap needed
                // (plus 10 s) behind the one ahead — further out, or earlier when the gap is bigger than it needs to be.
                // Looked at every 8 s, so the downwind keeps following how the traffic ahead (and the user) actually
                // flies. While it can absorb the shortfall, no vectors off, holds, 360s or break-offs.
                if (dth > 4 && Time - f.LastTrombone > 8 && Time - f.LastVector > 30)
                {
                    f.LastTrombone = Time;
                    var wantGap = ThresholdGapNeeded(leader, f, forDepartures: false) + 10;
                    var add = Math.Max(wantGap - gapSec, depAdd);
                    // Never catching up on a leader that isn't on its plan — broken off, rejoining, on vectors or just
                    // gone around: its predicted time is far too late (21 Nov, KATL: SWA727 took a shorter real track to
                    // close "405 s behind DAL3127" while DAL3127 was on its second break-off loop; DAL3127 landed first
                    // and SWA727 was broken off 215 s short behind the next one).
                    // And on the landing schedule (its slot from the arrival manager), not only the leader's live time:
                    // a shortcut never takes it more than a minute ahead of its slot, where the one ahead of its leader
                    // may be.
                    var staAdd = f.Frozen && f.FrozenSlot > 0 ? f.FrozenSlot - (Time + EtaToThreshold(f, dth)) : double.NaN;
                    if (add < 0 && (leader.Mgr is "vectored around" or "vectored" || leader.Rejoin || leader.WentAround || leader.DetourSec > 0)) add = 0;
                    else if (add < 0 && !double.IsNaN(staAdd)) add = Math.Max(add, Math.Min(0, staAdd - 60));
                    if (inverted) add = 0;
                    f.TromboneAdd = add;
                    f.TromboneLeft = Trombone(f, add > 10 || add < -25 ? add : 0, $"{gapSec:0} s behind {leader.Callsign} at the runway, {wantGap:0} wanted");
                    if (double.IsNaN(f.TromboneLeft) && f.Fan is not null)
                        f.TromboneLeft = FanPick(f, add > 10 || add < -25 ? add : 0, $"{gapSec:0} s behind {leader.Callsign} at the runway, {wantGap:0} wanted");
                    else if (double.IsNaN(f.TromboneLeft) && f.ConeWays is not null)
                        f.TromboneLeft = ConePick(f, add > 10 || add < -25 ? add : 0, $"{gapSec:0} s behind {leader.Callsign} at the runway, {wantGap:0} wanted");
                }
                if (dth <= 4) f.TromboneLeft = double.NaN;
                var trombone = !double.IsNaN(f.TromboneLeft) && f.TromboneLeft < 40 && !tooClose;
                // Vectors before a hold or a 360 (path stretching): a detour as long as the time to lose, when there's
                // route left to do it; a hold only for long delays (over 4 minutes) or when no detour fits.
                // No holds and no 360s (user, 18 Nov, KORD: "I am taking away the ability to put holds on aircraft"): the
                // arrival manager plans the delay far out with speed, a runway with less delay, delay vectors on the
                // way in and the trombone. Close in, vectors only with real route left (beyond 20 nm), and a break-off
                // only when radar spacing would actually be lost or the gap is far too short to make up.
                // Another landing runway it's already nearer to, with room there (user, 19 Nov, UAL415 broken off at
                // KORD: "could have easily been sequenced for 28C instead") — before vectoring off or breaking off.
                if (!trombone && (short_ > (dth > 20 ? 45 : 20) || tooClose) && dth > 6 && !OnFinal(f, dth)
                    && OtherRunway(f, Math.Max(short_, 0), $"{gapText}, {short_:0} s short at the runway")) return;
                if (!trombone && (short_ > (dth > 20 ? 45 : 20) || tooClose) && dth > 13 && short_ <= 300 && Time - f.LastVector > 240
                    && Vector(f, Math.Max(short_, 45) + 15, $"{gapText}, {short_:0} s short at the runway")) return;
                // Short only because the one ahead was just turned off on a detour while this one is on the final, well
                // behind it: it'll be put ahead in the next sequence pass, so no break-off for that (AAL2740, 19 Nov).
                var leaderDetour = leader is { } ld && ((Time - ld.LastVector < 120 && OnFinal(f, dth)) || ld.Rejoin) && !tooClose;
                // (Or the one ahead just went around or was broken off — waiting to be put back in behind those nearer in:
                // "429 s short" behind it says nothing, and the next pass makes this one the leader's leader.)
                // A break-off is the last resort (user, 9 Dec: "break off only as a last resort"): a shortfall up to 45 s is
                // taken by speed — the one ahead asked to keep its speed to a 5-mile final, this one at its slowest —
                // unless radar spacing is actually being lost.
                if (!tooClose && short_ is > 5 and <= 45 && dth > 5 && leader != UserArr && !leader.KeepSpeedTo5 && (leader.ThrS - leader.S) / Geo2.MPerNm > 5)
                {
                    leader.KeepSpeedTo5 = true;
                    Log($"{leader.Callsign}: maintain {Math.Max(170, leader.P.Vapp + 20):0} knots to a 5-mile final, for {f.Callsign} behind ({short_:0} s short)");
                }
                // Only for spacing really lost, never for a planned time alone (user, 31 Dec: "is it because of some arbitrary timing rule or was there an
                // aircraft on the runway?" — KDEN SWA1638, "163 s short" of UAL2085, 5 nm behind it): the runway itself is checked at the end.
                if (!trombone && !leaderDetour && (tooClose || (!UseAirCore && short_ > 45 && OnFinal(f, dth))) && dth > 5 && dth <= 12 && Time - f.LastOrbit > 240) { BreakOff(f, $"{gapText}, {short_:0} s short at the runway"); return; }
            }
            target = AirCoreSpeed(f, Atpa(f, target, dth), dth);
            if (f.Phase == "flare") target = f.P.Vapp - 5;
            // Energy: it slows only as fast as its configuration and descent allow (descend OR slow, not both).
            if (target < f.Ias) f.Ias -= Math.Min(f.Ias - target, DecelRate(f, target, agl) * dt);
            else f.Ias += Math.Max(0, Math.Min(Math.Min(target, CurveCapIas(f)) - f.Ias, 1.5 * dt));
            if (dth < 6.5 || agl < 2200) f.Gear = true;

            double vsTarget;
            double glideVs = -(f.Gs * 101.27 * Math.Tan(3 * Math.PI / 180));
            if (f.Phase == "flare" || (agl < 30 && dth < 0.4))
            {
                if (f.Phase != "flare") f.SetPhase("flare", Time);
                vsTarget = Math.Max(-650, -140 - agl * 14);
                f.Vs += Math.Clamp(vsTarget - f.Vs, -900 * dt, 900 * dt);
            }
            else
            {
                var plan = f.CruiseFt > 0 ? Math.Min(Profile(rwy, dth), f.CruiseFt) : Profile(rwy, dth);
                var want = Restricted(f, plan, out var floorAhead);
                var acSlope = double.NaN;
                if (dth > 4) want = AirCoreHeight(f, want, floorAhead, out acSlope);
                // A published floor ahead is held until its fix is passed, even if the way in is built again on the way
                // (9 Dec, KSJC BRIXX4: five arrivals level at 12,000 for LUYTA "at 12,000" lost the floor 7 nm before it
                // when their way in was rebuilt, sank 365 ft and crossed LUYTA at 11,635 — the same every time).
                if (!double.IsNaN(floorAhead) && f.AltLimits.Where(c => c.Min > 0 && Math.Abs(c.Min - floorAhead) < 1 && c.S >= f.S - 0.3 * Geo2.MPerNm).Select(c => c.S).DefaultIfEmpty(double.NaN).Min() is var fs && !double.IsNaN(fs) && f.Path is { } fpth)
                    f.HeldFloor = (floorAhead, fpth.At(Math.Clamp(fs, 0, fpth.Length)).p);
                else if (f.HeldFloor is { } hf)
                {
                    var toFix = hf.pos - f.Pos;
                    // Not once it's off its way in (vectors, a break-off, a go-around: ATC's altitudes then), nor when a
                    // ceiling at a nearer fix takes it below (that's published too).
                    var nearerCeiling = f.AltLimits.Any(c => c.Max > 0 && c.Max < hf.alt && c.S >= f.S && c.S - f.S <= toFix.Length + 0.5 * Geo2.MPerNm);
                    if (V2.Dot(toFix, V2.FromBearing(f.Heading)) <= 0 || toFix.Length > 40 * Geo2.MPerNm || OffPlan(f) || f.BreakOffs > 0 || nearerCeiling) f.HeldFloor = null;
                    else { want = Math.Max(want, hf.alt); floorAhead = hf.alt; }
                }
                if (Time - f.DescentProbeAt >= 2)
                {
                    f.DescentProbeAt = Time;
                    f.DescentFloor = ProbeDescent(f);
                    f.UserCeiling = ProbeUserLevel(f);
                }
                if (!double.IsNaN(f.UserCeiling)) want = Math.Min(want, f.UserCeiling);
                // Never below a published floor still ahead (user: "STAR altitude restrictions trump"; 20 Nov, KATL: DAL1285
                // sent down early to 11,000 ft under another KATL arrival en route, then crossed CHPPR "at 13,000" low).
                if (!double.IsNaN(f.SepCeiling)) want = Math.Min(want, double.IsNaN(floorAhead) ? f.SepCeiling : Math.Max(f.SepCeiling, floorAhead));
                // Kept until they're really apart, not only for its three minutes (30 Dec flight tests: nine "899 ft" — the hold ran out
                // with the pilot still beside it).
                if (Time < f.UserSepUntil && UserPos is { } nearU && !UserOnGround && (nearU - f.Pos).Length < 5 * Geo2.MPerNm && Math.Abs(UserAltFt - f.AltFt) < 2000)
                    f.UserSepUntil = Math.Max(f.UserSepUntil, Time + 30);
                // Side by side on their own finals, or any other way the rules let them be that close: no height held against the pilot (1 Jan, KMSP JIA5302:
                // 1,200 ft over him on the next final until 5 miles out, too high to land).
                if (Time < f.UserSepUntil && UserPos is not null && !UserOnGround && f.Kind == "arrival" && JoiningBesideUser(f))
                {
                    f.UserSepUntil = -1; f.UserSepCeil = f.UserSepFloor = double.NaN; f.UserSepSteps = 0;
                    Log($"{f.Callsign}: on the final to {f.Rwy?.Ident}, {UserCallsign} (you) on {UserArr?.Rwy?.Ident} — the height kept from you is no longer needed");
                }
                if (Time < f.UserSepUntil)
                {
                    // Kept 1,000 ft below the pilot as the pilot descends (28 Dec flight test, KLAX: DAL508 told "1,000 ft below
                    // you" at 10,931 ft, the pilot then came down through it to 6,023 ft with it at 6,561).
                    if (!double.IsNaN(f.UserSepCeil) && UserArr is not null) f.UserSepCeil = Math.Max(Apt.ElevationFt + 1500, Math.Min(f.UserSepCeil, UserAltFt - 1300));   // 300 ft for the lag as the pilot comes down (KLAX UAL1001: 894–899 ft; 30 Dec KEWR UAL1079 899 ft with 200)
                    if (!double.IsNaN(f.UserSepCeil)) want = Math.Min(want, double.IsNaN(floorAhead) ? f.UserSepCeil : Math.Max(f.UserSepCeil, floorAhead));
                    // …and 1,000 ft above the pilot as they climb (the same, the other way).
                    if (!double.IsNaN(f.UserSepFloor) && UserArr is not null) f.UserSepFloor = Math.Max(f.UserSepFloor, UserAltFt + 1200);   // not after a climbing pilot: held level and turned instead
                    if (!double.IsNaN(f.UserSepFloor)) want = Math.Max(want, f.UserSepFloor);
                }
                f.DbgWant = want; f.DbgFloor = floorAhead; f.DbgPlan = plan;
                // Follow the slope of the wanted altitude itself (the descent path bent by the restrictions), not
                // always the 3° path: level where a restriction holds it ("at 7,000" at BANYA), 300 ft/nm towards an
                // "at or below". Following the 3° slope while held at a level let it sink ~600 ft below "at" fixes.
                {
                    // The slope over the last half mile (not the next): looking ahead made it start down before an
                    // "at" fix and cross it low (offline FF27 "at 2,000" crossed at 1,780 ft).
                    var plan2 = f.CruiseFt > 0 ? Math.Min(Profile(rwy, dth + 0.5), f.CruiseFt) : Profile(rwy, dth + 0.5);
                    var want2 = Restricted(f, plan2, f.S - 0.5 * Geo2.MPerNm);
                    // Always: the plan's own level pieces (slowing 250→210, 210→180, 180→170) are level too.
                    glideVs = Math.Min(0, (want - want2) / 0.5 * Math.Max(60, f.Gs) / 60);
                    // Already below what it wants: follow the slope ahead, not the one behind (19 Nov, the cause of the
                    // Midway misses: "aiming for 6,004" at 5,584 ft and still descending 812 ft/min — the steep slope
                    // over the last half mile carried it down through a level-off at STKNY, HALIE, JILLZ, GERMN).
                    if (f.AltFt < want - 30)
                    {
                        var plan3 = f.CruiseFt > 0 ? Math.Min(Profile(rwy, Math.Max(0, dth - 0.5)), f.CruiseFt) : Profile(rwy, Math.Max(0, dth - 0.5));
                        var want3 = Restricted(f, plan3, f.S + 0.5 * Geo2.MPerNm);
                        glideVs = Math.Max(glideVs, Math.Min(0, (want3 - want) / 0.5 * Math.Max(60, f.Gs) / 60));
                    }
                }
                // An air-core arrival comes down at the real median's own rate where that's steeper.
                if (!double.IsNaN(acSlope) && f.AltFt > want - 300) glideVs = Math.Min(glideVs, Math.Max(-3000, acSlope));
                var err = f.AltFt - want;
                // Below the descent path (after a go-around, or vectored in low): level off until the path comes down
                // to meet the aircraft, as pilots do, rather than carry on descending.
                vsTarget = Math.Clamp(glideVs - Math.Clamp(err * 1.5, -6000, 1500), -3000, 0);
                // Told to slow (or still too fast) outside the final approach: shallow the descent so it can slow
                // ("descend OR slow down"); it catches up with the path afterwards.
                // Not when an "at or below" restriction ahead is what's bringing it down: that has to be met too.
                if (f.Ias - target > 5 && dth > 6.5 && !f.Gear && want >= plan - 50 && err < 2000) vsTarget = Math.Max(vsTarget, -400);   // well above the path: get down first
                // Levelling at a published floor ("at 6,000", "at or above 24,000"): ease the descent as it gets close,
                // as an autopilot captures an altitude — coming down at 2,500–3,000 ft/min it used to sink 400–650 ft
                // through it (Midway STKNY/HALIE at 5,550, JNSNN at 23,470, O'Hare KRENA at 10,340; 19 Nov).
                if (!double.IsNaN(floorAhead) && f.AltFt > floorAhead && f.AltFt - floorAhead < 1500)
                    vsTarget = Math.Max(vsTarget, -Math.Max(150, (f.AltFt - floorAhead) * 4));
                // And levelling at what it wants when that's level (an "at" fix with no floor left in view): the same
                // capture (21 Nov, Midway STKNY "at 6,000" at 5,827 ft and JILLZ "at 10,000" at 9,844 ft, both "aiming
                // for 6,002 / 10,001" — sinking 150–170 ft through the level, just outside the allowance).
                if (glideVs > -100 && f.AltFt > want && f.AltFt - want < 1500)
                    vsTarget = Math.Max(vsTarget, -Math.Max(150, (f.AltFt - want) * 4));
                // Kept above the main airport's traffic (a satellite's arrival crossing the big airport's flows): level
                // at the floor until clear.
                if (!double.IsNaN(f.DescentFloor) && f.AltFt > f.DescentFloor - 100) vsTarget = Math.Max(vsTarget, Math.Min(0, (f.DescentFloor - f.AltFt) * 2));
                // A descent stopped as a real controller would (Step 7, learned) — never below a floor or restriction
                // (those only raise the level), released early once established on the final.
                TechLevel(f, rwy, true, dth);
                if (!double.IsNaN(f.TechLevelUntil) && Time < f.TechLevelUntil && !TechOnFinal(f, rwy, dth) && f.AltFt > f.TechLevelFt - 100)
                    vsTarget = Math.Max(vsTarget, Math.Min(0, (f.TechLevelFt - f.AltFt) * 2));
                // Not below 10,000 ft until slowed to 250 kt (14 CFR 91.117(a)): level off at 10,000 if need be.
                if (f.Ias > 252 && f.AltFt > 9900 && f.AltFt < 12000) vsTarget = Math.Max(vsTarget, Math.Clamp((10000 - f.AltFt) * 1.5, -1500, 0));
                vsTarget = OnTheGlideslope(f, rwy, dth, vsTarget);
                // An air-core arrival far out under the lowest real arrival there (taken over at a cruise level real arrivals here
                // don't fly — 29 Dec flight test, KSJC: 24,000 ft where every real arrival was at 32,000 or more): it climbs into
                // the band, as the hard rule wants (inside vertically), beyond 40 nm only.
                if (f.AirCore && dth > 40 && want > f.AltFt + 300 && !(Time < f.UserSepUntil && !double.IsNaN(f.UserSepCeil)))
                    vsTarget = Math.Min(1500, (want - f.AltFt) * 2);
                // Told to climb to 1,000 ft above the pilot (separation, 28 Dec): it climbs — arrivals otherwise only descend.
                // Coming down as fast as it takes to stay under a descending pilot (an airliner's 2,800 ft/min at most).
                if (Time < f.UserSepUntil && !double.IsNaN(f.UserSepCeil) && f.AltFt > f.UserSepCeil + 50 && (double.IsNaN(floorAhead) || f.UserSepCeil > floorAhead) && dth > 3)
                    vsTarget = Math.Min(vsTarget, -Math.Min(3200, Math.Max(0, -UserVs) + (f.AltFt - f.UserSepCeil) * 5));   // his own rate and the shortfall on top (it trailed him by 400 ft at 2,000 ft/min: "891 ft")
                if (Time < f.UserSepUntil && !double.IsNaN(f.UserSepFloor) && f.UserSepFloor > f.AltFt + 50 && dth > 6)
                    vsTarget = Math.Min(1500, (f.UserSepFloor - f.AltFt) * 2);
                f.Vs += Math.Clamp(vsTarget - f.Vs, -500 * dt, 500 * dt);
            }
            f.AltFt += f.Vs / 60 * dt;

            // Stabilized approach (AIM 5-4): by 1,000 ft above the runway, gear down, at approach speed and on the glidepath.
            if (!f.StableChecked && agl < 1000 && dth < 8 && f.Phase is "final" or "approach")
            {
                f.StableChecked = true;
                var off = f.AltFt - Profile(rwy, dth);
                if (!f.Gear || f.Ias > f.P.Vapp + 20 || Math.Abs(off) > 400)
                {
                    GoAround(f, $"not stable at 1,000 ft ({(f.Gear ? "" : "gear up, ")}{f.Ias:0} kt, {off:+0;-0} ft from the glidepath, {dth:0.0} nm out at {f.AltFt:0} ft{(f.WentAround ? ", after a go-around" : "")})");
                    return;
                }
            }
            // Landing clearance: the runway must be clear when the aircraft is half a mile out.
            if (!f.LandingChecked && dth < 0.4)
            {
                f.LandingChecked = true;
                var toThreshold = dth * Geo2.MPerNm / Math.Max(30, f.Gs * Kt);
                // A departure that will be airborne before this aircraft reaches the threshold is fine.
                // Anticipating separation (7110.65 3-10-3): a departure that will be airborne, or a landing aircraft
                // that will have turned off, before this one crosses the threshold doesn't need a go-around.
                bool Clear(Flight o) => (o.Phase == "takeoff roll" && (o.P.Vr + 7 - o.Ias) / o.P.RollAccel < toThreshold)
                    || (o.Phase == "landing roll" && o.Rwy?.Runway == rwy.Runway && TimeToClear(o) < toThreshold);
                var blocker = Flights.FirstOrDefault(o => o != f && !o.Done && !Clear(o) && (o.Reserve == rwy.Runway || (o.OnRunway == rwy.Runway && !(o.Kind == "departure" && !o.OnGround))));
                // The one ahead about to turn off: a few seconds more, down to the last 700 ft, as a tower waits (KATL UAL202, 31 Dec).
                if (blocker is { Phase: "landing roll" } && blocker.Rwy?.Runway == rwy.Runway && dth > 0.12 && TimeToClear(blocker) < toThreshold + 8) f.LandingChecked = false;
                else if (blocker is not null) { GoAround(f, $"runway not clear: {blocker.Callsign} {blocker.Phase}"); return; }
                // A departure on a crossing runway that won't be through the intersection in time (7110.65 3-10-4).
                foreach (var end in Apt.Ends)
                {
                    if (end.Runway == rwy.Runway) continue;
                    var x = Crossing(rwy, end);
                    if (x is null) continue;
                    var tArr = toThreshold;   // 3-10-4: through the intersection before this aircraft crosses the threshold
                    var dep = Flights.FirstOrDefault(o => o.Phase == "takeoff roll" && o.Rwy == end && o.Rwy.Along(o.Pos) < x.Value.alongB + 30 &&
                        RollTime(o, x.Value.alongB) - (Time - o.PhaseTime) + 10 > tArr);
                    if (dep is not null) { GoAround(f, $"{dep.Callsign} departing the crossing runway {end.Ident}"); return; }
                    // An arrival to the crossing runway — LAIA's or the user's — that crosses its threshold first and won't
                    // have passed the intersection (or turned off before it) by the time this one crosses its threshold
                    // (3-10-4). The approach sequencing staggers the two streams; this is the safety net.
                    if (CrossingArrivalAhead(f, rwy, end, x.Value.alongB, toThreshold) is { } who) { GoAround(f, $"{who} landing the crossing runway {end.Ident}"); return; }
                }
            }
            if (f.Phase == "flare" && f.AltFt <= rwy.ElevationFt)
            {
                f.AltFt = rwy.ElevationFt;
                f.MaxKt = 30;
                MoveAir(f, dt);
                StartRollout(f);
                if (!f.Test && f != UserArr) _landedHere[f.Callsign] = Time;
                if (f.Kind == "arrival" && f != UserArr) _streamLandings.Add((Time, StreamKey(f), rwy.Runway));
                Log($"{f.Callsign}: landed runway {rwy.Ident}{(f.Spot is not null ? ", taxiing to " + f.Spot.Label : "")}{PredictionReport(f)}{ChecksReport(f)}{LandingGapReport(f)}{SlotReport(f)}{BandReport(f)}{RouteChangesReport(f)}{f.ExitNote}{(f.LearnedCount > 0 ? $"; {f.LearnedCount} learned decision{(f.LearnedCount == 1 ? "" : "s")}" : "")}");
                return;
            }
        }
        MoveAir(f, dt);
        var fpa = Math.Atan2(f.Vs, Math.Max(60, f.Gs) * 101.27) * 180 / Math.PI;
        var alpha = Math.Clamp(2.5 + (250 - f.Ias) / 30, 2.5, 6.5);
        // Real airliners: about 2-3° nose up on final, 4-5° in the flare.
        var pitchTarget = f.Phase == "flare" ? 4.5 : Math.Min(fpa + alpha, f.Gear ? 3.0 : 8.0);
        f.Pitch += Math.Clamp(pitchTarget - f.Pitch, -2 * dt, 2 * dt);
        if (f.S >= f.Path!.Length - 1) f.Done = true;
    }

    /// <summary>Moves along the air path at the ground speed that the airspeed and wind give, crabbing into the wind.</summary>
    /// <summary>
    /// Flown, not glued to the path (28 Nov: "Even one loop or unrealistic turn is a failure"): in the air an aircraft
    /// steers for a point on its path about 7 s ahead (as an airliner's navigation does, staying within a few hundred metres of it), banking at most 25°,
    /// rolling at 5° a second, its heading turning only as fast as that bank allows at its true airspeed, and moving with
    /// the wind. A path that turns tighter than that is flown wider — never an impossible turn. Close to the runway
    /// (the last 2 nm of an arrival, or once below 500 ft) and on the ground it follows the path exactly, as before.
    /// </summary>
    private void FlyAir(Flight f, double dt)
    {
        var path = f.Path!;
        var tas = Wind.Tas(f.Ias, f.AltFt);
        var air = WindAt(f.AltFt);
        var vAir = V2.FromBearing(f.Heading, tas);
        var vGround = vAir + air.Vector;
        var gsKt = Math.Max(60, vGround.Length);
        var track = vGround.Bearing;
        var l1 = Math.Max(0.4 * Geo2.MPerNm, gsKt * Kt * 7);
        var ahead = f.S + l1;
        V2 target;
        if (ahead <= path.Length) target = path.At(ahead).p;
        else { var (pe, de, _) = path.At(path.Length); target = pe + V2.FromBearing(de) * (ahead - path.Length); }
        var eta = Geo2.Diff(track, (target - f.Pos).Bearing) * Math.PI / 180;
        var vg = gsKt * Kt;
        var aCmd = 2 * vg * vg * Math.Sin(Math.Clamp(eta, -Math.PI / 2, Math.PI / 2)) / l1;
        if (Math.Abs(eta) > Math.PI / 2) aCmd = Math.Sign(eta) * G * Math.Tan(25 * Math.PI / 180);
        var bankCmd = Math.Clamp(Math.Atan(aCmd / G) * 180 / Math.PI, -25, 25);
        f.Bank += Math.Clamp(bankCmd - f.Bank, -5 * dt, 5 * dt);
        var rate = G * Math.Tan(f.Bank * Math.PI / 180) / Math.Max(30, tas * Kt) * 180 / Math.PI;   // °/s
        f.Heading = Geo2.Norm(f.Heading + rate * dt);
        var vg2 = V2.FromBearing(f.Heading, tas) + air.Vector;
        f.Pos += vg2 * (Kt * dt);
        f.Gs = vg2.Length;
        f.S = path.Nearest(f.Pos, f.S + f.Gs * Kt * dt, Math.Max(300, f.Gs * Kt * dt * 4));
        f.OffPath = (path.At(f.S).p - f.Pos).Length;
    }

    private void MoveAir(Flight f, double dt)
    {
        if (!f.OnGround && f.Phase != "takeoff roll" && f.Path is { } gp && f.S < gp.Length - 1
            && f.AglFt(Apt.ElevationFt) > 500 && !(f.Kind == "arrival" && f.Rwy is not null && f.ThrS - f.S < 2 * Geo2.MPerNm))
        {
            // On its path where the path can be flown (its turns need 28° of bank or less at its speed, and it's
            // already going the path's way): exactly on it, as the timing worked out from the path expects. Where
            // the path turns tighter, or it's off the path or going another way: flown, at most 25° of bank, until
            // it's back on the path.
            var vNow = Wind.Tas(f.Ias, f.AltFt) * Kt;
            var kMax = 0.0;
            for (var d = 0.0; d <= vNow * 4; d += Math.Max(20, vNow))
                kMax = Math.Max(kMax, Math.Abs(gp.At(Math.Min(gp.Length, f.S + d)).k));
            var reqBank = Math.Atan(vNow * vNow * kMax / G) * 180 / Math.PI;
            // A corner with no turn drawn in it (a reversal the path makes on the spot) shows no curvature at all: the
            // way the path points 4 s ahead against now says it (30 Nov, KORD: UAL913 "turned 178° in 5 s at 250 kt").
            var dAhead = Math.Abs(Geo2.Diff(gp.At(f.S).dir, gp.At(Math.Min(gp.Length, f.S + vNow * 4)).dir));
            var rateMax = G * Math.Tan(30 * Math.PI / 180) / Math.Max(30, vNow) * 180 / Math.PI;
            if (dAhead > rateMax * 4 * 1.2) reqBank = Math.Max(reqBank, 31);
            var (_, pdir, _) = gp.At(f.S);
            var (phdg, _) = WindAt(f.AltFt).Solve(pdir, Wind.Tas(f.Ias, f.AltFt));
            var hdgOff = Math.Abs(Geo2.Diff(f.Heading, phdg));
            if (!f.FlyingFree && (reqBank > 30 || hdgOff > 6)) f.FlyingFree = true;
            else if (f.FlyingFree && f.OffPath < 40 && hdgOff < 3 && reqBank <= 28) f.FlyingFree = false;
            if (f.FlyingFree) { FlyAir(f, dt); return; }
        }
        else f.FlyingFree = false;
        f.OffPath = 0;
        var tas = Wind.Tas(f.Ias, f.AltFt);
        var air = f.OnGround || f.Phase == "takeoff roll" ? Wind : WindAt(f.AltFt);
        var (_, dir0, _) = f.Path!.At(f.S);
        var (_, gs0) = air.Solve(dir0, tas);
        f.S += gs0 * Kt * dt;
        var (p, dir, k) = f.Path.At(f.S);
        var (hdg, gs) = air.Solve(dir, tas);
        f.Pos = p;
        f.Heading = f.OnGround || f.Phase == "takeoff roll" ? dir : hdg;
        f.Gs = gs;
        var v = tas * Kt;
        var bankTarget = Math.Clamp(Math.Atan(v * v * k / G) * 180 / Math.PI, -28, 28);
        if (f.AltFt - (f.Rwy?.ElevationFt ?? Apt.ElevationFt) < 50) bankTarget = 0;
        f.Bank += Math.Clamp(bankTarget - f.Bank, -5 * dt, 5 * dt);
    }

    // ------------------------------------------------------------------ tests (control page buttons)

    public (bool ok, string message) TestDeparture()
    {
        SelectRunways(ArrRwy is null);
        if (DepRwy is null) return (false, "No runway data.");
        if (Apt.HasGround)
        {
            var pick = Flights.Where(f => f.Kind == "parked" && f.Phase == "parked" && f.Spot is not null)
                .OrderBy(f => UserPos is { } u ? (f.Pos - u).Length : 0).FirstOrDefault();
            var f = StartDeparture(pick, 5);
            if (f is null) return (false, "No free gate for a test departure.");
            return (true, $"{f.Callsign} ({f.Type}) is about to push back from {f.Spot?.Label ?? "a gate"} for runway {DepRwy.Ident}.");
        }
        var id = Source.NewAircraft(Apt.Icao, 1, Rng);
        var (cs, other) = Source.NewFlight(Apt.Icao, id.Airline, true, Rng, id.Type);
        var rwy = DepRwy;
        var t = new Flight { Id = NewId(), Callsign = cs, Airline = id.Airline, Type = id.Type, Other = other, Kind = "departure", P = Perf.For(id.Type), Rwy = rwy, Test = true };
        t.Pos = rwy.Threshold + rwy.Dir * 60;
        t.Heading = rwy.Heading;
        t.AltFt = rwy.ElevationFt;
        t.Timer = 15;
        t.SetPhase("lined up", Time);
        t.Lights = Nav | Beacon | Logo | Strobes | Landing | Taxi;
        Flights.Add(t);
        return (true, $"{cs} ({id.Type}) is lined up on runway {rwy.Ident}, departing in about 15 seconds.");
    }

    public (bool ok, string message) TestArrival()
    {
        SelectRunways(ArrRwy is null);
        var f = SpawnArrival(Apt.HasGround ? 8 : 5, true);
        if (f is null) return (false, "No runway data.");
        return (true, $"{f.Callsign} ({f.Type}) is on a {(Apt.HasGround ? 8 : 5)}-mile final for runway {f.Rwy!.Ident}.");
    }
}
