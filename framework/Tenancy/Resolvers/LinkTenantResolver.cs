using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>
/// Finds the tenant that a link of this application names, on a host that all tenants share.
/// A link that finds no tenant refuses the request, whatever another source says.
/// </summary>
internal sealed class LinkTenantResolver(IEnumerable<ILinkScopes> links, TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        // A preflight reads no file, and the shared host explains why it should not come here.
        if (!options.IsSharedHost(context.Request.Host.Value) || TenantSources.IsPreflight(context.Request))
            return null;

        foreach (var link in links)
        {
            if (!link.TryFind(context.Request, out var scope))
                continue;
            return Guid.TryParse(scope, out var id) && await lookup.ByIdAsync(id, cancellationToken).ConfigureAwait(false) is { } tenant
                ? tenant
                : throw HttpException.NotFound();
        }

        return null;
    }
}
