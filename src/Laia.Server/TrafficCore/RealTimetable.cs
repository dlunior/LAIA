using Laia.Common.Airports;

namespace Laia.Server.TrafficCore;

/// <summary>
/// LAIA's real timetable (user, 24 Nov: "how do we get more accurate schedules, at minimal cost?" — "add that"): the
/// flights real aircraft flew in the last weeks, from the LAIA Collector's ADS-B days (TraceLegs), as a week of
/// schedule legs like the AIG timetable's. For each weekday the most recent occurrence of each flight (callsign) is
/// kept, its gate times worked back from the runway times (push-back 12 minutes before take-off, at the gate 6 after
/// landing). The AIG data fills in what ADS-B can't say: an end the receivers didn't see (from the AIG flight with the
/// same callsign), and the exact model, livery and brand when the registration is one AIG has. A flight is kept only if
/// an installed livery fits it — AIG first, then FSLTL (LAIA Sim's catalog); otherwise it's skipped (user: "AIG
/// first, skip the flight"). The timetable is used where it's good: at an airport where it has at least half as many
/// flights a week as the AIG timetable (and 14 or more), the AIG timetable elsewhere (user: "everywhere it's good").
/// </summary>
public static class RealTimetable
{
    /// <summary>What the AIG timetable knows about an airframe and a flight.</summary>
    public sealed record AigInfo(string Brand, string Title, string Operator);

    public sealed class Result
    {
        public List<ScheduleLeg> Legs = new();
        public Dictionary<string, int> WeeklyAt = new(StringComparer.OrdinalIgnoreCase);
        public int Seen, NoEnd, NoLivery, Cargo, Kept, Merged, Joined, FromHistory, FromAig, Days = 1;
        /// <summary>Landings and take-offs ADS-B saw at each airport, by UTC hour of the day (all days together), and
        /// the timetable's arrivals/departures there by UTC hour (a week's).</summary>
        public Dictionary<string, int[]> SeenArr = new(StringComparer.OrdinalIgnoreCase), SeenDep = new(StringComparer.OrdinalIgnoreCase),
            KeptArr = new(StringComparer.OrdinalIgnoreCase), KeptDep = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Per airport: flights joined from two halves, ends from the callsign's other days, ends from AIG's route.</summary>
        public Dictionary<string, (int joined, int history, int aig)> RepairsAt = new(StringComparer.OrdinalIgnoreCase);
        public string Summary => $"{Kept:N0} flights a week from {Seen:N0} seen ({NoEnd:N0} with an end not seen, {NoLivery:N0} with no installed livery, {Cargo:N0} cargo left out; " +
            $"{Joined:N0} joined from two halves, {FromHistory:N0} with an end from the same flight's other days, {FromAig:N0} from AIG's route; timetable: {Merged:N0} duplicate flights merged)";
    }

    /// <summary>Minutes from Monday 00:00 UTC (the AIG week).</summary>
    public static int WeekMinute(double unix)
    {
        var t = DateTimeOffset.FromUnixTimeSeconds((long)unix).UtcDateTime;
        var dow = ((int)t.DayOfWeek + 6) % 7;
        return dow * 1440 + t.Hour * 60 + t.Minute;
    }

