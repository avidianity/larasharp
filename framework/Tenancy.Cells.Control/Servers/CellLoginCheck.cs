using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>Checks the login of a cell on the server of its tenant databases, and whether the control tool may act for it.</summary>
internal static class CellLoginCheck
{
    /// <summary>Returns the first problem in a sentence for the operator, or null.</summary>
    internal static async Task<string?> FindProblemAsync(DatabaseConnection server, CellRow cell, CancellationToken cancellationToken)
    {
        var login = cell.DatabaseLogin!;
        var sql = ControlSql.On(server);
        var found = await sql.FirstAsync(
            "find_cell_login",
            static reader => new
            {
                CanLogin = reader.GetBoolean(0),
                IsStrong = reader.GetBoolean(1),
                IsControl = reader.GetBoolean(2),
                CanActFor = reader.GetBoolean(3),
            },
            cancellationToken,
            ("login", login)).ConfigureAwait(false);
        return found switch
        {
            null or { CanLogin: false } => $"The database login '{login}' of cell '{cell.Name}' does not exist on its server, or may not log in.",
            { IsControl: true } => $"Cell '{cell.Name}' uses the login '{login}' of the control tool. Give the cell its own login.",
            { IsStrong: true } => $"The login '{login}' of cell '{cell.Name}' has one of the attributes superuser, createdb, createrole or replication, or is in a group with one, or in pg_execute_server_program or pg_write_server_files. It could reach the databases of other cells. Use a login without this.",
            { CanActFor: false } => $"The control login may not act for the login '{login}'. Run as an administrator: grant {server.Driver.QuoteIdentifier(login)} to <control login> with admin false, inherit true, set true",
            _ when !await sql.IsTrueAsync("may_create_databases", cancellationToken).ConfigureAwait(false) => $"The control login may not create databases on the server of cell '{cell.Name}'. Run as an administrator: alter role <control login> createdb",
            _ => null,
        };
    }
}
