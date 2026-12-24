using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Contracts;

/// <summary>Reads the current tenant, and runs work inside another tenant or outside of every tenant.</summary>
public interface ITenancy
{
    /// <summary>Gets the current tenant, or null without one.</summary>
    Tenant? Current { get; }

    /// <summary>Gets the current tenant.</summary>
    /// <exception cref="NoCurrentTenantException">There is no current tenant.</exception>
    Tenant Required { get; }

    /// <summary>Runs an action inside a tenant, in a new service scope, and restores the previous tenant afterwards.</summary>
    Task RunAsync(Tenant tenant, Func<IServiceProvider, Task> action);

    /// <summary>Runs a function inside a tenant, in a new service scope, and restores the previous tenant afterwards.</summary>
    Task<T> RunAsync<T>(Tenant tenant, Func<IServiceProvider, Task<T>> action);

    /// <summary>Runs an action without a tenant, in a new service scope, and restores the previous tenant afterwards.</summary>
    Task RunCentralAsync(Func<IServiceProvider, Task> action);

    /// <summary>Runs a function without a tenant, in a new service scope, and restores the previous tenant afterwards.</summary>
    Task<T> RunCentralAsync<T>(Func<IServiceProvider, Task<T>> action);
}
