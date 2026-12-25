using Larasharp.Framework.Tenancy.Cells;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>Holds the last routes, and knows how long the router may use them without the central database.</summary>
internal sealed class RouteTable(TimeProvider time)
{
    private volatile Reading? last;
    private volatile bool isStopping;

    /// <summary>Gets the last routes, also when they are too old, or null before the first ones.</summary>
    internal RouteMap? Last => last?.Map;

    /// <summary>Gets the routes for a request, or null when the router must refuse it.</summary>
    internal RouteMap? Current => last is { StartedAt: { } startedAt } reading && time.GetElapsedTime(startedAt) < CellGate.Lease ? reading.Map : null;

    /// <summary>Gets a value indicating whether the process got the signal to stop. It still routes requests.</summary>
    internal bool IsStopping => isStopping;

    /// <summary>Gets a value indicating whether a load balancer may send requests.</summary>
    internal bool IsReady => !isStopping && Current is not null;

    /// <summary>Uses new routes for every request that comes from now on. The time that the router may use them stays the same.</summary>
    internal void Replace(RouteMap map) => last = new Reading(map, last?.StartedAt);

    /// <summary>Lets the router use its routes for the next 15 seconds, after the central database has its report.</summary>
    /// <param name="startedAt">The time before the routes were read, because they can be that old.</param>
    internal void Renew(long startedAt) => last = last! with { StartedAt = startedAt };

    internal void Stop() => isStopping = true;

    private sealed record Reading(RouteMap Map, long? StartedAt);
}
