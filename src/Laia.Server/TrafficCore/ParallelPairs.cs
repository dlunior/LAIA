namespace Laia.Server.TrafficCore;

/// <summary>
/// Close parallels the FAA lets land a mile apart on the diagonal (JO 7110.308E, in force since 5 Oct 2023; agreed with the user, 1 Jan 2027: "program any
/// field that might have exemptions, like SFO"): under 2,500 ft between the centrelines, but not one runway for spacing behind a leader
/// that isn't a heavy or a 757. Everything else that close stays one runway.
/// </summary>
public sealed partial class TrafficWorld
{
    private static readonly Dictionary<string, (string lead, string trail)[]> ExemptPairs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["KBOS"] = new[] { ("04R", "04L") },
        ["KCLE"] = new[] { ("06L", "06R"), ("24L", "24R") },
        ["KEWR"] = new[] { ("04R", "04L"), ("22L", "22R") },
        ["KMEM"] = new[] { ("18C", "18L"), ("36R", "36C") },
        ["KPHL"] = new[] { ("09R", "09L"), ("27R", "27L") },
        ["KSEA"] = new[] { ("16C", "16R"), ("16L", "16C"), ("34R", "34C"), ("34C", "34L") },
        ["KSFO"] = new[] { ("28L", "28R"), ("19L", "19R") },
        ["KSTL"] = new[] { ("30R", "30L"), ("12R", "12L") },
    };

    /// <summary>The two are an exempted pair (either order).</summary>
    internal static bool ExemptPair(string icao, string a, string b)
    {
        static string N(string s) => s.Length > 0 && char.IsDigit(s[0]) && (s.Length < 2 || !char.IsDigit(s[1])) ? "0" + s : s;
        a = N(a); b = N(b);
        return ExemptPairs.TryGetValue(icao, out var ps) && ps.Any(p => (p.lead == a && p.trail == b) || (p.lead == b && p.trail == a));
    }

    /// <summary>Miles on the diagonal behind a leader on the other runway of an exempted pair: 1, its wake left out unless it's a heavy, a super or a 757
    /// (then the full wake distance); NaN: not such a pair, or the weather is low and the normal rule holds.</summary>
    private double ExemptStaggerNm(RunwayEnd a, RunwayEnd b, Flight lead, Flight trail) =>
        !ExemptPair(Apt.Icao, a.Ident, b.Ident) ? double.NaN
        : lead.P.Heavy || lead.Type.StartsWith("B75", StringComparison.OrdinalIgnoreCase) ? Math.Max(1, Cwt.WakeMiles(lead.Wake, trail.Wake)) : 1;
}
