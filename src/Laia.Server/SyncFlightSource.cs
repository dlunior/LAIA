using Laia.Server.TrafficCore;

namespace Laia.Server;

/// <summary>A flight source used by several airports stepping at once: one caller at a time.</summary>
public sealed class SyncFlightSource(IFlightSource inner) : IFlightSource
{
    private readonly object _gate = new();
    public AircraftIdentity NewAircraft(string airport, int maxGateSize, Random rng, IReadOnlyCollection<string>? airlines = null)
    { lock (_gate) return inner.NewAircraft(airport, maxGateSize, rng, airlines); }
    public (string callsign, string other) NewFlight(string airport, string airline, bool departure, Random rng, string type = "")
    { lock (_gate) return inner.NewFlight(airport, airline, departure, rng, type); }
}
