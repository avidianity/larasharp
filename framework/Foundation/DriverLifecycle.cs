using Larasharp.Framework.Foundation.Contracts;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Foundation;

internal sealed class DriverLifecycle
{
    private static readonly ConditionalWeakTable<IInitializable, DriverLifecycle> Drivers = new();
    private readonly Lock gate = new();
    private Task? setup;

    internal static Task InitializeAsync(object driver, CancellationToken token) =>
        driver is IInitializable initializable
            ? Drivers.GetOrCreateValue(initializable).StartAsync(initializable, token)
            : Task.CompletedTask;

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
                setup = RunAsync(driver, started.Task);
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
