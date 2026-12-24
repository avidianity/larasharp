namespace Larasharp.Framework.Testing.Leaks;

/// <summary>Compares the store uses of two tenants.</summary>
internal static class LeakReport
{
    public static IEnumerable<LeakFinding> Compare(LeakRun first, LeakRun second) =>
    [
        .. Foreign(first, second),
        .. Foreign(second, first),
        .. Shared(first, second),
        .. Marked(second, first),
    ];

    public static LeakFinding Marked(string store, string key, TenantProbe reader, TenantProbe owner) =>
        new(key, $"{store} '{key}' of tenant '{reader.Code}' contains the marker of tenant '{owner.Code}'");

    /// <summary>Finds values of another tenant, and jobs and broadcasts that lost their tenant.</summary>
    private static IEnumerable<LeakFinding> Foreign(LeakRun worker, LeakRun other)
    {
        foreach (var access in worker.Accesses)
        {
            if (access.Scope is null && access.NeedsTenant)
                yield return new(access.Key, $"{access.Store} '{access.Key}': tenant '{worker.Tenant.Code}' used it without a tenant, so it is not separate from tenant '{other.Tenant.Code}'");
            else if (access.Scope is not null && access.Scope != worker.Scope)
                yield return new(access.Key, $"{access.Store} '{access.Key}': tenant '{worker.Tenant.Code}' {Verb(access)} the one of {(access.Scope == other.Scope ? $"tenant '{other.Tenant.Code}'" : "a third tenant")}");
        }
    }

    /// <summary>Finds values without a tenant that one tenant wrote and the other one used.</summary>
    private static IEnumerable<LeakFinding> Shared(LeakRun first, LeakRun second) =>
        from mine in first.Accesses
        where mine.Scope is null && !mine.NeedsTenant
        join theirs in second.Accesses on (mine.Store, mine.Location) equals (theirs.Store, theirs.Location)
        where mine.IsWrite || theirs.IsWrite
        select new LeakFinding(mine.Key, $"{mine.Store} '{mine.Key}' has no tenant: tenant '{first.Tenant.Code}' {Verb(mine)} it and tenant '{second.Tenant.Code}' {Verb(theirs)} it");

    private static IEnumerable<LeakFinding> Marked(LeakRun reader, LeakRun owner) =>
        reader.Accesses.Where(access => access.Content.Contains(owner.Tenant.Marker, StringComparison.Ordinal))
            .Select(access => Marked(access.Store, access.Key, reader.Tenant, owner.Tenant));

    private static string Verb(LeakAccess access) => access.IsWrite ? "wrote" : "read";
}
