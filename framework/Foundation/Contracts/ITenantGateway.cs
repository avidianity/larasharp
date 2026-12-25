namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Reaches a tenant by its code, for packages that do not depend on the tenancy package.</summary>
internal interface ITenantGateway
{
    /// <summary>
    /// Returns the headers that send a request to the tenant, and throws when the tenant does not exist or cannot be reached.
    /// The request keeps the requested host only when that host serves all tenants.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> FindHeadersAsync(string code, string? requestedHost, CancellationToken cancellationToken);

    /// <summary>Runs an action inside the tenant with a new service scope, and throws when the tenant does not exist or is not active.</summary>
    Task<T> RunAsync<T>(string code, Func<IServiceProvider, Task<T>> action, CancellationToken cancellationToken);
}
