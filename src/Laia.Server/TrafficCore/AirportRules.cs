using System.Text.RegularExpressions;

namespace Laia.Server.TrafficCore;

/// <summary>
/// Local rules an airport publishes that the procedures themselves don't show, read from its FAA "Attention All
/// Users Pages" (AAUPs) — downloaded and read automatically for every US airport, no airport-specific code. A rule
/// ties procedures to runways ("DDANY, MZULO, JEEMY, FATHE - Expect to Depart Runway 35L"); the general logic
/// (STAR/SID side, stand side, ATIS) still decides everything else, and a rule only narrows the choice among the
/// runways actually in use.
/// </summary>
public sealed class AirportRules
{
    /// <summary>Procedures (SID or STAR names without their number) and the runways they're assigned.</summary>
    public sealed record ProcRunways(bool Departure, string[] Procs, string[] Runways, string Source)
    {
        /// <summary>The hours it applies (minutes of the local day, from–to; null = always), e.g. "0700-2300 local".</summary>
        public (int from, int to)? Hours { get; init; }
        public bool ActiveAt(int? localMin) => Hours is not { } h || localMin is not { } m ||
            (h.from <= h.to ? m >= h.from && m < h.to : m >= h.from || m < h.to);
        public string HoursText => Hours is { } h ? $" ({h.from / 60:00}{h.from % 60:00}–{h.to / 60:00}{h.to % 60:00} local)" : "";
    }

    public List<ProcRunways> Rules { get; } = new();
    public string Charts = "";

    /// <summary>The rule for this SID (or STAR) in force at this local time (minutes of the day; null = ignore hours).</summary>
    public ProcRunways? ForSid(string sid, int? localMin = null) => For(true, sid, localMin);
    public ProcRunways? ForStar(string star, int? localMin = null) => For(false, star, localMin);

    private ProcRunways? For(bool dep, string proc, int? localMin)
    {
        var name = Base(proc);
        return Rules.FirstOrDefault(r => r.Departure == dep && r.Procs.Contains(name) && r.ActiveAt(localMin));
    }

    public static string Base(string proc) => proc.Trim().ToUpperInvariant().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');

    public string Describe() => Rules.Count == 0 ? $"no runway rules in {Charts}" :
        $"{Rules.Count} runway rule{(Rules.Count == 1 ? "" : "s")} from {Charts}: " +
        string.Join("; ", Rules.Select(r => $"{string.Join("/", r.Procs)} → {string.Join(" ", r.Runways)}{r.HoursText}"));

    private static readonly Regex RunwayList = new(@"\bRUNWAYS?\s+((?:\d{1,2}[LRC]?(?:/[LRC])*(?:\s*(?:,|AND|&)?\s*)?)+)", RegexOptions.Compiled);
    private static readonly Regex OneRunway = new(@"(\d{1,2})([LRC](?:/[LRC])*)?", RegexOptions.Compiled);
    private static readonly Regex Hours = new(@"\b([0-2]\d[0-5]\d)\s*(?:-|–|—|TO)\s*([0-2]\d[0-5]\d)\s*(?:LOCAL|LCL|L)\b", RegexOptions.Compiled);
    private static readonly Regex Group = new(@"\b(DEPARTING|DEPARTURE|ARRIVING|ARRIVAL|LANDING)\s+RUNWAYS?\s+(.+)$", RegexOptions.Compiled);

    /// <summary>"35L/R 17L/R" → 35L, 35R, 17L, 17R ("4" → "04").</summary>
    public static List<string> Runways(string list)
    {
        var res = new List<string>();
        foreach (Match m in OneRunway.Matches(list))
        {
            var n = int.Parse(m.Groups[1].Value);
            if (n < 1 || n > 36) continue;
            var num = n.ToString("00");
            var sides = m.Groups[2].Success ? m.Groups[2].Value.Split('/', StringSplitOptions.RemoveEmptyEntries) : new[] { "" };
            foreach (var s in sides) if (!res.Contains(num + s)) res.Add(num + s);
        }
        return res;
    }

