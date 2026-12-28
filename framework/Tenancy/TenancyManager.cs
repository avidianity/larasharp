using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy;

/// <summary>Holds the current tenant of each asynchronous flow and opens a new service scope for every change of tenant.</summary>
internal sealed class TenancyManager(IServiceScopeFactory scopes, IContextRepository context, TenantVisits visits) : ITenancy, IIsolationScope
{
    internal const string LogContextKey = "tenant";

    /// <summary>The visible log context keys that name a request or a trace and never tenant data, so they follow work into another tenant.</summary>
    private static readonly string[] NeutralContextKeys = ["request_id", "trace_id"];
    private static readonly AsyncLocal<Tenant?> Ambient = new();

    public Tenant? Current => Ambient.Value;

    public Tenant Required => Current ?? throw new NoCurrentTenantException();

    string? IIsolationScope.Current => ScopeOf(Current);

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
        var visit = TenantVisits.Current;
        return work => RunAmbientAsync(tenant, keepsContext: tenant?.Id == Current?.Id, async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, visit);
    }

    IDisposable? IIsolationScope.Hold() => TenantVisits.Current?.Hold();

    /// <summary>Sets the tenant for work that opens its own service scope. Another tenant starts with an empty log context.</summary>
    internal Task<T> RunAmbientAsync<T>(Tenant? tenant, Func<Task<T>> action) =>
        RunAmbientAsync(tenant, keepsContext: tenant?.Id == Current?.Id, action);

    /// <summary>Sets the tenant for a job, whose log context the worker has already replaced by the one of its dispatch.</summary>
    internal Task<T> RunJobAsync<T>(Tenant? tenant, Func<Task<T>> action) => RunAmbientAsync(tenant, keepsContext: true, action);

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

    /// <summary>Takes work for a tenant through the gate. Work that an earlier visit started belongs to that visit while it lasts.</summary>
    /// <exception cref="TenantUnavailableException">The gate refused the work.</exception>
    private async Task<T> RunAmbientAsync<T>(Tenant? tenant, bool keepsContext, Func<Task<T>> action, TenantVisit? visit = null)
    {
        if (tenant is null)
            return await EnterAsync(tenant, keepsContext, action).ConfigureAwait(false);
        T result = default!;
        var ran = await visits.TryRunAsync(
            tenant,
            visit ?? TenantVisits.Current,
            async () => result = await EnterAsync(tenant, keepsContext, action).ConfigureAwait(false)).ConfigureAwait(false);
        return ran ? result : throw visits.Refusal(tenant);
    }

    private async Task<T> EnterAsync<T>(Tenant? tenant, bool keepsContext, Func<Task<T>> action)
    {
        var previous = Ambient.Value;
        SetAmbient(tenant);
        try
        {
            using var span = tenant?.Id == previous?.Id ? null : TenancyTelemetry.StartWithoutBaggage();
            return await context.ScopeAsync(() =>
            {
                if (!keepsContext)
                    KeepNeutralContext();
                if (tenant is null)
                    context.Forget(LogContextKey);
                else
                    context.Add(LogContextKey, tenant.Code);
                return action();
            }).ConfigureAwait(false);
        }
        catch (Exception error) when (IsolationFlow.Remember(error, ScopeOf(tenant)))
        {
            throw;
        }
        finally
        {
            SetAmbient(previous);
        }
    }

    private static void SetAmbient(Tenant? tenant)
    {
        Ambient.Value = tenant;
        IsolationFlow.Current = ScopeOf(tenant);
    }

    [return: NotNullIfNotNull(nameof(tenant))]
    internal static string? ScopeOf(Tenant? tenant) => tenant?.Id.ToString("D");

    private void KeepNeutralContext()
    {
        var neutral = context.Only(NeutralContextKeys);
        context.Flush().Add(neutral);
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
