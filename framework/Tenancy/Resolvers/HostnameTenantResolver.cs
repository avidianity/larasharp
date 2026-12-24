using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that owns the hostname of the request.</summary>
internal sealed class HostnameTenantResolver(TenantLookup lookup) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default) =>
        TenantHostname.TryNormalize(context.Request.Host.Value) is { } hostname
            ? await lookup.ByHostnameAsync(hostname, cancellationToken).ConfigureAwait(false)
            : null;
}