    /// <summary>
    /// Reads AAUP text. A line naming SIDs or STARs of this airport and a runway is a rule; a heading line like
    /// "Departing Runways 35L/R 17L/R" just before it widens the rule to that group of runways (the same side of the
    /// field in either flow), so it still applies when the airport turns around.
    /// </summary>
    public static AirportRules Parse(string text, IEnumerable<string> sids, IEnumerable<string> stars, string charts)
    {
        var rules = new AirportRules { Charts = charts };
        var sidNames = sids.Select(Base).Where(x => x.Length >= 3).ToHashSet();
        var starNames = stars.Select(Base).Where(x => x.Length >= 3).ToHashSet();
        List<string>? group = null;
        (int, int)? hours = null;
        var lines = (text ?? "").ToUpperInvariant().Split('\n').Select(raw => Regex.Replace(raw, @"\s+", " ").Trim()).Where(l => l.Length > 0).ToList();
        // Every runway-group heading on the page ("Departing Runways 35L/R 17L/R"): a PDF's text often doesn't come
        // out in reading order, so a rule whose runway belongs to exactly one group is widened to it even when the
        // heading isn't the line just above.
        var groups = lines.Select(l => Group.Match(l)).Where(m => m.Success).Select(m => Runways(m.Groups[2].Value)).Where(g => g.Count > 1).ToList();
        foreach (var line in lines)
        {
            // Hours the following rules apply: "0700-2300 local" (or "0700-2300L/LCL").
            var hm = Hours.Match(line);
            if (hm.Success)
            {
                int M(string t) => int.Parse(t[..2]) * 60 + int.Parse(t[2..]);
                var (a, b) = (M(hm.Groups[1].Value), M(hm.Groups[2].Value));
                if (a < 1440 && b <= 1440 && a != b) hours = (a, b);
            }
            var g = Group.Match(line);
            if (g.Success) { group = Runways(g.Groups[2].Value); continue; }
            var rl = RunwayList.Match(line);
            if (!rl.Success) continue;
            var words = Regex.Matches(line[..rl.Index], @"\b[A-Z]{3,6}\b").Select(m => m.Value).ToList();
            var depProcs = words.Where(sidNames.Contains).Distinct().ToArray();
            var arrProcs = words.Where(w => starNames.Contains(w) && !sidNames.Contains(w)).Distinct().ToArray();
            var rwys = Runways(rl.Groups[1].Value);
            if (rwys.Count == 0) continue;
            if (group is not null && rwys.All(group.Contains)) rwys = group;
            else { var only = groups.Where(gr => rwys.All(gr.Contains)).ToList(); if (only.Count == 1) rwys = only[0]; }
            var src = line.Length > 90 ? line[..90] + "…" : line;
            if (depProcs.Length > 0) rules.Rules.Add(new ProcRunways(true, depProcs, rwys.ToArray(), $"{charts}: {src}") { Hours = hours });
            if (arrProcs.Length > 0) rules.Rules.Add(new ProcRunways(false, arrProcs, rwys.ToArray(), $"{charts}: {src}") { Hours = hours });
        }
        // Hours found only after the rules (PDF text out of order): with a single window on the page, it's theirs.
        var windows = lines.Select(l => Hours.Match(l)).Where(m => m.Success).Select(m => m.Value).Distinct().ToList();
        if (windows.Count == 1 && rules.Rules.Any(r => r.Hours is null))
        {
            var hm = Hours.Match(windows[0]);
            int M(string t) => int.Parse(t[..2]) * 60 + int.Parse(t[2..]);
            var (a, b) = (M(hm.Groups[1].Value), M(hm.Groups[2].Value));
            if (a < 1440 && b <= 1440 && a != b)
                for (var i = 0; i < rules.Rules.Count; i++) if (rules.Rules[i].Hours is null) rules.Rules[i] = rules.Rules[i] with { Hours = (a, b) };
        }
        return rules;
    }

