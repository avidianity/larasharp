namespace Larasharp.Tests.Support.Core;

internal static class ConcurrencyHarness
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    internal static Task<T[]> RunContendedAsync<T>(
        int concurrency,
        Func<int, Task<T>> action,
        CancellationToken cancellationToken = default) =>
        RunContendedAsync(concurrency, action, DefaultTimeout, cancellationToken);

    internal static async Task<T[]> RunContendedAsync<T>(
        int concurrency,
        Func<int, Task<T>> action,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        var token = linked.Token;

        var ready = 0;
        var allReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = new Task<T>[concurrency];

        for (var i = 0; i < concurrency; i++)
        {
            var index = i;
            tasks[i] = Task.Run(async () =>
            {
                if (Interlocked.Increment(ref ready) == concurrency)
                    allReady.TrySetResult();
                await release.Task.WaitAsync(token).ConfigureAwait(false);
                return await action(index).ConfigureAwait(false);
            }, token);
        }

        try
        {
            await allReady.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            release.TrySetResult();
        }

        return await Task.WhenAll(tasks).WaitAsync(token).ConfigureAwait(false);
    }

    internal static Task RunContendedAsync(
        int concurrency,
        Func<int, Task> action,
        CancellationToken cancellationToken = default) =>
        RunContendedAsync(concurrency, action, DefaultTimeout, cancellationToken);

    internal static Task RunContendedAsync(
        int concurrency,
        Func<int, Task> action,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return RunContendedAsync(concurrency, async index =>
        {
            await action(index).ConfigureAwait(false);
            return true;
        }, timeout, cancellationToken);
    }
}
