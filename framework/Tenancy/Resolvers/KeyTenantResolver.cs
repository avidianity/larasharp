using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>
/// Finds the tenant whose public key is in the path, on a host that all tenants share.
/// A key that finds no tenant refuses the request, whatever another source says.
/// </summary>
internal sealed class KeyTenantResolver(TenantStore store, TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!options.IsSharedHost(context.Request.Host.Value) || TenantKey.Read(context.Request.Path) is not { Length: > 0 } keys)
            return null;

        var purpose = TenantKey.PurposeOf(context.GetEndpoint());
        if (keys is not [var key] || await lookup.ByKeyAsync(key, purpose, store, cancellationToken).ConfigureAwait(false) is not { } tenant)
            throw HttpException.NotFound();
        context.Features.Set(new ScopeKey(key));
        return tenant;
    }
}
