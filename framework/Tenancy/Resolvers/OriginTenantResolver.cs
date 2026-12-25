using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that owns the hostname of the page that calls a shared host. Any other origin names no tenant.</summary>
internal sealed class OriginTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!options.IsSharedHost(context.Request.Host.Value)
            || TenantSources.FindOriginHostname(context.Request.Headers) is not { } hostname
            || await lookup.ByHostnameAsync(hostname, cancellationToken).ConfigureAwait(false) is not { } tenant)
            return null;
        HostnameTenantResolver.Remember(context, tenant, hostname);
        return tenant;
    }
}
