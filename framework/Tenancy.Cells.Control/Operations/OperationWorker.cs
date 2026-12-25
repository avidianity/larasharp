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
    /// <exception cref="TenancyException">The connection with the lock ended, so the operation is not finished.</exception>
    internal async Task<bool> TryRunNextAsync(ConsoleOutput output, CancellationToken cancellationToken) =>
        await new OperationTable(central.Sql).FindNextAsync(cancellationToken).ConfigureAwait(false) is not null
        && await TryRunAsync(table => table.FindNextAsync(cancellationToken), output, cancellationToken).ConfigureAwait(false);

    /// <summary>Runs only this operation, unless it has ended. Returns false when another process works.</summary>
    /// <exception cref="TenancyException">The connection with the lock ended, so the operation is not finished.</exception>
    internal Task<bool> TryRunAsync(Guid id, ConsoleOutput output, CancellationToken cancellationToken) =>
        TryRunAsync(table => table.FindAsync(id, cancellationToken), output, cancellationToken);

    private async Task<bool> TryRunAsync(Func<OperationTable, Task<OperationRow?>> find, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var session = await central.TryLockAsync(cancellationToken).ConfigureAwait(false);
        if (session is null)
            return false;
        await using var lifetime = session.ConfigureAwait(false);
        if (await find(new OperationTable(session.Sql)).ConfigureAwait(false) is not { } operation)
            return false;
        if (operation.IsDone || operation.IsFailed)
            return true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lost);
        try
        {
            await RunAsync(operation, new OperationRun(operation.Id, session, output), stop.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (session.IsLost && !cancellationToken.IsCancellationRequested)
        {
            throw new TenancyException(
                $"The control tool lost its connection to the central database. The next 'control:work' or 'operation:retry {operation.Id}' continues the operation.", error);
        }

        return true;
    }

    private async Task RunAsync(OperationRow operation, OperationRun run, CancellationToken cancellationToken)
    {
        var table = new OperationTable(run.Session.Sql);
        string? error;
        if (operation is { IsCancelled: true, IsRunning: false, HasStarted: false })
        {
            error = OperationRow.Cancelled;
        }
        else if (!operation.IsRunning && await table.FindInterruptedAsync(operation.Id, cancellationToken).ConfigureAwait(false) is { } other)
        {
            error = $"Operation {other.Id} ({other.Action} {other.Input}) was interrupted. Continue it with 'operation:retry {other.Id}', or give it up with 'operation:cancel {other.Id}'. Then try again.";
        }
        else
        {
            run.Output.Line($"{(operation.IsCancelled ? "Cancelling " : "")}{operation.Action} {operation.Id}");
            await table.StartAsync(operation.Id, cancellationToken).ConfigureAwait(false);
            error = await HandleAsync(operation, run, cancellationToken).ConfigureAwait(false);
        }

        await table.FinishAsync(operation, error, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Runs or undoes one operation, and returns why it failed. A stop leaves it as it is, and the next process continues it.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Every failure must end the operation, or it would run again and again.")]
    private async Task<string?> HandleAsync(OperationRow operation, OperationRun run, CancellationToken cancellationToken)
    {
        try
        {
            if (!handlers.TryGetValue(operation.Action, out var handler))
                throw new TenancyException($"This version of the control tool does not know the action {operation.Action}. Update it, and then run 'operation:retry {operation.Id}'.");
            await (operation.IsCancelled
                ? handler.CancelAsync(operation.Input, run, cancellationToken)
                : handler.RunAsync(operation.Input, run, cancellationToken)).ConfigureAwait(false);
            return operation.IsCancelled ? OperationRow.Cancelled : null;
        }
        catch (Exception error) when (run.Session.IsLost || (error is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            throw;
        }
        catch (Exception error)
        {
            if (central.Explain(error) is { } reason)
                return reason;
            run.Output.Error(error.ToString());
            return $"The operation failed with {error.GetType().Name}. The process that ran it printed the details.";
        }
    }
}
