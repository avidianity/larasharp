using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy;

/// <summary>
/// Admits work only for assigned tenants. The assignments and the count of running work change under one lock,
/// so work either is in the count that <see cref="Replace"/> returns, or it meets the new assignments.
/// </summary>
internal sealed class AssignedTenantGate : ITenantGate
{
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, int> running = [];
    private IReadOnlyDictionary<Guid, TenantAssignment> assignments = new Dictionary<Guid, TenantAssignment>();

    /// <summary>Gets the tenants that have running work.</summary>
    internal IReadOnlyCollection<Guid> Busy
    {
        get
        {
            lock (gate)
                return [.. running.Keys];
        }
    }

    /// <summary>Replaces all assignments, and returns the tenants whose work started before that and still runs.</summary>
    internal IReadOnlyCollection<Guid> Replace(IReadOnlyDictionary<Guid, TenantAssignment> current)
    {
        lock (gate)
        {
            assignments = current;
            return [.. running.Keys];
        }
    }

    public TenantAccess Check(Tenant tenant)
    {
        lock (gate)
            return AccessOf(tenant.Id, tenant.DatabaseName);
    }

    /// <summary>Tells whether new work for a tenant may use this database.</summary>
    internal bool Admits(Guid tenant, string database)
    {
        lock (gate)
            return AccessOf(tenant, database) == TenantAccess.Open;
    }

    public IDisposable? TryEnter(Tenant tenant)
    {
        lock (gate)
        {
            if (AccessOf(tenant.Id, tenant.DatabaseName) != TenantAccess.Open)
                return null;
            running[tenant.Id] = running.GetValueOrDefault(tenant.Id) + 1;
            return new Entry(this, tenant.Id);
        }
    }

    /// <summary>A tenant with another database name was read before a move, so its work waits until it is read again.</summary>
    private TenantAccess AccessOf(Guid tenant, string database)
    {
        if (!assignments.TryGetValue(tenant, out var assignment))
            return TenantAccess.Elsewhere;
        return assignment.IsHeld || assignment.DatabaseName != database ? TenantAccess.Held : TenantAccess.Open;
    }

    private void Leave(Guid tenant)
    {
        lock (gate)
        {
            if (--running[tenant] == 0)
                running.Remove(tenant);
        }
    }

    private sealed class Entry(AssignedTenantGate owner, Guid tenant) : IDisposable
    {
        private AssignedTenantGate? owner = owner;

        public void Dispose() => Interlocked.Exchange(ref owner, null)?.Leave(tenant);
    }
}
