using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Admits work for the tenants of the cell. Until the process has read them, it refuses to guess.
/// Each answer of the central database allows new work for a short time, so a process that lost the database stops before others treat it as gone.
/// </summary>
internal sealed class CellGate(TimeProvider time) : ITenantGate
{
    /// <summary>
    /// How long one heartbeat allows new work. The time starts before the heartbeat is sent, and the database writes its own time later.
    /// So the process always stops before the database shows this much silence. Others must wait longer than this.
    /// </summary>
    internal static readonly TimeSpan Lease = TimeSpan.FromSeconds(15);

    private readonly AssignedTenantGate assigned = new();
    private readonly Lock change = new();
    private IReadOnlyDictionary<Guid, TenantAssignment> tenants = new Dictionary<Guid, TenantAssignment>();
    private Tenant? prepared;
    private long confirmedAt = time.GetTimestamp();
    private TenancyException? problem = new(
        "The cell has not read its tenants yet. Register CellsTenancyServiceProvider directly after TenancyServiceProvider, and start work for tenants after that.");

    /// <summary>Gets the tenants that have running work.</summary>
    internal IReadOnlyCollection<Guid> Busy => assigned.Busy;

    /// <summary>Tells whether the cell serves a tenant with this database, also while the lease is over.</summary>
    internal bool Serves(Guid tenant, string database) => assigned.Admits(tenant, database);

    private bool HasLease => time.GetElapsedTime(Volatile.Read(ref confirmedAt)) < Lease;

    /// <summary>Allows new work again, because the central database confirmed the tenants after this moment.</summary>
    internal void Renew(long startedAt) => Volatile.Write(ref confirmedAt, startedAt);

    /// <summary>Uses these tenants from now on. Only this ends a failure, because only a successful start reads the tenants.</summary>
    internal void Replace(IReadOnlyDictionary<Guid, TenantAssignment> current)
    {
        lock (change)
        {
            tenants = current;
            Apply();
            Volatile.Write(ref problem, null);
        }
    }

    /// <summary>Admits a tenant that a move brings to this cell, only in this process and only with its new database.</summary>
    internal void Prepare(Tenant tenant)
    {
        lock (change)
        {
            prepared = tenant;
            Apply();
        }
    }

    /// <summary>Refuses all new work, and returns the tenants whose work still runs.</summary>
    internal IReadOnlyCollection<Guid> Close()
    {
        lock (change)
        {
            prepared = null;
            return assigned.Replace(new Dictionary<Guid, TenantAssignment>());
        }
    }

    /// <summary>Makes every work for a tenant fail with this explanation.</summary>
    internal void Fail(TenancyException reason) => Volatile.Write(ref problem, reason);

    public TenantAccess Check(Tenant tenant)
    {
        ThrowIfUnknown();
        var access = assigned.Check(tenant);
        return access == TenantAccess.Open && !HasLease ? TenantAccess.Held : access;
    }

    public IDisposable? TryEnter(Tenant tenant)
    {
        ThrowIfUnknown();
        // The order matters: a process that is slow between these two steps must not start with an old answer.
        var entry = assigned.TryEnter(tenant);
        if (HasLease)
            return entry;
        entry?.Dispose();
        return null;
    }

    private void Apply() => assigned.Replace(prepared is { } tenant
        ? new Dictionary<Guid, TenantAssignment>(tenants) { [tenant.Id] = new(tenant.DatabaseName, IsHeld: false) }
        : tenants);

    private void ThrowIfUnknown()
    {
        if (Volatile.Read(ref problem) is { } reason)
            throw new TenancyException(reason.Message, reason);
    }
}
