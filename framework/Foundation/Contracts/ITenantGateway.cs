namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Reaches a tenant by its code, for packages that do not depend on the tenancy package.</summary>
internal interface ITenantGateway
{
    /// <summary>Returns the first hostname of the tenant, and throws when the tenant does not exist or has none.</summary>
    Task<string> FindHostAsync(string code, CancellationToken cancellationToken);

    /// <summary>Runs an action inside the tenant with a new service scope, and throws when the tenant does not exist or is not active.</summary>
    Task<T> RunAsync<T>(string code, Func<IServiceProvider, Task<T>> action, CancellationToken cancellationToken);
}
