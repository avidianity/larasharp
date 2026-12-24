using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Resolvers;

namespace Larasharp.Framework.Tenancy;

/// <summary>Links the files of a tenant to a hostname of that tenant, because the host in <c>FILESYSTEM_URL</c> finds no tenant.</summary>
internal sealed class TenantFileUrlHost(
    TenancyManager tenancy, TenancyOptions options, IHttpContextAccessor requests, ApplicationOptions? application = null) : IFileUrlHost
{
    public Uri Apply(Uri origin, bool signed)
    {
        if (tenancy.Current is not { } tenant)
            return origin;
        var hostname = HostnameTenantResolver.HostOf(requests.HttpContext, tenant) ?? tenant.Hostname;
        if (!signed && !IsServedHere(origin, hostname))
            return origin;
        if (hostname is null)
            throw new TenancyException($"Tenant '{tenant.Code}' has no hostname for its file URLs. Run 'tenant:hostname {tenant.Code} --add=<hostname>'.");
        return new UriBuilder(origin) { Host = hostname }.Uri;
    }

    /// <summary>A host that neither the application nor the tenant has is a CDN or a public bucket.</summary>
    private bool IsServedHere(Uri origin, string? hostname) =>
        origin.IsLoopback
        || origin.IdnHost == hostname
        || options.NormalizedCentralHosts.Contains(origin.IdnHost)
        || string.Equals(origin.IdnHost, application?.App.Url?.IdnHost, StringComparison.Ordinal);
}
