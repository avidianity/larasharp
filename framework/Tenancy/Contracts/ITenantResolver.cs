namespace Larasharp.Framework.Tenancy.Contracts;

/// <summary>Resolves the tenant for an incoming HTTP request.</summary>
public interface ITenantResolver
{
    /// <summary>Returns the resolved tenant, or null when this resolver does not identify one.</summary>
    ValueTask<Tenant?> ResolveAsync(HttpContext context, CancellationToken cancellationToken = default);
}
