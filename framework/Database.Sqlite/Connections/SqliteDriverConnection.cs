using Microsoft.Data.Sqlite;

namespace Larasharp.Framework.Database.Connections;

/// <summary>A SQLite connection whose readers return exact decimals.</summary>
internal sealed class SqliteDriverConnection(string connectionString) : SqliteConnection(connectionString)
{
    public override SqliteCommand CreateCommand() =>
        new SqliteDriverCommand { Connection = this, CommandTimeout = DefaultTimeout, Transaction = Transaction };
}
