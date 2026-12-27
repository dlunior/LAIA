using System.Buffers.Binary;
using Laia.Common;
using Laia.Common.SimConnect;

namespace Laia.Sim;

/// <summary>AIG aircraft models installed in the Community folder, by airline and type.</summary>
internal sealed class AigCatalog
{
    public sealed record Model(string Title, string Airline, string Type, bool Fsltl = false);
    public List<Model> Models { get; } = new();

    /// <summary>
    /// How a model's exterior lights are wired (its systems.cfg [LIGHTS]): for each of LAIA's eight light kinds (in the
    /// order of the light bits) the circuit indexes its lightdefs use, and every potentiometer (dimmer) they use. AIG's
    /// 737 MAX, for one: nav and tail strobes on circuit 1, wingtip strobes on 2, landing lights on 2 and 3, every light
    /// dimmed by potentiometer 1 (beacons 2 and 3) (user, 25 Nov: BeyondATC and vPilot show the same AIG models'
    /// nav lights and strobes much brighter than LAIA does).
    /// </summary>
    public sealed record LightRig(int[][] Circuits, int[] Pots);
    private readonly Dictionary<string, LightRig> _rigs = new(StringComparer.OrdinalIgnoreCase);
    public LightRig? RigFor(string title) => _rigs.TryGetValue(title, out var r) ? r : null;

    /// <summary>Reads a model folder's systems.cfg [LIGHTS] lightdefs (Type, #Index, #PotentiometerIndex).</summary>
    private static LightRig? ReadRig(string folder)
    {
        var path = Path.Combine(folder, "systems.cfg");
        if (!File.Exists(path)) return null;
        // lightdef Type → LAIA's light bit: 3 nav, 1 beacon, 2 strobe, 5 landing, 6 taxi, 9 logo, 8 wing, 10 cabin.
        var bitOf = new Dictionary<int, int> { [3] = 0, [1] = 1, [2] = 2, [5] = 3, [6] = 4, [9] = 5, [8] = 6, [10] = 7 };
        var circuits = Enumerable.Range(0, 8).Select(_ => new SortedSet<int>()).ToArray();
        var pots = new SortedSet<int>();
        var inLights = false;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Split(';')[0].Trim();
            if (line.StartsWith('[')) { inLights = line.Equals("[LIGHTS]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inLights || !line.StartsWith("lightdef", StringComparison.OrdinalIgnoreCase)) continue;
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            int? type = null, index = null, pot = null;
            foreach (var part in line[(eq + 1)..].Split('#'))
            {
                var kv = part.Split(':', 2);
                if (kv.Length != 2) continue;
                var k = kv[0].Trim(); var v = kv[1].Trim();
                if (k.Equals("Type", StringComparison.OrdinalIgnoreCase) && int.TryParse(v, out var t)) type = t;
                else if (k.Equals("Index", StringComparison.OrdinalIgnoreCase) && int.TryParse(v, out var ix)) index = ix;
                else if (k.Equals("PotentiometerIndex", StringComparison.OrdinalIgnoreCase) && int.TryParse(v, out var pi)) pot = pi;
            }
            if (type is not { } ty || !bitOf.TryGetValue(ty, out var bit)) continue;
            if (index is { } i0 && i0 > 0) circuits[bit].Add(i0);
            if (pot is { } p0 && p0 is > 0 and <= 30) pots.Add(p0);
        }
        return new LightRig(circuits.Select(c => c.ToArray()).ToArray(), pots.ToArray());
    }
    /// <summary>The Community folder the models were found in (the AIG flight plans live there too).</summary>
    public string? Community { get; private set; }
    public static string Fallback => "Airbus A320 Neo Asobo";
    /// <summary>What the last scan found (Release D: shown in LAIA Sim, "how do we make it simple?").</summary>
    public static int LastAig { get; private set; }
    public static int LastFsltl { get; private set; }
    public static string? LastFolder { get; private set; }
    public static bool Scanned { get; private set; }

    public static AigCatalog Scan(bool msfs2024)
    {
        var cat = new AigCatalog();
        var sims = MsfsDetector.Detect();
        var community = sims.Where(s => s.Name.Contains(msfs2024 ? "2024" : "2020")).Select(s => s.CommunityPath)
            .Concat(sims.Select(s => s.CommunityPath)).Where(p => p is not null && Directory.Exists(p)).Distinct().ToList();
        foreach (var c in community)
        {
            try
            {
                foreach (var pkg in Directory.GetDirectories(c!, "aig-*"))
                    foreach (var cfg in Directory.EnumerateFiles(pkg, "aircraft.cfg", SearchOption.AllDirectories))
                        cat.Parse(cfg);
            }
            catch (Exception ex) { Log.Write("AIG scan error: " + ex.Message); }
            if (cat.Models.Count > 0) { cat.Community = c; break; } // the first Community folder that has AIG models
        }
        Log.Write($"AIG catalog: {cat.Models.Count} liveries found ({cat._rigs.Count} with their lights' circuits and dimmers read)");
        // FSLTL's liveries too, after AIG's (user, 24 Nov: "AIG first"): for real flights AIG has no livery for.
        var aig = cat.Models.Count;
        foreach (var c in community)
        {
            try
            {
                foreach (var pkg in Directory.GetDirectories(c!, "fsltl-*"))
                {
                    var planes = Path.Combine(pkg, "SimObjects", "Airplanes");
                    if (!Directory.Exists(planes)) continue;
                    foreach (var dir in Directory.GetDirectories(planes, "FSLTL_*"))
                    {
                        var cfg = Path.Combine(dir, "aircraft.cfg");
                        if (!File.Exists(cfg)) continue;
                        var before = cat.Models.Count;
                        cat.Parse(cfg, fsltl: true);
                        // The folder names the airline (FSLTL_A320_AAY) where the cfg doesn't; ZZZZ is FSLTL's plain white.
                        var parts = Path.GetFileName(dir).Split('_');
                        var code = parts.Length >= 3 ? parts[2].ToUpperInvariant() : "";
                        for (var k = before; k < cat.Models.Count; k++)
                            if (cat.Models[k].Airline.Length == 0 && code.Length == 3) cat.Models[k] = cat.Models[k] with { Airline = code };
                        cat.Models.RemoveAll(m => m.Fsltl && (m.Airline.Length != 3 || m.Airline == "ZZZ" || m.Airline == "ZZZZ"));
                    }
                }
            }
            catch (Exception ex) { Log.Write("FSLTL scan error: " + ex.Message); }
            if (cat.Models.Count > aig) break;
        }
        if (cat.Models.Count > aig) Log.Write($"FSLTL catalog: {cat.Models.Count - aig} liveries found (used after AIG's)");
        LastAig = aig; LastFsltl = cat.Models.Count - aig;
        LastFolder = cat.Community ?? community.FirstOrDefault();
        Scanned = true;
        return cat;
    }

    private void Parse(string path, bool fsltl = false)
    {
        var before = Models.Count;
        ParseCfg(path, fsltl);
        if (Models.Count == before) return;
        LightRig? rig = null;
        try { rig = ReadRig(Path.GetDirectoryName(path)!); } catch { }
        if (rig is not null) for (var k = before; k < Models.Count; k++) _rigs[Models[k].Title] = rig;
    }

    private void ParseCfg(string path, bool fsltl)
    {
        string section = "", type = "";
        string? title = null, airline = null;
        void Flush()
        {
            if (title is not null) Models.Add(new Model(title, (airline ?? "").ToUpperInvariant(), type.ToUpperInvariant(), fsltl));
            title = null; airline = null;
        }
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Split(';')[0].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('['))
            {
                if (section.StartsWith("FLTSIM.", StringComparison.OrdinalIgnoreCase)) Flush();
                section = line.Trim('[', ']').Trim();
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            var key = line[..eq].Trim().ToLowerInvariant();
            var val = line[(eq + 1)..].Trim().Trim('"').Trim();
            if (section.Equals("GENERAL", StringComparison.OrdinalIgnoreCase))
            {
                // icao_type_designator ("A321") is the reliable one; atc_model ("$$:A321") is only a fallback.
                if (key == "icao_type_designator" && val.Length > 0) type = val;
                else if (key == "atc_model" && type.Length == 0) type = val.Replace("$$:", "");
            }
            else if (section.StartsWith("FLTSIM.", StringComparison.OrdinalIgnoreCase))
            {
                if (key == "title") title = val;
                else if (key == "icao_airline" && val.Length > 0) airline = val;
                else if (key == "atc_parking_codes" && airline is null) airline = val.Split(',')[0].Trim();
            }
        }
        if (section.StartsWith("FLTSIM.", StringComparison.OrdinalIgnoreCase)) Flush();
    }