    /// <param name="days">Each day's flights (any order).</param>
    /// <param name="hasLivery">An installed livery for this airline and type (exact, or the same family).</param>
    /// <param name="byReg">AIG airframes by registration.</param>
    /// <param name="routeByCallsign">AIG flights by callsign: their two ends.</param>
    /// <param name="locate">An airport's position (for a missing time from the distance).</param>
    /// <param name="brandFor">For an airframe AIG doesn't have: whose flight it is (the brand) from AIG's schedules —
    /// the same callsign, else the brand the operator flies that route for most, else at either airport (9 Dec: every
    /// SkyWest flight drawn in Alaska colours).</param>
    public static Result Build(IEnumerable<List<TraceLegs.Leg>> days, Func<string, string, bool> hasLivery,
        IReadOnlyDictionary<string, AigInfo> byReg, IReadOnlyDictionary<string, (string dep, string arr)> routeByCallsign,
        Func<string, (double lat, double lon)?> locate, Func<string, string, string, string, string?>? brandFor = null)
    {
        var res = new Result();
        var dayList = days.ToList();
        res.Days = Math.Max(1, dayList.Count);
        var raw = dayList.SelectMany(d => d).Where(l => !double.IsNaN(l.DepT) || !double.IsNaN(l.ArrT)).ToList();
        void Rep(string apt, int j, int h, int a) { var c = res.RepairsAt.GetValueOrDefault(apt); res.RepairsAt[apt] = (c.joined + j, c.history + h, c.aig + a); }
        // Flights seen in two halves joined into one (agreed 26 Dec, KLAX: 78% of the late-afternoon arrivals had no
        // origin — often the receivers lost the aircraft on the way, so it was a take-off from X "landing not seen" and
        // later a landing at LAX "take-off not seen", e.g. UAL1228 from Lihue): the same callsign, a take-off half then a
        // landing half, with a flight time that fits the distance.
        var joinedOut = new HashSet<TraceLegs.Leg>(ReferenceEqualityComparer.Instance);
        var joinedLegs = new List<TraceLegs.Leg>();
        foreach (var g in raw.GroupBy(l => l.Callsign))
        {
            var list = g.OrderBy(l => double.IsNaN(l.DepT) ? l.ArrT : l.DepT).ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var a = list[i];
                if (a.Dep.Length == 0 || a.Arr.Length > 0 || double.IsNaN(a.DepT) || joinedOut.Contains(a)) continue;
                for (var j = i + 1; j < list.Count; j++)
                {
                    var b = list[j];
                    if (joinedOut.Contains(b)) continue;
                    if (!double.IsNaN(b.DepT) && b.DepT > a.DepT + 60) { if (b.Dep.Length > 0) break; }
                    if (b.Dep.Length > 0 || b.Arr.Length == 0 || double.IsNaN(b.ArrT) || b.Arr == a.Dep) continue;
                    var dt = b.ArrT - a.DepT;
                    if (dt <= 0 || dt > 18 * 3600) break;
                    if (a.Reg.Length > 0 && b.Reg.Length > 0 && !a.Reg.Equals(b.Reg, StringComparison.OrdinalIgnoreCase)) continue;
                    if (locate(a.Dep) is { } pa && locate(b.Arr) is { } pb)
                    {
                        var block = (Geo2.DistanceNm(pa.lat, pa.lon, pb.lat, pb.lon) / 440 + 0.35) * 3600;
                        if (dt < block * 0.6 || dt > block * 1.8 + 1800) continue;
                    }
                    joinedOut.Add(a); joinedOut.Add(b);
                    joinedLegs.Add(new TraceLegs.Leg(a.Callsign, a.Type.Length > 0 ? a.Type : b.Type, a.Reg.Length > 0 ? a.Reg : b.Reg, a.Dep, b.Arr, a.DepT, b.ArrT));
                    res.Joined++; Rep(b.Arr, 1, 0, 0); Rep(a.Dep, 1, 0, 0);
                    break;
                }
            }
        }
        raw = raw.Where(l => !joinedOut.Contains(l)).Concat(joinedLegs).ToList();
        // The same flight's ends on its other days (flight numbers repeat): the most common origin it had into this
        // airport, the most common destination out of that one.
        var fromTo = new Dictionary<(string cs, string arr), Dictionary<string, int>>();
        var toFrom = new Dictionary<(string cs, string dep), Dictionary<string, int>>();
        foreach (var l in raw.Where(l => l.Dep.Length > 0 && l.Arr.Length > 0 && l.Dep != l.Arr))
        {
            if (!fromTo.TryGetValue((l.Callsign, l.Arr), out var d1)) fromTo[(l.Callsign, l.Arr)] = d1 = new(StringComparer.OrdinalIgnoreCase);
            d1[l.Dep] = d1.GetValueOrDefault(l.Dep) + 1;
            if (!toFrom.TryGetValue((l.Callsign, l.Dep), out var d2)) toFrom[(l.Callsign, l.Dep)] = d2 = new(StringComparer.OrdinalIgnoreCase);
            d2[l.Arr] = d2.GetValueOrDefault(l.Arr) + 1;
        }
        // What ADS-B saw happen at each airport, by UTC hour (for the hour-by-hour check against the timetable).
        foreach (var l in raw)
        {
            if (l.Arr.Length > 0 && !double.IsNaN(l.ArrT)) (res.SeenArr.TryGetValue(l.Arr, out var h) ? h : res.SeenArr[l.Arr] = new int[24])[DateTimeOffset.FromUnixTimeSeconds((long)l.ArrT).UtcDateTime.Hour]++;
            if (l.Dep.Length > 0 && !double.IsNaN(l.DepT)) (res.SeenDep.TryGetValue(l.Dep, out var h2) ? h2 : res.SeenDep[l.Dep] = new int[24])[DateTimeOffset.FromUnixTimeSeconds((long)l.DepT).UtcDateTime.Hour]++;
        }
        // Most recent first, so the first one kept for a weekday is the newest.
        var all = raw.OrderByDescending(l => double.IsNaN(l.DepT) ? l.ArrT : l.DepT).ToList();
        var seen = new HashSet<(string cs, int dow)>();
        var keptMin = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in all)
        {
            res.Seen++;
            var op = l.Callsign.Length >= 4 ? l.Callsign[..3] : "";
            var flight = l.Callsign.Length >= 4 ? l.Callsign[3..] : "";
            if (op.Length != 3 || flight.Length == 0) continue;
            if (TrafficWorld.IsCargo(op)) { res.Cargo++; continue; }
            string dep = l.Dep, arr = l.Arr;
            if (dep.Length == 0 && arr.Length > 0 && fromTo.TryGetValue((l.Callsign, arr), out var hf)) { dep = hf.MaxBy(kv => kv.Value).Key; res.FromHistory++; Rep(arr, 0, 1, 0); }
            else if (arr.Length == 0 && dep.Length > 0 && toFrom.TryGetValue((l.Callsign, dep), out var ht)) { arr = ht.MaxBy(kv => kv.Value).Key; res.FromHistory++; Rep(dep, 0, 1, 0); }
            if ((dep.Length == 0 || arr.Length == 0) && routeByCallsign.TryGetValue(l.Callsign, out var rt))
            {
                if (dep.Length == 0 && rt.arr.Equals(arr, StringComparison.OrdinalIgnoreCase)) { dep = rt.dep; res.FromAig++; Rep(arr, 0, 0, 1); }
                if (arr.Length == 0 && rt.dep.Equals(dep, StringComparison.OrdinalIgnoreCase)) { arr = rt.arr; res.FromAig++; Rep(dep, 0, 0, 1); }
            }
            if (dep.Length == 0 || arr.Length == 0 || dep == arr) { res.NoEnd++; continue; }
            double depT = l.DepT, arrT = l.ArrT;
            if (double.IsNaN(depT) || double.IsNaN(arrT))
            {
                if (locate(dep) is not { } a || locate(arr) is not { } b) { res.NoEnd++; continue; }
                var block = (Geo2.DistanceNm(a.lat, a.lon, b.lat, b.lon) / 440 + 0.35) * 3600;
                if (double.IsNaN(depT)) depT = arrT - block; else arrT = depT + block;
            }
            var depMin = WeekMinute(depT - 12 * 60);
            // The day by the LOCAL date where it departs (user, 13 Dec, KSEA–KIAD: JZA620 and SCX3019 leave around midnight
            // UTC — about 7 pm Eastern — so some weeks they counted as one UTC day, others the next, and the same evening
            // flight was flown twice, 30–50 minutes apart). The time zone from the longitude (an hour per 15°) is
            // plenty for telling the days apart.
            var offH = locate(dep) is { } dp ? Math.Round(dp.lon / 15) : 0;
            var localDay = WeekMinute(depT - 12 * 60 + offH * 3600) / 1440;
            var key = (l.Callsign, localDay);
            if (!seen.Add(key)) continue;
            // And never two of the same flight from the same airport within 4 hours of each other in the week: the newest kept.
            var dk = l.Callsign + "|" + dep;
            if (keptMin.TryGetValue(dk, out var mins) && mins.Any(m => { var dd = Math.Abs(m - depMin) % 10080; return Math.Min(dd, 10080 - dd) < 240; }))
            { res.Merged++; continue; }
            var title = ""; var brand = op;
            if (l.Reg.Length > 0 && byReg.TryGetValue(l.Reg, out var ai)) { title = ai.Title; if (ai.Brand.Length > 0) brand = ai.Brand; }
            else if (brandFor?.Invoke(l.Callsign, op, dep, arr) is { Length: 3 } bf) brand = bf;
            if (title.Length == 0 && !hasLivery(brand, l.Type) && !hasLivery(op, l.Type)) { res.NoLivery++; seen.Remove(key); continue; }
            var leg = new ScheduleLeg
            {
                Airline = brand, Operator = op, Title = title, Type = l.Type, Reg = l.Reg, Flight = flight,
                Dep = dep, Arr = arr, DepMin = depMin, ArrMin = WeekMinute(arrT + 6 * 60),
            };
            res.Legs.Add(leg);
            if (!keptMin.TryGetValue(dk, out var km)) keptMin[dk] = km = new List<int>();
            km.Add(depMin);
            res.WeeklyAt[dep] = res.WeeklyAt.GetValueOrDefault(dep) + 1;
            res.WeeklyAt[arr] = res.WeeklyAt.GetValueOrDefault(arr) + 1;
            (res.KeptArr.TryGetValue(arr, out var ka) ? ka : res.KeptArr[arr] = new int[24])[DateTimeOffset.FromUnixTimeSeconds((long)arrT).UtcDateTime.Hour]++;
            (res.KeptDep.TryGetValue(dep, out var kd) ? kd : res.KeptDep[dep] = new int[24])[DateTimeOffset.FromUnixTimeSeconds((long)depT).UtcDateTime.Hour]++;
            res.Kept++;
        }
        return res;
    }

    /// <summary>The airports where the real timetable is good enough to use: half the AIG timetable's flights a week or
    /// more there, and at least 14.</summary>
    public static HashSet<string> GoodAirports(Result r, Func<string, int> aigWeekly) =>
        r.WeeklyAt.Where(kv => kv.Value >= 14 && kv.Value >= 0.5 * aigWeekly(kv.Key)).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Families of types that share liveries and models (a 737-800 livery for a 737 MAX 8 flight).</summary>
    public static string Family(string t) => t switch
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
}
