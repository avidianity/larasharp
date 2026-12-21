namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>An active ambient transaction that can defer callbacks until commit or rollback.</summary>
public interface ITransactionContext
{
    /// <summary>Gets the underlying resource owning this transaction.</summary>
    object? Resource { get; }

    /// <summary>Registers a callback that runs after a successful commit.</summary>
    void AfterCommit(Func<CancellationToken, Task> callback);

    /// <summary>Registers a callback that runs after a rollback.</summary>
    void AfterRollback(Func<CancellationToken, Task> callback);
}