    // The same families as LAIA Server's (RealTimetable.Family): the server says a livery is installed when one of the
    // family is (8 Dec: Endeavor CRJ-900s — the server found FSLTL's Endeavor CRJ-700 and sent "EDV", but these
    // families had no CRJs, so LAIA Sim never matched it and drew SAS's CRJ-900).
    internal static string Family(string t) => t switch
    {
        "B736" or "B737" or "B738" or "B739" or "B37M" or "B38M" or "B39M" or "B3XM" => "B737",
        "A318" or "A319" or "A320" or "A321" or "A19N" or "A20N" or "A21N" => "A320",
        "BCS1" or "BCS3" or "A220" or "A221" or "A223" => "A220",
        "B752" or "B753" => "B757",
        "B762" or "B763" or "B764" => "B767",
        "B772" or "B77L" or "B77W" or "B773" => "B777",
        "B788" or "B789" or "B78X" => "B787",
        "A332" or "A333" or "A338" or "A339" => "A330",
        "A359" or "A35K" => "A350",
        "E170" or "E75L" or "E75S" or "E175" => "E175",
        "E190" or "E195" or "E290" or "E295" => "E190",
        "CRJ7" or "CRJ9" or "CRJX" => "CRJ900",
        _ => t,
    };

    /// <summary>Aircraft of about the same size and look, for an airline's colours on a close type when it has none
    /// on the type itself: regional jets of 70–100 seats, 50-seaters, narrowbodies, widebodies.</summary>
    internal static string Size(string t) => Family(t) switch
    {
        "CRJ900" or "E175" or "E190" => "RJ",
        "CRJ1" or "CRJ2" or "E135" or "E145" or "E45X" => "RJ50",
        "B737" or "A320" or "A220" or "B757" or "MD82" or "MD83" or "MD88" or "MD90" or "B712" => "NB",
        "B767" or "B777" or "B787" or "A330" or "A350" or "A388" or "B744" or "B748" or "MD11" => "WB",
        var f => f,
    };

    // The airlines whose colours regional operators fly in, by the words their liveries' titles use.
    private static readonly Dictionary<string, string[]> BrandWords = new()
    {
        ["UAL"] = new[] { "United" }, ["DAL"] = new[] { "Delta" }, ["AAL"] = new[] { "American" }, ["ASA"] = new[] { "Alaska" },
        ["ACA"] = new[] { "Air Canada" }, ["WJA"] = new[] { "WestJet" }, ["JBU"] = new[] { "JetBlue" }, ["FFT"] = new[] { "Frontier" },
    };
    private static readonly Dictionary<string, string[]> OperatorWords = new()
    {
        ["SKW"] = new[] { "SkyWest" }, ["RPA"] = new[] { "Republic" }, ["ASH"] = new[] { "Mesa" }, ["ENY"] = new[] { "Envoy" },
        ["EDV"] = new[] { "Endeavor" }, ["JIA"] = new[] { "PSA" }, ["QXE"] = new[] { "Horizon" }, ["GJS"] = new[] { "GoJet" },
        ["AWI"] = new[] { "Air Wisconsin" }, ["PDT"] = new[] { "Piedmont" }, ["CPZ"] = new[] { "Compass" }, ["JZA"] = new[] { "Jazz" },
        ["UCA"] = new[] { "CommutAir" }, ["SKV"] = new[] { "Sky Regional" },
    };
    private static bool Says(string title, string[]? words) => words is not null && words.Any(w => title.Contains(w, StringComparison.OrdinalIgnoreCase));
    /// <summary>A livery in another airline's colours than the one whose flight this is (SkyWest's Alaska E175 for a
    /// United Express flight).</summary>
    private static bool OtherBrand(Model m, string brand) =>
        brand.Length > 0 && BrandWords.Any(kv => kv.Key != brand && Says(m.Title, kv.Value)) && !Says(m.Title, BrandWords.GetValueOrDefault(brand));

    /// <summary>
    /// Best model for an airline and type. The airline's colours come first (user, 8 Dec: "option A" — right colours
    /// on a slightly different model rather than the right model in a foreign airline's): the exact type, then the
    /// same family, then a type of the same size (AIG before FSLTL at each); then the brand's colours the same way;
    /// only then another airline's livery of the type. For an operator flying for another airline (the brand — SkyWest
    /// for United, Delta, American and Alaska; user, 9 Dec: every SkyWest flight in Alaska colours), the brand comes
    /// first: the brand's livery flown by this operator, then the brand's own; the operator's liveries in another
    /// airline's colours never.
    /// </summary>
    public string Pick(string airline, string type, int seed, string brand = "") => Pick(airline, type, seed, brand, out _);

    public string Pick(string airline, string type, int seed, string brand, out string why)
    {
        why = "";
        if (Models.Count == 0) return Fallback;
        var fam = Family(type == "A220" ? "BCS3" : type);
        var size = Size(type == "A220" ? "BCS3" : type);
        var tiers = new List<(Func<Model, bool> ok, string why)>();
        var forOther = brand.Length > 0 && !brand.Equals(airline, StringComparison.OrdinalIgnoreCase);
        if (forOther)
        {
            var opWords = OperatorWords.GetValueOrDefault(airline);
            bool Brand(Model m) => m.Airline == brand || (m.Airline == airline && Says(m.Title, BrandWords.GetValueOrDefault(brand)));
            tiers.Add((m => Brand(m) && Says(m.Title, opWords) && m.Type == type, $"{brand} colours, flown by {airline}"));
            tiers.Add((m => Brand(m) && Says(m.Title, opWords) && Family(m.Type) == fam, $"{brand} colours, flown by {airline}"));
            tiers.Add((m => !m.Fsltl && Brand(m) && m.Type == type, $"{brand} colours"));
            tiers.Add((m => !m.Fsltl && Brand(m) && Family(m.Type) == fam, $"{brand} colours"));
            tiers.Add((m => m.Fsltl && Brand(m) && m.Type == type, $"{brand} colours"));
            tiers.Add((m => m.Fsltl && Brand(m) && Family(m.Type) == fam, $"{brand} colours"));
            tiers.Add((m => m.Airline == airline && !OtherBrand(m, brand) && Family(m.Type) == fam, $"{airline}'s own colours"));
            tiers.Add((m => Brand(m) && Size(m.Type) == size, $"{brand} colours on a similar type"));
            tiers.Add((m => m.Airline == airline && !OtherBrand(m, brand) && Size(m.Type) == size, $"{airline}'s own colours on a similar type"));
        }
        else
        {
            var whos = new[] { airline, brand }.Where(x => x.Length > 0).Distinct().ToList();
            foreach (var who in whos)
            {
                tiers.Add((m => !m.Fsltl && m.Airline == who && m.Type == type, ""));
                tiers.Add((m => !m.Fsltl && m.Airline == who && Family(m.Type) == fam, ""));
                tiers.Add((m => m.Fsltl && m.Airline == who && m.Type == type, ""));
                tiers.Add((m => m.Fsltl && m.Airline == who && Family(m.Type) == fam, ""));
            }
            foreach (var who in whos)
            {
                tiers.Add((m => !m.Fsltl && m.Airline == who && Size(m.Type) == size, ""));
                tiers.Add((m => m.Fsltl && m.Airline == who && Size(m.Type) == size, ""));
            }
        }
        tiers.Add((m => !m.Fsltl && m.Type == type, ""));
        tiers.Add((m => !m.Fsltl && Family(m.Type) == fam, ""));
        tiers.Add((m => m.Fsltl && Family(m.Type) == fam, ""));
        tiers.Add((m => !m.Fsltl, ""));
        tiers.Add((_ => true, ""));
        foreach (var (t, w) in tiers)
        {
            var hits = Models.Where(t).ToList();
            if (hits.Count > 0) { why = w; return hits[Math.Abs(seed) % hits.Count].Title; }
        }
        return Fallback;
    }
}

