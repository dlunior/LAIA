using Laia.Common.SimConnect;
using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>
/// Release D: the pilots flying in LAIA World (the roster, see <see cref="PilotRoster"/>), with each pilot's own SimBrief
/// plan loaded here.
/// </summary>
public sealed class Pilots
{
    private readonly PilotRoster _r = new();
    /// <summary>Each pilot's whole SimBrief plan (Release D2b: their seat flies by it — STAR, gates, destination).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FlightPlan> _plans = new();
    public FlightPlan? PlanOf(Pilot p) => _plans.TryGetValue(p.Id, out var fp) ? fp : null;

    public Pilots(FrequencyDb freqs, ILogger<Pilots> log)
    {
        _r.Log = s => log.LogInformation("{line}", s);
        _r.FetchPlan = (p, user) => _ = Task.Run(async () =>
        {
            try
            {
                var (plan, status) = await SimBriefService.FetchAsync(user, freqs);
                p.PlanStatus = status;
                if (plan is not null) _plans[p.Id] = plan;
                if (plan is not null) _r.PlanLoaded(p, plan.Callsign, plan.Origin, plan.Destination, plan.Aircraft);
            }
            catch (Exception ex) { p.PlanStatus = "Couldn't load SimBrief plan: " + ex.Message; }
        });
    }

    public Pilot Seen(AircraftState st, string? address) => _r.Seen(st, address);
    public List<Pilot> Live() => _r.Live();
    public Pilot? Driver() => _r.Driver();
    public List<TrafficAircraft> DrawFor(Pilot me) => _r.DrawFor(me);
    public List<object> MapList() => _r.MapList();
    public static string Name(Pilot p) => PilotRoster.Name(p);
}
