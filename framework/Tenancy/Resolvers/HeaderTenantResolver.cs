using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant whose code is in the configured header. A header that names no tenant refuses the request.</summary>
/// <remarks>
/// An application with shared hosts ignores the header on a host that is neither shared nor owned by a tenant,
/// because only a shared host keeps the answers and the cookies of its tenants apart.
/// </remarks>
internal sealed class HeaderTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (options.SharedHosts.Count > 0 && !options.IsSharedHost(context.Request.Host.Value) && !HostnameTenantResolver.HasOwner(context))
            return null;
        if (!TenantSources.TryReadCode(context.Request.Headers, options.Header, out var code))
            throw HttpException.FromStatus(StatusCodes.Status400BadRequest);
        if (code is null)
            return null;
        return Tenant.IsValidCode(code)
            ? await lookup.ByCodeAsync(code, cancellationToken).ConfigureAwait(false) ?? throw HttpException.NotFound()
            : throw HttpException.NotFound();
    }
}