/// <summary>
/// Draws the server's AI traffic in MSFS: creates a non-ATC AI aircraft for each, takes it away from
/// MSFS's own AI, and moves it on every simulator frame. Positions are replayed slightly in the past
/// and blended between the server's updates (like VATSIM clients do), so speed changes are smooth.
/// </summary>
internal sealed class TrafficRenderer : IAsyncDisposable
{
    private const uint DefPos = 10, DefGround = 11, DefGear = 12, DefWaypoints = 13, DefLights = 15;
    private const uint WpSpeedRequested = 0x04, WpComputeVerticalSpeed = 0x10, WpOnGround = 0x00100000;
    public string Motion { get; private set; } = "laia";
    private const uint EvFreezeLatLon = 100, EvFreezeAlt = 101, EvFreezeAtt = 102, EvFrame = 120;
    // Light switches, in the order of the TrafficAircraft.Lights bits.
    private static readonly string[] LightEvents =
        { "NAV_LIGHTS_SET", "BEACON_LIGHTS_SET", "STROBES_SET", "LANDING_LIGHTS_SET", "TAXI_LIGHTS_SET", "LOGO_LIGHTS_SET", "WING_LIGHTS_SET", "CABIN_LIGHTS_SET" };
    private const uint EvLightBase = 110, EvGearUp = 130, EvGearDown = 131;
    // Each light circuit on its own (the *_ON/*_OFF events take the circuit index), and the dimmers (potentiometers).
    private static readonly string?[] LightOn = { "NAV_LIGHTS_ON", "BEACON_LIGHTS_ON", "STROBES_ON", "LANDING_LIGHTS_ON", "TAXI_LIGHTS_ON", null, "WING_LIGHTS_ON", "CABIN_LIGHTS_ON" };
    private static readonly string?[] LightOff = { "NAV_LIGHTS_OFF", "BEACON_LIGHTS_OFF", "STROBES_OFF", "LANDING_LIGHTS_OFF", "TAXI_LIGHTS_OFF", null, "WING_LIGHTS_OFF", "CABIN_LIGHTS_OFF" };
    private const uint EvPotBase = 140, EvLightOnBase = 175, EvLightOffBase = 185;
    // Seconds behind the server (server updates arrive 4x a second). 1.0 s, not 0.6 (user, 10 Dec, KEWR: "very choppy
    // aircraft movement" — 160–460 frames every 10 s ran past the newest sample and were guessed ahead, then snapped back
    // when the late update came): drawn a little further behind, a late update is still in hand when it's needed.
    private const double RenderDelay = 1.0;
    private const double GroundExtra = 1.2;
    private readonly SimConnectClient _sc;
    private readonly AigCatalog _catalog;
    private readonly object _gate = new();
    private readonly Dictionary<string, Obj> _objs = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _frame = new(0, 1);
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly Queue<double> _offsets = new();
    private double _offset = double.NaN; // local clock minus server clock, seconds
    private double _lagFloor, _lastArrival = double.NaN;
    private readonly Queue<(double at, double gap)> _gaps = new();
    private double _lag, _newestServer = double.NaN;   // extra drawing delay while an update is late; the newest update's server time
    private uint _nextReq = 5000;
    /// <summary>Every-frame ground requests open in MSFS (one per drawn aircraft LAIA moves; logged with the motion line).</summary>
    private int _openGround;
    private readonly Stats _stats = new();

    /// <summary>Motion report written to the log every 10 s while traffic is shown.</summary>
    private sealed class Stats
    {
        public int Frames, Updates, LateSamples, Bunched;
        public double MaxFrameGap, OffsetAdjust, MaxSampleGap, Busy, MaxBusy;
        public double Since;
        // Smoothness as drawn (user, 24 Dec: "for me, it's all aircraft" — the stutter he sees isn't in the server's logs
        // or replays): every moving aircraft, frame to frame, how far it was drawn against its speed.
        public int SmFrames, SmGround, SmHes, SmLurch, SmHesG, SmLurchG, SmAtSample;
        public readonly List<double> SmGaps = new();
        public readonly Dictionary<string, int> SmWho = new();
        // Slow surges (agreed 25 Dec, ACA1007 "flying like a rubber band"): second by second, how far each aircraft was
        // drawn against its speed, and its climb or descent — a change of more than 8% (and 15 kt) in pace, or 1,000 ft/min
        // in vertical speed, from one second to the next. The frame check above only catches sudden stutters.
        public int SurgeSecs, SurgeH, SurgeV;
        public readonly Dictionary<string, int> SurgeWho = new();
    }

    private sealed class Obj
    {
        public required TrafficAircraft Latest;
        public readonly List<(double t, TrafficAircraft s)> Samples = new();
        /// <summary>Extra drawing delay for this aircraft: up to GroundExtra on the ground, eased in and out.</summary>
        public double Extra;
        public uint CreateReq, GroundReq, LightReq, ObjectId;
        public bool GroundOpen;
        public string Title = ""; public int LightAsked = -1;
        public bool Ready, Removed;
        public string Motion = "laia";
        public double GroundAlt = double.NaN, CgFt = double.NaN, SmoothGround = double.NaN, StaticPitch, RestPitch;
        public bool StaticLogged, RestMeasured, CreatedOnGround;
        public double PrevLat = double.NaN, PrevLon, PrevRto = double.NaN, LastSmEvent = double.NaN;
        public double WinDist, WinExpect, WinTime, WinAlt0 = double.NaN, PrevPace = double.NaN, PrevVsDrawn = double.NaN, PrevAlt = double.NaN;
        public double LastLights = -100, LastGear = -100, GearPos = -1, GearTime;
        public int SentLights = -1, SentGear = -1, RigLights = -1;
        public double LastRig = -100;
        public double SentLat, SentLon, SentAlt, SentHdg, LastSent = -100;
    }

    public TrafficRenderer(SimConnectClient sc, AigCatalog catalog) { _sc = sc; _catalog = catalog; }

    public int Count { get { lock (_gate) return _objs.Count; } }

    public async Task InitAsync()
    {
        foreach (var (n, u) in new[] { ("PLANE LATITUDE", "degrees"), ("PLANE LONGITUDE", "degrees"), ("PLANE ALTITUDE", "feet"),
                     ("PLANE PITCH DEGREES", "degrees"), ("PLANE BANK DEGREES", "degrees"), ("PLANE HEADING DEGREES TRUE", "degrees"),
                     // Telling MSFS how fast the aircraft is really moving lets it blend frames smoothly
                     // (a frozen aircraft otherwise looks stationary between physics steps, then jumps).
                     ("VELOCITY BODY X", "feet per second"), ("VELOCITY BODY Y", "feet per second"), ("VELOCITY BODY Z", "feet per second") })
            await _sc.AddToDataDefinitionAsync(DefPos, n, u, SimDataType.Float64);
        await _sc.AddToDataDefinitionAsync(DefGround, "GROUND ALTITUDE", "feet", SimDataType.Float64);
        await _sc.AddToDataDefinitionAsync(DefGround, "STATIC CG TO GROUND", "feet", SimDataType.Float64);
        // Each model's natural attitude on its wheels (some sit slightly nose-down); without it the nose gear floats.
        await _sc.AddToDataDefinitionAsync(DefGround, "STATIC PITCH", "degrees", SimDataType.Float64);
        // The attitude MSFS gives a freshly placed aircraft on its wheels: measured once, before LAIA moves it.
        await _sc.AddToDataDefinitionAsync(DefGround, "PLANE PITCH DEGREES", "degrees", SimDataType.Float64);
        // The handle alone doesn't move the gear on frozen AI aircraft; the gear positions themselves are settable.
        await _sc.AddToDataDefinitionAsync(DefGear, "GEAR HANDLE POSITION", "bool", SimDataType.Float64);
        await _sc.AddToDataDefinitionAsync(DefGear, "GEAR CENTER POSITION", "percent over 100", SimDataType.Float64);
        await _sc.AddToDataDefinitionAsync(DefGear, "GEAR LEFT POSITION", "percent over 100", SimDataType.Float64);
        await _sc.AddToDataDefinitionAsync(DefGear, "GEAR RIGHT POSITION", "percent over 100", SimDataType.Float64);
        await _sc.AddToDataDefinitionAsync(DefWaypoints, "AI WAYPOINT LIST", "number", SimDataType.Waypoint);
        // The lights as the sim shows them, in the order of LightEvents — read back now and then to check they took.
        // First the switches, then whether each is actually lit (powered) — "LIGHT … ON" (user, 23 Nov: add the check).
        foreach (var n in new[] { "LIGHT NAV", "LIGHT BEACON", "LIGHT STROBE", "LIGHT LANDING", "LIGHT TAXI", "LIGHT LOGO", "LIGHT WING", "LIGHT CABIN" })
            await _sc.AddToDataDefinitionAsync(DefLights, n, "bool", SimDataType.Float64);
        foreach (var n in new[] { "LIGHT NAV ON", "LIGHT BEACON ON", "LIGHT STROBE ON", "LIGHT LANDING ON", "LIGHT TAXI ON", "LIGHT LOGO ON", "LIGHT WING ON", "LIGHT CABIN ON" })
            await _sc.AddToDataDefinitionAsync(DefLights, n, "bool", SimDataType.Float64);
        await _sc.MapClientEventToSimEventAsync(EvFreezeLatLon, "FREEZE_LATITUDE_LONGITUDE_SET");
        await _sc.MapClientEventToSimEventAsync(EvFreezeAlt, "FREEZE_ALTITUDE_SET");
        await _sc.MapClientEventToSimEventAsync(EvFreezeAtt, "FREEZE_ATTITUDE_SET");
        for (var i = 0; i < LightEvents.Length; i++) await _sc.MapClientEventToSimEventAsync(EvLightBase + (uint)i, LightEvents[i]);
        for (var i = 0; i < LightOn.Length; i++)
        {
            if (LightOn[i] is { } on) await _sc.MapClientEventToSimEventAsync(EvLightOnBase + (uint)i, on);
            if (LightOff[i] is { } off) await _sc.MapClientEventToSimEventAsync(EvLightOffBase + (uint)i, off);
        }
        for (var n = 1; n <= 30; n++) await _sc.MapClientEventToSimEventAsync(EvPotBase + (uint)(n - 1), $"LIGHT_POTENTIOMETER_{n}_SET");
        // The dimmers as the sim has them (the AIG models use 1–3), read back with the lights.
        for (var n = 1; n <= 3; n++) await _sc.AddToDataDefinitionAsync(DefLights, $"LIGHT POTENTIOMETER:{n}", "percent", SimDataType.Float64);
        await _sc.MapClientEventToSimEventAsync(EvGearUp, "GEAR_UP");
        await _sc.MapClientEventToSimEventAsync(EvGearDown, "GEAR_DOWN");
        _sc.AssignedObjectId += OnAssigned;
        _sc.Data += OnData;
        _sc.Frame += OnFrame;
        await _sc.SubscribeToSystemEventAsync(EvFrame, "Frame");
        _ = Task.Run(() => RenderLoop(_cts.Token));
    }

