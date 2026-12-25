using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that owns the hostname of the request, and remembers both for the URLs of that request.</summary>
internal sealed class HostnameTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    private static readonly object HostItem = new();

    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (TenantHostname.TryNormalize(context.Request.Host.Value) is not { } hostname || options.NormalizedSharedHosts.Contains(hostname))
            return null;
        return await FindAsync(context, lookup, hostname, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<Tenant?> FindAsync(HttpContext context, TenantLookup lookup, string hostname, CancellationToken cancellationToken)
    {
        var tenant = await lookup.ByHostnameAsync(hostname, cancellationToken).ConfigureAwait(false);
        if (tenant is not null)
            context.Items[HostItem] = (tenant.Id, hostname);
        return tenant;
    }

    /// <summary>Gets the hostname of a request, or of its page on a shared host, that this tenant owns, or null for the request of another tenant.</summary>
    internal static string? HostOf(HttpContext? context, Tenant tenant) =>
        context?.Items[HostItem] is (Guid id, string hostname) && id == tenant.Id ? hostname : null;
}
