using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>
/// Checks the databases where the control tool works but no tenant lives. Whoever may create a function there can give it a name
/// that the control login calls, and it then runs with the rights of the control login.
/// </summary>
internal static class SharedDatabaseCheck
{
    /// <summary>Returns the databases that exist and accept connections. Nobody can create something in the others.</summary>
    internal static Task<List<string>> ListOpenAsync(EmbeddedSql sql, IEnumerable<string> names, CancellationToken cancellationToken) =>
        sql.ListAsync("list_open_databases", static reader => reader.GetString(0), cancellationToken, ("names", names.ToArray()));

    /// <summary>Finds the rights of PUBLIC and of the cells to create something in a schema.</summary>
    internal static Task<List<string>> FindProblemsAsync(
        EmbeddedSql sql, string server, string database, IReadOnlySet<string> cellLogins, CancellationToken cancellationToken) => sql.ListAsync(
            "list_schema_creators",
            reader =>
            {
                var (schema, login) = (reader.GetString(0), reader.GetString(1));
                var (who, grantee) = login.Length > 0 ? ($"The login {login}", login) : ("Every login", "public");

                // An owner cannot lose the right to create, so it must give the schema away.
                var repair = reader.GetBoolean(2) ? $"alter schema {schema} owner to <control login>" : $"revoke create on schema {schema} from {grantee}";
                return $"{who} may create objects in the schema {schema} of database '{database}' on server '{server}', and the control login could run them. Run in this database: {repair}";
            },
            cancellationToken,
            ("logins", cellLogins.ToArray()));
}