    private void OnFrame() { if (_frame.CurrentCount == 0) try { _frame.Release(); } catch (SemaphoreFullException) { } }

    private double Now => _clock.Elapsed.TotalSeconds;

    /// <summary>Called with the server's current traffic list (about 4 times a second).</summary>
    public void Update(List<TrafficAircraft> list, double serverTimeSec, string motion)
    {
        if (motion != Motion)
        {
            Log.Write($"Traffic motion mode: {motion}");
            Motion = motion;
        }
        var toCreate = new List<Obj>();
        var toRemove = new List<Obj>();
        lock (_gate)
        {
            // Keep the smallest recent clock offset: it's the one with the least network delay.
            var off = Now - serverTimeSec;
            _offsets.Enqueue(off);
            while (_offsets.Count > 40) _offsets.Dequeue();
            // Ease clock corrections in (at most 2 ms per update) so aircraft never hop when the estimate changes.
            var target = _offsets.Min();
            if (double.IsNaN(_offset) || Math.Abs(target - _offset) > 0.5) _offset = target;
            else
            {
                var step = Math.Clamp(target - _offset, -0.002, 0.002);
                if (Math.Abs(step) > 0.0005) _stats.OffsetAdjust += Math.Abs(step);
                _offset += step;
            }
            _stats.Updates++;
            _newestServer = double.IsNaN(_newestServer) ? serverTimeSec : Math.Max(_newestServer, serverTimeSec);
            // How far apart updates have been arriving lately: when they keep coming more than a second apart (a slower
            // server — user, 14 Dec, the NAS at KATL: 76 reports with gaps over 1 s), the drawing stays far enough behind
            // to cover the gap — up to 0.5 s more — instead of running past the newest update and snapping back.
            {
                var nowLocal = Now;
                if (!double.IsNaN(_lastArrival)) _gaps.Enqueue((nowLocal, nowLocal - _lastArrival));
                _lastArrival = nowLocal;
                while (_gaps.Count > 0 && nowLocal - _gaps.Peek().at > 60) _gaps.Dequeue();
                var worst = _gaps.Count > 0 ? _gaps.Max(g => g.gap) : 0;
                _lagFloor = Math.Clamp(worst - RenderDelay + 0.15, 0, 0.5);
            }

            foreach (var t in list)
            {
                var ts = t.TimeMs > 0 ? t.TimeMs / 1000.0 : serverTimeSec;
                if (!_objs.TryGetValue(t.Id, out var o))
                {
                    o = new Obj { Latest = t, CreateReq = _nextReq++, GroundReq = _nextReq++, LightReq = _nextReq++, Motion = Motion, Extra = t.OnGround ? GroundExtra : 0 };
                    _objs[t.Id] = o;
                    toCreate.Add(o);
                }
                o.Latest = t;
                if (o.Samples.Count > 0 && ts > o.Samples[^1].t) _stats.MaxSampleGap = Math.Max(_stats.MaxSampleGap, ts - o.Samples[^1].t);
                if (o.Samples.Count == 0 || ts > o.Samples[^1].t) o.Samples.Add((ts, t));
                if (o.Samples.Count > 24) o.Samples.RemoveAt(0);   // ~6 s kept: ground traffic is drawn further behind
            }
            foreach (var (id, o) in _objs.ToList())
            {
                if (list.Any(t => t.Id == id)) continue;
                _objs.Remove(id);
                toRemove.Add(o);
            }
        }
        foreach (var o in toCreate) _ = CreateAsync(o);
        foreach (var o in toRemove) _ = RemoveAsync(o);
        List<Obj> flown;
        lock (_gate) flown = _objs.Values.Where(o => o.Ready && !o.Removed && o.Motion == "msfs").ToList();
        foreach (var o in flown) _ = SendPathAsync(o);
    }

    /// <summary>
    /// "MSFS flies" mode: give MSFS's AI a short path ahead of where LAIA has the aircraft (2 and 6 seconds
    /// ahead at its speed). Refreshed 4 times a second, so MSFS keeps flying smoothly toward LAIA's track.
    /// </summary>
    private static byte[] BuildPath(TrafficAircraft t)
    {
        var buf = new byte[44 * 2];
        var i = 0;
        foreach (var ahead in new[] { 2.0, 6.0 })
        {
            var nm = Math.Max(t.GroundSpeed, t.OnGround ? 0 : 120) * ahead / 3600;
            if (t.OnGround && t.GroundSpeed < 1) nm = 0.002 * (i + 1); // holding: points just ahead, speed zero
            var b = t.Heading * Math.PI / 180;
            var lat = t.Lat + nm * Math.Cos(b) / 60.0;
            var lon = t.Lon + nm * Math.Sin(b) / (60.0 * Math.Cos(t.Lat * Math.PI / 180));
            var alt = t.AltFt + t.VerticalSpeed / 60 * ahead;
            var flags = WpSpeedRequested | (t.OnGround ? WpOnGround : WpComputeVerticalSpeed);
            var span = buf.AsSpan(i * 44);
            BinaryPrimitives.WriteDoubleLittleEndian(span, lat);
            BinaryPrimitives.WriteDoubleLittleEndian(span[8..], lon);
            BinaryPrimitives.WriteDoubleLittleEndian(span[16..], alt);
            BinaryPrimitives.WriteUInt32LittleEndian(span[24..], flags);
            BinaryPrimitives.WriteDoubleLittleEndian(span[28..], t.OnGround && t.GroundSpeed < 1 ? 0 : t.GroundSpeed);
            BinaryPrimitives.WriteDoubleLittleEndian(span[36..], 0);
            i++;
        }
        return buf;
    }

    private async Task SendPathAsync(Obj o)
    {
        var buf = BuildPath(o.Latest);
        try { await _sc.SetDataArrayOnSimObjectAsync(DefWaypoints, o.ObjectId, buf, 2, 44); }
        catch (Exception ex) { Log.Write("Traffic path failed: " + ex.Message); }
    }

    // ------------------------------------------------------------------ the missing-paint report

    private readonly Dictionary<(string op, string type, string brand), (int n, string drawnAs, string how)> _missingPaint = new();
    private DateTime _missingPaintAt = DateTime.UtcNow;

