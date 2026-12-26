using Larasharp.Framework.Database;
using System.Data.Common;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>A row of <c>framework.tenant_moves</c>.</summary>
/// <param name="Id">The id of the move. Each attempt has its own.</param>
/// <param name="Tenant">The id of the tenant.</param>
/// <param name="Code">The code of the tenant.</param>
/// <param name="SourceCell">The id of the cell that serves the tenant before the switch.</param>
/// <param name="TargetCell">The id of the cell that serves the tenant after the switch.</param>
/// <param name="SourceDatabase">The database before the switch.</param>
/// <param name="TargetDatabase">The database after the switch.</param>
/// <param name="SourceServer">The server of the source, or null for the central one.</param>
/// <param name="TargetServer">The server of the target, or null for the central one.</param>
/// <param name="IsBack">Whether the move brings the tenant back to its old database.</param>
/// <param name="State">One of the values in <see cref="MoveState"/>, <c>copying</c> or <c>reverted</c>.</param>
/// <param name="SwitchedAt">When the tenant went to the new cell.</param>
/// <param name="FinishedAt">When the new cell began to serve the tenant.</param>
/// <param name="IsOld">Whether the move ended 7 days ago, by the clock of the database.</param>
/// <param name="IsSourceInUse">Whether the tenant uses the source now.</param>
internal sealed record MoveRow(
    Guid Id,
    Guid Tenant,
    string Code,
    Guid SourceCell,
    Guid TargetCell,
    string SourceDatabase,
    string TargetDatabase,
    string? SourceServer,
    string? TargetServer,
    bool IsBack,
    string State = MoveState.Closing,
    DateTime? SwitchedAt = null,
    DateTime? FinishedAt = null,
    bool IsOld = false,
    bool IsSourceInUse = true)
{
    /// <summary>Finds the move of an operation that did not go back.</summary>
    internal static Task<MoveRow?> FindAsync(EmbeddedSql sql, Guid operation, CancellationToken cancellationToken) =>
        sql.FirstAsync("list_moves", Read, cancellationToken, ("operation", operation), ("finished_of", null));

    /// <summary>Lists the finished moves of a tenant, with the last one first.</summary>
    internal static Task<List<MoveRow>> ListFinishedAsync(EmbeddedSql sql, string code, CancellationToken cancellationToken) =>
        sql.ListAsync("list_moves", Read, cancellationToken, ("operation", null), ("finished_of", code));

    /// <summary>Lists the moves whose source is an old database now. After a way back and another move, only the newest move owns the database.</summary>
    internal static async Task<List<MoveRow>> ListCopiesAsync(EmbeddedSql sql, string code, CancellationToken cancellationToken) =>
    [
        .. (await ListFinishedAsync(sql, code, cancellationToken).ConfigureAwait(false))
            .DistinctBy(static move => move.SourceDatabase, StringComparer.Ordinal)
            .Where(static move => !move.IsSourceInUse),
    ];

    internal static string Format(DateTime? time) => time?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) ?? "";

    private static MoveRow Read(DbDataReader reader) => new(
        reader.Get<Guid>(0),
        reader.Get<Guid>(1),
        reader.GetString(2),
        reader.Get<Guid>(3),
        reader.Get<Guid>(4),
        reader.GetString(5),
        reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.GetBoolean(10),
        reader.GetString(9),
        reader.GetNullable<DateTime>(11),
        reader.GetNullable<DateTime>(12),
        reader.GetBoolean(13),
        reader.GetBoolean(14));
}
