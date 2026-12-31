using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Finds the tenant that owns the hostname of the request, and remembers both for the URLs of that request.</summary>
internal sealed class HostnameTenantResolver(TenantLookup lookup, TenancyOptions options) : ITenantResolver
{
    private static readonly object HostItem = new();

    public async ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        if (TenantHostname.TryNormalize(context.Request.Host.Value) is not { } hostname
            || options.IsReservedHost(hostname)
            || await lookup.ByHostnameAsync(hostname, cancellationToken).ConfigureAwait(false) is not { } tenant)
            return null;
        Remember(context, tenant, hostname);
        return tenant;
    }

    internal static void Remember(HttpContext context, Tenant tenant, string hostname) => context.Items[HostItem] = (tenant.Id, hostname);

    /// <summary>Returns whether a tenant owns the hostname of the request, or of its page on a shared host.</summary>
    internal static bool HasOwner(HttpContext context) => context.Items.ContainsKey(HostItem);

    /// <summary>Gets the hostname of a request, or of its page on a shared host, that this tenant owns, or null for the request of another tenant.</summary>
    internal static string? HostOf(HttpContext? context, Tenant tenant) =>
        context?.Items[HostItem] is (Guid id, string hostname) && id == tenant.Id ? hostname : null;
}