    /// <summary>
    /// Liveries LAIA had to stand in for (user, 14 Dec: "have it add it to the logs if it struggles to find the right
    /// paint, I might be able to find it"): counted by airline, type and brand, and written to the log every 30 minutes,
    /// most-needed first, so the right AIG or FSLTL package can be added.
    /// </summary>
    private void NoteMissingPaint(string op, string type, string brand, string drawnAs, string how)
    {
        lock (_missingPaint)
        {
            var k = (op, type, brand);
            var was = _missingPaint.GetValueOrDefault(k);
            _missingPaint[k] = (was.n + 1, drawnAs, how);
            if (DateTime.UtcNow - _missingPaintAt < TimeSpan.FromMinutes(30)) return;
            _missingPaintAt = DateTime.UtcNow;
            WriteMissingPaint();
        }
    }

    public void WriteMissingPaint()
    {
        lock (_missingPaint)
        {
            if (_missingPaint.Count == 0) return;
            var lines = _missingPaint.OrderByDescending(kv => kv.Value.n).Take(15)
                .Select(kv => $"{kv.Key.op} {kv.Key.type}{(kv.Key.brand.Length > 0 && kv.Key.brand != kv.Key.op ? $" in {kv.Key.brand} colours" : "")} — drawn as {kv.Value.drawnAs} ({kv.Value.how}), {kv.Value.n} time{(kv.Value.n == 1 ? "" : "s")}");
            Log.Write("Missing paint — liveries to look for in AIG Manager or FSLTL, most needed first: " + string.Join("; ", lines));
        }
    }

    private async Task CreateAsync(Obj o)
    {
        var t = o.Latest;
        // A scheduled flight names its exact model; use it if it's installed.
        var pickWhy = "";
        var title = t.Model.Length > 0 && _catalog.Models.Any(m => m.Title == t.Model) ? t.Model : _catalog.Pick(t.Airline, t.Type, t.Id.GetHashCode(), t.Brand ?? "", out pickWhy);
        o.Title = title;
        var pickedM = _catalog.Models.FirstOrDefault(m => m.Title == title);
        var why = pickedM is null || title == t.Model ? "" : pickWhy.Length > 0 ? $" — {pickWhy}{(string.IsNullOrEmpty(t.Brand) ? "" : $" (a {t.Brand} flight)")}" : pickedM.Airline == t.Airline && pickedM.Type == t.Type ? ""
            : pickedM.Airline == t.Airline || pickedM.Airline == (t.Brand ?? "") ? $" — no {t.Airline} {t.Type} installed; {pickedM.Airline} colours on a {pickedM.Type}"
            : $" — no {t.Airline}{(string.IsNullOrEmpty(t.Brand) ? "" : "/" + t.Brand)} livery of a {t.Type} or its size installed; {pickedM.Airline}'s";
        Log.Write($"Traffic: creating {t.Callsign} ({t.Type}) as \"{title}\"{why}");
        if (why.Length > 0 && pickedM is not null) NoteMissingPaint(t.Airline, t.Type, t.Brand ?? "", $"{pickedM.Airline} {pickedM.Type}", why.Contains("livery of a") ? "another airline's" : pickedM.Type != t.Type ? "a stand-in type" : "another livery");
        try
        {
            await _sc.AICreateNonATCAircraftAsync(title, t.Callsign.Length > 12 ? t.Callsign[..12] : t.Callsign, t.Lat, t.Lon, t.AltFt,
                -t.Pitch, t.Bank, t.Heading, t.OnGround, (int)Math.Round(t.GroundSpeed), o.CreateReq);
        }
        catch (Exception ex) { Log.Write("Traffic create failed: " + ex.Message); }
    }

    private async void OnAssigned(uint req, uint objectId)
    {
        Obj? o;
        lock (_gate) o = _objs.Values.FirstOrDefault(x => x.CreateReq == req);
        if (o is null) { _ = _sc.AIRemoveObjectAsync(objectId, _nextReq++); return; } // removed before it appeared
        o.ObjectId = objectId;
        o.CreatedOnGround = o.Latest.OnGround;
        // The first few each session: the dimmers and lights as the model starts, before LAIA sets anything.
        if (_firstLooks < 5)
        {
            _firstLooks++;
            o.LightAsked = -2;
            try { await _sc.RequestDataOnSimObjectAsync(o.LightReq, DefLights, objectId, SimPeriod.Once); } catch { }
        }
        if (o.Motion == "msfs")
        {
            // MSFS's AI keeps control and flies the path LAIA sends.
            o.Ready = true;
            Log.Write($"Traffic: {o.Latest.Callsign} is object {objectId} (MSFS flies)");
            _ = SendPathAsync(o);
            return;
        }
        try
        {
            await _sc.AIReleaseControlAsync(objectId, _nextReq++);
            await _sc.TransmitClientEventAsync(objectId, EvFreezeLatLon, 1);
            await _sc.TransmitClientEventAsync(objectId, EvFreezeAlt, 1);
            await _sc.TransmitClientEventAsync(objectId, EvFreezeAtt, 1);
            await _sc.RequestDataOnSimObjectAsync(o.GroundReq, DefGround, objectId, SimPeriod.VisualFrame, flags: 1);
            lock (_gate) _openGround++;
            o.GroundOpen = true;
            Log.Write($"Traffic: {o.Latest.Callsign} is object {objectId}");
            if (o.CreatedOnGround)
            {
                // Wait for MSFS to report how the aircraft sits on its wheels before moving it (at most 1.5 s).
                _ = Task.Run(async () => { await Task.Delay(1500); o.Ready = true; });
            }
            else o.Ready = true;
        }
        catch (Exception ex) { Log.Write("Traffic setup failed: " + ex.Message); }
    }

    // Light read-back (user, 23 Nov: "I don't think I am seeing nav+strobes on aircraft in the air"): every minute up to
    // six drawn aircraft (airborne first) have their lights read from the sim and compared with what LAIA sent; every
    // 5 minutes a summary per light, and once per model any light it was sent but doesn't show.
    private double _lightCheckAt = -100, _lightLogAt;
    private readonly int[] _lightSent = new int[8], _lightShown = new int[8], _lightLit = new int[8];
    private readonly double[] _potSum = new double[3]; private int _potChecks, _firstLooks;
    private static string LightNames(int bits)
    {
        var n = Enumerable.Range(0, 8).Where(i => ((bits >> i) & 1) != 0).Select(i => LightEvents[i].Replace("_LIGHTS_SET", "").Replace("_SET", "").ToLowerInvariant()).ToList();
        return n.Count == 0 ? "none" : string.Join(" ", n);
    }
    private int _lightChecks;
    private readonly HashSet<string> _lightModelLogged = new();

    /// <summary>
    /// The lights: each switch as before (the whole kind), then each circuit the model wires that kind to, on or off
    /// on its own (a switch with no circuit may reach only the first: tail strobes but no wingtip strobes), and the
    /// model's dimmers at full (LIGHT_POTENTIOMETER_n_SET 100 — left alone, a dimmer can sit low and every light on it
    /// shows faint). Circuits and dimmers again every 30 s, in case the model resets them.
    /// </summary>
    private async Task SendLightsAsync(Obj o, int lights, double now)
    {
        for (var i = 0; i < LightEvents.Length; i++)
            await _sc.TransmitClientEventAsync(o.ObjectId, EvLightBase + (uint)i, (uint)((lights >> i) & 1));
        var rig = _catalog.RigFor(o.Title);
        if (rig is null) return;
        var full = lights != o.RigLights || now - o.LastRig > 30;
        if (!full) return;
        o.RigLights = lights; o.LastRig = now;
        foreach (var n in rig.Pots) await _sc.TransmitClientEventAsync(o.ObjectId, EvPotBase + (uint)(n - 1), 100);
        for (var i = 0; i < 8; i++)
        {
            var on = ((lights >> i) & 1) != 0;
            var ev = on ? LightOn[i] : LightOff[i];
            if (ev is null) continue;
            foreach (var c in rig.Circuits[i])
                await _sc.TransmitClientEventAsync(o.ObjectId, (on ? EvLightOnBase : EvLightOffBase) + (uint)i, (uint)c);
        }
    }

