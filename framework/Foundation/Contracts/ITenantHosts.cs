namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Finds the hostname that selects a tenant, for packages that do not depend on the tenancy package.</summary>
internal interface ITenantHosts
{
    /// <summary>Returns the first hostname of the tenant, and throws when the tenant does not exist or has none.</summary>
    Task<string> FindAsync(string code, CancellationToken cancellationToken);
}
