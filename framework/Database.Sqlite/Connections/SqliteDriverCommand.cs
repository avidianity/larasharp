using Microsoft.Data.Sqlite;
using System.Data;
using System.Data.Common;

namespace Larasharp.Framework.Database.Connections;

/// <summary>Wraps the readers of <see cref="SqliteCommand"/> in a <see cref="SqliteDriverReader"/>.</summary>
internal sealed class SqliteDriverCommand : SqliteCommand
{
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
        new SqliteDriverReader(base.ExecuteDbDataReader(behavior));

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken) =>
        new SqliteDriverReader(await base.ExecuteDbDataReaderAsync(behavior, cancellationToken).ConfigureAwait(false));
}