    /// <summary>
    /// Runways by departure direction (user, 29 Dec: "Is ATL failing because the AAUP is not being followed?" — ATL's RNAV
    /// DEPARTURE AAUP is a table, "expect 27R or 9L Departures South and East / expect 26L or 8R Departures North and
    /// West", over columns of SID names, and LAIA read no rules from it): each "expect &lt;runways&gt; … Departures
    /// &lt;directions&gt;" line, and every SID given the runways for the direction it leaves in — worked out from where the SID
    /// goes (the bearing from the field to its fixes 10 nm or more out), not from the PDF's columns, whose order the text
    /// loses. Only SIDs that don't already have a rule of their own, and only where both runways of a pair are named.
    /// </summary>
    public static void AddDirectionRules(AirportRules rules, string text, Laia.Common.Airports.AirportData data, string charts)
    {
        var lines = (text ?? "").ToUpperInvariant().Split('\n').Select(raw => Regex.Replace(raw, @"\s+", " ").Trim()).Where(l => l.Length > 0).ToList();
        var dirRules = new List<(string[] rwys, HashSet<string> dirs, string src)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var m = Regex.Match(lines[i], @"^EXPECT (?:RUNWAYS? )?((?:\d{1,2}[LRC]?)(?:\s*(?:OR|,|/|AND)\s*\d{1,2}[LRC]?)*)$");
            if (!m.Success) continue;
            var rwys = Runways(m.Groups[1].Value).ToArray();
            // The directions follow within the next three lines ("Departures", "South and East").
            var dirs = new HashSet<string>();
            for (var k = i + 1; k < Math.Min(lines.Count, i + 4); k++)
            {
                if (lines[k].StartsWith("EXPECT")) break;
                foreach (Match d in Regex.Matches(lines[k], @"\b(NORTH|SOUTH|EAST|WEST)\b")) dirs.Add(d.Value);
                if (dirs.Count > 0 && !lines[k].Contains("DEPARTURES") && Regex.IsMatch(lines[k], @"\b(NORTH|SOUTH|EAST|WEST)\b")) break;
            }
            // A table header ("NORTH WEST SOUTH EAST") is not a rule's directions.
            if (dirs.Count is 0 or 4 || rwys.Length == 0) continue;
            dirRules.Add((rwys, dirs, $"{charts}: expect {string.Join("/", rwys)} for {string.Join(" and ", dirs.Select(x => x.ToLowerInvariant()))} departures"));
        }
        if (dirRules.Count < 2) return;   // one line alone isn't a table of directions
        var have = rules.Rules.Where(x => x.Departure).SelectMany(x => x.Procs).ToHashSet();
        foreach (var sid in data.Departures)
        {
            var name = Base(sid.Name);
            if (name.Length < 3 || have.Contains(name)) continue;
            var pts = sid.Legs.Concat(sid.EnrouteTransitions.SelectMany(t => t.Legs)).Where(l => l.Lat != 0 || l.Lon != 0)
                .Select(l => (l.Lat, l.Lon, d: Geo2.DistanceNm(data.Lat, data.Lon, l.Lat, l.Lon))).Where(x => x.d >= 10).ToList();
            if (pts.Count == 0) continue;
            double sx = 0, sy = 0;
            foreach (var q in pts) { var b = Geo2.BearingDeg(data.Lat, data.Lon, q.Lat, q.Lon) * Math.PI / 180; sx += Math.Sin(b); sy += Math.Cos(b); }
            var brg = Geo2.Norm(Math.Atan2(sx, sy) * 180 / Math.PI);
            var dir = brg >= 315 || brg < 45 ? "NORTH" : brg < 135 ? "EAST" : brg < 225 ? "SOUTH" : "WEST";
            var hit = dirRules.Where(x => x.dirs.Contains(dir)).ToList();
            if (hit.Count != 1) continue;
            rules.Rules.Add(new ProcRunways(true, new[] { name }, hit[0].rwys, $"{hit[0].src} ({name} leaves {dir.ToLowerInvariant()}, {brg:000}°)"));
        }
    }
}
