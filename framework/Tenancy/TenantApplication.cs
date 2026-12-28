using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Resolvers;

namespace Larasharp.Framework.Tenancy;

/// <summary>Gives addresses of the application a hostname of the current tenant, because the configured host finds no tenant.</summary>
internal sealed class TenantApplication(
    TenancyManager tenancy, TenancyOptions options, IHttpContextAccessor requests, IServiceProvider services) : IScopedApplication
{
    /// <summary>The install command also copies the history functions, which the migration of a package can need.</summary>
    internal const string NextStep = "For the tenant migrations, run 'tenant:install' and then 'tenant:migrate'.";

    public string MigrationFolder => "database/tenant/migrations";

    public string MigrationNextStep => NextStep;

    public string MigrateCommand => "tenant:migrate";

    public bool HasHost => tenancy.Current is not { } tenant || HostOf(tenant) is not null;

    public Uri Apply(Uri address, bool isOwn)
    {
        if (tenancy.Current is not { } tenant)
            return address;

        var hostname = HostOf(tenant);
        if (!isOwn && !IsServedHere(address, hostname))
            return address;
        if (hostname is null)
            throw new TenancyException($"Tenant '{tenant.Code}' has no hostname for its URLs. Run 'tenant:hostname {tenant.Code} --add=<hostname>'.");
        return new UriBuilder(address) { Host = hostname }.Uri;
    }

    public Uri ApplyToLink(Uri address, bool isOwn)
    {
        if (tenancy.Current is not { } tenant || options.FirstSharedHost is not { } first)
            return Apply(address, isOwn);

        // A link names its tenant, so the hostname of the page that called a shared host does not matter.
        var shared = options.FindSharedHost(requests.HttpContext?.Request.Host.Value);
        var hostname = shared is null ? HostnameTenantResolver.HostOf(requests.HttpContext, tenant) : null;
        return isOwn || IsServedHere(address, hostname ?? tenant.Hostname)
            ? new UriBuilder(address) { Host = hostname ?? options.FindSharedHost(address.IdnHost) ?? shared ?? first }.Uri
            : address;
    }

    public string? ExplainMissingScope(string command) =>
        tenancy.Current is null ? $"'{command}' works on one tenant. Run 'tenant:run <code> -- {command}'." : null;

    private string? HostOf(Tenant tenant) => HostnameTenantResolver.HostOf(requests.HttpContext, tenant) ?? tenant.Hostname;

    /// <summary>A host that neither the application nor the tenant has is a CDN, a public bucket, or another service.</summary>
    private bool IsServedHere(Uri address, string? hostname) =>
        address.IsLoopback
        || address.IdnHost == hostname
        || options.IsCentralHost(address.IdnHost)
        || options.IsSharedHost(address.IdnHost)
        || string.Equals(address.IdnHost, services.ResolveStore()?.Get<AppOptions>().Url?.IdnHost, StringComparison.Ordinal);
}
