using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Support.Core;

public sealed class TestTransaction : ITransactionContext
{
    private readonly List<Func<CancellationToken, Task>> callbacks = [];

    public object? Resource => null;

    public void AfterCommit(Func<CancellationToken, Task> callback) => callbacks.Add(callback);

    public void AfterRollback(Func<CancellationToken, Task> callback) => ArgumentNullException.ThrowIfNull(callback);

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        foreach (var callback in callbacks)
            await callback(cancellationToken).ConfigureAwait(false);
    }
}
