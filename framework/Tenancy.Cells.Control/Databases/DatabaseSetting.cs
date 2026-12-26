using Larasharp.Framework.Tenancy.Databases.Moves;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>One line of <c>alter database ... set</c>.</summary>
/// <param name="IsOfCell">True when it holds only for the login of the cell.</param>
/// <param name="Name">The name of the setting.</param>
/// <param name="Value">The value as PostgreSQL keeps it.</param>
internal sealed record DatabaseSetting(bool IsOfCell, string Name, string Value)
{
    /// <summary>These settings are lists. As one text, their value would become a list of one name.</summary>
    private static readonly HashSet<string> Lists = new(StringComparer.OrdinalIgnoreCase)
    {
        "search_path", "temp_tablespaces", "local_preload_libraries", "session_preload_libraries",
    };

    internal static Task<List<DatabaseSetting>> ListAsync(ServerSession server, TenantDatabase database, CancellationToken cancellationToken) =>
        server.Sql.ListAsync(
            "copy_settings",
            static reader => new DatabaseSetting(reader.GetString(0).Length > 0, reader.GetString(1), reader.GetString(2)),
            cancellationToken,
            ("name", database.Name),
            ("login", database.Login));

    /// <summary>Writes the setting for a database. Call it in a transaction.</summary>
    internal async Task WriteAsync(ServerSession server, string database, string login, CancellationToken cancellationToken)
    {
        var place = IsOfCell
            ? $"alter role {ServerSession.Quote(login)} in database {ServerSession.Quote(database)}"
            : $"alter database {ServerSession.Quote(database)}";
        var name = string.Join('.', Name.Split('.').Select(ServerSession.Quote));
        if (Lists.Contains(Name))
        {
            await server.Sql.ExecuteAsync("copy_set", cancellationToken, ("name", Name), ("value", Value)).ConfigureAwait(false);
            await server.ExecuteAsync($"{place} set {name} from current", cancellationToken).ConfigureAwait(false);
            return;
        }

        await server.ExecuteAsync($"{place} set {name} to {ServerSession.Literal(Value)}", cancellationToken).ConfigureAwait(false);
    }
}
