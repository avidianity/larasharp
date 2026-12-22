using Larasharp.Framework.Foundation.Contracts;
using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Foundation;

internal sealed class ProviderStartup(
    IServiceProvider services,
    IReadOnlyList<IServiceProviderModule> providers,
    IReadOnlyList<Func<IServiceProvider, CancellationToken, Task>> booting,
    IReadOnlyList<Func<IServiceProvider, CancellationToken, Task>> booted)
    : IHostedLifecycleService
{
    private readonly List<IServiceProviderModule> bootedProviders = [];

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var callback in booting)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await callback(services, cancellationToken).ConfigureAwait(false);
            }

            foreach (var provider in providers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await provider.BootAsync(services, cancellationToken).ConfigureAwait(false);
                bootedProviders.Add(provider);
            }

            foreach (var provider in bootedProviders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await provider.BootedAsync(services, cancellationToken).ConfigureAwait(false);
            }

            foreach (var callback in booted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await callback(services, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await RollbackBootedProvidersAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task RollbackBootedProvidersAsync()
    {
        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Preserve the original boot failure after attempting best-effort reverse shutdown.
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (bootedProviders.Count == 0)
            return;

        var snapshot = bootedProviders.ToArray();
        bootedProviders.Clear();
        List<Exception>? errors = null;

        for (var i = snapshot.Length - 1; i >= 0; i--)
        {
            try
            {
                await snapshot[i].StopAsync(services, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                (errors ??= []).Add(error);
            }
        }

        if (errors is [var single])
            ExceptionDispatchInfo.Throw(single);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
