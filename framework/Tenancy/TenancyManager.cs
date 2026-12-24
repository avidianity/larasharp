using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>Holds the current tenant of each asynchronous flow and opens a new service scope for every change of tenant.</summary>
internal sealed class TenancyManager(IServiceScopeFactory scopes, IContextRepository context) : ITenancy, IIsolationScope
{
    internal const string LogContextKey = "tenant";
    private static readonly AsyncLocal<Tenant?> Ambient = new();

    public Tenant? Current => Ambient.Value;

    public Tenant Required => Current ?? throw new NoCurrentTenantException();

    string? IIsolationScope.Current => Current?.Id.ToString("D");

    public Task RunAsync(Tenant tenant, Func<IServiceProvider, Task> action)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return RunInNewScopeAsync(tenant, WithResult(action));
    }

    public Task<T> RunAsync<T>(Tenant tenant, Func<IServiceProvider, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return RunInNewScopeAsync(tenant, action);
    }

    public Task RunCentralAsync(Func<IServiceProvider, Task> action) => RunInNewScopeAsync(null, WithResult(action));

    public Task<T> RunCentralAsync<T>(Func<IServiceProvider, Task<T>> action) => RunInNewScopeAsync(null, action);

    Func<Func<Task>, Task> IIsolationScope.Capture()
    {
        var tenant = Current;
        return work => RunAmbientAsync(tenant, async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        });
    }

    /// <summary>Sets the tenant for work that opens its own service scope.</summary>
    internal async Task<T> RunAmbientAsync<T>(Tenant? tenant, Func<Task<T>> action)
    {
        var previous = Ambient.Value;
        Ambient.Value = tenant;
        try
        {
            return await context.ScopeAsync(() =>
            {
                if (tenant is null)
                    context.Forget(LogContextKey);
                else
                    context.Add(LogContextKey, tenant.Code);
                return action();
            }).ConfigureAwait(false);
        }
        finally
        {
            Ambient.Value = previous;
        }
    }

    /// <summary>Adds the tenant to the logs of a host that started inside a tenant, because each host has its own log context.</summary>
    internal Task AddToLogsAsync(Func<Task> action) =>
        Current is { } tenant && !context.Has(LogContextKey)
            ? context.ScopeAsync(action, new Dictionary<string, object?>(StringComparer.Ordinal) { [LogContextKey] = tenant.Code })
            : action();

    /// <summary>Adds the tenant to the logs that a request writes outside of the tenant's own scope.</summary>
    internal void AddToLogs(Tenant tenant) => context.Add(LogContextKey, tenant.Code);

    private static Func<IServiceProvider, Task<bool>> WithResult(Func<IServiceProvider, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return async services =>
        {
            await action(services).ConfigureAwait(false);
            return true;
        };
    }

    private Task<T> RunInNewScopeAsync<T>(Tenant? tenant, Func<IServiceProvider, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return RunAmbientAsync(tenant, async () =>
        {
            var scope = scopes.CreateAsyncScope();
            await using var lifetime = scope.ConfigureAwait(false);
            var services = scope.ServiceProvider;
            T result = default!;
            await services.GetRequiredService<Func<IServiceProvider, Func<Task>, Task>>()(services, async () =>
            {
                result = await action(services).ConfigureAwait(false);
            }).ConfigureAwait(false);
            return result;
        });
    }
}
