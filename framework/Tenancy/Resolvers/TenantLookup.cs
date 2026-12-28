using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>
/// Finds tenants through a short memory of earlier lookups. Requests that need the same tenant at the same time share one query.
/// Unknown names have their own memory, so random hostnames cannot push out the tenants in use.
/// </summary>
internal sealed class TenantLookup(ITenantStore store, TenancyOptions options, TimeProvider time)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, Task<Tenant?>> running = new(StringComparer.Ordinal);
    private readonly ExpiringLookups known = new(options.MaxCacheEntries, options.CacheLifetime, time);
    private readonly ExpiringLookups unknown = new(options.MaxCacheEntries, options.CacheLifetime, time);

    internal int Count
    {
        get
        {
            lock (gate)
                return known.Count + unknown.Count;
        }
    }

    internal Task<Tenant?> ByHostnameAsync(string hostname, CancellationToken cancellationToken) =>
        FindAsync("host:" + hostname, () => store.FindByHostnameAsync(hostname, CancellationToken.None), cancellationToken);

    internal Task<Tenant?> ByCodeAsync(string code, CancellationToken cancellationToken) =>
        FindAsync("code:" + code, () => store.FindByCodeAsync(code, CancellationToken.None), cancellationToken);

    internal Task<Tenant?> ByIdAsync(Guid id, CancellationToken cancellationToken) =>
        FindAsync("id:" + id.ToString("N"), () => store.FindAsync(id, CancellationToken.None), cancellationToken);

    internal Task<Tenant?> ByKeyAsync(string value, TenantKeyPurpose purpose, TenantStore keys, CancellationToken cancellationToken) =>
        FindAsync($"key:{purpose}:{value}", () => keys.FindByKeyAsync(value, purpose, CancellationToken.None), cancellationToken);

    private Task<Tenant?> FindAsync(string key, Func<Task<Tenant?>> find, CancellationToken cancellationToken)
    {
        TaskCompletionSource<Tenant?> source;
        lock (gate)
        {
            if (known.TryGet(key, out var tenant) || unknown.TryGet(key, out tenant))
                return Task.FromResult(tenant);
            if (running.TryGetValue(key, out var shared))
                return shared.WaitAsync(cancellationToken);
            source = new TaskCompletionSource<Tenant?>(TaskCreationOptions.RunContinuationsAsynchronously);
            running[key] = source.Task;
        }

        // The query serves several requests, so it must not join a transaction or a cancellation of the first one.
        _ = DetachedFlow.Run(() => RunAsync(key, find, source));
        return source.Task.WaitAsync(cancellationToken);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Every waiting request receives the exception.")]
    private async Task RunAsync(string key, Func<Task<Tenant?>> find, TaskCompletionSource<Tenant?> source)
    {
        try
        {
            var tenant = await find().ConfigureAwait(false);
            lock (gate)
            {
                running.Remove(key);
                (tenant is null ? unknown : known).Add(key, tenant);
            }

            source.SetResult(tenant);
        }
        catch (Exception error)
        {
            lock (gate)
                running.Remove(key);
            source.SetException(error);
        }
    }
}
