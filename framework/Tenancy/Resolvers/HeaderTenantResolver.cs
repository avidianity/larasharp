using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant whose code is in the configured header. A header that names no tenant refuses the request.</summary>
internal sealed class HeaderTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!TenantSources.TryReadCode(context.Request.Headers, options.Header, out var code))
            throw HttpException.FromStatus(StatusCodes.Status400BadRequest);
        if (code is null)
            return null;
        return Tenant.IsValidCode(code)
            ? await lookup.ByCodeAsync(code, cancellationToken).ConfigureAwait(false) ?? throw HttpException.NotFound()
            : throw HttpException.NotFound();
    }
}
