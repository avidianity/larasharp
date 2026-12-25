using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Gives hostnames to tenants. A hostname belongs to one tenant, to the central routes, or to all tenants.</summary>
internal sealed class TenantHostnames(TenantStore store, TenancyOptions options)
{
    /// <summary>Returns the stored form of a hostname that this tenant may have.</summary>
    internal async Task<string> CheckAsync(string code, string value, CancellationToken cancellationToken)
    {
        var hostname = Normalize(value);
        if (options.NormalizedCentralHosts.Contains(hostname))
            throw new TenancyException($"'{hostname}' is a central host in TENANCY_CENTRAL_HOSTS.");
        if (options.NormalizedSharedHosts.Contains(hostname))
            throw new TenancyException($"'{hostname}' serves all tenants, because it is in TENANCY_SHARED_HOSTS.");
        var owner = await store.FindByHostnameAsync(hostname, cancellationToken).ConfigureAwait(false);
        return owner is null || owner.Code == code ? hostname : throw Taken(hostname, owner);
    }

    internal async Task<string> AddAsync(Tenant tenant, string value, CancellationToken cancellationToken)
    {
        var hostname = await CheckAsync(tenant.Code, value, cancellationToken).ConfigureAwait(false);
        var owner = await store.AddHostnameAsync(tenant, hostname, cancellationToken).ConfigureAwait(false);
        return owner?.Id == tenant.Id ? hostname : throw Taken(hostname, owner);
    }

    internal async Task<string> RemoveAsync(Tenant tenant, string value, CancellationToken cancellationToken)
    {
        var hostname = Normalize(value);
        return await store.RemoveHostnameAsync(tenant, hostname, cancellationToken).ConfigureAwait(false)
            ? hostname
            : throw new TenancyException($"Tenant '{tenant.Code}' does not have the hostname '{hostname}'.");
    }

    private static string Normalize(string value) =>
        TenantHostname.TryNormalize(value) ?? throw new TenancyException($"'{value}' is not a valid hostname.");

    private static TenancyException Taken(string hostname, Tenant? owner) =>
        new($"The hostname '{hostname}' already belongs to tenant '{owner?.Code}'.");
}
