using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>Runs work with the services of a new scope, now or detached from its caller.</summary>
internal sealed class ScopedWork(IServiceScopeFactory scopes, IIsolationScope isolation)
{
    internal async Task<T> RunAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        var scope = scopes.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var services = scope.ServiceProvider;
        if (services.GetService<Func<IServiceProvider, Func<Task>, Task>>() is not { } bind)
            return await work(services).ConfigureAwait(false);
        T result = default!;
        await bind(services, async () => result = await work(services).ConfigureAwait(false)).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Starts work that outlives its caller. It keeps the isolation scope of the caller, but not its transaction,
    /// request, or services. Failures go to <paramref name="onError"/>, and the returned task then still succeeds.
    /// </summary>
    internal Task Start(Func<IServiceProvider, Task> work, Action<Exception> onError)
    {
        var enter = isolation.Capture();
        var hold = isolation.Hold();
        return DetachedFlow.Run(async () =>
        {
            using (hold)
            {
                // A failure of the work is handled inside its isolation scope. The scope itself can also refuse the work.
                await HandleAsync(() => enter(() => HandleAsync(() => RunAsync(work), onError)), onError).ConfigureAwait(false);
            }
        });
    }

    private Task<bool> RunAsync(Func<IServiceProvider, Task> work) => RunAsync(async services =>
    {
        await work(services).ConfigureAwait(false);
        return true;
    });

    private static async Task HandleAsync(Func<Task> work, Action<Exception> onError)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            onError(error);
        }
    }
}