    private async Task CheckLightsAsync(List<Obj> objs, double now)
    {
        if (now - _lightCheckAt < 60) return;
        _lightCheckAt = now;
        foreach (var o in objs.Where(o => o.ObjectId != 0 && o.SentLights >= 0).OrderBy(o => o.Latest.OnGround).ThenBy(_ => Random.Shared.Next()).Take(6))
        {
            o.LightAsked = o.SentLights;
            try { await _sc.RequestDataOnSimObjectAsync(o.LightReq, DefLights, o.ObjectId, SimPeriod.Once); } catch { }
        }
        if (now - _lightLogAt >= 300 && _lightChecks > 0)
        {
            _lightLogAt = now;
            var parts = Enumerable.Range(0, 8).Where(i => _lightSent[i] > 0).Select(i => $"{LightEvents[i].Replace("_LIGHTS_SET", "").Replace("_SET", "").ToLowerInvariant()} {_lightShown[i]}/{_lightLit[i]}/{_lightSent[i]}");
            Log.Write($"Lights read back from the sim ({_lightChecks} aircraft checked; switched on / actually lit / sent on): {string.Join(", ", parts)}" +
                (_potChecks > 0 ? $"; dimmers 1/2/3 average {_potSum[0] / _potChecks:0}/{_potSum[1] / _potChecks:0}/{_potSum[2] / _potChecks:0}%" : ""));
            Array.Clear(_lightSent); Array.Clear(_lightShown); Array.Clear(_lightLit); _lightChecks = 0;
            Array.Clear(_potSum); _potChecks = 0;
        }
    }

