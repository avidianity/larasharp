using Larasharp.Framework.Database;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>Reads and writes <c>framework.operations</c>.</summary>
internal sealed class OperationTable(EmbeddedSql sql)
{
    /// <summary>
    /// Finds the last operation with the same action and input, or adds a new one, and returns its id.
    /// An operation that waits or runs is shared, a failed or cancelled one is tried again, and after a finished one a new one starts.
    /// A broken cancellation stays as it is, because the operator gave the operation up.
    /// Two commands at the same moment can add two rows. The second one then finds nothing left to do.
    /// A stop cannot come between the row and its id, so the operator always learns the id.
    /// </summary>
    internal async Task<Guid> SubmitAsync(string action, string input, CancellationToken cancellationToken)
    {
        var last = await sql.FirstAsync("find_same_operation", Read, cancellationToken, ("action", action), ("input", input)).ConfigureAwait(false);
        if (last is { IsDone: false })
        {
            await RetryAsync(last.Id, mayTurnAround: false, CancellationToken.None).ConfigureAwait(false);
            return last.Id;
        }

        var id = Guid.CreateVersion7();
        await sql.ExecuteAsync(
            "add_operation", CancellationToken.None, ("id", id), ("action", action), ("input", input), ("requested_by", Environment.UserName)).ConfigureAwait(false);
        return id;
    }

    internal Task<OperationRow?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        sql.FirstAsync("find_operation", Read, cancellationToken, ("id", id));

    /// <summary>Finds the operation that ran last of those that send a cell to a version and address, whatever the cell had before.</summary>
    internal Task<OperationRow?> FindLastSwitchAsync(Guid cell, string version, string url, string description, CancellationToken cancellationToken) => sql.FirstAsync(
        "find_last_switch", Read, cancellationToken, ("id", cell.ToString()), ("version", version), ("url", url), ("description", description));

    /// <summary>Finds the operation to run next. One that runs or is broken comes first, because without the lock no process works on it.</summary>
    internal Task<OperationRow?> FindNextAsync(CancellationToken cancellationToken) =>
        sql.FirstAsync("find_next_operation", Read, cancellationToken);

    /// <summary>Finds another operation that is broken, or has started and not ended. While this process has the lock, the process of that one is dead.</summary>
    internal Task<OperationRow?> FindInterruptedAsync(Guid other, CancellationToken cancellationToken) =>
        sql.FirstAsync("find_interrupted_operation", Read, cancellationToken, ("id", other));

    /// <summary>
    /// Asks the next run of an operation to undo it, also after a failure. It changes nothing when the operation is done or already undone.
    /// It needs no lock, because a process that runs the operation now ends its run first.
    /// </summary>
    internal Task CancelAsync(Guid id, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("cancel_operation", cancellationToken, ("id", id));

    /// <summary>
    /// Lets an operation run again that failed or was undone, and changes no other one.
    /// A broken one counts as interrupted again, so it still stops the others until it runs.
    /// </summary>
    /// <param name="id">The operation.</param>
    /// <param name="mayTurnAround">Whether a broken cancellation runs forward again. Only an operator who names the operation can want that.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    internal Task RetryAsync(Guid id, bool mayTurnAround, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("retry_operation", cancellationToken, ("id", id), ("may_turn_around", mayTurnAround));

    internal Task StartAsync(Guid id, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("start_operation", cancellationToken, ("id", id));

    internal Task SetStepAsync(Guid id, string step, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("set_operation_step", cancellationToken, ("id", id), ("step", step));

    /// <summary>
    /// Ends an operation with one of the constants of <see cref="OperationRow"/>.
    /// A failed run leaves the operation as it is when the operator cancelled it in the meantime, because the undo is still missing.
    /// </summary>
    internal Task FinishAsync(OperationRow operation, string status, string? error, CancellationToken cancellationToken) => sql.ExecuteAsync(
        "finish_operation", cancellationToken, ("id", operation.Id), ("status", status), ("error", error), ("is_cancelled", operation.IsCancelled));

    private static OperationRow Read(DbDataReader reader) => new(
        reader.Get<Guid>(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetBoolean(6),
        reader.GetBoolean(7));
}
