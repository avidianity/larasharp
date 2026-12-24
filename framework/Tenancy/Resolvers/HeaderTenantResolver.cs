using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant whose code a trusted proxy wrote in the configured header. A header that names no tenant refuses the request.</summary>
internal sealed class HeaderTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (options.Header is null || !context.Request.Headers.TryGetValue(options.Header, out var values))
            return null;
        if (values.Count != 1 || values.ToString().Contains(',', StringComparison.Ordinal))
            throw HttpException.FromStatus(StatusCodes.Status400BadRequest);
        return values[0] is { } code && Tenant.IsValidCode(code)
            ? await lookup.ByCodeAsync(code, cancellationToken).ConfigureAwait(false) ?? throw HttpException.NotFound()
            : throw HttpException.NotFound();
    }
}
