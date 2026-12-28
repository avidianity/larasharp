using Larasharp.Framework.Foundation.Contracts;
using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Foundation.Isolation;

/// <summary>Runs work with the services of a new scope, now or detached from its caller.</summary>
public sealed class ScopedWork(IServiceScopeFactory scopes, IIsolationScope isolation)
{
    /// <summary>Runs work with fresh services in the captured isolation scope.</summary>
    public async Task<T> RunAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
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
    /// request, or services. Failures go to <paramref name="onError"/>, and the returned task then still succeeds, unless the handler itself fails.
    /// </summary>
    public Task Start(Func<IServiceProvider, Task> work, Action<Exception> onError)
    {
        var enter = isolation.Capture();
        var hold = isolation.Hold();
        Exception? handlerFailure = null;
        return DetachedFlow.Run(async () =>
        {
            using (hold)
            {
                // A failure of the work is handled inside its isolation scope. The scope itself can also refuse the work.
                await HandleAsync(() => enter(() => HandleAsync(() => RunAsync(work), Report)), Report).ConfigureAwait(false);
            }
        });

        // The handler gets each failure of the work and of its scope, but not a failure of its own.
        void Report(Exception error)
        {
            if (ReferenceEquals(error, handlerFailure))
                ExceptionDispatchInfo.Throw(error);
            try
            {
                onError(error);
            }
            catch (Exception failure)
            {
                handlerFailure = failure;
                throw;
            }
        }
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
