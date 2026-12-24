using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Resolvers;

namespace Larasharp.Framework.Tenancy;

/// <summary>Gives addresses of the application a hostname of the current tenant, because the configured host finds no tenant.</summary>
internal sealed class TenantApplication(
    TenancyManager tenancy, TenancyOptions options, IHttpContextAccessor requests, ApplicationOptions? application = null) : IScopedApplication
{
    public string MigrationFolder => "database/tenant/migrations";

    public string MigrateCommand => "tenant:migrate";

    public Uri Apply(Uri address, bool isOwn)
    {
        if (tenancy.Current is not { } tenant)
            return address;

        var hostname = HostnameTenantResolver.HostOf(requests.HttpContext, tenant) ?? tenant.Hostname;
        if (!isOwn && !IsServedHere(address, hostname))
            return address;
        if (hostname is null)
            throw new TenancyException($"Tenant '{tenant.Code}' has no hostname for its URLs. Run 'tenant:hostname {tenant.Code} --add=<hostname>'.");
        return new UriBuilder(address) { Host = hostname }.Uri;
    }

    public string? ExplainMissingScope(string command) =>
        tenancy.Current is null ? $"'{command}' works on one tenant. Run 'tenant:run <code> -- {command}'." : null;

    /// <summary>A host that neither the application nor the tenant has is a CDN, a public bucket, or another service.</summary>
    private bool IsServedHere(Uri address, string? hostname) =>
        address.IsLoopback
        || address.IdnHost == hostname
        || options.NormalizedCentralHosts.Contains(address.IdnHost)
        || string.Equals(address.IdnHost, application?.App.Url?.IdnHost, StringComparison.Ordinal);
}
