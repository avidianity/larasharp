using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>Runs operations while this process has the lock, so two operations never run together.</summary>
internal sealed class OperationWorker(CentralDatabase central, IEnumerable<OperationHandler> handlers)
{
    internal static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);
    private readonly Dictionary<string, OperationHandler> handlers = handlers.ToDictionary(static handler => handler.Name, StringComparer.Ordinal);

    /// <summary>Runs the operation that waits longest, after one of a dead process. Returns false when none waits, or when another process works.</summary>
    /// <exception cref="TenancyException">
    /// The connection with the lock ended, or the operation is broken, or this tool does not understand it. No later operation runs then.
    /// </exception>
    internal async Task<bool> TryRunNextAsync(ConsoleOutput output, CancellationToken cancellationToken) =>
        await FindNextAsync(new OperationTable(central.Sql), cancellationToken).ConfigureAwait(false) is not null
        && await TryRunAsync(table => FindNextAsync(table, cancellationToken), output, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Runs or undoes only this operation, unless it has ended. Returns false when another process works,
    /// and also when it must be undone, but somebody started it again since the cancellation.
    /// </summary>
    /// <exception cref="TenancyException">The connection with the lock ended, or this tool does not understand the operation. It is not finished.</exception>
    internal Task<bool> TryRunAsync(Guid id, bool onlyUndo, ConsoleOutput output, CancellationToken cancellationToken) => TryRunAsync(
        async table => await table.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } operation && (operation.IsCancelled || !onlyUndo) ? operation : null,
        output,
        cancellationToken);

    private async Task<bool> TryRunAsync(Func<OperationTable, Task<OperationRow?>> find, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var session = await central.TryLockAsync(cancellationToken).ConfigureAwait(false);
        if (session is null)
            return false;
        await using var lifetime = session.ConfigureAwait(false);
        if (await find(new OperationTable(session.Sql)).ConfigureAwait(false) is not { } operation)
            return false;
        if (operation.HasEnded)
            return true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lost);
        try
        {
            await RunAsync(operation, session, output, stop.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (session.IsLost && !cancellationToken.IsCancellationRequested)
        {
            throw new TenancyException($"{CentralSession.LostMessage} The next 'control:work' or {operation.NextCommand} continues the operation.", error);
        }

        return true;
    }

    private async Task RunAsync(OperationRow operation, CentralSession session, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var table = new OperationTable(session.Sql);
        var (status, error) = await EndAsync(operation, table, session, output, cancellationToken).ConfigureAwait(false);
        await table.FinishAsync(operation, status, error, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Runs or undoes one operation, and returns how it ended.</summary>
    /// <exception cref="TenancyException">
    /// This tool does not understand an interrupted operation. It stays as it is, because a tenant can be closed, and only a tool that knows the action can open it.
    /// </exception>
    private async Task<(string Status, string? Error)> EndAsync(
        OperationRow operation, OperationTable table, CentralSession session, ConsoleOutput output, CancellationToken cancellationToken)
    {
        if (operation is { IsCancelled: true, IsRunning: false, HasStarted: false })
            return (OperationRow.Undone, null);
        if (!operation.IsRunning && await table.FindInterruptedAsync(operation.Id, cancellationToken).ConfigureAwait(false) is { } other)
            return (OperationRow.Failed, $"{other.BlockReason} Then try again.");
        Func<OperationRun, CancellationToken, Task> work;
        try
        {
            work = Prepare(operation);
        }
        catch (TenancyException refusal) when (!operation.IsRunning)
        {
            return (OperationRow.Failed, refusal.Message);
        }

        output.Line($"{(operation.IsCancelled ? "Cancelling " : "")}{operation.Action} {operation.Id}");
        await table.StartAsync(operation.Id, cancellationToken).ConfigureAwait(false);
        return await HandleAsync(work, operation, new OperationRun(operation.Id, session, output), cancellationToken).ConfigureAwait(false);
    }

    private Func<OperationRun, CancellationToken, Task> Prepare(OperationRow operation)
    {
        try
        {
            return handlers.TryGetValue(operation.Action, out var handler)
                ? handler.Prepare(operation.Input, operation.IsCancelled)
                : throw new TenancyException($"This version of the control tool does not know the action {operation.Action}.");
        }
        catch (TenancyException error)
        {
            throw new TenancyException($"{error.Message} Operation {operation.Id} did not run. Use the version of the control tool that started it, and then run {operation.NextCommand}.", error);
        }
    }

    /// <summary>
    /// Does the work, and returns how it ended. A stop leaves the operation as it is, and the next process continues it.
    /// An error keeps the other operations back, unless this run changed nothing yet, or the action promises that nothing is closed.
    /// An operation that was interrupted or broken before can have changed something in an earlier run.
    /// </summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Every failure must end the operation, or it would run again and again.")]
    private async Task<(string Status, string? Error)> HandleAsync(
        Func<OperationRun, CancellationToken, Task> work, OperationRow operation, OperationRun run, CancellationToken cancellationToken)
    {
        try
        {
            await work(run, cancellationToken).ConfigureAwait(false);
            return (operation.IsCancelled ? OperationRow.Undone : OperationRow.Done, null);
        }
        catch (Exception error) when (run.Session.IsLost || (error is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            throw;
        }
        catch (NothingLeftClosedException refusal)
        {
            return (OperationRow.Failed, refusal.Message);
        }
        catch (Exception error)
        {
            var status = operation.IsRunning || run.HasChanged ? OperationRow.Broken : OperationRow.Failed;
            if (central.Explain(error) is { } reason)
                return (status, reason);
            run.Output.Error(error.ToString());
            return (status, $"The operation failed with {error.GetType().Name}. The process that ran it printed the details.");
        }
    }

    private static async Task<OperationRow?> FindNextAsync(OperationTable table, CancellationToken cancellationToken) =>
        await table.FindNextAsync(cancellationToken).ConfigureAwait(false) is not { } next ? null
        : next.IsBroken ? throw new TenancyException(next.BlockReason)
        : next;
}