    private void OnLights(Obj o, SimObjectData d)
    {
        int shown = 0, lit = 0;
        for (var i = 0; i < 8; i++) if (d.ReadFloat64() > 0.5) shown |= 1 << i;
        for (var i = 0; i < 8; i++) if (d.ReadFloat64() > 0.5) lit |= 1 << i;
        var pot = new double[3];
        for (var i = 0; i < 3; i++) pot[i] = d.ReadFloat64();
        var asked = o.LightAsked;
        if (asked == -2)
        {
            // Read once as it appears, before LAIA sets anything: how the model starts (the first few only).
            Log.Write($"Lights as \"{o.Title}\" appears, before LAIA sets them: dimmers 1/2/3 at {pot[0]:0}/{pot[1]:0}/{pot[2]:0}%; switched on: {LightNames(shown)}; lit: {LightNames(lit)}");
            o.LightAsked = -1;
            return;
        }
        if (asked >= 0) { _potChecks++; for (var i = 0; i < 3; i++) _potSum[i] += pot[i]; }
        if (asked < 0) return;
        _lightChecks++;
        var missing = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            if (((asked >> i) & 1) == 0) continue;
            _lightSent[i]++;
            if (((shown >> i) & 1) != 0) _lightShown[i]++;
            else missing.Add(LightEvents[i]);
            if (((lit >> i) & 1) != 0) _lightLit[i]++;
            else if (((shown >> i) & 1) != 0) missing.Add(LightEvents[i] + " (switched on, not lit)");
        }
        if (missing.Count > 0 && _lightModelLogged.Add(o.Title + "|" + string.Join(",", missing)))
            Log.Write($"Lights: {o.Latest.Callsign} (\"{o.Title}\", {(o.Latest.OnGround ? "on the ground" : $"airborne at {o.Latest.AltFt:0} ft")}) was sent {string.Join(", ", missing)} on but the sim shows it off");
    }

    private void OnData(SimObjectData d)
    {
        if (d.RequestId < 5000) return;
        if (d.DefineId == DefLights)
        {
            Obj? lo;
            lock (_gate) lo = _objs.Values.FirstOrDefault(x => x.LightReq == d.RequestId);
            if (lo is not null) OnLights(lo, d);
            return;
        }
        Obj? o;
        lock (_gate) o = _objs.Values.FirstOrDefault(x => x.GroundReq == d.RequestId);
        if (o is null) return;
        o.GroundAlt = d.ReadFloat64();
        o.CgFt = d.ReadFloat64();
        var sp = d.ReadFloat64();
        var pitchNow = d.ReadFloat64();
        o.StaticPitch = double.IsFinite(sp) && Math.Abs(sp) < 15 ? sp : 0;
        if (!o.RestMeasured && !o.Ready && o.CreatedOnGround && double.IsFinite(pitchNow) && Math.Abs(pitchNow) < 15)
        {
            o.RestPitch = pitchNow; // MSFS convention: positive is nose down
            o.RestMeasured = true;
            o.Ready = true;
        }
        if (!o.StaticLogged && (o.RestMeasured || !o.CreatedOnGround))
        {
            o.StaticLogged = true;
            Log.Write($"Traffic: {o.Latest.Callsign} sits at {(o.RestMeasured ? o.RestPitch.ToString("0.00") + "° (measured, + is nose down)" : "unknown")} pitch; static pitch {o.StaticPitch:0.00}°; CG {o.CgFt:0.0} ft");
        }
    }

    private async Task RemoveAsync(Obj o)
    {
        o.Removed = true;
        if (o.ObjectId == 0) return;
        Log.Write($"Traffic: removing {o.Latest.Callsign}");
        // Its every-frame ground request stopped first (user, 15 Dec: after 6 hours of Peak at KLAX "all the aircraft are
        // currently floating" — MSFS kept the requests of removed aircraft until it refused new ones, "SimConnect
        // exception 12", too many requests, so new aircraft got no ground data).
        if (o.Motion != "msfs") try { await _sc.RequestDataOnSimObjectAsync(o.GroundReq, DefGround, o.ObjectId, SimPeriod.Never); } catch { }
        lock (_gate) _openGround = Math.Max(0, _openGround - (o.GroundOpen ? 1 : 0));
        o.GroundOpen = false;
        try { await _sc.AIRemoveObjectAsync(o.ObjectId, _nextReq++); } catch { }
    }

    /// <summary>Where the aircraft was at server time rt: blended between the two samples around it.</summary>
    private static (double lat, double lon, double alt, double agl, double hdg, double pitch, double bank, bool ground) Sample(Obj o, double rt)
    {
        var s = o.Samples;
        if (s.Count == 1 || rt <= s[0].t)
        {
            var a = s[0].s;
            return (a.Lat, a.Lon, a.AltFt, a.AglFt, a.Heading, a.Pitch, a.Bank, a.OnGround);
        }
        for (var i = 1; i < s.Count; i++)
        {
            if (rt > s[i].t) continue;
            var (t0, a) = s[i - 1];
            var (t1, b) = s[i];
            var f = (rt - t0) / Math.Max(1e-3, t1 - t0);
            double L(double x, double y) => x + (y - x) * f;
            var dh = ((b.Heading - a.Heading + 540) % 360) - 180;
            return (L(a.Lat, b.Lat), L(a.Lon, b.Lon), L(a.AltFt, b.AltFt), L(a.AglFt, b.AglFt), (a.Heading + dh * f + 360) % 360,
                L(a.Pitch, b.Pitch), L(a.Bank, b.Bank), a.OnGround && b.OnGround);
        }
        // Past the newest sample (a late update): carry on along its track for up to a second.
        var (tn, n) = s[^1];
        var dt = Math.Min(rt - tn, 1.0);
        var bR = n.Heading * Math.PI / 180;
        var nm = n.GroundSpeed * dt / 3600;
        var lat = n.Lat + nm * Math.Cos(bR) / 60.0;
        var lon = n.Lon + nm * Math.Sin(bR) / (60.0 * Math.Cos(n.Lat * Math.PI / 180));
        var climb = Math.Clamp(n.VerticalSpeed, -3000, 4000) / 60 * dt;   // never more than an airliner's real climb or descent
        return (lat, lon, n.AltFt + climb, Math.Max(0, n.AglFt + climb), n.Heading, n.Pitch, n.Bank, n.OnGround);
    }

    /// <summary>Ground speed (kt) and vertical speed (fpm) at server time rt, blended like the position.</summary>
    private (double gs, double vs) Speeds(Obj o, double rt)
    {
        lock (_gate)
        {
            var s = o.Samples;
            for (var i = 1; i < s.Count; i++)
            {
                if (rt > s[i].t) continue;
                var f = Math.Clamp((rt - s[i - 1].t) / Math.Max(1e-3, s[i].t - s[i - 1].t), 0, 1);
                return (s[i - 1].s.GroundSpeed + (s[i].s.GroundSpeed - s[i - 1].s.GroundSpeed) * f,
                        s[i - 1].s.VerticalSpeed + (s[i].s.VerticalSpeed - s[i - 1].s.VerticalSpeed) * f);
            }
            var n = s[^1].s;
            return (n.GroundSpeed, n.VerticalSpeed);
        }
    }

    private async Task RenderLoop(CancellationToken ct)
    {
        var buf = new byte[72];
        var gear = new byte[32];
        var lastFrame = Now;
        var frameClock = double.NaN;
        var avgDt = 0.0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Move once per simulator frame (falls back to ~60 Hz if frame events stop).
                // The fallback timeout must be well above one frame: at 60 fps frames are 16.7 ms apart, and
                // the old 16 ms timeout fired just before each frame event, so two updates landed in one frame
                // and none in the next. That uneven pattern was the visible stutter.
                await _frame.WaitAsync(TimeSpan.FromMilliseconds(100), ct);
                var wall = Now;
                _stats.MaxFrameGap = Math.Max(_stats.MaxFrameGap, wall - lastFrame);
                var realDt = Math.Clamp(wall - lastFrame, 0.001, 0.2);
                lastFrame = wall;
                // Steady frame clock: advance by the average frame length and drift gently toward the wall
                // clock, so jitter in when the frame message reaches us doesn't become jitter in position.
                avgDt = avgDt <= 0 ? realDt : avgDt + (realDt - avgDt) * 0.1;
                if (double.IsNaN(frameClock) || Math.Abs(wall - frameClock) > 0.25) frameClock = wall;
                else frameClock += avgDt + (wall - frameClock) * 0.05;
                if (realDt < avgDt * 0.4) _stats.Bunched++;
                var now = frameClock;
                var frameDt = avgDt;
                _stats.Frames++;
                if (now - _stats.Since >= 10)
                {
                    int count;
                    lock (_gate) count = _objs.Count;
                    if (count > 0)
                        Log.Write($"Traffic motion: {count} aircraft, {_stats.Frames / (now - _stats.Since):0} frames/s (longest gap {_stats.MaxFrameGap * 1000:0} ms), " +
                                  $"{_stats.Updates / (now - _stats.Since):0.0} updates/s (longest sample gap {_stats.MaxSampleGap * 1000:0} ms), " +
                                  $"{_stats.LateSamples} frames ran past the newest sample, {_stats.Bunched} bunched frames, clock eased {_stats.OffsetAdjust * 1000:0} ms, drawn {(RenderDelay + _lag):0.00} s behind, " +
                                  $"LAIA work {_stats.Busy * 1000 / Math.Max(1, _stats.Frames):0.0} ms per frame (max {_stats.MaxBusy * 1000:0} ms), ground requests open {_openGround}{(_openGround > count + 20 ? " — MORE THAN THE AIRCRAFT (a leak)" : "")}");
                    if (count > 0 && _stats.SmFrames > 0)
                    {
                        var gaps = _stats.SmGaps.OrderBy(x => x).ToList();
                        var every = gaps.Count >= 3 ? $"; the same aircraft's stutters come about every {gaps[gaps.Count / 2]:0.0} s (middle half {gaps[gaps.Count / 4]:0.0}–{gaps[gaps.Count * 3 / 4]:0.0} s)" : "";
                        var who = _stats.SmWho.Count == 0 ? "" : " — most: " + string.Join(", ", _stats.SmWho.OrderByDescending(x => x.Value).Take(5).Select(x => $"{x.Key} {x.Value}"));
                        Log.Write($"Traffic smoothness as drawn: {_stats.SmFrames} moving-aircraft frames checked ({_stats.SmGround} on the ground); {_stats.SmHes} hesitations and {_stats.SmLurch} lurches (on the ground {_stats.SmHesG} and {_stats.SmLurchG}); {_stats.SmAtSample} of them on the frame a new update was reached{every}{who}");
                    }
                    if (count > 0 && _stats.SurgeSecs > 0)
                        Log.Write($"Traffic surges as drawn (second to second, in the air): {_stats.SurgeSecs} aircraft-seconds checked; {_stats.SurgeH} with the pace changing by over 8%, {_stats.SurgeV} with the climb or descent changing by over 1,000 ft/min" +
                                  (_stats.SurgeWho.Count == 0 ? "" : " — most: " + string.Join(", ", _stats.SurgeWho.OrderByDescending(x => x.Value).Take(5).Select(x => $"{x.Key} {x.Value}"))));
                    _stats.SurgeSecs = 0; _stats.SurgeH = 0; _stats.SurgeV = 0; _stats.SurgeWho.Clear();
                    _stats.SmFrames = 0; _stats.SmGround = 0; _stats.SmHes = 0; _stats.SmLurch = 0; _stats.SmHesG = 0; _stats.SmLurchG = 0; _stats.SmAtSample = 0; _stats.SmGaps.Clear(); _stats.SmWho.Clear();
                    _stats.Frames = 0; _stats.Updates = 0; _stats.LateSamples = 0; _stats.Bunched = 0; _stats.Busy = 0; _stats.MaxBusy = 0; _stats.MaxFrameGap = 0; _stats.MaxSampleGap = 0; _stats.OffsetAdjust = 0;
                    _stats.Since = now;
                }
                if (double.IsNaN(_offset)) continue;
                // A late update never makes it guess ahead and snap back (user, 13 Dec, KSEA: finals on 16L "slewed up and
                // down" while he held short — 132–308 frames ran past the newest update when they came >1 s apart): as the
                // drawing nears the newest update it slows (half speed), building up to 1.5 s of extra delay; once updates
                // flow again it catches up gently (5% faster) until the extra delay is gone.
                var newest = _newestServer;
                var rt0 = now - _offset - RenderDelay;
                if (!double.IsNaN(newest))
                {
                    var before = _lag;
                    if (rt0 - _lag > newest - 0.1) _lag = Math.Min(1.5, _lag + frameDt * 0.5);
                    else if (_lag < _lagFloor) _lag = Math.Min(_lagFloor, _lag + frameDt * 0.1);
                    else if (rt0 - _lag < newest - 0.6 && _lag > _lagFloor) _lag = Math.Max(_lagFloor, _lag - frameDt * 0.05);
                    _stats.OffsetAdjust += Math.Abs(_lag - before);
                }
                var rt = rt0 - _lag; // server time we're showing
                List<Obj> objs;
                lock (_gate) objs = _objs.Values.Where(o => o.Ready && !o.Removed && o.Samples.Count > 0).ToList();
                var workStart = Now;
                try { await MoveAll(objs, now, rt, frameDt, buf, gear); await CheckLightsAsync(objs, now); }
                finally { var w = Now - workStart; _stats.Busy += w; _stats.MaxBusy = Math.Max(_stats.MaxBusy, w); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Metres between two nearby points (flat earth — fine for one frame's movement).</summary>
    private static double DistM(double la1, double lo1, double la2, double lo2)
    {
        var dy = (la2 - la1) * 111120.0; var dx = (lo2 - lo1) * 111120.0 * Math.Cos(la1 * Math.PI / 180);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private async Task MoveAll(List<Obj> objs, double now, double rt, double frameDt, byte[] buf, byte[] gear)
    {
                foreach (var o in objs)
                {
                    if (o.Motion == "msfs")
                    {
                        var tl = o.Latest;
                        if (tl.Lights != o.SentLights || now - o.LastLights > 5)
                        {
                            o.SentLights = tl.Lights;
                            o.LastLights = now;
                            try { await SendLightsAsync(o, tl.Lights, now); }
                            catch { }
                        }
                        continue;
                    }
                    (double lat, double lon, double alt, double agl, double hdg, double pitch, double bank, bool ground) p;
                    // On the ground, drawn further behind (user, 16 Dec, KLAX on the NAS: "the traffic on the ground seems
                    // jerky" — updates up to 1.46 s apart against 1.31 s of delay; ground traffic moves slowly and nothing
                    // needs it sooner): 1.2 s more, eased in after landing and out on the take-off roll (0.1 s a second,
                    // so the change is a tenth faster or slower for a few seconds — not seen).
                    var wantExtra = o.Latest.OnGround ? GroundExtra : 0;
                    o.Extra = wantExtra > o.Extra ? Math.Min(wantExtra, o.Extra + frameDt * 0.1) : Math.Max(wantExtra, o.Extra - frameDt * 0.1);
                    var rto = rt - o.Extra;
                    bool reachedSample;
                    lock (_gate)
                    {
                        if (rto > o.Samples[^1].t) _stats.LateSamples++;
                        p = Sample(o, rto);
                        reachedSample = !double.IsNaN(o.PrevRto) && o.Samples.Any(x => x.t > o.PrevRto && x.t <= rto);
                    }
                    // Smoothness as drawn: the distance moved this frame against its speed (5 kt or more). Under half of it
                    // is a hesitation, over 1.6 times a lurch; when the same aircraft stutters again, how long after.
                    {
                        var (gsNow, _) = Speeds(o, rto);
                        if (!double.IsNaN(o.PrevLat) && gsNow >= 5 && frameDt > 0)
                        {
                            var moved = DistM(o.PrevLat, o.PrevLon, p.lat, p.lon);
                            var expect = gsNow * 0.5144 * frameDt;
                            _stats.SmFrames++; if (p.ground) _stats.SmGround++;
                            var ratio = moved / Math.Max(0.01, expect);
                            if (ratio < 0.5 || ratio > 1.6)
                            {
                                if (ratio < 0.5) { _stats.SmHes++; if (p.ground) _stats.SmHesG++; } else { _stats.SmLurch++; if (p.ground) _stats.SmLurchG++; }
                                if (reachedSample) _stats.SmAtSample++;
                                if (!double.IsNaN(o.LastSmEvent) && now - o.LastSmEvent > 0.05 && now - o.LastSmEvent < 30) _stats.SmGaps.Add(now - o.LastSmEvent);
                                o.LastSmEvent = now;
                                var cs = o.Latest.Callsign;
                                _stats.SmWho[cs] = _stats.SmWho.GetValueOrDefault(cs) + 1;
                            }
                        }
                        // A second's worth: pace (drawn distance over what its speed gives) and drawn vertical speed.
                        if (!double.IsNaN(o.PrevLat) && frameDt > 0 && gsNow >= 60 && !p.ground)
                        {
                            if (double.IsNaN(o.WinAlt0)) o.WinAlt0 = o.PrevAlt;
                            o.WinDist += DistM(o.PrevLat, o.PrevLon, p.lat, p.lon); o.WinExpect += gsNow * 0.5144 * frameDt; o.WinTime += frameDt;
                            if (o.WinTime >= 1.0)
                            {
                                var pace = o.WinDist / Math.Max(0.01, o.WinExpect);
                                var vsDrawn = double.IsNaN(o.WinAlt0) ? double.NaN : (p.alt - o.WinAlt0) / o.WinTime * 60;
                                _stats.SurgeSecs++;
                                var cs = o.Latest.Callsign; var hit = false;
                                if (!double.IsNaN(o.PrevPace) && Math.Abs(pace - o.PrevPace) > 0.08 && Math.Abs(pace - o.PrevPace) * gsNow > 15) { _stats.SurgeH++; hit = true; }
                                if (!double.IsNaN(o.PrevVsDrawn) && !double.IsNaN(vsDrawn) && Math.Abs(vsDrawn - o.PrevVsDrawn) > 1000) { _stats.SurgeV++; hit = true; }
                                if (hit) _stats.SurgeWho[cs] = _stats.SurgeWho.GetValueOrDefault(cs) + 1;
                                o.PrevPace = pace; o.PrevVsDrawn = vsDrawn;
                                o.WinDist = 0; o.WinExpect = 0; o.WinTime = 0; o.WinAlt0 = p.alt;
                            }
                        }
                        else { o.WinDist = 0; o.WinExpect = 0; o.WinTime = 0; o.WinAlt0 = double.NaN; o.PrevPace = double.NaN; o.PrevVsDrawn = double.NaN; }
                        o.PrevLat = p.lat; o.PrevLon = p.lon; o.PrevRto = rto; o.PrevAlt = p.alt;
                    }

                    // Near the ground, height comes from the sim's own terrain under the aircraft, so the
                    // wheels meet the runway exactly (FAA runway elevation and MSFS terrain differ by a few feet).
                    double alt = p.alt;
                    if (!double.IsNaN(o.GroundAlt) && !double.IsNaN(o.CgFt))
                    {
                        o.SmoothGround = double.IsNaN(o.SmoothGround) ? o.GroundAlt : o.SmoothGround + (o.GroundAlt - o.SmoothGround) * Math.Min(1, 8 * frameDt);
                        var terrainAlt = o.SmoothGround + o.CgFt + (p.ground ? 0 : p.agl);
                        var w = Math.Clamp((p.agl - 1500) / 1000, 0, 1); // blend to the server's altitude above 1,500-2,500 ft
                        alt = terrainAlt * (1 - w) + p.alt * w;
                    }

                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(0), p.lat);
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(8), p.lon);
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(16), alt);
                    // Our pitch is relative to the aircraft sitting on its wheels; add the model's resting attitude
                    // near the ground (cfg convention: + nose up). MSFS: positive pitch is nose down.
                    var restW = p.ground ? 1 : Math.Clamp(1 - p.agl / 100, 0, 1);
                    // Resting attitude: measured when the aircraft was placed on the ground; otherwise the model's static
                    // pitch (the earlier sign made noses ride higher, so it's applied the other way round).
                    var rest = o.RestMeasured ? o.RestPitch : o.StaticPitch;
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(24), -p.pitch + rest * restW);
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(32), p.bank);
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(40), p.hdg);
                    var (gsKt, vsFpm) = Speeds(o, rt);
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(48), 0);
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(56), p.ground ? 0 : vsFpm / 60.0);
                    BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(64), gsKt * 1.68781);
                    var t = o.Latest;
                    // Parked aircraft don't move: refresh them every 2 s instead of every frame.
                    var still = p.ground && gsKt < 0.05 && Math.Abs(p.lat - o.SentLat) < 1e-9 && Math.Abs(p.lon - o.SentLon) < 1e-9
                                && Math.Abs(alt - o.SentAlt) < 0.05 && Math.Abs(p.hdg - o.SentHdg) < 0.01 && now - o.LastSent < 2;
                    try
                    {
                        if (!still)
                        {
                            await _sc.SetDataOnSimObjectAsync(DefPos, o.ObjectId, buf.ToArray());
                            o.SentLat = p.lat; o.SentLon = p.lon; o.SentAlt = alt; o.SentHdg = p.hdg; o.LastSent = now;
                        }
                        // Lights: send when they change, and repeat every 5 s in case the model reset them.
                        if (t.Lights != o.SentLights || now - o.LastLights > 5)
                        {
                            o.SentLights = t.Lights;
                            o.LastLights = now;
                            await SendLightsAsync(o, t.Lights, now);
                        }
                        // Gear: the gear command (what a pilot's lever does) when it changes and every few seconds,
                        // plus the handle position for models that read that.
                        // The gear travels over about 8 seconds, like the real thing.
                        var g = t.GearDown ? 1 : 0;
                        var gdt = Math.Clamp(now - o.GearTime, 0, 1);
                        o.GearTime = now;
                        var moving = o.GearPos >= 0 && Math.Abs(o.GearPos - g) > 0.001;
                        o.GearPos = o.GearPos < 0 ? g : o.GearPos + Math.Clamp(g - o.GearPos, -gdt / 8, gdt / 8);
                        if (g != o.SentGear || moving && now - o.LastGear > 0.1 || now - o.LastGear > 3)
                        {
                            if (g != o.SentGear) await _sc.TransmitClientEventAsync(o.ObjectId, g == 1 ? EvGearDown : EvGearUp, 0);
                            o.SentGear = g;
                            o.LastGear = now;
                            BinaryPrimitives.WriteDoubleLittleEndian(gear, g);
                            BinaryPrimitives.WriteDoubleLittleEndian(gear.AsSpan(8), o.GearPos);
                            BinaryPrimitives.WriteDoubleLittleEndian(gear.AsSpan(16), o.GearPos);
                            BinaryPrimitives.WriteDoubleLittleEndian(gear.AsSpan(24), o.GearPos);
                            await _sc.SetDataOnSimObjectAsync(DefGear, o.ObjectId, gear.ToArray());
                        }
                    }
                    catch (Exception ex) { Log.Write("Traffic update failed: " + ex.Message); return; }
                }
    }

    public async ValueTask DisposeAsync()
    {
        try { WriteMissingPaint(); } catch { }
        _cts.Cancel();
        _sc.AssignedObjectId -= OnAssigned;
        _sc.Data -= OnData;
        _sc.Frame -= OnFrame;
        List<Obj> all;
        lock (_gate) { all = _objs.Values.ToList(); _objs.Clear(); }
        foreach (var o in all) if (o.ObjectId != 0) try { await _sc.AIRemoveObjectAsync(o.ObjectId, _nextReq++); } catch { }
    }
}
