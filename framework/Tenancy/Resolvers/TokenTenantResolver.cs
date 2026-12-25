using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that issued the bearer token of a request to a shared host. A token that is not valid names no tenant.</summary>
internal sealed class TokenTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!options.IsSharedHost(context.Request.Host.Value) || TenantSources.FindBearerToken(context.Request.Headers) is not { } token)
            return null;
        foreach (var reader in context.RequestServices.GetServices<IScopeTokenReader>())
        {
            if (reader.FindScope(token) is { } scope && Guid.TryParseExact(scope, "D", out var id))
                return await lookup.ByIdAsync(id, cancellationToken).ConfigureAwait(false) ?? throw HttpException.NotFound();
        }

        return null;
    }
}
