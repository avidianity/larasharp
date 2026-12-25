using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that owns the hostname of the page that calls a shared host. Any other origin names no tenant.</summary>
internal sealed class OriginTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default) =>
        options.IsSharedHost(context.Request.Host.Value) && TenantSources.FindOriginHostname(context.Request.Headers) is { } hostname
            ? await HostnameTenantResolver.FindAsync(context, lookup, hostname, cancellationToken).ConfigureAwait(false)
            : null;
}
