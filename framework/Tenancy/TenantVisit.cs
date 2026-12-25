namespace Larasharp.Framework.Tenancy;

/// <summary>One piece of work in a tenant with everything that it starts. The gate counts it until its last part ends.</summary>
/// <param name="tenant">The tenant that the gate admitted.</param>
/// <param name="entry">The entry in the gate.</param>
/// <param name="outer">The visit that the work was in before, or null.</param>
internal sealed class TenantVisit(Tenant tenant, IDisposable entry, TenantVisit? outer)
{
    private readonly Lock gate = new();
    private int parts = 1;

    internal TenantVisit? Outer { get; } = outer;

    internal bool IsOf(Tenant other) => tenant.Id == other.Id && tenant.DatabaseName == other.DatabaseName;

    /// <summary>Adds a part, unless the visit is already over.</summary>
    internal bool TryJoin()
    {
        lock (gate)
        {
            if (parts == 0)
                return false;
            parts++;
            return true;
        }
    }

    /// <summary>Adds a part that lasts until the result is disposed. The result is null when the visit is already over.</summary>
    internal IDisposable? Hold() => TryJoin() ? new Part(this) : null;

    internal void Leave()
    {
        lock (gate)
        {
            if (--parts > 0)
                return;
        }

        entry.Dispose();
    }

    private sealed class Part(TenantVisit visit) : IDisposable
    {
        private TenantVisit? visit = visit;

        public void Dispose() => Interlocked.Exchange(ref visit, null)?.Leave();
    }
}
