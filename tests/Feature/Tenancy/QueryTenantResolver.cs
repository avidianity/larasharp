using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Feature.Tenancy;

internal sealed class QueryTenantResolver(ITenantStore store) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default) =>
        context.Request.Query["tenant"].ToString() is { Length: > 0 } code
            ? await store.FindByCodeAsync(code, cancellationToken).ConfigureAwait(false)
            : null;
}
