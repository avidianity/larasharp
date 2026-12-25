using Larasharp.Framework.Database;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>Reads and writes <c>framework.operations</c>.</summary>
internal sealed class OperationTable(EmbeddedSql sql)
{
    /// <summary>
    /// Finds the last operation with the same action and input, or adds a new one, and returns its id.
    /// An operation that waits or runs is shared, a failed one is tried again, and after a finished one a new one starts.
    /// Two commands at the same moment can add two rows. The second one then finds nothing left to do.
    /// </summary>
    internal async Task<Guid> SubmitAsync(string action, string input, CancellationToken cancellationToken)
    {
        var last = await sql.FirstAsync("find_same_operation", Read, cancellationToken, ("action", action), ("input", input)).ConfigureAwait(false);
        if (last is { IsDone: false })
        {
            await RetryAsync(last.Id, cancellationToken).ConfigureAwait(false);
            return last.Id;
        }

        var id = Guid.CreateVersion7();
        await sql.ExecuteAsync(
            "add_operation", cancellationToken, ("id", id), ("action", action), ("input", input), ("requested_by", Environment.UserName)).ConfigureAwait(false);
        return id;
    }

    internal Task<OperationRow?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        sql.FirstAsync("find_operation", Read, cancellationToken, ("id", id));

    /// <summary>Finds the operation to run next. One that runs comes first, because without the lock its process is dead.</summary>
    internal Task<OperationRow?> FindNextAsync(CancellationToken cancellationToken) =>
        sql.FirstAsync("find_next_operation", Read, cancellationToken);

    /// <summary>Lets a failed operation run again, and changes no other one.</summary>
    internal Task RetryAsync(Guid id, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("retry_operation", cancellationToken, ("id", id));

    internal Task StartAsync(Guid id, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("start_operation", cancellationToken, ("id", id));

    internal Task SetStepAsync(Guid id, string step, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("set_operation_step", cancellationToken, ("id", id), ("step", step));

    /// <summary>Ends an operation. Without an error it is done.</summary>
    internal Task FinishAsync(Guid id, string? error, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("finish_operation", cancellationToken, ("id", id), ("error", error));

    private static OperationRow Read(DbDataReader reader) => new(
        reader.Get<Guid>(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5));
}
