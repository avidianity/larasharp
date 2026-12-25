using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>What a PostgreSQL server says about one database.</summary>
/// <param name="Name">The name.</param>
/// <param name="Owner">The login that owns it.</param>
/// <param name="IsOwn">Whether the control tool owns it.</param>
/// <param name="IsOpen">Whether it accepts connections.</param>
/// <param name="Users">The logins with any right on it. PUBLIC has an empty name.</param>
/// <param name="Visitors">The logins that may connect to it.</param>
internal sealed record DatabaseFacts(
    string Name, string Owner, bool IsOwn, bool IsOpen, IReadOnlyList<string> Users, IReadOnlyList<string> Visitors)
{
    /// <summary>Reads the databases that exist.</summary>
    internal static Task<List<DatabaseFacts>> ListAsync(EmbeddedSql sql, IEnumerable<string> names, CancellationToken cancellationToken) => sql.ListAsync(
        "list_databases",
        static reader => new DatabaseFacts(
            reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.Get<string[]>(4), reader.Get<string[]>(5)),
        cancellationToken,
        ("names", names.ToArray()));

    /// <summary>Finds a wrong owner and wrong rights of an open database.</summary>
    /// <param name="tenant">The short name of its tenant.</param>
    /// <param name="login">The login of the cell that serves the tenant.</param>
    /// <param name="cellLogins">The logins of all cells.</param>
    internal IEnumerable<string> FindProblems(string tenant, string login, IReadOnlySet<string> cellLogins)
    {
        if (!IsOwn)
            yield return $"Database '{Name}' of tenant '{tenant}' belongs to the login '{Owner}'. Only the login of the control tool may own it, because an owner can open a database that a move closed.";
        if (!IsOpen)
            yield return $"Database '{Name}' of tenant '{tenant}' is closed, but no move is running.";
        if (Users.Contains("", StringComparer.Ordinal))
            yield return $"Every login of the server has rights on database '{Name}' of tenant '{tenant}'. Take them from PUBLIC.";
        if (!Visitors.Contains(login, StringComparer.Ordinal) && Owner != login)
            yield return $"The login '{login}' has no right to connect to database '{Name}' of tenant '{tenant}'.";
        foreach (var other in Users.Where(user => user != login && user != Owner && cellLogins.Contains(user)))
            yield return $"The login '{other}' of another cell has rights on database '{Name}' of tenant '{tenant}'.";
    }
}
