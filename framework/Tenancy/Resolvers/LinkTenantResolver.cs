using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that a link of this application names, on a host that all tenants share.</summary>
internal sealed class LinkTenantResolver(IEnumerable<ILinkScopes> links, TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!options.IsSharedHost(context.Request.Host.Value))
            return null;

        var scope = links.Select(link => link.Find(context.Request)).FirstOrDefault(static found => found is not null);
        return Guid.TryParse(scope, out var id) ? await lookup.ByIdAsync(id, cancellationToken).ConfigureAwait(false) : null;
    }
}
