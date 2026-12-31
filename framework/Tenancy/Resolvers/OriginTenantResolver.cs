using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that owns the hostname of the page that calls a shared host. The origin of a closed tenant looks like an unknown one.</summary>
internal sealed class OriginTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!options.IsSharedHost(context.Request.Host.Value)
            || TenantSources.FindOriginHostname(context.Request.Headers) is not { } hostname
            || options.IsReservedHost(hostname)
            || await lookup.ByHostnameAsync(hostname, cancellationToken).ConfigureAwait(false) is not { Status: not TenantStatus.Closed } tenant)
            return null;
        HostnameTenantResolver.Remember(context, tenant, hostname);
        return tenant;
    }
}
