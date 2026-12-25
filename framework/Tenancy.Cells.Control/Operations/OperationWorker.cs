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

    /// <summary>Runs the next operation. Returns false when none waits, or when another process works.</summary>
    /// <exception cref="TenancyException">The connection with the lock ended, so the operation is not finished.</exception>
    internal async Task<bool> TryRunNextAsync(ConsoleOutput output, CancellationToken cancellationToken)
    {
        if (await new OperationTable(central.Sql).FindNextAsync(cancellationToken).ConfigureAwait(false) is null)
            return false;
        var session = await central.TryLockAsync(cancellationToken).ConfigureAwait(false);
        if (session is null)
            return false;
        await using var lifetime = session.ConfigureAwait(false);
        var table = new OperationTable(session.Sql);
        if (await table.FindNextAsync(cancellationToken).ConfigureAwait(false) is not { } next)
            return false;
        output.Line($"{next.Action} {next.Id}");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lost);
        try
        {
            await table.StartAsync(next.Id, stop.Token).ConfigureAwait(false);
            var error = await RunAsync(next, new OperationRun(next.Id, session, output), stop.Token).ConfigureAwait(false);
            await table.FinishAsync(next.Id, error, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (session.IsLost && !cancellationToken.IsCancellationRequested)
        {
            throw new TenancyException(
                $"The control tool lost its connection to the central database. The next 'control:work' or 'operation:retry {next.Id}' continues the operation.", error);
        }

        return true;
    }

    /// <summary>Runs one operation, and returns why it failed. A stop leaves it as it is, and the next process continues it.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Every failure must end the operation, or it would run again and again.")]
    private async Task<string?> RunAsync(OperationRow operation, OperationRun run, CancellationToken cancellationToken)
    {
        try
        {
            if (!handlers.TryGetValue(operation.Action, out var handler))
                throw new TenancyException($"This version of the control tool does not know the action {operation.Action}. Update it, and then run 'operation:retry {operation.Id}'.");
            await handler.RunAsync(operation.Input, run, cancellationToken).ConfigureAwait(false);
            return null;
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
