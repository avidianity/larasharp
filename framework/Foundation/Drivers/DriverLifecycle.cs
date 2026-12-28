using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Foundation.Contracts;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Foundation.Drivers;

/// <summary>Coordinates initialization and disposal of shared drivers.</summary>
public sealed class DriverLifecycle
{
    private static readonly ConditionalWeakTable<IInitializable, DriverLifecycle> Drivers = new();
    private readonly Lock gate = new();
    private Task? setup;

    private DriverLifecycle()
    {
    }

    /// <summary>Shares one initialization attempt among concurrent callers.</summary>
    public static Task InitializeAsync(object driver, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(driver);
        return driver is IInitializable initializable
            ? Drivers.GetValue(initializable, static _ => new DriverLifecycle()).StartAsync(initializable, token)
            : Task.CompletedTask;
    }

    /// <summary>Disposes all resources before reporting failures.</summary>
    public static async ValueTask DisposeAllAsync(IEnumerable<IAsyncDisposable> resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        List<Exception>? errors = null;
        foreach (var resource in resources)
        {
            try
            {
                await resource.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                (errors ??= []).Add(exception);
            }
        }
        if (errors is { Count: 1 })
            ExceptionDispatchInfo.Throw(errors[0]);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }

    private Task StartAsync(IInitializable driver, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task current;
        TaskCompletionSource? started = null;
        lock (gate)
        {
            if (setup is null or { IsCanceled: true } or { IsFaulted: true })
            {
                started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var ready = started.Task;
                // Every caller shares the setup, so it must not keep the transaction or the tenant of the first one.
                setup = DetachedFlow.Run(() => RunAsync(driver, ready));
                _ = setup.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            current = setup;
        }

        started?.SetResult();
        return current.WaitAsync(token);
    }

    private async Task RunAsync(IInitializable driver, Task started)
    {
        await started.ConfigureAwait(false);
        try
        {
            await driver.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            lock (gate)
            {
                setup = null;
            }

            throw;
        }
    }
}
