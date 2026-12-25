using Larasharp.Framework.Foundation;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant whose public key is in the path, on a host that all tenants share.</summary>
internal sealed class KeyTenantResolver(TenantStore store, TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!options.IsSharedHost(context.Request.Host.Value) || TenantKey.Read(context) is not var (value, purpose))
            return null;

        var tenant = await lookup.ByKeyAsync(value, purpose, store, cancellationToken).ConfigureAwait(false);
        if (tenant is not null)
            context.Features.Set(new ScopeKey(value));
        return tenant;
    }
}
